# Media Launcher

A full-screen home screen for a media center PC, written in C# with Avalonia. It opens Jellyfin,
YouTube and Navidrome, controls the TCL TV over RS232, and appears in Home Assistant as one device
through MQTT discovery.

Tested on a virtual 1080p screen with real Mosquitto and Home Assistant 2026.12.3, a simulated TV and
stand-in web pages for the apps. Not tested yet: the M710q, the real TV, sleep and wake, and the real
Jellyfin and YouTube apps.

## Install (Debian 13)

Start from a Debian install without a desktop, logged in as the user that will run the launcher.

    sudo apt install xserver-xorg openbox lightdm flatpak chromium playerctl pipewire-audio \
        libicu76 libice6 libsm6 libfontconfig1
    sudo flatpak remote-add --if-not-exists flathub https://dl.flathub.org/repo/flathub.flatpakrepo
    sudo flatpak install flathub org.jellyfin.JellyfinDesktop rocks.shy.VacuumTube

    sudo mkdir -p /opt/medialauncher
    sudo tar xzf medialauncher-linux-x64.tar.gz -C /opt/medialauncher
    sudo ln -s /opt/medialauncher/medialauncher /usr/local/bin/medialauncher
    mkdir -p ~/.config/openbox
    cp /opt/medialauncher/linux/openbox-rc.xml ~/.config/openbox/rc.xml
    cp /opt/medialauncher/linux/openbox-autostart ~/.config/openbox/autostart

    sudo usermod -aG dialout $USER        # access to the serial port
    printf '[Seat:*]\nautologin-user=%s\nautologin-session=openbox\n' $USER |
        sudo tee /etc/lightdm/lightdm.conf.d/50-medialauncher.conf

If the last command says the folder is missing, create `/etc/lightdm/lightdm.conf.d` first. Reboot, and
the launcher comes up. In Jellyfin, set the display mode to TV (Settings, Display). In each app, press F11
once if it does not open full screen.

## Settings

The first start writes `~/.config/medialauncher/config.json`. Edit it, then reboot.

- `apps`: the tiles. Replace `CHANGE-ME` in Navidrome's address with your server. `icon` is `film`, `play`,
  `music` or `app`. `keepRunning` leaves an app playing behind the home screen. `stop` is a command that
  closes it cleanly, which Flatpak apps need.
- `mqtt`: set `host`, and `username` and `password` if your broker wants them. The password is stored as
  plain text in a file only your user can read.
- `tv.enabled`: set to `true` once the serial cable works.
- `tv.mode`: `power`, or `screen` if the TV ignores power on over RS232.
- `tv.followPc`: TV on at start and wake, off at sleep and shutdown. The launcher then does the job of
  `tv.service`, so do not install both.
- `remotePower`: set to `false` to keep Home Assistant from sleeping, restarting or shutting down the PC.

## Keys

Arrows and Enter choose. Space plays or pauses, Delete closes what is running. The Home button or Super+H
returns from any app: music keeps playing, other apps close. For other remotes, bind a button to one of these:

    medialauncher home | launch jellyfin | stop | play-pause | next | previous | tv on | tv off

## Home Assistant

With the MQTT integration set up on the same broker, a device called Media PC appears by itself:

- App (choose Home, Jellyfin, YouTube or Navidrome)
- Playback (playing, paused or idle, with artist and title), Play or pause, Next, Previous
- Sleep, Restart, Shut down
- TV, TV mute, TV input, TV volume, when `tv.enabled` is on

MQTT cannot wake a PC that is asleep or off. For that, turn on Wake on LAN in the BIOS and use Home
Assistant's Wake on LAN integration.

Anyone who can publish on the broker can run these commands, so give the broker a password.

## Build

Needs the .NET 10 SDK.

    dotnet build
    dotnet run --project tests/MediaLauncher.Tests
    dotnet publish src/MediaLauncher -c Release -r linux-x64 --self-contained -p:DebugType=none -o dist/linux-x64

It also builds for `win-x64`, but the app commands in the config would need Windows ones, the keys above
need another tool, and Playback is Linux only.

`src/TclTv` is a copy of the TV library from `tv-control/csharp/TclTv`.
