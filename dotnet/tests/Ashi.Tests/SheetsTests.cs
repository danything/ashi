using System.Buffers.Binary;
using System.IO.Compression;
using System.Security;
using System.Text;
using System.Text.Json.Nodes;
using Ashi.Legs;

namespace Ashi.Tests;

[TestClass]
public sealed class SheetsTests
{
    private const string Xlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private static readonly Ashi.Core.Config Cfg = Net.Cfg(200_000);

    /// <summary>hucre の writeXlsx の代わり (共有文字列と数の、いちばん小さい xlsx)</summary>
    private static byte[] Book()
    {
        object[][] rows =
        [
            ["参加者", "条件", "評価"],
            ["p1", "A", 3],
            ["p2", "B", 5],
            ["p3", "A", 4],
        ];
        var strings = new List<string>();
        var sheet = new StringBuilder("""<?xml version="1.0" encoding="UTF-8"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>""");
        for (var r = 0; r < rows.Length; r++)
        {
            sheet.Append($"<row r=\"{r + 1}\">");
            for (var c = 0; c < rows[r].Length; c++)
            {
                var cellRef = $"{(char)('A' + c)}{r + 1}";
                if (rows[r][c] is string s)
                {
                    if (!strings.Contains(s)) strings.Add(s);
                    sheet.Append($"<c r=\"{cellRef}\" t=\"s\"><v>{strings.IndexOf(s)}</v></c>");
                }
                else sheet.Append($"<c r=\"{cellRef}\"><v>{rows[r][c]}</v></c>");
            }
            sheet.Append("</row>");
        }
        sheet.Append("</sheetData></worksheet>");
        var sst = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">"
            + string.Concat(strings.Select(s => $"<si><t>{SecurityElement.Escape(s)}</t></si>")) + "</sst>";
        var files = new Dictionary<string, string>
        {
            ["[Content_Types].xml"] = """<?xml version="1.0" encoding="UTF-8"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/></Types>""",
            ["_rels/.rels"] = """<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>""",
            ["xl/workbook.xml"] = """<?xml version="1.0" encoding="UTF-8"?><workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="実験2" sheetId="1" r:id="rId1"/></sheets></workbook>""",
            ["xl/_rels/workbook.xml.rels"] = """<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/sharedStrings" Target="sharedStrings.xml"/></Relationships>""",
            ["xl/worksheets/sheet1.xml"] = sheet.ToString(),
            ["xl/sharedStrings.xml"] = sst,
        };
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, body) in files)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                w.Write(body);
            }
        return ms.ToArray();
    }

    private static GetDeps Serve(Func<HttpResponseMessage> res) =>
        new() { Handler = new FakeHandler(_ => res()), Resolve = Net.PublicResolve };

    [TestMethod(DisplayName = "xlsx をシートごとに、列名・先頭の行・列ごとの件数と平均の要約にする")]
    public async Task ReadsXlsx()
    {
        var bytes = Book();
        var output = await Tools.FetchUrlTool(Cfg, Serve(() => Res.Bytes(bytes, Xlsx))).Call(new JsonObject { ["url"] = "https://osf.io/download/abc" });
        Assert.Contains("## 実験2(4 行 × 3 列", output);
        Assert.Contains("参加者\t条件\t評価", output);
        Assert.Contains("- 評価: 3 件(数値 3、平均 4.000)", output);
    }

    [TestMethod(DisplayName = "展開すると大きすぎる zip は読まない")]
    public async Task ZipBomb()
    {
        var bytes = Book();
        // 目次の 1 件目の「展開後の大きさ」を書き換える
        for (var i = bytes.Length - 22; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i)) != 0x06054b50) continue;
            var cd = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i + 16));
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(cd + 24), (uint)(Sheets.SheetMaxUnzipped + 1));
            break;
        }
        Assert.IsGreaterThan(Sheets.SheetMaxUnzipped, Sheets.UnzippedSize(bytes) ?? 0);
        var output = await Tools.FetchUrlTool(Cfg, Serve(() => Res.Bytes(bytes, Xlsx))).Call(new JsonObject { ["url"] = "https://osf.io/download/abc" });
        Assert.Contains("上限", output);
        Assert.DoesNotContain("参加者", output);
        Assert.IsNull(Sheets.UnzippedSize([1, 2, 3]));
    }

    [TestMethod(DisplayName = "csv は要約と元の文字の先頭を返す")]
    public async Task ReadsCsv()
    {
        var output = await Tools.FetchUrlTool(Cfg, Serve(() => Res.Text("a,b\n1,2\n3,4\n", "text/csv"))).Call(new JsonObject { ["url"] = "https://example.com/data.csv" });
        Assert.Contains("## CSV(3 行 × 2 列", output);
        Assert.Contains("- b: 2 件(数値 2、平均 3.000)", output);
        Assert.Contains("## 元の文字(先頭)", output);
    }

    [TestMethod(DisplayName = "論文の共有サイトの 403 は弾かれたことに積まず、公開版を探す道に戻す")]
    public async Task Walled()
    {
        var blocked = new List<string>();
        var output = await Tools.FetchUrlTool(
            Cfg,
            Serve(() => Res.Text("no", "text/html", 403)),
            new FetchWatch { Blocked = (h, _) => blocked.Add(h), Ok = _ => { } }).Call(new JsonObject { ["url"] = "https://www.researchgate.net/publication/1" });
        Assert.Contains("find_papers", output);
        Assert.IsEmpty(blocked);
    }

    /// <summary>ods の content.xml (.NET で足した確かめ。TS のテストには無い)</summary>
    private static byte[] Ods()
    {
        const string content = """
            <?xml version="1.0" encoding="UTF-8"?>
            <office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0" xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0">
            <office:body><office:spreadsheet>
            <table:table table:name="表1">
            <table:table-row><table:table-cell office:value-type="string"><text:p>名前</text:p></table:table-cell><table:table-cell office:value-type="string"><text:p>点</text:p></table:table-cell></table:table-row>
            <table:table-row table:number-rows-repeated="2"><table:table-cell office:value-type="string"><text:p>a<text:s text:c="2"/>b</text:p></table:table-cell><table:table-cell office:value-type="float" office:value="1.5"/><table:table-cell table:number-columns-repeated="1000"/></table:table-row>
            <table:table-row><table:table-cell office:value-type="date" office:date-value="2026-09-01"/></table:table-row>
            <table:table-row table:number-rows-repeated="1048570"><table:table-cell table:number-columns-repeated="1024"/></table:table-row>
            </table:table>
            <table:table table:name="空"><table:table-row><table:table-cell/></table:table-row></table:table>
            </office:spreadsheet></office:body></office:document-content>
            """;
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, body) in new[] { ("mimetype", "application/vnd.oasis.opendocument.spreadsheet"), ("content.xml", content) })
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                w.Write(body);
            }
        return ms.ToArray();
    }

    [TestMethod(DisplayName = "ods を読む: 繰り返しを広げ、末尾の空のセルと空の表は落とす (.NET で足した)")]
    public async Task ReadsOds()
    {
        var output = await Sheets.SheetToText("ods", Ods());
        Assert.AreEqual(
            "## 表1(4 行 × 2 列。1 行目を列名とみなした)\n\n先頭の 4 行(タブ区切り):\n名前\t点\na  b\t1.5\na  b\t1.5\n2026-09-01\n\n列ごと:\n- 名前: 3 件\n- 点: 3 件(数値 2、平均 1.500)",
            output);
    }

    [TestMethod(DisplayName = "ods: 行の上限で 1 枚目を読みやめても、2 枚目の表を読む (流して読む。.NET で足した)")]
    public async Task OdsSecondTableAfterRowLimit()
    {
        const string content = """
            <office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0" xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0">
            <office:body><office:spreadsheet>
            <table:table table:name="大"><table:table-row table:number-rows-repeated="50000"><table:table-cell office:value-type="float" office:value="1"/></table:table-row><table:table-row><table:table-cell office:value-type="float" office:value="2"/></table:table-row></table:table>
            <table:table table:name="二枚目"><table:table-row><table:table-cell office:value-type="string"><text:p>見出し</text:p></table:table-cell></table:table-row></table:table>
            </office:spreadsheet></office:body></office:document-content>
            """;
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, body) in new[] { ("mimetype", "application/vnd.oasis.opendocument.spreadsheet"), ("content.xml", content) })
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                w.Write(body);
            }
        var output = await Sheets.SheetToText("ods", ms.ToArray());
        Assert.Contains("## 大(50000 行 × 1 列", output);
        Assert.Contains("## 二枚目", output);
        Assert.Contains("見出し", output);
    }

    [TestMethod(DisplayName = "種類は content-type か拡張子で見分ける")]
    public void Kinds()
    {
        Assert.AreEqual("xlsx", Sheets.SheetKind(Xlsx, new Uri("https://x.example/f")));
        Assert.AreEqual("ods", Sheets.SheetKind("application/octet-stream", new Uri("https://x.example/a.ods")));
        Assert.AreEqual("csv", Sheets.SheetKind("text/plain", new Uri("https://x.example/a.tsv")));
        Assert.IsNull(Sheets.SheetKind("text/html", new Uri("https://x.example/a")));
        Assert.AreEqual("## 空\n(空)", Sheets.SummarizeRows("空", [[null, ""]]));
    }
}
