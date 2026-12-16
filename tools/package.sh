#!/usr/bin/env bash
# Arma el paquete para jugadores: out/package/SilksongCoop-<versión>.zip, con una carpeta SilksongCoop-<versión>:
#   SilksongCoop Setup.exe                     el instalador (ventana para instalar, actualizar o desinstalar;
#                                              tools/installer/launcher). Es el mismo archivo en todas las versiones
#                                              mientras no cambie su código: lee la versión del mod de su .dll
#   LEEME.txt, README.txt, CTIMNE.txt          instrucciones en español, en inglés y en checo (con la instalación a mano)
#   LICENSE.txt, THIRD_PARTY_NOTICES.txt       licencia del mod y avisos de los componentes de terceros
#   files/                                     lo que se copia a la carpeta del juego: la release oficial de BepInEx 5
#                                              (sin cambios) y BepInEx/plugins/SilksongCoop (el mod y su cifrado,
#                                              BouncyCastle)
#   licenses/                                  textos de las licencias de BepInEx, HarmonyX, MonoMod, Mono.Cecil y
#                                              UnityDoorstop (carpeta licenses/ del repositorio)
#   SHA256SUMS.txt                           hashes de files/: el instalador comprueba el paquete y lo copiado
# Nada del juego de Team Cherry. La release de BepInEx se pasa por argumento o con BEPINEX_ZIP y se comprueba contra el
# SHA-256 fijado en tools/bepinex.json (el mismo zip que usa tools/setup-dev.ps1).
# Con las releases de BepInEx para Linux y macOS (también fijadas en tools/bepinex.json) arma además
# SilksongCoop-<versión>-Linux.zip y -macOS.zip (tools/package-unix.py, con tools/installer/unix).
# Uso: bash tools/package.sh <BepInEx_win_x64_5.4.23.6.zip> [<BepInEx_linux_x64_5.4.23.6.zip> <BepInEx_macos_universal_5.4.23.6.zip>]
#      (compila el mod en Release antes de empaquetar)
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
MOD_NAME="SilksongCoop"
BUILD_DIR="$ROOT/out/$MOD_NAME"
MOD_FILES=("$MOD_NAME.dll" "BouncyCastle.Cryptography.dll")
BEPINEX_ZIP="${1:-${BEPINEX_ZIP:-}}"
BEPINEX_LINUX_ZIP="${2:-${BEPINEX_LINUX_ZIP:-}}"
BEPINEX_MAC_ZIP="${3:-${BEPINEX_MAC_ZIP:-}}"

fail() { echo "package.sh: $*" >&2; exit 1; }

[ -n "$BEPINEX_ZIP" ] || fail "falta el zip oficial de BepInEx: bash tools/package.sh <zip> (o la variable BEPINEX_ZIP)"
[ -f "$BEPINEX_ZIP" ] || fail "no existe el zip de BepInEx: $BEPINEX_ZIP"
if [ -n "$BEPINEX_LINUX_ZIP$BEPINEX_MAC_ZIP" ]; then
  [ -f "$BEPINEX_LINUX_ZIP" ] && [ -f "$BEPINEX_MAC_ZIP" ] ||
    fail "para macOS y Linux hacen falta los dos zips de BepInEx (Linux y macOS)"
fi

# El zip de BepInEx es el fijado (versión y SHA-256 de tools/bepinex.json)
PIN_SHA="$(grep -oE '"sha256"[[:space:]]*:[[:space:]]*"[0-9A-Fa-f]{64}"' "$ROOT/tools/bepinex.json" | head -1 | grep -oE '[0-9A-Fa-f]{64}' | tr 'A-F' 'a-f')"
[ -n "$PIN_SHA" ] || fail "no se encontró el SHA-256 en tools/bepinex.json"
ZIP_SHA="$(sha256sum "$BEPINEX_ZIP" | cut -d' ' -f1 | tr 'A-F' 'a-f')"
[ "$ZIP_SHA" = "$PIN_SHA" ] || fail "el zip de BepInEx no es el fijado: SHA-256 $ZIP_SHA, se esperaba $PIN_SHA"

