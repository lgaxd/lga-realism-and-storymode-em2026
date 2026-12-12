using System.Text.Json.Nodes;
using RealismOverhaul.Infrastructure;
using TMPro;
using UnityEngine;

namespace RealismOverhaul.Features;

/// The CEO's own businesses, bought with personal money: a LAN house, a peripherals brand, a
/// games school, an esports bar, a content studio, a VR arena, an AI training app. Each can be
/// bought only in its years, and its returns and its value follow the times: a LAN house is a
/// gold mine in 2002 and a burden by 2015; a VR arena dies with the pandemic.
///
/// Profit (or loss) comes in on the 1st, as a share of what was paid, with good and bad months.
/// Running a business yourself pays more but costs health every week; a manager costs nothing in
/// health. A business sells for what it is worth that year. Owning one sets the catalog flag
/// biz_&lt;id&gt;, so life events can be about it (Data/LifeEvents/business.json).
public static partial class Lifestyle
{
    sealed record Venture(string Id, string[] Name, string[] Text, int BuyFrom, int BuyTo, double Cost, int OwnerHealth,
        (int Year, double Pct)[] Yield, (int Year, double Index)[] Value, double Noise);

    static readonly Venture[] Ventures =
    {
        new("lan", new[] { "Lan house", "LAN house" },
            new[] { "Vinte máquinas perto de uma escola. Vive cheia enquanto internet boa em casa for rara.", "Twenty machines by a school. Packed for as long as good home internet stays rare." },
            2000, 2015, 4, 1, new[] { (2000, 6.0), (2004, 5.0), (2007, 3.5), (2010, 1.5), (2013, 0.0), (2016, -1.5) },
            new[] { (2000, 1.0), (2004, 1.2), (2008, 1.0), (2011, 0.6), (2014, 0.3), (2018, 0.15) }, 0.5),
        new("peripherals", new[] { "Marca de periféricos", "Peripherals brand" },
            new[] { "Mouses, teclados e headsets com o seu nome. Vende mais quando o seu clube está no topo.", "Mice, keyboards and headsets with your name on. Sells more when your club is on top." },
            2002, 2100, 7, 1, new[] { (2002, 2.0), (2008, 3.0), (2013, 4.5), (2020, 4.0), (2027, 3.0) },
            new[] { (2002, 1.0), (2010, 1.3), (2016, 1.8), (2022, 1.6), (2030, 1.4) }, 0.7),
        new("school", new[] { "Escola de games", "Games school" },
            new[] { "Aulas para amadores que sonham em virar profissionais. Renda estável; dar aula cansa.", "Classes for amateurs dreaming of going pro. Steady income; teaching is tiring." },
            2004, 2100, 3, 2, new[] { (2004, 2.5), (2012, 3.5), (2018, 4.0), (2026, 3.0) },
            new[] { (2004, 1.0), (2012, 1.2), (2018, 1.4), (2028, 1.3) }, 0.3),
        new("bar", new[] { "Bar de esports", "Esports bar" },
            new[] { "Telões, cerveja e torcida nos dias de final. Depende de gente reunida.", "Big screens, beer and crowds on final days. It depends on people gathering." },
            2012, 2100, 5, 1, new[] { (2012, 2.5), (2016, 4.5), (2019, 4.0), (2020, -4.0), (2021, -2.0), (2022, 3.0), (2028, 3.0) },
            new[] { (2012, 1.0), (2018, 1.5), (2020, 0.8), (2023, 1.2), (2030, 1.3) }, 0.5),
        new("studio", new[] { "Estúdio de conteúdo", "Content studio" },
            new[] { "Vídeos, lives e podcasts para marcas e jogadores. Cresce com o streaming.", "Videos, streams and podcasts for brands and players. Grows with streaming." },
            2009, 2100, 4, 1, new[] { (2009, 1.5), (2013, 3.0), (2016, 4.5), (2022, 3.5), (2027, 1.5) },
            new[] { (2009, 1.0), (2016, 2.0), (2022, 1.8), (2028, 1.0) }, 0.6),
        new("vr", new[] { "Arena de realidade virtual", "VR arena" },
            new[] { "Óculos de VR por hora, num shopping. Novidade é dinheiro; até a novidade passar.", "VR headsets by the hour, in a mall. Novelty is money; until it wears off." },
            2016, 2023, 6, 1, new[] { (2016, 5.0), (2018, 3.5), (2019, 2.0), (2020, -5.0), (2022, -1.0) },
            new[] { (2016, 1.0), (2019, 0.8), (2020, 0.4), (2023, 0.3) }, 0.5),
        new("aiapp", new[] { "App de treino com IA", "AI training app" },
            new[] { "Um treinador de IA no celular de milhares de amadores. Pode explodir ou ser copiado.", "An AI coach on thousands of amateurs' phones. It may blow up or be copied." },
            2025, 2100, 6, 1, new[] { (2025, 3.0), (2028, 5.0), (2032, 2.0) },
            new[] { (2025, 1.0), (2028, 2.2), (2032, 1.2) }, 1.0),
    };

