import { readFileSync, writeFileSync } from "node:fs";
import { pausedHome, sessionCookie, SECRET } from "./helpers.ts";
// ui.test.ts の種の作り方をそのまま使う
const src = readFileSync(new URL("./ui.test.ts", import.meta.url), "utf8");
const seed = src.slice(
  src.indexOf("const NOTE ="),
  src.indexOf("describe.skipIf"),
);
writeFileSync(
  new URL("./zz-seed.ts", import.meta.url),
  'import { mkdirSync, writeFileSync } from "node:fs";\nimport { join } from "node:path";\nimport { pausedHome } from "./helpers.ts";\n' +
    seed +
    "\nexport { seededHome };\n",
);
const { seededHome } = await import("./zz-seed.ts");
writeFileSync("/tmp/ashi-cookie", sessionCookie(Date.now() + 86400000));
const p = Bun.spawn(["/tmp/ashi-app/Ashi"], {
  env: {
    PATH: process.env.PATH!,
    TZ: "Asia/Tokyo",
    PORT: "5031",
    HOST: "127.0.0.1",
    SESSION_SECRET: SECRET,
    ASHI_HOME: seededHome(),
    ENTRA_TENANT_ID: "t",
    ENTRA_CLIENT_ID: "c",
    ENTRA_CLIENT_SECRET: "s",
    ENTRA_BASE: "http://127.0.0.1:9/entra",
  },
  stdout: "inherit",
  stderr: "inherit",
});
await p.exited;
