using System.Runtime.CompilerServices;
using Ashi.Core;
using Ashi.Legs;

namespace Ashi;

/// <summary>点の種類: question / note / origin / idea / owner。線の種類: parent / bridge / note / merged / origin / idea / near</summary>
public sealed record MapNode
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>画面で開く先</summary>
    public string? Href { get; set; }
    /// <summary>owner / self</summary>
    public string? Track { get; set; }
    public string? Status { get; set; }
    public string? Theme { get; set; }
    /// <summary>大きさ (歩いた回数など)</summary>
    public double Weight { get; set; }
    /// <summary>生まれた時刻。時間を巻き戻して育ち方を見るのに使う</summary>
    public string At { get; set; } = "";

    public bool Equals(MapNode? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record MapLink
{
    public string Source { get; set; } = "";
    public string Target { get; set; } = "";
    public string Kind { get; set; } = "";
    /// <summary>near のときの近さ</summary>
    public double? Strength { get; set; }
    public string At { get; set; } = "";

    public bool Equals(MapLink? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record ThoughtMap
{
    public List<MapNode> Nodes { get; set; } = [];
    public List<MapLink> Links { get; set; } = [];
    public List<string> Themes { get; set; } = [];

    public bool Equals(ThoughtMap? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}


/// <summary>
/// 思考のつながりの地図 (/map の 3D グラフ) の材料。足が持っている記録だけから組む (map.ts)。
///   parent:  歩いていてこの問いが生まれた (parentId)
///   bridge:  個性の問いから先回りの問いへ持ち帰った (親が self の owner の問い)
///   note:    問いを歩いてノートを書いた
///   merged:  内省で統合した (mergedInto)
///   origin:  どこから生まれたか (持ち主との対話・X の会話・持ち主の地図・問い探し)
///   idea:    ノートから思いついた橋の候補と、その持ち込み先のテーマ
///   near:    文字の近さ (bigram の Jaccard)。頭が意識して結んだものではない、ゆるい連想
/// テーマは点にせず色分けとまとまりにだけ使う
/// </summary>
public static class Map
{
    /// <summary>near の線を引く近さ。統合の候補 (0.25) より少し上にして、線を減らす</summary>
    public const double Near = 0.3;

    private static readonly Dictionary<string, string> OriginLabel = new()
    {
        ["chat"] = "持ち主との対話",
        ["profile"] = "持ち主の地図",
        ["seed"] = "問い探し",
        ["stranger"] = "よそ者との対話",
    };

    private static string Later(string a, string b) => string.CompareOrdinal(a, b) > 0 ? a : b;

    public static ThoughtMap BuildThoughtMap(
        IReadOnlyList<Question> questions,
        IReadOnlyList<Note> notes,
        IReadOnlyList<BridgeIdea> bridges,
        IReadOnlyList<string>? ownerHandles = null)
    {
        var nodes = new Dictionary<string, MapNode>(StringComparer.Ordinal);
        var links = new List<MapLink>();
        var byId = new Dictionary<string, Question>(StringComparer.Ordinal);
        foreach (var q in questions) byId[q.Id] = q;
        var handles = (ownerHandles ?? []).Select(h => h.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);

        MapNode Ensure(MapNode n)
        {
            // 同じ出どころの点は、いちばん早く現れた時刻にする
            if (!nodes.TryGetValue(n.Id, out var had)) nodes[n.Id] = n;
            else if (string.CompareOrdinal(n.At, had.At) < 0) had.At = n.At;
            return nodes[n.Id];
        }
        MapNode? owner = null;
        MapNode OwnerNode(string at)
        {
            owner = Ensure(new MapNode { Id = "owner", Kind = "owner", Label = "持ち主", Href = "/owner", Weight = 3, At = at });
            return owner;
        }

        foreach (var q in questions)
            Ensure(new MapNode
            {
                Id = $"q:{q.Id}",
                Kind = "question",
                Label = q.Text,
                Href = "/questions",
                Track = q.Track,
                Status = q.Status,
                Theme = q.Theme,
                Weight = 1 + q.Visits + (q.Echoes ?? 0) * 0.5,
                At = q.CreatedAt,
            });

        foreach (var q in questions)
        {
            var parent = q.ParentId is { Length: > 0 } pid ? byId.GetValueOrDefault(pid) : null;
            if (parent is not null)
                links.Add(new MapLink
                {
                    Source = $"q:{parent.Id}",
                    Target = $"q:{q.Id}",
                    Kind = parent.Track == "self" && q.Track == "owner" ? "bridge" : "parent",
                    At = q.CreatedAt,
                });
            var into = q.MergedInto is { Length: > 0 } mid ? byId.GetValueOrDefault(mid) : null;
            if (into is not null)
                links.Add(new MapLink { Source = $"q:{q.Id}", Target = $"q:{into.Id}", Kind = "merged", At = Later(q.CreatedAt, into.CreatedAt) });
            // 歩いて生まれた問いは親の線があるので、出どころの点は要らない
            if (parent is not null || string.IsNullOrEmpty(q.Source) || q.Source == "explore") continue;
            string originId;
            string label;
            var fromOwner = q.Source is "chat" or "profile";
            if (q.Source == "x")
            {
                var first = Js.Trim((q.Via ?? "?").Split(',')[0]);
                var who = first != "" ? first : "?";
                fromOwner = handles.Contains(who.ToLowerInvariant());
                originId = $"o:x:{who.ToLowerInvariant()}";
                label = $"X の会話 @{who}";
            }
            else
            {
                originId = $"o:{q.Source}";
                label = OriginLabel.GetValueOrDefault(q.Source) ?? q.Source;
            }
            Ensure(new MapNode
            {
                Id = originId,
                Kind = "origin",
                Label = label,
                Href = q.Source switch { "x" => "/x", "chat" => "/chat", "stranger" => "/context", _ => null },
                Weight = 2,
                At = q.CreatedAt,
            });
            links.Add(new MapLink { Source = originId, Target = $"q:{q.Id}", Kind = "origin", At = q.CreatedAt });
            if (fromOwner)
            {
                var o = OwnerNode(q.CreatedAt);
                if (!links.Any(l => l.Source == o.Id && l.Target == originId))
                    links.Add(new MapLink { Source = o.Id, Target = originId, Kind = "origin", At = q.CreatedAt });
            }
        }
        // 持ち主の点と出どころの線は、いちばん早い時刻に揃える
        if (owner is not null)
            foreach (var l in links)
                if (l.Source == "owner") l.At = nodes.GetValueOrDefault(l.Target)?.At ?? l.At;

        foreach (var n in notes)
        {
            if (!byId.ContainsKey(n.QuestionId)) continue;
            Ensure(new MapNode { Id = $"n:{n.Id}", Kind = "note", Label = n.Title, Href = $"/notes/{n.Id}", Theme = n.Theme, Weight = 1, At = n.CreatedAt });
            links.Add(new MapLink { Source = $"q:{n.QuestionId}", Target = $"n:{n.Id}", Kind = "note", At = n.CreatedAt });
        }

        // 橋の候補: 元のノート → 候補 → 持ち込み先のテーマの問い (いちばん歩いたもの)
        foreach (var b in bridges)
        {
            var from = b.FromNoteId is { Length: > 0 } fid ? nodes.GetValueOrDefault($"n:{fid}") : null;
            var to = questions.Where(q => q.Theme == b.ToTheme && q.Track == "owner").OrderByDescending(q => q.Visits).FirstOrDefault();
            if (from is null && to is null) continue;
            Ensure(new MapNode { Id = $"b:{b.Id}", Kind = "idea", Label = b.Idea, Href = "/context", Theme = b.ToTheme, Weight = 1, At = b.CreatedAt });
            if (from is not null) links.Add(new MapLink { Source = from.Id, Target = $"b:{b.Id}", Kind = "idea", At = b.CreatedAt });
            if (to is not null) links.Add(new MapLink { Source = $"b:{b.Id}", Target = $"q:{to.Id}", Kind = "idea", At = b.CreatedAt });
        }

        // 文字の近さの線。問いどうしだけ、閉じた・統合済みの問いも含めて (連想の跡として)
        // 全部の組を突き合わせると問いが増えたときに遅いので、同じ bigram を持つ問いの索引から、重なりの数 (Guard.Jaccard の分子) を数える
        var grams = questions.Select(q => (q, g: Guard.Bigrams(q.Text))).ToList();
        var having = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var i = 0; i < grams.Count; i++)
            foreach (var g in grams[i].g)
                if (having.TryGetValue(g, out var list)) list.Add(i);
                else having[g] = [i];
        for (var i = 0; i < grams.Count; i++)
        {
            var shared = new int[grams.Count];
            foreach (var g in grams[i].g)
            {
                var list = having[g];
                for (var k = list.Count - 1; list[k] > i; k--) shared[list[k]]++;
            }
            for (var j = i + 1; j < grams.Count; j++)
            {
                if (shared[j] == 0) continue;
                var a = grams[i];
                var b = grams[j];
                if (a.q.MergedInto == b.q.Id || b.q.MergedInto == a.q.Id) continue;
                var s = (double)shared[j] / (a.g.Count + b.g.Count - shared[j]);
                if (s < Near) continue;
                links.Add(new MapLink
                {
                    Source = $"q:{a.q.Id}",
                    Target = $"q:{b.q.Id}",
                    Kind = "near",
                    Strength = ConfigRules.Round(s * 100) / 100.0,
                    At = Later(a.q.CreatedAt, b.q.CreatedAt),
                });
            }
        }

        var themes = questions.Select(q => q.Theme).Distinct().ToList();
        return new ThoughtMap { Nodes = [.. nodes.Values], Links = links, Themes = themes };
    }
}
