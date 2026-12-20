using Ashi.Core;

namespace Ashi.Heads;

/// <summary>設定の head から頭を作る (head/make.ts)。頭を増やすときはここに足す</summary>
public static class Make
{
    /// <summary>
    /// Claude Code の頭に足の道具を渡す MCP サーバーの起動の仕方。この実行ファイル自身を `mcp --home=<dir>` で動かす
    /// (Bun 版は build/mcp.js か src/mcp.ts を探していた。こちらは同じ実行ファイルなので、いつもある)。
    /// 状態ディレクトリを渡すのは、ノートを探す道具 (search_notes) のため
    /// </summary>
    public static McpLaunch? McpServer(string home)
    {
        var self = Environment.ProcessPath;
        if (string.IsNullOrEmpty(self)) return null;
        var args = new List<string>();
        // dotnet Ashi.dll で動いているとき (手元・テスト) は、dll の場所を先に渡す
        if (Path.GetFileNameWithoutExtension(self) == "dotnet")
        {
            var dll = Environment.GetCommandLineArgs().FirstOrDefault();
            if (string.IsNullOrEmpty(dll) || !dll.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) return null;
            args.Add(Path.GetFullPath(dll));
        }
        args.Add("mcp");
        args.Add($"--home={Path.GetFullPath(home)}");
        return new McpLaunch(self, args);
    }

    /// <summary>設定の head から頭を作る (makeHead)</summary>
    public static IHead MakeHead(Config cfg, string home)
    {
        if (cfg.Head == "claude-code")
        {
            return new ClaudeCodeHead(new ClaudeCodeHeadOptions
            {
                Model = cfg.Model,
                Effort = cfg.Effort,
                Home = home,
                Mcp = McpServer(home),
            });
        }
        return new ClaudeHead(new ClaudeHeadOptions { Model = cfg.Model, Effort = cfg.Effort });
    }
}
