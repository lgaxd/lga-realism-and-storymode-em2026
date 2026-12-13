using System.Text.Json.Nodes;
using HarmonyLib;
using RealismOverhaul.Infrastructure;
using TMPro;
using UnityEngine;

namespace RealismOverhaul.Features;

/// Brand: what the game's PR (popularity) is worth, and the club's fans.
///
/// Club PR is the average PR of the five starters. It sets the club's Pay Band, which multiplies
/// what every sponsor pays (the BRAND & FANS tab shows it), and it is what a sponsor
/// weighs when deciding whether to sign.
///
/// Fans are counted for the manager's club: they drift towards what the club's PR, world ranking
/// and the era (a 2003 LAN clan had hundreds, a 2020 top team millions) would give, and move with
/// results (a title brings thousands, an early exit loses some) and scandals (Fraud Watch). Fans
/// pay: a monthly income from merchandise and streams; they make players keener to sign; and the
/// board reads the numbers (a strong month or a bad one).
///
/// PR itself now moves with what happens: players who win a tournament gain PR (more for a Major),
/// and the starters of a club under suspicion (Fraud Watch 70+) lose a little every month.
public static class Brand
{
    static long _fans;
    static string _fansTeam = "", _month = "";
    static long _monthStartFans;
    static int _lastMerch;
    static double _lastChange;
    static DateTime _boardRead;
    static readonly HashSet<string> _seenTournaments = new();
    static bool _bypass;

    public static void Apply(Harmony harmony)
    {
        Sidecar.Register(new Section());
        Sidecar.Apply(harmony);
        harmony.PatchAll(typeof(Brand));
        if (Plugin.Flags.CeoCareer.Value)
            CeoCareer.AddTab(new CeoCareer.Tab("brand", pt => pt ? "MARCA E FÃS" : "BRAND & FANS", Draw));
        Plugin.Log.LogInfo("[Brand] patches applied");
    }

    static DateTime Today { get { var d = GlobalValues.CurrentDate; return new DateTime(d.Year, d.Month, d.Day); } }

    static bool Pt => UiKit.IsPortuguese();

    // ------------------------------------------------------------------ PR and the Pay Band

    /// Average PR of the five starters (0..100).
    internal static int ClubPr(DataTeam? team)
    {
        var five = team?.MainSquad;
        if (five == null || five.Count == 0) return 0;
        double sum = 0;
        var n = 0;
        for (var i = 0; i < five.Count; i++)
            if (DataPlayers.Get(five[i]) is { } p) { sum += p.PrRating; n++; }
        return n == 0 ? 0 : (int)Math.Round(sum / n);
    }

    sealed record Band(string Name, int From, double Pay);

    static readonly Band[] Bands =
    {
        new("D", 0, 0.75), new("C", 20, 0.90), new("B", 35, 1.00), new("A", 50, 1.15), new("S", 65, 1.35), new("S+", 80, 1.60),
    };

    static Band BandOf(int pr) => Bands.Last(b => pr >= b.From);

    static Band? NextBand(int pr) => Bands.FirstOrDefault(b => b.From > pr);

    static double PayFactor => GlobalValues.DataTeam is { } t ? BandOf(ClubPr(t)).Pay : 1;

    [HarmonyPatch(typeof(SponsorsEventEngine), nameof(SponsorsEventEngine.CalculateIncome)), HarmonyPostfix]
    static void IncomePostfix(ref int __result)
    {
        try { if (!_bypass) __result = (int)Math.Round(__result * PayFactor); }
        catch (Exception e) { Plugin.Log.LogWarning($"[Brand] income: {e.Message}"); }
    }

    /// A sponsor reads the club's PR as it is now: the five on the server, not the PR the club had once.
    [HarmonyPatch(typeof(SponsorsEventEngine), nameof(SponsorsEventEngine.ReturnAnswerSponsor)), HarmonyPrefix]
    static void AnswerPrefix(ref int prRating)
    {
        try { if (GlobalValues.DataTeam is { } t && ClubPr(t) > 0) prRating = ClubPr(t); }
        catch (Exception e) { Plugin.Log.LogWarning($"[Brand] answer: {e.Message}"); }
    }

    // ------------------------------------------------------------------ fans

