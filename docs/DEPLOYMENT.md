# Installing NOCTURNE

For Debian 13 with Xorg and a desktop session that logs in by itself, such as Xfce with LightDM. The session,
display manager and boot setup are not touched. NOCTURNE runs as the desktop user, never as root.

## Install

Needs the packages `flatpak playerctl libicu76 libice6 libsm6 libfontconfig1`. Copy the release package to the
PC, then:

    tar xzf nocturne-VERSION-linux-x64.tar.gz
    cd nocturne-VERSION-linux-x64
    sudo deploy/install.sh --user USER --replaces old-launcher.desktop

- `--user`: the desktop user
- `--replaces`: that user's autostart entry of an earlier launcher. It is renamed, not deleted.
- `--config FILE`: first settings, used only if the user has none
- `--icons DIR`: pictures to copy to `~/.config/nocturne/icons`, skipping ones already there

Running it again is safe. Then log the user out and in, or restart the PC.

## Update

Unpack the new package and run:

    sudo deploy/update.sh

It remembers the choices made at install, restarts NOCTURNE and keeps the version before it.

## Roll back

    sudo /opt/nocturne/deploy/rollback.sh previous    # the NOCTURNE version before the last update
    sudo /opt/nocturne/deploy/rollback.sh replaced    # the launcher that NOCTURNE replaced

After `replaced`, log out and in. `install.sh` brings NOCTURNE back.

## What goes where

| Path | |
|---|---|
| `/opt/nocturne/releases/VERSION` | Program files, owned by root |
| `/opt/nocturne/current`, `previous` | Links to the running version and the one before |
| `/opt/nocturne/deploy` | The scripts |
| `/etc/nocturne/install.conf` | User and replaced autostart entry |
| `/usr/local/bin/nocturne` | Link to the program |
| `/usr/local/share/applications/nocturne.desktop` | Entry in the applications menu |
| `~/.config/autostart/nocturne.desktop` | Starts it with the session |
| `~/.config/nocturne/` | Settings and icons, never overwritten |
| `~/.local/share/nocturne/` | Certificate and pairings for Home Assistant, private to the user |
| `~/.local/state/nocturne/` | Logs |

## How it recovers

- An app that is missing, crashes or opens no window in time is closed, and the home screen says why.
- If NOCTURNE itself stops, `nocturne-session` starts it again. After 5 quick failures in a row it gives up and
  leaves the normal desktop.

## Why media-launch is not used

A script like that waited for a window and made it fullscreen with `wmctrl`. NOCTURNE does the same itself,
and can also cancel a start, close an app that lingers without a window, and report what went wrong.
