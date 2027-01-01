# NOCTURNE

A fullscreen home screen for a media center PC on Linux and Xorg, written in C# with Avalonia. It opens
media apps such as Jellyfin, VacuumTube (YouTube) and Feishin (Navidrome), brings you back when they close,
and Home Assistant can show and control it.

- [Install, update, roll back](docs/DEPLOYMENT.md)

## Using it

| Key | On the home screen |
|---|---|
| Arrows, Enter | Choose and open |
| Esc | Cancel an app that is still starting |
| Space | Play or pause |
| Delete | Close the running app |
| Menu key | System menu: settings, restart, shut down, desktop |

The mouse works too, and hides when it rests. Closing an app returns to the home screen. Super+H returns from
any app: apps with `keepRunning` (music) keep playing, others close.

"Desktop" in the System menu quits NOCTURNE. Start it again from the applications menu.

From a script or another remote, as the user that runs it:

    nocturne home | launch jellyfin | stop | quit | play-pause | next | previous

## Settings

`~/.config/nocturne/config.json`, written on the first start. Restart NOCTURNE after a change
(`pkill -x nocturne`, it comes back by itself). A mistake in the file is shown on the home screen, and the
defaults are used until it is fixed.

- `apps`: the tiles.
  - `id`, `name`, `subtitle`, `color`
  - `icon`: `film`, `play`, `music`, `app` or the path of a PNG, JPG or WebP picture
  - `command` and `args`: what to run
  - `stop`: a command that ends it, needed for Flatpak apps
  - `keepRunning`: stay open behind the home screen
  - `fullscreen`: make its window fullscreen, `true` unless set
  - `startTimeout`: seconds it may take to open a window, 60 unless set
- `settingsCommand`: a program for "Settings" in the System menu, such as `xfce4-settings-manager`
- `homeKey`: `Super+H` unless set. Other programs' shortcuts are not changed.
- `sleep`: `false` hides Sleep, for a PC that must not or can't sleep
- `homeAssistant`: `enabled`, `true` unless set; `port`, 8765 unless set; `name`, what the PC is called there, its
  host name unless set. An `mqtt` section from an older version is ignored.
- `remotePower`: `false` keeps Home Assistant from restarting or shutting down the PC
- `tv`: RS232 control of TCL TEN displays, off unless `enabled` is `true`. Tested with a simulated TV only.

## Home Assistant

Install the [NOCTURNE integration](https://github.com/ComputerComa/nocturne-homeassistant) in Home Assistant. On the
TV, open System and choose "Connect Home Assistant", then add the integration with the address and code shown.

Home Assistant connects to the PC on TCP port 8765, without a broker. The connection is encrypted. A code works
once, for 5 minutes and 5 tries, and only while the TV shows it. After that Home Assistant has its own token, and
nothing else gets an answer. To disconnect everything, delete `~/.local/share/nocturne/` and restart NOCTURNE.

Volume needs `wpctl` on the PC, and playback needs `playerctl`.

## Logs

In `~/.local/state/nocturne/`: `launcher.log` for what NOCTURNE did, `apps.log` for what the apps printed.
Each keeps one older file.

## Build

Needs the .NET 10 SDK.

    dotnet build
    dotnet run --project tests/Nocturne.Tests
    deploy/package.sh        # dist/nocturne-VERSION-linux-x64.tar.gz

Raise `<Version>` in `src/Nocturne/Nocturne.csproj` before packaging an update.

| Path | |
|---|---|
| `src/Nocturne` | The launcher. `AppRunner` starts and closes apps, `Desktop` handles their windows, `Hub` runs commands, `LinkServer` talks to Home Assistant. |
| `src/TclTv` | RS232 library for the TV |
| `deploy` | Session script, install, update, rollback and packaging |
