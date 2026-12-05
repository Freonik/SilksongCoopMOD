<div align="center">

# SilksongCoop

**A co-op mod for Hollow Knight: Silksong: play the whole world with your friends, on your local network or over the
internet.**

![Version](https://img.shields.io/badge/version-0.30.0-7fb2ff)
![Status](https://img.shields.io/badge/status-in%20development-f0a86a)
![Hollow Knight: Silksong](https://img.shields.io/badge/Silksong-1.0.30000-e8ecf3)
![Platform](https://img.shields.io/badge/platform-Windows-2f5fb3)
![Loader](https://img.shields.io/badge/BepInEx-5.4.23.6-8c8c8c)
[![Ko-fi](https://img.shields.io/badge/Ko--fi-support%20the%20project-ff5e5b?logo=ko-fi&logoColor=white)](https://ko-fi.com/yesidrobayo)
[![Discord](https://img.shields.io/badge/Discord-join%20the%20server-5865F2?logo=discord&logoColor=white)](https://discord.gg/xAa9xr9P8h)

**English** · [Español](README.es.md) · [Changelog](CHANGELOG.md)

</div>

> [!WARNING]
> **In development: not playable yet.** There is no release yet. This page describes what the mod is being built to
> do; each part will be listed in the [changelog](CHANGELOG.md) when it works in the game.

## What it will do

One player **hosts** a co-op world and their friends **join** it. Everyone plays in the same world, and everyone sees the
same thing at the same time:

- **2 to 4 players**, each one as Hornet, with their own tools, crests, silk skills, rosaries and progress.
- **You see and hear your partner** just as on their screen: every animation, effect and sound of their Hornet.
- **The host's world is the shared world:** bosses, arenas, levers, doors, rescued fleas, Bellhart and the act changes
  happen once, for everyone.
- **Enemies and bosses are synchronized**, including their attacks, projectiles and drops.
- **Wishes are shared:** one player accepts a wish and the whole group has it. Hunt wishes count every player's kills,
  and everyone gets the reward.
- **Falling is not the end:** a downed player waits for a friend to lift them up.
- **Minigames together** where the game allows it, with each player keeping their own score and prize.
- **Nobody is moved without asking:** travelling or entering a cutscene with the group is always an offer.
- **Cloak colors and skins** that the other players can see.
- **Partners and their markers on the map, chat with Enter and quick messages** ("Over here!", "Get it!", "Help!", "Wait!") with marks everyone sees.
- **"Multiplayer" in the pause menu:** each partner's health and area, giving rosaries, going to a partner, a friendly
  duel, getting unstuck, game settings and reporting a problem.
- **Encrypted connection with a room code**, directly between the PCs. No servers of its own, no open ports.

## Skins and cloak color

Both are chosen in the pause menu, **Multiplayer → Your Hornet**. They are settings of your own PC, and everyone in the
game sees them on your Hornet.

**Cloak color.** Each press of "Cloak color" moves to the next one: red (the game's own), orange, yellow, green, teal,
blue, purple and pink. It helps to tell each other apart in a fight. With a skin on, the color also tints the skin;
choose red to see the skin exactly as it was made. "Cloak: back to the original color" goes straight back to red.

**Skins.** The mod uses the spritesheet format of the Patchwork mod, so packs made for
it work as they are:

1. Press "Open the skins folder" (it is `<game folder>\BepInEx\plugins\SilksongCoop\Skins`).
2. Make a folder there with the name of the skin, for example `Skins\MySkin`.
3. Put the full sheets inside, one folder per sprite collection, named `atlas<N>.png`, where `<N>` is the material index
   of the sheet:

   ```
   Skins\MySkin\Knight\atlas0.png ... atlas5.png
   ```

   A pack that comes with a `Spritesheets` folder can go in as it is:
   `Skins\MySkin\Spritesheets\Knight\atlas0.png`. Only the sheets you include change; the rest stays as in the game.
4. In "Your Hornet", press "Skin" until yours shows up.

If you already have Patchwork installed (`BepInEx\plugins\Patchwork`), its sheets appear as one more skin, called
"Patchwork".

- **Other players don't need to have your skin.** The mod sends it to them once when you join, and each PC keeps it in a
  cache for next time.
- If you'd rather see everyone as the normal Hornet, set "Others' skins" to No. It only changes what you see.
- Limits: up to 120 MB of images per skin (a full Hornet with the crest weapons is about 61), and each image up to 4096×4096. The HUD sheets are not sent.

## Requirements

- **Hollow Knight: Silksong 1.0.30000** on Windows. With any other version of the game, the mod turns itself off and the
  game runs normally.
- **[BepInEx](https://github.com/BepInEx/BepInEx) 5.4.23.6.** The release packages will include it.

## Log

If something goes wrong, use "Report a problem" in the game (in the "Multiplayer" menu of the title screen and of the
pause menu): it opens the [Discord server](https://discord.gg/xAa9xr9P8h) and a folder with a copy of the log. There, in
`#bug-reports`, press "Report a bug", fill in the form and attach it. If the game doesn't open, the mod writes its own
log to `<game folder>\BepInEx\SilksongCoop.log` (the previous run is kept as `SilksongCoop.prev.log`): attach that one.

## Building

You need the .NET SDK and the game installed.

1. Download the BepInEx release named in [`tools/bepinex.json`](tools/bepinex.json) from
   [its official releases](https://github.com/BepInEx/BepInEx/releases).
2. Prepare `lib/` with the game's assemblies and BepInEx (nothing from the game is committed):
   ```powershell
   powershell -ExecutionPolicy Bypass -File tools/setup-dev.ps1 -GamePath "<Silksong folder>" -BepInExZip "<BepInEx zip>"
   ```
   The script checks the zip against the SHA-256 in `tools/bepinex.json`.
3. Build: `dotnet build src/SilksongCoop/SilksongCoop.csproj -c Release`. The plugin ends up in `out/SilksongCoop`.
4. Network tests (no game needed): `dotnet run --project tests/NetTests -c Release`.

## Credits and legal

- **[Hollow Knight: Silksong](https://hollowknightsilksong.com/)** is by **Team Cherry**. This mod is an unofficial fan
  project and is not affiliated with Team Cherry. The repository contains no game files.
- Third-party components and their licenses: [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt).
- **AI disclosure:** this mod is developed with the help of AI tools.
- License: [MIT](LICENSE).

## Community

Join the **[Discord server](https://discord.gg/xAa9xr9P8h)** to ask for help, report bugs with a form, find someone to
play with and get a ping when a new version is out.

## Support the project

If you'd like to support the project: **[Ko-fi](https://ko-fi.com/yesidrobayo)**.
