using Ashi.Core;
using Ashi.Legs;
using Microsoft.AspNetCore.Html;

namespace Ashi.Web.Ui;

/// <summary>
/// どの画面でも枠 (Layout.cshtml) に要るもの (+layout.server.ts の load と、+layout.svelte の NAV)
/// </summary>
/// <param name="Blocked">弾かれていることの数。全画面の上に出す</param>
/// <param name="Paused">持ち主が止めているか。全画面の上に帯を出す</param>
/// <param name="Proposals">開いている改善案の数。ナビに出す</param>
public sealed record Chrome(SessionUser? User, int Blocked, bool Paused, int Proposals, string Path)
{
    public static Chrome For(HttpContext http)
    {
        var user = http.User();
        var path = http.Request.Path.Value ?? "/";
        if (user is null) return new(null, 0, false, 0, path);
        var store = http.Service<Store>();
        return new(
            user,
            Blockers.OpenBlockers(store).Count,
            http.Service<Runtime>().IsPaused(),
            store.Proposals().Count(p => p.Status == "open"),
            path);
    }

    /// <summary>
    /// ナビ。束ねた画面 (ノート | 日記、自分 | 持ち主の地図、改善案 | 弾かれたこと) は 1 つの画面に並べてあり、
    /// 古い URL (/diary・/owner・/blocked) は束ねた画面へ送る。[先, 名前, アイコン, 同じ項目として光らせる先]
    /// </summary>
    public static readonly (string Href, string Label, string Icon, string[] Also)[] Nav =
    [
        ("/", "いま", "home", []),
        ("/chat", "話す", "message-circle", []),
        ("/notes", "ノート", "book", ["/diary"]),
        ("/questions", "問い", "help", []),
        ("/map", "つながり", "share", []),
        ("/context", "頭の中", "brain", ["/owner"]),
        ("/x", "X", "message-circle", []),
        ("/proposals", "直すこと", "wrench", ["/blocked"]),
        ("/settings", "設定", "sliders", []),
    ];

    /// <summary>640px より狭い画面で下のタブに並べる数。残りは「その他」のメニューに入れる</summary>
    public const int Tabs = 4;

    private static bool Under(string path, string href) =>
        href == "/" ? path == "/" : path == href || path.StartsWith($"{href}/", StringComparison.Ordinal);

    /// <summary>aria-current の値</summary>
    public string? Here(string href)
    {
        var also = Nav.FirstOrDefault(n => n.Href == href).Also ?? [];
        return new[] { href }.Concat(also).Any(h => Under(Path, h)) ? "page" : null;
    }

    /// <summary>「その他」に入れた画面にいるか</summary>
    public bool InMore => Nav.Skip(Tabs).Any(n => Here(n.Href) is not null);

    /// <summary>直すことの数 (開いている改善案 + 弾かれていること)</summary>
    public int Badge(string href) => href == "/proposals" ? Proposals + Blocked : 0;
}

/// <summary>枠に渡すもの</summary>
/// <param name="Page">画面の名前 (body の data-page。画面ごとの CSS をここで分ける)</param>
public sealed record LayoutModel(Chrome Chrome, string Title, string Page)
{
    /// <summary>つながりの図の JS (大きいので、その画面でだけ読む)</summary>
    public bool MapScript { get; init; }
}

