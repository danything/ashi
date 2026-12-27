using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Ashi.Web;

/// <summary>
/// Entra ID (職場アカウント) でのログイン。認可コード + PKCE で、取るのは id_token だけ (auth.ts)。
///
/// 通すのは ENTRA_TENANT_ID のテナントの人で、ENTRA_ROLE (既定 admin) のアプリロールを持つ人だけ。
/// ENTRA_ROLE を空にするとテナントの全員が入れる。
///
/// セッションは DB を持たず、署名した Cookie に名前と期限だけを入れる (SESSION_SECRET で HMAC)。
/// Cookie の形は Bun 版と同じ (base64url の JSON + "." + base64url の HMAC-SHA256) なので、入れ替えてもログインは切れない
/// </summary>
public sealed class Auth(Func<string, string?> getEnv, Func<HttpClient> http)
{
    public const string SessionCookie = "ashi_session";
    /// <summary>
    /// ログインの途中の Cookie。state ごとに分ける (セッションが切れたまま複数のタブを開くと、同時に何本もログインが走る。
    /// 1 つの名前だと後の 1 本が上書きし、ほかの戻りの state が合わなくなる。ASP.NET Core の相関 Cookie と同じ形)
    /// </summary>
    public static string LoginCookie(string state) => $"ashi_login_{state}";

    private const int SessionHours = 12;

    private string? Env(string k) => getEnv(k)?.Trim() is { Length: > 0 } v ? v : null;

    public bool Configured() =>
        Env("ENTRA_TENANT_ID") is not null && Env("ENTRA_CLIENT_ID") is not null && Env("ENTRA_CLIENT_SECRET") is not null && Secret() is not null;

    /// <summary>封ができるか (SESSION_SECRET だけで足りる。ENTRA_* が無い手元でも、作った Cookie で入れば画面のフォームの結果は渡せる)</summary>
    public bool CanSeal() => Secret() is not null;

    private string? Secret() => Env("SESSION_SECRET") is { Length: >= 32 } s ? s : null;

    private string MustSecret() => Secret() ?? throw new InvalidOperationException("SESSION_SECRET が無いか短すぎる(32 文字以上)");

    private string Base() => Env("ENTRA_BASE") ?? $"https://login.microsoftonline.com/{Env("ENTRA_TENANT_ID")}/oauth2/v2.0";

