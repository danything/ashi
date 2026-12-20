// 仮のもの (guard 組の legs/guard.ts 待ち)。束ねるときに消して本物に差し替える
namespace Ashi.Legs;

public static partial class Guard
{
    /// <summary>bigrams(text): NFKC・空白と記号を落として小文字にした文字の 2 字の組</summary>
    public static HashSet<string> Bigrams(string text) => throw new NotImplementedException();

    /// <summary>jaccard(a, b)</summary>
    public static double Jaccard(HashSet<string> a, HashSet<string> b) => throw new NotImplementedException();
}