/// <summary>線のアイコン (Icon.svelte。lucide のパス) とロゴ (Logo.svelte)</summary>
public static class Icons
{
    private static readonly Dictionary<string, string> Paths = new()
    {
        ["home"] = "m3 9 9-7 9 7v11a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2zM9 22V12h6v10",
        ["message-circle"] = "M7.9 20A9 9 0 1 0 4 16.1L2 22z",
        ["book"] = "M4 19.5v-15A2.5 2.5 0 0 1 6.5 2H20v20H6.5a2.5 2.5 0 0 1 0-5H20",
        ["help"] = "M12 22a10 10 0 1 0 0-20 10 10 0 0 0 0 20zM9.1 9a3 3 0 0 1 5.8 1c0 2-3 3-3 3M12 17h.01",
        ["calendar"] = "M8 2v4M16 2v4M3 10h18M5 4h14a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2z",
        ["user"] = "M19 21v-2a4 4 0 0 0-4-4H9a4 4 0 0 0-4 4v2M12 11a4 4 0 1 0 0-8 4 4 0 0 0 0 8z",
        ["brain"] = "M12 5a3 3 0 1 0-5.997.125 4 4 0 0 0-2.526 5.77 4 4 0 0 0 .556 6.588A4 4 0 1 0 12 18ZM12 5a3 3 0 1 1 5.997.125 4 4 0 0 1 2.526 5.77 4 4 0 0 1-.556 6.588A4 4 0 1 1 12 18ZM12 5v13",
        ["alert"] = "M10.3 3.9 1.8 18a2 2 0 0 0 1.7 3h17a2 2 0 0 0 1.7-3L13.7 3.9a2 2 0 0 0-3.4 0zM12 9v4M12 17h.01",
        ["menu"] = "M4 6h16M4 12h16M4 18h16",
        ["wrench"] = "M14.7 6.3a1 1 0 0 0 0 1.4l1.6 1.6a1 1 0 0 0 1.4 0l3.77-3.77a6 6 0 0 1-7.94 7.94l-6.91 6.91a2.12 2.12 0 0 1-3-3l6.91-6.91a6 6 0 0 1 7.94-7.94l-3.76 3.76z",
        ["log-out"] = "M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4M16 17l5-5-5-5M21 12H9",
        ["footprints"] = "M4 16v-2.38C4 11.5 2.97 10.5 3 8c.03-2.72 1.49-6 4.5-6C9.37 2 10 3.8 10 5.5c0 3.11-2 5.66-2 8.68V16a2 2 0 1 1-4 0ZM20 20v-2.38c0-2.12 1.03-3.12 1-5.62-.03-2.72-1.49-6-4.5-6C14.63 6 14 7.8 14 9.5c0 3.11 2 5.66 2 8.68V20a2 2 0 1 0 4 0ZM16 17h4M4 13h4",
        ["moon"] = "M12 3a6 6 0 0 0 9 9 9 9 0 1 1-9-9Z",
        ["sun"] = "M12 16a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM12 2v2M12 20v2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M2 12h2M20 12h2M6.3 17.7l-1.4 1.4M19.1 4.9l-1.4 1.4",
        ["send"] = "m22 2-7 20-4-9-9-4zM22 2 11 13",
        ["share"] = "M18 8a3 3 0 1 0 0-6 3 3 0 0 0 0 6zM6 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6zM18 22a3 3 0 1 0 0-6 3 3 0 0 0 0 6zM8.6 13.5l6.8 4M15.4 6.5l-6.8 4",
        ["search"] = "M11 19a8 8 0 1 0 0-16 8 8 0 0 0 0 16zM21 21l-4.3-4.3",
        ["arrow-right"] = "M5 12h14M12 5l7 7-7 7",
        ["arrow-left"] = "M19 12H5M12 19l-7-7 7-7",
        ["link"] = "M10 13a5 5 0 0 0 7.54.54l3-3a5 5 0 0 0-7.07-7.07l-1.72 1.71M14 11a5 5 0 0 0-7.54-.54l-3 3a5 5 0 0 0 7.07 7.07l1.71-1.71",
        ["rss"] = "M4 11a9 9 0 0 1 9 9M4 4a16 16 0 0 1 16 16M5 20a1 1 0 1 0 0-2 1 1 0 0 0 0 2z",
        ["check"] = "M20 6 9 17l-5-5",
        ["sliders"] = "M21 4h-7M10 4H3M21 12h-9M8 12H3M21 20h-5M12 20H3M14 2v4M8 10v4M16 18v4",
        ["sparkles"] = "M9.94 15.5A2 2 0 0 0 8.5 14.06l-6.14-1.58a.5.5 0 0 1 0-.96L8.5 9.94A2 2 0 0 0 9.94 8.5l1.58-6.14a.5.5 0 0 1 .96 0L14.06 8.5A2 2 0 0 0 15.5 9.94l6.14 1.58a.5.5 0 0 1 0 .96L15.5 14.06a2 2 0 0 0-1.44 1.44l-1.58 6.14a.5.5 0 0 1-.96 0z",
        ["compass"] = "M12 22a10 10 0 1 0 0-20 10 10 0 0 0 0 20zM16.24 7.76l-2.12 6.36-6.36 2.12 2.12-6.36z",
        ["more"] = "M12 13a1 1 0 1 0 0-2 1 1 0 0 0 0 2zM19 13a1 1 0 1 0 0-2 1 1 0 0 0 0 2zM5 13a1 1 0 1 0 0-2 1 1 0 0 0 0 2z",
        ["wallet"] = "M19 7V4a1 1 0 0 0-1-1H5a2 2 0 0 0 0 4h15a1 1 0 0 1 1 1v4h-3a2 2 0 0 0 0 4h3a1 1 0 0 0 1-1v-2a1 1 0 0 0-1-1M3 5v14a2 2 0 0 0 2 2h15a1 1 0 0 0 1-1v-4",
    };

    /// <summary>文字と同じ色で出る。大きさは size (既定 1.25rem)</summary>
    public static HtmlString Icon(string name, double size = 1.25)
    {
        var s = Fmt.Num(size);
        return new($"<svg class=\"icon\" viewBox=\"0 0 24 24\" width=\"{s}rem\" height=\"{s}rem\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\" aria-hidden=\"true\"><path d=\"{Paths[name]}\"></path></svg>");
    }

    /// <summary>ロゴ: 葦 (考える葦) と足あと。favicon.svg と同じ形</summary>
    public static readonly HtmlString Logo = new(
        "<svg class=\"logo-mark\" viewBox=\"0 0 32 32\" aria-hidden=\"true\"><rect width=\"32\" height=\"32\" rx=\"8\" fill=\"currentColor\"></rect>"
        + "<path d=\"M12.5 27c0-7 1.5-13 5-21\" fill=\"none\" stroke=\"#fff\" stroke-width=\"2\" stroke-linecap=\"round\"></path>"
        + "<path d=\"M13.4 17c-3.4-1-5.6-3.6-6-7 3.4.6 5.5 2.8 6 7z\" fill=\"#fff\"></path>"
        + "<path d=\"M15.2 12.5c2.4-2.4 5.4-3.2 8.3-2.4-1.8 2.4-4.8 3.2-8.3 2.4z\" fill=\"#fff\"></path>"
        + "<ellipse cx=\"22.5\" cy=\"22.5\" rx=\"2.2\" ry=\"3\" fill=\"var(--ui-accent, #5f8f3e)\"></ellipse>"
        + "<ellipse cx=\"18.8\" cy=\"25.8\" rx=\"1.6\" ry=\"2.2\" fill=\"var(--ui-accent, #5f8f3e)\"></ellipse></svg>");
}
