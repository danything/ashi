#:property InvariantGlobalization=false
#:property TreatWarningsAsErrors=false
// NFKC の表を作る (src/Ashi/Core/nfkc.txt)。実行イメージ (chiseled) に ICU が無く、
// InvariantGlobalization では string.Normalize が何もしないので、ICU のある SDK のコンテナで書き出して埋め込む。
//   dotnet run tools/nfkc-gen.cs -- src/Ashi/Core/nfkc.txt
// 形 (どれも 16 進のコードポイント、空白区切り):
//   M <元> <写像...>   1 字の NFKC (元と違うものだけ)
//   C <前> <後> <合成>  正準の合成の組 (ハングルの音節は式で組むので入れない)
using System.Globalization;
using System.Text;

var path = args.Length > 0 ? args[0] : "src/Ashi/Core/nfkc.txt";
if ("\u30AB\u3099".Normalize(NormalizationForm.FormC) != "\u30AC")
{
    Console.Error.WriteLine("ICU が無い (string.Normalize が何もしない)");
    return 1;
}

static string Hex(string s)
{
    var parts = new List<string>();
    for (var i = 0; i < s.Length; i += char.IsSurrogatePair(s, i) ? 2 : 1)
        parts.Add(char.ConvertToUtf32(s, i).ToString("X", CultureInfo.InvariantCulture));
    return string.Join(' ', parts);
}

static List<int> Cps(string s)
{
    var o = new List<int>();
    for (var i = 0; i < s.Length; i += char.IsSurrogatePair(s, i) ? 2 : 1) o.Add(char.ConvertToUtf32(s, i));
    return o;
}

var sb = new StringBuilder();
sb.Append("# NFKC (ICU から) dotnet/tools/nfkc-gen.cs で作った。手で直さない\n");
int maps = 0, pairs = 0;
for (var cp = 0; cp <= 0x10FFFF; cp++)
{
    if (cp is >= 0xD800 and <= 0xDFFF) continue;
    var s = char.ConvertFromUtf32(cp);
    string k, d, c;
    try
    {
        k = s.Normalize(NormalizationForm.FormKC);
        d = s.Normalize(NormalizationForm.FormD);
        c = s.Normalize(NormalizationForm.FormC);
    }
    catch (ArgumentException)
    {
        continue;
    }
    if (k != s)
    {
        sb.Append("M ").Append(Hex(s)).Append(' ').Append(Hex(k)).Append('\n');
        maps++;
    }
    if (cp is >= 0xAC00 and <= 0xD7A3) continue;
    if (d == s || c != s) continue;
    var dc = Cps(d);
    var last = char.ConvertFromUtf32(dc[^1]);
    var head = string.Concat(dc.Take(dc.Count - 1).Select(char.ConvertFromUtf32)).Normalize(NormalizationForm.FormC);
    if (Cps(head).Count != 1) continue;
    if ((head + last).Normalize(NormalizationForm.FormC) != s) continue;
    sb.Append("C ").Append(Hex(head)).Append(' ').Append(Hex(last)).Append(' ').Append(Hex(s)).Append('\n');
    pairs++;
}
File.WriteAllText(path, sb.ToString());
Console.WriteLine($"{path}: 写像 {maps}・合成 {pairs}");
return 0;
