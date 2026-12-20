using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Ashi.Core;

namespace Ashi.Legs;

/// <summary>
/// 表計算のファイル (xlsx・ods・csv) を、列のある表として読む (legs/sheets.ts)。読むだけで、書かない。
///
/// Bun 版は hucre (依存ゼロのライブラリ) で読んでいた。.NET では、要約に要る分 (セルの値と型・日付の書式・
/// 繰り返し・共有文字列) だけを hucre と同じ決まりで、標準の zip と XML で読む (依存を足さない)。
/// 知らない人のファイルを読むので、zip を展開する前に、目次 (central directory) で中身の合計の大きさを確かめる
/// </summary>
public static partial class Sheets
{
    /// <summary>取ってくる表計算のファイルの上限 (圧縮されたまま)</summary>
    public const int SheetMaxBytes = 20_000_000;
    /// <summary>zip の中身を展開したときの合計の上限</summary>
    public const long SheetMaxUnzipped = 150_000_000;
    private const int MaxSheets = 3;
    private const int PreviewRows = 15;
    private const int MaxRows = 50_000;
    private const int CellChars = 60;

    /// <summary>JS の undefined (行の長さを超えた添字)。null とは別に数える</summary>
    private static readonly object Undefined = new();

    [GeneratedRegex(@"\.(xlsx|xlsm|ods|csv|tsv)\z")]
    private static partial Regex SheetExt();

    [GeneratedRegex(@"spreadsheetml|ms-excel\.sheet")]
    private static partial Regex XlsxType();

    [GeneratedRegex(@"text/(csv|tab-separated-values)")]
    private static partial Regex CsvType();

    /// <summary>表計算のファイルか ("xlsx" / "ods" / "csv" / null)。xlsx・ods は中身のバイト列で、csv は文字で読む</summary>
    public static string? SheetKind(string type, Uri url)
    {
        var t = type.ToLowerInvariant();
        var m = SheetExt().Match(Js.Pathname(url).ToLowerInvariant());
        var ext = m.Success ? m.Groups[1].Value : null;
        if (XlsxType().IsMatch(t) || ext == "xlsx" || ext == "xlsm") return "xlsx";
        if (t.Contains("opendocument.spreadsheet", StringComparison.Ordinal) || ext == "ods") return "ods";
        if (CsvType().IsMatch(t) || ext == "csv" || ext == "tsv") return "csv";
        return null;
    }

