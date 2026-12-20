namespace Ashi.Web;

/// <summary>
/// エンドポイントで起きた error(status, message) の返し方 (SvelteKit と同じく、画面なら枠の付いたエラーの画面、
/// それ以外は {"message": …})。描くのは Web/Ui/Kit.cs の WriteError (Slices/Pages/Error.cshtml)
/// </summary>
public static class ErrorPage
{
    public static Task Write(HttpContext ctx, int status, string message) => Ui.Kit.WriteError(ctx, status, message);
}
