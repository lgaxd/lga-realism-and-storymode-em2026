using System.Text.Json.Nodes;
using HarmonyLib;
using Il2CppInterop.Runtime;
using RealismOverhaul.Infrastructure;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace RealismOverhaul.Features;

/// Bank loans for the org. A "BANK" button next to Club/Academy on the Finances screen shows what
/// the bank will lend: a quarter of the credit limit over 6 months, half over 12, all of it over 24.
/// The limit is four months of the club's income (the last 90 days, loans aside); the yearly rate
/// follows the world ranking (6% in the top 8 up to 16% outside the top 120), a little more for
/// longer terms and for a history of late payments. One loan at a time.
///
/// The money goes to the unallocated budget. Each month on the 1st the interest is added and the
/// installment taken from the club's budgets (unallocated first, then operational, marketing,
/// transfer, wages). When the budgets can't cover it the payment is missed: a 5% late fee, and no
/// paid transfers or sponsors of tier B and up until it is caught up. Three misses in a row are a
/// default: the bank seizes the transfer and unallocated budgets, raises the rate, and lends
/// nothing more for two years. The loan can be paid off at any time.
public static class BankLoans
{
    const double LimitMonthsOfIncome = 4, LateFee = 0.05, DefaultRateHike = 0.04;
    const int MissesToDefault = 3, FrozenMonths = 24, MinLoan = 1000;

    sealed class Loan
    {
        public string Team = "";
        public int Principal, Balance, Payment, Arrears, Months, Left, Missed;
        public double Rate;
        public DateTime Start;
        public string Billed = "";
    }

    sealed record Offer(int Amount, int Months, double Rate, int Payment);

    static Loan? _loan;
    static DateTime _frozenUntil;
    static readonly List<DateTime> _late = new(), _defaults = new();

    public static void Apply(Harmony harmony)
    {
        Sidecar.Register(new Section());
        Sidecar.Apply(harmony);
        harmony.PatchAll(typeof(BankLoans));
        Plugin.Log.LogInfo("[BankLoans] patches applied");
    }

    static DateTime Today
    {
        get { var d = GlobalValues.CurrentDate; return new DateTime(d.Year, d.Month, d.Day); }
    }

    static string MonthKey(DateTime d) => d.ToString("yyyy-MM");

    static DataTeam? MyTeam => GlobalValues.DataTeam;

    /// The club's purse (the academy has its own and stays out of it).
    static BudgetLedger Ledger => DataFinances.Club;

    public static bool Behind => _loan is { Missed: > 0 };

    // ------------------------------------------------------------------ what the bank offers

    internal static int MonthlyIncome()
    {
        var since = Today.AddDays(-90);
        long sum = 0;
        var list = Ledger?.Transactions;
        for (var i = 0; list != null && i < list.Count; i++)
        {
            var t = list[i];
            if (t == null || t.Amount <= 0 || IsBank(t)) continue;
            var d = t.Date;
            if (new DateTime(d.Year, d.Month, d.Day) < since) continue;
            sum += t.Amount;
        }
        return (int)Math.Min(int.MaxValue, sum / 3);
    }

    static readonly string[] BankLines =
        { "Empréstimo bancário", "Parcela do empréstimo bancário", "Banco tomou", "Bank loan", "Bank seizure" };

    /// The bank's own lines in the ledger (not the club's income). Player loans share the type.
    static bool IsBank(DataTransaction t) =>
        t.TypeTransaction is FinanceType.LOAN or FinanceType.CREDIT &&
        t.Description is { } d && BankLines.Any(l => d.StartsWith(l, StringComparison.Ordinal));

    /// Lines written before the bank used the loan type showed up as "Academy" in the list.
    static void RetypeOldLines()
    {
        var list = Ledger?.Transactions;
        for (var i = 0; list != null && i < list.Count; i++)
            if (list[i] is { } t && t.TypeTransaction == FinanceType.CREDIT && IsBank(t))
                t.TypeTransaction = FinanceType.LOAN;
    }

    static int Round(double v)
    {
        var step = v >= 1_000_000 ? 50_000 : v >= 100_000 ? 5_000 : 1_000;
        return (int)(Math.Floor(v / step) * step);
    }

    static bool LateLastYear => _late.Any(d => d > Today.AddMonths(-12));

    static int Limit()
    {
        var limit = MonthlyIncome() * LimitMonthsOfIncome;
        if (LateLastYear) limit /= 2;
        return Round(limit);
    }

    static double BaseRate(DataTeam team)
    {
        int rank;
        try { rank = Vrs.WorldRank(team); } catch { rank = int.MaxValue; }
        var rate = rank <= 8 ? 0.06 : rank <= 25 ? 0.08 : rank <= 60 ? 0.10 : rank <= 120 ? 0.13 : 0.16;
        if (LateLastYear) rate += 0.03;
        return rate + 0.02 * _defaults.Count(d => d > Today.AddYears(-4));
    }

    static int PaymentOf(int amount, double rate, int months)
    {
        var r = rate / 12;
        return (int)Math.Ceiling(r <= 0 ? amount / (double)months : amount * r / (1 - Math.Pow(1 + r, -months)));
    }