    /// <summary>
    /// zip の目次から、中身を展開したときの合計の大きさを出す。zip でない・目次が読めない・zip64 なら null (読まない)
    /// </summary>
    public static long? UnzippedSize(byte[] bytes)
    {

        uint U32(int i) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i, 4));
        ushort U16(int i) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i, 2));
        // 目次の終わり (EOCD) は末尾 22〜65,557 バイトの中にある
        var min = Math.Max(0, bytes.Length - 65_557);
        var eocd = -1;
        for (var i = bytes.Length - 22; i >= min; i--)
            if (U32(i) == 0x06054b50)
            {
                eocd = i;
                break;
            }
        if (eocd < 0) return null;
        var entries = U16(eocd + 10);
        var cdOffset = U32(eocd + 16);
        if (entries == 0xffff || cdOffset == 0xffffffff) return null;
        long p = cdOffset;
        long total = 0;
        for (var n = 0; n < entries; n++)
        {
            if (p + 46 > bytes.Length || U32((int)p) != 0x02014b50) return null;
            var size = U32((int)p + 24);
            if (size == 0xffffffff) return null;
            total += size;
            p += 46 + U16((int)p + 28) + U16((int)p + 30) + U16((int)p + 32);
        }
        return total;
    }

    private static string CellText(object? v)
    {
        if (v is null || ReferenceEquals(v, Undefined)) return "";
        var s = v switch
        {
            DateTimeOffset d => Time.Iso(d)[..10],
            double n => Js.Number(n),
            bool b => b ? "true" : "false",
            _ => v.ToString() ?? "",
        };
        return s.Length > CellChars ? $"{s[..CellChars]}…" : s;
    }

    private static bool Filled(object? c) => c is not null && !(c is string s && s == "");

    /// <summary>1 枚の表の要約: 行数・列名・先頭の行・列ごとの件数と数値の平均</summary>
    public static string SummarizeRows(string name, IReadOnlyList<IReadOnlyList<object?>> rows)
    {
        var body = rows.Where(r => r.Any(Filled)).ToList();
        if (body.Count == 0) return $"## {name}\n(空)";
        var width = body.Max(r => r.Count);
        var header = body[0];
        var data = body.Skip(1).ToList();
        var stats = Enumerable.Range(0, width).Select(i =>
        {
            // 短い行の足りない列は undefined で、空とは数えない (Bun 版と同じ)
            var vals = data.Select(r => i < r.Count ? r[i] : Undefined).Where(Filled).ToList();
            var nums = vals.OfType<double>().ToList();
            var label = CellText(i < header.Count ? header[i] : null);
            if (label == "") label = $"列{i + 1}";
            var mean = nums.Count > 0 ? Js.ToPrecision(nums.Aggregate(0.0, (a, x) => a + x) / nums.Count, 4) : "";
            return $"- {label}: {vals.Count} 件{(nums.Count > 0 ? $"(数値 {nums.Count}、平均 {mean})" : "")}";
        });
        var preview = string.Join("\n", body.Take(PreviewRows).Select(r => string.Join("\t", r.Select(CellText))));
        return $"## {name}({body.Count} 行 × {width} 列。1 行目を列名とみなした)\n\n先頭の {Math.Min(PreviewRows, body.Count)} 行(タブ区切り):\n{preview}\n\n列ごと:\n{string.Join("\n", stats)}";
    }

    /// <summary>csv を読み、要約を返す</summary>
    public static Task<string> SheetToText(string kind, string input)
    {
        if (kind == "csv") return Task.FromResult(SummarizeRows("CSV", ParseCsv(input).Take(MaxRows).ToList()));
        return SheetToText(kind, Array.Empty<byte>());
    }

    /// <summary>表計算のファイルを読み、シートごとの要約を返す。読めない・大きすぎるときは理由の文</summary>
    public static Task<string> SheetToText(string kind, byte[] bytes)
    {
        if (kind == "csv") return SheetToText(kind, string.Join(",", bytes));
        if (bytes.Length > SheetMaxBytes)
            return Task.FromResult($"(表のファイルが {bytes.Length} バイトで、上限 {SheetMaxBytes} を超えるので読まない)");
        var unzipped = UnzippedSize(bytes);
        if (unzipped is null) return Task.FromResult("(表のファイルの中身の大きさが確かめられないので読まない)");
        if (unzipped > SheetMaxUnzipped)
            return Task.FromResult($"(表のファイルを展開すると {unzipped} バイトになり、上限 {SheetMaxUnzipped} を超えるので読まない)");
        var sheets = kind == "ods" ? ReadOds(bytes, MaxRows) : ReadXlsx(bytes, MaxRows);
        if (sheets.Count == 0) return Task.FromResult("(シートが無い)");
        return Task.FromResult(string.Join("\n\n", sheets.Take(MaxSheets).Select(s => SummarizeRows(s.Name, s.Rows))));
    }

    private sealed record SheetData(string Name, List<IReadOnlyList<object?>> Rows);

    // ---- CSV (hucre の parseCsv(text, { typeInference: true }) と同じ決まり)

    internal static List<IReadOnlyList<object?>> ParseCsv(string input)
    {
        var text = input;
        if (text.Length > 0 && (text[0] == '\uFEFF' || text[0] == '\uFFFE')) text = text[1..];
        if (text.Length == 0) return [];
        var delimiter = DetectDelimiter(text);
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuoted = false;
        var fieldWasQuoted = false;
        var i = 0;
        while (i < text.Length)
        {
            var ch = text[i];
            if (inQuoted)
            {
                if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i += 2;
                    continue;
                }
                if (ch == '"')
                {
                    inQuoted = false;
                    i++;
                    continue;
                }
                field.Append(ch);
                i++;
                continue;
            }
            if (ch == delimiter)
            {
                row.Add(field.ToString());
                field.Clear();
                fieldWasQuoted = false;
                i++;
                continue;
            }
            if (ch is '\r' or '\n')
            {
                row.Add(field.ToString());
                field.Clear();
                fieldWasQuoted = false;
                rows.Add(row);
                row = [];
                i += ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? 2 : 1;
                continue;
            }
            if (ch == '"' && field.Length == 0)
            {
                inQuoted = true;
                fieldWasQuoted = true;
                i++;
                continue;
            }
            field.Append(ch);
            i++;
        }
        if (field.Length > 0 || row.Count > 0 || fieldWasQuoted)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }
        return rows.Select(r => (IReadOnlyList<object?>)r.Select(InferType).ToList()).ToList();
    }

    private static char DetectDelimiter(string input)
    {
        var lines = SampleLines(input, 10);
        if (lines.Count == 0) return ',';
        var best = ',';
        var bestScore = -1;
        foreach (var d in new[] { ',', ';', '\t', '|' })
        {
            var nonZero = lines.Select(l => CountUnquoted(l, d)).Where(c => c > 0).ToList();
            if (nonZero.Count == 0) continue;
            var mode = nonZero[0];
            var score = nonZero.Count(c => c == mode) * 1000 + mode;
            if (score > bestScore)
            {
                bestScore = score;
                best = d;
            }
        }
        return best;
    }

    private static List<string> SampleLines(string input, int n)
    {
        var lines = new List<string>();
        var cur = new StringBuilder();
        var inQuoted = false;
        for (var i = 0; i < input.Length && lines.Count < n; i++)
        {
            var ch = input[i];
            if (inQuoted)
            {
                if (ch == '"' && i + 1 < input.Length && input[i + 1] == '"')
                {
                    cur.Append(ch);
                    i++;
                    continue;
                }
                if (ch == '"') inQuoted = false;
                cur.Append(ch);
                continue;
            }
            if (ch == '"')
            {
                inQuoted = true;
                cur.Append(ch);
                continue;
            }
            if (ch is '\n' or '\r')
            {
                if (cur.Length > 0)
                {
                    lines.Add(cur.ToString());
                    cur.Clear();
                }
                if (ch == '\r' && i + 1 < input.Length && input[i + 1] == '\n') i++;
                continue;
            }
            cur.Append(ch);
        }
        if (cur.Length > 0 && lines.Count < n) lines.Add(cur.ToString());
        return lines;
    }

    private static int CountUnquoted(string line, char d)
    {
        var count = 0;
        var inQuoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (inQuoted)
            {
                if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"')
                {
                    i++;
                    continue;
                }
                if (ch == '"') inQuoted = false;
                continue;
            }
            if (ch == '"')
            {
                inQuoted = true;
                continue;
            }
            if (ch == d) count++;
        }
        return count;
    }

    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}(?:T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]+)?(?:Z|[+-][0-9]{2}:?[0-9]{2})?)?\z")]
    private static partial Regex IsoDate();

    [GeneratedRegex(@"(?:Z|[+-][0-9]{2}:?[0-9]{2})\z")]
    private static partial Regex Zoned();

    [GeneratedRegex(@",([0-9]{3})")]
    private static partial Regex Thousands();

    [GeneratedRegex(@"^[+-]?(?:[0-9]+\.?[0-9]*|\.[0-9]+)(?:[eE][+-]?[0-9]+)?\z")]
    private static partial Regex NumberLike();

    private static object? InferType(string value)
    {
        var trimmed = Js.Trim(value);
        if (trimmed == "") return value;
        var lower = trimmed.ToLowerInvariant();
        if (lower == "true") return true;
        if (lower == "false") return false;
        if (IsoDate().IsMatch(trimmed) && ParseUtcDefault(trimmed) is { } date) return date;
        if (trimmed.Length > 1 && trimmed[0] == '0' && trimmed[1] != '.') return value;
        var stripped = Thousands().Replace(trimmed, "$1");
        if (stripped is "" or "-" or "+" || !NumberLike().IsMatch(stripped)) return value;
        var n = double.Parse(stripped, NumberStyles.Float, CultureInfo.InvariantCulture);
        return double.IsFinite(n) ? n : value;
    }

    [GeneratedRegex(@"([+-][0-9]{2})([0-9]{2})\z")]
    private static partial Regex CompactOffset();

    /// <summary>時差の無い日時は UTC として読む (hucre の parseUtcDefaultDateTime)</summary>
    private static DateTimeOffset? ParseUtcDefault(string text)
    {
        var t = Js.Trim(text);
        var at = t.IndexOf('T', StringComparison.Ordinal);
        var zoned = at >= 0 && Zoned().IsMatch(t[(at + 1)..]);
        var s = at >= 0 && !zoned ? t + "Z" : t;
        // +0900 のような時差は +09:00 にして読む
        var m = CompactOffset().Match(s);
        if (at >= 0 && m.Success) s = s[..m.Index] + m.Groups[1].Value + ":" + m.Groups[2].Value;
        return DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d) ? d : null;
    }

    // ---- zip と XML の下回り

    private sealed class Zip(ZipArchive archive)
    {
        private readonly Dictionary<string, ZipArchiveEntry> _entries = archive.Entries
            .GroupBy(e => e.FullName, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        public bool Has(string path) => _entries.ContainsKey(path);

        public XDocument Xml(string path)
        {
            using var s = _entries[path].Open();
            using var r = XmlReader.Create(s, Settings);
            return XDocument.Load(r, LoadOptions.PreserveWhitespace);
        }

        /// <summary>大きくなりうるもの (シート・共有文字列・content.xml) は全体を読まずに流して読む</summary>
        public XmlReader Reader(string path) => XmlReader.Create(_entries[path].Open(), ReaderSettings);

        public string Text(string path)
        {
            using var s = _entries[path].Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return Js.DecodeUtf8(ms.ToArray());
        }
    }

    private static readonly XmlReaderSettings Settings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreWhitespace = false,
    };

    private static readonly XmlReaderSettings ReaderSettings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreWhitespace = false,
        CloseInput = true,
    };

    /// <summary>いまの要素の子のうち、最初の local の要素へ進む (無ければ false)。XDocument の Kid と同じ選び方</summary>
    private static bool Descend(XmlReader r, string local)
    {
        if (r.IsEmptyElement) return false;
        var depth = r.Depth;
        r.Read();
        while (!r.EOF && r.Depth > depth)
        {
            if (r.NodeType == XmlNodeType.Element && r.Depth == depth + 1)
            {
                if (r.LocalName == local) return true;
                r.Skip();
                continue;
            }
            r.Read();
        }
        return false;
    }

    /// <summary>いまの要素の子のうち local のものを、1 つずつ XElement にして返す (全体は持たない。Kids と同じ選び方)</summary>
    private static IEnumerable<XElement> Children(XmlReader r, string local)
    {
        if (r.IsEmptyElement) yield break;
        var depth = r.Depth;
        r.Read();
        while (!r.EOF && r.Depth > depth)
        {
            if (r.NodeType == XmlNodeType.Element && r.Depth == depth + 1)
            {
                if (r.LocalName == local) yield return (XElement)XNode.ReadFrom(r);
                else r.Skip();
                continue;
            }
            r.Read();
        }
    }

    /// <summary>いまの要素の子のうち local のものを、その要素だけを読む reader にして返す (途中でやめても次の子へ進める)</summary>
    private static IEnumerable<XmlReader> ChildReaders(XmlReader r, string local)
    {
        if (r.IsEmptyElement) yield break;
        var depth = r.Depth;
        r.Read();
        while (!r.EOF && r.Depth > depth)
        {
            if (r.NodeType == XmlNodeType.Element && r.Depth == depth + 1)
            {
                if (r.LocalName != local)
                {
                    r.Skip();
                    continue;
                }
                using (var sub = r.ReadSubtree())
                {
                    sub.Read();
                    yield return sub;
                }
                // 閉じると元の reader はこの要素の終わり (空の要素なら要素そのもの) にいる
                r.Read();
                continue;
            }
            r.Read();
        }
    }

    private static string? AttrOf(XmlReader r, string local)
    {
        string? found = null;
        if (r.MoveToFirstAttribute())
        {
            do
            {
                if (r.LocalName == local)
                {
                    found = r.Value;
                    break;
                }
            } while (r.MoveToNextAttribute());
            r.MoveToElement();
        }
        return found;
    }

    private static Zip OpenZip(byte[] bytes, string what)
    {
        try { return new Zip(new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read)); }
        catch (InvalidDataException e) { throw new InvalidDataException($"Failed to open {what} file: not a valid ZIP archive", e); }
    }

    private static string? Attr(XElement e, string local) =>
        e.Attributes().FirstOrDefault(a => a.Name.LocalName == local)?.Value;

    private static string? Attr(XElement e, string prefixLocal, XNamespace? ns) =>
        ns is null ? Attr(e, prefixLocal) : e.Attribute(ns + prefixLocal)?.Value;

    private static IEnumerable<XElement> Kids(XElement e, string local) => e.Elements().Where(c => c.Name.LocalName == local);

    private static XElement? Kid(XElement? e, string local) => e?.Elements().FirstOrDefault(c => c.Name.LocalName == local);

    // ---- xlsx (hucre の readXlsx(bytes, { sheets: [0, 1, 2], maxRows }) と同じ決まり)

    private sealed record Rel(string Id, string Type, string Target);

    private static List<Rel> Rels(XDocument doc) =>
        doc.Root is null ? [] : Kids(doc.Root, "Relationship")
            .Select(r => new Rel(Attr(r, "Id") ?? "", Attr(r, "Type") ?? "", Attr(r, "Target") ?? ""))
            .ToList();

    private static bool RelIs(Rel r, string type) =>
        r.Type == $"http://schemas.openxmlformats.org/officeDocument/2006/relationships/{type}" ||
        r.Type == $"http://purl.oclc.org/ooxml/officeDocument/relationships/{type}" ||
        r.Type.EndsWith("/" + type, StringComparison.Ordinal);

    private static string ResolvePath(string dir, string target)
    {
        if (target.StartsWith('/')) return target[1..];
        var parts = dir.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var p in target.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (p == "..")
            {
                if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
            }
            else if (p != ".") parts.Add(p);
        }
        return string.Join("/", parts);
    }

    private static string Dirname(string path)
    {
        var i = path.LastIndexOf('/');
        return i < 0 ? "" : path[..i];
    }

    private static string RelsPathFor(string path)
    {
        var dir = Dirname(path);
        return dir != "" ? $"{dir}/_rels/{path[(dir.Length + 1)..]}.rels" : $"_rels/{path}.rels";
    }

    [GeneratedRegex("_x([0-9A-Fa-f]{4})_")]
    private static partial Regex OoxmlEscape();

    private static string DecodeOoxml(string text) =>
        !text.Contains("_x", StringComparison.Ordinal) ? text
            : OoxmlEscape().Replace(text, m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());

    private static readonly HashSet<int> DateFormatIds =
        [14, 15, 16, 17, 18, 19, 20, 21, 22, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 45, 46, 47, 50, 51, 52, 53, 54, 55, 56, 57, 58];

    [GeneratedRegex(@"\[[$\-A-Za-z0-9_]*\]")]
    private static partial Regex Bracketed();

    [GeneratedRegex(@"\\.")]
    private static partial Regex EscapedChar();

    [GeneratedRegex("\"[^\"]*\"")]
    private static partial Regex Quoted();

    [GeneratedRegex(@"[*_].")]
    private static partial Regex Padding();

    [GeneratedRegex(@"^(General|@)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GeneralFmt();

    [GeneratedRegex(@"(?:^|[^a-z])h{1,2}(?:[^a-z]|$)|\bh{1,2}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HourToken();

    [GeneratedRegex(@"(?:^|[^a-z])s{1,2}(?:[^a-z]|$)|\bs{1,2}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecondToken();

    [GeneratedRegex(@"am/pm|a/p", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AmPm();

    [GeneratedRegex(@"\[h+\]|\[m+\]|\[s+\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Elapsed();

    /// <summary>数の書式が日付か (hucre の isDateFormat)</summary>
    private static bool IsDateFormat(string fmt)
    {
        if (fmt == "") return false;
        if (int.TryParse(fmt, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && DateFormatIds.Contains(id)) return true;
        var cleaned = Bracketed().Replace(fmt, "");
        cleaned = EscapedChar().Replace(cleaned, " ");
        cleaned = Quoted().Replace(cleaned, " ");
        var joined = Padding().Replace(Quoted().Replace(EscapedChar().Replace(Bracketed().Replace(fmt, ""), ""), ""), "").ToLowerInvariant();
        cleaned = Padding().Replace(cleaned, "");
        if (GeneralFmt().IsMatch(Js.Trim(cleaned))) return false;
        var lower = cleaned.ToLowerInvariant();
        if (lower.Contains('h') || lower.Contains('s'))
        {
            if (HourToken().IsMatch(lower)) return true;
            if (SecondToken().IsMatch(lower)) return true;
        }
        if (AmPm().IsMatch(lower)) return true;
        if (Elapsed().IsMatch(fmt)) return true;
        if (lower.Contains('y')) return true;
        if (lower.Contains('d')) return true;
        return lower.Contains("mmm", StringComparison.Ordinal) || joined.Contains("mmm", StringComparison.Ordinal);
    }

    private sealed class Styles
    {
        public Dictionary<int, string> NumFmts { get; } = [];
        public List<int> CellXfs { get; } = [];

        public bool IsDate(int styleIndex)
        {
            if (styleIndex < 0 || styleIndex >= CellXfs.Count) return false;
            var id = CellXfs[styleIndex];
            if (NumFmts.TryGetValue(id, out var custom)) return IsDateFormat(custom);
            return DateFormatIds.Contains(id);
        }
    }

    private static Styles ParseStyles(XDocument doc)
    {
        var s = new Styles();
        var root = doc.Root;
        foreach (var f in Kids(Kid(root, "numFmts") ?? new XElement("x"), "numFmt"))
            if (int.TryParse(Attr(f, "numFmtId"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
                s.NumFmts[id] = Attr(f, "formatCode") ?? "";
        foreach (var xf in Kids(Kid(root, "cellXfs") ?? new XElement("x"), "xf"))
            s.CellXfs.Add(int.TryParse(Attr(xf, "numFmtId"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : 0);
        return s;
    }

    private static string InnerText(XElement e) => string.Concat(e.DescendantNodes().OfType<XText>().Select(t => t.Value));

    private static List<string> ParseSharedStrings(Zip zip, string path)
    {
        var output = new List<string>();
        using var r = zip.Reader(path);
        if (r.MoveToContent() != XmlNodeType.Element) return output;
        foreach (var si in Children(r, "si"))
        {
            var runs = Kids(si, "r").ToList();
            if (runs.Count == 0)
            {
                var t = Kids(si, "t").LastOrDefault();
                output.Add(DecodeOoxml(t is null ? "" : InnerText(t)));
                continue;
            }
            output.Add(string.Concat(runs.Select(r => DecodeOoxml(Kids(r, "t").LastOrDefault() is { } t ? InnerText(t) : ""))));
        }
        return output;
    }

    private static readonly long Epoch1900 = new DateTimeOffset(1899, 12, 31, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
    private static readonly long Epoch1904 = new DateTimeOffset(1904, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

    private static object SerialToDate(double serial, bool is1904)
    {
        double ms;
        if (is1904) ms = Epoch1904 + Math.Floor(serial * 864e5 + 0.5);
        else if (serial == 60) return new DateTimeOffset(1900, 2, 28, 0, 0, 0, TimeSpan.Zero);
        else ms = Epoch1900 + Math.Floor((serial > 60 ? serial - 1 : serial) * 864e5 + 0.5);
        // JS の Date の範囲 (±8.64e15 ms) を超えたら Invalid Date。toISOString が投げる
        if (Math.Abs(ms) > 8.64e15 || ms < -62135596800000 || ms > 253402300799999)
            throw new InvalidOperationException("Invalid time value");
        return DateTimeOffset.FromUnixTimeMilliseconds((long)ms);
    }

    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}([T ][0-9]{2}:[0-9]{2}(:[0-9]{2}(\.[0-9]+)?)?(Z|[+-][0-9]{2}:?[0-9]{2})?)?\z")]
    private static partial Regex IsoCellDate();

    private static DateTimeOffset? ParseIsoCellDate(string text)
    {
        var t = Js.Trim(text);
        if (!IsoCellDate().IsMatch(t)) return null;
        return ParseUtcDefault(t.Replace(' ', 'T'));
    }

    [GeneratedRegex(@"^\$?([A-Za-z]+)\$?([0-9]+)\z")]
    private static partial Regex CellRef();

    private static (int Row, int Col)? ParseCellRef(string r)
    {
        var m = CellRef().Match(r);
        if (!m.Success) return null;
        var col = 0;
        foreach (var ch in m.Groups[1].Value.ToUpperInvariant()) col = col * 26 + (ch - 'A' + 1);
        if (!int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var row) || row < 1) return null;
        return (row - 1, col - 1);
    }

    private const int MaxRowIndex = 1_048_575;
    private const int MaxColIndex = 16_383;
    private const long MaxTotalCells = 20_000_000;

    private static List<SheetData> ReadXlsx(byte[] bytes, int maxRows)
    {
        var zip = OpenZip(bytes, "XLSX");
        if (!zip.Has("[Content_Types].xml")) throw new InvalidDataException("Invalid XLSX: missing [Content_Types].xml");
        if (!zip.Has("_rels/.rels")) throw new InvalidDataException("Invalid XLSX: missing _rels/.rels");
        var workbookRel = Rels(zip.Xml("_rels/.rels")).FirstOrDefault(r => RelIs(r, "officeDocument"))
            ?? throw new InvalidDataException("Invalid XLSX: cannot find workbook relationship in _rels/.rels");
        var workbookPath = workbookRel.Target.StartsWith('/') ? workbookRel.Target[1..] : workbookRel.Target;
        var workbookDir = Dirname(workbookPath);
        var wbRelsPath = workbookDir != "" ? $"{workbookDir}/_rels/{workbookPath[(workbookDir.Length + 1)..]}.rels" : $"_rels/{workbookPath}.rels";
        var wbRels = zip.Has(wbRelsPath) ? Rels(zip.Xml(wbRelsPath)) : [];
        if (!zip.Has(workbookPath)) throw new InvalidDataException($"Invalid XLSX: missing workbook at {workbookPath}");
        var wb = zip.Xml(workbookPath).Root ?? throw new InvalidDataException("Invalid XLSX: empty workbook");
        var pr = Kid(wb, "workbookPr");
        var is1904 = pr is not null && Attr(pr, "date1904") is "1" or "true";
        var infos = Kids(Kid(wb, "sheets") ?? new XElement("x"), "sheet")
            .Select(s => (Name: Attr(s, "name") ?? "", RId: s.Attributes().FirstOrDefault(a => a.Name.LocalName == "id" && a.Name.Namespace != XNamespace.None)?.Value ?? Attr(s, "id") ?? ""))
            .ToList();
        var shared = new List<string>();
        if (wbRels.FirstOrDefault(r => RelIs(r, "sharedStrings")) is { } ss && ResolvePath(workbookDir, ss.Target) is var ssPath && zip.Has(ssPath))
            shared = ParseSharedStrings(zip, ssPath);
        Styles? styles = null;
        if (wbRels.FirstOrDefault(r => RelIs(r, "styles")) is { } st && ResolvePath(workbookDir, st.Target) is var stPath && zip.Has(stPath))
            styles = ParseStyles(zip.Xml(stPath));
        var output = new List<SheetData>();
        // { sheets: [0, 1, 2] }
        foreach (var info in infos.Take(MaxSheets))
        {
            var rel = wbRels.FirstOrDefault(r => r.Id == info.RId);
            if (rel is not null && (RelIs(rel, "chartsheet") || RelIs(rel, "dialogsheet")))
            {
                output.Add(new SheetData(info.Name, []));
                continue;
            }
            var wsPath = rel is not null && RelIs(rel, "worksheet") ? ResolvePath(workbookDir, rel.Target) : null;
            if (wsPath is null || !zip.Has(wsPath)) throw new InvalidDataException($"Invalid XLSX: missing worksheet file for sheet \"{info.Name}\"");
            output.Add(new SheetData(info.Name, ReadWorksheet(zip, wsPath, shared, styles, is1904, maxRows)));
        }
        return output;
    }

    private static List<IReadOnlyList<object?>> ReadWorksheet(Zip zip, string path, List<string> shared, Styles? styles, bool is1904, int maxRows)
    {
        var rows = new List<List<object?>>();
        var maxRow = -1;
        var maxCol = -1;
        var dataRows = 0;
        var currentRowNum = 0;
        // 展開すると大きいので、行ごとに読む (要るのは先頭の行と列ごとの集計だけ)
        using var reader = zip.Reader(path);
        if (reader.MoveToContent() != XmlNodeType.Element || !Descend(reader, "sheetData")) return [];
        foreach (var rowEl in Children(reader, "row"))
        {
            if (maxRows > 0 && dataRows >= maxRows) break;
            currentRowNum = ConfigRules.JsNumber(Attr(rowEl, "r") ?? "") is { } rn && rn != 0 && !double.IsNaN(rn) ? (int)rn : currentRowNum + 1;
            var implicitCol = 0;
            foreach (var c in Kids(rowEl, "c"))
            {
                var cellRef = Attr(c, "r") ?? "";
                var t = Attr(c, "t") ?? "n";
                var styleIndex = int.TryParse(Attr(c, "s"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var si) ? si : -1;
                var vEl = Kid(c, "v");
                var valueText = vEl is null ? "" : InnerText(vEl);
                var fEl = Kid(c, "f");
                var fText = fEl is null ? "" : InnerText(fEl);
                var fType = fEl is null ? null : Attr(fEl, "t");
                var fSi = fEl is not null && int.TryParse(Attr(fEl, "si"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var fs) ? fs : -1;
                var hasFormula = fText != "" || (fType == "shared" && fSi >= 0) || fType == "dataTable";
                var isEl = Kid(c, "is");
                var runs = isEl is null ? [] : Kids(isEl, "r").ToList();
                var inlineText = isEl is not null && Kids(isEl, "t").LastOrDefault() is { } it ? InnerText(it) : "";
                var parsed = cellRef != "" ? ParseCellRef(cellRef) : null;
                var effRow = cellRef != "" ? parsed?.Row ?? -1 : currentRowNum - 1;
                var effCol = cellRef != "" ? parsed?.Col ?? -1 : implicitCol;
                implicitCol = effCol + 1;
                var carries = valueText != "" || inlineText != "" || runs.Count > 0 || hasFormula || t == "e" || t == "inlineStr";
                if (!carries || effRow < 0 || effCol < 0) continue;
                if (effRow > MaxRowIndex || effCol > MaxColIndex)
                    throw new InvalidDataException($"Cell reference \"{cellRef}\" is outside the supported sheet bounds (max row {MaxRowIndex + 1}, max col {MaxColIndex + 1})");
                while (rows.Count <= effRow) rows.Add([]);
                while (rows[effRow].Count <= effCol) rows[effRow].Add(null);
                object? value = null;
                switch (t)
                {
                    case "s":
                        if (valueText != "" && ConfigRules.JsNumber(valueText) is { } idx && idx >= 0 && idx < shared.Count && idx == Math.Floor(idx))
                            value = shared[(int)idx];
                        break;
                    case "str":
                        value = hasFormula && vEl is null ? null : DecodeOoxml(valueText);
                        break;
                    case "inlineStr":
                        value = runs.Count > 0
                            ? string.Concat(runs.Select(r => Kids(r, "t").LastOrDefault() is { } rt ? DecodeOoxml(InnerText(rt)) : ""))
                            : DecodeOoxml(inlineText);
                        break;
                    case "b":
                        value = hasFormula && valueText == "" ? null : valueText == "1" || valueText.ToLowerInvariant() == "true";
                        break;
                    case "e":
                        value = valueText;
                        break;
                    case "d":
                        value = ParseIsoCellDate(valueText) is { } d ? d : valueText != "" ? valueText : null;
                        break;
                    default:
                        if (valueText == "") break;
                        if (ConfigRules.JsNumber(valueText) is { } num && !double.IsNaN(num))
                            value = styles is not null && styleIndex >= 0 && styles.IsDate(styleIndex) ? SerialToDate(num, is1904) : num;
                        else value = valueText;
                        break;
                }
                rows[effRow][effCol] = value;
                if (effCol > maxCol) maxCol = effCol;
                if (effRow > maxRow) maxRow = effRow;
                if ((long)(maxRow + 1) * (maxCol + 1) > MaxTotalCells)
                    throw new InvalidDataException($"Sheet spans {(long)(maxRow + 1) * (maxCol + 1)} cells, over the {MaxTotalCells} limit.");
            }
            dataRows++;
        }
        // 表の形にそろえる (足りない列は null)
        if (maxRow >= 0)
            for (var r = 0; r <= maxRow; r++)
            {
                if (r >= rows.Count) rows.Add([]);
                while (rows[r].Count < maxCol + 1) rows[r].Add(null);
            }
        return rows.Select(r => (IReadOnlyList<object?>)r).ToList();
    }

    // ---- ods (hucre の readOds(bytes, { sheets: [0, 1, 2], maxRows }) と同じ決まり)

    private static List<SheetData> ReadOds(byte[] bytes, int maxRows)
    {
        var zip = OpenZip(bytes, "ODS");
        if (!zip.Has("mimetype"))
            throw new InvalidDataException("Invalid ODS: missing 'mimetype' entry. The file may not be a valid OpenDocument Spreadsheet.");
        var mime = Js.Trim(zip.Text("mimetype"));
        if (!mime.StartsWith("application/vnd.oasis.opendocument", StringComparison.Ordinal))
            throw new InvalidDataException($"Invalid ODS mimetype: \"{mime}\". Expected an OpenDocument type starting with \"application/vnd.oasis.opendocument\".");
        if (!zip.Has("content.xml")) throw new InvalidDataException("Invalid ODS: missing content.xml");
        // 展開すると大きいので、表の行ごとに読む
        using var reader = zip.Reader("content.xml");
        if (reader.MoveToContent() != XmlNodeType.Element || !Descend(reader, "body") || !Descend(reader, "spreadsheet")) return [];
        var output = new List<SheetData>();
        var idx = 0;
        foreach (var table in ChildReaders(reader, "table"))
        {
            var name = AttrOf(table, "name") ?? $"Sheet{idx + 1}";
            if (idx++ >= MaxSheets) continue;
            var rows = ReadOdsTable(Children(table, "table-row"), maxRows);
            // sheets の指定で読んだ表でも、行が無ければ落とす (hucre と同じ)
            if (rows.Count > 0) output.Add(new SheetData(name, rows));
        }
        return output;
    }

    private static int Repeat(string? raw, int max)
    {
        var n = ConfigRules.JsNumber(raw ?? "1") ?? double.NaN;
        if (double.IsNaN(n) || n <= 0) return 0;
        return (int)Math.Min(Math.Floor(n), max);
    }

    private static int ClampRepeat(string? raw)
    {
        var n = ConfigRules.JsNumber(raw ?? "1") ?? double.NaN;
        if (!double.IsFinite(n) || n < 1) return 1;
        return (int)Math.Min(Math.Truncate(n), 1_000_000);
    }

    private static string CollectText(XElement el)
    {
        var sb = new StringBuilder();
        foreach (var node in el.Nodes())
        {
            if (node is XText t) sb.Append(t.Value);
            else if (node is XElement c)
            {
                switch (c.Name.LocalName)
                {
                    case "s": sb.Append(' ', ClampRepeat(Attr(c, "c"))); break;
                    case "line-break": sb.Append('\n'); break;
                    case "tab": sb.Append('\t'); break;
                    default: sb.Append(CollectText(c)); break;
                }
            }
        }
        return sb.ToString();
    }

    private static string CellParagraphs(XElement cell)
    {
        var ps = Kids(cell, "p").ToList();
        return ps.Count == 0 ? "" : string.Join("\n", ps.Select(CollectText));
    }

    private static bool HasHyperlink(XElement cell) => Kids(cell, "p").Any(p => p.Descendants().Any(d => d.Name.LocalName == "a"));

    private static object? OdsValue(XElement cell)
    {
        var type = Attr(cell, "value-type") ?? "";
        switch (type)
        {
            case "string":
                var text = CellParagraphs(cell);
                if (text != "") return text;
                return Attr(cell, "string-value") ?? "";
            case "float":
            case "currency":
            case "percentage":
                var v = Attr(cell, "value");
                return v is null ? null : ConfigRules.JsNumber(v) ?? double.NaN;
            case "boolean":
                return Attr(cell, "boolean-value") switch { "true" => true, "false" => false, _ => null };
            case "date":
                var dv = Attr(cell, "date-value");
                return string.IsNullOrEmpty(dv) ? null : ParseUtcDefault(dv);
            case "time":
                var tv = Attr(cell, "time-value");
                return string.IsNullOrEmpty(tv) ? null : tv;
            default:
                var other = CellParagraphs(cell);
                return other != "" ? other : null;
        }
    }

    private sealed record OdsEntry(object? Value, int Repeat, double ColSpan, double RowSpan, bool HasMeta);

    private static List<IReadOnlyList<object?>> ReadOdsTable(IEnumerable<XElement> tableRows, int maxRows)
    {
        var rows = new List<IReadOnlyList<object?>>();
        var pendingEmpty = 0;
        // hucre は表の直下の行だけを読む (table-row-group などの中の行は読まない)
        foreach (var tableRow in tableRows)
        {
            if (maxRows > 0 && rows.Count >= maxRows) break;
            var rowRepeatRaw = ConfigRules.JsNumber(Attr(tableRow, "number-rows-repeated") ?? "1") ?? double.NaN;
            var entries = new List<OdsEntry>();
            foreach (var child in tableRow.Elements())
            {
                var local = child.Name.LocalName;
                if (local == "table-cell")
                {
                    var formula = Attr(child, "formula");
                    entries.Add(new OdsEntry(
                        OdsValue(child),
                        Repeat(Attr(child, "number-columns-repeated"), MaxColIndex + 1),
                        ConfigRules.JsNumber(Attr(child, "number-columns-spanned") ?? "1") ?? double.NaN,
                        ConfigRules.JsNumber(Attr(child, "number-rows-spanned") ?? "1") ?? double.NaN,
                        !string.IsNullOrEmpty(formula) || HasHyperlink(child)));
                }
                else if (local == "covered-table-cell")
                {
                    entries.Add(new OdsEntry(null, Repeat(Attr(child, "number-columns-repeated"), MaxColIndex + 1), 1, 1, false));
                }
            }
            // 末尾の空のセルは落とす
            while (entries.Count > 0)
            {
                var last = entries[^1];
                if (last.Value is not null || last.ColSpan != 1 || last.RowSpan != 1 || last.HasMeta) break;
                entries.RemoveAt(entries.Count - 1);
            }
            var rowData = new List<object?>();
            foreach (var e in entries)
                for (var r = 0; r < e.Repeat; r++) rowData.Add(e.Value);
            if (rowData.Count == 0)
            {
                if (rowRepeatRaw > 0) pendingEmpty += (int)Math.Min(rowRepeatRaw, MaxRowIndex + 1);
                continue;
            }
            if (pendingEmpty > 0)
            {
                var flush = Math.Min(pendingEmpty, MaxRowIndex + 1 - rows.Count);
                for (var r = 0; r < flush; r++) rows.Add([]);
                pendingEmpty = 0;
            }
            var rowRepeat = double.IsNaN(rowRepeatRaw) ? 0 : (int)Math.Min(rowRepeatRaw, MaxRowIndex + 1);
            var projected = (long)(rows.Count + rowRepeat) * rowData.Count;
            if (projected > MaxTotalCells)
                throw new InvalidDataException($"Sheet spans {projected} cells, over the {MaxTotalCells} limit. Raise `maxTotalCells` if the sheet really is this large.");
            for (var r = 0; r < rowRepeat; r++) rows.Add(r == 0 ? rowData : [.. rowData]);
        }
        while (rows.Count > 0 && rows[^1].Count == 0) rows.RemoveAt(rows.Count - 1);
        if (maxRows > 0 && rows.Count > maxRows) rows.RemoveRange(maxRows, rows.Count - maxRows);
        return rows;
    }
}
