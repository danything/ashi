using System.Runtime.CompilerServices;

namespace Ashi.Legs;

// 仮のもの (guard 組の legs/citations.ts)。prompts が使う型の形だけ。束ねるときに本物に差し替える

/// <summary>citations.ts の CitationConflict</summary>
public sealed record CitationConflict
{
    public string Authors { get; set; } = "";
    /// <summary>year / status</summary>
    public string Kind { get; set; } = "";
    public List<CitationVariant> Variants { get; set; } = [];

    public bool Equals(CitationConflict? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

public sealed record CitationVariant
{
    public string Label { get; set; } = "";
    public List<string> NoteIds { get; set; } = [];

    public bool Equals(CitationVariant? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}
