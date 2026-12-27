# syntax=docker/dockerfile:1
# 組むのはリポジトリの直下から:
#   docker build --target test .   # C# の整形の確かめと単体テスト (golden を含む)
#   docker build --target e2e .    # E2E (e2e/ の試験を AOT の実行ファイルに流す)
#   docker build .                 # 配信用 (最後の段の runtime)

ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:11.0.101-resolute-aot

# 画面の JS と CSS (src/Ashi/client)。Bun は組むときだけ使い、出来た wwwroot を実行ファイルに埋め込む
FROM --platform=$BUILDPLATFORM oven/bun:1.5.0-slim AS client
WORKDIR /src/client
COPY src/Ashi/client/ ./
RUN bun install --frozen-lockfile && bun lint && bun fmt --check && bun check && bun test && bun run bundle
# ページの移動 (htmx と、拡張の hx-head・hx-preload を 1 本に)
# renovate: datasource=npm depName=htmx.org
ARG HTMX_VERSION=4.0.2
ADD https://registry.npmjs.org/htmx.org/-/htmx.org-${HTMX_VERSION}.tgz /tmp/htmx.tgz
RUN mkdir /tmp/htmx && tar xzf /tmp/htmx.tgz -C /tmp/htmx && cd /tmp/htmx/package/dist \
 && awk 1 htmx.min.js ext/hx-head.min.js ext/hx-preload.min.js > /src/wwwroot/htmx.js

FROM ${SDK_IMAGE} AS test
WORKDIR /src
COPY global.json Directory.Build.props Ashi.slnx ./
COPY src/ src/
COPY tests/ tests/
COPY --from=client /src/wwwroot/ src/Ashi/wwwroot/
RUN dotnet format Ashi.slnx --verify-no-changes && dotnet run --project tests/Ashi.Tests

# AOT は動かす CPU と同じ CPU で組む
FROM ${SDK_IMAGE} AS build
WORKDIR /src
COPY global.json Directory.Build.props ./
COPY src/Ashi/Ashi.csproj src/Ashi/
ARG TARGETARCH
RUN case "$TARGETARCH" in \
      amd64|"") echo linux-x64 ;; \
      arm64) echo linux-arm64 ;; \
      *) echo "対応していない TARGETARCH: $TARGETARCH" >&2; exit 1 ;; \
    esac > /rid \
 && dotnet restore src/Ashi/Ashi.csproj -r "$(cat /rid)"
COPY src/ src/
COPY --from=client /src/wwwroot/ src/Ashi/wwwroot/
RUN dotnet publish src/Ashi/Ashi.csproj -c Release --no-restore -r "$(cat /rid)" -p:CopyOutputSymbolsToPublishDirectory=false -o /out/app

# E2E: e2e/ の試験を AOT の実行ファイルに流す (偽の Entra・Anthropic 越し。外へは出ない)。
# 組んだのと同じ resolute の上で動かす (glibc の版を揃える。tzdata もある)。Bun は実行ファイルだけ写す
FROM oven/bun:1.5.0-slim AS bun
FROM mcr.microsoft.com/dotnet/runtime-deps:11.0.1-resolute AS e2e
COPY --from=bun /usr/local/bin/bun /usr/local/bin/bun
WORKDIR /usr/src/app
COPY e2e/ e2e/
COPY --from=build /out/app/ .e2e-bin/
RUN ASHI_E2E_CMD=/usr/src/app/.e2e-bin/Ashi bun test e2e

# Claude Code の CLI (頭を head: claude-code にしたときに使う)。公式のインストーラーが入れる単体の実行ファイルだけを持っていく。
# 繋ぐのは glibc だけで、chiseled の runtime-deps にある。版はここで固定し、Renovate が上げる
# (固定しないと RUN の行が変わらず、GHA のビルドキャッシュが最初に入れた版の層を使い回し続ける)
FROM debian:trixie-slim AS claude
# renovate: datasource=npm depName=@anthropic-ai/claude-code
ARG CLAUDE_CODE_VERSION=2.1.358
RUN apt-get update && apt-get install -y --no-install-recommends curl ca-certificates \
	&& curl -fsSL https://claude.ai/install.sh | bash -s -- "${CLAUDE_CODE_VERSION}" \
	&& cp -L /root/.local/bin/claude /usr/local/bin/claude \
	&& /usr/local/bin/claude --version | grep -qF "${CLAUDE_CODE_VERSION} "

# chiseled にはシェルも tzdata も無いので、要るものはここで作って写す。
# - 時間帯の表: TZ=Asia/Tokyo を読む (無いと起動で止まる。Time.EnsureZone)
# - 利用者: イメージは 65532 で動き、クラスタは PVC の持ち主に合わせて 1000 で動かす。どちらも passwd に載せ
#   (Claude Code の CLI が os.userInfo() を引く)、HOME は誰でも書ける (/tmp と同じ) 場所にする
FROM mcr.microsoft.com/dotnet/runtime-deps:11.0.1-resolute-chiseled AS chiseled
FROM ${SDK_IMAGE} AS rootfs
COPY --from=chiseled /etc/passwd /etc/group /tmp/etc/
RUN mkdir -p /rootfs/etc /rootfs/data /rootfs/home/ashi /rootfs/usr/share \
 && cp -r /usr/share/zoneinfo /rootfs/usr/share/zoneinfo \
 && cp /tmp/etc/passwd /tmp/etc/group /rootfs/etc/ \
 && (grep -q ':65532:' /rootfs/etc/passwd || echo 'nonroot:x:65532:65532:nonroot:/home/ashi:/sbin/nologin' >> /rootfs/etc/passwd) \
 && (grep -q ':65532:' /rootfs/etc/group || echo 'nonroot:x:65532:' >> /rootfs/etc/group) \
 && (grep -q ':x:1000:' /rootfs/etc/passwd || echo 'ashi:x:1000:1000:ashi:/home/ashi:/sbin/nologin' >> /rootfs/etc/passwd) \
 && (grep -q ':x:1000:' /rootfs/etc/group || echo 'ashi:x:1000:' >> /rootfs/etc/group) \
 && chmod 1777 /rootfs/home/ashi \
 && chown 65532:65532 /rootfs/data

# 配信用: AOT の実行ファイル 1 つ (画面のファイルも埋め込み) と Claude Code の CLI。
# 子プロセスは claude と、頭に渡す MCP サーバー (`ashi mcp`、同じ実行ファイル) だけで、シェルを通さずに起こす。
# CLI は `ashi core --accept` のように動かす
FROM chiseled AS runtime
# 基のイメージの ASPNETCORE_HTTP_PORTS=8080 は空にする (待ち受けは PORT・HOST から。残すと起動のたびに上書きの warn が出る)
ENV ASHI_HOME=/data DISABLE_AUTOUPDATER=1 HOME=/home/ashi ASPNETCORE_HTTP_PORTS=
COPY --from=rootfs /rootfs/ /
COPY --from=claude /usr/local/bin/claude /usr/local/bin/claude
COPY --from=build /out/app/Ashi /usr/local/bin/ashi
USER 65532:65532
VOLUME /data
EXPOSE 3000
# 死活の確認は k8s のプローブ (deploy/deployment.yaml の /health) でする
ENTRYPOINT ["/usr/local/bin/ashi"]
