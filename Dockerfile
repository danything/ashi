FROM oven/bun:1.5.0-slim AS base
WORKDIR /usr/src/app

# Claude Code の CLI(頭を head: claude-code にしたときに使う)。公式のインストーラーが入れる単体の実行ファイルだけを持っていく。
# 繋ぐのは glibc (libc・libm・libpthread・libdl・librt) だけで、どれも配信用の distroless にある。
# 版はここで固定し、Renovate が上げる。固定しないと RUN の行が変わらず、GHA のビルドキャッシュが
# 最初に入れた版の層を使い回し続ける (12/04 から 2.1.331 のままだった)
FROM debian:bookworm-slim AS claude
# renovate: datasource=npm depName=@anthropic-ai/claude-code
ARG CLAUDE_CODE_VERSION=2.1.353
RUN apt-get update && apt-get install -y --no-install-recommends curl ca-certificates \
	&& curl -fsSL https://claude.ai/install.sh | bash -s -- "${CLAUDE_CODE_VERSION}" \
	&& cp -L /root/.local/bin/claude /usr/local/bin/claude \
	&& /usr/local/bin/claude --version | grep -qF "${CLAUDE_CODE_VERSION} "

FROM base AS builder
ENV NODE_ENV=production
COPY package.json bun.lock ./
RUN bun i --frozen-lockfile
COPY . .
# 公開のワークフローがコミットを渡す。いまは使っていないが、lgtm と同じ形にしておく
ARG APP_VERSION
RUN bun run build

# 配信用の distroless にはシェルが無いので、要るディレクトリと利用者の登録はここで作っておく。
# 今までどおり uid 1000 (bun) で動かす (PVC の /data の持ち主を変えないため)。distroless の
# /etc/passwd には 1000 が無く、そのままだと HOME が / になって Claude Code の CLI が ~/.claude を
# 書けない (os.userInfo() も引けない) ので、bun を足した passwd / group を作って写す
FROM gcr.io/distroless/base-nossl-debian13:latest@sha256:aab9cf53da97798026be648b5437aedac7ea65ef03cdc43b2a5f362e07f4f603 AS distroless
FROM base AS rootfs
COPY --from=distroless /etc/passwd /etc/group /tmp/etc/
RUN mkdir -p /rootfs/etc /rootfs/data /rootfs/home/bun \
	&& cp /tmp/etc/passwd /tmp/etc/group /rootfs/etc/ \
	&& echo 'bun:x:1000:1000:bun:/home/bun:/sbin/nologin' >> /rootfs/etc/passwd \
	&& echo 'bun:x:1000:' >> /rootfs/etc/group \
	&& chown 1000:1000 /rootfs/data /rootfs/home/bun

# 配信用は 1 つの実行ファイル (`bun build --compile --trim`。画面のファイルも埋め込む) と glibc だけの
# distroless。Bun の実行環境も node_modules も載せない (新しく足す依存も devDependencies に)。
# 子プロセスとして起こすのは claude と、頭に渡す MCP サーバー (`ashi build/mcp.js`) だけで、
# どちらもシェルを通さずに起こす。CLI は `ashi build/cli.js core --accept` のように動かす
FROM distroless
WORKDIR /usr/src/app
# 自動更新はしない(イメージを焼き直して上げる)
ENV NODE_ENV=production ASHI_HOME=/data DISABLE_AUTOUPDATER=1 HOME=/home/bun
COPY --from=rootfs /rootfs/ /
COPY --from=claude /usr/local/bin/claude /usr/local/bin/claude
COPY --from=builder /usr/src/app/build/server /usr/local/bin/ashi
COPY --from=builder /usr/src/app/build/mcp.js /usr/src/app/build/cli.js ./build/
USER 1000:1000
VOLUME /data
EXPOSE 3000
# 死活の確認は k8s のプローブ (deploy/deployment.yaml の /health) でする
ENTRYPOINT ["/usr/local/bin/ashi"]
