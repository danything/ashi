using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ashi.Core;

namespace Ashi.Heads;

/// <summary>足の道具を出す MCP サーバーの起動の仕方 (--mcp-config の command と args)</summary>
public sealed record McpLaunch(string Command, IReadOnlyList<string> Args)
{
    public bool Equals(McpLaunch? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
}

public sealed record ClaudeCodeHeadOptions
{
    public string? Model { get; init; }
    /// <summary>low / medium / high / xhigh / max</summary>
    public string? Effort { get; init; }
    /// <summary>状態ディレクトリ。CLI をここで動かし、notes/ だけを読ませる</summary>
    public required string Home { get; init; }
    /// <summary>CLI の場所 (既定は PATH の claude)</summary>
    public string? Bin { get; init; }
    /// <summary>
    /// 足の道具を出す MCP サーバー (ashi mcp) の起動の仕方。あれば web の読み込みは足の fetch_url と
    /// 論文の道具を使い (プライベートアドレスを読まないガードが効く)、無ければ組み込みの WebFetch
    /// </summary>
    public McpLaunch? Mcp { get; init; }
    /// <summary>1 回の上限 (ミリ秒)。調べ物で長くなるので長め</summary>
    public int? TimeoutMs { get; init; }
    /// <summary>CLI に渡す環境 (既定はこのプロセスの環境)</summary>
    public IReadOnlyDictionary<string, string?>? Env { get; init; }

    public bool Equals(ClaudeCodeHeadOptions? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
}

/// <summary>
/// サブスク (Pro / Max) で動く頭。公式の Claude Code の CLI を `claude -p` で 1 回ずつ呼ぶ (head/claude-code.ts)。
/// Messages API はサブスクのトークンを受け付けないので、CLI を通す (Forgejo の AI レビューと同じ形)。
///
/// 足の道具は MCP サーバー (ashi mcp) で渡す (fetch_url・find_papers・read_paper・archived_copy・search_notes)。
/// ノートの本文と、MCP が無いときの代わりは組み込みの道具:
///   ノートを読む → Read。**状態ディレクトリの notes/ の中だけ** (ほかのパスは権限で拒まれる。2026-09-25 に確かめた)
///   web を読む   → WebFetch、web を探す → WebSearch
/// 書き込み・Bash は渡さない。手元のネットワークを読ませない制限は CLI の中では掛けられないので、
/// クラスタでは NetworkPolicy (deploy/networkpolicy.yaml) で Pod の外向きを止める。
///
/// 使った額はドルでは数えない (サブスクなので 0)。代わりに足が 1 日の歩数で止める (config の maxStepsPerDay)。
/// </summary>
public sealed partial class ClaudeCodeHead(ClaudeCodeHeadOptions opts) : IHead
{
    public string Name { get; } = opts.Model ?? "claude-opus-5-5";

    private static string ToolHint(bool mcp) =>
        "\n道具について: 過去のノートは notes/<id>.md にある(id は最近のノートの一覧の [ ] の中)。Read で読める。"
        + (mcp
            ? "\n最近のノートの一覧に出るのは 10 件だけ。古いノートは mcp__ashi__search_notes で語から探せる。歩き始める前に、同じことを前に調べていないか探し、あればその続きから歩く。"
            : "")
        + "\nweb は WebSearch で探し、"
        + (mcp ? "mcp__ashi__fetch_url で読む(PDF も読める)" : "WebFetch で読む")
        + "。"
        + (mcp
            ? "\n論文は mcp__ashi__find_papers(題・語・DOI)で探し、無料で読める版があれば mcp__ashi__read_paper で本文を読む。"
              + "\n出版社のページが 403 や有料で読めなくても、たいてい PMC やリポジトリに公開版がある。公開版が無い論文(非公開)は、要旨までで分かったことを書き、ノートに「未確認」と残す。blocked には書かない(持ち主にも開けられない)。"
              + "\n政府のサイト(go.jp)などがロボットを締め出して 403 のときは、mcp__ashi__archived_copy で Wayback Machine の写しを読む(写しの日付を確かめる)。blocked に書くのは、写しも無かったときだけ。"
            : "")
        + "\nファイルを書く道具やコマンドは無い。";

