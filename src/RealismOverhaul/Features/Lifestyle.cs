using System.Text.Json.Nodes;
using HarmonyLib;
using RealismOverhaul.Infrastructure;
using TMPro;
using UnityEngine;

namespace RealismOverhaul.Features;

/// The CEO's own life, apart from the org's money. Always on screen as a badge in the top bar
/// (personal money, health, board), and in a "PERSONAL LIFE" tab of the CEO panel.
///
/// A personal wallet gets the CEO's salary on the 1st; the month's household bills come with a
/// decision on screen (pay as usual, tighten the belt, spoil the family). The bills follow the
/// lifestyle (simple, comfortable, luxury: about 55%, 85% and 140% of the salary the CEO started
/// with) plus anything life added since. The CEO can cut or raise their own salary by half (the
/// org pays it; the board notices). Prize money won by the org asks how much the CEO keeps.
/// About once a month life asks something else, drawn from hundreds of events tied to their years
/// (Lifestyle.Catalog.cs); CONTINUE waits for the answer.
///
/// Health (0-100%) moves every week with the working hours (light: +3, the team 1% weaker;
/// normal: -1; 80-hour weeks: -4, the team 2% stronger), the lifestyle (-1, 0, +1) and unpaid
/// bills (-3). Vacations cost personal money and give it back. Below 60% the CEO's attributes
/// fall, down to 70% of their value at 0%.
public static partial class Lifestyle
{
    static readonly double[] BillShare = { 0.55, 0.85, 1.4 };
    static readonly int[] LifeHealth = { -1, 0, 1 }, HoursHealth = { 3, -1, -4 };
    static readonly float[] HoursPower = { 0.99f, 1f, 1.02f };
    static readonly double[] SalaryShare = { 0.5, 1.0, 1.5 };

    static readonly AttributeType[] CeoAttributes =
    {
        AttributeType.Communication, AttributeType.FinancialLiteracy, AttributeType.Leadership,
        AttributeType.Vision, AttributeType.Delegation, AttributeType.PublicImage,
    };

    static bool _started;
    static int _wallet, _baseSalary, _salaryLevel = 1, _life = 1, _hours = 1, _health = 80, _lowestTold = 100;
    static int _billsExtra; // % added to the bills by what life brought (rent, school, a financed car)
    static int _deferred; // owed at the next 1st (a tax paid late)
    static float _tempPower = 1f;
    static DateTime _tempPowerUntil;
    static string _billed = "";
    static DateTime _lastWeek, _lastVacation, _salaryChanged;
    static readonly Dictionary<AttributeType, float> _baseAttributes = new();
    static readonly List<(DateTime Date, int Amount, string Text)> _log = new();
    static readonly List<(DateTime Due, int Amount, string Text)> _receivables = new();
    static readonly List<string> _seen = new();
    static string _armed = "";

    public static void Apply(Harmony harmony)
    {
        Sidecar.Register(new Section());
        Sidecar.Apply(harmony);
        MatchPower.Apply(harmony);
        MatchPower.Register("Lifestyle", Contribute);
        harmony.PatchAll(typeof(Lifestyle));
        CeoCareer.AddTab(new CeoCareer.Tab("life", pt => pt ? "VIDA PESSOAL" : "PERSONAL LIFE", Draw));
        CeoCareer.AddTab(new CeoCareer.Tab("biz", pt => pt ? "NEGÓCIOS" : "BUSINESSES", DrawBusinesses));
        CeoCareer.AddTab(new CeoCareer.Tab("rep", pt => pt ? "REPUTAÇÃO" : "REPUTATION", DrawReputation));
        CeoCareer.AddTab(new CeoCareer.Tab("players", pt => pt ? "JOGADORES" : "PLAYERS", DrawPlayers));
        _ = Catalog;
        StartHud();
        Plugin.Log.LogInfo("[Lifestyle] patches applied");
    }

    static DateTime Today
    {
        get { var d = GlobalValues.CurrentDate; return new DateTime(d.Year, d.Month, d.Day); }
    }

    static bool Pt => UiKit.IsPortuguese();
    static DataStaff? Ceo => DataStaffs.GetMyStaffByRole(StaffRole.CEO);
    static int BillsAt(int life) => (int)Math.Round(_baseSalary * BillShare[life] * (1 + _billsExtra / 100.0));
    static int Bills => BillsAt(_life);
    static int SalaryNow => Ceo?.Salary ?? (int)(_baseSalary * SalaryShare[_salaryLevel]);
    static float AttributeFactor => _health >= 60 ? 1f : 0.7f + 0.3f * _health / 60f;