    static List<Offer> Offers(DataTeam team)
    {
        var limit = Limit();
        var rate = BaseRate(team);
        var offers = new List<Offer>();
        foreach (var (share, months, extra) in new[] { (0.25, 6, 0.0), (0.5, 12, 0.01), (1.0, 24, 0.02) })
        {
            var amount = Round(limit * share);
            if (amount < MinLoan) continue;
            offers.Add(new Offer(amount, months, rate + extra, PaymentOf(amount, rate + extra, months)));
        }
        return offers;
    }

    // ------------------------------------------------------------------ money in and out

    static readonly BudgetType[] PayOrder =
        { BudgetType.UNALLOCATED, BudgetType.OPERATIONAL, BudgetType.MARKETING, BudgetType.TRANSFER, BudgetType.WAGE };

    static void Record(int amount, BudgetType basket, string description, FinanceType type = FinanceType.LOAN)
    {
        var ledger = Ledger;
        var tx = new DataTransaction(amount, type, basket, description, ledger.Transactions);
        ledger.Transactions.Add(tx);
    }

    static void Deposit(int amount, string description)
    {
        Ledger.Add(BudgetType.UNALLOCATED, amount);
        Record(amount, BudgetType.UNALLOCATED, description);
        Changed();
    }

    /// Takes the amount from the given baskets, in order, as far as they hold money; what is left
    /// comes out of the last one (only when the whole purse covers it).
    static int Withdraw(int amount, string description, BudgetType[] from, bool all, FinanceType type = FinanceType.LOAN)
    {
        var ledger = Ledger;
        var left = amount;
        var first = from[0];
        foreach (var basket in from)
        {
            if (left <= 0) break;
            var take = Math.Min(left, Math.Max(0, ledger.Get(basket)));
            if (take <= 0) continue;
            if (left == amount) first = basket;
            ledger.Add(basket, -take);
            left -= take;
        }
        if (left > 0 && all)
        {
            ledger.Add(BudgetType.OPERATIONAL, -left);
            left = 0;
        }
        var taken = amount - left;
        if (taken > 0) Record(-taken, first, description, type);
        Changed();
        return taken;
    }

    /// For other features: takes money out of the club's budgets (unallocated first), as far as they hold it.
    internal static int TakeFromOrg(int amount, string description, FinanceType type) =>
        amount <= 0 ? 0 : Withdraw(amount, description, PayOrder, false, type);

    /// For other features: puts money into the club's unallocated budget.
    internal static void GiveToOrg(int amount, string description, FinanceType type)
    {
        if (amount <= 0) return;
        Ledger.Add(BudgetType.UNALLOCATED, amount);
        Record(amount, BudgetType.UNALLOCATED, description, type);
        Changed();
    }

    public static bool HasLoan => _loan != null;

    static void Changed()
    {
        try { DataFinances.OnChangeBudget?.Invoke(); } catch { }
        try { if (_window != null && !_window.WasCollected && _window.gameObject.activeInHierarchy) _window.Renew(); } catch { }
    }

    // ------------------------------------------------------------------ taking and paying off

    static void Take(Offer offer)
    {
        var team = MyTeam;
        if (team == null || _loan != null) return;
        var today = Today;
        _loan = new Loan
        {
            Team = team.Id, Principal = offer.Amount, Balance = offer.Amount, Payment = offer.Payment,
            Months = offer.Months, Left = offer.Months, Rate = offer.Rate, Start = today, Billed = MonthKey(today),
        };
        var pt = UiKit.IsPortuguese();
        Deposit(offer.Amount, pt ? $"Empréstimo bancário ({offer.Months} meses)" : $"Bank loan ({offer.Months} months)");
        Plugin.Log.LogInfo($"[BankLoans] {team.Name} borrowed {offer.Amount} over {offer.Months} months at {offer.Rate:P1}, {offer.Payment}/month");
        Mail(team, pt ? $"Empréstimo aprovado: {Money(offer.Amount)}" : $"Loan approved: {Money(offer.Amount)}",
            pt
                ? $"O banco depositou {Money(offer.Amount)} no orçamento não alocado. São {offer.Months} parcelas de {Money(offer.Payment)}, cobradas no dia 1º de cada mês, com juros de {offer.Rate:P1} ao ano.\n\nSe faltar dinheiro para uma parcela: multa de 5% e nada de contratações pagas nem patrocinadores B ou maiores até ficarmos em dia. Três parcelas atrasadas seguidas e o banco toma o orçamento de transferências e corta o nosso crédito por dois anos."
                : $"The bank has put {Money(offer.Amount)} in the unallocated budget. That's {offer.Months} installments of {Money(offer.Payment)}, taken on the 1st of each month, at {offer.Rate:P1} a year.\n\nIf we can't cover one: a 5% late fee, and no paid transfers or sponsors of tier B and up until we catch up. Three missed in a row and the bank seizes the transfer budget and cuts our credit for two years.");
    }

