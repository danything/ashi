// E2E の下回り: 外から叩く試験を、Bun 版と .NET 版のどちらにも同じに流す。
//   ASHI_E2E_CMD=build/server bun test dotnet/e2e            (Bun 版。先に bun run build)
//   ASHI_E2E_CMD=/app/Ashi bun test dotnet/e2e               (.NET 版の実行ファイル)
// Anthropic の API と Entra は偽物のサーバー (startStub) で受ける。外へは出ない
import { mkdtempSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

export const SECRET = "e2e-secret-0123456789abcdef-0123456789";

export interface Recorded {
  method: string;
  path: string;
  body: string;
}

/** 偽の Entra (token) と偽の Anthropic。受けた要求は全部 calls に残す */
export function startStub(
  handle: (
    req: Request,
    url: URL,
  ) => Response | undefined | Promise<Response | undefined> = () => undefined,
) {
  const calls: Recorded[] = [];
  const server = Bun.serve({
    port: 0,
    hostname: "127.0.0.1",
    async fetch(req) {
      const url = new URL(req.url);
      const body = await req.text();
      calls.push({ method: req.method, path: url.pathname, body });
      const own = await handle(
        new Request(req.url, {
          method: req.method,
          headers: req.headers,
          body: body || undefined,
        }),
        url,
      );
      if (own) return own;
      return new Response("not found", { status: 404 });
    },
  });
  return {
    url: `http://127.0.0.1:${server.port}`,
    calls,
    stop: () => server.stop(true),
  };
}

/** 中身の無い (止めてある) 状態ディレクトリ。止めておけば起動しても頭を呼ばない */
export function pausedHome(): string {
  const home = mkdtempSync(join(tmpdir(), "ashi-e2e-"));
  writeFileSync(
    join(home, "walk.json"),
    `${JSON.stringify({ steps: 0, recentThemes: [], lastReflectStep: 0, lastProfileStep: 0, profiledMaterials: 0, crawlRequests: [], coreHash: "", paused: { at: "2026-01-01T00:00:00.000Z", by: "e2e" } }, null, "\t")}\n`,
  );
  return home;
}

async function freePort(): Promise<number> {
  const s = Bun.serve({ port: 0, fetch: () => new Response() });
  const p = s.port!;
  s.stop(true);
  return p;
}

/** アプリを起こして /health が返るまで待つ */
export async function startApp(env: Record<string, string>) {
  const cmd = (process.env.ASHI_E2E_CMD ?? "").split(" ").filter(Boolean);
  if (!cmd.length) throw new Error("ASHI_E2E_CMD が無い");
  const port = await freePort();
  const proc = Bun.spawn(cmd, {
    env: {
      PATH: process.env.PATH ?? "",
      TZ: "Asia/Tokyo",
      PORT: String(port),
      HOST: "127.0.0.1",
      SESSION_SECRET: SECRET,
      ...env,
    },
    stdout: "pipe",
    stderr: "pipe",
  });
  const url = `http://127.0.0.1:${port}`;
  for (let i = 0; i < 200; i++) {
    try {
      if ((await fetch(`${url}/health`)).ok)
        return { url, proc, stop: () => proc.kill() };
    } catch {
      // まだ待ち受けていない
    }
    await Bun.sleep(50);
  }
  proc.kill();
  throw new Error(`起動しない: ${await new Response(proc.stderr).text()}`);
}

const b64url = (b: Uint8Array | string) => Buffer.from(b).toString("base64url");

/** ログイン済みの Cookie (Bun 版と .NET 版で同じ形) */
export function sessionCookie(now = Date.now()): string {
  const data = b64url(
    JSON.stringify({
      sub: "e2e",
      name: "持ち主",
      email: null,
      exp: now + 3_600_000,
    }),
  );
  const sig = new Bun.CryptoHasher("sha256", SECRET)
    .update(data)
    .digest("base64url");
  return `ashi_session=${data}.${sig}`;
}

/** id_token (署名は見ないので中身だけ) */
export function idToken(claims: Record<string, unknown>): string {
  return `${b64url("{}")}.${b64url(JSON.stringify(claims))}.x`;
}
