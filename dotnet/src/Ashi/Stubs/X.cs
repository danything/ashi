using Ashi.Core;

namespace Ashi.Legs;

// 仮のもの (x 組の legs/x.ts 待ち)
public sealed record XPending(string State, string Verifier);

public static partial class X
{
    public const double WriteUsd = 0.015;

    public static bool XConfigured(Func<string, string?>? env = null) => throw new NotImplementedException("x 待ち");

    public static (string Url, XPending Pending) XAuthorizeUrl(string redirectUri, Func<string, string?>? env = null) => throw new NotImplementedException("x 待ち");

    public static Task<XAccount> XFinishLogin(Store store, string code, string redirectUri, XPending pending, DateTimeOffset now, Func<string, string?>? env = null, HttpClient? http = null) =>
        throw new NotImplementedException("x 待ち");

    public static bool LooksUnrelated(string text) => throw new NotImplementedException("x 待ち");
}
