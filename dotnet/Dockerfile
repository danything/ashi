# syntax=docker/dockerfile:1
# .NET 版 (移している途中。Bun 版と並べて置き、移し終えたら直下へ)。組むのはリポジトリの直下から:
#   docker build -f dotnet/Dockerfile --target test .   # C# の整形の確かめと単体テスト (golden を含む)
#   docker build -f dotnet/Dockerfile --target e2e .    # E2E (Bun 版と同じ試験を AOT の実行ファイルに流す)

ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:11.0.101-resolute-aot

# 画面の JS と CSS (src/Ashi/client)。Bun は組むときだけ使い、出来た wwwroot を実行ファイルに埋め込む
FROM --platform=$BUILDPLATFORM oven/bun:1.5.0-slim AS client
WORKDIR /src/client
COPY dotnet/src/Ashi/client/ ./
RUN bun install --frozen-lockfile && bun lint && bun fmt --check && bun check && bun test && bun run bundle

FROM ${SDK_IMAGE} AS test
WORKDIR /src
COPY dotnet/global.json dotnet/Directory.Build.props dotnet/Ashi.slnx ./
COPY dotnet/src/ src/
COPY dotnet/tests/ tests/
COPY --from=client /src/wwwroot/ src/Ashi/wwwroot/
RUN dotnet format Ashi.slnx --verify-no-changes && dotnet run --project tests/Ashi.Tests

# AOT は動かす CPU と同じ CPU で組む
FROM ${SDK_IMAGE} AS build
WORKDIR /src
COPY dotnet/global.json dotnet/Directory.Build.props ./
COPY dotnet/src/Ashi/Ashi.csproj src/Ashi/
ARG TARGETARCH
RUN case "$TARGETARCH" in \
      amd64|"") echo linux-x64 ;; \
      arm64) echo linux-arm64 ;; \
      *) echo "対応していない TARGETARCH: $TARGETARCH" >&2; exit 1 ;; \
    esac > /rid \
 && dotnet restore src/Ashi/Ashi.csproj -r "$(cat /rid)"
COPY dotnet/src/ src/
COPY --from=client /src/wwwroot/ src/Ashi/wwwroot/
RUN dotnet publish src/Ashi/Ashi.csproj -c Release --no-restore -r "$(cat /rid)" -p:CopyOutputSymbolsToPublishDirectory=false -o /out/app

# E2E: dotnet/e2e の試験を AOT の実行ファイルに流す (偽の Entra・Anthropic 越し。外へは出ない)。
# 組んだのと同じ resolute の上で動かす (glibc の版を揃える。tzdata もある)。Bun は実行ファイルだけ写す
FROM oven/bun:1.5.0-slim AS bun
FROM mcr.microsoft.com/dotnet/runtime-deps:11.0.1-resolute AS e2e
COPY --from=bun /usr/local/bin/bun /usr/local/bin/bun
WORKDIR /usr/src/app
COPY dotnet/e2e/ e2e/
COPY --from=build /out/app/ .e2e-bin/
# 仮のもの (src/Ashi/Stubs) に当たる画面は飛ばす (例: /chat,/questions)。移し終えたら空に
ARG ASHI_E2E_SKIP=""
RUN ASHI_E2E_SKIP="$ASHI_E2E_SKIP" ASHI_E2E_CMD=/usr/src/app/.e2e-bin/Ashi bun test e2e
