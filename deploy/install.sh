#!/bin/sh
# Installs or updates NOCTURNE. Safe to run again: existing settings are never overwritten.
#
#   sudo ./install.sh --user USER [--config FILE] [--icons DIR] [--replaces NAME.desktop]
#
#   --user      the desktop user that NOCTURNE runs as
#   --config    first settings for that user, used only if there are none yet
#   --icons     a folder of pictures to copy to ~/.config/nocturne/icons, skipping ones that are there already
#   --replaces  an autostart entry of that user to turn off, such as another launcher. It is kept for rollback.sh.
here=$(dirname "$(readlink -f "$0")")
. "$here/common.sh"

target_user= config= icons= replaces=
[ -r "$settings" ] && . "$settings"
while [ $# -gt 0 ]; do
    [ $# -ge 2 ] || die "$1 needs a value"
    case $1 in
        --user) target_user=$2 ;;
        --config) config=$2 ;;
        --icons) icons=$2 ;;
        --replaces) replaces=$2 ;;
        *) die "unknown option $1" ;;
    esac
    shift 2
done
[ -n "$target_user" ] || die "--user is required"
[ -z "$config" ] || [ -r "$config" ] || die "can't read $config"
[ -z "$icons" ] || [ -d "$icons" ] || die "$icons is not a folder"
case $replaces in */*) die "--replaces takes a file name, not a path" ;; esac
user_paths

app="$here/../app"
[ -x "$app/nocturne" ] || die "no build found next to this script, use a release package"
version=$(cat "$here/../VERSION")

# 1. Program files, one folder per version.
mkdir -p "$prefix/releases" /etc/nocturne
if [ "$(running_version)" != "$version" ]; then
    rm -rf "$prefix/releases/.new"
    cp -r "$app" "$prefix/releases/.new"
    install -m 755 "$here/nocturne-session" "$prefix/releases/.new/nocturne-session"
    chown -R root:root "$prefix/releases/.new"
    chmod -R u=rwX,go=rX "$prefix/releases/.new"
    rm -rf "$prefix/releases/$version"
    mv "$prefix/releases/.new" "$prefix/releases/$version"
    old=$(running_version)
    [ -d "$prefix/releases/$old" ] && [ "$old" != none ] && point "$old" previous
    point "$version" current
fi
mkdir -p "$prefix/deploy"
for file in common.sh install.sh update.sh rollback.sh; do
    [ "$here" = "$prefix/deploy" ] || install -m 755 "$here/$file" "$prefix/deploy/$file"
done
ln -sfn "$prefix/current/nocturne" /usr/local/bin/nocturne

# Keep the running version and the one before it.
for release in "$prefix"/releases/*; do
    case $(basename "$release") in
        "$version" | "$(basename "$(readlink "$prefix/previous" 2>/dev/null || echo none)")") ;;
        *) rm -rf "$release" ;;
    esac
done

# 2. The user's settings, only if there are none. Without --config the launcher writes its own on first start.
if [ -n "$config" ] && ! as_user test -e "$home/.config/nocturne/config.json"; then
    as_user mkdir -p "$home/.config/nocturne"
    as_user sh -c 'umask 077; cat > "$1"' - "$home/.config/nocturne/config.json" < "$config"
    echo "Wrote $home/.config/nocturne/config.json"
fi

if [ -n "$icons" ]; then
    as_user mkdir -p "$home/.config/nocturne/icons"
    for icon in "$icons"/*; do
        target="$home/.config/nocturne/icons/$(basename "$icon")"
        as_user test -e "$target" || as_user sh -c 'cat > "$1"' - "$target" < "$icon"
    done
fi

# 3. Start with the desktop session, in place of the old launcher.
as_user mkdir -p "$autostart"
entry="[Desktop Entry]
Type=Application
Name=NOCTURNE
Comment=Fullscreen media launcher
Exec=$prefix/current/nocturne-session
Terminal=false
Categories=AudioVideo;"
echo "$entry" | as_user sh -c 'cat > "$1"' - "$autostart/nocturne.desktop"
# The same in the applications menu, to come back after choosing Desktop.
mkdir -p /usr/local/share/applications
echo "$entry" > /usr/local/share/applications/nocturne.desktop
if [ -n "$replaces" ] && as_user test -e "$autostart/$replaces"; then
    as_user mv "$autostart/$replaces" "$autostart/$replaces.replaced-by-nocturne"
    echo "Turned off the autostart entry $replaces"
fi

printf 'target_user=%s\nreplaces=%s\n' "$target_user" "$replaces" > "$settings"
echo "NOCTURNE $version is installed for $target_user"