    /// How big the online scene was: the same club had far fewer fans in 2003 than in 2020.
    static double EraScale(int year)
    {
        (int Year, double Scale)[] anchors = { (2000, 0.03), (2006, 0.08), (2011, 0.15), (2014, 0.45), (2017, 0.9), (2020, 1.3), (2026, 1.6) };
        if (year <= anchors[0].Year) return anchors[0].Scale;
        for (var i = 1; i < anchors.Length; i++)
            if (year <= anchors[i].Year)
            {
                var (y0, s0) = anchors[i - 1];
                var (y1, s1) = anchors[i];
                return s0 + (s1 - s0) * (year - y0) / (y1 - y0);
            }
        return anchors[^1].Scale;
    }

    /// The fans a club of this PR and ranking would have in this era.
    static long Expected(DataTeam team)
    {
        var pr = Math.Max(5, ClubPr(team));
        int rank;
        try { rank = Vrs.WorldRank(team); } catch { rank = 100; }
        var boost = rank <= 5 ? 2.5 : rank <= 10 ? 2.0 : rank <= 30 ? 1.4 : rank <= 100 ? 1.0 : 0.7;
        return (long)Math.Round(3000 * Math.Exp(pr / 16.0) * boost * EraScale(Today.Year));
    }

    static long FansOf(DataTeam team) => team.Id == _fansTeam && _fans > 0 ? _fans : Expected(team);

    /// Fan thresholds, scaled to the era: a big following in 2004 is a small one in 2020.
    static double FanLevel => _fans / (20000.0 * EraScale(Today.Year));

    static double FanFactor => FanLevel switch { < 0.5 => 0.95, < 2.5 => 1.0, < 12 => 1.03, < 50 => 1.06, _ => 1.1 };

    static void Grow(double pct, string why)
    {
        if (_fans <= 0) return;
        var before = _fans;
        _fans = Math.Max(50, (long)Math.Round(_fans * (1 + pct)));
        Plugin.Log.LogInfo($"[Brand] fans {before} -> {_fans} ({pct:+0.0%;-0.0%}): {why}");
    }

    [HarmonyPatch(typeof(CalendarController), nameof(CalendarController.NextDayDate)), HarmonyPostfix]
    static void Daily()
    {
        try
        {
            var team = GlobalValues.DataTeam;
            if (team == null || team.IsAcademy) return;
            if (_fansTeam != team.Id || _fans <= 0)
            {
                _fansTeam = team.Id;
                _fans = _monthStartFans = Expected(team);
                Plugin.Log.LogInfo($"[Brand] {team.Name}: {_fans} fans to start with (club PR {ClubPr(team)})");
            }
            var month = Today.ToString("yyyy-MM");
            if (month == _month) return;
            var first = _month == "";
            _month = month;
            if (!first) Monthly(team);
            _monthStartFans = _fans;
        }
        catch (Exception e) { Plugin.Log.LogError($"[Brand] {e}"); }
    }

    static void Monthly(DataTeam team)
    {
        var pt = Pt;
        // Towards what the club's PR and ranking would draw, a tenth of the way each month.
        var expected = Expected(team);
        _fans += (long)Math.Round((expected - _fans) * 0.10);
        var fraud = Lifestyle.FraudWatch;
        if (fraud >= 70) Grow(-0.03, "Fraud Watch 70+");
        else if (fraud >= 40) Grow(-0.01, "Fraud Watch 40+");

        // The starters of a club under suspicion lose PR.
        if (fraud >= 70 && team.MainSquad != null)
            for (var i = 0; i < team.MainSquad.Count; i++)
                if (DataPlayers.Get(team.MainSquad[i]) is { } p && p.PrRating > 0) p.PrRating = p.PrRating - 1;

        // Merchandise and streams.
        var merch = Merch();
        if (merch > 0) BankLoans.GiveToOrg(merch, pt ? "Loja oficial e streams" : "Official store and streams", FinanceType.STICKERS);
        _lastMerch = merch;

        _lastChange = _monthStartFans > 0 ? (double)(_fans - _monthStartFans) / _monthStartFans : 0;
        if (Plugin.Flags.CeoCareer.Value && (Today - _boardRead).Days >= 85 && Math.Abs(_lastChange) >= 0.08)
        {
            _boardRead = Today;
            if (_lastChange >= 0.08) CeoCareer.Nudge(1, pt ? $"A torcida cresceu {_lastChange:P0} no mês" : $"The fan base grew {_lastChange:P0} this month");
            else if (_lastChange <= -0.08) CeoCareer.Nudge(-1, pt ? $"O clube perdeu {-_lastChange:P0} dos fãs no mês" : $"The club lost {-_lastChange:P0} of its fans this month");
        }
        Plugin.Log.LogInfo($"[Brand] month: {_fans} fans ({_lastChange:+0.0%;-0.0%}), expected {expected}, merch {merch}, band {BandOf(ClubPr(team)).Name}");
    }

