# Registro de cambios

[English](CHANGELOG.md)

## Sin publicar (0.1.0)

En desarrollo, todavía no se puede jugar.

- Plugin de BepInEx 5 con registro propio (`BepInEx\SilksongCoop.log`) y comprobación de la versión del juego: con una
  versión distinta de la 1.0.30000, el mod se apaga solo y el juego funciona normal.
- Núcleo de red cifrado (UDP, código de partida, X25519 + ChaCha20-Poly1305) con sus pruebas.
- Abrir una partida y unirse a ella por IP y código (todavía sin menú en el juego).
- Los compañeros se ven en la misma sala: posición, dirección, sprite exacto de Hornet en cada momento, parpadeo de
  invulnerabilidad y su nombre encima. Al cambiar de sala dejan de verse y se vuelven a ver al juntarse.
