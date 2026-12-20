using Ashi.Core;

namespace Ashi;

public static partial class Cli
{
    private static partial Task<int> RunMore(string? cmd, Store store, Func<bool> requireInit)
    {
        Console.WriteLine("ashi init | step | walk | status | reset | core [--accept]");
        return Task.FromResult(0);
    }
}