    /// A month of store and stream money: a tier-B sponsor's pay for every 400,000 fans. (The
    /// game's income range per tier comes back from Il2CppInterop as garbage, a (int, int) tuple,
    /// so the pay is sampled from a real tier-B sponsor instead.)
    static int Merch()
    {
        var engine = SponsorsEventEngine.Instance;
        var list = DataSponsors.List;
        if (engine == null || list == null || _fans <= 0) return 0;
        DataSponsor? b = null;
        var n = list.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<DataSponsor>>().Count;
        for (var i = 0; i < n && b == null; i++)
            if (list[i] is { } s && s.Tier == Tier.B) b = s;
        if (b == null) return 0;
        double sum = 0;
        _bypass = true;
        try { for (var k = 0; k < 5; k++) sum += engine.CalculateIncome(b); }
        finally { _bypass = false; }
        var pay = sum / 5;
        if (pay <= 0 || pay > 1e9) return 0;
        return (int)Math.Min(int.MaxValue, Math.Round(pay * _fans / 400_000.0));
    }

    // ------------------------------------------------------------------ results move PR and fans

    [HarmonyPatch(typeof(TournamentEngine), nameof(TournamentEngine.CreatePrizeFundFinalList)), HarmonyPostfix]
    static void Results(DataTournament tournament)
    {
        try
        {
            var final = tournament?.FinalList;
            if (tournament == null || final == null || final.Count == 0 || !_seenTournaments.Add(tournament.Id)) return;
            var level = SponsorTiers.Level(tournament.Tier);
            int[] win = { 0, 1, 2, 4, 6 };
            var count = tournament.Participants?.Count ?? final.Count;
            var mine = GlobalValues.DataTeam;
            var myPlace = 0;
            for (var i = 0; i < final.Count; i++)
            {
                var f = final[i];
                if (f?.TeamId == null) continue;
                if (mine != null && f.TeamId == mine.Id) myPlace = f.Place;
                var gain = f.Place == 1 ? win[level] : f.Place == 2 ? win[level] / 2 : f.Place <= 4 && level >= 3 ? 1 : 0;
                if (gain <= 0 || DataTeams.Get(f.TeamId)?.MainSquad is not { } five) continue;
                for (var k = 0; k < five.Count; k++) DataPlayers.Get(five[k])?.AddPrWithinCeiling(gain);
            }
            if (mine == null || tournament.Participants == null || !tournament.Participants.ContainsKey(mine.Id)) return;
            if (myPlace == 0) myPlace = count;
            var w = level >= 4 ? 1.5 : level == 3 ? 1.0 : level == 2 ? 0.6 : 0.3;
            var pct = myPlace == 1 ? 0.06 : myPlace == 2 ? 0.03 : myPlace <= Math.Max(2, count / 2) ? 0.01 : level >= 2 ? -0.01 : 0;
            if (pct != 0) Grow(pct * w, $"{tournament.Name}: place {myPlace}/{count}");
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[Brand] results: {e.Message}"); }
    }

    // ------------------------------------------------------------------ players like a big club

    [HarmonyPatch(typeof(PlayerPersonalWillingnessCalculator), nameof(PlayerPersonalWillingnessCalculator.Calculate)), HarmonyPostfix]
    static void WillingnessPostfix(DataTeam buyerTeam, ref float __result)
    {
        try
        {
            if (buyerTeam == null || buyerTeam.Id != _fansTeam || _fans <= 0) return;
            __result *= (float)FanFactor;
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[Brand] willingness: {e.Message}"); }
    }

    // ------------------------------------------------------------------ the tab

    static string Fans(long n) => n >= 1_000_000 ? $"{n / 1_000_000.0:0.0} mi" : n >= 10_000 ? $"{n / 1000.0:0} mil" : n.ToString("N0");

    static string FansEn(long n) => n >= 1_000_000 ? $"{n / 1_000_000.0:0.0}M" : n >= 10_000 ? $"{n / 1000.0:0}k" : n.ToString("N0");

    static void Draw(Transform p, TMP_Text style, bool pt)
    {
        var team = GlobalValues.DataTeam;
        if (team == null) return;
        var white = Color.white;
        var pr = ClubPr(team);
        var band = BandOf(pr);
        var next = NextBand(pr);

        Modal.Label(p, style, pt ? "PR DO CLUBE" : "CLUB PR", 18, Modal.Muted, TextAlignmentOptions.Left, new Vector2(-260f, 290f), new Vector2(480f, 28f), true);
        Modal.Label(p, style, $"{pr}", 46, Modal.Accent, TextAlignmentOptions.Left, new Vector2(-260f, 248f), new Vector2(480f, 60f), true);
        var names = new List<string>();
        for (var i = 0; team.MainSquad != null && i < team.MainSquad.Count; i++)
            if (DataPlayers.Get(team.MainSquad[i]) is { } pl) names.Add($"{pl.Nick} {pl.PrRating}");
        Modal.Label(p, style, (pt ? "Média do PR dos cinco titulares: " : "Average PR of the five starters: ") + string.Join(" · ", names),
            15, white, TextAlignmentOptions.TopLeft, new Vector2(-260f, 196f), new Vector2(480f, 50f), false, wrap: true);

        var fansHex = _lastChange > 0.001 ? "#4CD964" : _lastChange < -0.001 ? "#FF5A4F" : "#AEB6C4";
        Modal.Label(p, style, pt ? "FÃS" : "FANS", 18, Modal.Muted, TextAlignmentOptions.Left, new Vector2(260f, 290f), new Vector2(480f, 28f), true);
        Modal.Label(p, style, pt ? Fans(FansOf(team)) : FansEn(FansOf(team)), 46, Modal.Accent, TextAlignmentOptions.Left, new Vector2(260f, 248f), new Vector2(480f, 60f), true);
        Modal.Label(p, style, (pt ? $"Último mês: <color={fansHex}>{_lastChange:+0.0%;-0.0%;0%}</color>   ·   loja e streams: {BankLoansMoney(_lastMerch)}/mês"
                                  : $"Last month: <color={fansHex}>{_lastChange:+0.0%;-0.0%;0%}</color>   ·   store and streams: {BankLoansMoney(_lastMerch)}/month"),
            15, white, TextAlignmentOptions.TopLeft, new Vector2(260f, 196f), new Vector2(480f, 50f), false, wrap: true);

        Modal.Label(p, style, pt ? "FAIXA DE REMUNERAÇÃO DOS PATROCINADORES" : "SPONSOR PAY BAND", 17, Modal.Accent, TextAlignmentOptions.Left, new Vector2(0f, 140f), new Vector2(1000f, 26f), true);
        var bands = string.Join("   ", Bands.Select(b => b == band
            ? $"<color=#4CD964><b>[{b.Name} ×{b.Pay:0.00}]</b></color>"
            : $"<color=#5F6B80>{b.Name} ×{b.Pay:0.00} ({(pt ? "PR" : "PR")} {b.From}+)</color>"));
        Modal.Label(p, style, bands, 16, white, TextAlignmentOptions.Left, new Vector2(0f, 108f), new Vector2(1000f, 30f), false);
        Modal.Label(p, style, next == null
                ? (pt ? "Faixa máxima: cada patrocinador paga 60% a mais do que pagaria a um clube comum." : "Top band: every sponsor pays 60% more than it would an ordinary club.")
                : (pt ? $"Com PR {next.From} nos titulares, a faixa sobe para {next.Name}: patrocínios ×{next.Pay:0.00}." : $"With starters at PR {next.From}, the band rises to {next.Name}: sponsorships ×{next.Pay:0.00}."),
            15, Modal.Muted, TextAlignmentOptions.Left, new Vector2(0f, 80f), new Vector2(1000f, 26f), false);

        string Line(string text) => $"•  {text}";
        var effects = pt
            ? new[]
            {
                Line($"Patrocínios: cada pagamento ×{band.Pay:0.00} (faixa {band.Name}); a tela de patrocinadores mostra o valor-base, antes da faixa."),
                Line("Na hora de assinar, o patrocinador olha o PR dos titulares de hoje."),
                Line($"Loja e streams: uma renda por mês que cresce com os fãs ({BankLoansMoney(_lastMerch)} no último mês)."),
                Line($"Contratações: jogadores querem jogar num clube grande (vontade de assinar ×{FanFactor:0.00})."),
                Line("A diretoria lê os números a cada três meses: torcida crescendo 8%+ no mês dá confiança; caindo 8%+, tira."),
                Line("Os fãs vêm com o PR, o ranking e os títulos; vão embora com eliminações precoces e escândalos (Fraud Watch)."),
                Line("Campeões ganham PR (mais num Major); titulares de um clube com Fraud Watch 70+ perdem PR todo mês."),
            }
            : new[]
            {
                Line($"Sponsors: every payment ×{band.Pay:0.00} (band {band.Name}); the sponsor screen shows the base amount, before the band."),
                Line("When signing, a sponsor looks at the starters' PR today."),
                Line($"Store and streams: a monthly income that grows with the fans ({BankLoansMoney(_lastMerch)} last month)."),
                Line($"Signings: players want to play for a big club (willingness ×{FanFactor:0.00})."),
                Line("The board reads the numbers every three months: fans up 8%+ in a month earns confidence; down 8%+, costs it."),
                Line("Fans come with PR, ranking and titles; they leave with early exits and scandals (Fraud Watch)."),
                Line("Champions gain PR (more at a Major); the starters of a club at Fraud Watch 70+ lose PR every month."),
            };
        Modal.Label(p, style, pt ? "O QUE ISSO FAZ" : "WHAT IT DOES", 17, Modal.Accent, TextAlignmentOptions.Left, new Vector2(0f, 30f), new Vector2(1000f, 26f), true);
        Modal.Label(p, style, string.Join("\n", effects), 15, white, TextAlignmentOptions.TopLeft, new Vector2(0f, -110f), new Vector2(1000f, 250f), false, wrap: true);
    }

    static string BankLoansMoney(int v)
    {
        try { return StringUtils.ToMoneyString(v); }
        catch { return $"${v:N0}"; }
    }

    // ------------------------------------------------------------------ saved data

    sealed class Section : Sidecar.ISection
    {
        public string Name => "brand";

        public void Load(JsonNode? data)
        {
            _fans = _monthStartFans = 0;
            _fansTeam = _month = "";
            _lastMerch = 0;
            _lastChange = 0;
            _seenTournaments.Clear();
            _boardRead = default;
            if (data is not JsonObject o) return;
            if (DateTime.TryParse(o["boardRead"]?.GetValue<string>(), out var br)) _boardRead = br;
            _fans = o["fans"]?.GetValue<long>() ?? 0;
            _monthStartFans = o["monthStart"]?.GetValue<long>() ?? _fans;
            _fansTeam = o["team"]?.GetValue<string>() ?? "";
            _month = o["month"]?.GetValue<string>() ?? "";
            _lastMerch = o["merch"]?.GetValue<int>() ?? 0;
            _lastChange = o["change"]?.GetValue<double>() ?? 0;
            if (o["seen"] is JsonArray seen)
                foreach (var s in seen) if (s?.GetValue<string>() is { } id) _seenTournaments.Add(id);
        }

        public JsonNode? Save() => new JsonObject
        {
            ["fans"] = _fans, ["monthStart"] = _monthStartFans, ["team"] = _fansTeam, ["month"] = _month,
            ["merch"] = _lastMerch, ["change"] = _lastChange, ["boardRead"] = _boardRead.ToString("yyyy-MM-dd"),
            ["seen"] = new JsonArray(_seenTournaments.TakeLast(200).Select(s => (JsonNode)s).ToArray()),
        };
    }
}