    /// <summary>動いている CLI。止めるとき (サーバーの終了) にまとめて止める</summary>
    private static readonly ConcurrentDictionary<Process, byte> Running = new();

    public static void StopAllClaudeCode()
    {
        foreach (var c in Running.Keys) Terminate(c);
    }

    public async Task<ThinkResult<JsonNode>> ThinkJson(ThinkRequest req, CancellationToken ct = default)
    {
        var tools = new List<string>();
        var allowed = new List<string>();
        var hasTools = req.Tools is { Count: > 0 };
        var mcp = hasTools && opts.Mcp is not null;
        if (hasTools)
        {
            tools.Add("Read");
            allowed.Add("Read(./notes/**)");
            if (mcp)
                allowed.AddRange([
                    "mcp__ashi__fetch_url",
                    "mcp__ashi__find_papers",
                    "mcp__ashi__read_paper",
                    "mcp__ashi__archived_copy",
                    "mcp__ashi__search_notes",
                ]);
            else
            {
                tools.Add("WebFetch");
                allowed.Add("WebFetch");
            }
        }
        if (req.AllowWeb)
        {
            tools.Add("WebSearch");
            allowed.Add("WebSearch");
        }

        // system は長い (コア原則・持ち主の地図・自己記述) ので、引数ではなくファイルで渡す
        var dir = Directory.CreateTempSubdirectory("ashi-head-").FullName;
        try
        {
            var sysFile = Path.Combine(dir, "system.md");
            await File.WriteAllTextAsync(sysFile, tools.Count > 0 ? $"{req.System}\n{ToolHint(mcp)}" : req.System, new UTF8Encoding(false), ct);
            var args = new List<string>
            {
                "-p",
                "--output-format",
                "json",
                "--json-schema",
                Json.Stringify(req.Schema),
                "--system-prompt-file",
                sysFile,
                "--model",
                Name,
                "--effort",
                opts.Effort ?? "high",
                "--tools",
                string.Join(",", tools),
            };
            if (allowed.Count > 0) args.AddRange(["--allowedTools", .. allowed]);
            // 手元の設定・MCP・スキルを読ませない (Ashi の頭として決めた道具だけにする)
            args.AddRange(["--setting-sources", ""]);
            if (mcp && opts.Mcp is { } m)
            {
                var server = new JsonObject
                {
                    ["type"] = "stdio",
                    ["command"] = m.Command,
                    ["args"] = new JsonArray([.. m.Args.Select(a => (JsonNode?)JsonValue.Create(a))]),
                };
                args.AddRange(["--mcp-config", Json.Stringify(new JsonObject { ["mcpServers"] = new JsonObject { ["ashi"] = server } })]);
            }
            args.AddRange([
                "--strict-mcp-config",
                "--disable-slash-commands",
                "--no-session-persistence",
                // 1 回の道具の呼び出しが 1 ターン。調べ物は検索・読み込みを何度も往復するので多めに
                // (道具の往復の上限 + 3 にしていたら、最初の調べ物がターン切れで何も残らなかった。
                // 8 往復・29 ターンでも、写しや論文を当たる歩みが切れたので 12 往復・41 ターンにした、2026-09-25)
                "--max-turns",
                ((req.MaxToolRounds ?? 8) * 3 + 5).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ]);
            // プロンプトは長い (持ち主の材料で 60,000 字になる) ので標準入力から渡す
            var output = await Run(args, PromptWithHistory(req), ct);
            return Parse(output, req.Task);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// CLI に渡す環境変数 (これ以外は渡さない。秘密を足しても CLI に漏れないよう、消す一覧ではなく渡す一覧にする)。
    /// API キーは渡さない (あると CLI はサブスクのトークンでなくそちらを使う)。LC_ で始まるものも渡す
    /// </summary>
    internal static readonly string[] PassEnv =
    [
        "PATH", "HOME", "USER", "LOGNAME", "SHELL", "TMPDIR", "TZ", "LANG", "LANGUAGE", "TERM",
        "XDG_CONFIG_HOME", "XDG_CACHE_HOME", "XDG_DATA_HOME", "XDG_STATE_HOME",
        "CLAUDE_CODE_OAUTH_TOKEN", "CLAUDE_CONFIG_DIR",
        "HTTP_PROXY", "HTTPS_PROXY", "NO_PROXY", "http_proxy", "https_proxy", "no_proxy",
        "SSL_CERT_FILE", "SSL_CERT_DIR", "NODE_EXTRA_CA_CERTS",
        // Windows で動かすとき
        "SYSTEMROOT", "WINDIR", "COMSPEC", "PATHEXT", "USERPROFILE", "APPDATA", "LOCALAPPDATA", "TEMP", "TMP",
    ];

    internal static bool Passes(string key) =>
        key.StartsWith("LC_", StringComparison.Ordinal) || PassEnv.Contains(key, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    internal sealed record CliOutput(string Stdout, string Stderr, int? Code);

    private async Task<CliOutput> Run(List<string> args, string stdin, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(opts.Bin ?? "claude")
        {
            WorkingDirectory = opts.Home,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        // 渡す一覧にあるものだけを渡す (X_CLIENT_SECRET などの秘密も、API キーも渡らない)
        var from = opts.Env ?? psi.Environment.ToDictionary(kv => kv.Key, kv => kv.Value);
        psi.Environment.Clear();
        foreach (var (k, v) in from)
            if (v is not null && Passes(k)) psi.Environment[k] = v;

        Process child;
        try
        {
            // nosemgrep: csharp_injection_rule-CommandInjection -- シェルを通さない (UseShellExecute=false + ArgumentList)。実行ファイルは自分の設定
            child = Process.Start(psi) ?? throw new Win32Exception("起動できない");
        }
        catch (Win32Exception e)
        {
            throw new HeadAccessException(
                $"Claude Code の CLI を起動できない: {e.Message}",
                Usage.None(),
                new Blockage
                {
                    Key = "head:claude-code-missing",
                    Title = "Claude Code の CLI が無い",
                    Detail = e.Message,
                    Remedy = "イメージに claude が入っていない。Dockerfile の Claude Code を入れる段を確かめる。手元なら `curl -fsSL https://claude.ai/install.sh | bash`。",
                });
        }
        using (child)
        {
            Running[child] = 0;
            var killed = false;
            using var timer = new CancellationTokenSource(opts.TimeoutMs ?? 15 * 60_000);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(timer.Token, ct);
            using var reg = stop.Token.Register(() =>
            {
                killed = true;
                Terminate(child);
            });
            try
            {
                var stdout = child.StandardOutput.ReadToEndAsync(CancellationToken.None);
                var stderr = child.StandardError.ReadToEndAsync(CancellationToken.None);
                // CLI がプロンプトを読み切る前に終わると、書き込みが EPIPE になる。終わり方は終了コードと
                // stderr で分かるので、ここでは受け止めるだけにする
                try
                {
                    await child.StandardInput.WriteAsync(stdin);
                    child.StandardInput.Close();
                }
                catch (IOException) { }
                catch (ObjectDisposedException) { }
                await child.WaitForExitAsync(CancellationToken.None);
                var output = new CliOutput(await stdout, await stderr, killed ? null : child.ExitCode);
                ct.ThrowIfCancellationRequested();
                return output;
            }
            finally
            {
                Running.TryRemove(child, out _);
            }
        }
    }

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int SysKill(int pid, int sig);

    /// <summary>SIGTERM で止める (TS の child.kill("SIGTERM"))。Windows では Kill</summary>
    private static void Terminate(Process p)
    {
        try
        {
            if (p.HasExited) return;
            if (OperatingSystem.IsWindows()) p.Kill();
            else _ = SysKill(p.Id, 15);
        }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
    }

    private static ThinkResult<JsonNode> Parse(CliOutput output, string task)
    {
        JsonNode? parsed;
        try { parsed = JsonNode.Parse(output.Stdout); }
        catch (JsonException)
        {
            var code = output.Code?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null";
            throw new HeadException(
                $"Claude Code の出力が JSON ではない(終了コード {code}): {ClaudeHead.Slice(output.Stderr.Length > 0 ? output.Stderr : output.Stdout, 300)}",
                Usage.None());
        }
        var r = parsed as JsonObject ?? [];
        var u = r["usage"] as JsonObject;
        var cacheRead = BlockBuilder.Long(u?["cache_read_input_tokens"]);
        var cacheWrite = BlockBuilder.Long(u?["cache_creation_input_tokens"]);
        var usage = Usage.ForTask(task, new Usage
        {
            InputTokens = BlockBuilder.Long(u?["input_tokens"]) + cacheRead + cacheWrite,
            OutputTokens = BlockBuilder.Long(u?["output_tokens"]),
            // サブスクなのでドルでは数えない
            CostUsd = 0,
            CacheReadTokens = cacheRead,
            CacheWriteTokens = cacheWrite,
        });
        var result = BlockBuilder.Str(r["result"]);
        if (Truthy(r["is_error"]))
        {
            int? status = r["api_error_status"] is JsonValue sv && sv.GetValueKind() == JsonValueKind.Number ? (int)sv.GetValue<double>() : null;
            var b = SubscriptionBlockage(status, result ?? "");
            if (b is not null) throw new HeadAccessException(b.Title, usage, b);
            // result が空のことがある (ターンの上限など)。何で止まったかを必ず残す
            var turns = r["num_turns"] is JsonValue nv && nv.GetValueKind() == JsonValueKind.Number
                ? $"{Json.Stringify(nv)} ターン"
                : "";
            var why = string.Join("・", new[] { BlockBuilder.Str(r["subtype"]), BlockBuilder.Str(r["terminal_reason"]), turns }
                .Where(s => !string.IsNullOrEmpty(s)));
            throw new HeadException(
                $"Claude Code がつまずいた({(why.Length > 0 ? why : "理由なし")}): {ClaudeHead.Slice(!string.IsNullOrEmpty(result) ? result : output.Stderr, 300)}",
                usage);
        }
        if (r["structured_output"] is not { } structured)
            throw new HeadException($"答えが決めた形で返らなかった: {ClaudeHead.Slice(result ?? "", 200)}", usage);
        return new ThinkResult<JsonNode>(structured.DeepClone(), usage);
    }

    /// <summary>JS の真偽 (is_error が true / 0 でない数 / 空でない文字)</summary>
    private static bool Truthy(JsonNode? v) => v is JsonValue jv && jv.GetValueKind() switch
    {
        JsonValueKind.True => true,
        JsonValueKind.Number => jv.GetValue<double>() is not (0 or double.NaN),
        JsonValueKind.String => jv.GetValue<string>().Length > 0,
        _ => false,
    } || v is JsonObject or JsonArray;

    /// <summary>対話の履歴は CLI に渡す口が無いので、プロンプトの前に書き起こして付ける</summary>
    private static string PromptWithHistory(ThinkRequest req)
    {
        if (req.History is not { Count: > 0 } history) return req.Prompt;
        var lines = history.Select(t => $"{(t.Role == "user" ? "持ち主" : "あなた")}: {t.Text}");
        return $"ここまでの対話:\n\n{string.Join("\n\n", lines)}\n\n---\n\n{req.Prompt}";
    }

    [GeneratedRegex("not logged in|authenticate|oauth", RegexOptions.IgnoreCase)]
    private static partial Regex AuthPattern();

    [GeneratedRegex("usage limit|limit reached|rate limit", RegexOptions.IgnoreCase)]
    private static partial Regex LimitPattern();

    /// <summary>CLI のエラーのうち、人が手を打てば直るもの (subscriptionBlockage)</summary>
    public static Blockage? SubscriptionBlockage(int? status, string message)
    {
        if (status == 401 || AuthPattern().IsMatch(message))
        {
            return new Blockage
            {
                Key = "head:auth",
                Title = "Claude Code のサブスクのトークンが通らない",
                Detail = message,
                Remedy = "手元で `claude setup-token` を実行してトークン(`sk-ant-oat…`、1 年有効)を出し、Infisical の /ashi/ashi-secrets の `claude-code-oauth-token` を差し替える。",
            };
        }
        if (status == 429 || LimitPattern().IsMatch(message))
        {
            return new Blockage
            {
                Key = "head:subscription-limit",
                Title = "サブスクの使用量の上限に当たった",
                Detail = message,
                Remedy = "5 時間ごと・週ごとの上限で、手元の Claude Code と共有している。戻るまで Ashi は長く休む。減らすなら設定の画面で 1 日の歩数を下げる。",
            };
        }
        return null;
    }
}