VERSION="$(grep -oE 'const string ModVersion = "[^"]+"' "$ROOT/src/$MOD_NAME/Plugin/CoopPlugin.cs" | cut -d'"' -f2)"
[ -n "$VERSION" ] || fail "no se encontró la versión en src/$MOD_NAME/Plugin/CoopPlugin.cs"
# El instalador lee la versión instalada del archivo (AssemblyVersion): si no coincide, diría otra versión
ASSEMBLY_VERSION="$(grep -oE '<AssemblyVersion>[^<]+' "$ROOT/src/$MOD_NAME/$MOD_NAME.csproj" | cut -d'>' -f2)"
PROJECT_VERSION="$(grep -oE '<Version>[^<]+' "$ROOT/src/$MOD_NAME/$MOD_NAME.csproj" | cut -d'>' -f2)"
[ "$ASSEMBLY_VERSION" = "$VERSION.0" ] || [ "$ASSEMBLY_VERSION" = "$VERSION" ] ||
  fail "la versión del código ($VERSION) y la del .csproj (AssemblyVersion $ASSEMBLY_VERSION) no coinciden"
[ "$PROJECT_VERSION" = "$VERSION" ] ||
  fail "la versión del código ($VERSION) y la del .csproj (Version $PROJECT_VERSION) no coinciden"
# Fork de Freonik: la release del fork va en el nombre del paquete, en los léeme y como cuarto número de FileVersion
FORK="$(grep -oE 'const int ForkRelease = [0-9]+' "$ROOT/src/$MOD_NAME/Plugin/CoopPlugin.cs" | grep -oE '[0-9]+$')"
FORK_TAG="$(grep -oE 'const string ForkTag = "[^"]+"' "$ROOT/src/$MOD_NAME/Plugin/CoopPlugin.cs" | cut -d'"' -f2)"
[ -n "$FORK" ] && [ -n "$FORK_TAG" ] || fail "no se encontró la release del fork en src/$MOD_NAME/Plugin/CoopPlugin.cs"
FILE_VERSION="$(grep -oE '<FileVersion>[^<]+' "$ROOT/src/$MOD_NAME/$MOD_NAME.csproj" | cut -d'>' -f2)"
[ "$FILE_VERSION" = "$VERSION.$FORK" ] ||
  fail "la release del fork ($VERSION.$FORK) y la FileVersion del .csproj ($FILE_VERSION) no coinciden"
DISPLAY_VERSION="$VERSION-$FORK_TAG.$FORK"
NAME="$MOD_NAME-$DISPLAY_VERSION"
PACKAGE_DIR="$ROOT/out/package"
STAGE="$PACKAGE_DIR/$NAME"
ZIP="$PACKAGE_DIR/$NAME.zip"
PLUGIN="$STAGE/files/BepInEx/plugins/$MOD_NAME"

echo "compilando $MOD_NAME $VERSION..."
build_log="$(dotnet build "$ROOT/src/$MOD_NAME/$MOD_NAME.csproj" -c Release -nologo -v:q 2>&1)" || {
  echo "$build_log" | grep -E " error " | sed -E 's/ \[.*//' >&2
  fail "no compila"
}
for file in "${MOD_FILES[@]}"; do
  [ -f "$BUILD_DIR/$file" ] || fail "falta out/$MOD_NAME/$file tras compilar"
done

echo "compilando el instalador..."
# Sin la versión del mod (-p:Version): con ella el .exe cambiaba en cada versión y SmartScreen le quitaba la reputación
SETUP_OUT="$ROOT/out/setup"
setup_log="$(dotnet build "$ROOT/tools/installer/launcher/SetupLauncher.csproj" -c Release -nologo -v:q \
  -o "$SETUP_OUT" 2>&1)" || {
  echo "$setup_log" | grep -E " error " | sed -E 's/ \[.*//' >&2
  fail "el instalador no compila"
}
[ -f "$SETUP_OUT/$MOD_NAME Setup.exe" ] || fail "falta out/setup/$MOD_NAME Setup.exe tras compilar"

rm -rf "$STAGE" "$ZIP"
mkdir -p "$PLUGIN"

# BepInEx: la release oficial sin cambios (tar.exe de Windows lee .zip)
WIN_TAR="/c/Windows/System32/tar.exe"
if [ -x "$WIN_TAR" ]; then
  "$WIN_TAR" -xf "$(cygpath -w "$BEPINEX_ZIP")" -C "$(cygpath -w "$STAGE/files")"
else
  powershell.exe -NoProfile -Command "Expand-Archive -LiteralPath '$(cygpath -w "$BEPINEX_ZIP")' -DestinationPath '$(cygpath -w "$STAGE/files")' -Force"
fi
for file in winhttp.dll doorstop_config.ini BepInEx/core/BepInEx.dll BepInEx/core/0Harmony.dll; do
  [ -f "$STAGE/files/$file" ] || fail "la release de BepInEx no trae $file"
done

# El mod
for file in "${MOD_FILES[@]}"; do
  cp "$BUILD_DIR/$file" "$PLUGIN/"
done

# Instalador e instrucciones (en español, en inglés y en checo)
cp "$SETUP_OUT/$MOD_NAME Setup.exe" "$STAGE/$MOD_NAME Setup.exe"
for readme in LEEME.txt README.txt CTIMNE.txt; do
  sed "s/@VERSION@/$DISPLAY_VERSION/g" "$ROOT/tools/installer/$readme" > "$STAGE/$readme"
done
# Licencia del mod y avisos de los componentes de terceros que van en el paquete (sus licencias lo piden)
sed 's/$/\r/' "$ROOT/LICENSE" > "$STAGE/LICENSE.txt"
sed 's/$/\r/' "$ROOT/THIRD_PARTY_NOTICES.txt" > "$STAGE/THIRD_PARTY_NOTICES.txt"
# Textos literales de las licencias de lo que va en el paquete (BepInEx, HarmonyX, MonoMod, Mono.Cecil, UnityDoorstop)
[ -d "$ROOT/licenses" ] || fail "falta la carpeta licenses/"
mkdir -p "$STAGE/licenses"
for license in "$ROOT"/licenses/*.txt; do
  sed 's/\r*$/\r/' "$license" > "$STAGE/licenses/$(basename "$license")"
done

# Sin rutas de este PC dentro de las DLL del mod (el compilador guarda la del .pdb, con el usuario de Windows). BepInEx
# no se toca: es la release oficial tal cual
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$(cygpath -w "$ROOT/tools/strip-pdb-paths.ps1")" "$(cygpath -w "$PLUGIN")"

# macOS y Linux: los mismos archivos del mod, ya limpios, con la release de BepInEx de cada sistema
if [ -n "$BEPINEX_LINUX_ZIP" ]; then
  python -I "$(cygpath -w "$ROOT/tools/package-unix.py")" "$DISPLAY_VERSION" "$(cygpath -w "$PLUGIN")" \
    "$(cygpath -w "$BEPINEX_LINUX_ZIP")" "$(cygpath -w "$BEPINEX_MAC_ZIP")" ||
    fail "no se armaron los paquetes de macOS y Linux"
fi

# Inventario con hashes
(cd "$STAGE" && find ./files -type f -print0 | sort -z | xargs -0 sha256sum > SHA256SUMS.txt)

# Zip con la carpeta del paquete dentro (tar.exe de Windows: rutas con "/", las lee cualquier descompresor)
if [ -x "$WIN_TAR" ]; then
  (cd "$PACKAGE_DIR" && "$WIN_TAR" -a -cf "$NAME.zip" "$NAME")
else
  powershell.exe -NoProfile -Command "Compress-Archive -Path '$(cygpath -w "$STAGE")' -DestinationPath '$(cygpath -w "$ZIP")' -Force"
fi
rm -rf "$STAGE"
[ -f "$ZIP" ] || fail "no se creó el zip"

# Archivos del botón «Actualizar» del juego (tools/make-update.py), los de todos los sistemas juntos, en
# out/package/<nombre>-update: un manifiesto y dos .bin. Se suben a la release junto con los zips después de firmar el
# manifiesto (Modding/tools/sign-update.sh silksong <carpeta>), que añade su .sig
UPDATE_DIR="$PACKAGE_DIR/$NAME-update"
rm -rf "$UPDATE_DIR"
mkdir -p "$UPDATE_DIR"
UPDATE_SOURCES=("windows=$(cygpath -w "$ZIP")")
if [ -n "$BEPINEX_LINUX_ZIP" ]; then
  UPDATE_SOURCES+=("macos=$(cygpath -w "$PACKAGE_DIR/$NAME-macOS.zip")" "linux=$(cygpath -w "$PACKAGE_DIR/$NAME-Linux.zip")")
fi
python -I "$(cygpath -w "$ROOT/tools/make-update.py")" "$(cygpath -w "$UPDATE_DIR")" "$VERSION" "${UPDATE_SOURCES[@]}" ||
  fail "no se armaron los archivos de Actualizar"
echo "out/package/$NAME.zip ($(( $(stat -c %s "$ZIP") / 1024 )) KB)"
if [ -z "$BEPINEX_LINUX_ZIP" ]; then
  # Una release necesita los tres sistemas: sin los zips de BepInEx de Linux y macOS, los jugadores de Mac y Linux se
  # quedan sin paquete y sin el botón «Actualizar»
  echo "AVISO: solo Windows. Para la release: bash tools/package.sh <Windows> <Linux> <macOS> (zips de tools/bepinex.json)" >&2
fi
echo "SHA-256: $(sha256sum "$ZIP" | cut -d' ' -f1)"
