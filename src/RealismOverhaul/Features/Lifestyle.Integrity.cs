using System.Text.Json.Nodes;
using HarmonyLib;
using RealismOverhaul.Infrastructure;
using TMPro;
using UnityEngine;

namespace RealismOverhaul.Features;

/// Integrity and Fraud Watch.
///
/// Integrity (0-100, 70 at the start) is what the CEO is: it moves with what they do with prize
/// money, their own salary, and the ethical choices life puts in front of them (effect "i±n").
/// Fraud Watch (0-100) is what the market suspects: it rises when something shady comes to light
/// ("f±n") and with every month of a shady sponsorship, and it fades a little every month, faster
/// for a CEO of high integrity.
///
/// What Fraud Watch does:
///   - from 40, the big sponsors (tier A and S) start to turn the club down; from 60, tier B too;
///   - from 50, players start to refuse the club's contract offers;
///   - from 70, the board loses confidence every month;
///   - around 85, someone opens an investigation (events in Data/LifeEvents/shady.json).
///
/// Shady sponsorships ("s+x"): a skins gambling site, a crypto exchange, an offshore bookmaker...
/// They pay the club x times its monthly income, every month for a year, and add Fraud Watch each
/// month. Their own flag (shady_*) ties them to the era's collapse: when an event clears the flag,
/// the money stops.
public static partial class Lifestyle
{
    static int _integrity = 70, _fraud;

    sealed class ShadyDeal
    {
        public string Name = "", Flag = "";
        public int Monthly, MonthsLeft, Fraud;
    }

    static readonly List<ShadyDeal> _deals = new();
    static int _fraudTold;

    internal static int Integrity => _integrity;
    internal static int FraudWatch => _fraud;

    /// How exposed a player is to match-fixing: more at a club with a shady bookmaker, more with an old gambling debt.
    internal static double FixingRisk(string playerId)
    {
        if (!_started) return 1;
        var risk = 1.0;
        var team = GlobalValues.DataTeam;
        if (team != null && team.MainSquad != null && Squad(team).Contains(playerId))
        {
            if (_flags.Contains("shady_bet")) risk += 2;
            if (_bonds.TryGetValue(playerId, out var b) && b.Story == "debt") risk += 2;
        }
        return risk;
    }

    /// Something at the club came to light (Features/Discipline.cs).
    internal static void ClubScandal(int fraud, int board, string text)
    {
        if (!_started) return;
        Suspicion(fraud);
        if (board != 0) CeoCareer.Nudge(board, text);
    }

    /// The club signed a player with a ban on record (StoryMode/StoryBans.cs).
    internal static void Stain(int integrity, int fraud)
    {
        if (!_started) return;
        Integrity_(integrity);
        Suspicion(fraud);
    }

    static void Integrity_(int delta) => _integrity = Math.Clamp(_integrity + delta, 0, 100);

    static void Suspicion(int delta) => _fraud = Math.Clamp(_fraud + delta, 0, 100);

    /// The club's income in a typical month (last 90 days), with a floor so small clubs still get offers worth thinking about.
    static int ClubMonthly() => Math.Max(BankLoans.MonthlyIncome(), 20 * Math.Max(500, _baseSalary));

    static void StartDeal(double share, string name, IEnumerable<string> flags)
    {
        var monthly = (int)Math.Round(share * ClubMonthly());
        var flag = flags.FirstOrDefault(f => f.StartsWith("shady_")) ?? "";
        _deals.RemoveAll(d => d.Flag != "" && d.Flag == flag);
        _deals.Add(new ShadyDeal { Name = name, Flag = flag, Monthly = monthly, MonthsLeft = 12, Fraud = 5 });
        Plugin.Log.LogInfo($"[Lifestyle] shady deal '{name}' ({flag}): {monthly}/month for 12 months");
    }

    static void EndDeals(string flag)
    {
        var n = _deals.RemoveAll(d => d.Flag == flag);
        if (n > 0) Plugin.Log.LogInfo($"[Lifestyle] shady deal {flag} ended");
    }

