using Ashi;
using System.Text.Json.Serialization;

namespace Ashi.Core;

/// <summary>つながりの地図 (/map) を画面に JSON で渡す</summary>
[JsonSerializable(typeof(ThoughtMap))]
public sealed partial class StateJson;
