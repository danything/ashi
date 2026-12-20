using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Heads;
using Ashi.Legs;

namespace Ashi;

/// <summary>
/// Claude Code の頭に Ashi の道具を渡す MCP サーバー (stdio)。CLI が `--mcp-config` で `ashi mcp --home=<dir>` を起動する (mcp.ts)。
///
/// 頭が Claude Code だと、足の道具 (fetch_url など) を直には渡せない。組み込みの WebFetch だと
/// プライベートアドレスを読まないガードも効かない。ここで足の道具をそのまま出す。
/// 渡すのは読むだけの道具だけ。秘密は要らないので、CLI が落とした環境のまま動く。
///
/// MCP の stdio は 1 行 1 JSON-RPC。使うのは initialize・tools/list・tools/call・ping だけなので、
/// SDK は入れずにここで書く。
/// </summary>
public static class Mcp
{
    /// <summary>出す道具。状態ディレクトリ (home) があればノートを探す道具も出す。本文は頭が Read で notes/ から読む</summary>
    public static List<Tool> Tools(string? home)
    {
        var cfg = ConfigRules.Default();
        List<Tool> tools = [Legs.Tools.FetchUrlTool(cfg), .. Papers.PaperTools(cfg), Archive.ArchiveTool(cfg)];
        if (home is not null) tools.AddRange(Legs.Tools.NoteTools(new Store(home)).Where(t => t.Name == "search_notes"));
        return tools;
    }

    private static JsonObject Msg(JsonNode? id, string key, JsonNode value) =>
        new() { ["id"] = id?.DeepClone(), [key] = value };

    /// <summary>1 つの要求に答える。id の無いもの (通知) には返事をしない (null)</summary>
    public static async Task<JsonObject?> Handle(JsonObject req, IReadOnlyList<Tool>? tools = null)
    {
        var id = req["id"];
        if (id is null) return null;
        var method = Str(req["method"]);
        var p = req["params"] as JsonObject;
        switch (method)
        {
            case "initialize":
                return Msg(id, "result", new JsonObject
                {
                    ["protocolVersion"] = JsString(p?["protocolVersion"]) ?? "2025-06-18",
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject { ["name"] = "ashi", ["version"] = "1" },
                });
            case "ping":
                return Msg(id, "result", new JsonObject());
            case "tools/list":
                {
                    tools ??= Tools(null);
                    var list = new JsonArray();
                    foreach (var t in tools)
                        list.Put(new JsonObject
                        {
                            ["name"] = t.Name,
                            ["description"] = t.Description,
                            ["inputSchema"] = t.InputSchema.DeepClone(),
                        });
                    return Msg(id, "result", new JsonObject { ["tools"] = list });
                }
            case "tools/call":
                {
                    tools ??= Tools(null);
                    var name = JsString(p?["name"]) ?? "";
                    var tool = tools.FirstOrDefault(t => t.Name == name);
                    if (tool is null)
                        return Msg(id, "error", new JsonObject
                        {
                            ["code"] = -32602,
                            ["message"] = $"{JsString(p?["name"]) ?? "undefined"} という道具は無い",
                        });
                    try
                    {
                        var args = p?["arguments"] ?? new JsonObject();
                        var text = await tool.Run(JsonSerializer.SerializeToElement(args, HeadJson.Default.JsonNode), CancellationToken.None);
                        return Msg(id, "result", new JsonObject
                        {
                            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
                        });
                    }
                    catch (Exception e)
                    {
                        return Msg(id, "result", new JsonObject
                        {
                            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = e.Message }),
                            ["isError"] = true,
                        });
                    }
                }
            default:
                return Msg(id, "error", new JsonObject { ["code"] = -32601, ["message"] = $"{method ?? "undefined"} は無い" });
        }
    }

    /// <summary>
    /// 標準入力から 1 行ずつ読んで答える。道具は並べて呼ばれることがあるので、待たずに次の行を読む。
    /// 入力が閉じても、処理中の道具の返事を書き終えてから抜ける
    /// </summary>
    public static async Task<int> Serve(TextReader input, TextWriter output, IReadOnlyList<Tool> tools)
    {
        var gate = new SemaphoreSlim(1, 1);
        var pending = new List<Task>();
        async Task Send(JsonObject msg)
        {
            var line = new JsonObject { ["jsonrpc"] = "2.0" };
            foreach (var (k, v) in msg.ToList())
            {
                msg.Remove(k);
                line[k] = v;
            }
            await gate.WaitAsync();
            try
            {
                await output.WriteAsync(Json.Stringify(line) + "\n");
                await output.FlushAsync();
            }
            finally { gate.Release(); }
        }

        while (await input.ReadLineAsync() is { } raw)
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            JsonObject? req;
            try { req = JsonNode.Parse(line) as JsonObject; }
            catch (JsonException) { req = null; }
            if (req is null)
            {
                await Send(new JsonObject
                {
                    ["id"] = null,
                    ["error"] = new JsonObject { ["code"] = -32700, ["message"] = "JSON として読めない" },
                });
                continue;
            }
            pending.Add(Task.Run(async () =>
            {
                if (await Handle(req, tools) is { } res) await Send(res);
            }));
        }
        try { await Task.WhenAll(pending); }
        catch (Exception) { /* 1 つの失敗で他の返事を止めない (allSettled) */ }
        return 0;
    }

    /// <summary>この実行ファイルの `mcp` サブコマンド</summary>
    public static Task<int> Run(string home)
    {
        var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        return Serve(stdin, stdout, Tools(home));
    }

    private static string? Str(JsonNode? v) =>
        v is JsonValue jv && jv.GetValueKind() == JsonValueKind.String ? jv.GetValue<string>() : null;

    /// <summary>String(v) (文字ならそのまま、ほかは JSON の書き方)</summary>
    private static string? JsString(JsonNode? v) => v is null ? null : Str(v) ?? Json.Stringify(v);
}