    /// On the 1st: the deals pay, Fraud Watch fades (or doesn't), and the board reads the papers.
    static void IntegrityMonth(DataTeam team)
    {
        var pt = Pt;
        foreach (var d in _deals.ToList())
        {
            BankLoans.GiveToOrg(d.Monthly, pt ? $"Patrocínio: {d.Name}" : $"Sponsorship: {d.Name}", FinanceType.SPONSOR);
            Suspicion(d.Fraud);
            if (--d.MonthsLeft <= 0)
            {
                _deals.Remove(d);
                _flags.Remove(d.Flag);
            }
        }
        Suspicion(_integrity >= 80 ? -6 : _integrity >= 50 ? -4 : -2);
        if (_fraud >= 70) CeoCareer.Nudge(-2, pt ? "A imprensa fala em fraude no clube" : "The press talks of fraud at the club");
        if (_fraud >= 70 && _fraudTold < 70)
            Alarm(team, pt ? "O mercado está desconfiado" : "The market is suspicious",
                pt ? $"Fraud Watch em {_fraud}%. Patrocinadores grandes recusam o clube, jogadores recusam propostas e a diretoria lê os jornais todo mês. Se passar de 85%, alguém vai abrir uma investigação."
                   : $"Fraud Watch at {_fraud}%. Big sponsors turn the club down, players turn down offers, and the board reads the papers every month. Past 85%, someone will open an investigation.");
        else if (_fraud >= 40 && _fraudTold < 40)
            Alarm(team, pt ? "Começam os rumores" : "The rumours are starting",
                pt ? $"Fraud Watch em {_fraud}%. Os patrocinadores grandes (A e S) já perguntam sobre o clube antes de assinar; a partir de 50%, jogadores também."
                   : $"Fraud Watch at {_fraud}%. The big sponsors (A and S) ask about the club before signing; from 50%, players too.");
        _fraudTold = _fraud >= 70 ? 70 : _fraud >= 40 ? Math.Max(_fraudTold, 40) : 0;
    }

    /// An email, and a headline: suspicion about the club is news.
    static void Alarm(DataTeam team, string subject, string body)
    {
        Mail(team, subject, body);
        Headlines.Push(Pt ? "ESCÂNDALO" : "SCANDAL", subject, body, bad: true);
    }

    /// A roll that stays the same for one thing in one month, so asking again doesn't change the answer.
    static double MonthRoll(string what)
    {
        var t = Today;
        var h = 17;
        foreach (var c in $"{t:yyyy-MM}|{what}") h = h * 31 + c;
        return new System.Random(h).NextDouble();
    }

    static double SponsorRefusal(Tier tier) => tier switch
    {
        Tier.S or Tier.A => Math.Clamp((_fraud - 30) / 50.0, 0, 0.95),
        Tier.B => Math.Clamp((_fraud - 55) / 45.0, 0, 0.9),
        _ => 0,
    };

    static double PlayerRefusal => Math.Clamp((_fraud - 45) / 55.0, 0, 0.9);

