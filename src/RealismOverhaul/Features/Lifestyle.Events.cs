using HarmonyLib;
using RealismOverhaul.Infrastructure;
using TMPro;
using UnityEngine;

namespace RealismOverhaul.Features;

/// The decisions life puts in front of the CEO, on screen: the month's bills on the 1st, the cut
/// of prize money, the April tax, and about once a month something from the catalog of life
/// events (Lifestyle.Catalog.cs, Data/LifeEvents/*.json). Each choice says what it does to the CEO's money, health, the board and the
/// club. A decision waits on screen; CONTINUE (and the fast-forward) wait for it.
public static partial class Lifestyle
{
    sealed class Decision
    {
        public string Id = "", Text = "";
        public int A, B;
        public DateTime Date;
    }

    sealed record Option(string Label, string Effects, Func<string?> Apply);

    sealed record Def(string Kicker, string Title, string Body, List<Option> Options);

    static readonly List<Decision> _decisions = new();
    static readonly Dictionary<string, DateTime> _recent = new();
    static readonly System.Random _rng = new();
    static GameObject? _decisionModal;

    static bool DecisionOpen => _decisionModal != null && !_decisionModal.WasCollected;

    static void Ask(Decision d)
    {
        _decisions.Add(d);
        _recent[d.Id] = d.Date;
    }

    static bool Recent(string id, int days) => _recent.TryGetValue(id, out var d) && (Today - d).Days < days;

    // ------------------------------------------------------------------ what life brings

    /// About once every four weeks: the April tax, or something from the catalog that fits this
    /// year and this life (Lifestyle.Catalog.cs).
    static void MaybeLifeEvent(DataTeam team, DateTime today)
    {
        if (_decisions.Any(d => d.Id != "month" && d.Id != "prize")) return;
        var s = _baseSalary;
        if (today.Month == 4 && !Recent("tax", 300))
        {
            Ask(new Decision { Id = "tax", A = (int)(1.2 * s), B = (int)(0.3 * s), Date = today });
            return;
        }
        if (_rng.NextDouble() > 0.25) return;
        DrawCatalogEvent(team, today);
    }

    // ------------------------------------------------------------------ the choices and what they do

