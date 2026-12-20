using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using Ashi.Core;

namespace Ashi
{
    // 仮のもの (tools 組の map.ts 待ち)
    public sealed record MapNode
    {
        public string Id { get; set; } = "";
        public string Kind { get; set; } = "";
        public string Label { get; set; } = "";
        public string? Href { get; set; }
        public string? Track { get; set; }
        public string? Status { get; set; }
        public string? Theme { get; set; }
        public double Weight { get; set; }
        public string At { get; set; } = "";

        public bool Equals(MapNode? other) => ReferenceEquals(this, other);
        public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
    }

    public sealed record MapLink
    {
        public string Source { get; set; } = "";
        public string Target { get; set; } = "";
        public string Kind { get; set; } = "";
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

    public static class Map
    {
        public static ThoughtMap BuildThoughtMap(IReadOnlyList<Question> questions, IReadOnlyList<Note> notes, IReadOnlyList<BridgeIdea> bridges, IReadOnlyList<string>? ownerHandles = null) =>
            throw new NotImplementedException("map 待ち");
    }
}

namespace Ashi.Core
{
    /// <summary>つながりの地図 (/map) を画面に JSON で渡す (tools 組の MapJson.cs と同じ)</summary>
    [JsonSerializable(typeof(Ashi.ThoughtMap))]
    public sealed partial class StateJson;
}