    static void PayOff()
    {
        var team = MyTeam;
        if (team == null || _loan == null) return;
        var due = _loan.Balance;
        if (Ledger.TotalBudget < due) return;
        var pt = UiKit.IsPortuguese();
        Withdraw(due, pt ? "Empréstimo bancário quitado" : "Bank loan paid off", PayOrder, true);
        Plugin.Log.LogInfo($"[BankLoans] {team.Name} paid off the loan early ({due})");
        _loan = null;
    }

    // ------------------------------------------------------------------ the 1st of each month

    [HarmonyPatch(typeof(CalendarController), nameof(CalendarController.NextDayDate)), HarmonyPostfix]
    static void Daily()
    {
        try
        {
            if (_loan == null) return;
            var today = Today;
            if (MonthKey(today) == _loan.Billed) return;
            var team = MyTeam;
            if (team == null) return;
            if (team.Id != _loan.Team)
            {
                Plugin.Log.LogInfo($"[BankLoans] the loan stays with {_loan.Team}; no longer billed");
                _loan = null;
                return;
            }
            _loan.Billed = MonthKey(today);
            Bill(team, today);
        }
        catch (Exception e) { Plugin.Log.LogError($"[BankLoans] {e}"); }
    }

    static void Bill(DataTeam team, DateTime today)
    {
        var loan = _loan!;
        var pt = UiKit.IsPortuguese();
        loan.Balance += (int)Math.Round(loan.Balance * loan.Rate / 12);
        var due = Math.Min(loan.Balance, loan.Payment + loan.Arrears);
        if (Ledger.TotalBudget >= due)
        {
            var wasBehind = loan.Missed > 0;
            Withdraw(due, pt ? "Parcela do empréstimo bancário" : "Bank loan installment", PayOrder, true);
            loan.Balance -= due;
            loan.Arrears = 0;
            loan.Missed = 0;
            loan.Left = Math.Max(0, loan.Left - 1);
            Plugin.Log.LogInfo($"[BankLoans] {team.Name} paid {due}; owes {loan.Balance}");
            if (loan.Balance <= 0)
            {
                _loan = null;
                Mail(team, pt ? "Empréstimo quitado" : "Loan paid off",
                    pt ? "A última parcela foi paga: não devemos mais nada ao banco." : "The last installment is paid: we owe the bank nothing.");
            }
            else if (wasBehind)
                Mail(team, pt ? "Empréstimo em dia de novo" : "Loan back on track",
                    pt ? $"Pagamos as parcelas atrasadas ({Money(due)}). O mercado e os patrocinadores voltam a nos ver como pagadores." : $"We paid the missed installments ({Money(due)}). The market and sponsors see us as good payers again.");
            return;
        }

        var fee = (int)Math.Round(due * LateFee);
        loan.Balance += fee;
        loan.Arrears = Math.Min(loan.Balance, due + fee); // due next month on top of that month's installment
        loan.Missed++;
        _late.Add(today);
        Plugin.Log.LogInfo($"[BankLoans] {team.Name} missed a payment of {due} (miss {loan.Missed})");
        if (loan.Missed >= MissesToDefault)
        {
            Default(team, today);
            return;
        }
        Mail(team, pt ? "Parcela do empréstimo não paga" : "Loan installment missed",
            pt
                ? $"Não havia {Money(due)} nos orçamentos do clube para a parcela deste mês. O banco cobrou {Money(fee)} de multa e, até pagarmos, não podemos fazer contratações pagas nem fechar com patrocinadores B ou maiores.\n\nParcelas atrasadas seguidas: {loan.Missed} de {MissesToDefault}. Na terceira, o banco toma o orçamento de transferências."
                : $"The club's budgets didn't hold {Money(due)} for this month's installment. The bank charged a {Money(fee)} late fee, and until we pay we can't make paid transfers or sign sponsors of tier B and up.\n\nMissed in a row: {loan.Missed} of {MissesToDefault}. At the third, the bank seizes the transfer budget.");
    }

    static void Default(DataTeam team, DateTime today)
    {
        var loan = _loan!;
        var pt = UiKit.IsPortuguese();
        var seized = Withdraw(loan.Balance, pt ? "Banco tomou o orçamento (calote)" : "Bank seizure (default)",
            new[] { BudgetType.TRANSFER, BudgetType.UNALLOCATED }, false);
        loan.Balance -= seized;
        loan.Arrears = 0;
        loan.Missed = 0;
        _defaults.Add(today);
        _frozenUntil = today.AddMonths(FrozenMonths);
        Plugin.Log.LogInfo($"[BankLoans] {team.Name} defaulted; {seized} seized, {loan.Balance} still owed");
        if (loan.Balance <= 0)
            _loan = null;
        else
        {
            loan.Rate += DefaultRateHike;
            loan.Left = Math.Max(loan.Left, 12);
            loan.Payment = PaymentOf(loan.Balance, loan.Rate, loan.Left);
        }
        Notice(team, pt ? "Calote: o banco tomou o orçamento" : "Default: the bank seized our budget",
            pt
                ? $"Três parcelas seguidas sem pagar. O banco tomou {Money(seized)} dos orçamentos de transferências e não alocado, e não nos empresta mais nada até {_frozenUntil:MM/yyyy}." +
                  (_loan != null ? $"\n\nAinda devemos {Money(loan.Balance)}, agora a {loan.Rate:P1} ao ano: {loan.Left} parcelas de {Money(loan.Payment)}." : "")
                : $"Three installments missed in a row. The bank took {Money(seized)} from the transfer and unallocated budgets and won't lend to us again until {_frozenUntil:MM/yyyy}." +
                  (_loan != null ? $"\n\nWe still owe {Money(loan.Balance)}, now at {loan.Rate:P1} a year: {loan.Left} installments of {Money(loan.Payment)}." : ""));
    }