    static void Note(int amount, string text)
    {
        if (amount == 0) return;
        _wallet += amount;
        _log.Insert(0, (Today, amount, text));
        if (_log.Count > 12) _log.RemoveAt(_log.Count - 1);
    }

    static void Heal(int amount)
    {
        if (amount == 0) return;
        _health = Math.Clamp(_health + amount, 0, 100);
        ApplyAttributes();
    }

    // ------------------------------------------------------------------ day by day

    [HarmonyPatch(typeof(CalendarController), nameof(CalendarController.NextDayDate)), HarmonyPostfix]
    static void Daily()
    {
        try
        {
            var team = GlobalValues.DataTeam;
            if (team == null || team.IsAcademy || !CeoCareer.Employed) return;
            var today = Today;
            if (!_started) Start(today);
            ScanPrizes(today);
            HypeDay(team, today);
            var month = today.ToString("yyyy-MM");
            if (month != _billed)
            {
                _billed = month;
                Monthly(team, today);
            }
            if ((today - _lastWeek).Days >= 7)
            {
                _lastWeek = today;
                Weekly(team, today);
            }
        }
        catch (Exception e) { Plugin.Log.LogError($"[Lifestyle] {e}"); }
    }

    static void Start(DateTime today)
    {
        _started = true;
        _baseSalary = Math.Max(500, Ceo?.Salary ?? 0);
        _wallet = _baseSalary * 3;
        _billed = today.ToString("yyyy-MM");
        _lastWeek = today;
        _health = 80;
        foreach (var p in Prizes(today)) _seen.Add(p.Key); // prizes already in the books are history
        Plugin.Log.LogInfo($"[Lifestyle] CEO salary {_baseSalary}; wallet {_wallet}");
    }

    static void Monthly(DataTeam team, DateTime today)
    {
        var pt = Pt;
        var salary = SalaryNow;
        Note(salary, pt ? "Salário de CEO" : "CEO salary");
        for (var i = _receivables.Count - 1; i >= 0; i--)
            if (_receivables[i].Due <= today)
            {
                Note(_receivables[i].Amount, _receivables[i].Text);
                _receivables.RemoveAt(i);
            }
        if (_deferred > 0)
        {
            Note(-_deferred, pt ? "Imposto atrasado, com multa" : "Late tax, with the fine");
            _deferred = 0;
        }
        var business = BusinessMonth(today);
        IntegrityMonth(team);
        Ask(new Decision { Id = "month", A = Bills, B = salary, Text = _owned.Count > 0 ? business.ToString() : "", Date = today });
        Plugin.Log.LogInfo($"[Lifestyle] month: +{salary} salary, bills of {Bills} to decide; wallet {_wallet}");
    }

    static void Weekly(DataTeam team, DateTime today)
    {
        var before = _health;
        Heal(HoursHealth[_hours] + LifeHealth[_life] + BusinessHealth + (_wallet < 0 ? -3 : 0));
        LoyaltyWeek(team, today);
        ApplyAttributes();
        if (_health >= 60) _lowestTold = 100;
        var pt = Pt;
        if (_health < 20 && _lowestTold > 20)
        {
            _lowestTold = 20;
            Mail(team, pt ? "Você está no limite" : "You are at your limit",
                pt ? $"Saúde em {_health}%. Você está dormindo pouco, esquecendo reuniões e perdendo a paciência nas negociações: os seus atributos de CEO caíram {100 - AttributeFactor * 100:0}%. Tire férias ou reduza a jornada."
                   : $"Health at {_health}%. You are sleeping little, missing meetings and losing patience in negotiations: your CEO attributes are down {100 - AttributeFactor * 100:0}%. Take a vacation or work fewer hours.");
        }
        else if (_health < 45 && _lowestTold > 45)
        {
            _lowestTold = 45;
            Mail(team, pt ? "O cansaço está aparecendo" : "The fatigue is showing",
                pt ? $"Saúde em {_health}%. Abaixo de 60% o cansaço já pesa nos seus atributos de CEO; umas férias fariam bem."
                   : $"Health at {_health}%. Below 60% fatigue weighs on your CEO attributes; a vacation would help.");
        }
        if (before != _health) Plugin.Log.LogInfo($"[Lifestyle] health {before}% -> {_health}%");
        MaybeLifeEvent(team, today);
    }

