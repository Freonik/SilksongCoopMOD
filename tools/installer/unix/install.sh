#!/bin/bash
# Instalador de SilksongCoop para macOS y Linux. Va en los paquetes de tools/package-unix.py: en macOS como
# "Install SilksongCoop.command" (doble clic en Finder) y en Linux como "install.sh".
# Copia BepInEx 5 (la release oficial, sin cambios) y el mod en la carpeta del juego, junto al juego, y deja listo
# run_bepinex.sh, que es lo que arranca el juego con BepInEx.
# Uso: bash install.sh ["/ruta/a/Hollow Knight Silksong"]          instalar o actualizar
#      bash install.sh --uninstall ["/ruta/a/Hollow Knight Silksong"] quitar el mod (y BepInEx, si lo puso él y no queda otro plugin)
set -euo pipefail

MOD="SilksongCoop"
GAME_NAME="Hollow Knight Silksong"
PACKAGE="$(cd "$(dirname "$0")" && pwd)"
SYSTEM="$(uname -s)"

# Mensajes en español si el sistema está en español; si no, en inglés
locale_name="${LC_ALL:-${LC_MESSAGES:-${LANG:-}}}"
if [ "$SYSTEM" = "Darwin" ]; then
  locale_name="$(defaults read -g AppleLocale 2>/dev/null || echo "$locale_name")"
fi
case "$locale_name" in
  es*) es=true ;;
  *) es=false ;;
esac
say() { if $es; then echo "$2"; else echo "$1"; fi; }
finish() {
  echo
  # En macOS la ventana de Terminal se abrió con doble clic: que no se cierre antes de leer
  if [ "$SYSTEM" = "Darwin" ] || [ -t 0 ]; then
    say "Press Return to close." "Pulsa Intro para cerrar."
    read -r _ || true
  fi
  exit "$1"
}
fail() { echo; say "ERROR: $1" "ERROR: $2"; finish 1; }

uninstall=false
if [ "${1:-}" = "--uninstall" ]; then
  uninstall=true
  shift
fi

echo "$MOD @VERSION@ - $SYSTEM"
echo

# Carpetas de Steam donde suele estar el juego, y las bibliotecas que apunta libraryfolders.vdf
steam_roots() {
  if [ "$SYSTEM" = "Darwin" ]; then
    echo "$HOME/Library/Application Support/Steam"
  else
    echo "$HOME/.local/share/Steam"
    echo "$HOME/.steam/steam"
    echo "$HOME/.var/app/com.valvesoftware.Steam/.local/share/Steam"
  fi
}
candidates() {
  local root vdf
  while IFS= read -r root; do
    echo "$root/steamapps/common/$GAME_NAME"
    vdf="$root/steamapps/libraryfolders.vdf"
    if [ -f "$vdf" ]; then
      sed -n 's/^[[:space:]]*"path"[[:space:]]*"\(.*\)"[[:space:]]*$/\1/p' "$vdf" | sed 's/\\\\/\\/g' |
        while IFS= read -r library; do echo "$library/steamapps/common/$GAME_NAME"; done
    fi
  done < <(steam_roots)
}

