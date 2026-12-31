# Shared by install.sh, update.sh and rollback.sh.
set -eu

prefix=/opt/nocturne
settings=/etc/nocturne/install.conf

die() { echo "error: $*" >&2; exit 1; }
[ "$(id -u)" -eq 0 ] || die "run this with sudo"

load_settings() {
    [ -r "$settings" ] || die "NOCTURNE is not installed yet, run install.sh first"
    # Written by install.sh: target_user and replaces.
    . "$settings"
    user_paths
}

user_paths() {
    home=$(getent passwd "$target_user" | cut -d: -f6)
    [ -n "$home" ] && [ -d "$home" ] || die "user $target_user has no home folder"
    [ "$(id -u "$target_user")" -ne 0 ] || die "NOCTURNE must run as a normal user"
    autostart="$home/.config/autostart"
}

# Everything inside the home folder is done as its owner, so that nothing there ends up owned by root.
as_user() { runuser -u "$target_user" -- "$@"; }

running_version() { basename "$(readlink -f "$prefix/current" 2>/dev/null || echo none)"; }

# Switches in one step, so there is never a moment without a version. $1 is the version, $2 the link.
point() {
    ln -sfn "releases/$1" "$prefix/$2.new"
    mv -T "$prefix/$2.new" "$prefix/$2"
}

# The session script starts the launcher again, which then is the new version.
restart_launcher() {
    if pkill -TERM -u "$target_user" -x nocturne; then echo "Restarted NOCTURNE"
    else echo "NOCTURNE is not running, it starts with the next login of $target_user"; fi
}
