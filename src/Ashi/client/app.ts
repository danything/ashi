// 画面のふるまい (bun build で wwwroot/app.js に圧縮して実行ファイルに埋め込む)。どれも data 属性で付け、
// JS が無くてもリンクとフォームはそのまま動く (話すとつながりの図だけは JS が要る)。
// 動きは CSS で透明度と transform だけ。ここでは印の付け外しだけをする

import { startChat } from "./chat.ts";
import { markLite } from "./lite.ts";
import { forget, onPage } from "./page.ts";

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

// ページをまたぐ動き (View Transitions) は、ソフトウェアで描いている端末では止める
if (document.documentElement.dataset["lite"] !== undefined && window.htmx)
  window.htmx.config.transitions = false;

// ---- 画面を入れ替える前 ----
document.addEventListener("htmx:before:swap", (e) => {
  const { ctx } = (e as CustomEvent<{ ctx: { request: { method: string } } }>)
    .detail;
  if (ctx.request.method !== "GET") forget();
  // 同じ画面を開き直すときも、前の要素を使い回させない (id が違えば htmx が作り直す)
  const main = document.querySelector("main");
  if (main) main.id = "leaving";
  document.querySelector<HTMLElement>("[popover]:popover-open")?.hidePopover();
});

// ---- 時間のかかるフォーム (form[data-busy]) ----
// ブラウザがそのまま送る。待つ間の印だけ付け、二度押しを止める
document.addEventListener("submit", (e) => {
  const form = (e.target as Element).closest("form[data-busy]");
  if (!form) return;
  if (form.ariaBusy === "true") e.preventDefault();
  form.ariaBusy = "true";
});

// ---- 話す ----
onPage("[data-chat]", startChat);
