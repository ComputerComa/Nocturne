#!/bin/sh
# Updates NOCTURNE to the version of this package and restarts it. Settings are kept.
#
#   sudo ./update.sh
here=$(dirname "$(readlink -f "$0")")
. "$here/common.sh"
load_settings
[ "$here" != "$prefix/deploy" ] || die "run the update.sh of the new release package"
"$here/install.sh"
restart_launcher
