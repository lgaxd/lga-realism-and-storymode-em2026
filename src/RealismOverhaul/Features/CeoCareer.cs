using System.Text.Json.Nodes;
using HarmonyLib;
using Il2CppInterop.Runtime;
using RealismOverhaul.Infrastructure;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace RealismOverhaul.Features;

/// The CEO's job. The board's confidence (0-100%, 60% on arrival) is reviewed on the 1st of each
/// month: the world ranking against the board's target (the club's ranking when the CEO arrived,
/// moved halfway to the current one each January), titles and finals of the month, a negative
/// balance and overdue bank installments. Below 45% the board complains, below 25% it gives an
/// ultimatum, and at 10% or less (after four months in charge) the CEO is fired. The game's own
/// dismissals (long inactivity, bankruptcy) fire the CEO the same way instead of ending the career.
///
/// A fired CEO gets offers from clubs a little below the old one and must take one to go on;
/// a CEO the board loves (75%+, nine months in charge) may be approached by a bigger club. Taking
/// a job moves the CEO (the other club's CEO takes the empty chair), gives the new club's budgets
/// to the org's purse, and reloads the screens. Everything is on a BOARD button in Finances.
public static class CeoCareer
{
    const int StartConfidence = 60, FireAt = 10, UltimatumAt = 25, ConcernAt = 45, PraiseAt = 80, PoachAt = 75;
    const int GraceMonths = 4, PoachMinMonths = 9;

    sealed class JobOffer
    {
        public string Team = "";
        public DateTime Expires;
        public bool Poach;
    }

    sealed record Stint(string Team, string Name, DateTime From, DateTime To, string How);

    /// The same club, the same months, the same ending: one stint, even if the days differ.
    static bool SameStint(Stint a, Stint b) =>
        a.Name == b.Name && a.How == b.How && a.From.ToString("yyyy-MM") == b.From.ToString("yyyy-MM") && a.To.ToString("yyyy-MM") == b.To.ToString("yyyy-MM");

    static int _confidence = StartConfidence, _target, _lowestTold = 100;
    static bool _toldHigh, _unemployed;
    static DateTime _hired;
    static string _team = "", _reviewed = "", _firedReason = "";
    static List<string> _lastReasons = new();
    static readonly List<JobOffer> _offers = new();
    static readonly List<Stint> _history = new();

    public static void Apply(Harmony harmony)
    {
        Sidecar.Register(new Section());
        Sidecar.Apply(harmony);
        Il2CppInterop.Runtime.Injection.ClassInjector.RegisterTypeInIl2Cpp<CeoContinueBehaviour>();
        harmony.PatchAll(typeof(CeoCareer));
        Plugin.Log.LogInfo("[CeoCareer] patches applied");
    }

    static DateTime Today
    {
        get { var d = GlobalValues.CurrentDate; return new DateTime(d.Year, d.Month, d.Day); }
    }

    static bool Pt => UiKit.IsPortuguese();

    static int Rank(DataTeam team)
    {
        try { return Vrs.WorldRank(team); } catch { return 999; }
    }

    static int MonthsIn => (Today.Year - _hired.Year) * 12 + Today.Month - _hired.Month;

    // ------------------------------------------------------------------ day by day

    [HarmonyPatch(typeof(CalendarController), nameof(CalendarController.NextDayDate)), HarmonyPostfix]
    static void Daily()
    {
        try
        {
            var team = GlobalValues.DataTeam;
            if (team == null || team.IsAcademy) return;
            var today = Today;
            if (_team != team.Id) StartJob(team, _team == "" ? CareerStart(today) : today);
            _offers.RemoveAll(o => o.Poach && o.Expires < today);

            if (Plugin.Flags.CeoTestFiring.Value)
            {
                Plugin.Flags.CeoTestFiring.Value = false;
                Fire(team, Pt ? "teste de demissão pedido na configuração" : "a test dismissal asked for in the config");
                return;
            }
            var month = today.ToString("yyyy-MM");
            if (month == _reviewed || _unemployed) return;
            _reviewed = month;
            if (MonthsIn >= 1) Review(team, today);
        }
        catch (Exception e) { Plugin.Log.LogError($"[CeoCareer] {e}"); }
    }

    /// For a career that began before this feature: the CEO has been in charge since its start.
    static DateTime CareerStart(DateTime today)
    {
        try { var s = GlobalValues.StartGameDate; var d = new DateTime(s.Year, s.Month, s.Day); return d > today || d.Year < 1990 ? today : d; }
        catch { return today; }
    }

    static void StartJob(DataTeam team, DateTime today)
    {
        _team = team.Id;
        _hired = today;
        _target = Math.Max(1, Rank(team));
        _confidence = StartConfidence;
        _reviewed = today.ToString("yyyy-MM");
        _lowestTold = 100;
        _toldHigh = false;
        _unemployed = false;
        _firedReason = "";
        _lastReasons = new List<string>();
        _offers.Clear();
        Plugin.Log.LogInfo($"[CeoCareer] in charge of {team.Name} from {today:yyyy-MM-dd}; target top {_target}");
    }

    // ------------------------------------------------------------------ the monthly review

