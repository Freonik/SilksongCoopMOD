"""Arma los paquetes de macOS y Linux: out/package/SilksongCoop-<versión>-macOS.zip y -Linux.zip.

Lo llama tools/package.sh con el mod ya compilado y limpio (sin rutas de este PC). Cada zip lleva una carpeta
SilksongCoop-<versión>-<sistema> con:
  Install SilksongCoop.command (macOS) o install.sh (Linux)   el instalador (tools/installer/unix/install.sh)
  LEEME.txt, README.txt                                       instrucciones (tools/installer/unix)
  LICENSE.txt, THIRD_PARTY_NOTICES.txt, licenses/             licencias, como en el paquete de Windows
  files/                                                      la release oficial de BepInEx 5 para ese sistema, sin
                                                              cambios, y BepInEx/plugins/SilksongCoop
  SHA256SUMS.txt                                              hashes de files/: el instalador comprueba el paquete
Las releases de BepInEx se comprueban contra el SHA-256 fijado en tools/bepinex.json y se leen sin descomprimirlas en
el disco. Los permisos de ejecución (instalador y run_bepinex.sh) van dentro del zip, para que el descompresor de macOS
y el de Linux los respeten.
Uso: python -I tools/package-unix.py <versión> <carpeta del mod compilado> <zip de Linux> <zip de macOS>
"""

import hashlib
import io
import json
import pathlib
import posixpath
import sys
import zipfile

ROOT = pathlib.Path(__file__).resolve().parent.parent
MOD_NAME = "SilksongCoop"
# Fecha fija dentro del zip: el mismo código da el mismo paquete
ZIP_DATE = (2026, 1, 1, 0, 0, 0)
# Lo que tiene que traer cada release de BepInEx (si no, no es la que esperamos)
REQUIRED = {
    "linux": ["run_bepinex.sh", "libdoorstop.so", "BepInEx/core/BepInEx.Preloader.dll", "BepInEx/core/BepInEx.dll"],
    "macos": ["run_bepinex.sh", "libdoorstop.dylib", "BepInEx/core/BepInEx.Preloader.dll", "BepInEx/core/BepInEx.dll"],
}
LABEL = {"linux": "Linux", "macos": "macOS"}
INSTALLER = {"linux": "install.sh", "macos": f"Install {MOD_NAME}.command"}
EXECUTABLE = {"run_bepinex.sh"}


def fail(message):
    print(f"package-unix.py: {message}", file=sys.stderr)
    sys.exit(1)


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def text(path, version):
    """Un texto del repositorio con la versión puesta y finales de línea de Unix."""
    content = path.read_text(encoding="utf-8-sig").replace("\r\n", "\n")
    return content.replace("@VERSION@", version).encode("utf-8")


def bepinex_files(zip_path, system, pin):
    """Los archivos de la release oficial de BepInEx, tal cual: ruta dentro de files/ -> bytes."""
    data = pathlib.Path(zip_path).read_bytes()
    if sha256(data).lower() != pin["sha256"].lower():
        fail(f"{zip_path} no es la release fijada {pin['asset']}: SHA-256 {sha256(data)}, se esperaba {pin['sha256']}")
    files = {}
    with zipfile.ZipFile(io.BytesIO(data)) as archive:
        for entry in archive.infolist():
            if entry.is_dir():
                continue
            name = posixpath.normpath(entry.filename.replace("\\", "/"))
            if name.startswith(("/", "../")) or name == ".." or ":" in name:
                fail(f"{pin['asset']} trae una ruta fuera de su carpeta: {entry.filename}")
            files[name] = archive.read(entry)
    for name in REQUIRED[system]:
        if name not in files:
            fail(f"{pin['asset']} no trae {name}")
    return files


def add(archive, name, data, executable=False):
    entry = zipfile.ZipInfo(name, ZIP_DATE)
    entry.create_system = 3  # Unix: así el descompresor usa los permisos de external_attr
    entry.external_attr = ((0o100755 if executable else 0o100644) & 0xFFFF) << 16
    entry.compress_type = zipfile.ZIP_DEFLATED
    archive.writestr(entry, data)


def build(system, version, plugin_dir, bepinex_zip, pin, out_dir):
    name = f"{MOD_NAME}-{version}-{LABEL[system]}"
    files = bepinex_files(bepinex_zip, system, pin)
    plugin_files = sorted(p for p in pathlib.Path(plugin_dir).iterdir() if p.is_file())
    if not any(p.name == f"{MOD_NAME}.dll" for p in plugin_files):
        fail(f"no está {MOD_NAME}.dll en {plugin_dir}")
    for path in plugin_files:
        files[f"BepInEx/plugins/{MOD_NAME}/{path.name}"] = path.read_bytes()

    sums = "".join(f"{sha256(files[path])}  ./files/{path}\n" for path in sorted(files))
    installer_dir = ROOT / "tools" / "installer" / "unix"
    zip_path = pathlib.Path(out_dir) / f"{name}.zip"
    zip_path.unlink(missing_ok=True)
    with zipfile.ZipFile(zip_path, "w") as archive:
        add(archive, f"{name}/{INSTALLER[system]}", text(installer_dir / "install.sh", version), executable=True)
        for readme in ("LEEME.txt", "README.txt", "CTIMNE.txt"):
            add(archive, f"{name}/{readme}", text(installer_dir / readme, version))
        add(archive, f"{name}/LICENSE.txt", text(ROOT / "LICENSE", version))
        add(archive, f"{name}/THIRD_PARTY_NOTICES.txt", text(ROOT / "THIRD_PARTY_NOTICES.txt", version))
        licenses = sorted((ROOT / "licenses").glob("*.txt"))
        if not licenses:
            fail("falta la carpeta licenses/")
        for license_path in licenses:
            add(archive, f"{name}/licenses/{license_path.name}", text(license_path, version))
        for path in sorted(files):
            add(archive, f"{name}/files/{path}", files[path], executable=posixpath.basename(path) in EXECUTABLE)
        add(archive, f"{name}/SHA256SUMS.txt", sums.encode("utf-8"))
    print(f"out/package/{zip_path.name} ({zip_path.stat().st_size // 1024} KB)")
    print(f"SHA-256: {sha256(zip_path.read_bytes())}")


def main():
    if len(sys.argv) != 5:
        fail("uso: python -I tools/package-unix.py <versión> <carpeta del mod compilado> <zip de Linux> <zip de macOS>")
    version, plugin_dir, linux_zip, macos_zip = sys.argv[1:]
    pins = json.loads((ROOT / "tools" / "bepinex.json").read_text(encoding="utf-8-sig")).get("unix") or {}
    for system in ("linux", "macos"):
        if system not in pins:
            fail(f"falta unix.{system} en tools/bepinex.json")
    out_dir = ROOT / "out" / "package"
    out_dir.mkdir(parents=True, exist_ok=True)
    build("linux", version, plugin_dir, linux_zip, pins["linux"], out_dir)
    build("macos", version, plugin_dir, macos_zip, pins["macos"], out_dir)


if __name__ == "__main__":
    main()
