// NFKC の表 (src/Ashi/Core/nfkc.txt) を Bun の normalize から書き出す。.NET の実行イメージ (chiseled) には ICU が
// 無く、InvariantGlobalization では string.Normalize が何もしないので、表を埋め込んで Js.Nfkc で組む。
// SDK の ICU ではなく Bun から作るのは、比べる相手 (TS の normalize("NFKC")) と Unicode の版を揃えるため。
//   bun dotnet/tests/golden/gen-nfkc-table.ts   (リポジトリの直下で)
// 形 (どれも 16 進のコードポイント、空白区切り):
//   M <元> <写像...>   1 字の NFKC (元と違うものだけ)
//   C <前> <後> <合成>  正準の合成の組 (ハングルの音節は式で組むので入れない)
import { writeFileSync } from "node:fs";

const hex = (s: string) =>
  [...s].map((c) => c.codePointAt(0)!.toString(16).toUpperCase()).join(" ");

let text =
  "# NFKC (Bun の normalize から) dotnet/tests/golden/gen-nfkc-table.ts で作った。手で直さない\n";
let maps = 0;
let pairs = 0;
for (let cp = 0; cp <= 0x10ffff; cp++) {
  if (cp >= 0xd800 && cp <= 0xdfff) continue;
  const s = String.fromCodePoint(cp);
  const k = s.normalize("NFKC");
  if (k !== s) {
    text += `M ${hex(s)} ${hex(k)}\n`;
    maps++;
  }
  if (cp >= 0xac00 && cp <= 0xd7a3) continue;
  const d = s.normalize("NFD");
  if (d === s || s.normalize("NFC") !== s) continue;
  const dc = [...d];
  const last = dc.at(-1)!;
  const head = dc.slice(0, -1).join("").normalize("NFC");
  if ([...head].length !== 1 || (head + last).normalize("NFC") !== s) continue;
  text += `C ${hex(head)} ${hex(last)} ${hex(s)}\n`;
  pairs++;
}
const path = new URL("../../src/Ashi/Core/nfkc.txt", import.meta.url);
writeFileSync(path, text);
console.log(`写像 ${maps}・合成 ${pairs}`);
