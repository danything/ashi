import { describe, expect, test } from "bun:test";

import {
  assertPublicUrl,
  fetchUrlTool,
  htmlToText,
  isPrivateAddress,
  noteTools,
  safeGet,
  searchNotes,
} from "../src/lib/server/ashi/legs/tools.ts";
import { freshStore } from "./helpers.ts";

describe("isPrivateAddress", () => {
  test.each([
    ["127.0.0.1", true],
    ["10.43.0.1", true],
    ["192.168.1.1", true],
    ["172.20.0.1", true],
    ["169.254.169.254", true],
    ["100.64.0.1", true],
    ["::1", true],
    ["fd00::1", true],
    ["fe80::1", true],
    ["::ffff:127.0.0.1", true],
    ["::ffff:7f00:1", true],
    ["::ffff:a00:1", true],
    ["::ffff:808:808", false],
    ["::ffff:a9fe:a9fe", true],
    ["64:ff9b::7f00:1", true],
    ["64:ff9b::808:808", false],
    ["64:ff9b:1::1", true],
    ["2002:7f00:1::", true],
    ["2002:808:808::1", false],
    ["fec0::1", true],
    ["::7f00:1", true],
    ["8.8.8.8", false],
    ["2001:4860:4860::8888", false],
  ])("%s → %p", (ip, want) => {
    expect(isPrivateAddress(ip)).toBe(want);
  });
});

describe("assertPublicUrl", () => {
  const resolve = async (host: string) =>
    host === "inside.example" ? ["10.0.0.5"] : ["93.184.216.34"];
  test("http(s) の公開先だけ通す", async () => {
    expect(
      (await assertPublicUrl("https://example.com/a", resolve)).hostname,
    ).toBe("example.com");
    await expect(
      assertPublicUrl("file:///etc/passwd", resolve),
    ).rejects.toThrow();
    await expect(
      assertPublicUrl("http://inside.example/", resolve),
    ).rejects.toThrow("手元");
    await expect(
      assertPublicUrl("http://127.0.0.1:3000/", resolve),
    ).rejects.toThrow("手元");
    await expect(assertPublicUrl("http://[::1]/", resolve)).rejects.toThrow(
      "手元",
    );
    await expect(
      assertPublicUrl("https://u:p@example.com/", resolve),
    ).rejects.toThrow("認証");
  });
});

describe("fetch_url", () => {
  const resolve = async (host: string) =>
    host === "inside.example" ? ["10.0.0.5"] : ["93.184.216.34"];
  const cfg = { fetch: { maxBytes: 1000, timeoutMs: 1000 } };

  test("GET だけで読み、HTML を文字にする", async () => {
    const seen: RequestInit[] = [];
    const fake = (async (_u: URL, init: RequestInit) => {
      seen.push(init);
      return new Response(
        "<html><script>x()</script><p>こんにちは &amp; さようなら</p></html>",
        {
          headers: { "content-type": "text/html" },
        },
      );
    }) as unknown as typeof fetch;
    const out = await fetchUrlTool(cfg, { fetch: fake, resolve }).run({
      url: "https://example.com/",
    });
    expect(out).toContain("こんにちは & さようなら");
    expect(out).not.toContain("x()");
    expect(seen[0]?.method).toBe("GET");
  });

  test("手元への転送は追わない", async () => {
    const fake = (async () =>
      new Response(null, {
        status: 302,
        headers: { location: "http://inside.example/admin" },
      })) as unknown as typeof fetch;
    await expect(
      fetchUrlTool(cfg, { fetch: fake, resolve }).run({
        url: "https://example.com/",
      }),
    ).rejects.toThrow("手元");
  });
});