    // ------------------------------------------------------------------ what it holds back

    /// For SponsorTiers: why a sponsor of tier B and up won't sign, or null.
    public static string? SponsorWorry()
    {
        var pt = UiKit.IsPortuguese();
        if (Behind) return pt ? "Sem parcelas do empréstimo em atraso" : "No missed loan installments";
        if (_defaults.Any(d => d > Today.AddMonths(-12)))
            return pt ? $"Sem calote no banco nos últimos 12 meses (até {_defaults.Max().AddMonths(12):MM/yyyy})" : $"No bank default in the last 12 months (until {_defaults.Max().AddMonths(12):MM/yyyy})";
        return null;
    }

    static bool _sendBlockedByBank;

    [HarmonyPatch(typeof(TransferOfferPopup), nameof(TransferOfferPopup.ResolveSendBlock)), HarmonyPostfix]
    static void SendBlockPostfix(int fee, ref TransferOfferPopup.SendBlock __result)
    {
        _sendBlockedByBank = false;
        if (__result != TransferOfferPopup.SendBlock.None || fee <= 0 || !Behind) return;
        __result = TransferOfferPopup.SendBlock.TransferBudget;
        _sendBlockedByBank = true;
    }

    [HarmonyPatch(typeof(TransferOfferPopup), nameof(TransferOfferPopup.DescribeSendBlock)), HarmonyPostfix]
    static void DescribeBlockPostfix(TransferOfferPopup.SendBlock block, ref string __result)
    {
        if (block != TransferOfferPopup.SendBlock.TransferBudget || !_sendBlockedByBank || _loan == null) return;
        __result = UiKit.IsPortuguese()
            ? $"O banco não deixa: há parcelas do empréstimo atrasadas ({Money(_loan.Arrears + _loan.Payment)} no dia 1º). Sem contratações pagas até ficarmos em dia."
            : $"The bank won't allow it: loan installments are overdue ({Money(_loan.Arrears + _loan.Payment)} on the 1st). No paid transfers until we catch up.";
    }

    // ------------------------------------------------------------------ the Finances screen

    /// A BANK button in the Club/Academy band (showing the debt, red when overdue) opens a panel
    /// over the whole screen: the three offers as cards, or the running loan with a pay-off button.
    /// Taking or paying off asks for a second click on the same button, inside the panel.

    static FinancesWindow? _window;
    static Button? _bank;
    static TMP_Text? _bankLabel;
    static GameObject? _modal;
    static int _armed = -1; // the button waiting for its confirming click

    static readonly Vector2 Mid = new(0.5f, 0.5f);
    static readonly Color PanelColor = new(0.086f, 0.106f, 0.153f, 0.99f), CardColor = new(0.125f, 0.153f, 0.212f, 1f),
        Accent = new(0.27f, 0.85f, 0.95f, 1f), Muted = new(0.68f, 0.72f, 0.80f, 1f), Good = new(0.30f, 0.85f, 0.45f, 1f),
        Bad = new(1f, 0.35f, 0.31f, 1f), GoButton = new(0.16f, 0.55f, 0.32f, 1f), ConfirmButton = new(0.85f, 0.55f, 0.12f, 1f),
        OffButton = new(0.25f, 0.27f, 0.32f, 1f);

    static bool _retyped;

    [HarmonyPatch(typeof(FinancesWindow), nameof(FinancesWindow.Renew)), HarmonyPrefix]
    static void RenewPrefix()
    {
        if (_retyped) return;
        _retyped = true;
        try { RetypeOldLines(); } catch (Exception e) { Plugin.Log.LogWarning($"[BankLoans] retype: {e.Message}"); }
    }

    [HarmonyPatch(typeof(FinancesWindow), nameof(FinancesWindow.Renew)), HarmonyPostfix]
    static void RenewPostfix(FinancesWindow __instance)
    {
        try
        {
            Build(__instance);
            Refresh();
        }
        catch (Exception e) { Plugin.Log.LogError($"[BankLoans] window: {e}"); }
    }

    [HarmonyPatch(typeof(FinancesWindow), nameof(FinancesWindow.RefreshSideButtons)), HarmonyPostfix]
    static void SidesPostfix()
    {
        try { Refresh(); } catch { }
    }

    static bool Alive(Component? c) => c != null && !c.WasCollected && c.gameObject != null;
    static bool Alive(GameObject? g) => g != null && !g.WasCollected;

