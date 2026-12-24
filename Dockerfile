# syntax=docker/dockerfile:1
#
# Container image for the stalker-gamma CLI (Linux, x64 or arm64).
#
#   docker build -t stalker-gamma .
#   docker run --rm -it -v "$PWD/gamma:/data" stalker-gamma config create \
#       --anomaly /data/anomaly --gamma /data/gamma --cache /data/cache
#   docker run --rm -it -v "$PWD/gamma:/data" stalker-gamma full-install
#
# Settings and logs go to /data/config (STALKER_GAMMA_APPDATA), so everything the CLI writes
# lives in the one mounted volume. The build mirrors build/linux/Makefile.

ARG DOTNET_VERSION=10.0

# ---------------------------------------------------------------------------------------------
# Native dependencies: the 7-Zip library built from source and the libcurl-impersonate release.
# Built on the SDK image so they link against the same glibc as the runtime image.
# ---------------------------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS native
ARG TARGETARCH
ARG SEVENZIP_VERSION=26.06
ARG CURL_IMPERSONATE_VERSION=v2.5.0

RUN apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates curl g++ make xz-utils \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /native

# x64 uses the plain C/C++ build (the assembler-optimized one needs asmc or uasm);
# arm64 uses the GNU assembler that comes with gcc. -Werror is dropped because newer gcc
# emits false-positive -Warray-bounds warnings in the 7-Zip sources.
RUN case "$TARGETARCH" in \
        amd64) mak=cmpl_gcc.mak;       out=b/g ;; \
        arm64) mak=cmpl_gcc_arm64.mak; out=b/g_arm64 ;; \
        *) echo "unsupported architecture: $TARGETARCH" >&2; exit 1 ;; \
    esac \
    && mkdir 7zip \
    && curl -fsSL "https://github.com/ip7z/7zip/releases/download/${SEVENZIP_VERSION}/7z$(echo "$SEVENZIP_VERSION" | tr -d .)-src.tar.xz" | tar -xJ -C 7zip \
    && make -j"$(nproc)" -C 7zip/CPP/7zip/Bundles/Format7zF -f ../../$mak \
        CFLAGS_WARN_WALL="-Wall -Wextra" \
    && cp "7zip/CPP/7zip/Bundles/Format7zF/$out/7z.so" /native/7z.so \
    && rm -rf 7zip

RUN case "$TARGETARCH" in \
        amd64) arch=x86_64 ;; \
        arm64) arch=aarch64 ;; \
        *) echo "unsupported architecture: $TARGETARCH" >&2; exit 1 ;; \
    esac \
    && mkdir curl-impersonate \
    && curl -fsSL "https://github.com/lexiforest/curl-impersonate/releases/download/${CURL_IMPERSONATE_VERSION}/libcurl-impersonate-${CURL_IMPERSONATE_VERSION}.${arch}-linux-gnu.tar.gz" \
        | tar -xz -C curl-impersonate \
    && cp curl-impersonate/libcurl-impersonate.so.4.8.0 /native/libcurl-impersonate.so \
    && rm -rf curl-impersonate \
    && cp /etc/ssl/certs/ca-certificates.crt /native/cacert.pem

# ---------------------------------------------------------------------------------------------
# The CLI, published with Native AOT (which needs clang and zlib).
# ---------------------------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
ARG VERSION=1.0.0

RUN apt-get update \
    && apt-get install -y --no-install-recommends clang zlib1g-dev \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /src

# Restore first so the package layer is cached until a project file changes.
COPY global.json Directory.Build.props ./
COPY LibCurlImpersonate/LibCurlImpersonate.csproj LibCurlImpersonate/
COPY LibSevenZip/LibSevenZip.csproj LibSevenZip/
COPY Stalker.Gamma/Stalker.Gamma.csproj Stalker.Gamma/
COPY stalker-gamma-cli/stalker-gamma-cli.csproj stalker-gamma-cli/
RUN dotnet restore stalker-gamma-cli/stalker-gamma-cli.csproj

COPY LibCurlImpersonate/ LibCurlImpersonate/
COPY LibSevenZip/ LibSevenZip/
COPY Stalker.Gamma/ Stalker.Gamma/
COPY stalker-gamma-cli/ stalker-gamma-cli/
RUN dotnet publish stalker-gamma-cli/stalker-gamma-cli.csproj \
        -c Release -o /app --no-restore -p:Version="$VERSION" \
    && rm -f /app/*.pdb /app/*.dbg

# ---------------------------------------------------------------------------------------------
# Runtime: the AOT binary only needs the native runtime dependencies.
# ---------------------------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/runtime-deps:${DOTNET_VERSION} AS final

WORKDIR /app
COPY --from=build /app/ ./
COPY --from=native /native/libcurl-impersonate.so /native/cacert.pem ./
COPY --from=native /native/7z.so ./resources/7z.so

ENV STALKER_GAMMA_APPDATA=/data/config
RUN mkdir -p /data/config && chown -R "$APP_UID" /data
VOLUME /data

# Runs as the image's non-root user (UID 1654). If the mounted folder belongs to another
# user, pass --user "$(id -u):$(id -g)" to docker run.
USER $APP_UID
WORKDIR /data

ENTRYPOINT ["/app/stalker-gamma"]
CMD ["--help"]
