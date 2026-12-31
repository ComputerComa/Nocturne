#!/bin/sh
# Goes back, either to the version before the last update or to the launcher that NOCTURNE replaced.
#
#   sudo ./rollback.sh previous   switch to the previous NOCTURNE version and restart it
#   sudo ./rollback.sh replaced   stop NOCTURNE and let the old launcher start at the next login
#
# To return to NOCTURNE after "replaced", run install.sh again. Both leave the settings alone.
here=$(dirname "$(readlink -f "$0")")
. "$here/common.sh"
load_settings

case ${1:-} in
    previous)
        before=$(basename "$(readlink "$prefix/previous" 2>/dev/null || true)")
        [ -n "$before" ] && [ -d "$prefix/releases/$before" ] || die "there is no previous version"
        now=$(running_version)
        point "$before" current
        point "$now" previous
        echo "Switched from $now to $before"
        restart_launcher
        ;;
    replaced)
        as_user rm -f "$autostart/nocturne.desktop"
        if [ -n "$replaces" ] && as_user test -e "$autostart/$replaces.replaced-by-nocturne"; then
            as_user mv "$autostart/$replaces.replaced-by-nocturne" "$autostart/$replaces"
            echo "Turned on the autostart entry $replaces"
        fi
        pkill -TERM -u "$target_user" -f "$prefix/current/nocturne-session" || true
        pkill -TERM -u "$target_user" -x nocturne || true
        echo "NOCTURNE no longer starts. Log $target_user out and in, or restart the PC."
        ;;
    *) die "say what to go back to: previous or replaced" ;;
esac
