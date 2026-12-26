// ページの移動は sutto が本文を入れ替えるので、JS は 1 回しか動かない。要素に付けるふるまいは、ここから始める

const RELOADED = "sutto:load";

/** sel の要素が画面に来るたびに start を呼ぶ。戻る・進むで戻った要素は、付けたものが残っているので呼ばない */
export function onPage(
  sel: string,
  start: (el: HTMLElement) => void,
): void {
  const seen = new WeakSet<Element>();
  const run = () => {
    let el = document.querySelector<HTMLElement>(sel);
    if (!el) return;
    // 同じ画面を開き直すと要素が残る。写しに替えて、前に付けたものを外す
    if (seen.has(el)) {
      const copy = el.cloneNode(true) as HTMLElement;
      el.replaceWith(copy);
      el = copy;
    }
    seen.add(el);
    start(el);
  };
  run();
  document.addEventListener(RELOADED, (e) => {
    if (!(e as CustomEvent<{ restored: boolean }>).detail.restored) run();
  });
}

/** 画面が替わるたびに fn を呼ぶ */
export function onMove(fn: () => void): void {
  document.addEventListener(RELOADED, fn);
}