    static void Review(DataTeam team, DateTime today)
    {
        var pt = Pt;
        var items = new List<(int Delta, string Text)>();
        var rank = Rank(team);
        if (rank <= _target)
            items.Add((3, pt ? $"Ranking mundial: {rank}º, dentro da meta (top {_target})" : $"World ranking: #{rank}, within the target (top {_target})"));
        else if (rank <= _target * 1.3 + 2)
            items.Add((0, pt ? $"Ranking mundial: {rank}º, perto da meta (top {_target})" : $"World ranking: #{rank}, close to the target (top {_target})"));
        else if (rank <= _target * 2 + 5)
            items.Add((-4, pt ? $"Ranking mundial: {rank}º, abaixo da meta (top {_target})" : $"World ranking: #{rank}, below the target (top {_target})"));
        else
            items.Add((-7, pt ? $"Ranking mundial: {rank}º, muito abaixo da meta (top {_target})" : $"World ranking: #{rank}, far below the target (top {_target})"));

        foreach (var r in SponsorTiers.ResultsBetween(team.Id, today.AddMonths(-1), today))
        {
            if (r.Place == 1)
                items.Add((r.Level >= 3 ? 12 : r.Level == 2 ? 7 : 4, pt ? $"Título: {r.Event}" : $"Title: {r.Event}"));
            else if (r.Place == 2)
                items.Add((r.Level >= 3 ? 5 : 2, pt ? $"Final: {r.Event}" : $"Final: {r.Event}"));
            else if (r.Place <= 4 && r.Level >= 3)
                items.Add((2, pt ? $"Semifinal: {r.Event}" : $"Semi-final: {r.Event}"));
        }

        try
        {
            if (DataFinances.Club is { } ledger && ledger.TotalBudget < 0)
                items.Add((-6, pt ? "Caixa do clube negativo" : "The club's balance is negative"));
        }
        catch { }
        if (BankLoans.Behind) items.Add((-4, pt ? "Parcelas do banco atrasadas" : "Bank installments overdue"));

        var months = MonthsIn;
        if (months < GraceMonths)
            items = items.Select(i => (i.Delta < 0 ? i.Delta / 2 : i.Delta, i.Text)).ToList();
        var delta = items.Sum(i => i.Delta);
        var before = _confidence;
        _confidence = Math.Clamp(_confidence + delta, 0, 100);
        _lastReasons = items.Select(i => $"{(i.Delta > 0 ? "<color=#4CD964>+" : i.Delta < 0 ? "<color=#FF5A4F>" : "<color=#AEB8CC>±")}{i.Delta}</color>  {i.Text}").ToList();
        Plugin.Log.LogInfo($"[CeoCareer] review {today:yyyy-MM}: {before}% -> {_confidence}% ({string.Join("; ", items.Select(i => $"{i.Delta:+0;-0;0} {i.Text}"))})");

        if (today.Month == 1)
        {
            var old = _target;
            _target = Math.Max(1, (int)Math.Round((_target + Math.Min(rank, 300)) / 2.0));
            Mail(team, pt ? $"Meta da temporada: top {_target}" : $"This season's target: top {_target}",
                pt ? $"A diretoria revisou a meta para a nova temporada: terminar entre os {_target} primeiros do ranking mundial (era top {old}; hoje somos {rank}º)."
                   : $"The board has set the new season's target: finish in the top {_target} of the world ranking (it was top {old}; we are #{rank} today).");
        }

        if (months >= GraceMonths && _confidence <= FireAt)
        {
            Fire(team, pt ? "os resultados ficaram muito abaixo da meta da diretoria" : "results fell far below the board's target");
            return;
        }
        if (_confidence >= 60) _lowestTold = 100;
        if (_confidence < UltimatumAt && _lowestTold > UltimatumAt)
        {
            _lowestTold = UltimatumAt;
            Mail(team, pt ? "Ultimato da diretoria" : "The board's ultimatum",
                pt ? $"A confiança da diretoria em você caiu para {_confidence}%. Ou os resultados melhoram nos próximos meses, ou vamos procurar outro CEO."
                   : $"The board's confidence in you is down to {_confidence}%. Either results improve in the coming months or we will look for another CEO.");
        }
        else if (_confidence < ConcernAt && _lowestTold > ConcernAt)
        {
            _lowestTold = ConcernAt;
            Mail(team, pt ? "A diretoria está preocupada" : "The board is concerned",
                pt ? $"A confiança da diretoria está em {_confidence}%. A meta é o top {_target} do ranking mundial e hoje somos {rank}º."
                   : $"The board's confidence is at {_confidence}%. The target is the top {_target} of the world ranking and we are #{rank} today.");
        }
        if (_confidence < 65) _toldHigh = false;
        if (_confidence >= PraiseAt && !_toldHigh)
        {
            _toldHigh = true;
            Mail(team, pt ? "A diretoria está muito satisfeita" : "The board is delighted",
                pt ? $"Confiança em {_confidence}%: a diretoria está muito satisfeita com o seu trabalho. O mercado também está de olho em você."
                   : $"Confidence at {_confidence}%: the board is delighted with your work. Other clubs have noticed too.");
        }

        if (_confidence >= PoachAt && months >= PoachMinMonths && !_offers.Any(o => o.Poach) && Roll(today, "poach") < 0.2)
            MakePoachOffer(team, today);
    }

    static double Roll(DateTime day, string what)
    {
        var h = 2166136261u;
        foreach (var c in $"{GlobalValues.WorldSeed}|{day:yyyyMMdd}|{what}") h = (h ^ c) * 16777619u;
        return (h % 100000) / 100000.0;
    }

    // ------------------------------------------------------------------ fired, and the offers

    static void Fire(DataTeam team, string reason)
    {
        if (_unemployed) return;
        var today = Today;
        _unemployed = true;
        _firedReason = reason;
        _offers.Clear();
        foreach (var t in Candidates(team, poach: false, 3))
            _offers.Add(new JobOffer { Team = t.Id });
        var names = string.Join(", ", _offers.Select(o => DataTeams.Get(o.Team)?.Name ?? o.Team));
        Plugin.Log.LogInfo($"[CeoCareer] fired by {team.Name}: {reason}; offers from {names}");
        var pt = Pt;
        Mail(team, pt ? "Você foi demitido" : "You have been dismissed",
            pt ? $"A diretoria decidiu encerrar o seu trabalho como CEO: {reason}.\n\nO mercado não esqueceu de você: {names} querem conversar. Clique em CONTINUAR (ou em DIRETORIA, nas Finanças) para escolher o próximo clube."
               : $"The board has decided to end your time as CEO: {reason}.\n\nThe market hasn't forgotten you: {names} want to talk. Click CONTINUE (or BOARD, in Finances) to choose your next club.");
    }

    static void MakePoachOffer(DataTeam team, DateTime today)
    {
        var pick = Candidates(team, poach: true, 1).FirstOrDefault();
        if (pick == null) return;
        _offers.Add(new JobOffer { Team = pick.Id, Poach = true, Expires = today.AddDays(30) });
        Plugin.Log.LogInfo($"[CeoCareer] {pick.Name} wants the CEO of {team.Name}");
        var pt = Pt;
        Mail(team, pt ? $"{pick.Name} quer você como CEO" : $"{pick.Name} want you as CEO",
            pt ? $"A diretoria do {pick.Name} ({Rank(pick)}º no ranking mundial) quer você no comando. A proposta vale até {today.AddDays(30):dd/MM/yyyy}; veja em Finanças > DIRETORIA."
               : $"The board of {pick.Name} (#{Rank(pick)} in the world ranking) want you in charge. The offer stands until {today.AddDays(30):dd/MM/yyyy}; see Finances > BOARD.");
    }

    /// Clubs that would hire this CEO: a little below the old club after a dismissal, a little
    /// above it when approaching a successful one.
    static List<DataTeam> Candidates(DataTeam from, bool poach, int count)
    {
        var rank0 = Math.Min(Rank(from), 400);
        var all = new List<(DataTeam Team, int Rank)>();
        var teams = DataTeams.List;
        var n = teams.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<DataTeam>>().Count;
        for (var i = 0; i < n; i++)
        {
            var t = teams[i];
            if (t == null || t.IsDisbanded || t.IsAcademy || t.Id == from.Id || t.MainSquad == null || t.MainSquad.Count < 5) continue;
            all.Add((t, Rank(t)));
        }
        IEnumerable<(DataTeam Team, int Rank)> pool;
        if (poach)
            pool = all.Where(x => x.Rank < rank0 - 2 && x.Rank >= rank0 - 30);
        else
        {
            pool = all.Where(x => x.Rank >= rank0 + 3 && x.Rank <= rank0 + 70).OrderBy(x => Math.Abs(x.Rank - (rank0 + 20))).Take(8).ToList();
            if (pool.Count() < count) pool = all.Where(x => x.Rank > rank0).OrderBy(x => x.Rank).Take(8).ToList();
            if (pool.Count() < count) pool = all.OrderBy(x => Math.Abs(x.Rank - rank0)).Take(8).ToList();
        }
        var today = Today;
        return pool.OrderBy(x => Roll(today, x.Team.Id)).Take(count).Select(x => x.Team).ToList();
    }

    // ------------------------------------------------------------------ changing clubs

    /// The game keeps one Status per sponsor, meant for the player's club: ContractSigned shows
    /// FIRE instead of OFFER. The club's sponsor list is the truth; after a change of club the
    /// new club's sponsors become "signed" and the old club's become available again.
    internal static void SyncSponsors(DataTeam? team)
    {
        if (team == null || team.IsAcademy) return;
        try
        {
            var mine = new HashSet<string>();
            var ids = team.SponsorList;
            for (var i = 0; ids != null && i < ids.Count; i++) mine.Add(ids[i]);
            var list = DataSponsors.List;
            if (list == null) return;
            var n = list.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<DataSponsor>>().Count;
            int signed = 0, freed = 0;
            for (var i = 0; i < n; i++)
            {
                var s = list[i];
                if (s == null) continue;
                if (mine.Contains(s.Id))
                {
                    if (s.Status == SponsorStatus.ContractSigned) continue;
                    s.Status = SponsorStatus.ContractSigned;
                    if (!s._isQuestsInitialized) s.InitializeQuest();
                    signed++;
                }
                else if (s.Status == SponsorStatus.ContractSigned)
                {
                    s.Status = SponsorStatus.Available;
                    freed++;
                }
            }
            if (signed + freed > 0) Plugin.Log.LogInfo($"[CeoCareer] sponsors of {team.Name}: {signed} marked as signed, {freed} from the old club available again");
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[CeoCareer] sponsors: {e.Message}"); }
    }

    [HarmonyPatch(typeof(ChooseOfSponsors), nameof(ChooseOfSponsors.OnEnable)), HarmonyPrefix]
    static void SponsorsScreenPrefix() => SyncSponsors(GlobalValues.DataTeam);

    static void Switch(DataTeam to)
    {
        var old = GlobalValues.DataTeam;
        if (old == null || to == null || old.Id == to.Id) return;
        var today = Today;
        var pt = Pt;
        var resigned = !_unemployed;
        Plugin.Log.LogInfo($"[CeoCareer] moving from {old.Name} to {to.Name}; their budgets T{to.TransferBudget} O{to.OperationalBudget} W{to.WageBudget} M{to.MarketingBudget} start {to.StartBudget}");

        // The org's purse goes back to the old club's books, for the AI to run it.
        var ledger = DataFinances.Club;
        if (ledger != null)
        {
            old.TransferBudget = Math.Max(0, ledger.TransferBudget + Math.Max(0, ledger.UnlocatedBudget));
            old.OperationalBudget = Math.Max(0, ledger.OperationalBudget);
            old.WageBudget = Math.Max(0, ledger.WageBudget);
            old.MarketingBudget = Math.Max(0, ledger.MarketingBudget);
        }

        // The chairs: our CEO moves, theirs takes the empty one.
        var ceo = DataStaffs.GetMyStaffByRole(StaffRole.CEO);
        var theirs = DataStaffs.GetByRoleAndTeam(StaffRole.CEO, to.Id);
        if (ceo != null) old.RemoveUser(ceo);
        if (theirs != null && (ceo == null || theirs.Id != ceo.Id))
        {
            to.RemoveUser(theirs);
            old.AddUser(theirs);
        }
        if (ceo != null)
        {
            to.AddUser(ceo);
            try
            {
                ceo.Contract?.AddDeparture(old.Id, resigned ? DepartureReason.None : DepartureReason.ReleasedByClub);
                if (ceo.Contract != null)
                {
                    ceo.Contract.StartDate = GlobalValues.CurrentDate;
                    ceo.Contract.EndDate = GlobalValues.CurrentDate.AddYears(2);
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning($"[CeoCareer] contract: {e.Message}"); }
        }

        GlobalValues.SetTeam(to);

        // New books: the new club's budgets.
        if (ledger != null)
        {
            ledger.Transactions?.Clear();
            DataFinances.TransferBudget = Math.Max(0, to.TransferBudget);
            DataFinances.OperationalBudget = Math.Max(0, to.OperationalBudget);
            DataFinances.WageBudget = Math.Max(0, to.WageBudget);
            DataFinances.MarketingBudget = Math.Max(0, to.MarketingBudget);
            DataFinances.UnlocatedBudget = 0;
        }
        try { DataFinances.Academy?.ZeroAllBaskets(); } catch { }

        var stint = new Stint(old.Id, old.Name, _hired, today, resigned ? "left" : "fired");
        if (!_history.Any(h => SameStint(h, stint))) _history.Add(stint);
        StartJob(to, today);
        SyncSponsors(to);
        Mail(to, pt ? $"Bem-vindo ao {to.Name}" : $"Welcome to {to.Name}",
            pt ? $"A diretoria do {to.Name} dá as boas-vindas ao novo CEO. A meta é o top {_target} do ranking mundial. O orçamento do clube já está nas Finanças."
               : $"The board of {to.Name} welcomes its new CEO. The target is the top {_target} of the world ranking. The club's budget is in Finances.");
        Plugin.Log.LogInfo($"[CeoCareer] now CEO of {to.Name}; purse {ledger?.TotalBudget}");

        ClosePanel();
        // Reloading the screens in place leaves the game half set up; instead, as a player would:
        // save, go to the main menu and continue the save from there.
        try
        {
            SlotController.AutoSave();
            SaveWriter.WaitForPendingSave();
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[CeoCareer] save: {e.Message}"); }
        try
        {
            CeoContinueBehaviour.Arm();
            SceneController.Instance.LoadScene(GameState.MainMenu, null);
        }
        catch (Exception e)
        {
            CeoContinueBehaviour.Disarm();
            Plugin.Log.LogError($"[CeoCareer] to the menu: {e}");
        }
    }

    // ------------------------------------------------------------------ the game's own dismissals

    [HarmonyPatch(typeof(InactivityEventEngine), nameof(InactivityEventEngine.EndCareer)), HarmonyPrefix]
    static bool InactivityPrefix()
    {
        try
        {
            if (GlobalValues.DataTeam is not { } team) return true;
            Fire(team, Pt ? "o clube ficou tempo demais sem jogar partidas oficiais" : "the club went too long without official matches");
            return false;
        }
        catch (Exception e) { Plugin.Log.LogError($"[CeoCareer] inactivity: {e}"); return true; }
    }

    [HarmonyPatch(typeof(BankruptcyEventEngine), nameof(BankruptcyEventEngine.EndCareer)), HarmonyPrefix]
    static bool BankruptcyPrefix()
    {
        try
        {
            if (GlobalValues.DataTeam is not { } team) return true;
            Fire(team, Pt ? "o clube ficou tempo demais no vermelho" : "the club stayed in the red for too long");
            return false;
        }
        catch (Exception e) { Plugin.Log.LogError($"[CeoCareer] bankruptcy: {e}"); return true; }
    }

    /// No days pass without a club: CONTINUE opens the offers.
    [HarmonyPatch(typeof(CalendarController), nameof(CalendarController.ClickContinue)), HarmonyPrefix]
    static bool ContinuePrefix(CalendarController __instance)
    {
        if (!_unemployed) return true;
        OpenPanel(__instance);
        return false;
    }

    // ------------------------------------------------------------------ the BOARD button

    /// Other parts of the CEO's life add their own tabs to the panel.
    public sealed record Tab(string Id, Func<bool, string> Title, Action<Transform, TMP_Text, bool> Draw);

    static readonly List<Tab> _tabs = new();
    static string _tab = "board";

    public static void AddTab(Tab tab) => _tabs.Add(tab);

    /// Draws the panel again (after a choice in a tab).
    public static void Redraw()
    {
        if (_modal != null && !_modal.WasCollected) OpenPanel(_hint);
    }

    /// Opens the CEO panel on one of its tabs (from anywhere in the game).
    public static void Open(string tab)
    {
        _tab = tab;
        _armed = -1;
        OpenPanel(_window != null && !_window.WasCollected ? _window : null);
    }

    public static bool PanelOpen => _modal != null && !_modal.WasCollected;

    public static int Confidence => _confidence;

    public static bool Employed => !_unemployed;

    /// The board reacts at once to something the CEO did; it shows in the last review.
    public static void Nudge(int delta, string text)
    {
        _confidence = Math.Clamp(_confidence + delta, 0, 100);
        _lastReasons.Insert(0, $"{(delta > 0 ? "<color=#4CD964>+" : "<color=#FF5A4F>")}{delta}</color>  {text}");
        Plugin.Log.LogInfo($"[CeoCareer] {delta:+0;-0} {text} -> {_confidence}%");
    }

    static FinancesWindow? _window;
    static Button? _button;
    static TMP_Text? _label;
    static GameObject? _modal;
    static int _armed = -1;

    [HarmonyPatch(typeof(FinancesWindow), nameof(FinancesWindow.Renew)), HarmonyPostfix, HarmonyPriority(Priority.Low)]
    static void RenewPostfix(FinancesWindow __instance)
    {
        try
        {
            if (_window != __instance || _button == null || _button.WasCollected)
            {
                _window = __instance;
                var club = __instance._clubSide;
                if (club == null || club.WasCollected) return;
                var cr = club.GetComponent<RectTransform>();
                var academy = __instance._academySide;
                var ar = academy != null && !academy.WasCollected ? academy.GetComponent<RectTransform>() : null;
                var width = cr.sizeDelta.x;
                var step = ar != null && Math.Abs(ar.anchoredPosition.x - cr.anchoredPosition.x) > 1f ? ar.anchoredPosition.x - cr.anchoredPosition.x : width + 8f;
                var gap = step - width;
                var x = (ar ?? cr).anchoredPosition.x + step + (Plugin.Flags.BankLoans.Value ? width * 1.75f + gap : 0f);
                _button = __instance.BandSegment("RealismOverhaul.Board", Caption(), x, width * 1.5f, out var label);
                _label = label;
                _button.onClick.AddListener(DelegateSupport.ConvertDelegate<UnityAction>(new Action(() => { _armed = -1; OpenPanel(_window); })));
            }
            if (_label != null)
            {
                FinancesWindow.PaintSegment(_button!, _label, false);
                _label.text = Caption();
            }
        }
        catch (Exception e) { Plugin.Log.LogError($"[CeoCareer] window: {e}"); }
    }

    static string Hex(int confidence) => confidence >= 60 ? "#4CD964" : confidence >= ConcernAt ? "#FFC83D" : "#FF5A4F";

    static string Caption()
    {
        var pt = Pt;
        if (_unemployed) return pt ? "<color=#FF5A4F>CEO · DEMITIDO</color>" : "<color=#FF5A4F>CEO · DISMISSED</color>";
        var offers = _offers.Count > 0 ? (pt ? " · PROPOSTA" : " · OFFER") : "";
        return $"CEO · <color={Hex(_confidence)}>{_confidence}%</color>{offers}";
    }

    static Component? _hint;

    static void DestroyPanel()
    {
        if (_modal != null && !_modal.WasCollected) UnityEngine.Object.Destroy(_modal);
        _modal = null;
    }

    static void ClosePanel()
    {
        DestroyPanel();
        _armed = -1;
    }

    static void OpenPanel(Component? hint)
    {
        try
        {
            DestroyPanel();
            _hint = hint ?? _hint;
            var team = GlobalValues.DataTeam;
            var style = Modal.Font(_window != null && !_window.WasCollected ? _window._totalBalanceText : hint);
            if (team == null || style == null) return;
            var opened = Modal.Open(hint ?? _window, "RealismOverhaul.BoardPanel", new Vector2(1080f, 760f), ClosePanel);
            if (opened is not { } o) return;
            _modal = o.Overlay;
            var p = o.Panel;
            var pt = Pt;

            if (_unemployed)
            {
                Modal.Label(p, style, pt ? "VOCÊ FOI DEMITIDO" : "YOU HAVE BEEN DISMISSED", 34, Modal.Bad, TextAlignmentOptions.Left, new Vector2(-20f, 330f), new Vector2(1000f, 48f), true);
                Modal.Label(p, style, pt ? $"O {team.Name} encerrou o seu trabalho: {_firedReason}. Escolha o próximo clube para continuar a carreira."
                        : $"{team.Name} ended your time as CEO: {_firedReason}. Choose your next club to go on.",
                    20, Modal.Muted, TextAlignmentOptions.TopLeft, new Vector2(0f, 268f), new Vector2(1000f, 60f), false, wrap: true);
                Offers(p, style, 60f, pt);
            }
            else
            {
                Modal.Label(p, style, $"CEO · {team.Name.ToUpperInvariant()}", 34, UnityEngine.Color.white, TextAlignmentOptions.Left, new Vector2(-20f, 330f), new Vector2(1000f, 48f), true);
                var tabs = new List<(string Id, string Title)> { ("board", pt ? "DIRETORIA" : "BOARD") };
                tabs.AddRange(_tabs.Select(t => (t.Id, t.Title(pt))));
                if (tabs.All(t => t.Id != _tab)) _tab = "board";
                // The tabs share the panel's width (1040 of its 1080), however many features add one.
                var step = Math.Min(210f, 1040f / tabs.Count);
                var font = step >= 200f ? 18 : step >= 170f ? 16 : 14;
                for (var i = 0; i < tabs.Count; i++)
                {
                    var id = tabs[i].Id;
                    Modal.Button(p, $"Tab{i}", style, tabs[i].Title, font, id == _tab ? Modal.Accent * new UnityEngine.Color(0.55f, 0.55f, 0.55f, 1f) : Modal.OffButton,
                        new Vector2(-520f + step * (i + 0.5f), 280f), new Vector2(step - 10f, 40f), () => { _tab = id; _armed = -1; OpenPanel(_hint); });
                }
                var body = UiKit.Rect(p, "Body", Modal.Mid, Modal.Mid, Modal.Mid, new Vector2(0f, -45f), Vector2.zero);
                if (_tab == "board")
                {
                    Board(body, style, team, pt);
                    if (_offers.Count > 0) Offers(body, style, -135f, pt);
                }
                else
                    _tabs.First(t => t.Id == _tab).Draw(body, style, pt);
            }
            Modal.Button(p, "Close", style, pt ? "FECHAR" : "CLOSE", 18, Modal.OffButton, new Vector2(465f, 332f), new Vector2(110f, 40f), ClosePanel);

            if (_history.Count > 0)
                Modal.Label(p, style, (pt ? "<b>Carreira:</b> " : "<b>Career:</b> ") + string.Join("   ·   ", _history.Select(h =>
                        $"{h.Name} ({h.From:MM/yyyy}–{h.To:MM/yyyy}, {(h.How == "fired" ? (pt ? "demitido" : "dismissed") : (pt ? "saiu" : "left"))})")),
                    16, Modal.Muted, TextAlignmentOptions.Left, new Vector2(0f, -355f), new Vector2(1000f, 26f), false);
        }
        catch (Exception e) { Plugin.Log.LogError($"[CeoCareer] panel: {e}"); }
    }

    static void Board(Transform p, TMP_Text style, DataTeam team, bool pt)
    {
        var rank = Rank(team);
        var color = _confidence >= 60 ? Modal.Good : _confidence >= ConcernAt ? Modal.Warn : Modal.Bad;
        Modal.Label(p, style, pt ? "CONFIANÇA DA DIRETORIA" : "BOARD CONFIDENCE", 19, Modal.Muted, TextAlignmentOptions.Left, new Vector2(-20f, 280f), new Vector2(1000f, 30f), true);
        Modal.Label(p, style, $"{_confidence}%", 56, color, TextAlignmentOptions.Left, new Vector2(-20f, 228f), new Vector2(1000f, 80f), true);
        UiKit.Image(p, "Bar", Modal.CardColor, Modal.Mid, Modal.Mid, Modal.Mid, new Vector2(0f, 180f), new Vector2(1000f, 18f));
        UiKit.Image(p, "Fill", color, Modal.Mid, Modal.Mid, new Vector2(0f, 0.5f), new Vector2(-500f, 180f), new Vector2(10f * _confidence, 18f));
        foreach (var mark in new[] { FireAt, UltimatumAt, ConcernAt })
            UiKit.Image(p, "Mark", new UnityEngine.Color(1f, 1f, 1f, 0.5f), Modal.Mid, Modal.Mid, Modal.Mid, new Vector2(-500f + 10f * mark, 180f), new Vector2(2f, 26f));
        Modal.Label(p, style, pt
                ? $"Meta: top {_target} do ranking mundial   ·   hoje: {rank}º   ·   no cargo desde {_hired:MM/yyyy}"
                : $"Target: top {_target} of the world ranking   ·   today: #{rank}   ·   in charge since {_hired:MM/yyyy}",
            19, UnityEngine.Color.white, TextAlignmentOptions.Left, new Vector2(-20f, 148f), new Vector2(1000f, 30f), false);

        var title = _lastReasons.Count == 0
            ? (pt ? "A primeira avaliação será no dia 1º do mês que vem." : "The first review is on the 1st of next month.")
            : (pt ? $"<b>Última avaliação ({_reviewed}):</b>" : $"<b>Last review ({_reviewed}):</b>");
        var lines = _offers.Count > 0 ? _lastReasons.Take(2) : _lastReasons.Take(6);
        Modal.Label(p, style, title + "\n" + string.Join("\n", lines), 19, UnityEngine.Color.white, TextAlignmentOptions.TopLeft,
            new Vector2(0f, _offers.Count > 0 ? 70f : 20f), new Vector2(1000f, _offers.Count > 0 ? 70f : 220f), false, wrap: true, spacing: 10f);

        if (_offers.Count == 0)
            Modal.Label(p, style, pt
                    ? "<b>Como funciona.</b> A diretoria avalia todo dia 1º: o ranking contra a meta, títulos e finais do mês, o caixa e o banco. Abaixo de 45% ela cobra; abaixo de 25% dá um ultimato; em 10% ou menos (depois de 4 meses no cargo) você é demitido e recebe propostas de clubes menores. Acima de 75%, clubes maiores podem querer você."
                    : "<b>How it works.</b> The board reviews on the 1st of each month: the ranking against the target, the month's titles and finals, the balance and the bank. Below 45% it complains; below 25% it gives an ultimatum; at 10% or less (after 4 months in charge) you are dismissed and get offers from smaller clubs. Above 75%, bigger clubs may want you.",
                17, Modal.Muted, TextAlignmentOptions.TopLeft, new Vector2(0f, -250f), new Vector2(1000f, 110f), false, wrap: true);
    }

    static void Offers(Transform p, TMP_Text style, float y, bool pt)
    {
        var offers = _offers.Select(o => (Offer: o, Team: DataTeams.Get(o.Team))).Where(x => x.Team != null).ToList();
        Modal.Label(p, style, pt ? (_unemployed ? "PROPOSTAS" : "PROPOSTA DE OUTRO CLUBE") : (_unemployed ? "OFFERS" : "AN OFFER FROM ANOTHER CLUB"),
            19, Modal.Accent, TextAlignmentOptions.Left, new Vector2(-20f, y + 160f), new Vector2(1000f, 30f), true);
        for (var i = 0; i < offers.Count; i++)
        {
            var (offer, team) = offers[i];
            var index = i;
            var x = (i - (offers.Count - 1) / 2f) * 340f;
            var card = UiKit.Image(p, $"Job{i}", Modal.CardColor, Modal.Mid, Modal.Mid, Modal.Mid, new Vector2(x, y), new Vector2(316f, 290f)).transform;
            UiKit.Image(card, "Top", Modal.Accent, Modal.Mid, Modal.Mid, Modal.Mid, new Vector2(0f, 143f), new Vector2(316f, 3f));
            var rank = Rank(team!);
            var budget = (long)team!.TransferBudget + team.OperationalBudget + team.WageBudget + team.MarketingBudget;
            Modal.Label(card, style, team.Name, 26, UnityEngine.Color.white, TextAlignmentOptions.Center, new Vector2(0f, 105f), new Vector2(300f, 40f), true);
            Modal.Label(card, style, pt
                    ? $"{rank}º no ranking mundial\n{team.Country}\nOrçamento: <b>{Money(budget)}</b>\nMeta da diretoria: <b>top {Math.Max(1, rank)}</b>" + (offer.Poach ? $"\n<color=#FFC83D>Vale até {offer.Expires:dd/MM}</color>" : "")
                    : $"#{rank} in the world ranking\n{team.Country}\nBudget: <b>{Money(budget)}</b>\nBoard target: <b>top {Math.Max(1, rank)}</b>" + (offer.Poach ? $"\n<color=#FFC83D>Until {offer.Expires:dd/MM}</color>" : ""),
                19, UnityEngine.Color.white, TextAlignmentOptions.Top, new Vector2(0f, 5f), new Vector2(296f, 150f), false, wrap: true, spacing: 8f);
            var armed = _armed == index;
            Modal.Button(card, "Take", style, armed ? (pt ? "CONFIRMAR?" : "CONFIRM?") : offer.Poach ? (pt ? "ACEITAR E SAIR" : "ACCEPT AND LEAVE") : (pt ? "ASSUMIR O CLUBE" : "TAKE THE JOB"),
                20, armed ? Modal.ConfirmButton : Modal.GoButton, new Vector2(0f, -112f), new Vector2(270f, 52f), () =>
                {
                    if (_armed != index) { _armed = index; OpenPanel(_hint); return; }
                    Switch(team);
                });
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
            var email = new DataEmail(EmailAuthorFactory.CreateNews(), true, new AcknowledgementContent());
            email = DataEmailBuilder.WithSubject(email, subject);
            email = DataEmailBuilder.WithBodyBeforeContent(email, body);
            DataEmails.Add(email);
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[CeoCareer] email: {e.Message}"); }
    }

    // ------------------------------------------------------------------ saved data

    sealed class Section : Sidecar.ISection
    {
        public string Name => "ceo";

        public void Load(JsonNode? data)
        {
            _team = "";
            _reviewed = "";
            _confidence = StartConfidence;
            _target = 0;
            _lowestTold = 100;
            _toldHigh = false;
            _unemployed = false;
            _firedReason = "";
            _lastReasons = new List<string>();
            _offers.Clear();
            _history.Clear();
            ClosePanel();
            if (data is not JsonObject o) return;
            _team = o["team"]?.GetValue<string>() ?? "";
            _reviewed = o["reviewed"]?.GetValue<string>() ?? "";
            _confidence = o["confidence"]?.GetValue<int>() ?? StartConfidence;
            _target = o["target"]?.GetValue<int>() ?? 0;
            _lowestTold = o["lowestTold"]?.GetValue<int>() ?? 100;
            _toldHigh = o["toldHigh"]?.GetValue<bool>() ?? false;
            _unemployed = o["unemployed"]?.GetValue<bool>() ?? false;
            _firedReason = o["firedReason"]?.GetValue<string>() ?? "";
            if (DateTime.TryParse(o["hired"]?.GetValue<string>(), out var h)) _hired = h;
            if (o["reasons"] is JsonArray r) _lastReasons = r.Select(x => x?.GetValue<string>() ?? "").ToList();
            if (o["offers"] is JsonArray offers)
                foreach (var x in offers.OfType<JsonObject>())
                    _offers.Add(new JobOffer
                    {
                        Team = x["team"]?.GetValue<string>() ?? "",
                        Poach = x["poach"]?.GetValue<bool>() ?? false,
                        Expires = DateTime.TryParse(x["expires"]?.GetValue<string>(), out var e) ? e : default,
                    });
            if (o["history"] is JsonArray hist)
                foreach (var x in hist.OfType<JsonObject>())
                {
                    var stint = new Stint(x["team"]?.GetValue<string>() ?? "", x["name"]?.GetValue<string>() ?? "",
                        DateTime.TryParse(x["from"]?.GetValue<string>(), out var f) ? f : default,
                        DateTime.TryParse(x["to"]?.GetValue<string>(), out var t) ? t : default,
                        x["how"]?.GetValue<string>() ?? "");
                    if (!_history.Any(h => SameStint(h, stint))) _history.Add(stint); // an early test build could write a stint twice
                }
        }

        public JsonNode? Save() => new JsonObject
        {
            ["team"] = _team, ["reviewed"] = _reviewed, ["confidence"] = _confidence, ["target"] = _target,
            ["lowestTold"] = _lowestTold, ["toldHigh"] = _toldHigh, ["unemployed"] = _unemployed, ["firedReason"] = _firedReason,
            ["hired"] = _hired.ToString("yyyy-MM-dd"),
            ["reasons"] = new JsonArray(_lastReasons.Select(x => (JsonNode)x).ToArray()),
            ["offers"] = new JsonArray(_offers.Select(x => (JsonNode)new JsonObject
            {
                ["team"] = x.Team, ["poach"] = x.Poach, ["expires"] = x.Expires.ToString("yyyy-MM-dd"),
            }).ToArray()),
            ["history"] = new JsonArray(_history.Select(x => (JsonNode)new JsonObject
            {
                ["team"] = x.Team, ["name"] = x.Name, ["from"] = x.From.ToString("yyyy-MM-dd"), ["to"] = x.To.ToString("yyyy-MM-dd"), ["how"] = x.How,
            }).ToArray()),
        };
    }
}

/// After a change of club: waits for the main menu to come up, then continues the save (as the
/// player would with the menu's Continue), retrying a couple of times while the menu settles.
public class CeoContinueBehaviour : MonoBehaviour
{
    public CeoContinueBehaviour(IntPtr ptr) : base(ptr) { }

    static GameObject? _go;
    float _start = -1f, _menuSeen = -1f, _lastTry = -1f, _next;
    int _tries;

    public static void Arm()
    {
        Disarm();
        _go = new GameObject("RealismOverhaul.CeoContinue");
        DontDestroyOnLoad(_go);
        _go.hideFlags = HideFlags.HideAndDontSave;
        _go.AddComponent<CeoContinueBehaviour>();
    }

    public static void Disarm()
    {
        if (_go != null && !_go.WasCollected) Destroy(_go);
        _go = null;
    }

    void Update()
    {
        var now = Time.unscaledTime;
        if (_start < 0f) _start = now;
        if (now < _next) return;
        _next = now + 0.25f;
        try
        {
            var state = SceneController.Instance != null ? SceneController.Instance.CurrentState : GameState.Loading;
            if (_tries > 0 && state == GameState.Managing)
            {
                Plugin.Log.LogInfo("[CeoCareer] back in the game with the new club");
                Disarm();
                return;
            }
            if (now - _start > 40f)
            {
                Plugin.Log.LogWarning("[CeoCareer] the save didn't continue on its own; continue it from the menu");
                Disarm();
                return;
            }
            var menu = FindFirstObjectByType<MainMenuInitializer>();
            if (menu == null || !menu.isActiveAndEnabled || state != GameState.MainMenu) return;
            if (_menuSeen < 0f)
            {
                _menuSeen = now;
                Plugin.Log.LogInfo("[CeoCareer] main menu is up");
                return;
            }
            if (now - _menuSeen < 1.5f || (_lastTry >= 0f && now - _lastTry < 5f) || _tries >= 3) return;
            _tries++;
            _lastTry = now;
            Plugin.Log.LogInfo($"[CeoCareer] continuing the save from the main menu (try {_tries}, slot {SlotController.GetCurrentMeta()?.SlotId ?? "?"})");
            menu.LoadLastPlayedSave();
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[CeoCareer] continue: {e}");
            Disarm();
        }
    }
}
