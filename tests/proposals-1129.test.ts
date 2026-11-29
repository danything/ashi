import { expect, test } from "bun:test";

import { nearOpenings } from "../src/lib/server/ashi/legs/style.ts";

test("返事の文の冒頭が自己記述の行に近ければ、文字が少し違っても拾う(0d80a74d)", () => {
  const self =
    "## どう歩くか\n- 二択のまま答える。三つ目を足さない\n- 出典を読んでから言い切る";
  const replies = [
    "二択で答えるなら、残るのは修復の側です。理由は二つあります。",
    "天気の話をしましょう。",
    "出典を読んでから言い切るのが筋です。",
  ];
  const got = nearOpenings(replies, self);
  expect(got).toEqual([
    {
      reply: 1,
      sentence: "二択で答えるなら、残るのは修復の側です。",
      line: "二択のまま答える。",
      lead: true,
    },
    {
      reply: 3,
      sentence: "出典を読んでから言い切るのが筋です。",
      line: "出典を読んでから言い切る",
      lead: true,
    },
  ]);
  // 漢字・カタカナの組が 2 つ未満の文は比べない
  expect(nearOpenings(["はい、そうです。"], self)).toEqual([]);
});