    static void Build(FinancesWindow w)
    {
        if (_window == w && Alive(_bank)) return;
        _window = w;
        if (!w._sideButtonsBuilt) w.BuildSideButtons();
        var club = w._clubSide;
        if (!Alive(club))
        {
            Plugin.Log.LogWarning("[BankLoans] no Club/Academy band on the Finances screen");
            UiDump.Dump("FinancesWindow (no band)", w);
            return;
        }
        var cr = club.GetComponent<RectTransform>();
        var academy = w._academySide;
        var ar = Alive(academy) ? academy.GetComponent<RectTransform>() : null;
        var width = cr.sizeDelta.x;
        var step = ar != null && Math.Abs(ar.anchoredPosition.x - cr.anchoredPosition.x) > 1f ? ar.anchoredPosition.x - cr.anchoredPosition.x : width + 8f;
        var x = (ar ?? cr).anchoredPosition.x + step;
        _bank = w.BandSegment("RealismOverhaul.Bank", Caption(), x, width * 1.75f, out var label);
        _bankLabel = label;
        _bank.onClick.AddListener(DelegateSupport.ConvertDelegate<UnityAction>(new Action(OpenPanel)));
    }

    static string Caption()
    {
        var pt = UiKit.IsPortuguese();
        if (_loan == null) return pt ? "BANCO · EMPRÉSTIMO" : "BANK · LOANS";
        if (_loan.Missed > 0) return pt ? "<color=#FF5A4F>BANCO · ATRASADO</color>" : "<color=#FF5A4F>BANK · OVERDUE</color>";
        return pt ? $"BANCO · DEVE {Short(_loan.Balance)}" : $"BANK · OWE {Short(_loan.Balance)}";
    }

    static void Refresh()
    {
        if (!Alive(_bank) || _bankLabel == null) return;
        FinancesWindow.PaintSegment(_bank!, _bankLabel, Alive(_modal));
        _bankLabel.text = Caption();
    }

    // ------------------------------------------------------------------ the panel

    static void OpenPanel()
    {
        _armed = -1;
        ShowPanel();
    }

    static void ClosePanel()
    {
        if (Alive(_modal)) UnityEngine.Object.Destroy(_modal);
        _modal = null;
        _armed = -1;
        Refresh();
    }

    static void ShowPanel()
    {
        try
        {
            var w = _window;
            var team = MyTeam;
            if (w == null || w.WasCollected || team == null) return;
            if (Alive(_modal)) UnityEngine.Object.Destroy(_modal);
            var style = w._totalBalanceText;
            var canvas = w.GetComponentInParent<Canvas>();
            var root = canvas != null ? canvas.rootCanvas.transform : w.transform;
            var pt = UiKit.IsPortuguese();

            var dim = UiKit.Image(root, "RealismOverhaul.BankPanel", new Color(0f, 0f, 0f, 0.72f), Vector2.zero, Vector2.one, Mid, Vector2.zero, Vector2.zero);
            dim.raycastTarget = true;
            dim.transform.SetAsLastSibling();
            _modal = dim.gameObject;
            var dimButton = dim.gameObject.AddComponent<Button>();
            dimButton.transition = Selectable.Transition.None;
            dimButton.onClick.AddListener(DelegateSupport.ConvertDelegate<UnityAction>(new Action(ClosePanel)));

            var panel = UiKit.Image(dim.transform, "Panel", PanelColor, Mid, Mid, Mid, Vector2.zero, new Vector2(1080f, 700f));
            panel.raycastTarget = true; // clicks on the panel don't close it
            var outline = panel.gameObject.AddComponent<Outline>();
            outline.effectColor = new Color(Accent.r, Accent.g, Accent.b, 0.35f);
            outline.effectDistance = new Vector2(2f, -2f);
            var p = panel.transform;
            UiKit.Image(p, "Accent", Accent, Mid, Mid, Mid, new Vector2(0f, 348f), new Vector2(1080f, 4f));

            Label(p, style, pt ? "EMPRÉSTIMO BANCÁRIO" : "BANK LOAN", 34, Color.white, TextAlignmentOptions.Left, new Vector2(-20f, 305f), new Vector2(1000f, 48f), true);
            SolidButton(p, "Close", style, pt ? "FECHAR" : "CLOSE", 18, OffButton, new Vector2(465f, 307f), new Vector2(110f, 40f), ClosePanel);

            if (_loan != null) LoanView(p, style, pt);
            else if (_frozenUntil > Today)
                Message(p, style, pt ? "Crédito cortado" : "Credit frozen", pt
                    ? $"Depois do calote, o banco não nos empresta nada até <b>{_frozenUntil:MM/yyyy}</b>."
                    : $"After our default, the bank won't lend to us until <b>{_frozenUntil:MM/yyyy}</b>.");
            else OffersView(p, style, team, pt);

            Label(p, style, Rules(pt), 17, Muted, TextAlignmentOptions.TopLeft, new Vector2(0f, -290f), new Vector2(1000f, 96f), false, wrap: true);
            Refresh();
        }
        catch (Exception e) { Plugin.Log.LogError($"[BankLoans] panel: {e}"); }
    }

