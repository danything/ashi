/** 画面の表示(lib/format.ts と同じ)。日付は YYYY/MM/DD HH:mm(ブラウザの時刻帯) */
export function when(iso: string | undefined | null): string {
  if (!iso) return "";
  const d = new Date(iso);
  const p = (n: number) => String(n).padStart(2, "0");
  return `${d.getFullYear()}/${p(d.getMonth() + 1)}/${p(d.getDate())} ${p(d.getHours())}:${p(d.getMinutes())}`;
}

export const TRACK_LABEL = { owner: "先回り", self: "個性" } as const;

/** HTML に入れる字を逃がす */
export const esc = (s: string): string =>
  s.replace(
    /[&<>"']/g,
    (ch) =>
      ({
        "&": "&amp;",
        "<": "&lt;",
        ">": "&gt;",
        '"': "&quot;",
        "'": "&#39;",
      })[ch] ?? ch,
  );
