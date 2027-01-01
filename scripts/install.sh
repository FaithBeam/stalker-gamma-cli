#!/bin/sh
# Downloads the latest stalker-gamma for this computer, creates a profile and runs full-install.
# With --update, it updates an install instead. For Linux and macOS. On Windows, use install.ps1.
set -eu

REPO=FaithBeam/stalker-gamma-cli

usage() {
    cat <<'EOF'
Usage: install.sh [options] [-- full-install or update apply options]

Downloads stalker-gamma, creates a profile and runs full-install, which needs about 150 GB.
With --update, it runs update apply on the install in --dir instead.

Options:
  --dir <path>             Where to install. Anomaly, GAMMA, the cache and stalker-gamma each get a
                           folder in it. [Default: ~/gamma]
  --name <name>            The name of the profile to create [Default: gamma]
  --download-threads <n>   How many addons to download and extract at the same time [Default: 4]
                           For a profile that's already there, this changes its setting.
  --update                 Update stalker-gamma and GAMMA, keeping user.ltx and the MCM settings
  --version <version>      The stalker-gamma release to download, e.g. 1.52.0 [Default: the latest]
  -y, --yes                Don't ask before installing
  -h, --help               Show this help

Example: install.sh --dir /games/gamma -- --use-anomaly-mirror --use-git-repo-mirror
EOF
}

fail() {
    echo "Error: $*" >&2
    exit 1
}

# --option needs a value
need_value() {
    [ "$1" -ge 2 ] || fail "$2 needs a value"
}

# Prints the arguments so they can be pasted into a shell
quote() {
    for arg in "$@"; do
        case $arg in
            '' | *[!A-Za-z0-9_./:=@%+,-]*)
                printf " '%s'" "$(printf '%s\n' "$arg" | sed "s/'/'\\\\''/g")"
                ;;
            *) printf ' %s' "$arg" ;;
        esac
    done
}

# Says what to do after the install or update failed or was cancelled, with the CLI's arguments
explain_resume() {
    resume=--resume
    for arg in "$@"; do
        if [ "$arg" = --resume ]; then resume=; fi
    done
    if $update; then what=update; else what=install; fi
    if $cancelled; then
        reason="The $what was cancelled, so GAMMA isn't ready to play."
    else
        reason="The $what failed, so GAMMA isn't ready to play. The error is above."
    fi
    cat >&2 <<EOF

======================================================================
$reason

To continue where it stopped, run this command:

  ${APPIMAGE_EXTRACT_AND_RUN:+APPIMAGE_EXTRACT_AND_RUN=1 }"$cli"$(quote "$@" ${resume:+"$resume"})

Running the install script again starts from the beginning instead.
If it keeps failing, see https://github.com/$REPO/wiki/Troubleshooting
======================================================================
EOF
}

sha256() {
    if command -v sha256sum >/dev/null 2>&1; then
        sha256sum "$1" | cut -d ' ' -f 1
    else
        shasum -a 256 "$1" | cut -d ' ' -f 1
    fi
}

get_asset() {
    arch=$(uname -m)
    case $(uname -s) in
        Darwin)
            # uname says x86_64 in a terminal that runs under Rosetta
            if [ "$(sysctl -n hw.optional.arm64 2>/dev/null || true)" = 1 ]; then
                arch=arm64
            fi
            os=mac ext=tar.gz
            ;;
        Linux) os=linux ext=AppImage ;;
        *) fail "$(uname -s) isn't supported by this script. On Windows, use install.ps1" ;;
    esac
    case $arch in
        x86_64 | amd64) arch=x64 ;;
        arm64 | aarch64) arch=arm64 ;;
        *) fail "There's no stalker-gamma for $arch" ;;
    esac
    echo "stalker-gamma+$os.$arch.$ext"
}

# Downloads into $cli_dir and sets $cli to the executable
download_cli() {
    asset=$(get_asset)
    if [ -n "$version" ]; then
        api=https://api.github.com/repos/$REPO/releases/tags/$version
    else
        api=https://api.github.com/repos/$REPO/releases/latest
    fi
    # GitHub allows few requests without a token from an address many share, e.g. in CI
    release=$(curl -fsSL ${GITHUB_TOKEN:+-H "Authorization: Bearer $GITHUB_TOKEN"} "$api") ||
        fail "Couldn't get stalker-gamma's release from GitHub: $api. Check your connection and run the script again"
    tag=$(printf '%s\n' "$release" | sed -n 's/^  "tag_name": "\(.*\)",*$/\1/p')
    # the digest that comes after the file's name
    expected=$(printf '%s\n' "$release" | awk -v name="\"name\": \"$asset\"" '
        index($0, name) { found = 1 }
        found && /"digest": "sha256:/ { gsub(/.*sha256:|".*/, ""); print; exit }')
    if [ -z "$tag" ] || [ -z "$expected" ]; then
        fail "The release has no $asset: $api"
    fi

    echo "Downloading stalker-gamma $tag ($asset)"
    mkdir -p "$cli_dir"
    download=$cli_dir/.download
    trap 'rm -f "$download"' EXIT
    url=https://github.com/$REPO/releases/download/$tag/$(printf %s "$asset" | sed 's/+/%2B/g')
    # some versions of curl succeed on an error that --retry doesn't retry, without writing the file
    if ! curl -fL --retry 3 --progress-bar -o "$download" "$url" || [ ! -s "$download" ]; then
        fail "Couldn't download $url. Check your connection and run the script again"
    fi
    [ "$(sha256 "$download")" = "$expected" ] ||
        fail "The downloaded $asset doesn't match the SHA-256 GitHub has for it, try again"

    cli=$cli_dir/stalker-gamma
    case $asset in
        *.tar.gz) tar -xzf "$download" -C "$cli_dir" ;;
        *) mv -f "$download" "$cli" ;;
    esac
    chmod +x "$cli"
    # AppImages are mounted with FUSE. Without it, they can extract themselves instead.
    if [ "$(uname -s)" = Linux ] && ! "$cli" --version >/dev/null 2>&1; then
        export APPIMAGE_EXTRACT_AND_RUN=1
    fi
    "$cli" --version >/dev/null || fail "$cli doesn't run on this computer"
}

