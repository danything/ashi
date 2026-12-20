using System.Runtime.CompilerServices;
using Ashi.Core;

namespace Ashi.Legs;

// 仮のもの (guard 組の legs/guard.ts)。prompts が使う名前と形だけ。束ねるときに本物に差し替える

public static partial class Guard
{
    /// <summary>CORRECTIONS_PER_REPLY (guard.ts と同じ値。prompts の文に出る)</summary>
    public const int CorrectionsPerReply = 3;
}

/// <summary>guard.ts の CloseHint</summary>
public sealed record CloseHint
{
    public NoteRef Note { get; set; } = new();
    public QuestionRef Question { get; set; } = new();
    /// <summary>id / text</summary>
    public string By { get; set; } = "";
    public double? Near { get; set; }
    public string? Excerpt { get; set; }

    public bool Equals(CloseHint? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>guard.ts の CorrectionGroup</summary>
public sealed record CorrectionGroup
{
    public string? ChatAt { get; set; }
    public string? Question { get; set; }
    /// <summary>TS では OwnerCorrection &amp; { guessed?: true }</summary>
    public List<GroupedCorrection> Items { get; set; } = [];
    public bool Crowded { get; set; }

    public bool Equals(CorrectionGroup? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>束の中の 1 本。Guessed: 指す返事の記録が無く、文字の近さだけで寄せた</summary>
public sealed record GroupedCorrection(OwnerCorrection Item, bool Guessed = false)
{
    public bool Equals(GroupedCorrection? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}
