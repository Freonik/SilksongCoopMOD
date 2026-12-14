<div align="center">

# SilksongCoop

**Mod cooperativo para Hollow Knight: Silksong: juega el mundo entero con tus amigos, en red local o por internet.**

![Versión](https://img.shields.io/badge/versión-0.66.0-7fb2ff)
![Estado](https://img.shields.io/badge/estado-beta-f0c86a)
![Hollow Knight: Silksong](https://img.shields.io/badge/Silksong-1.1.33404-e8ecf3)
![Plataforma](https://img.shields.io/badge/plataforma-Windows%20%7C%20macOS%20%7C%20Linux-2f5fb3)
![Cargador](https://img.shields.io/badge/BepInEx-5.4.23.6-8c8c8c)
![Idiomas](https://img.shields.io/badge/idiomas-11-7ddc8f)
[![Ko-fi](https://img.shields.io/badge/Ko--fi-apoya%20el%20proyecto-ff5e5b?logo=ko-fi&logoColor=white)](https://ko-fi.com/yesidrobayo)
[![Discord](https://img.shields.io/badge/Discord-%C3%BAnete%20al%20servidor-5865F2?logo=discord&logoColor=white)](https://discord.gg/xAa9xr9P8h)

**Español** · [English](README.md) · [Cambios por versión](CHANGELOG.es.md)

<img src="docs/media/coop-phantom.png" alt="Dos jugadores en la misma partida peleando contra el Fantasma" width="966">

<sub>Dos jugadores en la misma partida contra el Fantasma: a la izquierda, la pantalla de uno; a la derecha, la del otro.
Los dos ven el mismo instante, cada uno con su capa y el nombre del compañero encima. Hollow Knight: Silksong es de Team
Cherry.</sub>

</div>

> [!WARNING]
> **Versión beta.** Cada parte se ha probado en el juego, desde el host y desde el invitado, pero todavía
> no se ha jugado entre PCs de verdad por internet ni con cuatro jugadores (ver
> [Estado de las pruebas](#estado-de-las-pruebas)). **Puede tener errores.** Haz una copia de tus partidas antes de
> jugar y, si algo falla, cuéntalo en el [servidor de Discord](https://discord.gg/xAa9xr9P8h) (*Multijugador ›
> Reportar un problema* te guía).

Un jugador **hostea** un mundo coop y sus compañeros **se unen** por **Steam** (con una invitación, sin abrir puertos)
o con la dirección del host y el código de la partida: comparten el mundo, se ven en tiempo real y pelean juntos contra
los mismos enemigos y jefes. Hasta 4 jugadores, sobre [BepInEx](https://github.com/BepInEx/BepInEx).

## Índice

- [Funciones](#funciones)
- [Estado de las pruebas](#estado-de-las-pruebas)
- [Instalar](#instalar)
- [Cómo jugar](#cómo-jugar)
- [Color de la capa y skins](#color-de-la-capa-y-skins)
- [Problemas frecuentes](#problemas-frecuentes)
- [Ajustes de la partida](#ajustes-de-la-partida)
- [Desarrollo](#desarrollo)
- [Créditos](#créditos)
- [Comunidad](#comunidad)
- [Apoyar el proyecto](#apoyar-el-proyecto)
- [Licencia y contribuciones](#licencia-y-contribuciones)

---

## Funciones

- **Mundos coop**: hasta 4 mundos propios, guardados en el PC del host y aparte de tus partidas normales. Se crean de
  cero o a partir de una de tus partidas, también en modo Acero.
- **Conexión**: por **Steam** (invitar amigos, sin abrir puertos; el host elige si pueden entrar sus amigos o solo los
  invitados) o por **IP** (red local o internet) con un código de partida. Todo va cifrado y directo entre los PCs, sin
  servidores propios. *Partidas recientes* guarda las últimas para volver con un clic. Si a un invitado se le corta la
  conexión, el juego vuelve a conectar solo.
- **Avisos de versión y actualizar desde el juego**: el menú principal avisa cuando hay una versión nueva y cuando el mod
  se acaba de actualizar. Con una nueva, *Multijugador › Actualizar* baja de las releases de GitHub solo los archivos que
  cambiaron (los del mod y, si la versión nueva trae otra, los de BepInEx), comprueba la firma y el hash de cada uno antes
  de tocar nada y la nueva se usa al volver a abrir el juego (*Cerrar el juego* lo cierra ahí mismo). Si la versión
  nueva es para otra versión de Silksong (Steam actualizó el juego), pide el instalador. Es una consulta a la lista
  pública de versiones de GitHub al abrir el juego, sin nada tuyo; se apaga en *Multijugador › Buscar actualizaciones:
  No*, o con `CheckForUpdates` en `false` en `<carpeta del juego>\BepInEx\SilksongCoop.settings.json`.
- **Cada uno con su Hornet**: sus herramientas, blasones, habilidades de seda, rosarios, máscaras y carretes. Ves y
  oyes a tu compañero tal como en su pantalla: cada animación, efecto y sonido.
- **El mundo del anfitrión es el de todos**: palancas, puertas, atajos, ascensores, bancos, cerraduras (cada uno paga
  su llave), Bellhart y sus muebles, pulgas rescatadas, jefes vencidos, memorias y los cambios de acto pasan una vez,
  para todos. Las escenas y los jefes esperan a que llegue todo el grupo.
- **Enemigos y jefes sincronizados**: sus ataques, proyectiles, hilo negro y botín son los mismos en todas las
  pantallas. Los jefes van atacando por turnos a los jugadores que tienen cerca, y su vida sube con más jugadores (se
  ajusta).
- **Misiones del grupo**: un deseo aceptado lo tienen todos, lo que caza cualquiera cuenta, y cada uno recibe la
  recompensa. El diario del cazador cuenta para todos.
- **Caer no es el final**: quien cae queda tendido y un compañero lo levanta usando **Enlazar** a su lado. Si caen
  todos, se reaparece en el banco.
- **Minijuegos y retos juntos**: dados, juegos de las pulgas con marcador, la pesca del insecto del bote en
  competencia, carreras, galería, laberinto, desafíos y duelos que ofrecen las NPC (Garmond, Shakra, Pinstress). Needolin a dúo: lo que reacciona a tu Needolin también
  reacciona al de tu compañero.
- **Nadie se mueve sin pedirlo**: viajar o entrar en una escena con el grupo siempre es una invitación.
- **En la pausa, *Multijugador***: la vida y la zona de cada compañero, dar rosarios, ir a su lado, un duelo amistoso,
  desatascarse, ponerse al nivel del host desde un banco, los ajustes de la partida y reportar un problema.
- **Mensajes rápidos y chat**: teclas 1 a 4 (en el mando, L3 o R3 y el stick derecho) para «¡Aquí!», «¡A por él!»,
  «¡Ayuda!» y «¡Espera!», con marcas que ven todos; **Enter** para escribir.
- **Compañeros en el mapa** (con la brújula puesta, como en el juego) y sus marcas del mapa.
- **Color de la capa y skins** que ven los demás aunque no las tengan.
- **Los 11 idiomas del juego**: el mod sale en el idioma que tenga el juego.

## Estado de las pruebas

**Confirmado** (en el juego, mirando la pantalla de los dos jugadores, desde el host y desde el invitado):

- Conexión, mundos coop, personajes de los invitados, unirse a mitad de partida y guardado.
- Enemigos de todas las zonas y los traspasos de un enemigo de un jugador a otro.
- 37 jefes de todo el juego, entre ellos Madre Musgosa, Bestia Campana, Lace, el Fantasma, Trobbio y el Último Juez.
- Revivir, memorias, despertar del acto 3, escenas y finales juntos, misiones, minijuegos, duelos de las NPC,
  ascensores, cerraduras, mapa, skins, ajustes del host y el mod en los 11 idiomas.
- *Sea of Sorrow*: el comienzo, los enemigos y jefes nuevos, el asalto y la pelea final del capitán pirata, los
  dirigibles, el submarino, la lancha, la pesca del insecto del bote y el mar que sube.
- 3 jugadores en la misma partida (HUD, revivir, la invitación a viajar, un jefe y los enemigos que solo tiene un PC) y
  resoluciones de pantalla de 4:3 a 21:9.
- Las pruebas de red sin el juego (`tests/NetTests`).

**Aún sin confirmar:**

- Jugar entre PCs distintos por internet.
- Jugar por Steam entre dos cuentas distintas.
- Una partida con 4 jugadores.
- Los menús con mando.
- Una partida entera de principio a fin.
- macOS, Linux nativo, Steam Deck y Linux con Proton: los paquetes están listos, pero nadie los ha probado todavía.

**Limitaciones conocidas:**

- El jefe ataca al jugador cuyo PC lo mueve. Cambia de jugador por turnos, solo entre dos ataques.
- El compañero y los enemigos que mueve otro PC se dibujan unas centésimas en el pasado para que se muevan suaves.
- El mod es para Silksong 1.1.33404 (la de *Sea of Sorrow* con su parche del 14 de diciembre) y también funciona con la
  1.1.33339. Cuando Steam actualiza el juego, el mod se apaga solo y el juego funciona normal hasta que sale una versión
  del mod para la nueva.

---

## Instalar

> [!NOTE]
> Necesitas **Hollow Knight: Silksong 1.1.33404 o 1.1.33339** (Sea of Sorrow; Windows, macOS o Linux). Con
> cualquier otra versión del juego el mod se apaga solo y el juego funciona normal. Todos en la partida tienen que tener
> la misma versión del juego. Todos los jugadores tienen que tener **la misma versión** de SilksongCoop.

**Qué archivo descargar:** en la página de [*Releases*](../../releases), en *Assets*, descarga **solo un zip**:

| Sistema | Archivo |
|---|---|
| Windows | `SilksongCoop-<versión>.zip` (por ejemplo `SilksongCoop-0.61.0.zip`) |
| macOS | `SilksongCoop-<versión>-macOS.zip` |
| Linux y Steam Deck | `SilksongCoop-<versión>-Linux.zip` |

Los demás archivos (`SilksongCoop-update-…`, `SilksongCoop-windows.dll`, `SilksongCoop-bepinex-….bin`,
`BouncyCastle…`, los `.sig`) son para el botón **Actualizar** del juego, que los baja solo: no hace falta tocarlos.

### Windows

1. Descarga `SilksongCoop-<versión>.zip` de la página de [*Releases*](../../releases).
2. Cierra el juego, **descomprime el zip entero** y haz doble clic en **`SilksongCoop Setup.exe`**.
3. En la ventana que se abre, comprueba la carpeta del juego y pulsa **Instalar**.
4. Abre Hollow Knight: Silksong: en el menú principal aparece **Multijugador**.

Windows puede avisar al abrir un archivo descargado de internet: pulsa *Ejecutar* (o *Más información › Ejecutar de
todas formas*). El instalador es de código abierto: su código está en
[`tools/installer/launcher`](tools/installer/launcher). Si prefieres no usarlo, instálalo a mano (más abajo).

<details>
<summary><b>Qué hace el instalador</b></summary>

- Busca la carpeta del juego (Steam, sus bibliotecas y las rutas típicas); si no la encuentra, con *Buscar…*.
- Comprueba que el juego está cerrado y que el paquete está completo (`SHA256SUMS.txt`).
- Instala **BepInEx 5.4.23.6** (la versión oficial, sin cambios) si no lo tienes. Si ya tienes un BepInEx 5, lo deja
  como está.
- Copia el mod a `BepInEx\plugins\SilksongCoop` y comprueba lo copiado. Instalar una versión nueva encima es una
  actualización; tus skins no se tocan.
- **Desinstalar** quita el mod, y BepInEx solo si lo puso el instalador y no quedan otros mods. Tus mundos coop,
  partidas y skins no se tocan.

</details>

**Instalar a mano:** copia el contenido de la carpeta `files` del zip dentro de la carpeta del juego (junto a
`Hollow Knight Silksong.exe`). Para quitarlo, borra `BepInEx\plugins\SilksongCoop`; si no usas otros mods de BepInEx,
borra también `BepInEx`, `winhttp.dll`, `doorstop_config.ini`, `.doorstop_version` y `changelog.txt`. El `LEEME.txt`
del paquete lo explica paso a paso.

### macOS

1. Descarga `SilksongCoop-<versión>-macOS.zip` de [*Releases*](../../releases).
2. Cierra el juego, descomprime el zip y haz doble clic en **`Install SilksongCoop.command`**. Si macOS no lo deja
   abrir: *Ajustes del Sistema › Privacidad y seguridad › Abrir igualmente*. Una ventana de Terminal instala el mod
   junto al `.app` del juego.
3. Una sola vez, en Steam: *Hollow Knight: Silksong › Propiedades › General › Opciones de lanzamiento*, escribe
   `./run_bepinex.sh %command%` (el instalador ya te lo deja copiado).
4. Abre el juego desde Steam: en el menú principal aparece **Multijugador**.

### Linux y Steam Deck

1. Descarga `SilksongCoop-<versión>-Linux.zip` de [*Releases*](../../releases) (en Steam Deck, en el modo escritorio).
2. Cierra el juego, descomprime el zip, abre una terminal en esa carpeta y ejecuta `bash install.sh`.
3. Una sola vez, en Steam: pon en las opciones de lanzamiento del juego `./run_bepinex.sh %command%`.
4. Abre el juego desde Steam (también desde el modo juego de Steam Deck).

**Con Proton** (*Propiedades › Compatibilidad*) el juego que corre es el de Windows: copia el contenido de la carpeta
`files` del zip de Windows en la carpeta del juego y pon en las opciones de lanzamiento
`WINEDLLOVERRIDES="winhttp=n,b" %command%`.

Los paquetes de macOS y Linux llevan la release oficial de BepInEx de cada sistema. El instalador es un script corto
que puedes leer ([`tools/installer/unix/install.sh`](tools/installer/unix/install.sh)); `--uninstall` quita el mod, y
el `LEEME.txt` del paquete explica la instalación a mano. Nadie los ha probado todavía en un Mac o un PC con Linux de
verdad: si algo falla, avísalo en Discord con tu registro.

## Cómo jugar

1. **Host**: menú principal › *Multijugador* › *Hostear una partida* › *Nuevo mundo* (o elige uno) › *Crear*. Con
   Steam, tus amigos ya pueden unirse; para invitar a alguien: *Pausa › Multijugador › Invitar por Steam*. Por IP,
   pasa tu **dirección**, el **puerto** (26960) y el **código** que sale en pantalla (también en
   *Pausa › Multijugador*).
   Al elegir un mundo se abre la **sala de espera**: ves el código, ajustas las opciones de la partida y quién está
   listo, y pulsas *Empezar* cuando estén todos. Todos cargan a la vez y aparecen a tu lado.
2. **Invitado por Steam**: acepta la invitación o pulsa *Unirse a la partida* en la lista de amigos de Steam. También
   desde *Multijugador › Unirse a una partida › Amigos de Steam*.
3. **Invitado por IP**: menú principal › *Multijugador* › *Unirse a una partida*, con la dirección, el puerto y el
   código (*Pegar dirección y código* los pega de una vez). Las siguientes veces, desde *Partidas recientes*. Entras
   en la sala de espera: pulsa *Estoy listo* y espera a que el anfitrión empiece.
4. **Por internet por IP**: los dos usan el mismo programa de red local virtual (Radmin VPN, ZeroTier o Tailscale) y el
   invitado se une con la IP que le da al host. No abras puertos en el router. Por Steam o en la misma casa no hace falta
   nada.

## Color de la capa y skins

Las dos cosas se eligen en *Pausa › Multijugador › Tu Hornet*. Son ajustes de tu PC, y todos los de la partida los ven
en tu Hornet.

**Color de la capa.** Cada vez que pulsas *Color de la capa* pasa al siguiente: rojo (el del juego), naranja,
amarillo, verde, turquesa, azul, morado y rosa. *Tono* lo hace más claro o más oscuro. Con una skin puesta, el color
también tiñe la skin; elige rojo para verla tal como se hizo. *Capa: volver al color original* vuelve al rojo de una vez.

**Skins.** El mod usa el formato de hojas del mod Patchwork, así que los packs hechos para él funcionan tal cual:

1. Pulsa *Abrir la carpeta de skins* (es `<carpeta del juego>\BepInEx\plugins\SilksongCoop\Skins`).
2. Crea dentro una carpeta con el nombre de la skin, por ejemplo `Skins\MiSkin`.
3. Pon dentro las hojas completas, una carpeta por colección de sprites, con el nombre `atlas<N>.png`, donde `<N>` es el
   número de material de la hoja:

   ```
   Skins\MiSkin\Knight\atlas0.png ... atlas5.png
   ```

   Copia todas las carpetas que traiga el pack: `Knight` (casi toda Hornet), las armas de los blasones
   (`Hornet CrestWeapon …`) y `HUD Cln` (las máscaras y la seda). Un pack que trae la carpeta `Spritesheets` también vale
   tal cual (`Skins\MiSkin\Spritesheets\Knight\atlas0.png`), aunque venga dentro de sus propias carpetas
   (`Skins\MiSkin\plugins\Patchwork\Spritesheets\…`). Solo cambian las hojas que pongas; el resto queda como en el juego.
4. Pulsa *Skin* hasta que salga la tuya.

Si ya tienes Patchwork instalado (`BepInEx\plugins\Patchwork`), sus hojas salen como una skin más, llamada «Patchwork».

- **Los demás no necesitan tener tu skin.** El mod se la manda una vez al entrar, y cada PC la guarda para la próxima.
- Si prefieres ver a todos con la Hornet normal, pon *Skins de los demás* en *No*. Solo cambia lo que ves tú.
- **El HUD con skin solo lo ves tú**: a los demás no se les envía.
- Tamaño: cualquiera. A los demás les llega entera, por partes: primero `Knight` (casi toda Hornet), después el resto.
  Cada PC la guarda en el disco y muestra lo que quepa en su tarjeta gráfica, con el cuerpo primero; lo que no cabe se
  ve allí como la Hornet normal. Una Hornet completa con las armas pesa unos 61 MB; una skin muy grande tarda en
  llegarles la primera vez (unos 2 minutos para 800 MB en red local, más por Internet), y va tan rápido como dé la
  conexión sin trabar el juego. Cada imagen, de 4096×4096 como mucho. Si el botón dice *(no se pudo leer)*, el motivo
  está en `SilksongCoop.log`.

---

## Problemas frecuentes

| Qué pasa | Qué hacer |
|---|---|
| No sale **Multijugador** en el menú | Comprueba que el juego es la versión 1.1.33404 (o la 1.1.33339) y vuelve a instalar. En macOS y Linux, revisa las opciones de lanzamiento de Steam (`./run_bepinex.sh %command%`). Si sigue sin salir, avísalo en Discord con tu `SilksongCoop.log`. |
| El invitado no puede unirse | Los dos con **la misma versión** del mod. Por IP: dirección, puerto y código bien escritos y, por internet, los dos en el mismo programa de red local virtual (o Steam, que no necesita nada). |
| Se corta la conexión | Las VPN y el Wi-Fi débil cortan a menudo; prueben por cable o por Steam. El registro de los dos dice cuándo dejó de llegar la conexión y por qué. |
| Algo distinto en cada PC (un enemigo, una puerta, un objeto) | El mod compara las partidas cada pocos segundos y corrige con lo del host. Si se repite, manda el registro de los dos. |
| Lag o tirones | Casi siempre es el Wi-Fi o la VPN: prueben por cable o por Steam. Cierra lo que gaste mucha CPU o tarjeta gráfica (otros juegos, grabar, un navegador con vídeo). `SilksongCoop.log` apunta el ping y los tirones («El juego estuvo parado…», «El mod tardó … ms»): mándalo si se repite. |
| Hay otro mod coop (SSMP, SilklessCoop) en la misma carpeta | Pueden chocar con este. Quítalo de `BepInEx\plugins` (el instalador avisa si encuentra uno) o deja un solo mod coop instalado. |
| Te quedas atascado | *Pausa › Multijugador › Desatascar* (o *Ir a su lado* para ir con un compañero). Primero cierra una charla, una pregunta de sí/no o un nombre que se quedó en pantalla y te devuelve el mando; si no había nada abierto, te lleva al último suelo seguro. Si una charla no te deja pausar, mantén la pausa 3 segundos. |
| Steam actualizó el juego | Con otra versión del juego el mod se apaga solo y el juego va normal. Espera a la versión del mod para la nueva. |
| El antivirus borra el instalador | Es un falso positivo: el instalador es de código abierto y cada release trae el SHA-256 para comprobar el zip. |

Los problemas se avisan en el **[servidor de Discord](https://discord.gg/xAa9xr9P8h)**, en `#bug-reports` (el servidor
está en inglés). Lo más fácil: **Multijugador › Reportar un problema** (en el menú principal o en la pausa). Abre el
servidor y una carpeta con una copia limpia de tu registro, sin tu carpeta de usuario, tu nombre de usuario ni el del
PC, direcciones IP ni códigos de partida, lista para adjuntarla al formulario. No se envía nada hasta que lo publiques
tú. Si el juego no abre, el registro está en `<carpeta del juego>\BepInEx\SilksongCoop.log` (el de la vez anterior,
`SilksongCoop.prev.log`).

---

## Ajustes de la partida

Los decide el host en *Pausa › Multijugador › Ajustes de la partida*, se guardan en cada mundo y los invitados los ven
al momento sin poder cambiarlos.

| Ajuste | Valores | Por defecto |
|---|---|---|
| Vida de los jefes | 1× · 1,25× · 1,5× · 2× · 2,5× · 3× · 4× | 1,5× |
| Vida de los enemigos | 1× · 1,25× · 1,5× · 2× | 1× |
| Vida extra igual para toda la partida | Sí · No | Sí |
| Más vida solo con compañero en la sala (si la de arriba está en No) | Sí · No | Sí |
| Daño recibido | 0,5× · 1× · 1,5× · 2× | 1× |
| Revivir a los caídos | Sí · No | Sí |
| Tiempo para revivir | Como Enlazar · 2 s · 3 s · 5 s | Como Enlazar |
| Seda para revivir | 3 · 6 · 9 | 6 |
| Vida al levantarse | 1 · 2 · 3 · Todas | 1 |
| Invulnerable al levantarse | 1 · 2 · 3 · 5 s | 2 s |
| El banco levanta a los caídos | Sí · No | Sí |
| Reaparecer con el host (cuando caen todos) | Sí · No | Sí |
| Captura en grupo | Sí · No | Sí |
| Nombres · Vida del compañero · Flechas hacia el compañero · Avisos · Barra del jefe | Sí · No | Sí |
| Barras de enemigos | Sí · No | No |
| Ver a los compañeros en el mapa · Ver las marcas de los compañeros | Sí · No | Sí |
| Compañeros en el mapa sin brújula | Sí · No | No |
| Mapa compartido (con No, cada jugador tiene su propio mapa) | Sí · No | Sí |
| Viajar juntos | Sí · No | Sí |
| Regalar rosarios · Ir con un compañero · Ponerse al nivel del host | Sí · No | Sí |
| La pausa para el juego (con No, abrir la pausa no te protege en combate) | Sí · No | No |

La vida de los jefes y de los enemigos es la vida extra con un compañero: cada compañero más suma lo mismo otra vez.
Con *Vida extra igual para toda la partida* (por defecto) cuentan todos los jugadores, estén donde estén; si la apagas,
cuentan solo los compañeros de tu sala.

---

## Desarrollo

Hace falta el SDK de .NET y el juego instalado.

1. Baja la versión de BepInEx que dice [`tools/bepinex.json`](tools/bepinex.json) desde
   [sus releases oficiales](https://github.com/BepInEx/BepInEx/releases).
2. Prepara `lib/` con los ensamblados del juego y BepInEx (nada del juego entra en el repositorio):
   ```powershell
   powershell -ExecutionPolicy Bypass -File tools/setup-dev.ps1 -GamePath "<carpeta de Silksong>" -BepInExZip "<zip de BepInEx>"
   ```
   El script comprueba el zip contra el SHA-256 de `tools/bepinex.json`.
3. Compila: `dotnet build src/SilksongCoop/SilksongCoop.csproj -c Release`. El plugin queda en `out/SilksongCoop`.
4. Pruebas de red (sin el juego): `dotnet run --project tests/NetTests -c Release`.
5. Paquete para jugadores: `bash tools/package.sh <zip de BepInEx>` deja `out/package/SilksongCoop-<versión>.zip` y
   su SHA-256. Con las releases de BepInEx de Linux y macOS (`bash tools/package.sh <zip de Windows> <zip de Linux>
   <zip de macOS>`, también fijadas en `tools/bepinex.json`) deja además `-Linux.zip` y `-macOS.zip`. Los archivos del
   botón *Actualizar* del juego (`tools/make-update.py`, un manifiesto por sistema) quedan en
   `out/package/SilksongCoop-<versión>-update`; cada manifiesto se firma con la clave de las releases, que no está en
   este repositorio, y el mod solo lo acepta firmado.

## Créditos

- **[Hollow Knight: Silksong](https://hollowknightsilksong.com/)** es de **Team Cherry**. Este mod es un proyecto no
  oficial de aficionados y no está afiliado a Team Cherry. Ni el repositorio ni el paquete contienen archivos del juego.
- **[BepInEx](https://github.com/BepInEx/BepInEx)** (MIT), el cargador de mods, con HarmonyX, MonoMod y Mono.Cecil (MIT)
  y UnityDoorstop (LGPL-2.1); el paquete lleva su versión oficial sin cambios y sus licencias en `licenses/`.
- **[BouncyCastle](https://www.bouncycastle.org/)** (MIT) para el cifrado. Avisos completos en
  [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt).
- Skins compatibles con el formato de **Patchwork**.
- **Uso de IA:** este mod se desarrolló con ayuda de herramientas de inteligencia artificial.

---

## Comunidad

Únete al **[servidor de Discord](https://discord.gg/xAa9xr9P8h)** para pedir ayuda, reportar fallos con un formulario,
encontrar con quién jugar y recibir un aviso cuando salga una versión nueva. El servidor está en inglés.

## Apoyar el proyecto

SilksongCoop es gratis y lo hace una sola persona. Si te gusta y quieres apoyarlo, puedes invitarme a un café en
**[Ko-fi](https://ko-fi.com/yesidrobayo)**. No es obligatorio: avisar de errores con tu registro también ayuda mucho.

## Licencia y contribuciones

- El código de SilksongCoop tiene licencia **[MIT](LICENSE)**. Se entrega **tal cual, sin ninguna garantía**: úsalo
  bajo tu propia responsabilidad y haz copia de tus partidas.
- **No se aceptan *pull requests*** (se cierran automáticamente). Los errores y las ideas, en el
  [servidor de Discord](https://discord.gg/xAa9xr9P8h); ver [CONTRIBUTING.md](CONTRIBUTING.md).
- Los problemas de seguridad se avisan en privado: [SECURITY.md](SECURITY.md).
