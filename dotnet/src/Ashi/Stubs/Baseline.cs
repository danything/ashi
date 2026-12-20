namespace Ashi.Legs;

// 仮のもの (guard 組の legs/baseline.ts)。束ねるときに本物に差し替える。
// wilson は内省の文に数字が出るので、golden を通すために中身も baseline.ts と同じ式で写してある

public static partial class Baseline
{
    /// <summary>Wilson の 95% の幅 (baseline.ts の wilson)</summary>
    public static (double Lo, double Hi) Wilson(double hits, double total)
    {
        if (total == 0) return (0, 1);
        const double z = 1.96;
        var p = hits / total;
        var d = 1 + z * z / total;
        var c = p + z * z / (2 * total);
        var r = z * Math.Sqrt((p * (1 - p) + z * z / (4 * total)) / total);
        return (Math.Max(0, (c - r) / d), Math.Min(1, (c + r) / d));
    }
}
