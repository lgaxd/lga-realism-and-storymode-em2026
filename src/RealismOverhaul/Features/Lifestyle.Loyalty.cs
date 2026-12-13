using System.Text.Json.Nodes;
using HarmonyLib;
using RealismOverhaul.Infrastructure;
using TMPro;
using UnityEngine;

namespace RealismOverhaul.Features;

/// Player loyalty and the CEO's guilt.
///
/// Every player at the CEO's club has a life outside the server (a backstory, some with real money
/// needs) and a history with the CEO:
///   - ORIGINAL: was in the squad on the CEO's first day at the club;
///   - VETERAN: two years or more at the club;
///   - TOOK LESS: renewed for a lower wage to stay.
/// Taking one of them out of the five, sending them to the academy or selling them costs integrity
/// and the player's morale, and the rest of the loyal ones take note. Leaving by their own request,
/// or retiring, costs nothing.
///
/// Integrity, in turn, is how players read the CEO at the table: a mercenary CEO (integrity 40 or
/// less) finds players less willing to sign; a CEO with a clean name (85+) finds them a little more.
///
/// Life events can be about these stories: the condition words story_*, need, original, veteran,
/// loyal and benched pick a player who fits, and that player is the event's {player}; "m±n" moves
/// their morale by n%.
public static partial class Lifestyle
{
    sealed record Story(string Id, int Need, string Pt, string En);

    static readonly Story[] Stories =
    {
        new("mother", 2, "Sustenta a mãe, que não pode mais trabalhar.", "Supports a mother who can no longer work."),
        new("home", 2, "Manda metade do salário para a família no interior.", "Sends half the salary to family back home."),
        new("debt", 2, "Ainda paga uma dívida antiga de apostas.", "Still paying off an old gambling debt."),
        new("baby", 1, "Tem um filho pequeno em casa.", "Has a small child at home."),
        new("student", 1, "Paga a faculdade à noite, entre um treino e outro.", "Pays for night classes between practices."),
        new("house", 1, "Junta dinheiro para dar uma casa aos pais.", "Saving up to buy the parents a house."),
        new("quitjob", 1, "Largou um emprego estável para tentar a carreira.", "Quit a steady job to go pro."),
        new("grandma", 1, "Cresceu com a avó, que ainda assiste a todos os jogos.", "Grew up with a grandmother who still watches every match."),
        new("comeback", 0, "Voltou de uma lesão no pulso que quase encerrou a carreira.", "Came back from a wrist injury that nearly ended the career."),
        new("comfortable", 0, "Vem de família confortável; joga por títulos, não por dinheiro.", "Comes from a comfortable family; plays for titles, not money."),
        new("streamer", 0, "Ganha mais com a stream do que com o salário.", "Earns more from streaming than from the salary."),
        new("quiet", 0, "De poucas palavras; é o primeiro a chegar e o último a sair.", "Says little; first in, last out."),
    };

    sealed class Bond
    {
        public string Nick = "", Story = "";
        public bool Original, PayCut, InFive;
        public DateTime Joined, Benched, Guilt;
        public int Wage;
        public long Signed;
    }

    static readonly Dictionary<string, Bond> _bonds = new();
    static string _bondTeam = "";

    /// When the player joined the club, as the game knows it (today if it doesn't).
    static DateTime JoinedOf(DataPlayer p)
    {
        var d = new DateTime(p.JoinDate.Ticks);
        return d.Year >= 1990 && d <= Today ? d : Today;
    }

    static bool Veteran(Bond b) => b.Joined != default && (Today - b.Joined).Days >= 730;

    /// Before streaming paid anyone's rent, the same player worked nights at a LAN house.
    static string StoryText(Story s, bool pt) => s.Id == "streamer" && Today.Year < 2012
        ? (pt ? "Trabalha à noite numa lan house para completar a renda." : "Works nights at a LAN house to make ends meet.")
        : pt ? s.Pt : s.En;

    static Story StoryOf(Bond b) => Stories.FirstOrDefault(s => s.Id == b.Story) ?? Stories[^1];

    /// A story that stays the same for a player, whatever the run.
    static string PickStory(string id)
    {
        uint h = 2166136261;
        foreach (var c in id) h = (h ^ c) * 16777619;
        return Stories[h % (uint)Stories.Length].Id;
    }

    static float MercenaryFactor => _integrity <= 25 ? 0.8f : _integrity <= 40 ? 0.9f : _integrity >= 85 ? 1.08f : 1f;