    /// The CEO's attributes follow health: their own value from 60% up, down to 70% of it at 0%.
    static void ApplyAttributes()
    {
        var attrs = Ceo?.Attributes;
        if (attrs == null) return;
        var factor = AttributeFactor;
        foreach (var type in CeoAttributes)
        {
            if (!attrs.AttributesDictionary.ContainsKey(type)) continue;
            if (!_baseAttributes.TryGetValue(type, out var baseValue))
            {
                if (factor >= 1f) continue;
                _baseAttributes[type] = baseValue = attrs.GetValue(type);
            }
            attrs.SetValue(type, baseValue * factor, false, false);
        }
        if (factor >= 1f) _baseAttributes.Clear();
    }

    static IReadOnlyDictionary<string, float>? Contribute(DataMatch match, DataTeam team)
    {
        if (!_started || !CeoCareer.Employed || !DataTeam.IsOwnedByUser(team) || team.IsAcademy) return null;
        var factor = HoursPower[_hours] * (_tempPowerUntil >= Today ? _tempPower : 1f);
        if (Math.Abs(factor - 1f) < 0.0001f) return null;
        var result = new Dictionary<string, float>();
        var squad = team.MainSquad;
        for (var i = 0; squad != null && i < squad.Count; i++) result[squad[i]] = factor;
        return result;
    }

    // ------------------------------------------------------------------ prize money

    static List<(string Key, int Amount, string Event)> Prizes(DateTime today)
    {
        var list = new List<(string, int, string)>();
        var tx = DataFinances.Club?.Transactions;
        for (var i = 0; tx != null && i < tx.Count; i++)
        {
            var t = tx[i];
            if (t == null || t.TypeTransaction != FinanceType.TOURNAMENT || t.Amount <= 0) continue;
            var d = new DateTime(t.Date.Year, t.Date.Month, t.Date.Day);
            if (d < today.AddDays(-14)) continue;
            var text = t.Description ?? "";
            list.Add(($"{d:yyyyMMdd}|{t.Amount}|{text}", t.Amount, Clean(text)));
        }
        return list;
    }