    private string Sign(string data) => Base64Url.EncodeToString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(MustSecret()), Encoding.UTF8.GetBytes(data)));

    private bool Verify(string data, string sig)
    {
        var a = Encoding.UTF8.GetBytes(Sign(data));
        var b = Encoding.UTF8.GetBytes(sig);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    /// <summary>署名付きの小さな値 (セッションとログイン途中の状態)</summary>
    public string Seal(JsonNode v)
    {
        var data = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(Core.Json.Stringify(v)));
        return $"{data}.{Sign(data)}";
    }

    public JsonObject? Unseal(string? token)
    {
        if (string.IsNullOrEmpty(token) || Secret() is null) return null;
        var parts = token.Split('.');
        if (parts.Length < 2 || parts[0] == "" || parts[1] == "" || !Verify(parts[0], parts[1])) return null;
        try { return JsonNode.Parse(Encoding.UTF8.GetString(Base64Url.DecodeFromChars(parts[0]))) as JsonObject; }
        catch (Exception e) when (e is JsonException or FormatException) { return null; }
    }

    public (string Token, DateTimeOffset Expires) SessionToken(SessionUser u, DateTimeOffset now)
    {
        var exp = now.ToUnixTimeMilliseconds() + SessionHours * 3_600_000L;
        var token = Seal(new JsonObject { ["sub"] = u.Sub, ["name"] = u.Name, ["email"] = u.Email, ["exp"] = exp });
        return (token, DateTimeOffset.FromUnixTimeMilliseconds(exp));
    }

    public SessionUser? ResolveSession(string? token, DateTimeOffset now)
    {
        var s = Unseal(token);
        if (s is null || Number(s["exp"]) is not { } exp || exp < now.ToUnixTimeMilliseconds()
            || s["sub"] is not JsonValue sub || sub.GetValueKind() != JsonValueKind.String)
            return null;
        return new SessionUser(sub.GetValue<string>(), Text(s["name"]) ?? "", Text(s["email"]));
    }

    /// <summary>JSON の数 (読んだ JSON でも、組み立てた JsonValue でも)</summary>
    private static double? Number(JsonNode? n) =>
        n is JsonValue v && v.GetValueKind() == JsonValueKind.Number
            ? v.TryGetValue<double>(out var d) ? d : v.TryGetValue<long>(out var l) ? l : v.TryGetValue<int>(out var i) ? i : null
            : null;

    private static string? Text(JsonNode? n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    /// <summary>ログインの途中で Cookie に預けるもの</summary>
    public sealed record Pending(string State, string Verifier, string Nonce, string To);

    public (string Url, Pending Pending) StartLogin(string redirectUri, string to)
    {
        var pending = new Pending(Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(24)), Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(48)), Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(24)), to);
        var q = new[]
        {
            ("client_id", Env("ENTRA_CLIENT_ID") ?? ""),
            ("response_type", "code"),
            ("redirect_uri", redirectUri),
            ("response_mode", "query"),
            ("scope", "openid profile email"),
            ("state", pending.State),
            ("nonce", pending.Nonce),
            ("code_challenge", Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes(pending.Verifier)))),
            ("code_challenge_method", "S256"),
        };
        return ($"{Base()}/authorize?{FormEncode(q)}", pending);
    }

    public JsonObject PendingNode(Pending p) => new() { ["state"] = p.State, ["verifier"] = p.Verifier, ["nonce"] = p.Nonce, ["to"] = p.To };

    public static Pending? PendingOf(JsonObject? o) =>
        o is null || Text(o["state"]) is not { } state || Text(o["verifier"]) is not { } verifier || Text(o["nonce"]) is not { } nonce
            ? null
            : new Pending(state, verifier, nonce, Text(o["to"]) ?? "/");

    /// <summary>URLSearchParams と同じ符号化 (空白は +)</summary>
    public static string FormEncode(IEnumerable<(string Key, string Value)> pairs) =>
        string.Join('&', pairs.Select(p => $"{Enc(p.Key)}={Enc(p.Value)}"));

    private static string Enc(string s)
    {
        var sb = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(s))
        {
            var c = (char)b;
            if (c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '*' or '-' or '.' or '_') sb.Append(c);
            else if (c == ' ') sb.Append('+');
            else sb.Append('%').Append(b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    /// <summary>id_token の中身。token endpoint から TLS で直接受け取ったものにだけ使う (署名は見ない)</summary>
    public static JsonObject ClaimsOf(string jwt)
    {
        var parts = jwt.Split('.');
        if (parts.Length < 2 || parts[1] == "") throw new FormatException("id_token の形が違う");
        return JsonNode.Parse(Encoding.UTF8.GetString(Base64Url.DecodeFromChars(parts[1]))) as JsonObject ?? throw new FormatException("id_token の形が違う");
    }

    /// <summary>id_token の中身を確かめて、通してよい人なら SessionUser を返す</summary>
    public SessionUser Admit(JsonObject claims, string nonce, DateTimeOffset now)
    {
        var tenant = Env("ENTRA_TENANT_ID");
        var roleEnv = getEnv("ENTRA_ROLE");
        var role = roleEnv is null ? "admin" : roleEnv.Trim();
        if (Text(claims["aud"]) != Env("ENTRA_CLIENT_ID")) throw new AuthException("このアプリ宛ての id_token ではない");
        if (Text(claims["tid"]) != tenant) throw new AuthException("このテナントの人ではない");
        if (Text(claims["nonce"]) != nonce) throw new AuthException("nonce が一致しない。もう一度ログインしてください");
        if (Number(claims["exp"]) is not { } exp || exp * 1000 < now.ToUnixTimeMilliseconds())
            throw new AuthException("id_token の期限が切れている");
        var roles = claims["roles"] is JsonArray ra ? ra.Select(Text).ToList() : [];
        if (role != "" && !roles.Contains(role)) throw new AuthException($"アプリロール {role} が割り当てられていない");
        var sub = Text(claims["oid"]) ?? JsString(claims["sub"]);
        if (sub == "") throw new AuthException("利用者を識別できない");
        var email = Text(claims["email"]) ?? Text(claims["preferred_username"]);
        return new SessionUser(sub, Text(claims["name"]) ?? email ?? sub, email);
    }

    /// <summary>String(claims.sub ?? "")</summary>
    private static string JsString(JsonNode? n) => n switch
    {
        null => "",
        JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>(),
        _ => n.ToJsonString(),
    };

    public async Task<SessionUser> FinishLogin(string code, string redirectUri, Pending pending, DateTimeOffset now, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        using var content = new StringContent(FormEncode(
        [
            ("client_id", Env("ENTRA_CLIENT_ID") ?? ""),
            ("client_secret", Env("ENTRA_CLIENT_SECRET") ?? ""),
            ("grant_type", "authorization_code"),
            ("code", code),
            ("redirect_uri", redirectUri),
            ("code_verifier", pending.Verifier),
        ]), Encoding.UTF8, "application/x-www-form-urlencoded");
        using var res = await http().PostAsync($"{Base()}/token", content, cts.Token);
        var body = Core.Json.TryParse(await res.Content.ReadAsStringAsync(cts.Token)) as JsonObject ?? [];
        var idToken = Text(body["id_token"]);
        if (!res.IsSuccessStatusCode || idToken is null)
            throw new AuthException($"トークン交換に失敗: {Text(body["error_description"]) ?? Text(body["error"]) ?? ((int)res.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        return Admit(ClaimsOf(idToken), pending.Nonce, now);
    }

    /// <summary>
    /// ログイン後の戻り先。同じサイトの中だけ。ブラウザは Location の中のタブ・改行を落とすので
    /// "/\t/evil.example" は "//evil.example" へ飛ぶ。制御文字があれば戻さない
    /// </summary>
    public static string SafeTo(string? to) =>
        to is not null && to.StartsWith('/') && !to.StartsWith("//", StringComparison.Ordinal)
        && !to.StartsWith("/\\", StringComparison.Ordinal) && !to.Any(c => c < 0x20 || c == 0x7f)
            ? to
            : "/";
}

public sealed record SessionUser(string Sub, string Name, string? Email);

public sealed class AuthException(string message) : Exception(message);