    static List<string> Squad(DataTeam team)
    {
        var ids = new List<string>();
        var full = team.FullSquad;
        for (var i = 0; full != null && i < full.Count; i++) ids.Add(full[i]);
        var five = team.MainSquad;
        for (var i = 0; five != null && i < five.Count; i++) if (!ids.Contains(five[i])) ids.Add(five[i]);
        return ids;
    }

    static bool InFive(DataTeam team, string id) => team.MainSquad != null && team.MainSquad.Contains(id);

    /// Meets the players the CEO doesn't know yet. On the first day at a club, everyone there is an original.
    static void EnsureBonds(DataTeam team)
    {
        if (team == null) return;
        var arriving = _bondTeam != team.Id;
        if (arriving)
        {
            _bonds.Clear();
            _bondTeam = team.Id;
        }
        foreach (var id in Squad(team))
        {
            if (_bonds.ContainsKey(id)) continue;
            var p = DataPlayers.Get(id);
            if (p == null) continue;
            _bonds[id] = new Bond
            {
                Nick = p.Nick, Story = PickStory(id), Original = arriving, Joined = JoinedOf(p), InFive = InFive(team, id),
                Wage = p.Contract?.Salary ?? p.Salary, Signed = p.Contract?.StartDate.Ticks ?? 0,
            };
        }
    }

    static int Hurt(Bond b) => Math.Min(6, (b.Original ? 2 : 0) + (Veteran(b) ? 2 : 0) + (b.PayCut ? 3 : 0));

    static string Badges(Bond b, bool pt)
    {
        var tags = new List<string>();
        if (b.Original) tags.Add(pt ? "ORIGINAL" : "ORIGINAL");
        if (Veteran(b)) tags.Add(pt ? "VETERANO" : "VETERAN");
        if (b.PayCut) tags.Add(pt ? "ACEITOU GANHAR MENOS" : "TOOK LESS");
        return string.Join(" · ", tags);
    }

    static void Morale(DataPlayer? p, int pct)
    {
        var a = p?.Attributes;
        if (a == null || pct == 0 || !a.AttributesDictionary.ContainsKey(AttributeType.Morale)) return;
        var v = a.GetValue(AttributeType.Morale);
        a.SetValue(AttributeType.Morale, Math.Clamp(v * (1f + pct / 100f), Attributes.MinValue, Attributes.MaxValue), false, false);
    }

    /// Every week: who left the five, who left the club, who renewed for less.
    static void LoyaltyWeek(DataTeam team, DateTime today)
    {
        if (team == null) return;
        EnsureBonds(team);
        var pt = Pt;
        var squad = Squad(team);
        var academy = team.GetAcademyTeam()?.Id;

        foreach (var (id, b) in _bonds.ToList())
        {
            var p = DataPlayers.Get(id);
            if (squad.Contains(id))
            {
                if (p != null)
                {
                    var wage = p.Contract?.Salary ?? p.Salary;
                    var signed = p.Contract?.StartDate.Ticks ?? 0;
                    if (b.Signed != 0 && signed != b.Signed && b.Wage > 0 && wage < b.Wage * 0.95 && !b.PayCut)
                    {
                        b.PayCut = true;
                        Plugin.Log.LogInfo($"[Lifestyle] {b.Nick} renewed for less ({b.Wage} -> {wage})");
                        Mail(team, pt ? $"{b.Nick} aceitou ganhar menos" : $"{b.Nick} took a pay cut",
                            pt ? $"{b.Nick} renovou por {Money(wage)}, menos do que ganhava, para ficar no {team.Name}. Os outros viram. Se um dia você tirar {b.Nick} do time, eles também vão ver."
                               : $"{b.Nick} renewed for {Money(wage)}, less than before, to stay at {team.Name}. The others saw it. If you ever drop {b.Nick}, they'll see that too.");
                    }
                    b.Wage = wage;
                    b.Signed = signed;
                }
                var five = InFive(team, id);
                if (b.InFive && !five) Betrayed(team, p, b, pt ? "foi para o banco" : "was benched", today);
                if (five) b.Benched = default;
                b.InFive = five;
                continue;
            }

            _bonds.Remove(id);
            if (p == null || p.Retired || p.WillRetire) continue;
            if (p.TeamId == academy) { Betrayed(team, p, b, pt ? "foi rebaixado para a academia" : "was sent down to the academy", today); continue; }
            if (p.WantsTransfer) continue;
            Betrayed(team, p, b, pt ? "saiu do clube" : "left the club", today);
        }
        EnsureBonds(team);
    }

