using System.Text.RegularExpressions;
using Markdig;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Extensions.Tables;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Renderers.Html.Inlines;
using Markdig.Syntax.Inlines;

namespace Ashi.Web.Ui;

/// <summary>
/// ノート・日記・自己記述の Markdown を HTML に (lib/server/markdown.ts。marked の gfm + breaks と同じ扱い)。
/// 中身は頭と web から来たものなので、生の HTML は字として出し、リンクは http(s) と同じサイトの中だけにする。
/// 外の画像は読みに行かせず、代わりの文字だけ出す
/// </summary>
public static partial class Markdown
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables(new PipeTableOptions { UseGfmRules = true })
        .UseEmphasisExtras(EmphasisExtraOptions.Strikethrough)
        .UseAutoLinks()
        .UseTaskLists()
        .UseSoftlineBreakAsHardlineBreak()
        .DisableHtml()
        .Build();

    [GeneratedRegex(@"^(https?://|/(?![/\\]))", RegexOptions.IgnoreCase)]
    private static partial Regex Allowed();

    [GeneratedRegex("^https?:", RegexOptions.IgnoreCase)]
    private static partial Regex External();

    public static string Md(string src)
    {
        using var writer = new StringWriter();
        var renderer = new HtmlRenderer(writer);
        Pipeline.Setup(renderer);
        renderer.ObjectRenderers.ReplaceOrAdd<LinkInlineRenderer>(new SafeLink());
        renderer.ObjectRenderers.ReplaceOrAdd<AutolinkInlineRenderer>(new SafeAutolink());
        renderer.Render(Markdig.Markdown.Parse(src, Pipeline));
        writer.Flush();
        return writer.ToString();
    }

    private static void Open(HtmlRenderer r, string href)
    {
        r.Write("<a href=\"").WriteEscapeUrl(href).Write('"');
        if (External().IsMatch(href)) r.Write(" rel=\"noopener noreferrer nofollow\" target=\"_blank\"");
        r.Write('>');
    }

    private sealed class SafeLink : HtmlObjectRenderer<LinkInline>
    {
        protected override void Write(HtmlRenderer renderer, LinkInline link)
        {
            if (link.IsImage)
            {
                // 外の画像を勝手に読みに行かせない。代わりの文字だけ
                var html = renderer.EnableHtmlForInline;
                renderer.EnableHtmlForInline = false;
                renderer.WriteChildren(link);
                renderer.EnableHtmlForInline = html;
                return;
            }
            var href = (link.GetDynamicUrl is { } dynamic ? dynamic() : link.Url) ?? "";
            if (!Allowed().IsMatch(href))
            {
                renderer.WriteChildren(link);
                return;
            }
            Open(renderer, href);
            renderer.WriteChildren(link);
            renderer.Write("</a>");
        }
    }

    private sealed class SafeAutolink : HtmlObjectRenderer<AutolinkInline>
    {
        protected override void Write(HtmlRenderer renderer, AutolinkInline link)
        {
            var href = link.IsEmail ? $"mailto:{link.Url}" : link.Url;
            if (!Allowed().IsMatch(href))
            {
                renderer.WriteEscape(link.Url);
                return;
            }
            Open(renderer, href);
            renderer.WriteEscape(link.Url);
            renderer.Write("</a>");
        }
    }
}
