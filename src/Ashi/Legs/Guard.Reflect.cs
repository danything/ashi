using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ashi.Core;

namespace Ashi.Legs;

/// <summary>いまの自己記述の字数。節は見出しごと (見出しの行も数える)</summary>
public sealed record SelfSize(int Total, int Max, List<SelfSection> Sections);

public sealed record SelfSection(string Title, int Length);

/// <summary>自分について言った文が言い直していそうな、自己記述の行と、その行が引いている ID</summary>
public sealed record SelfLine(string Line, List<string> Ids);

public static partial class Guard
{
    [GeneratedRegex(@"^#{1,6}[ \t]+")]
    private static partial Regex Heading();

    /// <summary>自己記述の字数を、上限の判定 (AcceptSelf) と同じ数え方で測る</summary>
    public static SelfSize MeasureSelf(string self)
    {
        var text = Js.Trim(self);
        var sections = new List<SelfSection>();
        var title = "";
        var length = 0;
        void Close()
        {
            if (length > 0) sections.Add(new SelfSection(title, length));
        }
        foreach (var line in text.Split('\n'))
        {
            if (Heading().IsMatch(line))
            {
                Close();
                title = Js.Trim(Heading().Replace(line, ""));
                length = 0;
            }
            length += line.Length + 1;
        }
        // 最後の行に改行は無い
        length--;
        Close();
        return new SelfSize(text.Length, SelfMax, sections);
    }

    /// <summary>自分について言った文の、中身の文字の組のうちこれ以上が自己記述の行に出ていたら、その行の言い直しとみなす</summary>
    public const double SelfLineMin = 0.4;

    /// <summary>よそ者との会話で自分について言った文ごとに、文字が一番近い自己記述の行を添える。頭は呼ばない</summary>
    public static Dictionary<string, SelfLine> SelfLines(IReadOnlyList<string> claims, string self)
    {
        var output = new Dictionary<string, SelfLine>();
        var lines = self.Split('\n').Select(Js.Trim).Where(l => l != "" && !Heading().IsMatch(l)).Select(l => (Line: l, G: ContentGrams(l))).ToList();
        foreach (var claim in claims.Distinct())
        {
            var c = ContentGramList(claim);
            if (c.Count < ClaimGramsMin || lines.Count == 0) continue;
            var (line, g) = lines.MaxBy(l => c.Count(l.G.Contains));
            if ((double)c.Count(g.Contains) / c.Count < SelfLineMin) continue;
            output[claim] = new SelfLine(line, QuestionIds(line).Distinct().ToList());
        }
        return output;
    }

    /// <summary>1 回の内省で台帳に置ける本数 (AddOwnerCorrections が見る数)</summary>
    public const int CorrectionsPerReflect = 5;

    /// <summary>まだ渡していない台帳に続けて置いたとき、押し出される順に並べたもの (今回置ける本数まで)。空きが足りていれば空</summary>
    public static List<OwnerCorrection> PushedOutNext(IReadOnlyList<OwnerCorrection> pending) =>
        pending.Take(Math.Max(0, pending.Count + CorrectionsPerReflect - CorrectionsMax)).ToList();

    /// <summary>1 本の問いに結ぶ途中の手がかりの数</summary>
    public const int CluesMax = 3;

    /// <summary>
    /// 内省の clues を当てる。別の問いを歩いたノートにあった手がかりを、開いた問いに結ぶ (1 回 5 件まで)。
    /// 歩いた回数は変えないので、まだ歩いていない問いの加点は残る
    /// </summary>
    public static (List<Question> Questions, List<QuestionNote> Linked) LinkClues(IReadOnlyList<Question> qs, JsonNode? raw, IReadOnlyList<Note> notes)
    {
        var byId = MapBy(notes, n => n.Id);
        var linked = new List<QuestionNote>();
        var output = qs.ToList();
        foreach (var x in Js.SliceList(Js.Arr(raw), 0, 5))
        {
            var id = Js.Trim(Js.Str(Js.Get(x, "question_id")) ?? "");
            var noteId = Js.Trim(Js.Str(Js.Get(x, "note_id")) ?? "");
            var text = Js.Slice(Js.Trim(Js.Str(Js.Get(x, "clue")) ?? ""), 0, 400);
            var i = output.FindIndex(q => q.Id == id && q.Status == "open");
            if (i < 0 || text == "" || !byId.TryGetValue(noteId, out var note) || note.QuestionId == id) continue;
            var had = (output[i].Clues ?? []).Where(c => c.NoteId != noteId);
            output[i] = output[i] with { Clues = Js.SliceList([.. had, new Clue { NoteId = noteId, Text = text }], -CluesMax) };
            linked.Add(new QuestionNote(id, noteId));
        }
        return (output, linked);
    }
}
