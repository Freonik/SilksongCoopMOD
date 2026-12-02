# Changelog

[Español](CHANGELOG.es.md)

## Unreleased (0.1.0)

In development, not playable yet.

- BepInEx 5 plugin with its own log (`BepInEx\SilksongCoop.log`) and a game version check: with a version other than
  1.0.30000, the mod turns itself off and the game runs normally.
- Encrypted network core (UDP, room code, X25519 + ChaCha20-Poly1305) with its tests.
