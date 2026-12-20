import { spawn } from "node:child_process";
import { mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

import {
  type Blockage,
  type Head,
  HeadAccessError,
  HeadError,
  noUsage,
  taskUsage,
  type ThinkRequest,
  type ThinkResult,
  type Usage,
} from "./head.ts";

/**
 * サブスク(Pro / Max)で動く頭。公式の Claude Code の CLI を `claude -p` で 1 回ずつ呼ぶ。
 * Messages API はサブスクのトークンを受け付けないので、CLI を通す(Forgejo の AI レビューと同じ形)。
 *
 * 足の道具は MCP サーバー(src/mcp.ts)で渡す(fetch_url・find_papers・read_paper・archived_copy・search_notes)。
 * ノートの本文と、MCP が無いときの代わりは組み込みの道具:
 *   ノートを読む → Read。**状態ディレクトリの notes/ の中だけ**(ほかのパスは権限で拒まれる。2026-09-25 に確かめた)
 *   web を読む   → WebFetch、web を探す → WebSearch
 * 書き込み・Bash は渡さない。手元のネットワークを読ませない制限は CLI の中では掛けられないので、
 * クラスタでは NetworkPolicy(deploy/networkpolicy.yaml)で Pod の外向きを止める。
 *
 * 使った額はドルでは数えない(サブスクなので 0)。代わりに足が 1 日の歩数で止める(config の maxStepsPerDay)。
 */

export interface ClaudeCodeHeadOptions {
  model?: string;
  effort?: "low" | "medium" | "high" | "xhigh" | "max";
  /** 状態ディレクトリ。CLI をここで動かし、notes/ だけを読ませる */
  home: string;
  /** CLI の場所(既定は PATH の claude) */
  bin?: string;
  /**
   * 足の道具を出す MCP サーバー(src/mcp.ts)の起動の仕方。あれば web の読み込みは足の fetch_url と
   * 論文の道具を使い(プライベートアドレスを読まないガードが効く)、無ければ組み込みの WebFetch
   */
  mcp?: { command: string; args: string[] };
  /** 1 回の上限(ミリ秒)。調べ物で長くなるので長め */
  timeoutMs?: number;
  env?: Record<string, string | undefined>;
}

interface CliResult {
  is_error?: boolean;
  api_error_status?: number | null;
  result?: string;
  /** success / error_max_turns / error_during_execution など */
  subtype?: string;
  terminal_reason?: string;
  num_turns?: number;
  structured_output?: unknown;
  usage?: {
    input_tokens?: number;
    output_tokens?: number;
    cache_read_input_tokens?: number;
    cache_creation_input_tokens?: number;
  };
}

const TOOL_HINT = (mcp: boolean) => `
道具について: 過去のノートは notes/<id>.md にある(id は最近のノートの一覧の [ ] の中)。Read で読める。${
  mcp
    ? `\n最近のノートの一覧に出るのは 10 件だけ。古いノートは mcp__ashi__search_notes で語から探せる。歩き始める前に、同じことを前に調べていないか探し、あればその続きから歩く。`
    : ""
}
web は WebSearch で探し、${mcp ? "mcp__ashi__fetch_url で読む(PDF も読める)" : "WebFetch で読む"}。${
  mcp
    ? `
論文は mcp__ashi__find_papers(題・語・DOI)で探し、無料で読める版があれば mcp__ashi__read_paper で本文を読む。
出版社のページが 403 や有料で読めなくても、たいてい PMC やリポジトリに公開版がある。公開版が無い論文(非公開)は、要旨までで分かったことを書き、ノートに「未確認」と残す。blocked には書かない(持ち主にも開けられない)。
政府のサイト(go.jp)などがロボットを締め出して 403 のときは、mcp__ashi__archived_copy で Wayback Machine の写しを読む(写しの日付を確かめる)。blocked に書くのは、写しも無かったときだけ。`
    : ""
}
ファイルを書く道具やコマンドは無い。`;

/** 動いている CLI。止めるとき(サーバーの終了)にまとめて止める */
const running = new Set<ReturnType<typeof spawn>>();

export function stopAllClaudeCode(): void {
  for (const c of running) c.kill("SIGTERM");
}

/**
 * CLI に渡す環境変数(これ以外は渡さない。秘密を足しても CLI に漏れないよう、消す一覧ではなく渡す一覧にする)。
 * LC_ で始まるものも渡す
 */
const PASS_ENV = new Set([
  "PATH",
  "HOME",
  "USER",
  "LOGNAME",
  "SHELL",
  "TMPDIR",
  "TZ",
  "LANG",
  "LANGUAGE",
  "TERM",
  "XDG_CONFIG_HOME",
  "XDG_CACHE_HOME",
  "XDG_DATA_HOME",
  "XDG_STATE_HOME",
  "CLAUDE_CODE_OAUTH_TOKEN",
  "CLAUDE_CONFIG_DIR",
  "HTTP_PROXY",
  "HTTPS_PROXY",
  "NO_PROXY",
  "http_proxy",
  "https_proxy",
  "no_proxy",
  "SSL_CERT_FILE",
  "SSL_CERT_DIR",
  "NODE_EXTRA_CA_CERTS",
]);

export class ClaudeCodeHead implements Head {
  readonly name: string;
  private readonly opts: ClaudeCodeHeadOptions;

  constructor(opts: ClaudeCodeHeadOptions) {
    this.name = opts.model ?? "claude-opus-5-5";
    this.opts = opts;
  }

  async think<T>(req: ThinkRequest): Promise<ThinkResult<T>> {
    const tools: string[] = [];
    const allowed: string[] = [];
    const mcp = Boolean(req.tools?.length && this.opts.mcp);
    if (req.tools?.length) {
      tools.push("Read");
      allowed.push("Read(./notes/**)");
      if (mcp)
        allowed.push(
          "mcp__ashi__fetch_url",
          "mcp__ashi__find_papers",
          "mcp__ashi__read_paper",
          "mcp__ashi__archived_copy",
          "mcp__ashi__search_notes",
        );
      else {
        tools.push("WebFetch");
        allowed.push("WebFetch");
      }
    }
    if (req.allowWeb) {
      tools.push("WebSearch");
      allowed.push("WebSearch");
    }

    // system は長い(コア原則・持ち主の地図・自己記述)ので、引数ではなくファイルで渡す
    const dir = mkdtempSync(join(tmpdir(), "ashi-head-"));
    try {
      const sysFile = join(dir, "system.md");
      writeFileSync(
        sysFile,
        tools.length ? `${req.system}\n${TOOL_HINT(mcp)}` : req.system,
      );
      const args = [
        "-p",
        "--output-format",
        "json",
        "--json-schema",
        JSON.stringify(req.schema),
        "--system-prompt-file",
        sysFile,
        "--model",
        this.name,
        "--effort",
        this.opts.effort ?? "high",
        "--tools",
        tools.join(","),
        ...(allowed.length ? ["--allowedTools", ...allowed] : []),
        // 手元の設定・MCP・スキルを読ませない(Ashi の頭として決めた道具だけにする)
        "--setting-sources",
        "",
        ...(mcp && this.opts.mcp
          ? [
              "--mcp-config",
              JSON.stringify({
                mcpServers: { ashi: { type: "stdio", ...this.opts.mcp } },
              }),
            ]
          : []),
        "--strict-mcp-config",
        "--disable-slash-commands",
        "--no-session-persistence",
        // 1 回の道具の呼び出しが 1 ターン。調べ物は検索・読み込みを何度も往復するので多めに
        // (道具の往復の上限 + 3 にしていたら、最初の調べ物がターン切れで何も残らなかった。
        // 8 往復・29 ターンでも、写しや論文を当たる歩みが切れたので 12 往復・41 ターンにした、2026-09-25)
        "--max-turns",
        String((req.maxToolRounds ?? 8) * 3 + 5),
      ];
      // プロンプトは長い(持ち主の材料で 60,000 字になる)ので標準入力から渡す
      const out = await this.run(args, promptWithHistory(req));
      return this.parse<T>(out, req.task);
    } finally {
      rmSync(dir, { recursive: true, force: true });
    }
  }

  private run(
    args: string[],
    stdin: string,
  ): Promise<{ stdout: string; stderr: string; code: number | null }> {
    // 渡す一覧にあるものだけを渡す(X_CLIENT_SECRET などの秘密も、API キーも渡らない。API キーがあると
    // CLI はサブスクのトークンでなくそちらを使う)
    const env = Object.fromEntries(
      Object.entries(this.opts.env ?? process.env).filter(
        ([k, v]) => v !== undefined && (k.startsWith("LC_") || PASS_ENV.has(k)),
      ),
    );
    return new Promise((resolve, reject) => {
      const child = spawn(this.opts.bin ?? "claude", args, {
        cwd: this.opts.home,
        env,
      });
      let stdout = "";
      let stderr = "";
      child.stdout.on("data", (b) => {
        stdout += b;
      });
      child.stderr.on("data", (b) => {
        stderr += b;
      });
      const timer = setTimeout(
        () => child.kill("SIGTERM"),
        this.opts.timeoutMs ?? 15 * 60_000,
      );
      child.on("error", (e) => {
        clearTimeout(timer);
        reject(
          new HeadAccessError(
            `Claude Code の CLI を起動できない: ${e.message}`,
            noUsage(),
            {
              key: "head:claude-code-missing",
              title: "Claude Code の CLI が無い",
              detail: e.message,
              remedy:
                "イメージに claude が入っていない。Dockerfile の Claude Code を入れる段を確かめる。手元なら `curl -fsSL https://claude.ai/install.sh | bash`。",
            },
          ),
        );
      });
      running.add(child);
      child.on("close", (code) => {
        running.delete(child);
        clearTimeout(timer);
        resolve({ stdout, stderr, code });
      });
      // CLI がプロンプトを読み切る前に終わると、書き込みが EPIPE になる。終わり方は close の
      // 終了コードと stderr で分かるので、ここでは受け止めるだけにする(受け止めないとプロセスごと落ちる)
      child.stdin.on("error", () => {});
      child.stdin.end(stdin);
    });
  }

  private parse<T>(
    out: {
      stdout: string;
      stderr: string;
      code: number | null;
    },
    task: string,
  ): ThinkResult<T> {
    let r: CliResult;
    try {
      r = JSON.parse(out.stdout) as CliResult;
    } catch {
      throw new HeadError(
        `Claude Code の出力が JSON ではない(終了コード ${out.code}): ${(out.stderr || out.stdout).slice(0, 300)}`,
        noUsage(),
      );
    }
    const usage: Usage = taskUsage(task, {
      inputTokens:
        (r.usage?.input_tokens ?? 0) +
        (r.usage?.cache_read_input_tokens ?? 0) +
        (r.usage?.cache_creation_input_tokens ?? 0),
      outputTokens: r.usage?.output_tokens ?? 0,
      // サブスクなのでドルでは数えない
      costUsd: 0,
      cacheReadTokens: r.usage?.cache_read_input_tokens ?? 0,
      cacheWriteTokens: r.usage?.cache_creation_input_tokens ?? 0,
    });
    if (r.is_error) {
      const b = subscriptionBlockage(
        r.api_error_status ?? null,
        r.result ?? "",
      );
      if (b) throw new HeadAccessError(b.title, usage, b);
      // result が空のことがある(ターンの上限など)。何で止まったかを必ず残す
      const why = [
        r.subtype,
        r.terminal_reason,
        r.num_turns !== undefined ? `${r.num_turns} ターン` : "",
      ]
        .filter(Boolean)
        .join("・");
      throw new HeadError(
        `Claude Code がつまずいた(${why || "理由なし"}): ${(r.result || out.stderr).slice(0, 300)}`,
        usage,
      );
    }
    if (r.structured_output === undefined || r.structured_output === null) {
      throw new HeadError(
        `答えが決めた形で返らなかった: ${(r.result ?? "").slice(0, 200)}`,
        usage,
      );
    }
    return { output: r.structured_output as T, usage };
  }
}

/** 対話の履歴は CLI に渡す口が無いので、プロンプトの前に書き起こして付ける */
function promptWithHistory(req: ThinkRequest): string {
  if (!req.history?.length) return req.prompt;
  const lines = req.history.map(
    (t) => `${t.role === "user" ? "持ち主" : "あなた"}: ${t.text}`,
  );
  return `ここまでの対話:\n\n${lines.join("\n\n")}\n\n---\n\n${req.prompt}`;
}

/** CLI のエラーのうち、人が手を打てば直るもの */
export function subscriptionBlockage(
  status: number | null,
  message: string,
): Blockage | undefined {
  if (status === 401 || /not logged in|authenticate|oauth/i.test(message)) {
    return {
      key: "head:auth",
      title: "Claude Code のサブスクのトークンが通らない",
      detail: message,
      remedy:
        "手元で `claude setup-token` を実行してトークン(`sk-ant-oat…`、1 年有効)を出し、Infisical の /ashi/ashi-secrets の `claude-code-oauth-token` を差し替える。",
    };
  }
  if (status === 429 || /usage limit|limit reached|rate limit/i.test(message)) {
    return {
      key: "head:subscription-limit",
      title: "サブスクの使用量の上限に当たった",
      detail: message,
      remedy:
        "5 時間ごと・週ごとの上限で、手元の Claude Code と共有している。戻るまで Ashi は長く休む。減らすなら設定の画面で 1 日の歩数を下げる。",
    };
  }
  return undefined;
}