    sealed class Owned
    {
        public string Id = "";
        public int Paid, Last, Total;
        public DateTime Since;
        public bool Manager;
    }

    static readonly List<Owned> _owned = new();

    static Venture? VentureOf(string id) => Ventures.FirstOrDefault(v => v.Id == id);

    /// The value of a piecewise curve in a (fractional) year, straight lines between the points.
    static double Curve((int Year, double V)[] points, DateTime when)
    {
        var y = when.Year + (when.DayOfYear - 1) / 365.0;
        if (y <= points[0].Year) return points[0].V;
        for (var i = 1; i < points.Length; i++)
            if (y < points[i].Year)
            {
                var (y0, v0) = points[i - 1];
                var (y1, v1) = points[i];
                return v0 + (v1 - v0) * (y - y0) / (y1 - y0);
            }
        return points[^1].V;
    }

    static int CostOf(Venture v) => (int)Math.Round(v.Cost * _baseSalary);

    static int WorthOf(Owned o, DateTime today)
    {
        var v = VentureOf(o.Id);
        if (v == null) return 0;
        return (int)Math.Round(o.Paid * Curve(v.Value, today) / Math.Max(0.05, Curve(v.Value, o.Since)));
    }

    /// The club's standing sells a peripherals brand.
    static double Fame()
    {
        try
        {
            var team = GlobalValues.DataTeam;
            if (team == null) return 1;
            var rank = Vrs.WorldRank(team);
            return rank <= 10 ? 1.6 : rank <= 30 ? 1.3 : rank <= 80 ? 1.0 : 0.7;
        }
        catch { return 1; }
    }

    static int BusinessHealth => _owned.Where(o => !o.Manager).Sum(o => -(VentureOf(o.Id)?.OwnerHealth ?? 0));

    /// On the 1st: each business's month. Returns the sum, for the month's decision.
    static int BusinessMonth(DateTime today)
    {
        var pt = Pt;
        var sum = 0;
        foreach (var o in _owned)
        {
            var v = VentureOf(o.Id);
            if (v == null) continue;
            var pct = Curve(v.Yield, today) / 100.0;
            var luck = 1 + v.Noise * (_rng.NextDouble() * 2 - 1);
            if (pct > 0 && _rng.NextDouble() < 0.08) luck = -0.5; // a bad month happens to everyone
            var mode = o.Manager ? 1.0 : 1.35;
            var fame = o.Id == "peripherals" ? Fame() : 1.0;
            var profit = (int)Math.Round(o.Paid * pct * luck * mode * fame);
            o.Last = profit;
            o.Total += profit;
            sum += profit;
            if (profit != 0) Note(profit, pt ? $"{v.Name[0]}: {(profit >= 0 ? "lucro" : "prejuízo")} do mês" : $"{v.Name[1]}: the month's {(profit >= 0 ? "profit" : "loss")}");
        }
        if (_owned.Count > 0) Plugin.Log.LogInfo($"[Lifestyle] businesses: {sum:+0;-0} this month ({string.Join(", ", _owned.Select(o => $"{o.Id} {o.Last:+0;-0}"))})");
        return sum;
    }

    static void Buy(Venture v)
    {
        var cost = CostOf(v);
        if (_wallet < cost || _owned.Any(o => o.Id == v.Id)) return;
        var pt = Pt;
        Note(-cost, pt ? $"Compra: {v.Name[0]}" : $"Bought: {v.Name[1]}");
        _owned.Add(new Owned { Id = v.Id, Paid = cost, Since = Today });
        _flags.Add("biz_" + v.Id);
        Plugin.Log.LogInfo($"[Lifestyle] bought {v.Id} for {cost}");
    }

