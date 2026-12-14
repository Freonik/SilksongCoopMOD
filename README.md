<div align="center">

# SilksongCoop

**Co-op mod for Hollow Knight: Silksong: play the whole world with your friends, on your local network or over the
internet.**

![Version](https://img.shields.io/badge/version-0.66.0-7fb2ff)
![Status](https://img.shields.io/badge/status-beta-f0c86a)
![Hollow Knight: Silksong](https://img.shields.io/badge/Silksong-1.1.33404-e8ecf3)
![Platform](https://img.shields.io/badge/platform-Windows%20%7C%20macOS%20%7C%20Linux-2f5fb3)
![Loader](https://img.shields.io/badge/BepInEx-5.4.23.6-8c8c8c)
![Languages](https://img.shields.io/badge/languages-11-7ddc8f)
[![Ko-fi](https://img.shields.io/badge/Ko--fi-support%20the%20project-ff5e5b?logo=ko-fi&logoColor=white)](https://ko-fi.com/yesidrobayo)
[![Discord](https://img.shields.io/badge/Discord-join%20the%20server-5865F2?logo=discord&logoColor=white)](https://discord.gg/xAa9xr9P8h)

[Español](README.es.md) · **English** · [Changes per version](CHANGELOG.md)

<img src="docs/media/coop-phantom.png" alt="Two players in the same game fighting the Phantom" width="966">

<sub>Two players in the same game against the Phantom: on the left, one player's screen; on the right, the other's.
Both see the same moment, each with their own cloak and their partner's name above them. Hollow Knight: Silksong
belongs to Team Cherry.</sub>

</div>

> [!WARNING]
> **Beta version.** Every part has been tested in the game, from the host and from the guest, but it hasn't
> been played between real PCs over the internet or with four players yet (see
> [Testing status](#testing-status)). **It may have bugs.** Back up your saves before playing and, if something goes
> wrong, tell us on the [Discord server](https://discord.gg/xAa9xr9P8h) (*Multiplayer › Report a problem* guides you).

One player **hosts** a co-op world and their partners **join** through **Steam** (with an invite, no port forwarding)
or with the host's address and the game code: they share the world, see each other in real time and fight the same
enemies and bosses together. Up to 4 players, built on [BepInEx](https://github.com/BepInEx/BepInEx).

## Contents

- [Features](#features)
- [Testing status](#testing-status)
- [Install](#install)
- [How to play](#how-to-play)
- [Cloak color and skins](#cloak-color-and-skins)
- [Common problems](#common-problems)
- [Game settings](#game-settings)
- [Development](#development)
- [Credits](#credits)
- [Community](#community)
- [Support the project](#support-the-project)
- [License and contributions](#license-and-contributions)

---

## Features

- **Co-op worlds**: up to 4 worlds of their own, stored on the host's PC and separate from your normal saves. Create
  them from scratch or from one of your saves, also in Steel Soul mode.
- **Connection**: through **Steam** (invite friends, no port forwarding; the host chooses whether friends can join or
  only invited players) or by **IP** (local network or internet) with a game code. Everything is encrypted and goes
  directly between the PCs, with no servers of our own. *Recent games* keeps the last ones to rejoin in one click. If a guest's connection drops, the game
  reconnects on its own.
- **Version notices and updating from the game**: the main menu tells you when a new version is out and when the mod
  was just updated. With a new version, *Multiplayer › Update* fetches from GitHub's releases only the files that
  changed (the mod's and, if the new version ships a different one, BepInEx's); it checks the signature and each file's
  hash before changing anything, and the new version is used the next time the game opens (*Close the game* closes it
  right there). If the new version is for a different Silksong version (Steam updated the game), it asks for the
  installer instead. It is one request to GitHub's public release list when the game starts, with nothing about you;
  turn it off in *Multiplayer › Check for updates: No*, or with `CheckForUpdates` set to `false` in
  `<game folder>\BepInEx\SilksongCoop.settings.json`.
- **Everyone has their own Hornet**: their tools, crests, silk skills, rosaries, masks and spools. You see and hear
  your partner exactly as on their screen: every animation, effect and sound.
- **The host's world is everyone's**: levers, doors, shortcuts, lifts, benches, locks (everyone pays their own key),
  Bellhart and its furniture, rescued fleas, defeated bosses, memories and act changes happen once, for everyone.
  Cutscenes and bosses wait for the whole group to arrive.
- **Synced enemies and bosses**: their attacks, projectiles, black thread and loot are the same on every screen.
  Bosses take turns attacking the players near them, and their health scales with more players (configurable).
- **Group quests**: an accepted wish belongs to everyone, what anyone hunts counts, and everyone gets the reward. The
  hunter's journal counts for everyone.
- **Falling isn't the end**: a fallen player lies down and a partner gets them up by **binding** next to them. If
  everyone falls, you respawn at the bench.
- **Minigames and challenges together**: dice, flea games with a scoreboard, the boatbug's fishing game as a
  competition, races, the gallery, the maze, challenges and duels offered by NPCs (Garmond, Shakra, Pinstress).
  Needolin duet: whatever reacts to your Needolin also reacts to your partner's.
- **Nobody gets moved without asking**: travelling or entering a cutscene with the group is always an invitation.
- **In the pause menu, *Multiplayer***: each partner's health and area, give rosaries, go to them, a friendly duel,
  unstuck, match the host's level from a bench, the game settings and report a problem.
- **Quick messages and chat**: keys 1 to 4 (on a controller, L3 or R3 and the right stick) for "Here!", "Get it!",
  "Help!" and "Wait!", with markers everyone sees; **Enter** to type.
- **Partners on the map** (with the compass equipped, as in the game) and their map markers.
- **Cloak colors and skins** that others see even without having them.
- **The game's 11 languages**: the mod uses the game's language.

## Testing status

**Confirmed** (in the game, checking both players' screens, from the host and from the guest):

- Connection, co-op worlds, guest characters, joining mid-game and saving.
- Enemies in every area and enemies being handed over from one player to another.
- 37 bosses from the whole game, including Moss Mother, Bell Beast, Lace, Phantom, Trobbio and the Last Judge.
- Revive, memories, the act 3 awakening, cutscenes and endings together, quests, minigames, NPC duels, lifts, locks,
  the map, skins, host settings and the mod in all 11 languages.
- *Sea of Sorrow*: the opening, the new enemies and bosses, the pirate raid and the pirate captain's final fight, the
  airships, the submarine, the boat, the boatbug's fishing game and the rising sea.
- 3 players in the same game (HUD, revive, the travel invite, a boss and enemies only one PC has) and screen
  resolutions from 4:3 to 21:9.
- The network tests without the game (`tests/NetTests`).

**Not confirmed yet:**

- Playing between different PCs over the internet.
- Playing through Steam between two different accounts.
- A game with 4 players.
- The menus with a controller.
- A whole playthrough from start to finish.
- macOS, native Linux, Steam Deck and Linux with Proton: the packages are ready, but nobody has tried them yet.

**Known limitations:**

- A boss attacks the player whose PC moves it. It switches player by turns, only between two attacks.
- Your partner and the enemies another PC moves are drawn a few hundredths of a second in the past so they move
  smoothly.
- The mod is for Silksong 1.1.33404 (*Sea of Sorrow* with its December 14 patch) and also works with 1.1.33339. When
  Steam updates the game, the mod turns itself off and the game runs normally until there's a mod version for the new
  one.

---

## Install

> [!NOTE]
> You need **Hollow Knight: Silksong 1.1.33404 or 1.1.33339** (Sea of Sorrow; Windows, macOS or Linux). With any
> other game version the mod turns itself off and the game runs normally. Everyone in the game needs the same game
> version. Every player needs **the same version** of SilksongCoop.

**Which file to download:** on the [*Releases*](../../releases) page, under *Assets*, download **only one zip**:

| System | File |
|---|---|
| Windows | `SilksongCoop-<version>.zip` (for example `SilksongCoop-0.61.0.zip`) |
| macOS | `SilksongCoop-<version>-macOS.zip` |
| Linux and Steam Deck | `SilksongCoop-<version>-Linux.zip` |

Ignore the other files (`SilksongCoop-update-…`, `SilksongCoop-windows.dll`, `SilksongCoop-bepinex-….bin`,
`BouncyCastle…`, the `.sig` files): they're for the in-game **Update** button, which downloads them by itself.

### Windows

1. Download `SilksongCoop-<version>.zip` from the [*Releases*](../../releases) page.
2. Close the game, **extract the whole zip** and double-click **`SilksongCoop Setup.exe`**.
3. In the window that opens, check the game folder and press **Install**.
4. Start Hollow Knight: Silksong: **Multiplayer** shows up in the main menu.

Windows may warn you when opening a file downloaded from the internet: press *Run* (or *More info › Run anyway*). The
installer is open source: its code is in [`tools/installer/launcher`](tools/installer/launcher). If you'd rather not
use it, install by hand (below).

<details>
<summary><b>What the installer does</b></summary>

- Finds the game folder (Steam, its libraries and the usual paths); if it can't, use *Browse…*.
- Checks that the game is closed and that the package is complete (`SHA256SUMS.txt`).
- Installs **BepInEx 5.4.23.6** (the official, unmodified release) if you don't have it. If you already have BepInEx 5,
  it leaves it as it is.
- Copies the mod to `BepInEx\plugins\SilksongCoop` and checks what it copied. Installing a newer version on top is an
  update; your skins are left alone.
- **Uninstall** removes the mod, and BepInEx only if the installer put it there and no other mods are left. Your co-op
  worlds, saves and skins are left alone.

</details>

**Manual install:** copy the contents of the zip's `files` folder into the game folder (next to
`Hollow Knight Silksong.exe`). To remove it, delete `BepInEx\plugins\SilksongCoop`; if you don't use other BepInEx
mods, also delete `BepInEx`, `winhttp.dll`, `doorstop_config.ini`, `.doorstop_version` and `changelog.txt`. The
package's `README.txt` explains it step by step.

### macOS

1. Download `SilksongCoop-<version>-macOS.zip` from the [*Releases*](../../releases) page.
2. Close the game, unzip it and double-click **`Install SilksongCoop.command`**. If macOS blocks it: *System
   Settings › Privacy & Security › Open Anyway*. A Terminal window installs the mod next to the game's `.app`.
3. Only once, in Steam: *Hollow Knight: Silksong › Properties › General › Launch options*, type
   `./run_bepinex.sh %command%` (the installer already copied it for you).
4. Start the game from Steam: **Multiplayer** shows up in the main menu.

### Linux and Steam Deck

1. Download `SilksongCoop-<version>-Linux.zip` from the [*Releases*](../../releases) page (on Steam Deck, in desktop
   mode).
2. Close the game, unzip it, open a terminal in that folder and run `bash install.sh`.
3. Only once, in Steam: set the game's launch options to `./run_bepinex.sh %command%`.
4. Start the game from Steam (Steam Deck's game mode works too).

**With Proton** (*Properties › Compatibility*) the game that runs is the Windows one: copy the contents of the Windows
zip's `files` folder into the game folder and set the launch options to `WINEDLLOVERRIDES="winhttp=n,b" %command%`.

The macOS and Linux packages carry the official BepInEx release for each system. The installer is a short script you
can read ([`tools/installer/unix/install.sh`](tools/installer/unix/install.sh)); `--uninstall` removes the mod, and the
package's `README.txt` explains the manual install. Nobody has tried them on a real Mac or Linux PC yet: if something
goes wrong, report it on Discord with your log.

## How to play

1. **Host**: main menu › *Multiplayer* › *Host a game* › *New world* (or pick one) › *Create*. With Steam, your friends
   can already join; to invite someone: *Pause › Multiplayer › Invite via Steam*. By IP, share your **address**, the
   **port** (26960) and the **code** shown on screen (also in *Pause › Multiplayer*).
   Choosing a world opens the **waiting room**: you see the code, adjust the game options and who is ready, and press
   *Start* when everyone is in. Everyone loads together and appears beside you.
2. **Guest through Steam**: accept the invite or press *Join game* in the Steam friends list. Also from
   *Multiplayer › Join a game › Steam friends*.
3. **Guest by IP**: main menu › *Multiplayer* › *Join a game*, with the address, port and code (*Paste address and
   code* pastes them in one go). Next time, from *Recent games*. You enter the waiting room: press *I'm ready* and
   wait for the host to start.
4. **Over the internet by IP**: both use the same virtual LAN program (Radmin VPN, ZeroTier or Tailscale) and the guest
   joins with the IP it gives the host. Don't forward ports on your router. Through Steam or at home nothing is needed.

## Cloak color and skins

Both are chosen in *Pause › Multiplayer › Your Hornet*. They're settings of your PC, and everyone in the game sees them
on your Hornet.

**Cloak color.** Each press of *Cloak color* moves to the next one: red (the game's), orange, yellow, green, turquoise,
blue, purple and pink. *Tone* makes it lighter or darker. With a skin on, the color also tints the skin; choose red to
see it as it was made. *Cloak: back to the original color* goes back to red at once.

**Skins.** The mod uses the sheet format of the Patchwork mod, so packs made for it work as they are:

1. Press *Open the skins folder* (it's `<game folder>\BepInEx\plugins\SilksongCoop\Skins`).
2. Create a folder inside with the skin's name, for example `Skins\MySkin`.
3. Put the full sheets inside, one folder per sprite collection, named `atlas<N>.png`, where `<N>` is the sheet's
   material number:

   ```
   Skins\MySkin\Knight\atlas0.png ... atlas5.png
   ```

   Copy every folder the pack comes with: `Knight` (most of Hornet), the crest weapons (`Hornet CrestWeapon …`) and
   `HUD Cln` (the masks and silk). A pack that comes with a `Spritesheets` folder works as it is too
   (`Skins\MySkin\Spritesheets\Knight\atlas0.png`), even inside its own folders
   (`Skins\MySkin\plugins\Patchwork\Spritesheets\…`). Only the sheets you add change; the rest stays as in the game.
4. Press *Skin* until yours shows up.

If you already have Patchwork installed (`BepInEx\plugins\Patchwork`), its sheets show up as one more skin, called
"Patchwork".

- **Others don't need to have your skin.** The mod sends it once when joining, and each PC keeps it for next time.
- If you'd rather see everyone as the normal Hornet, set *Others' skins* to *No*. It only changes what you see.
- **Only you see your skinned HUD**: it isn't sent to the others.
- Size: any. The others get all of it, in parts: `Knight` (most of Hornet) first, then the rest. Each PC keeps it on
  disk and shows what fits in its graphics card, body first; whatever doesn't fit looks like the normal Hornet there.
  A full Hornet with the weapons weighs about 61 MB; a very big skin takes a while to reach them the first time (about
  2 minutes for 800 MB on a local network, more over the Internet), and it goes as fast as the connection allows without
  slowing the game. Each image up to 4096×4096. If the button says *(couldn't be read)*, the reason is in `SilksongCoop.log`.

---

## Common problems

| What happens | What to do |
|---|---|
| **Multiplayer** doesn't show up in the menu | Check that the game is version 1.1.33404 (or 1.1.33339) and reinstall. On macOS and Linux, check the Steam launch options (`./run_bepinex.sh %command%`). If it still doesn't show up, report it on Discord with your `SilksongCoop.log`. |
| The guest can't join | Both need **the same version** of the mod. By IP: address, port and code typed correctly and, over the internet, both on the same virtual LAN program (or Steam, which needs nothing). |
| The connection drops | VPNs and weak Wi-Fi often drop; try a cable or Steam. Both logs say when the connection stopped arriving and why. |
| Something differs between PCs (an enemy, a door, an item) | The mod compares the games every few seconds and corrects them with the host's. If it keeps happening, send both logs. |
| Lag or stutter | Wi-Fi and VPNs are the usual cause: try a cable, or Steam. Close whatever uses a lot of CPU or graphics card (other games, recording, a browser playing video). `SilksongCoop.log` notes the ping and the stutters ("The game was stopped…", "The mod took … ms"): send it if it keeps happening. |
| Another co-op mod (SSMP, SilklessCoop) is in the same folder | They can clash with this one. Remove it from `BepInEx\plugins` (the installer warns you if it finds one), or keep only one co-op mod installed. |
| You're stuck | *Pause › Multiplayer › Unstuck* (or *Go to them* to go to a partner). It first closes a conversation, a yes/no question or a name left on screen and gives you back control; if nothing was left open, it takes you to the last safe ground. If a conversation won't let you pause, hold pause for 3 seconds. |
| Steam updated the game | With another game version the mod turns itself off and the game runs normally. Wait for the mod version for the new one. |
| The antivirus deletes the installer | It's a false positive: the installer is open source and each release comes with the SHA-256 to check the zip. |

Problems are reported on the **[Discord server](https://discord.gg/xAa9xr9P8h)**, in `#bug-reports`. The easiest way:
**Multiplayer › Report a problem** (in the main menu or the pause menu). It opens the server and a folder with a clean
copy of your log, without your user folder, your user name or the PC's, IP addresses or game codes, ready to attach to
the form. Nothing is sent until you post it yourself. If the game doesn't start, the log is in
`<game folder>\BepInEx\SilksongCoop.log` (the previous one is `SilksongCoop.prev.log`).

---

## Game settings

The host decides them in *Pause › Multiplayer › Game settings*; they're saved in each world and guests see them right
away without being able to change them.

| Setting | Values | Default |
|---|---|---|
| Boss health | 1× · 1.25× · 1.5× · 2× · 2.5× · 3× · 4× | 1.5× |
| Enemy health | 1× · 1.25× · 1.5× · 2× | 1× |
| Same extra health for the whole party | Yes · No | Yes |
| Extra health only with a partner in the room (if the one above is No) | Yes · No | Yes |
| Damage taken | 0.5× · 1× · 1.5× · 2× | 1× |
| Revive fallen players | Yes · No | Yes |
| Time to revive | Like the bind · 2 s · 3 s · 5 s | Like the bind |
| Silk to revive | 3 · 6 · 9 | 6 |
| Health on getting up | 1 · 2 · 3 · All | 1 |
| Invulnerable after getting up | 1 · 2 · 3 · 5 s | 2 s |
| Benches revive fallen players | Yes · No | Yes |
| Respawn with the host (when everyone falls) | Yes · No | Yes |
| Group capture | Yes · No | Yes |
| Names · Partner health · Arrows to partners · Notices · Boss bar | Yes · No | Yes |
| Enemy bars | Yes · No | No |
| Show partners on the map · Show partners' map markers | Yes · No | Yes |
| Partners on the map without a compass | Yes · No | No |
| Shared map (with No, each player has their own map) | Yes · No | Yes |
| Travel together | Yes · No | Yes |
| Rosary gifts · Go to a partner · Match the host's level | Yes · No | Yes |
| Pause stops the game (with No, opening the pause menu doesn't protect you in combat) | Yes · No | No |

Boss and enemy health is the extra health with one partner: each additional partner adds the same again. With *Same
extra health for the whole party* (the default) every player counts, wherever they are; if you turn it off, only the
partners in your room count.

---

## Development

You need the .NET SDK and the game installed.

1. Download the BepInEx version named in [`tools/bepinex.json`](tools/bepinex.json) from
   [its official releases](https://github.com/BepInEx/BepInEx/releases).
2. Prepare `lib/` with the game and BepInEx assemblies (nothing from the game goes into the repository):
   ```powershell
   powershell -ExecutionPolicy Bypass -File tools/setup-dev.ps1 -GamePath "<Silksong folder>" -BepInExZip "<BepInEx zip>"
   ```
   The script checks the zip against the SHA-256 in `tools/bepinex.json`.
3. Build: `dotnet build src/SilksongCoop/SilksongCoop.csproj -c Release`. The plugin ends up in `out/SilksongCoop`.
4. Network tests (without the game): `dotnet run --project tests/NetTests -c Release`.
5. Player package: `bash tools/package.sh <BepInEx zip>` leaves `out/package/SilksongCoop-<version>.zip` and its
   SHA-256. With the Linux and macOS BepInEx releases as well (`bash tools/package.sh <Windows zip> <Linux zip>
   <macOS zip>`, also pinned in `tools/bepinex.json`) it also leaves `-Linux.zip` and `-macOS.zip`. The files for the
   in-game *Update* button (`tools/make-update.py`, one manifest per system) go to `out/package/SilksongCoop-<version>-update`;
   each manifest is signed with the release key, which is not in this repository, and the mod only accepts it signed.

## Credits

- **[Hollow Knight: Silksong](https://hollowknightsilksong.com/)** belongs to **Team Cherry**. This mod is an
  unofficial fan project and is not affiliated with Team Cherry. Neither the repository nor the package contain game
  files.
- **[BepInEx](https://github.com/BepInEx/BepInEx)** (MIT), the mod loader, with HarmonyX, MonoMod and Mono.Cecil (MIT)
  and UnityDoorstop (LGPL-2.1); the package includes its official, unmodified release and their licenses in `licenses/`.
- **[BouncyCastle](https://www.bouncycastle.org/)** (MIT) for encryption. Full notices in
  [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt).
- Skins compatible with the **Patchwork** format.
- **AI use:** this mod was developed with the help of artificial intelligence tools.

---

## Community

Join the **[Discord server](https://discord.gg/xAa9xr9P8h)** to get help, report bugs with a form, find people to play
with and get notified when a new version comes out.

## Support the project

SilksongCoop is free and made by one person. If you like it and want to support it, you can buy me a coffee on
**[Ko-fi](https://ko-fi.com/yesidrobayo)**. It's not required: reporting bugs with your log helps a lot too.

## License and contributions

- SilksongCoop's code is licensed under **[MIT](LICENSE)**. It's provided **as is, without any warranty**: use it at
  your own risk and back up your saves.
- **Pull requests are not accepted** (they're closed automatically). Bugs and ideas go to the
  [Discord server](https://discord.gg/xAa9xr9P8h); see [CONTRIBUTING.md](CONTRIBUTING.md).
- Security problems are reported privately: [SECURITY.md](SECURITY.md).