    static void Betrayed(DataTeam team, DataPlayer? p, Bond b, string what, DateTime today)
    {
        b.Benched = today;
        var hurt = Hurt(b);
        // Rotating the same player in and out is one decision, not one a week.
        if (hurt <= 0 || (b.Guilt != default && (today - b.Guilt).Days < 60)) return;
        b.Guilt = today;
        var pt = Pt;
        Integrity_(-hurt);
        Morale(p, -12);
        foreach (var (otherId, other) in _bonds)
            if (other != b && Hurt(other) > 0) Morale(DataPlayers.Get(otherId), -4);
        var why = b.PayCut ? (pt ? "aceitou ganhar menos para ficar" : "took a pay cut to stay")
            : b.Original ? (pt ? "estava aqui desde o seu primeiro dia" : "had been here since your first day")
            : (pt ? "está no clube há mais de dois anos" : "has been at the club for over two years");
        Plugin.Log.LogInfo($"[Lifestyle] {b.Nick} {what}: integrity -{hurt}");
        Mail(team, pt ? $"{b.Nick} {what}" : $"{b.Nick} {what}",
            pt ? $"{b.Nick} {why}. Pode ser a decisão certa para o time, mas o elenco leu de outro jeito: lealdade aqui não vale nada.\n\nIntegridade −{hurt}. A moral de {b.Nick} caiu, e a dos outros que estão aqui há tempo também."
               : $"{b.Nick} {why}. It may be the right call for the team, but the squad read it another way: loyalty is worth nothing here.\n\nIntegrity −{hurt}. {b.Nick}'s morale dropped, and so did that of the others who've been here a while.");
    }

    // ------------------------------------------------------------------ the catalog's player words

    static bool IsPlayerWord(string w) => w.StartsWith("story_") || w is "need" or "original" or "veteran" or "loyal" or "benched" or "paycut";

    static bool PlayerFits(string word, string id, DataTeam team)
    {
        if (!_bonds.TryGetValue(id, out var b)) return false;
        return word switch
        {
            "need" => StoryOf(b).Need >= 2,
            "original" => b.Original,
            "veteran" => Veteran(b),
            "loyal" => Hurt(b) > 0,
            "paycut" => b.PayCut,
            "benched" => b.Benched != default && (Today - b.Benched).Days <= 45 && !InFive(team, id),
            _ => b.Story == word["story_".Length..],
        };
    }

    /// The players an event's player words point at (all of the squad when it has none).
    static List<string> Candidates(IEnumerable<string> conditions, DataTeam team)
    {
        EnsureBonds(team);
        var words = conditions.Select(c => (not: c.StartsWith("!"), word: c.TrimStart('!'))).Where(c => IsPlayerWord(c.word)).ToList();
        return Squad(team).Where(id => DataPlayers.Get(id) != null && words.All(c => PlayerFits(c.word, id, team) != c.not)).ToList();
    }

    // ------------------------------------------------------------------ signing a mercenary's offer

