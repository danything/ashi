// 画面のふるまい (bun build で wwwroot/app.js に圧縮して実行ファイルに埋め込む)。どれも data 属性で付け、
// JS が無くてもリンクとフォームはそのまま動く (話すとつながりの図だけは JS が要る)。
// 動きは CSS で透明度と transform だけ。ここでは印の付け外しだけをする

import { startChat } from "./chat.ts";
import { markLite } from "./lite.ts";
import { onPage } from "./page.ts";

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
if (document.documentElement.dataset["lite"] !== undefined)
  document.documentElement.removeAttribute("data-sutto-transition");

// ---- 話す ----
onPage("[data-chat]", startChat);
