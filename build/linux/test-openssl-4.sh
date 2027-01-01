#!/bin/sh
# Checks that the built CLI can read a GAMMA repo on distros that only install OpenSSL 4, which needs
# the patched libgit2. Without it, libgit2 crashes as soon as it opens a repo.
# Usage: test-openssl-4.sh <folder with the built stalker-gamma>
set -eu

app=$(realpath "$1")
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

# a GAMMA install whose Stalker_GAMMA repo replaces one of Anomaly's files
git init -q "$work/repo"
mkdir -p "$work/repo/G.A.M.M.A/modpack_patches" "$work/gamma/downloads" "$work/anomaly/tools"
echo gamma > "$work/repo/G.A.M.M.A/modpack_patches/a.txt"
git -C "$work/repo" add .
git -C "$work/repo" -c user.name=test -c user.email=test@example.com commit -q -m test
repo=$work/gamma/downloads/Stalker_GAMMA.git
git clone -q --bare "$work/repo" "$repo"
# where the CLI's own clones have their branches
git -C "$repo" update-ref refs/remotes/origin/main HEAD
echo gamma > "$work/anomaly/a.txt"
echo "00000000000000000000000000000000 *a.txt" > "$work/anomaly/tools/checksums.md5"
chmod -R a+rX "$work"

for image in ubuntu:26.10 fedora:45; do
    echo "== $image"
    # the images don't have ICU, which .NET needs without this
    docker run --rm -e DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 \
        -v "$app:/app:ro" -v "$work:/work:ro" "$image" sh -euc '
        if ls /usr/lib*/libssl.so.3 /usr/lib/*/libssl.so.3 2>/dev/null; then
            echo "This image has OpenSSL 3, so it does not test OpenSSL 4"
            exit 1
        fi
        cp -r /work /tmp/install
        # the repo belongs to the user who made it, and git only reads the repos of its own user
        chown -R "$(id -u):$(id -g)" /tmp/install
        cd /tmp/install
        /app/stalker-gamma config create --anomaly anomaly --cache cache --gamma gamma
        /app/stalker-gamma anomaly check | tee output.txt
        # it only knows this from the repo
        grep -q "CHANGED BY GAMMA" output.txt
    '
done