# El juego dentro de una carpeta: en macOS el .app, en Linux el ejecutable *.x86_64. Escribe su nombre o nada.
find_game() {
  local folder="$1" entry
  [ -d "$folder" ] || return 0
  if [ "$SYSTEM" = "Darwin" ]; then
    for entry in "$folder"/*.app; do
      if [ -f "$entry/Contents/Resources/Data/Managed/Assembly-CSharp.dll" ]; then
        basename "$entry"
        return 0
      fi
    done
  else
    for entry in "$folder"/*.x86_64; do
      if [ -f "$entry" ] && [ -f "${entry%.x86_64}_Data/Managed/Assembly-CSharp.dll" ]; then
        basename "$entry"
        return 0
      fi
    done
  fi
}

GAME="${1:-}"
EXE=""
if [ -n "$GAME" ]; then
  EXE="$(find_game "$GAME")"
  [ -n "$EXE" ] || fail "this is not the $GAME_NAME folder: $GAME" "esta no es la carpeta de $GAME_NAME: $GAME"
else
  while IFS= read -r folder; do
    EXE="$(find_game "$folder")"
    if [ -n "$EXE" ]; then
      GAME="$folder"
      break
    fi
  done < <(candidates)
fi

if [ -z "$EXE" ]; then
  say "$GAME_NAME was not found in the usual Steam folders." \
    "No se encontró $GAME_NAME en las carpetas habituales de Steam."
  say "In Steam: right-click Hollow Knight: Silksong > Manage > Browse local files. Drag that folder onto this window (or type its path) and press Return:" \
    "En Steam: clic derecho en Hollow Knight: Silksong > Administrar > Ver archivos locales. Arrastra esa carpeta a esta ventana (o escribe su ruta) y pulsa Intro:"
  read -r GAME || true
  # Al arrastrar, la terminal escapa los espacios con "\" o pone comillas, y deja un espacio al final
  GAME="${GAME//\\/}"
  GAME="${GAME%"${GAME##*[![:space:]]}"}"
  GAME="${GAME#[\'\"]}"
  GAME="${GAME%[\'\"]}"
  EXE="$(find_game "$GAME")"
  [ -n "$EXE" ] || fail "this is not the $GAME_NAME folder: $GAME" "esta no es la carpeta de $GAME_NAME: $GAME"
fi
GAME="$(cd "$GAME" && pwd)"
say "Game: $GAME/$EXE" "Juego: $GAME/$EXE"

PLUGINS="$GAME/BepInEx/plugins"
# Lista del instalador (el mismo nombre y formato que en Windows): con líneas «loader|<archivo>», BepInEx lo puso este
# instalador y desinstalar puede quitarlo; sin ellas (o sin lista), BepInEx ya estaba y se deja. El botón «Actualizar» del
# juego también la lee, para no cambiar un BepInEx que no es nuestro
REGISTRY="$GAME/SilksongCoop-install"
LIST="$REGISTRY/manifest.txt"
bepinex_is_ours() { [ -f "$LIST" ] && grep -q '^loader|' "$LIST"; }

if $uninstall; then
  rm -rf "$PLUGINS/$MOD"
  # Lo que apartó el botón «Actualizar» del juego (Nombre.sscoop-old-<hora>...): es nuestro, se quita siempre
  find "$GAME" "$GAME/BepInEx/core" -maxdepth 1 -type f -name '*.sscoop-*' -exec rm -f {} + 2>/dev/null || true
  say "Mod removed." "Mod quitado."
  if bepinex_is_ours; then
    # BepInEx solo se quita si no queda otro plugin ni parche: puede ser de otros mods
    users="$(find "$PLUGINS" "$GAME/BepInEx/patchers" "$GAME/BepInEx/monomod" -mindepth 1 -maxdepth 1 2>/dev/null | head -n 1 || true)"
    if [ -z "$users" ]; then
      # Los ajustes del jugador (con su PlayerKey) se quedan, como en Windows: sin ellos, al volver a instalar se crea otra
      # clave y el host pierde su personaje en sus mundos (TakeOver lo aparta como de otro) y los de mundos ajenos quedan
      # huérfanos. Tampoco se toca lo que no es de BepInEx (la configuración de otros mods en BepInEx/config)
      rm -rf "$GAME/BepInEx/core" "$GAME/BepInEx/cache"
      rm -f "$GAME/BepInEx/LogOutput.log" "$GAME/BepInEx/SilksongCoop.log" "$GAME/BepInEx/SilksongCoop.prev.log" \
        "$GAME/BepInEx/config/BepInEx.cfg"
      for folder in plugins patchers monomod config; do
        rmdir "$GAME/BepInEx/$folder" 2>/dev/null || true
      done
      rmdir "$GAME/BepInEx" 2>/dev/null || true
      # Los del cargador en la carpeta del juego, por su nombre (los mismos que puede cambiar el botón «Actualizar»)
      rm -f "$GAME/libdoorstop.so" "$GAME/libdoorstop.dylib" "$GAME/run_bepinex.sh" "$GAME/.doorstop_version" \
        "$GAME/changelog.txt"
      rm -rf "$REGISTRY"
      say "BepInEx removed too (the installer had put it there and there were no other plugins)." \
        "BepInEx quitado también (lo había puesto el instalador y no había otros plugins)."
      if [ -d "$GAME/BepInEx" ]; then
        say "The BepInEx folder is kept with what the installer did not put there (your mod settings)." \
          "Se deja la carpeta BepInEx con lo que no puso el instalador (tus ajustes del mod)."
      fi
    else
      # La lista se queda: al quitar los otros plugins, desinstalar otra vez quita también BepInEx
      say "BepInEx stays: there are other plugins or patchers. Once you remove them, uninstall again to remove BepInEx too." \
        "BepInEx se queda: hay otros plugins o parches. Cuando los quites, desinstala otra vez para quitar también BepInEx."
    fi
  else
    rm -rf "$REGISTRY"
    say "BepInEx stays: it was already there before the mod (or the installer list $REGISTRY is missing)." \
      "BepInEx se queda: ya estaba antes del mod (o falta la lista del instalador $REGISTRY)."
  fi
  echo
  say "In Steam, clear the launch options of Hollow Knight: Silksong (Properties > General)." \
    "En Steam, borra las opciones de lanzamiento de Hollow Knight: Silksong (Propiedades > General)."
  finish 0
fi

# El paquete, completo y sin cambios
if command -v shasum >/dev/null 2>&1; then
  checker=(shasum -a 256 -c --quiet)
else
  checker=(sha256sum -c --quiet)
fi
(cd "$PACKAGE" && "${checker[@]}" SHA256SUMS.txt >/dev/null 2>&1) ||
  fail "the package is incomplete or was changed (SHA256SUMS.txt). Download it again." \
    "el paquete está incompleto o cambió (SHA256SUMS.txt). Descárgalo otra vez."

# Otro cargador de mods: no se mezclan
if [ -d "$GAME/BepInEx/core" ] && [ ! -f "$GAME/BepInEx/core/BepInEx.Preloader.dll" ]; then
  fail "there is another BepInEx (6?) in the game folder. Remove it or use BepInEx 5." \
    "hay otro BepInEx (¿el 6?) en la carpeta del juego. Quítalo o usa BepInEx 5."
fi
if [ -d "$GAME/MelonLoader" ]; then
  fail "MelonLoader is installed: it does not mix with BepInEx." "está instalado MelonLoader: no se mezcla con BepInEx."
fi

# Lo descargado lleva la marca de cuarentena de macOS: sin quitarla, macOS bloquea libdoorstop.dylib
if [ "$SYSTEM" = "Darwin" ]; then
  xattr -dr com.apple.quarantine "$PACKAGE/files" 2>/dev/null || true
fi

# BepInEx: si ya hay un BepInEx 5, se deja su configuración y sus plugins; se pone el arranque de este paquete
had_bepinex=false
[ -f "$GAME/BepInEx/core/BepInEx.Preloader.dll" ] && had_bepinex=true

# Se apunta antes de copiar si BepInEx lo pone este instalador: así desinstalar solo lo quita si es nuestro. Si ya lo
# puso una instalación anterior (la lista ya tiene sus líneas), sigue siendo nuestro aunque ahora ya esté
mkdir -p "$REGISTRY" ||
  fail "could not write the installer list in $REGISTRY" "no se pudo escribir la lista del instalador en $REGISTRY"
{
  if [ ! -s "$LIST" ]; then
    printf '%s\n' \
      "# SilksongCoop: lo que puso el instalador en la carpeta del juego. La desinstalación lo quita." \
      "# SilksongCoop: what the installer put in the game folder. Uninstalling removes it." \
      "# No borres esta carpeta mientras el mod esté instalado. / Do not delete this folder while the mod is installed."
  fi
  if ! $had_bepinex && ! bepinex_is_ours; then
    (cd "$PACKAGE/files" && find . -type f ! -path "./BepInEx/plugins/$MOD/*" | sed 's|^\./|loader\||' | LC_ALL=C sort)
  fi
} >> "$LIST" || fail "could not write the installer list in $REGISTRY" "no se pudo escribir la lista del instalador en $REGISTRY"

# Al instalar encima de otra versión: lo suelto de la carpeta del mod que esta ya no trae se quita (BepInEx carga todos los
# .dll de plugins), como hace el botón «Actualizar» del juego. Las skins (subcarpeta) y lo que apartó ese botón se quedan
if [ -d "$PLUGINS/$MOD" ]; then
  for old_file in "$PLUGINS/$MOD"/*.dll "$PLUGINS/$MOD"/*.pdb "$PLUGINS/$MOD"/*.xml; do
    [ -f "$old_file" ] || continue
    old_name="$(basename "$old_file")"
    case "$old_name" in *.sscoop-*) continue ;; esac
    if [ ! -f "$PACKAGE/files/BepInEx/plugins/$MOD/$old_name" ]; then
      rm -f "$old_file"
      say "Removed what this version no longer uses: $old_name" "Quitado lo que esta versión ya no usa: $old_name"
    fi
  done
fi

cp -R "$PACKAGE/files/." "$GAME/" ||
  fail "could not copy the files into $GAME" "no se pudieron copiar los archivos en $GAME"

# run_bepinex.sh: el juego que arranca (sin él, el script no sabe qué abrir)
script="$GAME/run_bepinex.sh"
escaped="$(printf '%s' "$EXE" | sed 's/[&|\\]/\\&/g')"
sed "s|^executable_name=\".*\"|executable_name=\"$escaped\"|" "$script" > "$script.tmp" && mv "$script.tmp" "$script"
chmod +x "$script"
grep -q "^executable_name=\"$escaped\"" "$script" ||
  fail "could not set the game in run_bepinex.sh" "no se pudo poner el juego en run_bepinex.sh"

echo
if $had_bepinex; then
  say "BepInEx 5 was already installed: kept its settings and plugins." \
    "Ya había un BepInEx 5: se conservan sus ajustes y sus plugins."
fi
say "Installed in $GAME" "Instalado en $GAME"
echo
say "LAST STEP, only once: in Steam, right-click Hollow Knight: Silksong > Properties > General > Launch options, and write:" \
  "ÚLTIMO PASO, una sola vez: en Steam, clic derecho en Hollow Knight: Silksong > Propiedades > General > Opciones de lanzamiento, y escribe:"
echo
echo "    ./run_bepinex.sh %command%"
echo
if [ "$SYSTEM" = "Darwin" ] && command -v pbcopy >/dev/null 2>&1; then
  printf '%s' "./run_bepinex.sh %command%" | pbcopy
  say "(It is already copied: paste it with Cmd+V.)" "(Ya está copiado: pégalo con Cmd+V.)"
fi
say "Then open the game from Steam: \"Multiplayer\" appears in the main menu." \
  "Después abre el juego desde Steam: \"Multijugador\" aparece en el menú principal."
# run_bepinex.sh busca el juego desde la carpeta actual: sin Steam hay que entrar antes en la del juego
say "Without Steam, from a terminal: cd \"$GAME\" && ./run_bepinex.sh" \
  "Sin Steam, desde una terminal: cd \"$GAME\" && ./run_bepinex.sh"
finish 0