    static string Rules(bool pt) => pt
        ? "<b>Como funciona.</b> O dinheiro entra no orçamento não alocado. Todo dia 1º o banco cobra a parcela dos orçamentos do clube. Se faltar dinheiro: multa de 5%, sem contratações pagas e sem patrocinadores B ou maiores até pagar. <color=#FF5A4F>Três parcelas atrasadas seguidas são calote</color>: o banco toma o orçamento de transferências e corta o crédito por 2 anos. Um empréstimo por vez; quitar antes não tem multa."
        : "<b>How it works.</b> The money goes to the unallocated budget. On the 1st of each month the bank takes the installment from the club's budgets. If the money isn't there: a 5% fee, no paid transfers and no sponsors of tier B and up until it's paid. <color=#FF5A4F>Three missed in a row is a default</color>: the bank seizes the transfer budget and cuts credit for 2 years. One loan at a time; paying off early has no fee.";

    static void OffersView(Transform p, TMP_Text style, DataTeam team, bool pt)
    {
        var offers = Offers(team);
        var income = MonthlyIncome();
        int rank;
        try { rank = Vrs.WorldRank(team); } catch { rank = 0; }
        var rate = BaseRate(team);
        Label(p, style, pt
                ? $"Limite de crédito: <b>{Money(Limit())}</b>  ·  receita média {Money(income)}/mês  ·  {(rank > 0 ? $"{rank}º no ranking" : "sem ranking")}: juros desde <b>{rate:P1}</b>"
                : $"Credit limit: <b>{Money(Limit())}</b>  ·  average income {Money(income)}/month  ·  {(rank > 0 ? $"#{rank} in the ranking" : "unranked")}: interest from <b>{rate:P1}</b>",
            18, Muted, TextAlignmentOptions.Left, new Vector2(-20f, 262f), new Vector2(1000f, 30f), false);
        if (offers.Count == 0)
        {
            Message(p, style, pt ? "Sem crédito" : "No credit", pt
                ? "O banco empresta até quatro meses da receita do clube, e não houve receita nos últimos três meses."
                : "The bank lends up to four months of the club's income, and there was none in the last three months.");
            return;
        }
        var names = pt ? new[] { "CURTO PRAZO", "MÉDIO PRAZO", "LONGO PRAZO" } : new[] { "SHORT TERM", "MEDIUM TERM", "LONG TERM" };
        for (var i = 0; i < offers.Count; i++)
        {
            var o = offers[i];
            var index = i;
            var x = (i - (offers.Count - 1) / 2f) * 340f;
            var card = UiKit.Image(p, $"Offer{i}", CardColor, Mid, Mid, Mid, new Vector2(x, 20f), new Vector2(316f, 380f)).transform;
            UiKit.Image(card, "Top", Accent, Mid, Mid, Mid, new Vector2(0f, 188f), new Vector2(316f, 3f));
            Label(card, style, $"{names[Math.Min(i, 2)]} · {o.Months} {(pt ? "MESES" : "MONTHS")}", 18, Accent, TextAlignmentOptions.Center, new Vector2(0f, 155f), new Vector2(300f, 30f), true);
            Label(card, style, Money(o.Amount), 44, Color.white, TextAlignmentOptions.Center, new Vector2(0f, 105f), new Vector2(300f, 60f), true);
            var total = (long)o.Payment * o.Months;
            Label(card, style, pt
                    ? $"Parcela: <b>{Money(o.Payment)}</b>/mês\nJuros: <b>{o.Rate:P1}</b> ao ano\nTotal a pagar: <b>{Money(total)}</b>\n<color=#AEB8CC>Custo dos juros: {Money(total - o.Amount)}</color>\n{Burden(o.Payment, income, true)}"
                    : $"Installment: <b>{Money(o.Payment)}</b>/month\nInterest: <b>{o.Rate:P1}</b> a year\nTotal to repay: <b>{Money(total)}</b>\n<color=#AEB8CC>Interest cost: {Money(total - o.Amount)}</color>\n{Burden(o.Payment, income, false)}",
                20, Color.white, TextAlignmentOptions.Top, new Vector2(0f, -20f), new Vector2(296f, 160f), false, wrap: true, spacing: 18f);
            var armed = _armed == index;
            SolidButton(card, "Take", style, armed ? (pt ? "CONFIRMAR?" : "CONFIRM?") : (pt ? "PEGAR EMPRÉSTIMO" : "TAKE LOAN"), 20,
                armed ? ConfirmButton : GoButton, new Vector2(0f, -145f), new Vector2(270f, 56f), () =>
                {
                    if (_armed != index) { _armed = index; ShowPanel(); return; }
                    _armed = -1;
                    Take(o);
                    ShowPanel();
                });
        }
    }

    /// How much of the monthly income the installment takes: green up to 15%, yellow up to 30%, red above.
    static string Burden(int payment, int income, bool pt)
    {
        if (income <= 0) return "";
        var share = payment / (double)income;
        var color = share <= 0.15 ? "#4CD964" : share <= 0.30 ? "#FFC83D" : "#FF5A4F";
        return pt ? $"<color={color}><b>{share:P0}</b> da receita mensal</color>" : $"<color={color}><b>{share:P0}</b> of monthly income</color>";
    }