    static string Fx(bool pt, int wallet = 0, int health = 0, int board = 0, int org = 0, int bills = 0, int team = 0, string? note = null, int integrity = 0, int fraud = 0)
    {
        var parts = new List<string>();
        static string Col(int v) => v >= 0 ? "#4CD964" : "#FF5A4F";
        if (wallet != 0) parts.Add($"<color={Col(wallet)}>{(pt ? "Seu dinheiro" : "Your money")} {(wallet > 0 ? "+" : "−")}{Money(Math.Abs(wallet))}</color>");
        if (health != 0) parts.Add($"<color={Col(health)}>{(pt ? "Saúde" : "Health")} {health:+0;−0}</color>");
        if (board != 0) parts.Add($"<color={Col(board)}>{(pt ? "Diretoria" : "Board")} {board:+0;−0}</color>");
        if (org != 0) parts.Add($"<color={Col(org)}>{(pt ? "Caixa do clube" : "Club's money")} {(org > 0 ? "+" : "−")}{Money(Math.Abs(org))}</color>");
        if (bills != 0) parts.Add($"<color={Col(-bills)}>{(pt ? "Contas" : "Bills")} {bills:+0;−0}%/{(pt ? "mês" : "month")}</color>");
        if (team != 0) parts.Add($"<color={Col(team)}>{(pt ? "Time" : "Team")} {team:+0;−0}% {(pt ? "por 7 dias" : "for 7 days")}</color>");
        if (integrity != 0) parts.Add($"<color={Col(integrity)}>{(pt ? "Integridade" : "Integrity")} {integrity:+0;−0}</color>");
        if (fraud != 0) parts.Add($"<color={Col(-fraud)}>Fraud Watch {fraud:+0;−0}</color>");
        if (note != null) parts.Add($"<color=#AEB8CC>{note}</color>");
        return parts.Count == 0 ? (pt ? "<color=#AEB8CC>Nada muda</color>" : "<color=#AEB8CC>Nothing changes</color>") : string.Join("   ·   ", parts);
    }

    static Func<string?> Do(string text, int wallet = 0, int health = 0, int board = 0, int org = 0, int bills = 0, int team = 0, Func<string?>? then = null) => () =>
    {
        Note(wallet, text);
        Heal(health);
        if (board != 0) CeoCareer.Nudge(board, text);
        if (org < 0) BankLoans.TakeFromOrg(-org, text, FinanceType.WAGE);
        if (bills != 0) _billsExtra = Math.Max(0, _billsExtra + bills);
        if (team != 0)
        {
            _tempPower = 1f + team / 100f;
            _tempPowerUntil = Today.AddDays(7);
        }
        return then?.Invoke();
    };

    /// ", e os seus negócios renderam +$1,200" on the month's decision, when the CEO owns any.
    static string BizLine(Decision d, bool pt)
    {
        if (!int.TryParse(d.Text, out var v)) return "";
        var money = $"<color={(v >= 0 ? "#4CD964" : "#FF5A4F")}>{(v >= 0 ? "+" : "−")}{Money(Math.Abs(v))}</color>";
        return pt ? $" e os seus negócios {(v >= 0 ? "renderam" : "deram")} {money}" : $" and your businesses {(v >= 0 ? "made" : "lost")} {money}";
    }

    static string MonthName(DateTime d, bool pt)
    {
        string[] ptm = { "janeiro", "fevereiro", "março", "abril", "maio", "junho", "julho", "agosto", "setembro", "outubro", "novembro", "dezembro" };
        return pt ? ptm[d.Month - 1] : d.ToString("MMMM", System.Globalization.CultureInfo.InvariantCulture);
    }

    static Def? Define(Decision d, bool pt)
    {
        if (d.Id.StartsWith("ev:")) return DefineCatalog(d, pt);
        if (d.Id.StartsWith("media:")) return DefineMedia(d, pt);
        int a = d.A, b = d.B;
        switch (d.Id)
        {
            case "month":
            {
                int tight = (int)(a * 0.65), spoil = (int)(a * 1.5);
                return new Def(pt ? "CONTAS DO MÊS" : "MONTHLY BILLS", pt ? $"As contas de {MonthName(d.Date, pt)}" : $"{MonthName(d.Date, pt)}'s bills",
                    pt ? $"Entrou o seu salário ({Money(b)}){BizLine(d, pt)}. As contas de casa, no padrão {LifeName(_life, pt)}, somam {Money(a)}. Seu dinheiro pessoal agora: {Money(_wallet)}."
                       : $"Your salary is in ({Money(b)}){BizLine(d, pt)}. The household bills, living {LifeName(_life, pt)}, come to {Money(a)}. Your personal money now: {Money(_wallet)}.",
                    new()
                    {
                        new(pt ? "Pagar as contas como sempre" : "Pay the bills as usual", Fx(pt, wallet: -a), Do(pt ? "Contas do mês" : "Monthly bills", wallet: -a)),
                        new(pt ? "Apertar o cinto este mês" : "Tighten the belt this month", Fx(pt, wallet: -tight, health: -3),
                            Do(pt ? "Contas do mês (apertado)" : "Monthly bills (tight)", wallet: -tight, health: -3)),
                        new(pt ? "Mimar a família este mês" : "Spoil the family this month", Fx(pt, wallet: -spoil, health: 4),
                            Do(pt ? "Contas do mês (com mimos)" : "Monthly bills (spoiling)", wallet: -spoil, health: 4)),
                    });
            }
            case "prize":
            {
                var options = new List<Option>();
                double[] cuts = { 0, 0.05, 0.10, 0.20 };
                int[] boards = { 1, -1, -3, -6 }, honesty = { 1, 0, -2, -5 }, suspicion = { 0, 0, 2, 6 };
                for (var i = 0; i < cuts.Length; i++)
                {
                    var cut = (int)Math.Round(a * cuts[i]);
                    var board = boards[i];
                    var integrity = honesty[i];
                    var fraud = suspicion[i];
                    var text = i == 0 ? (pt ? $"Prêmio de {d.Text} reinvestido no clube" : $"Prize from {d.Text} reinvested in the club")
                        : (pt ? $"Bônus do CEO: {cuts[i]:P0} do prêmio de {d.Text}" : $"CEO bonus: {cuts[i]:P0} of the {d.Text} prize");
                    options.Add(new(i == 0 ? (pt ? "Deixar tudo no clube" : "Leave it all to the club") : (pt ? $"Levar {cuts[i]:P0}" : $"Take {cuts[i]:P0}"),
                        Fx(pt, wallet: cut, board: board, org: -cut, integrity: integrity, fraud: fraud),
                        () =>
                        {
                            var taken = cut > 0 ? BankLoans.TakeFromOrg(cut, text, FinanceType.WAGE) : 0;
                            Note(taken, text);
                            CeoCareer.Nudge(board, text);
                            Integrity_(integrity);
                            Suspicion(fraud);
                            return null;
                        }));
                }
                return new Def(pt ? "PRÊMIO" : "PRIZE MONEY", pt ? $"Prêmio de {Money(a)}: quanto fica com você?" : $"{Money(a)} in prize money: how much is yours?",
                    pt ? $"O prêmio de {d.Text} entrou no caixa do clube. É costume o CEO levar um bônus; quanto, é com você. A diretoria vê o que sai do caixa."
                       : $"The prize from {d.Text} is in the club's account. A CEO bonus is customary; how much is up to you. The board sees what leaves the account.",
                    options);
            }
            case "tax":
            {
                int accountant = b + (int)(0.7 * a), late = (int)(1.3 * a);
                return new Def(pt ? "IMPOSTO" : "TAX", pt ? "O imposto de renda chegou" : "The income tax is due",
                    pt ? $"O imposto do ano é {Money(a)}. Um contador pode achar deduções, mas cobra {Money(b)}." : $"This year's tax is {Money(a)}. An accountant may find deductions, but charges {Money(b)}.",
                    new()
                    {
                        new(pt ? "Pagar" : "Pay it", Fx(pt, wallet: -a), Do(pt ? "Imposto de renda" : "Income tax", wallet: -a)),
                        new(pt ? "Contratar um contador" : "Hire an accountant", Fx(pt, wallet: -accountant), Do(pt ? "Imposto com contador" : "Tax with an accountant", wallet: -accountant)),
                        new(pt ? "Atrasar" : "Pay it late", Fx(pt, health: -3, note: pt ? $"{Money(late)} no próximo dia 1º" : $"{Money(late)} on the next 1st"),
                            Do(pt ? "Imposto atrasado" : "Tax paid late", health: -3, then: () => { _deferred += late; return null; })),
                    });
            }
        }
        return null;
    }

    // ------------------------------------------------------------------ on screen

    static void CloseDecision()
    {
        if (DecisionOpen) UnityEngine.Object.Destroy(_decisionModal);
        _decisionModal = null;
    }

    static void ShowDecision()
    {
        try
        {
            CloseDecision();
            var pt = Pt;
            Decision? d = null;
            Def? def = null;
            while (_decisions.Count > 0 && def == null)
            {
                d = _decisions[0];
                def = Define(d, pt);
                if (def == null) _decisions.RemoveAt(0);
            }
            if (d == null || def == null) return;
            var style = Modal.Font(null);
            if (style == null) return;
            var height = 300f + def.Options.Count * 86f;
            var opened = Modal.Open(null, "RealismOverhaul.LifeDecision", new Vector2(980f, height), () => { });
            if (opened is not { } o) return;
            _decisionModal = o.Overlay;
            var p = o.Panel;
            var top = height / 2f;
            var white = UnityEngine.Color.white;
            var more = _decisions.Count > 1 ? (pt ? $"   ·   mais {_decisions.Count - 1} depois desta" : $"   ·   {_decisions.Count - 1} more after this") : "";
            Modal.Label(p, style, $"{def.Kicker}   ·   {d.Date:dd/MM/yyyy}{more}", 17, Modal.Accent, TextAlignmentOptions.Left, new Vector2(0f, top - 40f), new Vector2(900f, 26f), true);
            Modal.Label(p, style, def.Title, 30, white, TextAlignmentOptions.Left, new Vector2(0f, top - 80f), new Vector2(900f, 44f), true);
            Modal.Label(p, style, def.Body, 20, white, TextAlignmentOptions.TopLeft, new Vector2(0f, top - 150f), new Vector2(900f, 80f), false, wrap: true);
            for (var i = 0; i < def.Options.Count; i++)
            {
                var option = def.Options[i];
                var decision = d;
                Modal.Button(p, $"Option{i}", style, $"{option.Label}\n<size=16>{option.Effects}</size>", 20, i == 0 ? Modal.GoButton : Modal.OffButton,
                    new Vector2(0f, top - 240f - i * 86f), new Vector2(900f, 74f), () => Choose(decision, option));
            }
            Modal.Label(p, style, pt ? "Vida pessoal: o jogo espera a sua resposta.   Estilo de vida, jornada, salário e férias: clique no seu nome no topo da tela."
                    : "Personal life: the game waits for your answer.   Lifestyle, hours, salary and vacations: click your name at the top of the screen.",
                15, Modal.Muted, TextAlignmentOptions.Center, new Vector2(0f, -top + 26f), new Vector2(900f, 24f), false);
        }
        catch (Exception e) { Plugin.Log.LogError($"[Lifestyle] decision: {e}"); }
    }

    static void Choose(Decision d, Option option)
    {
        _decisions.Remove(d);
        CloseDecision();
        string? result = null;
        try { result = option.Apply(); }
        catch (Exception e) { Plugin.Log.LogError($"[Lifestyle] choice: {e}"); }
        Plugin.Log.LogInfo($"[Lifestyle] {d.Id}: \"{option.Label}\"{(result != null ? $" -> {result}" : "")}; wallet {_wallet}, health {_health}%");
        if (result != null) ShowResult(result);
        else if (_decisions.Count > 0) ShowDecision();
    }

    static void ShowResult(string text)
    {
        var style = Modal.Font(null);
        if (style == null) return;
        var pt = Pt;
        var opened = Modal.Open(null, "RealismOverhaul.LifeResult", new Vector2(760f, 240f), () => { });
        if (opened is not { } o) return;
        _decisionModal = o.Overlay;
        Modal.Label(o.Panel, style, text, 22, UnityEngine.Color.white, TextAlignmentOptions.Center, new Vector2(0f, 30f), new Vector2(680f, 90f), false, wrap: true);
        Modal.Button(o.Panel, "Ok", style, "OK", 20, Modal.GoButton, new Vector2(0f, -70f), new Vector2(200f, 50f), () =>
        {
            CloseDecision();
            if (_decisions.Count > 0) ShowDecision();
        });
    }

    /// No day passes with a decision waiting.
    [HarmonyPatch(typeof(CalendarController), nameof(CalendarController.ClickContinue)), HarmonyPrefix]
    static bool ContinuePrefix()
    {
        if (_decisions.Count == 0) return true;
        if (!DecisionOpen) ShowDecision();
        return false;
    }

    /// ... nor during a fast-forward.
    [HarmonyPatch(typeof(CalendarController), nameof(CalendarController.CheckForEvents)), HarmonyPostfix]
    static void EventsPostfix(ref bool __result)
    {
        if (_decisions.Count > 0) __result = true;
    }
}