describe("safeGet", () => {
  const resolve = async () => ["93.184.216.34"];
  const cfg = { fetch: { maxBytes: 1000, timeoutMs: 1000 } };
  test("転送で別の先(scheme・host・port)へ移ったら、鍵(authorization)を外す。同じ先なら付けたまま", async () => {
    const seen: (string | undefined)[] = [];
    const fake = (async (u: URL, init: RequestInit) => {
      seen.push((init.headers as Record<string, string>).authorization);
      if (u.pathname === "/a")
        return new Response(null, {
          status: 302,
          headers: { location: "https://api.example.com/b" },
        });
      if (u.pathname === "/b")
        return new Response(null, {
          status: 302,
          headers: { location: "http://api.example.com/c" },
        });
      if (u.pathname === "/c")
        return new Response(null, {
          status: 302,
          headers: { location: "https://other.example/d" },
        });
      return new Response("ok", { headers: { "content-type": "text/plain" } });
    }) as unknown as typeof fetch;
    const r = await safeGet(
      "https://api.example.com/a",
      cfg,
      { fetch: fake, resolve },
      { authorization: "Bearer k" },
    );
    expect(r.body).toBe("ok");
    expect(seen).toEqual(["Bearer k", "Bearer k", undefined, undefined]);
  });
});

describe("htmlToText", () => {
  test("style と script を落とす", () => {
    expect(htmlToText("<style>a{}</style><div>本文</div>")).toBe("本文");
  });

  test("消したあとの継ぎ目にできるタグも残さない", () => {
    for (const input of [
      "<scr<script>ipt>alert(1)</script>",
      "<<script>script>alert(1)",
      "<scr<script>x</script>ipt>alert(1)</script>本文",
      "<<<b>b>b>本文",
    ])
      expect(htmlToText(input)).not.toMatch(/<[a-z/!]/i);
    expect(htmlToText("<scr<script>x</script>ipt>本文</script>")).toBe("");
  });

  test("閉じずに終わるタグや script も落とす", () => {
    expect(htmlToText("本文<script")).toBe("本文");
    expect(htmlToText("本文<script>alert(1)")).toBe("本文");
    expect(htmlToText("本文<div class=")).toBe("本文");
  });

  test("実体参照は本文の文字として戻す", () => {
    expect(htmlToText("<p>1 &lt; 2 &amp;amp; 3</p>")).toBe("1 < 2 &amp; 3");
  });
});

describe("noteTools", () => {
  test("ノートを探して読む。id の形が違えば読まない", async () => {
    const store = freshStore();
    store.addNote(
      {
        id: "abcdef12",
        title: "星の名前",
        theme: "天文",
        questionId: "q",
        summary: "ベテルギウス",
        createdAt: "",
      },
      "# 星の名前\n\nアラビア語由来が多い",
    );
    const [search, read] = noteTools(store);
    expect(await search?.run({ query: "アラビア" })).toContain("abcdef12");
    expect(await read?.run({ id: "abcdef12" })).toContain("アラビア語");
    expect(await read?.run({ id: "../walk" })).toContain("無い");
  });
});

describe("searchNotes", () => {
  test("語を並べても当たり、題と要約に多く当たるものが上に来る。古いノートにも届く", () => {
    const store = freshStore();
    const add = (
      id: string,
      title: string,
      summary: string,
      body: string,
      at: string,
    ) =>
      store.addNote(
        {
          id,
          title,
          theme: id === "aaaaaaa3" ? "天文" : "稼働表",
          questionId: "q",
          summary,
          createdAt: at,
        },
        body,
      );
    add(
      "aaaaaaa1",
      "稼働表と偽装請負",
      "稼働表は指揮命令の証拠になりうる",
      "告示37号",
      "2026-08-01T00:00:00Z",
    );
    add(
      "aaaaaaa2",
      "つながらない権利",
      "フランスの法制度",
      "稼働表には触れない",
      "2026-09-25T00:00:00Z",
    );
    add(
      "aaaaaaa3",
      "星の名前",
      "アラビア語由来",
      "天文",
      "2026-09-25T00:00:00Z",
    );
    const hits = searchNotes(store, "稼働表 偽装請負 裁判例").map((n) => n.id);
    expect(hits[0]).toBe("aaaaaaa1");
    expect(hits).toContain("aaaaaaa2");
    expect(hits).not.toContain("aaaaaaa3");
    expect(searchNotes(store, "  ")).toEqual([]);
  });
});
