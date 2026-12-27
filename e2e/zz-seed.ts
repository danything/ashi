import { mkdirSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { pausedHome } from "./helpers.ts";
const NOTE = "0a0b0c0d";
const PROPOSAL = "1a1b1c1d";
const PARKED = "2a2b2c2d";
const DAY = "2026-12-01";

/** 中身のある状態ディレクトリ。開いた問いは置かない (点数を付ける足が要る) */
function seededHome(): string {
  const home = pausedHome();
  const at = "2026-12-01T03:04:05.000Z";
  const q = (id: string, text: string, status: string) => ({
    id,
    text,
    theme: "試し",
    track: "self",
    interest: 0.5,
    importance: 0.5,
    feasibility: 0.5,
    status,
    visits: 1,
    createdAt: at,
  });
  writeFileSync(
    join(home, "questions.json"),
    JSON.stringify([
      q("3a3b3c3d", "答えた問いのE2E", "answered"),
      { ...q(PARKED, "棚の問いのE2E", "parked"), misses: 3 },
    ]),
  );
  writeFileSync(
    join(home, "notes.json"),
    JSON.stringify([
      {
        id: NOTE,
        questionId: "3a3b3c3d",
        title: "ノートの題E2E",
        summary: "要約E2E",
        theme: "試し",
        createdAt: at,
      },
    ]),
  );
  mkdirSync(join(home, "notes"), { recursive: true });
  writeFileSync(join(home, "notes", `${NOTE}.md`), "本文の**太字E2E**\n");
  mkdirSync(join(home, "diary"), { recursive: true });
  writeFileSync(join(home, "diary", `${DAY}.md`), "日記の本文E2E\n");
  writeFileSync(join(home, "core.md"), "# コア原則E2E\n");
  writeFileSync(join(home, "self.md"), "# 自己記述E2E\n");
  writeFileSync(
    join(home, "proposals.json"),
    JSON.stringify([
      {
        id: PROPOSAL,
        title: "改善案の題E2E",
        why: "困ったことE2E",
        idea: "案E2E",
        status: "open",
        count: 2,
        createdAt: at,
        lastAt: at,
      },
    ]),
  );
  writeFileSync(
    join(home, "blockers.json"),
    JSON.stringify({
      "fetch:example": {
        key: "fetch:example",
        title: "弾かれた題E2E",
        remedy: "権限を足す",
        source: "fetch",
        firstAt: at,
        lastAt: at,
        count: 1,
      },
    }),
  );
  return home;
}

export { seededHome };