    static void Sell(Owned o)
    {
        var v = VentureOf(o.Id);
        var worth = WorthOf(o, Today);
        var pt = Pt;
        Note(worth, pt ? $"Venda: {v?.Name[0] ?? o.Id}" : $"Sold: {v?.Name[1] ?? o.Id}");
        _owned.Remove(o);
        _flags.Remove("biz_" + o.Id);
        Plugin.Log.LogInfo($"[Lifestyle] sold {o.Id} for {worth} (paid {o.Paid}, made {o.Total} while owned)");
    }

    // ------------------------------------------------------------------ the tab

    static string Trend(Venture v, DateTime today, bool pt)
    {
        var now = Curve(v.Yield, today);
        var later = Curve(v.Yield, today.AddYears(2));
        var word = later > now + 0.5 ? (pt ? "em alta" : "rising") : later < now - 0.5 ? (pt ? "em queda" : "falling") : (pt ? "estável" : "steady");
        var color = later > now + 0.5 ? "#4CD964" : later < now - 0.5 ? "#FF5A4F" : "#AEB8CC";
        return $"<color={color}>{word}</color>";
    }

    static void DrawBusinesses(Transform p, TMP_Text style, bool pt)
    {
        if (!_started)
        {
            Modal.Label(p, style, pt ? "Os negócios começam no próximo dia do calendário." : "Businesses start on the next calendar day.",
                22, Modal.Muted, TextAlignmentOptions.Center, new Vector2(0f, 100f), new Vector2(1000f, 40f), false);
            return;
        }
        var today = Today;
        var white = UnityEngine.Color.white;
        var last = _owned.Sum(o => o.Last);
        var worth = _owned.Sum(o => WorthOf(o, today));
        Modal.Label(p, style, pt ? "SEUS NEGÓCIOS" : "YOUR BUSINESSES", 18, Modal.Muted, TextAlignmentOptions.Left, new Vector2(-260f, 290f), new Vector2(480f, 28f), true);
        Modal.Label(p, style, (pt ? $"Dinheiro pessoal: <b>{Money(_wallet)}</b>" : $"Personal money: <b>{Money(_wallet)}</b>") +
                (_owned.Count > 0
                    ? (pt ? $"   ·   último mês <color={(last >= 0 ? "#4CD964" : "#FF5A4F")}>{(last >= 0 ? "+" : "")}{Money(last)}</color>   ·   valem {Money(worth)}"
                          : $"   ·   last month <color={(last >= 0 ? "#4CD964" : "#FF5A4F")}>{(last >= 0 ? "+" : "")}{Money(last)}</color>   ·   worth {Money(worth)}")
                    : (pt ? "   ·   o lucro entra todo dia 1º; tocar você mesmo rende mais e cansa" : "   ·   profit comes in on the 1st; running it yourself pays more and tires you")),
            17, white, TextAlignmentOptions.Left, new Vector2(0f, 256f), new Vector2(1000f, 26f), false);

        var rows = Ventures.Where(v => _owned.Any(o => o.Id == v.Id) || (today.Year >= v.BuyFrom && today.Year <= v.BuyTo)).ToList();
        if (rows.Count == 0)
        {
            Modal.Label(p, style, pt ? "Nenhum negócio à venda nesta época." : "No business for sale in these years.", 20, Modal.Muted,
                TextAlignmentOptions.Center, new Vector2(0f, 120f), new Vector2(1000f, 30f), false);
            return;
        }
        var height = Math.Min(92f, 470f / rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            var v = rows[i];
            var o = _owned.FirstOrDefault(x => x.Id == v.Id);
            var y = 200f - i * height;
            UiKit.Image(p, $"Card{i}", Modal.CardColor, Modal.Mid, Modal.Mid, Modal.Mid, new Vector2(0f, y), new Vector2(1000f, height - 8f));
            Modal.Label(p, style, (pt ? v.Name[0] : v.Name[1]).ToUpperInvariant(), 19, white, TextAlignmentOptions.Left, new Vector2(-190f, y + 22f), new Vector2(600f, 26f), true);
            string line;
            if (o != null)
            {
                var w = WorthOf(o, today);
                line = pt
                    ? $"Seu desde {o.Since:MM/yyyy}   ·   último mês <color={(o.Last >= 0 ? "#4CD964" : "#FF5A4F")}>{(o.Last >= 0 ? "+" : "")}{Money(o.Last)}</color>   ·   vale {Money(w)}   ·   mercado {Trend(v, today, pt)}"
                    : $"Yours since {o.Since:MM/yyyy}   ·   last month <color={(o.Last >= 0 ? "#4CD964" : "#FF5A4F")}>{(o.Last >= 0 ? "+" : "")}{Money(o.Last)}</color>   ·   worth {Money(w)}   ·   market {Trend(v, today, pt)}";
            }
            else
            {
                var pct = Curve(v.Yield, today);
                line = (pt ? v.Text[0] : v.Text[1]) + (pt ? $"   ·   hoje rende ~{pct:0.#}%/mês, {Trend(v, today, pt)}" : $"   ·   returns ~{pct:0.#}%/month today, {Trend(v, today, pt)}");
            }
            Modal.Label(p, style, line, 15, Modal.Muted, TextAlignmentOptions.Left, new Vector2(-190f, y - 8f), new Vector2(600f, 40f), false, wrap: true);

            if (o == null)
            {
                var cost = CostOf(v);
                var key = $"buy_{v.Id}";
                var can = _wallet >= cost;
                var b = Modal.Button(p, $"Buy{i}", style, _armed == key ? (pt ? $"CONFIRMAR {Money(cost)}?" : $"CONFIRM {Money(cost)}?") : (pt ? $"COMPRAR · {Money(cost)}" : $"BUY · {Money(cost)}"),
                    16, !can ? Modal.OffButton : _armed == key ? Modal.ConfirmButton : Modal.GoButton, new Vector2(355f, y), new Vector2(270f, 44f), () =>
                    {
                        if (_armed != key) { _armed = key; CeoCareer.Redraw(); return; }
                        _armed = "";
                        Buy(v);
                        CeoCareer.Redraw();
                    });
                b.interactable = can;
            }
            else
            {
                var owned = o;
                Modal.Button(p, $"Mode{i}", style,
                    owned.Manager ? (pt ? "GERENTE\n<size=13>sem cansaço</size>" : "MANAGER\n<size=13>no strain</size>")
                                  : (pt ? $"VOCÊ TOCA\n<size=13>saúde −{v.OwnerHealth}/sem</size>" : $"YOU RUN IT\n<size=13>health −{v.OwnerHealth}/wk</size>"),
                    15, Modal.OffButton, new Vector2(285f, y), new Vector2(150f, 50f), () =>
                    {
                        owned.Manager = !owned.Manager;
                        CeoCareer.Redraw();
                    });
                var key = $"sell_{v.Id}";
                var w = WorthOf(owned, today);
                Modal.Button(p, $"Sell{i}", style, _armed == key ? (pt ? "CONFIRMAR?" : "CONFIRM?") : (pt ? $"VENDER\n<size=13>{Money(w)}</size>" : $"SELL\n<size=13>{Money(w)}</size>"),
                    15, _armed == key ? Modal.ConfirmButton : Modal.OffButton, new Vector2(435f, y), new Vector2(130f, 50f), () =>
                    {
                        if (_armed != key) { _armed = key; CeoCareer.Redraw(); return; }
                        _armed = "";
                        Sell(owned);
                        CeoCareer.Redraw();
                    });
            }
        }
    }

    // ------------------------------------------------------------------ saved data

    static void LoadBusinesses(JsonObject o)
    {
        if (o["businesses"] is not JsonArray list) return;
        foreach (var x in list.OfType<JsonObject>())
            _owned.Add(new Owned
            {
                Id = x["id"]?.GetValue<string>() ?? "",
                Paid = x["paid"]?.GetValue<int>() ?? 0,
                Last = x["last"]?.GetValue<int>() ?? 0,
                Total = x["total"]?.GetValue<int>() ?? 0,
                Manager = x["manager"]?.GetValue<bool>() ?? false,
                Since = DateTime.TryParse(x["since"]?.GetValue<string>(), out var d) ? d : default,
            });
        _owned.RemoveAll(b => VentureOf(b.Id) == null);
    }

    static JsonArray SaveBusinesses() => new(_owned.Select(b => (JsonNode)new JsonObject
    {
        ["id"] = b.Id, ["paid"] = b.Paid, ["last"] = b.Last, ["total"] = b.Total, ["manager"] = b.Manager,
        ["since"] = b.Since.ToString("yyyy-MM-dd"),
    }).ToArray());
}
