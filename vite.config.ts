import adapter from "@sveltejs/adapter-bun";
import { sveltekit } from "@sveltejs/kit/vite";
import { createLogger, defineConfig } from "vite";

/** ビルドの警告は放置しない: 出たら表示したうえで、ビルドの終了コードを失敗にする(開発サーバーでは何もしない) */
function strictLogger() {
  const logger = createLogger();
  const { warn, warnOnce } = logger;
  logger.warn = (msg, opts) => {
    warn(msg, opts);
    process.exitCode = 1;
  };
  logger.warnOnce = (msg, opts) => {
    warnOnce(msg, opts);
    process.exitCode = 1;
  };
  return logger;
}

export default defineConfig(({ command }) => ({
  customLogger: command === "build" ? strictLogger() : undefined,
  plugins: [
    sveltekit({
      // 画面のファイルも埋め込んだ 1 つの実行ファイル (build/server) にし、使わない Bun・Node の API を外す。
      // trim で Bun の CLI も外れるので、`server <file.js> ...` は bun の代わりにその JS を動かす
      // (MCP サーバーの build/mcp.js と build/cli.js。サーバーは起こさない)
      adapter: adapter({
        buildOptions: {
          compile: { trim: true },
          banner: `if (process.argv[2]?.endsWith(".js")) { const f = new URL(process.argv[2], "file://" + process.cwd() + "/"); process.argv.splice(1, 2, Bun.fileURLToPath(f)); await import(f.href); await new Promise(() => process.once("beforeExit", () => process.exit())); }`,
        },
      }),
      // Svelte の警告(a11y など)は Vite の logger を通らず console.warn に出るので、ここでも落とす
      onwarn(warning, handler) {
        handler(warning);
        if (command === "build") process.exitCode = 1;
      },
    }),
  ],
  build: {
    // いちばん大きいのは /map の 3D の図(3d-force-graph と three.js、約 1.3 MB)。開いたときだけ読む
    // 動的 import なので、ほかの画面は重くならない。これを超えるものが出たら警告で止める
    chunkSizeWarningLimit: 1500,
  },
}));
