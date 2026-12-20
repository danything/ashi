using Ashi.Core;

namespace Ashi.Legs;

// 仮のもの (x 組の legs/x-cleanup.ts 待ち)
public static partial class XCleanupLeg
{
    public const int CleanupBatch = 50;
    public const int CleanupEveryMs = 15 * 60_000;

    public static List<string> ParseArchive(string text, DateTimeOffset before, IReadOnlySet<string> keep) => throw new NotImplementedException("x-cleanup 待ち");

    public static HashSet<string> AshiPostIds(Store store) => throw new NotImplementedException("x-cleanup 待ち");

    public static XCleanup StartCleanup(Store store, List<string> ids, DateTimeOffset now) => throw new NotImplementedException("x-cleanup 待ち");

    public static XCleanup? RetryFailed(Store store) => throw new NotImplementedException("x-cleanup 待ち");
}
