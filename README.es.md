<div align="center">

# SilksongCoop

**Un mod cooperativo para Hollow Knight: Silksong: juega todo el mundo con tus amigos, en tu red local o por
internet.**

![Versión](https://img.shields.io/badge/versión-0.14.0-7fb2ff)
![Estado](https://img.shields.io/badge/estado-en%20desarrollo-f0a86a)
![Hollow Knight: Silksong](https://img.shields.io/badge/Silksong-1.0.30000-e8ecf3)
![Plataforma](https://img.shields.io/badge/plataforma-Windows-2f5fb3)
![Cargador](https://img.shields.io/badge/BepInEx-5.4.23.6-8c8c8c)
[![Ko-fi](https://img.shields.io/badge/Ko--fi-apoya%20el%20proyecto-ff5e5b?logo=ko-fi&logoColor=white)](https://ko-fi.com/yesidrobayo)
[![Discord](https://img.shields.io/badge/Discord-%C3%BAnete%20al%20servidor-5865F2?logo=discord&logoColor=white)](https://discord.gg/xAa9xr9P8h)

[English](README.md) · **Español** · [Cambios](CHANGELOG.es.md)

</div>

> [!WARNING]
> **En desarrollo: todavía no se puede jugar.** Aún no hay ninguna versión publicada. Esta página explica lo que va a
> hacer el mod; cada parte aparecerá en el [registro de cambios](CHANGELOG.es.md) cuando funcione en el juego.

## Qué va a hacer

Un jugador **hostea** un mundo cooperativo y sus amigos **se unen**. Todos juegan en el mismo mundo y todos ven lo
mismo a la vez:

- **De 2 a 4 jugadores**, cada uno con su Hornet y sus herramientas, blasones, habilidades de seda, rosarios y progreso.
- **Ves y oyes a tu compañero** tal como en su pantalla: cada animación, efecto y sonido de su Hornet.
- **El mundo del anfitrión es el de todos:** jefes, arenas, palancas, puertas, pulgas rescatadas, Bellhart y los cambios
  de acto pasan una vez, para todos.
- **Enemigos y jefes sincronizados**, con sus ataques, proyectiles y botín.
- **Deseos compartidos:** uno acepta un deseo y lo tiene todo el grupo. Los de cazar cuentan lo que mata cualquiera y
  todos reciben la recompensa.
- **Caer no es el final:** quien cae espera a que un amigo lo levante.
- **Minijuegos juntos** donde el juego lo permite, cada uno con su puntuación y su premio.
- **Nadie se mueve sin pedirlo:** viajar o entrar en una escena con el grupo siempre es una invitación.
- **Colores de capa y skins** que ven los demás.
- **Compañeros y sus marcas en el mapa, chat con Enter y mensajes rápidos** («¡Aquí!», «¡A por él!», «¡Ayuda!», «¡Espera!») con marcas que ven todos.
- **«Multijugador» en la pausa:** la vida y la zona de cada compañero, dar rosarios, ir a su lado, un duelo amistoso, desatascarse,
  ajustes de la partida y reportar un problema.
- **Conexión cifrada con código de partida**, directa entre los PCs. Sin servidores propios ni puertos abiertos.

## Requisitos

- **Hollow Knight: Silksong 1.0.30000** en Windows. Con cualquier otra versión del juego, el mod se apaga solo y el
  juego funciona normal.
- **[BepInEx](https://github.com/BepInEx/BepInEx) 5.4.23.6.** Vendrá dentro de los paquetes de cada versión.

## Registro

Si algo falla, usa «Reportar un problema» en el juego (en el menú «Multijugador» del título y de la pausa): abre el
[servidor de Discord](https://discord.gg/xAa9xr9P8h) (está en inglés) y una carpeta con una copia del registro. Allí, en
`#bug-reports`, pulsa «Report a bug», rellena el formulario y adjúntala. Si el juego no abre, el mod escribe su propio
registro en `<carpeta del juego>\BepInEx\SilksongCoop.log` (el de la vez anterior queda como `SilksongCoop.prev.log`):
adjunta ese.

## Compilar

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

## Créditos y aviso legal

- **[Hollow Knight: Silksong](https://hollowknightsilksong.com/)** es de **Team Cherry**. Este mod es un proyecto no
  oficial de aficionados y no está afiliado a Team Cherry. El repositorio no contiene archivos del juego.
- Componentes de terceros y sus licencias: [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt).
- **Uso de IA:** este mod se desarrolla con ayuda de herramientas de inteligencia artificial.
- Licencia: [MIT](LICENSE).

## Comunidad

Únete al **[servidor de Discord](https://discord.gg/xAa9xr9P8h)** para pedir ayuda, reportar fallos con un formulario,
encontrar con quién jugar y enterarte cuando sale una versión nueva. El servidor está en inglés.

## Apoya el proyecto

Si quieres apoyar el proyecto: **[Ko-fi](https://ko-fi.com/yesidrobayo)**.
