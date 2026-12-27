// ページの移動は htmx が本文を入れ替えるので、JS は 1 回しか動かない。要素に付けるふるまいは、ここから始める

declare global {
  interface Window {
    htmx?: {
      config: { transitions: boolean };
      process: (el: Element) => void;
    };
  }
}

/** sel の要素が画面に来るたびに start を呼ぶ */
export function onPage(sel: string, start: (el: HTMLElement) => void): void {
  const run = () => {
    const el = document.querySelector<HTMLElement>(sel);
    if (el) start(el);
  };
  run();
  onMove(run);
}

/** 画面が替わるたびに fn を呼ぶ */
export function onMove(fn: () => void): void {
  document.addEventListener("htmx:after:settle", fn);
}

/** 先に読んだ画面を捨てる (書き込む前のものなので)。htmx の hx-preload がリンクごとに持っている */
export function forget(): void {
  for (const a of document.querySelectorAll<
    HTMLAnchorElement & { _htmx?: { preload?: unknown } }
  >("a"))
    delete a._htmx?.preload;
}
