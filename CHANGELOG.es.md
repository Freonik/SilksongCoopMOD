# Registro de cambios

[English](CHANGELOG.md)

## Sin publicar (0.1.0)

En desarrollo, todavía no se puede jugar.

- Plugin de BepInEx 5 con registro propio (`BepInEx\SilksongCoop.log`) y comprobación de la versión del juego: con una
  versión distinta de la 1.0.30000, el mod se apaga solo y el juego funciona normal.
- Núcleo de red cifrado (UDP, código de partida, X25519 + ChaCha20-Poly1305) con sus pruebas.
- Abrir una partida y unirse a ella por IP y código.
- Botón «Multijugador» en el título, con el aspecto de los menús del juego: tu nombre, hostear (puerto, con el código
  oculto hasta que lo muestres), unirse (dirección, puerto y código) y salir de la partida. Recuerda tu nombre, el puerto
  y la última dirección en `BepInEx\SilksongCoop.settings.json` (nunca el código). Por ahora, tras hostear o unirse
  vuelves al menú principal y entras a tu partida con «Iniciar partida» como siempre.
- Los compañeros se ven en la misma sala: posición, dirección, sprite exacto de Hornet en cada momento, parpadeo de
  invulnerabilidad y su nombre encima. Al cambiar de sala dejan de verse y se vuelven a ver al juntarse.