    static void LoanView(Transform p, TMP_Text style, bool pt)
    {
        var loan = _loan!;
        var behind = loan.Missed > 0;
        Label(p, style, pt ? "SALDO DEVEDOR" : "OUTSTANDING BALANCE", 19, Muted, TextAlignmentOptions.Left, new Vector2(-20f, 250f), new Vector2(1000f, 30f), true);
        Label(p, style, Money(loan.Balance), 52, behind ? Bad : Color.white, TextAlignmentOptions.Left, new Vector2(-20f, 195f), new Vector2(1000f, 90f), true);

        var paid = loan.Principal <= 0 ? 0f : Math.Clamp(1f - loan.Balance / (float)loan.Principal, 0f, 1f);
        UiKit.Image(p, "Bar", CardColor, Mid, Mid, Mid, new Vector2(0f, 140f), new Vector2(1000f, 18f));
        var fill = UiKit.Image(p, "Fill", behind ? Bad : Good, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, 0.5f), new Vector2(-500f, 140f), new Vector2(1000f * paid, 18f));
        fill.raycastTarget = false;
        Label(p, style, pt ? $"Pago: {paid:P0} de {Money(loan.Principal)} emprestados em {loan.Start:dd/MM/yyyy}" : $"Paid: {paid:P0} of {Money(loan.Principal)} borrowed on {loan.Start:dd/MM/yyyy}",
            17, Muted, TextAlignmentOptions.Left, new Vector2(-20f, 112f), new Vector2(1000f, 26f), false);

        var next = new DateTime(Today.Year, Today.Month, 1).AddMonths(1);
        var nextDue = Math.Min(loan.Balance, loan.Payment + loan.Arrears);
        var status = behind
            ? (pt ? $"<color=#FF5A4F>ATRASADO: {loan.Missed} de {MissesToDefault} parcelas seguidas</color>" : $"<color=#FF5A4F>OVERDUE: {loan.Missed} of {MissesToDefault} installments in a row</color>")
            : (pt ? "<color=#4CD964>EM DIA</color>" : "<color=#4CD964>ON TRACK</color>");
        var rows = pt
            ? new[] { ("Situação", status), ("Parcela mensal", Money(loan.Payment)), ("Parcelas restantes", $"{loan.Left} de {loan.Months}"),
                      ("Juros", $"{loan.Rate:P1} ao ano"), ("Próxima cobrança", $"{next:dd/MM/yyyy}: <b>{Money(nextDue)}</b>") }
            : new[] { ("Status", status), ("Monthly installment", Money(loan.Payment)), ("Installments left", $"{loan.Left} of {loan.Months}"),
                      ("Interest", $"{loan.Rate:P1} a year"), ("Next bill", $"{next:dd/MM/yyyy}: <b>{Money(nextDue)}</b>") };
        for (var i = 0; i < rows.Length; i++)
        {
            var y = 65f - i * 36f;
            Label(p, style, rows[i].Item1, 20, Muted, TextAlignmentOptions.Left, new Vector2(-300f, y), new Vector2(400f, 32f), false);
            Label(p, style, rows[i].Item2, 20, Color.white, TextAlignmentOptions.Left, new Vector2(120f, y), new Vector2(560f, 32f), false);
        }
        if (behind)
            Label(p, style, pt
                    ? "Enquanto houver parcela atrasada: sem contratações pagas e sem patrocinadores B ou maiores."
                    : "While an installment is overdue: no paid transfers and no sponsors of tier B and up.",
                18, Bad, TextAlignmentOptions.Left, new Vector2(-20f, -125f), new Vector2(1000f, 28f), false);

