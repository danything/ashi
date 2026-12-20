// 画面のふるまい (bun build で wwwroot/app.js に圧縮して実行ファイルに埋め込む)。どれも data 属性で付け、
// JS が無くてもリンクとフォームはそのまま動く (話すとつながりの図だけは JS が要る)。
// 動きは CSS で透明度と transform だけ。ここでは印の付け外しだけをする

import { startChat } from "./chat.ts";
import { markLite } from "./lite.ts";

// ---- ソフトウェアで描いている端末 (<html data-lite>) ----
// 見分けは WebGL の箱を作るので、開いたタブで 1 回だけにして、結果をページをまたいで使い回す
const LITE_KEY = "ashi-lite";
try {
  const known = sessionStorage.getItem(LITE_KEY);
  if (known === null) {
    markLite();
    sessionStorage.setItem(
      LITE_KEY,
      document.documentElement.dataset["lite"] === undefined ? "0" : "1",
    );
  } else if (known === "1") {
    document.documentElement.dataset["lite"] = "";
  }
} catch {
  // sessionStorage が使えない端末は毎回見分ける
  markLite();
}

// ページをまたぐ動き (View Transitions) は、ソフトウェアで描いている端末では止める (CSS からは止められない)
window.addEventListener("pageswap", (e) => {
  if (document.documentElement.dataset["lite"] === undefined) return;
  (
    e as Event & { viewTransition?: { skipTransition(): void } | null }
  ).viewTransition?.skipTransition();
});

// ---- 時間のかかるフォーム (form[data-busy]) ----
// 押したボタンに回るものを出して押せなくし (二度押しさせない)、[data-busy-hint] を出す
document.addEventListener("submit", (e) => {
  const form = e.target;
  if (!(form instanceof HTMLFormElement) || !form.hasAttribute("data-busy"))
    return;
  const buttons = [...form.querySelectorAll("button")];
  for (const b of buttons) b.setAttribute("aria-busy", "true");
  // その場で disabled にすると押したボタンの name/value が送られなくなるので、送信が始まってから
  setTimeout(() => {
    for (const b of buttons) b.disabled = true;
  });
  const hint = form.dataset["busy"]
    ? document.getElementById(form.dataset["busy"])
    : null;
  if (hint) hint.hidden = false;
});
// 戻るで bfcache から戻ったとき、押せないまま残さない
window.addEventListener("pageshow", (e) => {
  if (!e.persisted) return;
  for (const form of document.querySelectorAll<HTMLFormElement>(
    "form[data-busy]",
  )) {
    for (const b of form.querySelectorAll("button")) {
      b.disabled = false;
      b.removeAttribute("aria-busy");
    }
    const hint = form.dataset["busy"]
      ? document.getElementById(form.dataset["busy"])
      : null;
    if (hint) hint.hidden = true;
  }
});

// ---- 話す ----
const chat = document.querySelector<HTMLElement>("[data-chat]");
if (chat) startChat(chat);
