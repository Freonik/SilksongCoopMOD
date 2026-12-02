# Security · Seguridad

[English](#english) · [Español](#español)

## English

### How to report a security problem

If you find a security flaw (for example, a way to join a game without the code, to read or change what is sent, to
make another player's game run something or write files outside its folder, or to crash their game over the network),
**do not post it in an *issue***. Use GitHub's private report:

1. The repository's **Security** tab.
2. **Report a vulnerability**.
3. Describe what happens, how to reproduce it and with which mod version.

Only the author will see it.

### Supported versions

Only the latest version published in *Releases* receives fixes.

### What the mod protects

- Only someone who knows the game's **code** can join it (generated at random with a cryptographic generator).
- Everything sent is **encrypted and authenticated** (X25519, HKDF-SHA256 and ChaCha20-Poly1305 on every packet);
  altered or replayed packets are discarded.
- The mod has no servers of its own and never opens ports on your router: the connection goes directly between the PCs.
- What arrives from other players is checked before it is used (sizes, ranges, texts).
- The mod sends other players only the state of the game: nothing that identifies you (no PC or user name, no paths,
  no hardware data). Its log does not contain them either.

## Español

### Cómo avisar de un problema de seguridad

Si encuentras un fallo de seguridad (por ejemplo, una forma de entrar en una partida sin el código, de leer o cambiar lo
que se envía, de hacer que el juego de otro ejecute algo o escriba archivos fuera de su carpeta, o de cerrarle el juego
por la red), **no lo pongas en un *issue***. Usa el aviso privado de GitHub:

1. La pestaña **Security** del repositorio.
2. **Report a vulnerability**.
3. Cuenta qué pasa, cómo repetirlo y con qué versión del mod.

Solo lo verá el autor.

### Versiones con soporte

Solo la última versión publicada en *Releases* recibe arreglos.

### Qué protege el mod

- Solo puede entrar quien conoce el **código** de la partida (generado al azar con un generador criptográfico).
- Todo lo que se envía va **cifrado y autenticado** (X25519, HKDF-SHA256 y ChaCha20-Poly1305 en cada paquete); los
  paquetes alterados o repetidos se descartan.
- El mod no tiene servidores propios y nunca abre puertos en tu router: la conexión va directa entre los PCs.
- Lo que llega de otros jugadores se comprueba antes de usarlo (tamaños, rangos, textos).
- El mod solo envía a los demás el estado de la partida: nada que te identifique (ni nombre del PC o del usuario, ni
  rutas, ni datos del hardware). Su registro tampoco los guarda.
