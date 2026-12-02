# Changelog

[Español](CHANGELOG.es.md)

## Unreleased (0.3.0)

- **You see everything your partner's Hornet does, exactly as on their screen**: every slash, dash, jump and landing,
  needle effect, light, particle and flash, including what she leaves in the world (dust, sparks on walls, projectiles
  and tool effects) and the effects of crests or tools you don't have yourself. Instead of rebuilding each animation one
  by one, the mod copies whatever is being drawn, so nothing is left out, and the copies are purely visual: they can't
  hit, collide or trigger anything.
- **Tints and flashes too**: the partner's colour changes (poison on tools, flashes, any effect that recolours Hornet
  or what she creates) look the same on your screen.
- **What the world does because of your partner**: splashes and trails when they swim, dust from what they step on and
  any other effect the world creates when their Hornet touches it are seen on your screen too.
- **Every crest's own animations**: the partner's Hornet uses the exact sprites of their crest (and of wind or any other
  set the game uses), even if you don't have that crest.
- **Right from the first time**: the copies of all of Hornet's parts are prepared, a few per frame, when your partner
  enters the room, and those of what they throw are reused; so even the first slash, tool or skill of the session is
  seen complete, without stutters.
- The network protocol changes (version 2): 0.3.0 doesn't connect to earlier versions.

## Unreleased (0.2.0)

- **Separate coop worlds**, like in HKMultiplayer: multiplayer never touches your four normal saves. The host picks or
  creates a world (up to 4): a new one (classic or Steel Soul) or a copy of one of their saves, which stays as it was.
  When you join you get the host's world and enter on your own; your character (health, silk, skills, crests, tools,
  items, purchases, maps) is yours and is saved in the host's world, so you pick up where you left off. The world is
  saved at benches, when leaving and every 2 minutes; each guest's character also every 30 seconds. Every time a world
  is opened a backup is made (the last 5 are kept).
- Shared bench: sitting on the same bench, each player takes their own spot, side by side and in the same order on every
  PC (and never inside the wall). Whoever is already sitting slides over to make room as soon as someone walks up, and
  back to the middle when left alone; nobody jumps around.

## Unreleased (0.1.0)

In development, not playable yet.

- BepInEx 5 plugin with its own log (`BepInEx\SilksongCoop.log`) and a game version check: with a version other than
  1.0.30000, the mod turns itself off and the game runs normally.
- Encrypted network core (UDP, room code, X25519 + ChaCha20-Poly1305) with its tests.
- Host a game and join it by IP and room code.
- «Multiplayer» button on the title screen, in the game's own menu style: your name, host (port, with the room code hidden
  until you show it), join (address, port and room code) and leave the game. It remembers your name, port and last
  address in `BepInEx\SilksongCoop.settings.json` (never the room code).
- Partners show up in the same room: position, facing, Hornet's exact sprite at every moment, invulnerability blink and
  their name above them. They disappear when one changes rooms and show up again when they meet.
