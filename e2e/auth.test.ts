import { afterAll, beforeAll, describe, expect, test } from "bun:test";

import {
  idToken,
  pausedHome,
  sessionCookie,
  startApp,
  startStub,
} from "./helpers.ts";

// ASHI_E2E_CMD が無い `bun test` では飛ばす (Dockerfile の e2e の段が渡す)
describe.skipIf(!process.env.ASHI_E2E_CMD)("E2E", () => {
  let stub: ReturnType<typeof startStub>;
  let app: Awaited<ReturnType<typeof startApp>>;
  let nonce = "";

  beforeAll(async () => {
    stub = startStub((req, url) => {
      if (url.pathname === "/entra/token") {
        return Response.json({
          id_token: idToken({
            aud: "client-1",
            tid: "tenant-1",
            nonce,
            exp: Date.now() / 1000 + 600,
            oid: "user-1",
            name: "持ち主",
            preferred_username: "owner@example.com",
            roles: ["admin"],
          }),
        });
      }
    });
    app = await startApp({
      ASHI_HOME: pausedHome(),
      ENTRA_TENANT_ID: "tenant-1",
      ENTRA_CLIENT_ID: "client-1",
      ENTRA_CLIENT_SECRET: "s",
      ENTRA_BASE: `${stub.url}/entra`,
    });
  }, 30_000);

  afterAll(() => {
    app?.stop();
    stub?.stop();
  });

  const get = (path: string, init: RequestInit = {}) =>
    fetch(`${app.url}${path}`, { redirect: "manual", ...init });

  describe("ログインの門", () => {
    test("health はログイン無しで ok", async () => {
      const r = await get("/health");
      expect(r.status).toBe(200);
      expect(await r.text()).toBe("ok");
    });

    test("画面はそのまま Entra への入口へ回す (戻り先を付けて)", async () => {
      const r = await get("/notes?q=1", { headers: { accept: "text/html" } });
      expect(r.status).toBe(302);
      expect(r.headers.get("location")).toBe("/auth/login?to=%2Fnotes%3Fq%3D1");
    });

    test("署名の合う Cookie なら通す (no-store を付けて)", async () => {
      const r = await get("/no-such-page", {
        headers: { cookie: sessionCookie(), accept: "text/html" },
      });
      expect(r.status).toBe(404);
      expect(r.headers.get("cache-control")).toBe("private, no-store");
    });

    test("期限切れの Cookie は通さない", async () => {
      const r = await get("/x", {
        headers: { cookie: sessionCookie(Date.now() - 2 * 3_600_000) },
      });
      expect(r.status).toBe(401);
    });

    test("HTML でない要求は 401", async () => {
      const r = await get("/api/chat");
      expect(r.status).toBe(401);
      expect(await r.text()).toBe("login required");
      const j = await get("/api/chat", {
        method: "POST",
        headers: { "content-type": "application/json" },
        body: "{}",
      });
      expect(j.status).toBe(401);
    });
  });

  describe("よそのサイトからのフォーム", () => {
    const host = () => new URL(app.url).host;
    const post = (h: Record<string, string>, body?: string, cookie = true) =>
      get("/settings?/save", {
        method: "POST",
        headers: { ...h, ...(cookie ? { cookie: sessionCookie() } : {}) },
        body,
      });

    test("Origin が無い・違うフォームは 403 (ログインより先)", async () => {
      for (const [h, body] of [
        [{}, undefined],
        [{ "content-type": "application/x-www-form-urlencoded" }, "a=1"],
        [
          {
            "content-type": "application/x-www-form-urlencoded",
            origin: `http://${host()}`,
          },
          "a=1",
        ],
        [
          {
            "content-type": "multipart/form-data; boundary=x",
            origin: "https://evil.example",
          },
          "--x--",
        ],
        [{ "content-type": "text/plain", origin: "https://evil.example" }, "x"],
      ] as [Record<string, string>, string | undefined][]) {
        const r = await post(h, body);
        expect(r.status).toBe(403);
        expect(await r.text()).toContain(
          "Cross-site POST form submissions are forbidden",
        );
        expect((await post(h, body, false)).status).toBe(403);
      }
    });

    test("PUT・DELETE も同じに断り、JSON を求められたら JSON で返す", async () => {
      for (const method of ["PUT", "DELETE", "PATCH"]) {
        const r = await get("/settings", {
          method,
          headers: {
            "content-type": "text/plain",
            origin: "https://evil.example",
          },
          body: "x",
        });
        expect(r.status).toBe(403);
        expect(await r.text()).toBe(
          `Cross-site ${method} form submissions are forbidden`,
        );
      }
      const j = await get("/settings", {
        method: "POST",
        headers: { accept: "application/json", "content-type": "text/plain" },
        body: "x",
      });
      expect(j.status).toBe(403);
      expect(await j.json()).toEqual({
        message: "Cross-site POST form submissions are forbidden",
      });
    });

    test("同じ Origin のフォームと JSON は通す (ログインの門へ)", async () => {
      expect(
        (
          await post(
            {
              "content-type": "application/x-www-form-urlencoded",
              origin: `https://${host()}`,
            },
            "a=1",
            false,
          )
        ).status,
      ).toBe(401);
      expect(
        (
          await post(
            {
              "content-type": "application/json",
              origin: "https://evil.example",
            },
            "{}",
            false,
          )
        ).status,
      ).toBe(401);
    });
  });

  describe("Entra のログイン", () => {
    test("authorize へ回し、戻りで Cookie を出して戻り先へ", async () => {
      const r = await get("/auth/login?to=/notes");
      expect(r.status).toBe(303);
      const loc = new URL(r.headers.get("location")!);
      expect(`${loc.origin}${loc.pathname}`).toBe(
        `${stub.url}/entra/authorize`,
      );
      const q = loc.searchParams;
      expect(q.get("client_id")).toBe("client-1");
      expect(q.get("response_type")).toBe("code");
      expect(q.get("redirect_uri")).toBe(
        `https://${new URL(app.url).host}/auth/callback`,
      );
      expect(q.get("scope")).toBe("openid profile email");
      expect(q.get("code_challenge_method")).toBe("S256");
      nonce = q.get("nonce")!;
      const login = r.headers.get("set-cookie")!;
      expect(login).toContain(`ashi_login_${q.get("state")}=`);
      expect(login.toLowerCase()).toContain("path=/auth");
      expect(login.toLowerCase()).toContain("httponly");

      const back = await get(`/auth/callback?code=c&state=${q.get("state")}`, {
        headers: { cookie: login.split(";")[0] ?? "" },
      });
      expect(back.status).toBe(303);
      expect(back.headers.get("location")).toBe("/notes");
      const cookies = back.headers.getSetCookie().join("\n");
      // 済んだログインの途中の Cookie は消す
      expect(cookies).toContain(`ashi_login_${q.get("state")}=;`);
      expect(cookies).toContain("ashi_session=");
      const token = stub.calls.find((c) => c.path === "/entra/token")!;
      const form = new URLSearchParams(token.body);
      expect(form.get("grant_type")).toBe("authorization_code");
      expect(form.get("code")).toBe("c");
      expect(form.get("code_verifier")?.length).toBeGreaterThan(40);

      const session = cookies.match(/ashi_session=[^;]+/)![0];
      const ok = await get("/no-such-page", {
        headers: { cookie: session, accept: "text/html" },
      });
      expect(ok.status).toBe(404);
    });

    test("ログイン途中の Cookie があっても state が違えば 400", async () => {
      const r = await get("/auth/login?to=/notes");
      const login = r.headers.get("set-cookie")?.split(";")[0] ?? "";
      const back = await get("/auth/callback?code=c&state=zzz", {
        headers: { cookie: login },
      });
      expect(back.status).toBe(400);
      expect(back.headers.getSetCookie().join("\n")).not.toContain(
        "ashi_session=",
      );
    });

    test("複数のタブで同時に始めても、どれも自分の戻り先へ入れる", async () => {
      const tabs = [];
      for (const to of ["/notes", "/map"]) {
        const r = await get(`/auth/login?to=${to}`);
        const q = new URL(r.headers.get("location")!).searchParams;
        tabs.push({
          to,
          state: q.get("state"),
          nonce: q.get("nonce")!,
          cookie: r.headers.get("set-cookie")!.split(";")[0],
        });
      }
      const cookie = tabs.map((t) => t.cookie).join("; ");
      for (const t of tabs) {
        nonce = t.nonce;
        const back = await get(`/auth/callback?code=c&state=${t.state}`, {
          headers: { cookie },
        });
        expect(back.status).toBe(303);
        expect(back.headers.get("location")).toBe(t.to);
      }
    });

    test("外の URL へは戻さない", async () => {
      for (const to of ["https://evil.example/", "//evil.example/"]) {
        const r = await get(`/auth/login?to=${encodeURIComponent(to)}`);
        const q = new URL(r.headers.get("location")!).searchParams;
        nonce = q.get("nonce")!;
        const back = await get(
          `/auth/callback?code=c&state=${q.get("state")}`,
          { headers: { cookie: r.headers.get("set-cookie")!.split(";")[0]! } },
        );
        expect(back.status).toBe(303);
        expect(back.headers.get("location")).toBe("/");
      }
    });

    test("裏の読み込みと先読みではログインを始めない", async () => {
      for (const headers of [
        { "sec-fetch-mode": "cors" },
        { "sec-fetch-mode": "navigate", "sec-purpose": "prefetch;prerender" },
      ] as Record<string, string>[]) {
        const r = await get("/auth/login?to=/notes", { headers });
        expect(r.status).toBe(401);
        expect(r.headers.getSetCookie()).toEqual([]);
      }
      const open = await get("/auth/login", {
        headers: { "sec-fetch-mode": "navigate" },
      });
      expect(open.status).toBe(303);
    });

    test("断られたらエラーの画面で止まる (自動で入り直さない)", async () => {
      const r = await get(
        "/auth/callback?error=access_denied&error_description=no&state=zzz",
        { headers: { accept: "text/html" } },
      );
      expect(r.status).toBe(400);
      expect(r.headers.get("location")).toBeNull();
      const body = await r.text();
      expect(body).toContain("認可が中断されました");
      expect(body).toContain('href="/login"');
      expect(body).not.toContain("http-equiv");
    });

    test("ログアウトの後はログインの画面で止まる", async () => {
      const r = await get("/logout", {
        method: "POST",
        headers: {
          cookie: sessionCookie(),
          origin: `https://${new URL(app.url).host}`,
          "content-type": "application/x-www-form-urlencoded",
        },
      });
      expect(r.status).toBe(303);
      expect(r.headers.get("location")).toBe("/login");
      const login = await get("/login", { headers: { accept: "text/html" } });
      expect(login.status).toBe(200);
      expect(await login.text()).toContain("Microsoft でログイン");
    });

    test("state が合わなければ 400", async () => {
      const r = await get("/auth/callback?code=c&state=zzz");
      expect(r.status).toBe(400);
    });
  });
});
