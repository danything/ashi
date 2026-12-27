// 話す (前は chat/+page.svelte)。前回までの対話はサーバーが描き、ここでは送った発言と返事を積む。
// 返事は /api/chat が Markdown を HTML にして返す (中身はサーバーで生の HTML を字にしてある)

import { esc, when } from "./format.ts";
import { forget } from "./page.ts";

interface Turn {
  role: "user" | "assistant";
  text: string;
}

interface Unsaid {
  count: number;
  oldest?: string;
}

/** 返事を待つ間に画面を移って戻ったとき、読み直す間隔 */
const POLL_MS = 4000;

export function startChat(root: HTMLElement): void {
  const log = root.querySelector<HTMLElement>("[data-log]");
  const form = root.querySelector<HTMLFormElement>("[data-composer]");
  const input = form?.querySelector("textarea");
  const button = form?.querySelector<HTMLButtonElement>("button[type=submit]");
  const problem = form?.querySelector<HTMLElement>("[data-problem]");
  const unsaidEl = form?.querySelector<HTMLElement>("[data-unsaid]");
  const ashiTemplate = root.querySelector<HTMLTemplateElement>(
    "template[data-ashi]",
  );
  const thinkingTemplate = root.querySelector<HTMLTemplateElement>(
    "template[data-thinking]",
  );
  if (
    !log ||
    !form ||
    !input ||
    !button ||
    !problem ||
    !unsaidEl ||
    !ashiTemplate ||
    !thinkingTemplate
  )
    return;

  // 前回までの対話も文脈として頭に渡す。開いたときの分だけでよい (以後は画面の中で積む)
  let history = readHistory(root);
  let busy = false;
  let waiting = root.hasAttribute("data-pending");

  const sync = () => {
    input.disabled = busy;
    button.disabled = busy || waiting || !input.value.trim();
  };
  input.addEventListener("input", sync);
  input.addEventListener("keydown", (e) => {
    if (e.key === "Enter" && (e.ctrlKey || e.metaKey)) form.requestSubmit();
  });
  sync();

  /**
   * ページの一番下まで送る。入力欄は下に貼り付いているので、最後の発言の位置に合わせると入力欄に
   * 隠れる。ページの端まで送れば、入力欄は流れの中の元の位置 (発言の下) に戻り、何も隠れない
   */
  const toEnd = (behavior: ScrollBehavior = "smooth") => {
    // 返事を待つ間に、ほかの画面へ移っていることがある
    if (root.isConnected)
      window.scrollTo({ top: document.documentElement.scrollHeight, behavior });
  };

  /**
   * 最後の自分の発言の一番上を、ヘッダーのすぐ下に合わせる (その下に返事が続く)。
   * 一番下まで送ると長い返事の始まりが画面の外に出て読めず、返事の上に合わせると何への返事か
   * 分からなかった (持ち主の指摘、2026-09-26)
   */
  const toLastMessage = (behavior: ScrollBehavior = "smooth") => {
    const mine = log.querySelectorAll<HTMLElement>(".me[data-msg]");
    const all = log.querySelectorAll<HTMLElement>("[data-msg]");
    const last = mine[mine.length - 1] ?? all[all.length - 1];
    if (!last || !root.isConnected) return;
    const header =
      document.querySelector<HTMLElement>(".site-header")?.offsetHeight ?? 0;
    window.scrollTo({
      top: last.getBoundingClientRect().top + window.scrollY - header - 12,
      behavior,
    });
  };

  const mine = (text: string): HTMLElement => {
    const el = document.createElement("div");
    el.className = "me";
    el.dataset["msg"] = "";
    el.textContent = text;
    return el;
  };

  const ashi = (html: string, added: string[]): Node => {
    const node = ashiTemplate.content.cloneNode(true) as DocumentFragment;
    const prose = node.querySelector<HTMLElement>(".prose");
    if (prose) prose.innerHTML = html;
    if (added.length) {
      const note = document.createElement("p");
      note.className = "note info tiny";
      note.textContent = `問いに加えた: ${added.join(" / ")}`;
      prose?.after(note);
    }
    return node;
  };

  const showUnsaid = (u: Unsaid) => {
    unsaidEl.hidden = u.count === 0;
    if (!u.count) return;
    unsaidEl.innerHTML = `前に言ったことの訂正が ${u.count} 件、まだ伝えられていない${
      u.oldest ? `(いちばん古いのは ${esc(when(u.oldest).slice(5, 10))})` : ""
    }。「訂正を聞かせて」と送るか、<a href="/context">一覧</a>で読める。`;
    window.htmx?.process(unsaidEl);
  };

  // 開いたとき・ほかの画面から移ってきたときは、最後の自分の発言から見せる
  toLastMessage("instant");

  form.addEventListener("submit", async (e) => {
    e.preventDefault();
    const message = input.value.trim();
    if (!message || busy || waiting) return;
    const sent = [...history];
    root.querySelector("[data-hello]")?.remove();
    const me = mine(message);
    log.append(me);
    history.push({ role: "user", text: message });
    input.value = "";
    busy = true;
    sync();
    problem.hidden = true;
    const thinking = thinkingTemplate.content.firstElementChild?.cloneNode(
      true,
    ) as HTMLElement | undefined;
    if (thinking) log.append(thinking);
    toEnd();
    let failed = false;
    try {
      const res = await fetch("/api/chat", {
        method: "POST",
        headers: { "content-type": "application/json" },
        body: JSON.stringify({ history: sent, message }),
      });
      if (!res.ok) {
        const err = (await res.json().catch(() => null)) as {
          message?: string;
        } | null;
        throw new Error(err?.message ?? `${res.status}`);
      }
      const r = (await res.json()) as {
        reply: string;
        html: string;
        added: string[];
        unsaid?: Unsaid;
      };
      thinking?.remove();
      log.append(ashi(r.html, r.added));
      window.htmx?.process(log);
      forget();
      history.push({ role: "assistant", text: r.reply });
      if (r.unsaid) showUnsaid(r.unsaid);
    } catch (err) {
      failed = true;
      thinking?.remove();
      problem.textContent = err instanceof Error ? err.message : String(err);
      problem.hidden = false;
      // 送れなかった発言は入力欄に戻す
      me.remove();
      history = sent;
      input.value = message;
    } finally {
      busy = false;
      sync();
      // 返事が来たら、自分の発言とその返事の始まりが見えるところへ (送れなかったときは入力欄の見える一番下へ)
      if (failed) toEnd();
      else toLastMessage();
    }
  });

  // 返事を待つ間に画面を移って戻ったとき: 頭はまだ考えているので、送った発言と「考えている」を出し、
  // 返事が保存されるまで数秒おきに読み直す。保存されたら対話を読み直した分で置き換える
  if (waiting) {
    const timer = setInterval(async () => {
      if (!root.isConnected) return clearInterval(timer);
      try {
        const res = await fetch(location.pathname, {
          headers: { accept: "text/html" },
        });
        if (!res.ok) return;
        const doc = new DOMParser().parseFromString(
          await res.text(),
          "text/html",
        );
        const next = doc.querySelector<HTMLElement>("[data-chat]");
        if (!next || next.hasAttribute("data-pending")) return;
        clearInterval(timer);
        const nextLog = next.querySelector("[data-log]");
        if (nextLog) log.replaceChildren(...nextLog.childNodes);
        history = readHistory(next);
        waiting = false;
        root.removeAttribute("data-pending");
        sync();
        toLastMessage();
      } catch {
        // 読み直せなかったら次の回に
      }
    }, POLL_MS);
  }
}

function readHistory(root: ParentNode): Turn[] {
  try {
    return JSON.parse(
      root.querySelector("script[data-history]")?.textContent ?? "[]",
    ) as Turn[];
  } catch {
    return [];
  }
}
