"""Archivos para el botón «Actualizar» del juego (src/SilksongCoop/Game/Updater.cs), a partir del paquete ya armado de un
sistema (el zip de out/package o su carpeta files/).

- Cada archivo del mod (BepInEx/plugins/SilksongCoop/*.dll|pdb|xml) se publica suelto, con el sistema en el nombre
  (SilksongCoop-windows.dll): es lo que cambia en casi todas las versiones.
- Los de BepInEx (BepInEx/core/*.dll|pdb|xml y el cargador de la carpeta del juego: winhttp.dll y doorstop en Windows,
  libdoorstop y run_bepinex.sh en macOS y Linux) van seguidos en uno solo, SilksongCoop-bepinex-<sistema>.bin, que el mod
  solo baja si alguno cambió; el manifiesto dice dónde empieza y cuánto mide cada uno.
- SilksongCoop-update-<sistema>.json: el manifiesto, sin firmar (se firma aparte con Modding/tools/sign-update.sh, con la
  clave que no está en este repositorio). Lleva la versión del juego para la que es (la última de
  src/SilksongCoop/Plugin/SupportedGameBuilds.cs: con otra, el mod pide el instalador) y la de BepInEx (tools/bepinex.json).
- Nada del juego ni de otros mods: lo que no sea del mod ni de BepInEx hace fallar el script, para que no se pierda nada sin
  avisar.

Uso: python -I tools/make-update.py <zip del paquete o carpeta files/> <carpeta de salida> <windows|macos|linux> <versión>
"""
import hashlib
import io
import json
import os
import re
import sys
import zipfile

MOD = "SilksongCoop"
PLATFORMS = ("windows", "macos", "linux")
EXTENSIONS = {".dll", ".pdb", ".xml"}
MOD_PREFIX = f"BepInEx/plugins/{MOD}/"
CORE_PREFIX = "BepInEx/core/"
# Los del cargador en la carpeta del juego, por sistema (los mismos nombres que acepta el mod)
LOADER = {
    "windows": {"winhttp.dll", "doorstop_config.ini", ".doorstop_version"},
    "macos": {"libdoorstop.dylib", "run_bepinex.sh", ".doorstop_version"},
    "linux": {"libdoorstop.so", "run_bepinex.sh", ".doorstop_version"},
}
# De la release de BepInEx que no hace falta actualizar (documentación)
IGNORED = {"changelog.txt"}
MAX_FILES = 64
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def fail(message):
    print(f"make-update: {message}", file=sys.stderr)
    sys.exit(1)


def game_version():
    """La versión del juego para la que se compila el mod: la última de la lista de versiones comprobadas."""
    with open(os.path.join(ROOT, "src", MOD, "Plugin", "SupportedGameBuilds.cs"), encoding="utf-8") as f:
        labels = re.findall(r'\("[0-9A-Fa-f]{64}",\s*"([^"]+)"\)', f.read())
    if not labels:
        fail("no encontré versiones del juego en src/SilksongCoop/Plugin/SupportedGameBuilds.cs")
    return labels[-1]


def bepinex_version():
    """La versión de BepInEx que va en el paquete (la release fijada)."""
    with open(os.path.join(ROOT, "tools", "bepinex.json"), encoding="utf-8") as f:
        version = json.load(f).get("version")
    if not version:
        fail("no encontré la versión de BepInEx en tools/bepinex.json")
    return version


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def package_files(source):
    """Lo que el paquete copia a la carpeta del juego: ruta relativa (con /) -> bytes."""
    files = {}
    if os.path.isdir(source):
        for folder, _, names in os.walk(source):
            for name in names:
                full = os.path.join(folder, name)
                with open(full, "rb") as f:
                    files[os.path.relpath(full, source).replace(os.sep, "/")] = f.read()
        return files
    with zipfile.ZipFile(source) as archive:
        for entry in archive.infolist():
            if entry.is_dir():
                continue
            parts = entry.filename.split("/")
            # <carpeta del paquete>/files/<ruta>
            if len(parts) >= 3 and parts[1] == "files":
                files["/".join(parts[2:])] = archive.read(entry)
    if not files:
        fail(f"{source} no tiene la carpeta files/ de un paquete")
    return files


def main():
    if len(sys.argv) != 5 or sys.argv[3] not in PLATFORMS:
        fail("uso: make-update.py <zip del paquete o carpeta files/> <carpeta de salida> <windows|macos|linux> <versión>")
    source, out, platform, version = sys.argv[1:]
    files_in = package_files(source)

    mod, bepinex, odd = [], [], []
    for path in sorted(files_in):
        name = path.rsplit("/", 1)[-1]
        ext = os.path.splitext(name)[1].lower()
        if path.startswith(MOD_PREFIX) and "/" not in path[len(MOD_PREFIX):] and ext in EXTENSIONS:
            mod.append(path)
        elif path.startswith(CORE_PREFIX) and "/" not in path[len(CORE_PREFIX):] and ext in EXTENSIONS:
            bepinex.append(path)
        elif path in LOADER[platform]:
            bepinex.append(path)
        elif path not in IGNORED:
            odd.append(path)
    if odd:
        fail(f"el paquete lleva archivos que el botón no puede actualizar: {', '.join(odd[:8])}")
    if f"{MOD_PREFIX}{MOD}.dll" not in mod:
        fail(f"falta {MOD_PREFIX}{MOD}.dll en el paquete")
    if "BepInEx/core/BepInEx.dll" not in bepinex or len(mod) + len(bepinex) > MAX_FILES:
        fail("el paquete no parece el del mod con BepInEx")

    os.makedirs(out, exist_ok=True)
    assets, files = [], []
    for path in mod:
        data = files_in[path]
        stem, ext = os.path.splitext(path.rsplit("/", 1)[-1])
        asset = f"{stem}-{platform}{ext}"
        with open(os.path.join(out, asset), "wb") as f:
            f.write(data)
        assets.append({"name": asset, "size": len(data), "sha256": sha256(data)})
        files.append({"path": path, "asset": asset, "offset": 0, "size": len(data), "sha256": sha256(data)})

    blob_name = f"{MOD}-bepinex-{platform}.bin"
    blob = bytearray()
    for path in bepinex:
        data = files_in[path]
        files.append({"path": path, "asset": blob_name, "offset": len(blob), "size": len(data), "sha256": sha256(data)})
        blob += data
    with open(os.path.join(out, blob_name), "wb") as f:
        f.write(blob)
    assets.append({"name": blob_name, "size": len(blob), "sha256": sha256(bytes(blob))})

    game, loader = game_version(), bepinex_version()
    manifest = {
        "mod": MOD,
        "version": version,
        "platform": platform,
        "game": game,
        "bepinex": loader,
        "assets": assets,
        "files": files,
    }
    path = os.path.join(out, f"{MOD}-update-{platform}.json")
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write(json.JSONEncoder(indent=2).encode(manifest))
        f.write("\n")
    print(f"{os.path.basename(path)}: {len(mod)} archivos del mod y {len(bepinex)} de BepInEx {loader} "
          f"({len(blob) // 1024} KB juntos), para Silksong {game}; falta firmarlo")


if __name__ == "__main__":
    main()
