"""Archivos para el botón «Actualizar» del juego (src/SilksongCoop/Game/Updater.cs), a partir de los paquetes ya armados
de cada sistema (el zip de out/package o su carpeta files/). Salen cuatro archivos para la release, en vez de los 15 de
antes (manifiesto, firma y archivos sueltos por sistema):

- SilksongCoop-update-mod.bin: los archivos del mod (BepInEx/plugins/SilksongCoop/SilksongCoop.*), lo que cambia en casi
  todas las versiones. Seguidos y sin repetir: si el de un sistema es igual al de otro, va una sola vez.
- SilksongCoop-update-libs.bin: lo demás (BouncyCastle, BepInEx/core y el cargador de la carpeta del juego: winhttp.dll y
  doorstop en Windows, libdoorstop y run_bepinex.sh en macOS y Linux), de todos los sistemas y sin repetir. El mod solo
  lo baja si alguno de los suyos cambió.
- SilksongCoop-update-all.json: el manifiesto de todos los sistemas, sin firmar (se firma aparte con
  Modding/tools/sign-update.sh, con la clave que no está en este repositorio, y sale SilksongCoop-update-all.json.sig).
  Lleva las versiones del juego con las que funciona (las de src/SilksongCoop/Plugin/SupportedGameBuilds.cs; con otra, el
  mod pide el instalador; «game» es la última, la de la compilación) y la de BepInEx (tools/bepinex.json); por sistema,
  dónde va cada archivo y de qué parte de qué .bin sale.
- Nada del juego ni de otros mods: lo que no sea del mod ni de BepInEx hace fallar el script, para que no se pierda nada sin
  avisar.

Uso: python -I tools/make-update.py <carpeta de salida> <versión> <sistema>=<zip del paquete o carpeta files/> [...]
     (sistema: windows, macos o linux; al menos windows)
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


def game_versions():
    """Las versiones del juego con las que funciona el mod; la última es la de la compilación."""
    with open(os.path.join(ROOT, "src", MOD, "Plugin", "SupportedGameBuilds.cs"), encoding="utf-8") as f:
        labels = re.findall(r'\("[0-9A-Fa-f]{64}",\s*"([^"]+)"\)', f.read())
    if not labels:
        fail("no encontré versiones del juego en src/SilksongCoop/Plugin/SupportedGameBuilds.cs")
    return list(dict.fromkeys(labels))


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


def classify(files_in, platform):
    """Del paquete de un sistema: (archivos del mod, de BepInEx y BouncyCastle). Falla si lleva algo que no puede ir."""
    mod, libs, odd = [], [], []
    for path in sorted(files_in):
        name = path.rsplit("/", 1)[-1]
        ext = os.path.splitext(name)[1].lower()
        if path.startswith(MOD_PREFIX) and "/" not in path[len(MOD_PREFIX):] and ext in EXTENSIONS:
            (mod if name.startswith(MOD + ".") else libs).append(path)
        elif path.startswith(CORE_PREFIX) and "/" not in path[len(CORE_PREFIX):] and ext in EXTENSIONS:
            libs.append(path)
        elif path in LOADER[platform]:
            libs.append(path)
        elif path not in IGNORED:
            odd.append(path)
    if odd:
        fail(f"{platform}: el paquete lleva archivos que el botón no puede actualizar: {', '.join(odd[:8])}")
    if f"{MOD_PREFIX}{MOD}.dll" not in mod:
        fail(f"{platform}: falta {MOD_PREFIX}{MOD}.dll en el paquete")
    if "BepInEx/core/BepInEx.dll" not in libs or len(mod) + len(libs) > MAX_FILES:
        fail(f"{platform}: el paquete no parece el del mod con BepInEx")
    return mod, libs


class Blob:
    """Un .bin publicado: los archivos seguidos, cada contenido una sola vez aunque lo lleven varios sistemas."""

    def __init__(self, name):
        self.name = name
        self.data = bytearray()
        self.at = {}

    def add(self, data):
        digest = sha256(data)
        if digest not in self.at:
            self.at[digest] = len(self.data)
            self.data += data
        return self.at[digest], digest


def main():
    if len(sys.argv) < 4:
        fail("uso: make-update.py <carpeta de salida> <versión> <sistema>=<zip o carpeta files/> [...]")
    out, version = sys.argv[1], sys.argv[2]
    sources = {}
    for arg in sys.argv[3:]:
        platform, _, source = arg.partition("=")
        if platform not in PLATFORMS or not source or platform in sources:
            fail(f"argumento no válido: {arg} (sistema=paquete, con windows, macos o linux una vez cada uno)")
        sources[platform] = source
    if "windows" not in sources:
        fail("falta el paquete de windows")

    mod_blob, libs_blob = Blob(f"{MOD}-update-mod.bin"), Blob(f"{MOD}-update-libs.bin")
    platforms, counts = {}, []
    for platform in PLATFORMS:
        if platform not in sources:
            continue
        files_in = package_files(sources[platform])
        mod, libs = classify(files_in, platform)
        files = []
        for blob, paths in ((mod_blob, mod), (libs_blob, libs)):
            for path in paths:
                data = files_in[path]
                offset, digest = blob.add(data)
                files.append({"path": path, "asset": blob.name, "offset": offset, "size": len(data), "sha256": digest})
        platforms[platform] = {"files": files}
        counts.append(f"{platform} {len(mod)}+{len(libs)}")

    os.makedirs(out, exist_ok=True)
    assets = []
    for blob in (mod_blob, libs_blob):
        with open(os.path.join(out, blob.name), "wb") as f:
            f.write(blob.data)
        assets.append({"name": blob.name, "size": len(blob.data), "sha256": sha256(bytes(blob.data))})

    games, loader = game_versions(), bepinex_version()
    manifest = {
        "mod": MOD,
        "version": version,
        "format": 2,
        "game": games[-1],
        "games": games,
        "bepinex": loader,
        "assets": assets,
        "platforms": platforms,
    }
    path = os.path.join(out, f"{MOD}-update-all.json")
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write(json.JSONEncoder(indent=2).encode(manifest))
        f.write("\n")
    print(f"{os.path.basename(path)}: archivos (mod+resto) {', '.join(counts)}; {mod_blob.name} "
          f"{len(mod_blob.data) // 1024} KB, {libs_blob.name} {len(libs_blob.data) // 1024} KB; BepInEx {loader}, "
          f"Silksong {', '.join(games)}; falta firmarlo")


if __name__ == "__main__":
    main()
