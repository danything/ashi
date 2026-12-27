// 画面の E2E: ログイン済みの Cookie で各画面が 200 と主な中身を返し、フォームの保存が状態ファイルと画面に出るか。
// Bun 版は成功したフォームに 200 (その場で描く)、.NET 版は 303 (描き直しは GET) を返すので、どちらも通す。
import { afterAll, beforeAll, describe, expect, test } from "bun:test";
import { mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";

import { pausedHome, sessionCookie, startApp } from "./helpers.ts";

const NOTE = "0a0b0c0d";
const PROPOSAL = "1a1b1c1d";
const PARKED = "2a2b2c2d";
const DAY = "2026-12-01";

/** 中身のある状態ディレクトリ。開いた問いは置かない (点数を付ける足が要る) */
function seededHome(): string {
  const home = pausedHome();
  const at = "2026-12-01T03:04:05.000Z";
  const q = (id: string, text: string, status: string) => ({
    id,
    text,
    theme: "試し",
    track: "self",
    interest: 0.5,
    importance: 0.5,
    feasibility: 0.5,
    status,
    visits: 1,
    createdAt: at,
  });
  writeFileSync(
    join(home, "questions.json"),
    JSON.stringify([
      q("3a3b3c3d", "答えた問いのE2E", "answered"),
      { ...q(PARKED, "棚の問いのE2E", "parked"), misses: 3 },
    ]),
  );
  writeFileSync(
    join(home, "notes.json"),
    JSON.stringify([
      {
        id: NOTE,
        questionId: "3a3b3c3d",
        title: "ノートの題E2E",
        summary: "要約E2E",
        theme: "試し",
        createdAt: at,
      },
    ]),
  );
  mkdirSync(join(home, "notes"), { recursive: true });
  writeFileSync(join(home, "notes", `${NOTE}.md`), "本文の**太字E2E**\n");
  mkdirSync(join(home, "diary"), { recursive: true });
  writeFileSync(join(home, "diary", `${DAY}.md`), "日記の本文E2E\n");
  writeFileSync(join(home, "core.md"), "# コア原則E2E\n");
  writeFileSync(join(home, "self.md"), "# 自己記述E2E\n");
  writeFileSync(
    join(home, "proposals.json"),
    JSON.stringify([
      {
        id: PROPOSAL,
        title: "改善案の題E2E",
        why: "困ったことE2E",
        idea: "案E2E",
        status: "open",
        count: 2,
        createdAt: at,
        lastAt: at,
      },
    ]),
  );
  writeFileSync(
    join(home, "blockers.json"),
    JSON.stringify({
      "fetch:example": {
        key: "fetch:example",
        title: "弾かれた題E2E",
        remedy: "権限を足す",
        source: "fetch",
        firstAt: at,
        lastAt: at,
        count: 1,
      },
    }),
  );
  return home;
}

describe.skipIf(!process.env.ASHI_E2E_CMD)("画面", () => {
  let app: Awaited<ReturnType<typeof startApp>>;
  let home = "";

  beforeAll(async () => {
    home = seededHome();
    app = await startApp({
      ASHI_HOME: home,
      ENTRA_TENANT_ID: "tenant-1",
      ENTRA_CLIENT_ID: "client-1",
      ENTRA_CLIENT_SECRET: "s",
      ENTRA_BASE: "http://127.0.0.1:9/entra",
    });
  }, 30_000);

  afterAll(() => app?.stop());

  const get = (path: string, cookie = true) =>
    fetch(`${app.url}${path}`, {
      redirect: "manual",
      headers: {
        accept: "text/html",
        ...(cookie ? { cookie: sessionCookie() } : {}),
      },
    });

  /** 画面を開いて HTML を返す (200 を確かめる) */
  const html = async (path: string) => {
    const r = await get(path);
    const body = await r.text();
    expect(r.status, `${path}: ${body.slice(0, 300)}`).toBe(200);
    return body;
  };

  /** フォームを送る (ブラウザと同じ urlencoded と Origin) */
  const post = (path: string, fields: Record<string, string | string[]>) => {
    const body = new URLSearchParams();
    for (const [k, v] of Object.entries(fields))
      for (const x of Array.isArray(v) ? v : [v]) body.append(k, x);
    return fetch(`${app.url}${path}`, {
      method: "POST",
      redirect: "manual",
      headers: {
        accept: "text/html",
        "content-type": "application/x-www-form-urlencoded",
        origin: `https://${new URL(app.url).host}`,
        cookie: sessionCookie(),
      },
      body,
    });
  };

  /** 成功したフォーム: Bun 版は 200、.NET 版は元の画面への 303 */
  const ok = async (r: Response, back: string) => {
    if (r.status === 303) expect(r.headers.get("location")).toBe(back);
    else expect(r.status, (await r.text()).slice(0, 300)).toBe(200);
  };

  const state = (name: string) =>
    JSON.parse(readFileSync(join(home, name), "utf8"));

  test("圧縮して返す。よそのサイトから始まった要求には圧縮しない", async () => {
    const encoding = async (site: string) =>
      (
        await fetch(`${app.url}/notes`, {
          decompress: false,
          headers: {
            accept: "text/html",
            "accept-encoding": "gzip",
            "sec-fetch-site": site,
            cookie: sessionCookie(),
          },
        })
      ).headers.get("content-encoding");
    expect(await encoding("same-origin")).toBe("gzip");
    expect(await encoding("cross-site")).toBeNull();
    expect(await encoding("same-site")).toBeNull();
  });

  test("画面の入れ替えで済まないときは、ブラウザで開き直させる", async () => {
    const version = (await html("/notes")).match(/"HX-Version":"(\w+)"/)?.[1];
    expect(version).toBeTruthy();
    const swap = (v: string, cookie: boolean, method = "GET") =>
      fetch(`${app.url}/notes?q=E2E`, {
        method,
        redirect: "manual",
        headers: {
          accept: "text/html",
          "hx-request": "true",
          "hx-version": v,
          ...(method === "POST"
            ? { origin: `https://${new URL(app.url).host}` }
            : {}),
          ...(cookie ? { cookie: sessionCookie() } : {}),
        },
      });
    const same = await swap(version ?? "", true);
    expect(same.headers.get("hx-redirect")).toBeNull();
    expect(await same.text()).toContain("ノートの題E2E");
    // 開いたままの画面の JS が古い・ログインが切れた
    for (const r of [
      await swap("old", true),
      await swap(version ?? "", false),
    ]) {
      expect(r.status).toBe(200);
      expect(r.headers.get("set-cookie")).toBeNull();
      expect(r.headers.get("cache-control")).toContain("no-store");
      expect(r.headers.get("hx-redirect")).toBe(
        `https://${new URL(app.url).host}/notes?q=E2E`,
      );
    }
    const post = await swap(version ?? "", false, "POST");
    expect(post.headers.get("hx-refresh")).toBe("true");
  });

  describe("開く", () => {
    test("ログインの画面 (Cookie 無し)", async () => {
      const r = await get("/login", false);
      expect(r.status).toBe(200);
      const body = await r.text();
      expect(body).toContain("AIに、足を。");
      expect(body).toContain("Microsoft でログイン");
    });

    test("ログイン済みでログインを開くと戻り先へ", async () => {
      const r = await get("/login?to=/notes");
      expect(r.status).toBe(303);
      expect(r.headers.get("location")).toBe("/notes");
    });

    test("いま", async () => {
      const body = await html("/");
      expect(body).toContain("今日の歩数");
      expect(body).toContain("止めている");
      expect(body).toContain("最近のノート");
      expect(body).toContain("ノートの題E2E");
      // 枠: 画面のリンクと、弾かれていることの通知
      expect(body).toContain('href="/settings"');
      expect(body).toContain("弾かれていることが 1 件あります");
    });

    test("話す", async () => {
      const body = await html("/chat");
      expect(body).toContain("最近何を覚えた?(Ctrl + Enter で送る)");
    });

    test("ノートと日記", async () => {
      const body = await html("/notes");
      expect(body).toContain("ノートの題E2E");
      expect(body).toContain("要約E2E");
      expect(body).toContain("日記の本文E2E");
      expect(await html("/notes?q=見つからない語")).toContain("見つからない。");
    });

    test("ノート 1 本", async () => {
      const body = await html(`/notes/${NOTE}`);
      expect(body).toContain("<title>ノートの題E2E | Ashi</title>");
      expect(body).toContain("<strong>太字E2E</strong>");
      expect((await get("/notes/ffffffff")).status).toBe(404);
    });

    test("日記の道はノートへ", async () => {
      const r = await get("/diary");
      expect(r.status).toBe(303);
      expect(r.headers.get("location")).toBe("/notes");
      const d = await get(`/diary/${DAY}`);
      expect(d.status).toBe(303);
      expect(d.headers.get("location")).toBe(`/notes?day=${DAY}`);
    });

    test("問い", async () => {
      const body = await html("/questions");
      expect(body).toContain("未測定の棚");
      expect(body).toContain("棚の問いのE2E");
      expect(body).toContain("答えた問いのE2E");
    });

    test("つながり", async () => {
      expect(await html("/map")).toContain("育ち方を再生");
    });

    test("頭の中", async () => {
      const body = await html("/context");
      expect(body).toContain("学びをリセット");
      expect(body).toContain("持ち主の地図");
    });

    test("直すこと", async () => {
      const body = await html("/proposals");
      expect(body).toContain("改善案の題E2E");
      expect(body).toContain("困ったことE2E");
      expect(body).toContain("弾かれた題E2E");
      expect(body).toContain("github.com/danything/ashi/issues/new?");
    });

    test("設定", async () => {
      const body = await html("/settings");
      expect(body).toContain("保存する");
      expect(body).toContain("ANTHROPIC_API_KEY");
    });

    test("X", async () => {
      expect(await html("/x")).toContain("前の用途の投稿を消す");
    });

    test("無い道は 404 のエラー画面", async () => {
      const r = await get("/nope");
      expect(r.status).toBe(404);
      expect(await r.text()).toContain("Not Found");
    });

    test("CSS と JS はログイン無しで読める", async () => {
      const body = await (await get("/login", false)).text();
      for (const m of body.matchAll(
        /(?:href|src)="(\/[^"]+\.(?:css|js)[^"]*)"/g,
      )) {
        const r = await get(m[1]!.replaceAll("&amp;", "&"), false);
        expect(r.status, m[1]).toBe(200);
      }
      expect((await get("/favicon.svg", false)).status).toBe(200);
      expect((await get("/x/icon.png", false)).status).toBe(200);
    });
  });

  describe("保存", () => {
    test("止める・再開する", async () => {
      await ok(await post("/?/resume", {}), "/");
      expect(state("walk.json").paused ?? null).toBeNull();
      await ok(await post("/?/pause", {}), "/");
      expect(state("walk.json").paused).toBeTruthy();
      expect(await html("/")).toContain("Ashi を止めています");
    });

    test("設定の欄", async () => {
      await ok(
        await post("/settings?/save", {
          maxStepsPerDay: "7",
          "stranger.enabled:shown": "1",
          "x.enabled:shown": "1",
        }),
        "/settings",
      );
      expect(state("ashi.json").maxStepsPerDay).toBe(7);
      expect(await html("/settings")).toContain(
        'name="maxStepsPerDay" min="1" max="1000" value="7"',
      );
    });

    test("設定の JSON が読めなければ 400", async () => {
      const r = await post("/settings?/saveJson", { json: "{" });
      expect(r.status).toBe(400);
      expect(await r.text()).toContain("JSON として読めない");
    });

    test("改善案を直した・戻す", async () => {
      await ok(await post("/proposals?/done", { id: PROPOSAL }), "/proposals");
      expect(state("proposals.json")[0].status).toBe("done");
      expect(await html("/proposals")).toContain(
        "いま開いている改善案は無い。",
      );
      await ok(
        await post("/proposals?/reopen", { id: PROPOSAL }),
        "/proposals",
      );
      expect(state("proposals.json")[0].status).toBe("open");
    });

    test("issue にした (github の URL だけ残す)", async () => {
      await ok(
        await post("/proposals?/filed", {
          id: PROPOSAL,
          issueUrl: "https://github.com/danything/ashi/issues/1",
        }),
        "/proposals",
      );
      expect(state("proposals.json")[0]).toMatchObject({
        status: "filed",
        issueUrl: "https://github.com/danything/ashi/issues/1",
      });
    });

    test("弾かれたことを片づける", async () => {
      await ok(
        await post("/blocked?/resolve", { key: "fetch:example" }),
        "/proposals",
      );
      expect(state("blockers.json")["fetch:example"].resolvedAt).toBeTruthy();
      expect(await html("/")).not.toContain("弾かれていることが");
    });

    test("持ち主の書いたものを渡す・外す", async () => {
      await ok(
        await post("/owner?/paste", { title: "渡した題E2E", body: "本文" }),
        "/context",
      );
      const [s] = state("sources.json");
      expect(s.title).toBe("渡した題E2E");
      expect(await html("/context")).toContain("渡した題E2E");
      await ok(await post("/owner?/remove", { id: s.id }), "/context");
      expect(state("sources.json")).toEqual([]);
    });

    test("本文が空なら渡さない", async () => {
      const r = await post("/owner?/paste", { title: "x", body: " " });
      // Bun 版は /owner の load の redirect が先に効いて 303 (文言は落ちる)。.NET 版は頭の中の画面を 400 で描く
      if (r.status === 303) expect(r.headers.get("location")).toBe("/context");
      else {
        expect(r.status).toBe(400);
        expect(await r.text()).toContain("本文が空です");
      }
      expect(state("sources.json")).toEqual([]);
    });

    test("渡すのに失敗した画面から、続けて頭の中のフォームを送れる", async () => {
      const r = await post("/owner?/paste", { title: "x", body: " " });
      // .NET 版は URL が /owner?/paste のまま頭の中の画面を描く。Bun 版は /context へ送られる
      const page =
        r.status === 303 ? `${app.url}/context` : `${app.url}/owner?/paste`;
      const body = r.status === 303 ? await html("/context") : await r.text();
      const action = body.match(/action="([^"]*\?\/reset)"/)?.[1];
      expect(action).toBeTruthy();
      const to = new URL(action!.replaceAll("&amp;", "&"), page);
      const sent = await post(to.pathname + to.search, { confirm: "はい" });
      expect(sent.status).toBe(400);
      expect(await sent.text()).toContain(
        "確かめの欄に「リセット」と入れてください",
      );
    });

    test("本文が上限 (既定 512K) を超えたら 413", async () => {
      const big = "あ".repeat(300_000);
      expect(
        (await post("/owner?/paste", { title: "大", body: big })).status,
      ).toBe(413);
      const chat = await fetch(`${app.url}/api/chat`, {
        method: "POST",
        headers: {
          "content-type": "application/json",
          origin: `https://${new URL(app.url).host}`,
          cookie: sessionCookie(),
        },
        body: JSON.stringify({ message: big }),
      });
      expect(chat.status).toBe(413);
      expect(state("sources.json")).toEqual([]);
    });

    test("リセットは確かめの語が要る", async () => {
      const r = await post("/context?/reset", { confirm: "はい" });
      expect(r.status).toBe(400);
      expect(await r.text()).toContain(
        "確かめの欄に「リセット」と入れてください",
      );
    });

    test("棚の問いを戻す", async () => {
      await ok(await post("/questions?/reopen", { id: PARKED }), "/questions");
      const q = state("questions.json").find(
        (x: { id: string }) => x.id === PARKED,
      );
      expect(q).toMatchObject({ status: "open", misses: 0 });
    });
  });
});