# Creates the profile, except for an update, which needs one. One that's already there is only used if it's for the same folder.
create_profile() {
    profiles=$("$cli" config list) || fail "Couldn't list the profiles: $profiles"
    if ! printf '%s\n' "$profiles" | sed 's/^-> //; s/^ *//' | grep -Fxq -- "$name"; then
        if $update; then
            fail "There's no profile named $name to update. Choose the install's with --name"
        fi
        "$cli" config create --name "$name" --anomaly "$dir/anomaly" --gamma "$dir/gamma" \
            --cache "$dir/cache" --download-threads "${threads:-4}"
        return
    fi

    active=$(printf '%s\n' "$profiles" | sed -n 's/^-> //p')
    "$cli" config use "$name" >/dev/null
    info=$("$cli" config info | sed 's/^ *//')
    if ! printf '%s\n' "$info" | grep -Fxq -- "Anomaly: $dir/anomaly" ||
        ! printf '%s\n' "$info" | grep -Fxq -- "Gamma: $dir/gamma"; then
        [ -z "$active" ] || "$cli" config use "$active" >/dev/null
        echo "Error: There's already a profile named $name for another folder:" >&2
        printf '%s\n' "$info" | grep -E '^(Anomaly|Gamma): ' | sed 's/^/  /' >&2
        if $update; then
            fail "Choose that install's folder with --dir, or the name of the profile for $dir with --name"
        fi
        # a command that also works for those who ran the script with curl | sh
        cat >&2 <<EOF

That install wasn't changed. To install into $dir as well, use another profile name:

  curl -fsSL https://raw.githubusercontent.com/$REPO/master/scripts/install.sh | sh -s --$(quote --name "$name-2" --dir "$dir")

Add any other options you used.
EOF
        exit 1
    fi
    echo "Using the profile $name, which is already there"
    if [ -n "$threads" ]; then
        "$cli" config set downloadthreads "$threads" || fail "Couldn't change the profile's download threads"
    fi
}

# Everything is in a function so nothing runs if the download of this script is cut off
main() {
    dir=$HOME/gamma
    name=gamma
    threads=
    version=
    yes=false
    update=false
    while [ $# -gt 0 ]; do
        case $1 in
            --dir) need_value $# "$1"; dir=$2; shift 2 ;;
            --name) need_value $# "$1"; name=$2; shift 2 ;;
            --download-threads) need_value $# "$1"; threads=$2; shift 2 ;;
            --version) need_value $# "$1"; version=$2; shift 2 ;;
            --update) update=true; shift ;;
            -y | --yes) yes=true; shift ;;
            -h | --help) usage; exit ;;
            --) shift; break ;;
            *) usage >&2; fail "Unknown option $1. Put full-install's or update apply's options after --" ;;
        esac
    done
    case $dir in
        /*) ;;
        *) dir=$PWD/$dir ;;
    esac
    dir=${dir%/}
    command -v curl >/dev/null 2>&1 || fail "curl isn't installed"

    if $update; then
        if [ ! -d "$dir/anomaly" ] || [ ! -d "$dir/gamma" ]; then
            fail "GAMMA isn't installed in $dir. Choose the install's folder with --dir"
        fi
        echo "This updates stalker-gamma and GAMMA in $dir"
        set -- update apply --preserve-user-settings --preserve-mcm-settings "$@"
    else
        # the closest folder that exists already
        existing=$dir
        while [ ! -d "$existing" ]; do existing=$(dirname "$existing"); done
        free=$(($(df -Pk "$existing" | awk 'NR == 2 { print $4 }') / 1000000))
        echo "This installs Anomaly and GAMMA into $dir"
        echo "It needs about 150 GB, $free GB is free."
        if [ -d "$dir/anomaly" ] && [ -d "$dir/gamma" ]; then
            echo "Warning: GAMMA is already in this folder. Installing it again resets user.ltx and the MCM settings."
            echo "To keep them, use --update, or put --preserve-user-settings --preserve-mcm-settings after --"
        fi
        set -- full-install "$@"
    fi
    if ! $yes; then
        # stdin is the script itself with curl | sh
        # in a subshell, since dash exits when a redirection of : fails
        (: </dev/tty) 2>/dev/null || fail "Can't ask whether to continue without a terminal, pass --yes"
        printf 'Continue? [y/N] '
        read -r answer </dev/tty
        case $answer in
            [yY] | [yY][eE][sS]) ;;
            *) echo "Nothing was changed"; exit 1 ;;
        esac
    fi

    trap 'echo; echo "Cancelled before the install or update started. To try again, run the script again." >&2; exit 130' INT
    mkdir -p "$dir"
    dir=$(cd "$dir" && pwd)
    cli_dir=$dir/stalker-gamma-cli
    download_cli
    create_profile

    # Ctrl+C also reaches the CLI, which saves its progress. The trap runs once it has exited.
    cancelled=false
    trap 'cancelled=true' INT
    status=0
    "$cli" "$@" || status=$?
    if $cancelled || [ "$status" -ne 0 ]; then
        explain_resume "$@"
        if $cancelled; then exit 130; fi
        exit 1
    fi
}

main "$@"
