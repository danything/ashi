// NFKC の golden を Bun (JS の normalize) から書き出す。C# の Js.Nfkc (ICU から書き出した表) が同じ答えになるかを
// NfkcTests で比べる。.NET の実行イメージには ICU が無く、string.Normalize が使えないため。
//   bun dotnet/tests/golden/gen-nfkc.ts   (リポジトリの直下で)
import { mkdirSync, writeFileSync } from "node:fs";

const cases: [string, string][] = [];
const add = (s: string) => cases.push([s, s.normalize("NFKC")]);

for (let cp = 0xa0; cp <= 0x10ffff; cp++) {
  if (cp >= 0xd800 && cp <= 0xdfff) continue;
  const s = String.fromCodePoint(cp);
  // 1 字で変わるもの (互換の写像)
  if (s.normalize("NFKC") !== s) add(s);
  // 分けた形から組み直せるか (合成)。ハングルの音節は 1 万字あるので 1/50 だけ
  const d = s.normalize("NFD");
  if (d !== s && (cp < 0xac00 || cp > 0xd7a3 || cp % 50 === 0)) add(d);
}
for (const s of [
  "ｶﾞｷﾞｸﾞｹﾞｺﾞ ﾊﾟﾋﾟﾌﾟﾍﾟﾎﾟ ｳﾞ ﾜﾞ",
  "ｱｲｳｴｵ｡｢ｶﾀｶﾅ｣､ｰ",
  "か\u3099き\u3099 は\u309a ウ\u3099",
  "ＡＢＣ１２３！？　全角",
  "①②⑩ ㍿ ㈱ ㌔ ﬁ ½ ™ Å Ω",
  "e\u0301 a\u0308\u0301 o\u0323\u0302",
  "\u1100\u1161\u11a8 \u1100\u1161",
  "ascii only 123",
  "混ぜた ﾃｷｽﾄ と ＡＢＣ と café",
])
  add(s);

const out = new URL("../Ashi.Tests/golden/nfkc/", import.meta.url);
mkdirSync(out, { recursive: true });
writeFileSync(new URL("cases.json", out), `${JSON.stringify(cases)}\n`);
console.log(`${cases.length} 件`);