    /// "Prêmio do torneio: <link>2005 CPL</link>" -> "2005 CPL"
    static string Clean(string text)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(text, "<[^>]+>", "");
        var colon = s.IndexOf(':');
        return (colon >= 0 ? s[(colon + 1)..] : s).Trim();
    }

    static void ScanPrizes(DateTime today)
    {
        foreach (var p in Prizes(today))
        {
            if (_seen.Contains(p.Key)) continue;
            _seen.Add(p.Key);
            if (_seen.Count > 80) _seen.RemoveAt(0);
            Ask(new Decision { Id = "prize", A = p.Amount, Text = p.Event, Date = today });
            Plugin.Log.LogInfo($"[Lifestyle] prize {p.Amount} from {p.Event}: waiting for the CEO's cut");
        }
    }

    // ------------------------------------------------------------------ choices

    static void SetSalary(int level)
    {
        var ceo = Ceo;
        if (ceo?.Contract == null || level == _salaryLevel) return;
        var pt = Pt;
        var wage = (int)Math.Round(_baseSalary * SalaryShare[level]);
        ceo.Contract.SetWage(wage);
        var raised = level > _salaryLevel;
        _salaryLevel = level;
        _salaryChanged = Today;
        Integrity_(raised ? -2 : 1);
        CeoCareer.Nudge(raised ? -4 : 2, raised
            ? (pt ? $"CEO aumentou o próprio salário para {Money(wage)}" : $"The CEO raised their own salary to {Money(wage)}")
            : (pt ? $"CEO reduziu o próprio salário para {Money(wage)}" : $"The CEO cut their own salary to {Money(wage)}"));
        Plugin.Log.LogInfo($"[Lifestyle] CEO salary set to {wage} (game now reads {ceo.Salary})");
    }

    static readonly (int Days, double Cost, int Health)[] Vacations = { (3, 1.0, 15), (10, 3.0, 40) };

    static void Vacation(int kind)
    {
        var v = Vacations[kind];
        var cost = (int)Math.Round(_baseSalary * v.Cost);
        if (_wallet < cost) return;
        var pt = Pt;
        Note(-cost, pt ? $"Férias de {v.Days} dias" : $"{v.Days}-day vacation");
        var before = _health;
        Heal(v.Health);
        _lastVacation = Today;
        Plugin.Log.LogInfo($"[Lifestyle] vacation of {v.Days} days: health {before}% -> {_health}%");
    }

    // ------------------------------------------------------------------ the tab

    static string LifeName(int i, bool pt) => i switch
    {
        0 => pt ? "simples" : "simple",
        1 => pt ? "confortável" : "comfortable",
        _ => pt ? "luxo" : "luxury",
    };

    static void Draw(Transform p, TMP_Text style, bool pt)
    {
        if (!_started)
        {
            Modal.Label(p, style, pt ? "A vida pessoal começa no próximo dia do calendário." : "Personal life starts on the next calendar day.",
                22, Modal.Muted, TextAlignmentOptions.Center, new Vector2(0f, 100f), new Vector2(1000f, 40f), false);
            return;
        }
        var white = UnityEngine.Color.white;

        Modal.Label(p, style, pt ? "DINHEIRO PESSOAL" : "PERSONAL MONEY", 18, Modal.Muted, TextAlignmentOptions.Left, new Vector2(-260f, 290f), new Vector2(480f, 28f), true);
        Modal.Label(p, style, Money(_wallet), 46, _wallet < 0 ? Modal.Bad : white, TextAlignmentOptions.Left, new Vector2(-260f, 248f), new Vector2(480f, 60f), true);
        var net = SalaryNow - Bills;
        Modal.Label(p, style, pt
                ? $"Todo dia 1º: salário {Money(SalaryNow)} − contas {Money(Bills)} = <color={(net >= 0 ? "#4CD964" : "#FF5A4F")}>{(net >= 0 ? "+" : "")}{Money(net)}</color>"
                : $"On the 1st: salary {Money(SalaryNow)} − bills {Money(Bills)} = <color={(net >= 0 ? "#4CD964" : "#FF5A4F")}>{(net >= 0 ? "+" : "")}{Money(net)}</color>",
            17, white, TextAlignmentOptions.Left, new Vector2(-260f, 208f), new Vector2(480f, 26f), false);

        var hc = _health >= 60 ? Modal.Good : _health >= 35 ? Modal.Warn : Modal.Bad;
        Modal.Label(p, style, pt ? "SAÚDE" : "HEALTH", 18, Modal.Muted, TextAlignmentOptions.Left, new Vector2(260f, 290f), new Vector2(480f, 28f), true);
        Modal.Label(p, style, $"{_health}%", 46, hc, TextAlignmentOptions.Left, new Vector2(260f, 248f), new Vector2(480f, 60f), true);
        UiKit.Image(p, "HealthBar", Modal.CardColor, Modal.Mid, Modal.Mid, Modal.Mid, new Vector2(260f, 222f), new Vector2(480f, 12f));
        UiKit.Image(p, "HealthFill", hc, Modal.Mid, Modal.Mid, new Vector2(0f, 0.5f), new Vector2(20f, 222f), new Vector2(4.8f * _health, 12f));
        var weekly = HoursHealth[_hours] + LifeHealth[_life] + BusinessHealth + (_wallet < 0 ? -3 : 0);
        Modal.Label(p, style, (pt ? $"Por semana: {(weekly >= 0 ? "+" : "")}{weekly}   ·   " : $"Per week: {(weekly >= 0 ? "+" : "")}{weekly}   ·   ") +
                (AttributeFactor >= 1f ? (pt ? "atributos de CEO normais" : "CEO attributes at full")
                    : $"<color=#FF5A4F>{(pt ? "atributos de CEO" : "CEO attributes")} −{100 - AttributeFactor * 100:0}%</color>"),
            17, white, TextAlignmentOptions.Left, new Vector2(260f, 196f), new Vector2(480f, 26f), false);

        Choice(p, style, 150f, (pt ? "ESTILO DE VIDA (contas por mês" : "LIFESTYLE (monthly bills") + (_billsExtra > 0 ? (pt ? $", +{_billsExtra}% de extras da vida)" : $", +{_billsExtra}% from life's extras)") : ")"), _life, i =>
            $"{LifeName(i, pt).ToUpperInvariant()} · {Money(BillsAt(i))}\n<size=15>{(pt ? "saúde" : "health")} {LifeHealth[i]:+0;-0;0}/{(pt ? "sem" : "wk")}</size>",
            i => { _life = i; CeoCareer.Redraw(); });
        Choice(p, style, 55f, pt ? "JORNADA DE TRABALHO" : "WORKING HOURS", _hours, i =>
            (i switch { 0 => pt ? "LEVE · 40H" : "LIGHT · 40H", 1 => "NORMAL · 55H", _ => pt ? "80 HORAS" : "80 HOURS" }) +
            $"\n<size=15>{(pt ? "saúde" : "health")} {HoursHealth[i]:+0;-0;0}/{(pt ? "sem" : "wk")}{(i == 0 ? (pt ? " · time −1%" : " · team −1%") : i == 2 ? (pt ? " · time +2%" : " · team +2%") : "")}</size>",
            i => { _hours = i; CeoCareer.Redraw(); });
        var salaryLocked = _salaryChanged != default && (Today - _salaryChanged).Days < 30;
        Choice(p, style, -40f, salaryLocked
                ? (pt ? $"SEU SALÁRIO (próxima mudança a partir de {_salaryChanged.AddDays(30):dd/MM})" : $"YOUR SALARY (next change from {_salaryChanged.AddDays(30):dd/MM})")
                : (pt ? "SEU SALÁRIO (pago pelo clube; a diretoria vê)" : "YOUR SALARY (paid by the club; the board sees it)"), _salaryLevel, i =>
            $"{(i == 0 ? "−50%" : i == 1 ? "NORMAL" : "+50%")} · {Money((long)Math.Round(_baseSalary * SalaryShare[i]))}\n<size=15>{(i == 0 ? (pt ? "diretoria +2" : "board +2") : i == 2 ? (pt ? "diretoria −4" : "board −4") : (pt ? "o que o contrato diz" : "as contracted"))}</size>",
            i =>
            {
                if (salaryLocked) return;
                var key = $"salary{i}";
                if (_armed != key) { _armed = key; CeoCareer.Redraw(); return; }
                _armed = "";
                SetSalary(i);
                CeoCareer.Redraw();
            }, salaryKey: true);

        var vacationLocked = _lastVacation != default && (Today - _lastVacation).Days < 30;
        for (var k = 0; k < Vacations.Length; k++)
        {
            var kind = k;
            var v = Vacations[k];
            var cost = (int)Math.Round(_baseSalary * v.Cost);
            var can = !vacationLocked && _wallet >= cost && _health < 100;
            var key = $"vac{k}";
            var label = vacationLocked
                ? (pt ? $"FÉRIAS A PARTIR DE {_lastVacation.AddDays(30):dd/MM}" : $"VACATION FROM {_lastVacation.AddDays(30):dd/MM}")
                : _armed == key ? (pt ? $"CONFIRMAR: {Money(cost)}?" : $"CONFIRM: {Money(cost)}?")
                : (pt ? $"FÉRIAS DE {v.Days} DIAS · {Money(cost)} · SAÚDE +{v.Health}" : $"{v.Days}-DAY VACATION · {Money(cost)} · HEALTH +{v.Health}");
            var b = Modal.Button(p, $"Vacation{k}", style, label, 17, !can ? Modal.OffButton : _armed == key ? Modal.ConfirmButton : Modal.GoButton,
                new Vector2(k == 0 ? -255f : 255f, -130f), new Vector2(490f, 44f), () =>
                {
                    if (_armed != key) { _armed = key; CeoCareer.Redraw(); return; }
                    _armed = "";
                    Vacation(kind);
                    CeoCareer.Redraw();
                });
            b.interactable = can;
        }

        if (_decisions.Count > 0)
        {
            var b = Modal.Button(p, "Pending", style, pt ? $"⚠  {_decisions.Count} DECISÃO(ÕES) PESSOAL(IS) ESPERANDO VOCÊ" : $"⚠  {_decisions.Count} PERSONAL DECISION(S) WAITING",
                18, Modal.ConfirmButton, new Vector2(0f, -205f), new Vector2(1000f, 50f), () => ShowDecision());
        }
        else if (_log.Count > 0)
        {
            Modal.Label(p, style, (pt ? "<b>Últimas movimentações:</b>   " : "<b>Latest moves:</b>   ") + string.Join("   ·   ", _log.Take(4).Select(l =>
                    $"{l.Date:dd/MM} {l.Text} <color={(l.Amount >= 0 ? "#4CD964" : "#FF5A4F")}>{(l.Amount >= 0 ? "+" : "")}{Money(l.Amount)}</color>")),
                16, Modal.Muted, TextAlignmentOptions.TopLeft, new Vector2(0f, -205f), new Vector2(1000f, 60f), false, wrap: true);
        }
    }

    static void Choice(Transform p, TMP_Text style, float y, string title, int selected, Func<int, string> label, Action<int> pick, bool salaryKey = false)
    {
        Modal.Label(p, style, title, 17, Modal.Accent, TextAlignmentOptions.Left, new Vector2(0f, y + 30f), new Vector2(1000f, 26f), true);
        for (var i = 0; i < 3; i++)
        {
            var index = i;
            var armed = salaryKey && _armed == $"salary{i}";
            var text = armed ? (UiKit.IsPortuguese() ? "CONFIRMAR?" : "CONFIRM?") : label(i);
            Modal.Button(p, $"Choice{y}_{i}", style, text, 17, armed ? Modal.ConfirmButton : i == selected ? Modal.GoButton : Modal.OffButton,
                new Vector2(-340f + i * 340f, y - 10f), new Vector2(320f, 50f), () => pick(index));
        }
    }

    static string Money(long v)
    {
        try { return StringUtils.ToDollarString((int)Math.Clamp(v, int.MinValue, int.MaxValue)); }
        catch { return $"${v:N0}"; }
    }

    static void Mail(DataTeam team, string subject, string body)
    {
        try
        {
            var cfo = DataStaffs.GetByRoleAndTeam(StaffRole.CFO, team.Id);
            var author = cfo != null ? EmailAuthorFactory.Create(cfo) : EmailAuthorFactory.CreateNews();
            var email = new DataEmail(author, true, new AcknowledgementContent());
            email = DataEmailBuilder.WithSubject(email, subject);
            email = DataEmailBuilder.WithBodyBeforeContent(email, body);
            DataEmails.Add(email);
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[Lifestyle] email: {e.Message}"); }
    }

    // ------------------------------------------------------------------ saved data

    sealed class Section : Sidecar.ISection
    {
        public string Name => "lifestyle";

        public void Load(JsonNode? data)
        {
            _started = false;
            _wallet = _baseSalary = _billsExtra = _deferred = 0;
            _salaryLevel = _life = _hours = 1;
            _health = 80;
            _lowestTold = 100;
            _tempPower = 1f;
            _billed = "";
            _lastWeek = _lastVacation = _salaryChanged = _tempPowerUntil = default;
            _baseAttributes.Clear();
            _log.Clear();
            _receivables.Clear();
            _decisions.Clear();
            _recent.Clear();
            _flags.Clear();
            _owned.Clear();
            _integrity = 70; _fraud = 0; _fraudTold = 0;
            _deals.Clear();
            _bonds.Clear();
            _promises.Clear();
            _bondTeam = "";
            _lastKinds.Clear();
            _seen.Clear();
            _armed = "";
            CloseDecision();
            if (data is not JsonObject o) return;
            LoadFlags(o);
            LoadBusinesses(o);
            LoadIntegrity(o);
            LoadBonds(o);
            LoadPromises(o);
            _started = o["started"]?.GetValue<bool>() ?? false;
            _wallet = o["wallet"]?.GetValue<int>() ?? 0;
            _baseSalary = o["baseSalary"]?.GetValue<int>() ?? 0;
            _salaryLevel = o["salaryLevel"]?.GetValue<int>() ?? 1;
            _life = o["life"]?.GetValue<int>() ?? 1;
            _hours = o["hours"]?.GetValue<int>() ?? 1;
            _health = o["health"]?.GetValue<int>() ?? 80;
            _lowestTold = o["lowestTold"]?.GetValue<int>() ?? 100;
            _billsExtra = o["billsExtra"]?.GetValue<int>() ?? 0;
            _deferred = o["deferred"]?.GetValue<int>() ?? 0;
            _tempPower = o["tempPower"]?.GetValue<float>() ?? 1f;
            _tempPowerUntil = Date(o["tempPowerUntil"]);
            _billed = o["billed"]?.GetValue<string>() ?? "";
            _lastWeek = Date(o["lastWeek"]);
            _lastVacation = Date(o["lastVacation"]);
            _salaryChanged = Date(o["salaryChanged"]);
            if (o["attributes"] is JsonObject a)
                foreach (var (k, v) in a)
                    if (Enum.TryParse<AttributeType>(k, out var type) && v != null) _baseAttributes[type] = v.GetValue<float>();
            if (o["log"] is JsonArray log)
                foreach (var x in log.OfType<JsonObject>())
                    _log.Add((Date(x["date"]), x["amount"]?.GetValue<int>() ?? 0, x["text"]?.GetValue<string>() ?? ""));
            if (o["receivables"] is JsonArray rec)
                foreach (var x in rec.OfType<JsonObject>())
                    _receivables.Add((Date(x["due"]), x["amount"]?.GetValue<int>() ?? 0, x["text"]?.GetValue<string>() ?? ""));
            if (o["decisions"] is JsonArray dec)
                foreach (var x in dec.OfType<JsonObject>())
                    _decisions.Add(new Decision
                    {
                        Id = x["id"]?.GetValue<string>() ?? "", Text = x["text"]?.GetValue<string>() ?? "",
                        A = x["a"]?.GetValue<int>() ?? 0, B = x["b"]?.GetValue<int>() ?? 0, Date = Date(x["date"]),
                    });
            if (o["recent"] is JsonObject recent)
                foreach (var (k, v) in recent)
                    _recent[k] = Date(v);
            if (o["seen"] is JsonArray seen)
                _seen.AddRange(seen.Select(x => x?.GetValue<string>() ?? "").Where(x => x != ""));
        }

        static DateTime Date(JsonNode? n) => DateTime.TryParse(n?.GetValue<string>(), out var d) ? d : default;

        public JsonNode? Save()
        {
            var attrs = new JsonObject();
            foreach (var (k, v) in _baseAttributes) attrs[k.ToString()] = v;
            var recent = new JsonObject();
            foreach (var (k, v) in _recent) recent[k] = v.ToString("yyyy-MM-dd");
            var o = new JsonObject
            {
                ["started"] = _started, ["wallet"] = _wallet, ["baseSalary"] = _baseSalary, ["salaryLevel"] = _salaryLevel,
                ["life"] = _life, ["hours"] = _hours, ["health"] = _health, ["lowestTold"] = _lowestTold, ["billed"] = _billed,
                ["billsExtra"] = _billsExtra, ["deferred"] = _deferred, ["tempPower"] = _tempPower,
                ["tempPowerUntil"] = _tempPowerUntil.ToString("yyyy-MM-dd"),
                ["lastWeek"] = _lastWeek.ToString("yyyy-MM-dd"), ["lastVacation"] = _lastVacation.ToString("yyyy-MM-dd"),
                ["salaryChanged"] = _salaryChanged.ToString("yyyy-MM-dd"), ["attributes"] = attrs, ["recent"] = recent,
                ["log"] = new JsonArray(_log.Select(l => (JsonNode)new JsonObject
                {
                    ["date"] = l.Date.ToString("yyyy-MM-dd"), ["amount"] = l.Amount, ["text"] = l.Text,
                }).ToArray()),
                ["receivables"] = new JsonArray(_receivables.Select(r => (JsonNode)new JsonObject
                {
                    ["due"] = r.Due.ToString("yyyy-MM-dd"), ["amount"] = r.Amount, ["text"] = r.Text,
                }).ToArray()),
                ["decisions"] = new JsonArray(_decisions.Select(x => (JsonNode)new JsonObject
                {
                    ["id"] = x.Id, ["text"] = x.Text, ["a"] = x.A, ["b"] = x.B, ["date"] = x.Date.ToString("yyyy-MM-dd"),
                }).ToArray()),
                ["seen"] = new JsonArray(_seen.Select(x => (JsonNode)x).ToArray()),
                ["flags"] = SaveFlags(),
                ["businesses"] = SaveBusinesses(),
            };
            SaveIntegrity(o);
            SaveBonds(o);
            SavePromises(o);
            return o;
        }
    }
}
