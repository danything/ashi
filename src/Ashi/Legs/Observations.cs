using System.Text.Json.Nodes;
using Ashi.Core;

namespace Ashi.Legs;

/// <summary>
/// 観測。日を置かないと分からない問いに頭が印を付けると、足が同じ公開 URL を数日おきに GET だけで見に行き、
/// 決めた文字があるかを残す。終わったら足が問いを先に回す。頭は呼ばないので費用は掛からない (Ashi の改善案、2026-12-27)
/// </summary>
public static class Observations
{
    /// <summary>間隔の上限 (日)</summary>
    private const int MaxDays = 30;

    private static bool Going(Question q) => q.Status == "open" && q.Watch is { } w && w.Seen.Count < w.Times;

    /// <summary>まだ見ている途中なので歩かない</summary>
    public static bool Waiting(Question q, Config cfg) => cfg.Observe.Max > 0 && Going(q);

    /// <summary>見終わって、結果を渡して歩くのを待っている</summary>
    public static bool Ripe(Question q) => q.Watch is { } w && w.Seen.Count >= w.Times;

    /// <summary>この問いを観測にしてよいか。確かめの借りは待たせない。結果を渡した歩みで続けて観測にはしない</summary>
    public static bool Allowed(Question q, IReadOnlyList<Question> qs, Config cfg) =>
        cfg.Observe.Max > 0 && q.Verify != true && q.Origin is null && q.Watch is null && qs.Count(Going) < cfg.Observe.Max;

    /// <summary>頭の observe を、足の上限に丸めて受け取る。形が違えば null</summary>
    public static Watch? Accept(JsonNode? raw, Config cfg, DateTimeOffset now)
    {
        var url = Js.Trim(Js.String(Js.Get(raw, "url")));
        var look = Js.Trim(Js.String(Js.Get(raw, "look_for")));
        if (url.Length > 500 || look.Length is < 2 or > 100) return null;
        if (Js.ParseUrl(url) is not { Scheme: "http" or "https", UserInfo: "" }) return null;
        int Int(string key, int min, int max) =>
            Js.Get(raw, key) is JsonValue v && v.TryGetValue<double>(out var n) && double.IsFinite(n) ? (int)Math.Clamp(n, min, max) : min;
        var days = Int("days", cfg.Observe.MinDays, MaxDays);
        return new Watch { Url = url, LookFor = look, Days = days, Times = Int("times", 1, cfg.Observe.MaxTimes), NextAt = Time.Iso(now.AddDays(days)) };
    }

    /// <summary>順番が来たものを見に行く。読めなかったときも 1 回に数える (いつまでも叩かない)</summary>
    public static async Task Run(Store store, Config cfg, DateTimeOffset now, GetDeps? net, CancellationToken ct)
    {
        var due = store.Questions()
            .Where(q => Waiting(q, cfg) && !(Time.Parse(q.Watch!.NextAt) > now))
            .Take(cfg.Observe.Max)
            .ToList();
        foreach (var q in due)
        {
            var w = q.Watch!;
            var seen = await Look(w, cfg, now, net, ct);
            store.UpdateQuestions(qs => qs.Select(x => x.Id == q.Id && x.Watch is not null
                ? x with { Watch = w with { Seen = [.. w.Seen, seen], NextAt = Time.Iso(now.AddDays(w.Days)) } }
                : x).ToList());
            var log = new JsonObject { ["questionId"] = q.Id, ["question"] = q.Text, ["n"] = w.Seen.Count + 1, ["of"] = w.Times };
            if (seen.Found is { } found) log["found"] = found;
            if (seen.Note is not null && seen.Found is null) log["error"] = seen.Note;
            store.Log("observed", log);
        }
    }

    private static async Task<Sighting> Look(Watch w, Config cfg, DateTimeOffset now, GetDeps? net, CancellationToken ct)
    {
        Sighting Unread(string why) => new() { At = Time.Iso(now), Note = Js.Slice(why, 0, 120) };
        try
        {
            var r = await Tools.SafeGet(w.Url, cfg, net, ct: ct);
            if (r.Status >= 400) return Unread($"{r.Status} が返った");
            if (r.Body == "") return Unread("文字として読めない");
            var text = r.Type.Contains("html", StringComparison.Ordinal) ? Tools.HtmlToText(r.Body) : r.Body;
            var at = text.IndexOf(w.LookFor, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return new Sighting { At = Time.Iso(now), Found = false };
            var around = Js.Slice(text, Math.Max(0, at - 40), at + w.LookFor.Length + 80);
            return new Sighting { At = Time.Iso(now), Found = true, Note = Js.Trim(Js.Spaces().Replace(around, " ")) };
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            return Unread(e.Message);
        }
    }
}
