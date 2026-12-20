using System.Text.Json.Serialization;

namespace Ashi.Core;

// prompts.ts の答えの型 (Ashi/Prompts/PromptTypes.cs)
[JsonSerializable(typeof(Ashi.NewQuestion))]
[JsonSerializable(typeof(Ashi.BridgeIdeaDraft))]
[JsonSerializable(typeof(Ashi.ExploreAnswer))]
[JsonSerializable(typeof(Ashi.SeedAnswer))]
[JsonSerializable(typeof(Ashi.ProposalDraft))]
[JsonSerializable(typeof(Ashi.ReflectAnswer))]
[JsonSerializable(typeof(Ashi.ProfileAnswer))]
[JsonSerializable(typeof(Ashi.ChatAnswer))]
[JsonSerializable(typeof(Ashi.XReplyDraft))]
[JsonSerializable(typeof(Ashi.ConverseAnswer))]
public sealed partial class HeadJson;
