# Dungeon Keeper 2 – 64-bit edition (DK2-64)

A fan project that runs **Dungeon Keeper 2** (Bullfrog, 1999) as a native 64-bit Windows program, with a modern
renderer, 4K and high refresh rates, optional HD textures and easy online play.

**You need your own copy of Dungeon Keeper 2 from GOG (version 1.7).** Nothing from the original game is included
here: the installer finds your GOG copy and uses its files.

> **Made with AI, openly.** This port was built by one fan working with an AI coding assistant. The game's original
> 32-bit program was translated, function by function, into 64-bit code with the help of AI tools, then tested and
> fixed game after game. The installer and launcher in this repository were written the same way. Bugs are likely:
> please report them in the Issues tab.

## What it does

- **Native 64-bit engine.** The game runs as a 64-bit program, with the same game rules as the original
  ("Legacy" rules are on by default, so saves, campaign and multiplayer behave like the 1999 game).
- **Modern renderer.** Direct3D 11, 4K, up to 240 fps, a true borderless window with instant Alt+Tab, anti-aliasing.
- **HD textures (optional).** A 2048 or 1024 texture pack can be installed next to the game; the original textures
  are always available.
- **Lighting.** Spells, torches and lava light up the dungeon.
- **Interface fixes for wide screens.** The minimap and its buttons are clickable where they are drawn.
- **Multiplayer.** Host / Join with an invitation code (private network through ZeroTier), local network, and
  **NukemNet**: the launcher adds the game to NukemNet by itself and has a NUKEMNET button that opens a ready
  Host Game form.
- **Extras.** A playable Human faction in skirmish, an improved computer player, mouse-wheel zoom.
- **One installer, one launcher.** It finds the game, installs, keeps your saves on update, and checks for updates.

## Install

1. Download `DK2-64-Setup.exe` from the [Releases](../../releases) page.
2. Run it and click **INSTALL**. Windows may ask once to let the game through the firewall: say yes.
3. Click **PLAY**, or use the "Dungeon Keeper 2 - 64 bits" shortcut. Do not run `DKII.EXE` or `DKII-DX.exe`: they are the original 32-bit game.

HD textures (optional, about 2 to 8 GB): download the `Textures-HD` files from the [2.1.1 release](../../releases/tag/v2.1.1) and put them in the same folder as `DK2-64-Setup.exe` before running it. `Textures-HD-1024.dk2pack` is enough for graphics cards with less than 8 GB of memory; for HD 2048 add the three `Textures-HD-2048-part` files. Without them, the game uses its original textures.

Nothing is changed in your original Dungeon Keeper 2 folder: the setup only adds a "Dungeon Keeper 2 - 64 bits" shortcut there. The game uses the language of your GOG copy.

## Updates and privacy

When the launcher starts, it asks this repository's public release list whether a newer version exists. If there is
one, an **UPDATE** button appears. The downloaded installer is run only if its digital signature matches the key
built into the launcher.

- **No account, no login, no password** is needed or stored.
- **No personal data is sent**: the only request is the public list of releases, with the name "DK2-64-Launcher".
- Your player name and settings stay on your PC.

## Security

- Updates are signed: a modified or fake installer is refused.
- When you host through NukemNet, only the players of your room can reach your game.
- The game checks every network packet before using it; malformed packets are dropped.
- No third-party website is asked for your IP address.

Found a security problem? Please open an issue without the details and ask for a private contact.

## What is in this repository

| Folder | Content |
|---|---|
| `launcher/src` | The installer and launcher (one program, C#, .NET Framework 4) including the update check |
| `launcher/helper` | The small program that starts the game, multiplayer setup (LAN, ZeroTier) |
| `launcher/overlay` | The in-game overlay and creature list |
| `nukemnet` | NukemNet registration and the network bridge used by NukemNet rooms |

The 64-bit engine itself is distributed only as a compiled file inside the installer.

## Credits

- **Dungeon Keeper 2** © 1999 Bullfrog Productions / Electronic Arts. All rights reserved to their respective owners.
- **Flame** by DiaLight (github.com/DiaLight/Flame), the community patch this port builds on.
- **NukemNet** (nukemnet.com) for online play, **ZeroTier** for private networks.
- The Dungeon Keeper community, who keeps this game alive.

This is an unofficial, non-commercial fan project. It is not affiliated with or endorsed by Electronic Arts, Bullfrog
or GOG. It requires a legally owned copy of the game.