    [HarmonyPatch(typeof(PlayerPersonalWillingnessCalculator), nameof(PlayerPersonalWillingnessCalculator.Calculate)), HarmonyPostfix]
    static void WillingnessPostfix(DataTeam buyerTeam, ref float __result)
    {
        try
        {
            if (!_started || buyerTeam == null || !DataTeam.IsOwnedByUser(buyerTeam)) return;
            var f = MercenaryFactor;
            if (f != 1f) __result *= f;
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[Lifestyle] willingness: {e.Message}"); }
    }

    // ------------------------------------------------------------------ the tab

    static void DrawPlayers(Transform p, TMP_Text style, bool pt)
    {
        var team = GlobalValues.DataTeam;
        if (!_started || team == null)
        {
            Modal.Label(p, style, pt ? "As histórias começam no próximo dia do calendário." : "The stories start on the next calendar day.",
                22, Modal.Muted, TextAlignmentOptions.Center, new Vector2(0f, 100f), new Vector2(1000f, 40f), false);
            return;
        }
        EnsureBonds(team);
        var white = UnityEngine.Color.white;
        Modal.Label(p, style, pt ? "QUEM ESTÁ NO SEU ELENCO" : "WHO IS IN YOUR SQUAD", 17, Modal.Accent, TextAlignmentOptions.Left, new Vector2(0f, 300f), new Vector2(1000f, 26f), true);
        var rows = Squad(team).Where(_bonds.ContainsKey).Take(10).ToList();
        for (var i = 0; i < rows.Count; i++)
        {
            var id = rows[i];
            var b = _bonds[id];
            var story = StoryOf(b);
            var y = 256f - i * 50f;
            var five = InFive(team, id);
            UiKit.Image(p, $"Bond{i}", Modal.CardColor, Modal.Mid, Modal.Mid, Modal.Mid, new Vector2(0f, y), new Vector2(1000f, 46f));
            var badges = Badges(b, pt);
            var where = five ? "" : $"   <color=#FFC83D>{(pt ? "NO BANCO" : "BENCHED")}</color>";
            Modal.Label(p, style, $"<b>{DataPlayers.Get(id)?.Nick ?? b.Nick}</b>{(badges.Length > 0 ? $"   <color=#4CD964><size=13>{badges}</size></color>" : "")}{where}",
                16, white, TextAlignmentOptions.Left, new Vector2(-250f, y), new Vector2(480f, 40f), false);
            Modal.Label(p, style, $"<color={(story.Need >= 2 ? "#FFC83D" : "#AEB6C4")}>{StoryText(story, pt)}</color>",
                14, white, TextAlignmentOptions.Left, new Vector2(250f, y), new Vector2(490f, 40f), false, wrap: true);
        }
        var f = MercenaryFactor;
        var read = f < 1f ? (pt ? $"<color=#FF5A4F>Os jogadores te veem como mercenário: vontade de assinar ×{f:0.00}.</color>" : $"<color=#FF5A4F>Players see you as a mercenary: willingness to sign ×{f:0.00}.</color>")
            : f > 1f ? (pt ? $"<color=#4CD964>Seu nome limpo pesa a favor: vontade de assinar ×{f:0.00}.</color>" : $"<color=#4CD964>Your clean name helps: willingness to sign ×{f:0.00}.</color>")
            : (pt ? "Os jogadores te veem como um CEO comum: nem mercenário, nem exemplo." : "Players see you as an ordinary CEO: no mercenary, no example.");
        Modal.Label(p, style,
            (pt ? "Tirar do time, rebaixar ou vender um ORIGINAL, VETERANO ou quem ACEITOU GANHAR MENOS custa integridade e a moral deles. Integridade 40 ou menos: mercenário; 85 ou mais: nome limpo.\n"
                : "Dropping, sending down or selling an ORIGINAL, a VETERAN or someone who TOOK LESS costs integrity and their morale. Integrity 40 or less: mercenary; 85 or more: clean name.\n") + read,
            15, white, TextAlignmentOptions.TopLeft, new Vector2(0f, -258f), new Vector2(1000f, 60f), false, wrap: true);
    }

    // ------------------------------------------------------------------ saved data

    static void LoadBonds(JsonObject o)
    {
        _bonds.Clear();
        _bondTeam = o["bondTeam"]?.GetValue<string>() ?? "";
        if (o["bonds"] is not JsonObject bonds) return;
        foreach (var (id, n) in bonds)
        {
            if (n is not JsonObject x) continue;
            _bonds[id] = new Bond
            {
                Nick = x["nick"]?.GetValue<string>() ?? "", Story = x["story"]?.GetValue<string>() ?? PickStory(id),
                Original = x["original"]?.GetValue<bool>() ?? false, PayCut = x["payCut"]?.GetValue<bool>() ?? false,
                InFive = x["inFive"]?.GetValue<bool>() ?? false,
                Joined = DateTime.TryParse(x["joined"]?.GetValue<string>(), out var j) ? j : default,
                Benched = DateTime.TryParse(x["benched"]?.GetValue<string>(), out var bd) ? bd : default,
                Guilt = DateTime.TryParse(x["guilt"]?.GetValue<string>(), out var g) ? g : default,
                Wage = x["wage"]?.GetValue<int>() ?? 0, Signed = x["signed"]?.GetValue<long>() ?? 0,
            };
        }
    }

    static void SaveBonds(JsonObject o)
    {
        o["bondTeam"] = _bondTeam;
        var bonds = new JsonObject();
        foreach (var (id, b) in _bonds)
            bonds[id] = new JsonObject
            {
                ["nick"] = b.Nick, ["story"] = b.Story, ["original"] = b.Original, ["payCut"] = b.PayCut, ["inFive"] = b.InFive,
                ["joined"] = b.Joined.ToString("yyyy-MM-dd"), ["benched"] = b.Benched.ToString("yyyy-MM-dd"), ["guilt"] = b.Guilt.ToString("yyyy-MM-dd"),
                ["wage"] = b.Wage, ["signed"] = b.Signed,
            };
        o["bonds"] = bonds;
    }
}
