using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ashi.Core;

namespace Ashi.Legs;

/// <summary>問いが前提にしている PR・issue の、いまの状態</summary>
public sealed record Premise(string Ref, string State, string Title);

/// <summary>
/// 問いの文に出てくる GitHub の PR・issue の状態を、歩く直前に取り直す (Ashi の改善案、2026-12-27)。
/// 足は状態を示すだけで、前提が崩れたかは頭が決める
/// </summary>
public static partial class Premises
{
    /// <summary>1 歩で取り直す数の上限 (鍵無しの API は 1 時間 60 回)</summary>
    public const int Max = 3;

    [GeneratedRegex(@"https?://github\.com/([A-Za-z0-9][A-Za-z0-9-]{0,38})/([A-Za-z0-9_.-]{1,100})/(?:pull|issues)/([0-9]{1,7})")]
    private static partial Regex Url();

    [GeneratedRegex(@"(?<![A-Za-z0-9_./-])([A-Za-z0-9][A-Za-z0-9-]{0,38})/([A-Za-z0-9_.-]{1,100})#([0-9]{1,7})(?![A-Za-z0-9])")]
    private static partial Regex Short();

    [GeneratedRegex(@"(?<![A-Za-z0-9_./&-])#([0-9]{1,7})(?![A-Za-z0-9])")]
    private static partial Regex Bare();

    private static List<string> Full(string text) =>
        Url().Matches(text).Concat(Short().Matches(text))
            .Where(m => m.Groups[2].Value is not ("." or ".."))
            .Select(m => $"{m.Groups[1].Value}/{m.Groups[2].Value}#{m.Groups[3].Value}")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// 文に出てくる PR・issue (owner/repo#番号)。番号だけのものは、ノートに同じ番号のものがただ 1 つ
    /// あるときだけ、そのリポジトリのものとみなす
    /// </summary>
    public static List<string> Refs(string text, IEnumerable<string> notes)
    {
        var refs = Full(text);
        var known = notes.SelectMany(Full).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (Match m in Bare().Matches(text))
        {
            var same = known.Where(k => k.EndsWith(m.Value, StringComparison.Ordinal)).ToList();
            if (same.Count == 1) refs.Add(same[0]);
        }
        return refs.Distinct(StringComparer.OrdinalIgnoreCase).Take(Max).ToList();
    }

    /// <summary>問いと、次の一歩の補足に出てくるもの。番号だけのものは、問い自身と親の問いのノートから引く</summary>
    public static List<string> RefsOf(Question q, Store store)
    {
        var text = string.Join("\n", [q.Text, .. (store.Walk().Intentions ?? []).Where(i => i.Contains(q.Id, StringComparison.Ordinal))]);
        if (!text.Contains('#') && !text.Contains("github.com/", StringComparison.Ordinal)) return [];
        var notes = store.Notes().Where(n => n.QuestionId == q.Id || (!string.IsNullOrEmpty(q.ParentId) && n.QuestionId == q.ParentId)).TakeLast(5);
        return Refs(text, notes.Select(n => store.NoteBody(n.Id) ?? ""));
    }

    /// <summary>いまの状態を GET で取る。取れなかったものは何も言わない</summary>
    public static async Task<List<Premise>> Look(IReadOnlyList<string> refs, Config cfg, GetDeps? net, CancellationToken ct)
    {
        async Task<Premise?> One(string r)
        {
            var at = r.IndexOf('#');
            try
            {
                var res = await Tools.SafeGet($"https://api.github.com/repos/{r[..at]}/issues/{r[(at + 1)..]}", cfg, net, ct: ct);
                if (res.Status != 200 || State(Json.TryParse(res.Body)) is not { } state) return null;
                return new Premise(r, state, Js.Slice(Js.Trim(Js.Spaces().Replace(Js.String(Js.Get(Json.TryParse(res.Body), "title")), " ")), 0, 120));
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                return null;
            }
        }
        return (await Task.WhenAll(refs.Select(One))).OfType<Premise>().ToList();
    }

    private static string? State(JsonNode? o)
    {
        var pr = Js.Get(o, "pull_request");
        string Day(JsonNode? at) => Js.Str(at) is { } s ? $"({Js.Slice(Time.LocalStamp(s), 0, 10)})" : "";
        return Js.Str(Js.Get(o, "state")) switch
        {
            "open" => pr is null ? "issue、開いている" : Js.IsTrue(Js.Get(o, "draft")) ? "PR、下書きのまま開いている" : "PR、開いている",
            "closed" when Js.Str(Js.Get(pr, "merged_at")) is not null => $"PR、マージ済み{Day(Js.Get(pr, "merged_at"))}",
            "closed" => $"{(pr is null ? "issue、" : "PR、マージされずに")}閉じた{Day(Js.Get(o, "closed_at"))}{(Js.Str(Js.Get(o, "state_reason")) == "not_planned" ? "。対応しない扱い" : "")}",
            _ => null,
        };
    }
}
