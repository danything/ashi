namespace Ashi.Core;

/// <summary>
/// さいころ。既定は Random.Shared。ASHI_SEED があれば mulberry32 で決まった列を出す
/// (Bun 版と同じ列。新旧の比べ (e2e) で同じ選び方をさせるため。本番では使わない)。
/// </summary>
public static class Rng
{
    public static Func<double> Default { get; } = () => Random.Shared.NextDouble();

    /// <summary>ASHI_SEED が数ならその種の mulberry32、無ければ既定</summary>
    public static Func<double> FromEnv(Func<string, string?>? env = null)
    {
        var s = (env ?? Environment.GetEnvironmentVariable)("ASHI_SEED");
        return uint.TryParse(s, out var seed) ? Mulberry32(seed) : Default;
    }

    /// <summary>mulberry32 (Bun 版の src/cli.ts の seededRng と同じ式)</summary>
    public static Func<double> Mulberry32(uint seed)
    {
        var a = seed;
        return () =>
        {
            unchecked
            {
                a += 0x6D2B79F5;
                var t = a;
                t = (t ^ (t >> 15)) * (t | 1);
                t ^= t + (t ^ (t >> 7)) * (t | 61);
                return (t ^ (t >> 14)) / 4294967296.0;
            }
        };
    }

    /// <summary>randomUUID().slice(0, 8)</summary>
    public static string NewId() => Guid.NewGuid().ToString("N")[..8];
}
