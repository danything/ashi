using Ashi.Core;

namespace Ashi;

public static partial class Cli
{
    private static async partial Task<int> RunMore(string? cmd, Store store, Func<bool> requireInit)
    {
        switch (cmd)
        {
            // Claude Code の頭に足の道具を出す MCP サーバー (stdio)。頭の側 (Heads.Make.McpServer) が起動する
            case "mcp":
                return await Mcp.Run(store.Home);
            default:
                Console.WriteLine("ashi init | step | walk | status | reset | core [--accept]");
                return 0;
        }
    }
}
