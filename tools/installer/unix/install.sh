#!/bin/bash
# Instalador de SilksongCoop para macOS y Linux. Va en los paquetes de tools/package-unix.py: en macOS como
# "Install SilksongCoop.command" (doble clic en Finder) y en Linux como "install.sh".
# Copia BepInEx 5 (la release oficial, sin cambios) y el mod en la carpeta del juego, junto al juego, y deja listo
# run_bepinex.sh, que es lo que arranca el juego con BepInEx.
# Uso: bash install.sh ["/ruta/a/Hollow Knight Silksong"]          instalar o actualizar
#      bash install.sh --uninstall ["/ruta/a/Hollow Knight Silksong"] quitar el mod (y BepInEx, si no queda otro plugin)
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
MODDIR="$PLUGINS/$MOD"
REGISTRY="$GAME/SilksongCoop-install"
MANIFEST="$REGISTRY/manifest.txt"
MOD_REL="BepInEx/plugins/$MOD"

# Todo borrado pasa por aquí: solo dentro de la carpeta del juego, nunca con una ruta vacía ni con "..".
# $GAME ya es una ruta absoluta de un juego comprobado (find_game); aun así se exige que no sea vacía ni "/".
[ -n "$GAME" ] && [ "$GAME" != "/" ] || fail "invalid game folder" "carpeta del juego no válida"
inside_game() {
  case "$1" in
    "$GAME"/?*)
      case "$1" in
        *"/../"* | */..) return 1 ;;
      esac
      return 0
      ;;
  esac
  return 1
}
remove_file() {
  inside_game "$1" || return 0
  if [ -f "$1" ] || [ -L "$1" ]; then rm -f -- "$1" || true; fi
}
# Borra un árbol de carpetas solo si ya no queda ningún archivo dentro (las carpetas vacías, de dentro hacia fuera)
remove_empty_tree() {
  inside_game "$1" || return 0
  if [ -d "$1" ] && [ ! -L "$1" ]; then find "$1" -depth -type d -empty -delete 2>/dev/null || true; fi
}
remove_tree() {
  inside_game "$1" || return 0
  if [ -d "$1" ] && [ ! -L "$1" ]; then rm -rf -- "$1" || true; fi
}
# Ruta relativa válida de una línea del manifiesto (sin "..", ni absoluta, ni vacía)
valid_rel() {
  case "$1" in
    "" | /* | .. | ../* | */.. | */../*) return 1 ;;
  esac
  return 0
}
# Lo que apartó o dejó el actualizador del juego (Updater.cs): *.sscoop-new, *.sscoop-gone-* y las copias *.sscoop-old-*
# (estas solo si el archivo con su nombre original está en su sitio: si no, son la única copia). Solo en la carpeta del
# mod, BepInEx/core y la del juego, y solo archivos sueltos.
clean_updater_leftovers() {
  local folder file original removed=0
  for folder in "$MODDIR" "$GAME/BepInEx/core" "$GAME"; do
    [ -d "$folder" ] || continue
    for file in "$folder"/*.sscoop-new "$folder"/*.sscoop-gone-* "$folder"/*.sscoop-old-*; do
      [ -f "$file" ] || continue
      case "$file" in
        *.sscoop-old-*)
          original="${file%.sscoop-old-*}"
          [ -f "$original" ] || continue
          ;;
      esac
      remove_file "$file"
      removed=$((removed + 1))
    done
  done
  if [ "$removed" -gt 0 ]; then
    say "Deleted $removed temporary files left by the in-game updater." \
      "Se borraron $removed archivos temporales del actualizador del juego."
  fi
}
# Si el manifiesto (SilksongCoop-install/manifest.txt, el mismo formato que el instalador de Windows) apunta que el
# instalador puso BepInEx (líneas "loader|" y "loader-dir|")
manifest_has_loader() {
  [ -f "$MANIFEST" ] && grep -q '^loader' "$MANIFEST"
}

if $uninstall; then
  clean_updater_leftovers
  # Como el instalador de Windows: se quitan los .dll, .pdb y .xml del mod (también sin manifiesto, si se puso a mano) y la
  # caché de skins de los compañeros; lo demás (las skins del jugador, sus archivos) se queda
  remove_tree "$MODDIR/SkinCache"
  if [ -d "$MODDIR" ]; then
    for file in "$MODDIR"/*; do
      [ -f "$file" ] || continue
      case "$(printf '%s' "$file" | tr '[:upper:]' '[:lower:]')" in
        *.dll | *.pdb | *.xml) remove_file "$file" ;;
      esac
    done
  fi
  say "Mod removed." "Mod quitado."

  if [ ! -f "$MANIFEST" ]; then
    say "There is no installer list ($MANIFEST), so BepInEx is left where it is." \
      "No hay lista del instalador ($MANIFEST), así que BepInEx se deja donde está."
  else
    # Lo que puso la instalación fuera de la carpeta del mod, de lo último a lo primero
    lines="$(tr -d '\r' < "$MANIFEST" | grep -v '^#' | awk '{ a[NR] = $0 } END { for (i = NR; i > 0; i--) print a[i] }')"
    while IFS= read -r line; do
      [ -n "$line" ] || continue
      kind="${line%%|*}"
      rel="${line#*|}"
      valid_rel "$rel" || continue
      case "$kind" in
        added) remove_file "$GAME/$rel" ;;
        added-dir) remove_empty_tree "$GAME/$rel" ;;
      esac
    done <<< "$lines"
    remove_empty_tree "$MODDIR"
    if [ -d "$MODDIR" ]; then
      say "The mod folder is kept with what the installer did not put there (your skins and files): $MODDIR" \
        "Se deja la carpeta del mod con lo que no puso el instalador (tus skins y tus archivos): $MODDIR"
    fi

    if manifest_has_loader; then
      # BepInEx solo se quita si lo puso el instalador y no queda otro plugin ni parche: puede ser de otros mods
      # La carpeta del mod no cuenta: puede quedar con las skins del jugador y no es otro plugin
      users="$(find "$GAME/BepInEx/plugins" "$GAME/BepInEx/patchers" "$GAME/BepInEx/monomod" -mindepth 1 -maxdepth 1 ! -path "$MODDIR" 2>/dev/null | head -n 5 || true)"
      if [ -n "$users" ]; then
        say "BepInEx stays: there are other plugins or patchers in $GAME/BepInEx. Once you remove them, run the uninstaller again to remove BepInEx too." \
          "BepInEx se queda: hay otros plugins o parches en $GAME/BepInEx. Cuando los quites, vuelve a desinstalar para quitar también BepInEx."
        # La lista se queda solo con BepInEx, para poder quitarlo después
        keep="$(tr -d '\r' < "$MANIFEST" | grep -E '^(#|loader)')"
        printf '%s\n' "$keep" > "$MANIFEST"
      else
        for rel in BepInEx/LogOutput.log BepInEx/SilksongCoop.log BepInEx/SilksongCoop.prev.log BepInEx/config/BepInEx.cfg; do
          remove_file "$GAME/$rel"
        done
        remove_tree "$GAME/BepInEx/cache"
        while IFS= read -r line; do
          [ -n "$line" ] || continue
          kind="${line%%|*}"
          rel="${line#*|}"
          valid_rel "$rel" || continue
          case "$kind" in
            loader) remove_file "$GAME/$rel" ;;
            loader-dir) remove_empty_tree "$GAME/$rel" ;;
          esac
        done <<< "$lines"
        if [ -d "$GAME/BepInEx" ]; then
          say "The BepInEx folder is kept with what the installer did not put there (your mod settings)." \
            "Se deja la carpeta BepInEx con lo que no puso el instalador (los ajustes del mod)."
        fi
        say "BepInEx was removed too (the installer had put it there and there were no other plugins)." \
          "BepInEx también se quitó (lo había puesto el instalador y no había otros plugins)."
        remove_tree "$REGISTRY"
      fi
    else
      say "BepInEx was already there before the install: it is left." "BepInEx ya estaba antes de instalar: se deja."
      remove_tree "$REGISTRY"
    fi
  fi
  echo
  say "Your mod settings and skins were not touched." "Tus ajustes y tus skins no se han tocado."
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

# BepInEx: si ya hay un BepInEx 5 se deja como está (su configuración, sus plugins y su cargador); solo se pone el del
# paquete si no hay ninguno, o si ya lo había puesto este instalador (consta en el manifiesto) y se refresca
had_bepinex=false
[ -f "$GAME/BepInEx/core/BepInEx.Preloader.dll" ] && had_bepinex=true
own_loader=false
if $had_bepinex && manifest_has_loader; then
  own_loader=true
fi
copy_loader=true
if $had_bepinex && ! $own_loader; then
  copy_loader=false
fi

# Manifiesto, igual que el del instalador de Windows (una línea por cambio): added-dir|, added| (lo del mod) y
# loader-dir|, loader| (lo de BepInEx que puso el instalador). Si ya existe (actualización) se sigue la misma lista
mkdir -p -- "$REGISTRY" || fail "could not create $REGISTRY" "no se pudo crear $REGISTRY"
if [ ! -f "$MANIFEST" ]; then
  {
    echo "# SilksongCoop: lo que puso el instalador en la carpeta del juego. La desinstalación lo quita."
    echo "# SilksongCoop: what the installer put in the game folder. Uninstalling removes it."
    echo "# No borres esta carpeta mientras el mod esté instalado. / Do not delete this folder while the mod is installed."
  } > "$MANIFEST" || fail "could not write $MANIFEST" "no se pudo escribir $MANIFEST"
fi
# ¿Ya consta esta ruta (con cualquier tipo) en el manifiesto?
is_known() {
  tr -d '\r' < "$MANIFEST" | awk -F'|' -v p="$1" '$1 !~ /^#/ && $2 == p { found = 1 } END { exit !found }'
}
record() { printf '%s\n' "$1" >> "$MANIFEST"; }

# Archivos del paquete (rutas relativas a files/), y los que se copian
package_list="$(cd "$PACKAGE/files" && find . -type f | sed 's|^\./||' | LC_ALL=C sort)"
[ -n "$package_list" ] || fail "the package has no files" "el paquete no trae archivos"
while IFS= read -r rel; do
  valid_rel "$rel" || fail "unexpected path in the package: $rel" "ruta inesperada en el paquete: $rel"
  case "$rel" in
    "$MOD_REL"/*) kind=added ;;
    *) kind=loader ;;
  esac
  if [ "$kind" = loader ] && ! $copy_loader; then
    # Con un BepInEx ajeno no se toca el suyo; solo se pone lo que falte fuera de BepInEx/ (el script de arranque)
    case "$rel" in
      BepInEx/*) continue ;;
    esac
    [ -e "$GAME/$rel" ] && continue
    kind=added
  fi
  # Carpetas que hay que crear, de fuera hacia dentro
  parent="$(dirname "$rel")"
  if [ "$parent" != "." ]; then
    IFS=/ read -r -a segments <<< "$parent"
    acc=""
    for segment in "${segments[@]}"; do
      acc="${acc:+$acc/}$segment"
      if [ ! -d "$GAME/$acc" ]; then
        is_known "$acc" || record "$kind-dir|$acc"
        mkdir -p -- "$GAME/$acc" || fail "could not create $GAME/$acc" "no se pudo crear $GAME/$acc"
      fi
    done
  fi
  # Un archivo que ya estaba y no consta (el mod puesto a mano) pasa a ser del instalador
  is_known "$rel" || record "$kind|$rel"
  cp -- "$PACKAGE/files/$rel" "$GAME/$rel" ||
    fail "could not copy the files into $GAME" "no se pudieron copiar los archivos en $GAME"
done <<< "$package_list"

# Lo que una versión anterior dejó en la carpeta del mod y la nueva ya no trae (.dll, .pdb y .xml; BepInEx carga todos los
# .dll de plugins), y lo que apartó el actualizador del juego
if [ -d "$MODDIR" ]; then
  for file in "$MODDIR"/*; do
    [ -f "$file" ] || continue
    name="$(basename "$file")"
    case "$(printf '%s' "$name" | tr '[:upper:]' '[:lower:]')" in
      *.dll | *.pdb | *.xml) ;;
      *) continue ;;
    esac
    case $'\n'"$package_list"$'\n' in
      *$'\n'"$MOD_REL/$name"$'\n'*) ;;
      *)
        remove_file "$file"
        say "Removed $name: the new version no longer ships it." "Se quitó $name: la versión nueva ya no lo trae."
        ;;
    esac
  done
fi
clean_updater_leftovers

# run_bepinex.sh: el juego que arranca (sin él, el script no sabe qué abrir)
script="$GAME/run_bepinex.sh"
if [ -f "$script" ] && grep -q '^executable_name="' "$script"; then
  escaped="$(printf '%s' "$EXE" | sed 's/[&|\\]/\\&/g')"
  sed "s|^executable_name=\".*\"|executable_name=\"$escaped\"|" "$script" > "$script.tmp" && mv "$script.tmp" "$script"
  chmod +x "$script"
  grep -q "^executable_name=\"$escaped\"" "$script" ||
    fail "could not set the game in run_bepinex.sh" "no se pudo poner el juego en run_bepinex.sh"
elif [ -f "$script" ]; then
  say "run_bepinex.sh has no executable_name line (it is not the one from this package): set it yourself if the game does not start." \
    "run_bepinex.sh no tiene la línea executable_name (no es el de este paquete): ponla tú si el juego no arranca."
else
  fail "run_bepinex.sh was not found after copying" "no se encontró run_bepinex.sh tras copiar"
fi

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