        var budget = Ledger.TotalBudget;
        var can = budget >= loan.Balance;
        var armed = _armed == 99;
        var caption = !can
            ? (pt ? $"FALTAM {Money(loan.Balance - budget)} PARA QUITAR" : $"{Money(loan.Balance - budget)} SHORT OF PAYING OFF")
            : armed ? (pt ? $"CONFIRMAR: PAGAR {Money(loan.Balance)}?" : $"CONFIRM: PAY {Money(loan.Balance)}?")
            : (pt ? $"QUITAR AGORA · {Money(loan.Balance)}" : $"PAY OFF NOW · {Money(loan.Balance)}");
        var b = SolidButton(p, "PayOff", style, caption, 21, !can ? OffButton : armed ? ConfirmButton : GoButton, new Vector2(0f, -185f), new Vector2(520f, 58f), () =>
        {
            if (_armed != 99) { _armed = 99; ShowPanel(); return; }
            _armed = -1;
            PayOff();
            ShowPanel();
        });
        b.interactable = can;
    }

    static void Message(Transform p, TMP_Text style, string title, string body)
    {
        Label(p, style, title, 34, Color.white, TextAlignmentOptions.Center, new Vector2(0f, 90f), new Vector2(1000f, 50f), true);
        Label(p, style, body, 22, Muted, TextAlignmentOptions.Top, new Vector2(0f, 10f), new Vector2(820f, 100f), false, wrap: true);
    }

    static TextMeshProUGUI Label(Transform parent, TMP_Text style, string text, float size, Color color, TextAlignmentOptions align,
        Vector2 pos, Vector2 rectSize, bool bold, bool wrap = false, float spacing = 0f)
    {
        var t = UiKit.Text(parent, "Text", style, text, size, color, align, Mid, Mid, Mid, pos, rectSize);
        t.richText = true;
        if (bold) t.fontStyle = FontStyles.Bold;
        if (wrap)
        {
            t.enableWordWrapping = true;
            t.overflowMode = TextOverflowModes.Overflow;
        }
        if (spacing != 0f) t.lineSpacing = spacing;
        return t;
    }

    static Button SolidButton(Transform parent, string name, TMP_Text style, string label, float size, Color color, Vector2 pos, Vector2 rectSize, Action onClick)
    {
        var bg = UiKit.Image(parent, name, color, Mid, Mid, Mid, pos, rectSize);
        bg.raycastTarget = true;
        var text = Label(bg.transform, style, label, size, Color.white, TextAlignmentOptions.Center, Vector2.zero, Vector2.zero, true);
        var rt = text.rectTransform;
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.sizeDelta = Vector2.zero;
        var button = bg.gameObject.AddComponent<Button>();
        button.targetGraphic = bg;
        var colors = button.colors;
        colors.normalColor = Color.white;
        colors.highlightedColor = new Color(1.25f, 1.25f, 1.25f, 1f);
        colors.pressedColor = new Color(0.8f, 0.8f, 0.8f, 1f);
        colors.selectedColor = Color.white;
        colors.disabledColor = new Color(0.8f, 0.8f, 0.8f, 0.7f);
        colors.colorMultiplier = 1.2f;
        button.colors = colors;
        button.onClick.AddListener(DelegateSupport.ConvertDelegate<UnityAction>(new Action(() =>
        {
            try { onClick(); }
            catch (Exception e) { Plugin.Log.LogError($"[BankLoans] {name}: {e}"); }
        })));
        return button;
    }

    // ------------------------------------------------------------------ helpers

    static string Money(long v)
    {
        try { return StringUtils.ToDollarString((int)Math.Clamp(v, int.MinValue, int.MaxValue)); }
        catch { return $"${v:N0}"; }
    }

    static string Short(long v) => v >= 1_000_000 ? $"${v / 1_000_000.0:0.#}M" : v >= 1_000 ? $"${v / 1_000.0:0}K" : $"${v}";

    /// An email that is also a headline.
    static void Notice(DataTeam team, string subject, string body)
    {
        Mail(team, subject, body);
        Headlines.Push(UiKit.IsPortuguese() ? "FINANÇAS" : "FINANCES", subject, body, bad: true);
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
        catch (Exception e) { Plugin.Log.LogWarning($"[BankLoans] email: {e.Message}"); }
    }

    // ------------------------------------------------------------------ saved data

    sealed class Section : Sidecar.ISection
    {
        public string Name => "bank";

        public void Load(JsonNode? data)
        {
            _loan = null;
            _frozenUntil = default;
            _late.Clear();
            _defaults.Clear();
            _retyped = false;
            _armed = -1;
            if (data is not JsonObject o) return;
            if (o["loan"] is JsonObject l)
                _loan = new Loan
                {
                    Team = l["team"]?.GetValue<string>() ?? "",
                    Principal = l["principal"]?.GetValue<int>() ?? 0,
                    Balance = l["balance"]?.GetValue<int>() ?? 0,
                    Payment = l["payment"]?.GetValue<int>() ?? 0,
                    Arrears = l["arrears"]?.GetValue<int>() ?? 0,
                    Months = l["months"]?.GetValue<int>() ?? 0,
                    Left = l["left"]?.GetValue<int>() ?? 0,
                    Missed = l["missed"]?.GetValue<int>() ?? 0,
                    Rate = l["rate"]?.GetValue<double>() ?? 0,
                    Start = DateTime.TryParse(l["start"]?.GetValue<string>(), out var s) ? s : default,
                    Billed = l["billed"]?.GetValue<string>() ?? "",
                };
            if (DateTime.TryParse(o["frozen"]?.GetValue<string>(), out var f)) _frozenUntil = f;
            Dates(o["late"], _late);
            Dates(o["defaults"], _defaults);
        }

        static void Dates(JsonNode? node, List<DateTime> into)
        {
            if (node is JsonArray a)
                foreach (var x in a)
                    if (DateTime.TryParse(x?.GetValue<string>(), out var d)) into.Add(d);
        }

        public JsonNode? Save()
        {
            var o = new JsonObject
            {
                ["frozen"] = _frozenUntil == default ? null : _frozenUntil.ToString("yyyy-MM-dd"),
                ["late"] = new JsonArray(_late.Select(d => (JsonNode)d.ToString("yyyy-MM-dd")).ToArray()),
                ["defaults"] = new JsonArray(_defaults.Select(d => (JsonNode)d.ToString("yyyy-MM-dd")).ToArray()),
            };
            if (_loan is { } l)
                o["loan"] = new JsonObject
                {
                    ["team"] = l.Team, ["principal"] = l.Principal, ["balance"] = l.Balance, ["payment"] = l.Payment,
                    ["arrears"] = l.Arrears, ["months"] = l.Months, ["left"] = l.Left, ["missed"] = l.Missed,
                    ["rate"] = l.Rate, ["start"] = l.Start.ToString("yyyy-MM-dd"), ["billed"] = l.Billed,
                };
            return o;
        }
    }
}