    /// A sponsor about to sign checks the papers first.
    [HarmonyPatch(typeof(SponsorsEventEngine), nameof(SponsorsEventEngine.ContractSponsor)), HarmonyPrefix]
    static bool SponsorPrefix(SponsorsEventEngine __instance, DataSponsor sponsor)
    {
        try
        {
            if (!_started || sponsor == null) return true;
            var p = SponsorRefusal(sponsor.Tier);
            if (p <= 0 || MonthRoll("sponsor" + sponsor.Id) >= p) return true;
            Plugin.Log.LogInfo($"[Lifestyle] {sponsor.Name} ({sponsor.Tier}) turned the club down: Fraud Watch {_fraud}%");
            __instance.UnavailableSponsor(sponsor, ReasonForRefusal.other);
            return false;
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[Lifestyle] sponsor check: {e.Message}"); return true; }
    }

    /// A player reads the papers before reading the offer.
    [HarmonyPatch(typeof(ContractOfferPopup), nameof(ContractOfferPopup.CreateOffer)), HarmonyPrefix]
    static bool OfferPrefix(ContractOfferPopup __instance)
    {
        try
        {
            var user = __instance._user;
            var team = GlobalValues.DataTeam;
            if (!_started || user == null || team == null || user.TeamId == team.Id) return true;
            var p = PlayerRefusal;
            if (p <= 0 || MonthRoll("player" + user.Id) >= p) return true;
            var pt = Pt;
            __instance.ShowWarning(pt
                ? $"{user.Nick} não quer conversa: \"Com o que andam falando do clube, não assino.\" (Fraud Watch {_fraud}%; tente de novo no mês que vem.)"
                : $"{user.Nick} won't talk: \"With what they're saying about the club, I won't sign.\" (Fraud Watch {_fraud}%; try again next month.)");
            Plugin.Log.LogInfo($"[Lifestyle] {user.Nick} refused to negotiate: Fraud Watch {_fraud}%");
            return false;
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[Lifestyle] offer check: {e.Message}"); return true; }
    }

    // ------------------------------------------------------------------ the tab

    static string Meter(int v, bool goodHigh) => (goodHigh ? v >= 60 : v < 40) ? "#4CD964" : (goodHigh ? v >= 35 : v < 70) ? "#FFC83D" : "#FF5A4F";

    static void DrawReputation(Transform p, TMP_Text style, bool pt)
    {
        if (!_started)
        {
            Modal.Label(p, style, pt ? "A reputação começa no próximo dia do calendário." : "Reputation starts on the next calendar day.",
                22, Modal.Muted, TextAlignmentOptions.Center, new Vector2(0f, 100f), new Vector2(1000f, 40f), false);
            return;
        }
        var white = UnityEngine.Color.white;
        void Gauge(float x, string title, int value, bool goodHigh, string note)
        {
            var hex = Meter(value, goodHigh);
            ColorUtility.TryParseHtmlString(hex, out var c);
            Modal.Label(p, style, title, 18, Modal.Muted, TextAlignmentOptions.Left, new Vector2(x, 290f), new Vector2(480f, 28f), true);
            Modal.Label(p, style, $"{value}%", 46, c, TextAlignmentOptions.Left, new Vector2(x, 248f), new Vector2(480f, 60f), true);
            UiKit.Image(p, $"Bar{x}", Modal.CardColor, Modal.Mid, Modal.Mid, Modal.Mid, new Vector2(x, 212f), new Vector2(480f, 12f));
            UiKit.Image(p, $"Fill{x}", c, Modal.Mid, Modal.Mid, new Vector2(0f, 0.5f), new Vector2(x - 240f, 212f), new Vector2(4.8f * value, 12f));
            Modal.Label(p, style, note, 15, white, TextAlignmentOptions.TopLeft, new Vector2(x, 168f), new Vector2(480f, 50f), false, wrap: true);
        }
        Gauge(-260f, pt ? "INTEGRIDADE" : "INTEGRITY", _integrity, true,
            pt ? "O que você é: sobe com escolhas limpas, cai com bônus gordos, comissões por fora e dinheiro do clube no seu bolso. Integridade alta apaga a desconfiança mais rápido."
               : "What you are: rises with clean choices, falls with fat bonuses, kickbacks and club money in your pocket. High integrity clears suspicion faster.");
        Gauge(260f, "FRAUD WATCH", _fraud, false,
            pt ? $"O que o mercado desconfia: sobe quando algo vem à tona e com patrocínios suspeitos; cai {(_integrity >= 80 ? 6 : _integrity >= 50 ? 4 : 2)} por mês."
               : $"What the market suspects: rises when something comes to light and with shady sponsorships; falls {(_integrity >= 80 ? 6 : _integrity >= 50 ? 4 : 2)} a month.");

        string Line(bool on, string text) => $"<color={(on ? "#FF5A4F" : "#5F6B80")}>{(on ? "●" : "○")}  {text}</color>";
        var effects = new[]
        {
            Line(_fraud >= 40, pt ? $"40%+: patrocinadores A e S recusam o clube (agora: {SponsorRefusal(Tier.A):P0} de chance)" : $"40%+: A and S sponsors turn the club down (now: {SponsorRefusal(Tier.A):P0} chance)"),
            Line(_fraud >= 50, pt ? $"50%+: jogadores recusam as suas propostas (agora: {PlayerRefusal:P0})" : $"50%+: players turn down your offers (now: {PlayerRefusal:P0})"),
            Line(_fraud >= 60, pt ? "60%+: patrocinadores B também recusam" : "60%+: B sponsors refuse too"),
            Line(_fraud >= 70, pt ? "70%+: a diretoria perde 2 de confiança por mês" : "70%+: the board loses 2 confidence a month"),
            Line(_fraud >= 85, pt ? "85%+: investigação" : "85%+: an investigation"),
        };
        Modal.Label(p, style, pt ? "O QUE A DESCONFIANÇA FAZ" : "WHAT SUSPICION DOES", 17, Modal.Accent, TextAlignmentOptions.Left, new Vector2(0f, 110f), new Vector2(1000f, 26f), true);
        Modal.Label(p, style, string.Join("\n", effects), 16, white, TextAlignmentOptions.TopLeft, new Vector2(0f, 30f), new Vector2(1000f, 130f), false);

        Modal.Label(p, style, pt ? "PATROCÍNIOS SUSPEITOS DO CLUBE" : "THE CLUB'S SHADY SPONSORSHIPS", 17, Modal.Accent, TextAlignmentOptions.Left, new Vector2(0f, -60f), new Vector2(1000f, 26f), true);
        if (_deals.Count == 0)
            Modal.Label(p, style, pt ? "Nenhum. Propostas assim aparecem como decisões, cada uma na sua época." : "None. Offers like these come up as decisions, each in its own years.",
                16, Modal.Muted, TextAlignmentOptions.Left, new Vector2(0f, -92f), new Vector2(1000f, 26f), false);
        for (var i = 0; i < _deals.Count && i < 3; i++)
        {
            var d = _deals[i];
            var y = -100f - i * 56f;
            UiKit.Image(p, $"Deal{i}", Modal.CardColor, Modal.Mid, Modal.Mid, Modal.Mid, new Vector2(0f, y), new Vector2(1000f, 50f));
            Modal.Label(p, style, pt ? $"<b>{d.Name}</b>   ·   {Money(d.Monthly)}/mês por mais {d.MonthsLeft} meses   ·   Fraud Watch +{d.Fraud}/mês"
                    : $"<b>{d.Name}</b>   ·   {Money(d.Monthly)}/month for {d.MonthsLeft} more months   ·   Fraud Watch +{d.Fraud}/month",
                16, white, TextAlignmentOptions.Left, new Vector2(-110f, y), new Vector2(760f, 40f), false);
            var deal = d;
            var key = $"cancel_{i}";
            Modal.Button(p, $"Cancel{i}", style, _armed == key ? (pt ? "CONFIRMAR?" : "CONFIRM?") : (pt ? "ROMPER O CONTRATO" : "END THE DEAL"), 15,
                _armed == key ? Modal.ConfirmButton : Modal.OffButton, new Vector2(400f, y), new Vector2(190f, 40f), () =>
                {
                    if (_armed != key) { _armed = key; CeoCareer.Redraw(); return; }
                    _armed = "";
                    _deals.Remove(deal);
                    _flags.Remove(deal.Flag);
                    Integrity_(3);
                    CeoCareer.Nudge(-2, Pt ? $"O clube rompeu com {deal.Name}" : $"The club ended its deal with {deal.Name}");
                    Plugin.Log.LogInfo($"[Lifestyle] the CEO ended the shady deal {deal.Name}");
                    CeoCareer.Redraw();
                });
        }
    }

    // ------------------------------------------------------------------ saved data

    static void LoadIntegrity(JsonObject o)
    {
        _integrity = o["integrity"]?.GetValue<int>() ?? 70;
        _fraud = o["fraud"]?.GetValue<int>() ?? 0;
        _fraudTold = o["fraudTold"]?.GetValue<int>() ?? 0;
        if (o["deals"] is JsonArray deals)
            foreach (var x in deals.OfType<JsonObject>())
                _deals.Add(new ShadyDeal
                {
                    Name = x["name"]?.GetValue<string>() ?? "", Flag = x["flag"]?.GetValue<string>() ?? "",
                    Monthly = x["monthly"]?.GetValue<int>() ?? 0, MonthsLeft = x["left"]?.GetValue<int>() ?? 0, Fraud = x["fraud"]?.GetValue<int>() ?? 3,
                });
    }

    static void SaveIntegrity(JsonObject o)
    {
        o["integrity"] = _integrity;
        o["fraud"] = _fraud;
        o["fraudTold"] = _fraudTold;
        o["deals"] = new JsonArray(_deals.Select(d => (JsonNode)new JsonObject
        {
            ["name"] = d.Name, ["flag"] = d.Flag, ["monthly"] = d.Monthly, ["left"] = d.MonthsLeft, ["fraud"] = d.Fraud,
        }).ToArray());
    }
}
