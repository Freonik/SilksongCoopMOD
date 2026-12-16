using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using SilksongCoop.Plugin;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;
using UnityEngine.Networking;

namespace SilksongCoop.Game;

/// <summary>
/// Actualizar desde el juego (botón de Multijugador): baja los archivos que cambiaron, del mod y de BepInEx, no el paquete
/// entero.
/// <list type="bullet">
/// <item>Cada versión publica un solo manifiesto para todos los sistemas (<c>SilksongCoop-update-all.json</c>) con la
/// versión, las del juego con las que funciona y la de BepInEx, cada archivo publicado con su tamaño y su SHA-256, y por
/// sistema dónde va cada archivo instalado y de qué parte de qué archivo publicado sale; y su firma Ed25519 (<c>.sig</c>).
/// Los archivos publicados son dos: lo del mod, que cambia en cada versión, y lo que casi nunca cambia (BouncyCastle y
/// BepInEx de los tres sistemas), que solo se baja si algo de ello cambió. Hasta la 0.65.0 había un manifiesto, una firma y
/// archivos sueltos por sistema (18 archivos en la release). Solo se acepta firmado con la clave cuya parte pública va aquí: un archivo
/// cambiado en la descarga o colado en una versión no se instala.</item>
/// <item>Solo se cambian archivos <c>.dll</c>, <c>.pdb</c> y <c>.xml</c> de la carpeta del mod
/// (<c>BepInEx/plugins/SilksongCoop</c>) y de <c>BepInEx/core</c>, y los del cargador de BepInEx en la carpeta del juego
/// (<see cref="LoaderFiles"/>); nada de otros mods, de su configuración ni del juego. BepInEx (su carpeta <c>core</c> y el
/// cargador) solo se cambia si lo puso el instalador (<see cref="LoaderIsOurs"/>): uno que ya tenía el jugador se deja como
/// está. En <c>run_bepinex.sh</c> se conserva el juego que apuntó el instalador (<c>executable_name</c>).</item>
/// <item>Si la versión nueva es para otra versión de Silksong, no se toca nada: se ofrece el instalador.</item>
/// <item>Nada se ejecuta: los archivos nuevos se dejan en su sitio (el actual se aparta con otro nombre, que el sistema
/// deja aunque esté cargado) y el juego los carga al abrirse otra vez. Lo apartado se borra en el siguiente arranque.</item>
/// <item>Si algo falla a mitad, o un antivirus se lleva un archivo descargado, se deshace todo y el juego sigue con la
/// versión que tenía.</item>
/// </list>
/// Nunca empieza solo: solo con el botón.
/// </summary>
internal static class Updater {
    public enum Stage {
        /// <summary>Sin empezar (o no hay nada que instalar desde el juego).</summary>
        Idle,

        Downloading,

        /// <summary>Instalada: se usa al volver a abrir el juego.</summary>
        Ready,

        /// <summary>Esa versión es para otra versión del juego: con el instalador.</summary>
        NeedsInstaller,

        Failed
    }

    /// <summary>Clave pública Ed25519 de las actualizaciones (la privada nunca sale del PC donde se firman las versiones).</summary>
    private const string PublicKey = "L2JW8hod/UOxcDf2dDiawZdhNZPsHTlVJl/oiMm972Q=";

    private const string ModName = "SilksongCoop";

    /// <summary>La carpeta del mod, relativa a la del juego, en las rutas del manifiesto.</summary>
    private const string ModPrefix = "BepInEx/plugins/SilksongCoop/";

    /// <summary>La carpeta de BepInEx con sus ensamblados, relativa a la del juego.</summary>
    private const string CorePrefix = "BepInEx/core/";

    /// <summary>En las carpetas del mod y de BepInEx: solo ensamblados, sus símbolos y su documentación.</summary>
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase) { ".dll", ".pdb", ".xml" };

    /// <summary>
    /// Los del cargador de BepInEx (UnityDoorstop) en la carpeta del juego, por su nombre exacto: el de Windows y los de
    /// macOS y Linux. Nada más de esa carpeta se puede tocar.
    /// </summary>
    private static readonly HashSet<string> LoaderFiles = new(StringComparer.Ordinal) {
        "winhttp.dll", "doorstop_config.ini", ".doorstop_version", "libdoorstop.dylib", "libdoorstop.so", "run_bepinex.sh"
    };

    private const int MaxManifestBytes = 256 * 1024;
    private const long MaxAssetBytes = 64L * 1024 * 1024;
    private const long MaxTotalBytes = 160L * 1024 * 1024;
    private const int MaxFiles = 64;
    private const int TimeoutSeconds = 120;

    /// <summary>Lo apartado al actualizar: <c>SilksongCoop.dll.sscoop-old-&lt;hora&gt;</c> (BepInEx solo carga <c>.dll</c>).</summary>
    private const string OldTag = ".sscoop-old-";

    private const string NewSuffix = ".sscoop-new";

    /// <summary>Lo que la versión nueva ya no usa (<c>Viejo.dll.sscoop-gone-&lt;hora&gt;</c>): al arrancar se borra siempre, no
    /// se devuelve aunque falte el original.</summary>
    private const string RetiredTag = ".sscoop-gone-";

    /// <summary>Lo que llevan en el nombre todos los archivos temporales del actualizador.</summary>
    private const string OwnMark = ".sscoop-";

    /// <summary>Lista de cambios del instalador (relativa a la carpeta del juego): lo que añade una actualización de BepInEx
    /// se apunta ahí para que desinstalar lo quite.</summary>
    private const string InstallerManifest = "SilksongCoop-install/manifest.txt";

    /// <summary>El arranque de BepInEx en macOS y Linux: el instalador le apunta el juego que abre (<c>executable_name</c>).</summary>
    private const string RunScript = "run_bepinex.sh";

    /// <summary>La línea del juego en <see cref="RunScript"/> (la misma que cambia <c>tools/installer/unix/install.sh</c>).</summary>
    private static readonly Regex ExecutableLine = new("^executable_name=\"(?<name>[^\"\r\n]*)\"[ \t]*$", RegexOptions.Multiline);

    public static Stage Current { get; private set; } = Stage.Idle;

    /// <summary>De 0 a 1 mientras descarga.</summary>
    public static float Progress { get; private set; }

    /// <summary>Por qué falló (para el jugador), si falló.</summary>
    public static string Error { get; private set; }

    /// <summary>La versión que se está instalando o ya quedó instalada.</summary>
    public static string TargetVersion { get; private set; }

    public static event Action Changed;

    /// <summary>Nombre del sistema en los archivos publicados; null si no hay paquete para este sistema.</summary>
    private static string Platform => Application.platform switch {
        RuntimePlatform.WindowsPlayer => "windows",
        RuntimePlatform.OSXPlayer => "macos",
        RuntimePlatform.LinuxPlayer => "linux",
        _ => null
    };

    /// <summary>
    /// El manifiesto de todos los sistemas. Lleva «-update-» y termina en «.json», como lo busca el firmador
    /// (<c>Modding/tools/sign-update.sh</c>).
    /// </summary>
    private const string ManifestName = ModName + "-update-all.json";

    /// <summary>Si la versión nueva publicada se puede instalar desde el juego (trae manifiesto y firma para este sistema).</summary>
    public static bool Available =>
        PublicKey.Length == 44 && UpdateCheck.NewerAvailable && Platform != null && ModFolder != null &&
        UpdateCheck.LatestAssets.ContainsKey(ManifestName) && UpdateCheck.LatestAssets.ContainsKey(ManifestName + ".sig");

    /// <summary>La versión de BepInEx que carga el mod (la release oficial que pone el instalador).</summary>
    private static string BepInExVersion {
        get {
            var version = typeof(Paths).Assembly.GetName().Version;
            return version == null ? null : version.Revision >= 0 ? version.ToString(4) : version.ToString(3);
        }
    }

    /// <summary>
    /// Carpeta del mod (la del SilksongCoop.dll cargado), o null si no es <c>BepInEx/plugins/SilksongCoop</c> del juego (donde
    /// lo pone el instalador): solo ahí se actualiza.
    /// </summary>
    private static string ModFolder {
        get {
            try {
                var mod = Path.GetDirectoryName(typeof(CoopPlugin).Assembly.Location);
                if (string.IsNullOrEmpty(mod) || string.IsNullOrEmpty(Paths.GameRootPath)) {
                    return null;
                }

                var expected = Path.GetFullPath(Path.Combine(Paths.GameRootPath, ModPrefix.TrimEnd('/')));
                return string.Equals(Path.GetFullPath(mod).TrimEnd(Path.DirectorySeparatorChar), expected.TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase)
                    ? expected
                    : null;
            } catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException) {
                return null;
            }
        }
    }

    /// <summary>
    /// Al arrancar: borra lo que apartó una actualización anterior y lo que quedó a medias. Un archivo apartado solo se borra
    /// si el de su nombre original está en su sitio; si no (la actualización se cortó a mitad), vuelve a su nombre.
    /// </summary>
    public static void CleanUp() {
        var mod = ModFolder;
        if (mod == null) {
            return;
        }

        var removed = 0;
        var restored = 0;
        var root = Paths.GameRootPath;
        foreach (var folder in new[] { mod, Path.Combine(root, CorePrefix.TrimEnd('/')), root }) {
            CleanFolder(folder, ref removed, ref restored);
        }

        if (removed > 0 || restored > 0) {
            Log.Info($"Actualizar: borrados {removed} archivos que apartó la actualización anterior" +
                     (restored > 0 ? $"; devueltos {restored} que faltaban" : string.Empty));
        }
    }

    private static void CleanFolder(string folder, ref int removed, ref int restored) {
        if (!Directory.Exists(folder)) {
            return;
        }

        try {
            var files = Directory.GetFiles(folder);
            foreach (var file in files.Where(f => f.EndsWith(NewSuffix, StringComparison.OrdinalIgnoreCase) ||
                                                  Path.GetFileName(f).IndexOf(RetiredTag, StringComparison.OrdinalIgnoreCase) > 0)) {
                removed += TryDelete(file) ? 1 : 0;
            }

            var old = files.Where(f => Path.GetFileName(f).IndexOf(OldTag, StringComparison.OrdinalIgnoreCase) > 0)
                .GroupBy(f => f.Substring(0, f.LastIndexOf(OldTag, StringComparison.OrdinalIgnoreCase)), StringComparer.OrdinalIgnoreCase);
            foreach (var group in old) {
                // El más reciente primero (la hora va en el nombre: yyyyMMddHHmmss)
                var copies = group.OrderByDescending(f => f, StringComparer.Ordinal).ToList();
                if (!File.Exists(group.Key)) {
                    try {
                        File.Move(copies[0], group.Key);
                        copies.RemoveAt(0);
                        restored++;
                        Log.Warn($"Actualizar: {Path.GetFileName(group.Key)} faltaba (actualización cortada); vuelve el que estaba");
                    } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                        Log.Error($"Actualizar: falta {Path.GetFileName(group.Key)} y no se pudo devolver: {e.Message}");
                        continue;
                    }
                }

                removed += copies.Count(TryDelete);
            }
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            Log.Warn($"Actualizar: no se pudo revisar {Path.GetFileName(folder)}: {e.Message}");
        }
    }

    private static bool TryDelete(string file) {
        try {
            File.Delete(file);
            return true;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            Log.Warn($"Actualizar: no se pudo borrar {Path.GetFileName(file)} de una actualización anterior: {e.Message}");
            return false;
        }
    }

    /// <summary>Empieza a instalar la versión nueva (botón de Multijugador). Si ya está en marcha o hecha, nada.</summary>
    public static void Begin(MonoBehaviour host) {
        if (Current is Stage.Downloading or Stage.Ready || !Available || host == null) {
            return;
        }

        host.StartCoroutine(Guarded(Run(UpdateCheck.Latest, UpdateCheck.LatestAssets.ToDictionary(p => p.Key, p => p.Value))));
    }

    /// <summary>Un error inesperado no deja el botón en «Actualizando» para siempre: termina en Failed.</summary>
    private static IEnumerator Guarded(IEnumerator inner) {
        while (true) {
            object current;
            try {
                if (!inner.MoveNext()) {
                    yield break;
                }

                current = inner.Current;
            } catch (Exception e) {
                Log.Error("Actualizar: error inesperado", e);
                Fail(Lang.T("error inesperado", "unexpected error"), e.GetType().Name);
                yield break;
            }

            yield return current;
        }
    }

    private static void Set(Stage stage, string error = null) {
        Current = stage;
        Error = error;
        Changed?.Invoke();
    }

    private static IEnumerator Run(string version, Dictionary<string, string> urls) {
        TargetVersion = version;
        Progress = 0f;
        Set(Stage.Downloading);
        Log.Info($"Actualizar: bajando la {version} para {Platform}");

        // 1. Manifiesto y firma
        byte[] manifestBytes = null;
        byte[] signatureBytes = null;
        yield return Download(urls[ManifestName], MaxManifestBytes, null, bytes => manifestBytes = bytes);
        yield return Download(urls[ManifestName + ".sig"], 4096, null, bytes => signatureBytes = bytes);
        if (manifestBytes == null || signatureBytes == null) {
            Fail(Lang.T("no se pudo descargar la lista de archivos", "couldn't download the file list"), "manifiesto o firma sin descargar");
            yield break;
        }

        if (!SignatureValid(manifestBytes, signatureBytes)) {
            Fail(Lang.T("la firma de la descarga no es válida", "the download's signature isn't valid"), "firma no válida");
            yield break;
        }

        Manifest manifest;
        try {
            manifest = Manifest.Parse(manifestBytes, Platform);
        } catch (Exception e) when (e is JsonException or InvalidCastException or FormatException or ArgumentException or OverflowException) {
            Fail(Lang.T("la lista de archivos está dañada", "the file list is damaged"), $"manifiesto ilegible: {e.Message}");
            yield break;
        }

        var problem = manifest.Problem(version, Platform);
        if (problem != null) {
            Fail(Lang.T("la lista de archivos no es de esta versión", "the file list isn't for this version"), problem);
            yield break;
        }

        // 2. Para otra versión del juego: con el instalador (la nueva solo sirve con las versiones del juego que dice)
        if (!manifest.Games.Contains(CoopPlugin.GameLabel)) {
            Log.Info($"Actualizar: la {version} es para Silksong {string.Join(", ", manifest.Games)} y este es {CoopPlugin.GameLabel}: " +
                     "hace falta el instalador");
            Set(Stage.NeedsInstaller);
            yield break;
        }

        var root = Paths.GameRootPath;
        if (ModFolder == null || string.IsNullOrEmpty(root)) {
            Fail(Lang.T("el mod no está en la carpeta donde lo pone el instalador", "the mod isn't in the folder the installer uses"),
                "carpeta del mod inesperada");
            yield break;
        }

        // 3. Solo lo que cambió, y cada archivo publicado una vez aunque lleve varios. BepInEx solo si es del instalador: el
        // que ya tenía el jugador (el instalador lo dejó como estaba) no se toca
        var loaderOurs = LoaderIsOurs(root);
        var wanted = manifest.Files.Where(f => loaderOurs || f.Path.StartsWith(ModPrefix, StringComparison.Ordinal)).ToList();
        if (!loaderOurs && wanted.Count < manifest.Files.Count) {
            Log.Info("Actualizar: BepInEx no lo puso el instalador (o falta su lista): solo se cambia el mod" +
                     (manifest.BepInEx != BepInExVersion ? $"; la {version} trae BepInEx {manifest.BepInEx} y aquí sigue el {BepInExVersion}" : string.Empty));
        } else if (loaderOurs && manifest.BepInEx != BepInExVersion) {
            Log.Info($"Actualizar: la {version} trae BepInEx {manifest.BepInEx} (aquí {BepInExVersion}): también se cambia");
        }

        var changed = wanted.Where(f => !Installed(root, f)).ToList();
        var retired = Leftovers(manifest);
        if (changed.Count == 0 && retired.Count == 0) {
            Log.Info($"Actualizar: los archivos de la {version} ya estaban; se usará al volver a abrir el juego");
            Set(Stage.Ready);
            yield break;
        }

        var needed = changed.Select(f => f.Asset).Distinct().Select(name => manifest.Assets[name]).ToList();
        var total = Math.Max(1L, needed.Sum(a => a.Size));
        var done = 0L;
        var files = new List<(UpdateFile file, string target, byte[] data, string sha256)>();
        foreach (var asset in needed) {
            if (!urls.TryGetValue(asset.Name, out var url)) {
                Fail(Lang.T("falta un archivo en la versión publicada", "a file is missing from the release"), $"sin el archivo publicado {asset.Name}");
                yield break;
            }

            byte[] bytes = null;
            var before = done;
            yield return Download(url, asset.Size, p => {
                Progress = (before + p * asset.Size) / total;
                Changed?.Invoke();
            }, b => bytes = b);
            if (bytes == null || bytes.LongLength != asset.Size ||
                !string.Equals(Sha256(bytes, 0, bytes.Length), asset.Sha256, StringComparison.OrdinalIgnoreCase)) {
                Fail(Lang.T("un archivo llegó incompleto o cambiado", "a file arrived incomplete or altered"), $"{asset.Name}: tamaño o SHA-256 distintos");
                yield break;
            }

            // 4. Cada archivo sale de su parte del publicado y se comprueba otra vez
            foreach (var file in changed.Where(f => f.Asset == asset.Name)) {
                var data = new byte[file.Size];
                Buffer.BlockCopy(bytes, (int) file.Offset, data, 0, (int) file.Size);
                if (!string.Equals(Sha256(data, 0, data.Length), file.Sha256, StringComparison.OrdinalIgnoreCase)) {
                    Fail(Lang.T("un archivo llegó incompleto o cambiado", "a file arrived incomplete or altered"), $"{file.Path}: SHA-256 distinto");
                    yield break;
                }

                // Lo que apuntó el instalador en el archivo instalado se conserva (ya comprobado lo publicado)
                var target = Target(root, file);
                var local = KeepLocalSettings(file, target, data);
                files.Add((file, target, local, ReferenceEquals(local, data) ? file.Sha256 : Sha256(local, 0, local.Length)));
            }

            done += asset.Size;
        }

        Progress = 1f;
        Changed?.Invoke();

        // 5. Se dejan al lado, se espera un momento (un antivirus puede llevárselos) y se comprueban antes de cambiarlos
        string error = null;
        try {
            foreach (var (_, target, data, _) in files) {
                // Si ya existe, se copia primero para que el nuevo herede sus permisos (en macOS y Linux, run_bepinex.sh
                // tiene que seguir siendo ejecutable) y luego se escribe encima
                if (File.Exists(target)) {
                    File.Copy(target, target + NewSuffix, true);
                }

                File.WriteAllBytes(target + NewSuffix, data);
            }
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            error = e.Message;
        }

        if (error != null) {
            DeleteStaged(files.Select(f => f.target));
            Fail(Lang.T("no se pudo escribir en la carpeta del juego", "couldn't write to the game folder"), $"al dejar los archivos: {error}");
            yield break;
        }

        yield return new WaitForSecondsRealtime(1.5f);
        foreach (var (file, target, _, sha256) in files) {
            if (!SameFile(target + NewSuffix, sha256)) {
                DeleteStaged(files.Select(f => f.target));
                Fail(Lang.T("el antivirus bloqueó la actualización", "your antivirus blocked the update"),
                    $"{file.Path}: el archivo descargado desapareció o cambió en el disco");
                yield break;
            }
        }

        var added = files.Where(f => !File.Exists(f.target)).Select(f => f.file.Path).ToList();
        error = Swap(files.Select(f => f.target).ToList(), retired, out var undone);
        if (error != null) {
            DeleteStaged(files.Select(f => f.target));
            if (undone) {
                Fail(Lang.T("no se pudieron cambiar los archivos", "couldn't replace the files"), error);
            } else {
                Fail(Lang.T("no se pudieron cambiar los archivos ni dejarlos como estaban; si el juego no abre, usa el instalador",
                    "couldn't replace the files or put them back; if the game doesn't start, use the installer"), $"{error} (sin deshacer del todo)");
            }

            yield break;
        }

        NoteAddedForUninstall(root, added);
        var loader = files.Count(f => !f.file.Path.StartsWith(ModPrefix, StringComparison.Ordinal));
        Log.Info($"Actualizar: la {version} queda instalada ({files.Count} archivos, {loader} de BepInEx, {done / 1024} KB bajados" +
                 (retired.Count > 0 ? $"; apartados {retired.Count} que ya no usa: {string.Join(", ", retired.Select(Path.GetFileName))}" : string.Empty) +
                 "); se usará al volver a abrir el juego");
        Set(Stage.Ready);
    }

    private static void Fail(string forPlayer, string forLog) {
        Log.Warn($"Actualizar: no se pudo instalar la {TargetVersion}: {forLog}");
        Set(Stage.Failed, forPlayer);
    }

    /// <summary>Ruta completa de un archivo del manifiesto (ya comprobado: carpeta del mod, BepInEx/core o el cargador).</summary>
    private static string Target(string root, UpdateFile file) =>
        Path.Combine(root, file.Path.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>
    /// Si BepInEx lo puso el instalador: su lista (<see cref="InstallerManifest"/>, la escriben el de Windows y el de macOS y
    /// Linux) tiene líneas <c>loader|</c>. Sin lista (mod puesto a mano o instalación antigua de macOS y Linux) o sin esas
    /// líneas (ya había un BepInEx), BepInEx es del jugador y no se cambia.
    /// </summary>
    private static bool LoaderIsOurs(string root) {
        try {
            var list = Path.Combine(root, InstallerManifest.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(list) && File.ReadAllLines(list).Any(line => line.StartsWith("loader|", StringComparison.Ordinal));
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) {
            Log.Warn($"Actualizar: no se pudo leer la lista del instalador ({e.Message}): BepInEx no se cambia");
            return false;
        }
    }

    /// <summary>
    /// Si el archivo instalado ya es el de la versión nueva. En <see cref="RunScript"/> no cuenta el juego que apuntó el
    /// instalador: se compara con esa línea como viene en BepInEx (<c>executable_name=""</c>).
    /// </summary>
    private static bool Installed(string root, UpdateFile file) {
        var target = Target(root, file);
        if (file.Path != RunScript) {
            return SameFile(target, file.Sha256);
        }

        try {
            if (!File.Exists(target)) {
                return false;
            }

            var bytes = File.ReadAllBytes(target);
            var stock = WithExecutable(bytes, "executable_name=\"\"") ?? bytes;
            return string.Equals(Sha256(stock, 0, stock.Length), file.Sha256, StringComparison.OrdinalIgnoreCase);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            return false;
        }
    }

    /// <summary>
    /// El archivo nuevo con lo que el instalador apuntó en el que hay: en <see cref="RunScript"/>, el juego que abre (sin
    /// él, arrancar fuera de Steam no encuentra el juego). Solo se copia esa línea del archivo que ya está en este PC; lo
    /// demás es lo publicado y firmado. Devuelve el mismo array si no hay nada que conservar.
    /// </summary>
    private static byte[] KeepLocalSettings(UpdateFile file, string target, byte[] data) {
        if (file.Path != RunScript) {
            return data;
        }

        try {
            if (!File.Exists(target)) {
                return data;
            }

            var current = ExecutableLine.Match(Encoding.UTF8.GetString(File.ReadAllBytes(target)));
            if (!current.Success || current.Groups["name"].Value.Length == 0) {
                return data;
            }

            var kept = WithExecutable(data, current.Value);
            if (kept == null) {
                Log.Warn($"Actualizar: el {RunScript} nuevo no tiene la línea executable_name: vuelve a ejecutar el instalador");
                return data;
            }

            return kept;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            Log.Warn($"Actualizar: no se pudo leer el {RunScript} que hay ({e.Message}): vuelve a ejecutar el instalador si no arranca");
            return data;
        }
    }

    /// <summary>
    /// <paramref name="script"/> con su línea <c>executable_name="..."</c> cambiada por <paramref name="line"/>; null si no la
    /// tiene o no es texto UTF-8 que se pueda reescribir sin cambiar nada más.
    /// </summary>
    private static byte[] WithExecutable(byte[] script, string line) {
        var text = Encoding.UTF8.GetString(script);
        if (!Encoding.UTF8.GetBytes(text).SequenceEqual(script)) {
            return null;
        }

        var match = ExecutableLine.Match(text);
        if (!match.Success) {
            return null;
        }

        return Encoding.UTF8.GetBytes(text.Substring(0, match.Index) + line + text.Substring(match.Index + match.Length));
    }

    /// <summary>
    /// Ensamblados sueltos de la carpeta del mod que la versión nueva ya no lleva: BepInEx carga todos los .dll de las
    /// carpetas de plugins, así que uno que sobra se aparta. Solo en la del mod (es nuestra).
    /// </summary>
    private static List<string> Leftovers(Manifest manifest) {
        var keep = new HashSet<string>(manifest.Files.Where(f => f.Path.StartsWith(ModPrefix, StringComparison.Ordinal))
            .Select(f => f.Path.Substring(ModPrefix.Length)), StringComparer.OrdinalIgnoreCase);
        try {
            return Directory.GetFiles(ModFolder)
                .Where(path => {
                    var name = Path.GetFileName(path);
                    return AllowedExtensions.Contains(Path.GetExtension(name)) && !keep.Contains(name) &&
                           name.IndexOf(OwnMark, StringComparison.OrdinalIgnoreCase) < 0;
                })
                .ToList();
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            Log.Warn($"Actualizar: no se pudo revisar la carpeta del mod: {e.Message}");
            return new List<string>();
        }
    }

    /// <summary>
    /// Cambia los archivos: el actual se aparta (renombrar se puede aunque el juego lo tenga cargado) y el nuevo ocupa su
    /// sitio; los que sobran (<paramref name="retired"/>) solo se apartan. Si algo falla a mitad, lo ya cambiado vuelve como
    /// estaba. Devuelve el error, o null.
    /// </summary>
    private static string Swap(List<string> targets, List<string> retired, out bool undone) {
        undone = true;
        var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
        var moved = new List<(string target, string old)>();
        try {
            foreach (var target in targets) {
                var old = target + OldTag + stamp;
                if (File.Exists(target)) {
                    File.Move(target, old);
                    moved.Add((target, old));
                } else {
                    moved.Add((target, null));
                }

                File.Move(target + NewSuffix, target);
            }

            foreach (var path in retired) {
                var old = path + RetiredTag + stamp;
                File.Move(path, old);
                moved.Add((path, old));
            }

            return null;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            for (var i = moved.Count - 1; i >= 0; i--) {
                var (target, old) = moved[i];
                try {
                    // Lo nuevo que llegó a su sitio se devuelve a su nombre de espera (lo borra DeleteStaged)
                    if (File.Exists(target) && !File.Exists(target + NewSuffix)) {
                        File.Move(target, target + NewSuffix);
                    }

                    if (old != null && File.Exists(old)) {
                        File.Move(old, target);
                    }
                } catch (Exception undo) when (undo is IOException or UnauthorizedAccessException) {
                    undone = false;
                    Log.Error($"Actualizar: no se pudo devolver {Path.GetFileName(target)}: {undo.Message}");
                }
            }

            return e.Message;
        }
    }

    /// <summary>
    /// Los archivos nuevos de BepInEx se apuntan en la lista del instalador como suyos, para que desinstalar los quite como
    /// los que puso él; solo si BepInEx lo puso el instalador (si no, es del jugador y desinstalar no lo toca). La carpeta del
    /// mod la quita entera.
    /// </summary>
    private static void NoteAddedForUninstall(string root, List<string> added) {
        try {
            var list = Path.Combine(root, InstallerManifest.Replace('/', Path.DirectorySeparatorChar));
            var lines = added.Where(path => !path.StartsWith(ModPrefix, StringComparison.Ordinal)).Select(path => "loader|" + path).ToList();
            if (lines.Count == 0 || !File.Exists(list)) {
                return;
            }

            var existing = File.ReadAllText(list);
            if (existing.IndexOf("\nloader|", StringComparison.Ordinal) < 0 && !existing.StartsWith("loader|", StringComparison.Ordinal)) {
                return;
            }

            var separator = existing.Length == 0 || existing.EndsWith("\n", StringComparison.Ordinal) ? string.Empty : "\r\n";
            File.AppendAllText(list, separator + string.Join("\r\n", lines) + "\r\n", new UTF8Encoding(false));
            Log.Info($"Actualizar: {lines.Count} archivos nuevos de BepInEx apuntados para que desinstalar los quite");
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) {
            Log.Warn($"Actualizar: no se pudieron apuntar los archivos nuevos para desinstalar: {e.Message}");
        }
    }

    private static void DeleteStaged(IEnumerable<string> targets) {
        foreach (var target in targets) {
            try {
                File.Delete(target + NewSuffix);
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                Log.Warn($"Actualizar: no se pudo borrar {Path.GetFileName(target)}{NewSuffix}: {e.Message}");
            }
        }
    }

    private static IEnumerator Download(string url, long maxBytes, Action<float> progress, Action<byte[]> done) {
        if (!UpdateCheck.IsAllowedUrl(url)) {
            Log.Warn("Actualizar: dirección de descarga no permitida (solo https)");
            yield break;
        }

        using var request = UnityWebRequest.Get(url);
        request.SetRequestHeader("User-Agent", "SilksongCoop/" + CoopPlugin.ModVersion);
        request.timeout = TimeoutSeconds;
        var operation = request.SendWebRequest();
        while (!operation.isDone) {
            if ((long) request.downloadedBytes > maxBytes) {
                request.Abort();
                Log.Warn("Actualizar: la descarga es más grande de lo esperado; se corta");
                yield break;
            }

            progress?.Invoke(request.downloadProgress);
            yield return null;
        }

        if (request.result != UnityWebRequest.Result.Success) {
            Log.Warn($"Actualizar: falló una descarga: {request.error}");
            yield break;
        }

        var data = request.downloadHandler.data;
        if (data == null || data.LongLength > maxBytes) {
            Log.Warn("Actualizar: descarga vacía o más grande de lo esperado");
            yield break;
        }

        done(data);
    }

    private static bool SignatureValid(byte[] data, byte[] signatureText) {
        try {
            var signature = Convert.FromBase64String(Encoding.ASCII.GetString(signatureText).Trim());
            var verifier = new Ed25519Signer();
            verifier.Init(false, new Ed25519PublicKeyParameters(Convert.FromBase64String(PublicKey), 0));
            verifier.BlockUpdate(data, 0, data.Length);
            return verifier.VerifySignature(signature);
        } catch (Exception e) when (e is FormatException or ArgumentException) {
            return false;
        }
    }

    private static bool SameFile(string path, string sha256) {
        try {
            if (!File.Exists(path)) {
                return false;
            }

            var bytes = File.ReadAllBytes(path);
            return string.Equals(Sha256(bytes, 0, bytes.Length), sha256, StringComparison.OrdinalIgnoreCase);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            return false;
        }
    }

    private static string Sha256(byte[] data, int offset, int count) {
        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(data, offset, count);
        var builder = new StringBuilder(hash.Length * 2);
        foreach (var b in hash) {
            builder.Append(b.ToString("x2"));
        }

        return builder.ToString();
    }

    /// <summary>Un archivo publicado en la versión; puede llevar varios archivos instalados seguidos.</summary>
    private sealed class UpdateAsset {
        public string Name;
        public long Size;
        public string Sha256;
    }

    /// <summary>Un archivo instalado: dónde va (relativo a la carpeta del juego) y de qué parte de qué archivo publicado sale.</summary>
    private sealed class UpdateFile {
        public string Path;
        public string Asset;
        public long Offset;
        public long Size;
        public string Sha256;
    }

    /// <summary>El manifiesto de una versión (ya con la firma comprobada).</summary>
    private sealed class Manifest {
        public string Mod;
        public string Version;
        public string Platform;
        public string Game;

        /// <summary>Las versiones del juego con las que funciona (<c>games</c>; si no viene, solo <see cref="Game"/>).</summary>
        public readonly List<string> Games = new();

        public string BepInEx;
        public readonly Dictionary<string, UpdateAsset> Assets = new(StringComparer.Ordinal);
        public readonly List<UpdateFile> Files = new();
        private int _assetCount;

        /// <summary>
        /// Lee el manifiesto con los archivos de <paramref name="platform"/>: de <c>platforms.&lt;sistema&gt;.files</c>, o de
        /// <c>files</c> en uno de un solo sistema (el formato de antes, con <c>platform</c>).
        /// </summary>
        public static Manifest Parse(byte[] bytes, string platform) {
            var json = JObject.Parse(Encoding.UTF8.GetString(bytes));
            var manifest = new Manifest {
                Mod = json["mod"]?.Value<string>(),
                Version = json["version"]?.Value<string>(),
                Platform = json["platform"]?.Value<string>(),
                Game = json["game"]?.Value<string>(),
                BepInEx = json["bepinex"]?.Value<string>()
            };
            if (json["games"] is JArray games) {
                foreach (var game in games) {
                    var label = game?.Value<string>();
                    if (!string.IsNullOrEmpty(label) && !manifest.Games.Contains(label)) {
                        manifest.Games.Add(label);
                    }
                }
            } else if (!string.IsNullOrEmpty(manifest.Game)) {
                manifest.Games.Add(manifest.Game);
            }

            var fileList = json["files"];
            if (json["platforms"] is JObject platforms) {
                // Todos los sistemas en uno: si no trae este, Platform queda en null y Problem lo dice
                manifest.Platform = platform != null && platforms[platform] is JObject ? platform : null;
                fileList = manifest.Platform != null ? platforms[platform]["files"] : null;
            }

            if (json["assets"] is JArray assets) {
                foreach (var asset in assets) {
                    manifest._assetCount++;
                    var name = asset["name"]?.Value<string>();
                    if (name != null) {
                        manifest.Assets[name] = new UpdateAsset {
                            Name = name, Size = asset["size"]?.Value<long>() ?? -1, Sha256 = asset["sha256"]?.Value<string>()
                        };
                    }
                }
            }

            if (fileList is JArray files) {
                foreach (var file in files) {
                    manifest.Files.Add(new UpdateFile {
                        Path = file["path"]?.Value<string>(),
                        Asset = file["asset"]?.Value<string>(),
                        Offset = file["offset"]?.Value<long>() ?? -1,
                        Size = file["size"]?.Value<long>() ?? -1,
                        Sha256 = file["sha256"]?.Value<string>()
                    });
                }
            }

            return manifest;
        }

        /// <summary>Qué no cuadra con lo que se pidió (null si todo): otro mod, otra versión, otro sistema, archivos raros.</summary>
        public string Problem(string expectedVersion, string platform) {
            if (Mod != ModName) {
                return $"es de otro mod ({Mod})";
            }

            if (Version != expectedVersion || !UpdateCheck.IsNewer(Version, CoopPlugin.ModVersion)) {
                return $"es de la versión {Version}, no de la {expectedVersion}";
            }

            if (Platform != platform) {
                return Platform == null ? $"no trae archivos para {platform}" : $"es para {Platform}, no para {platform}";
            }

            if (Games.Count == 0 || string.IsNullOrEmpty(BepInEx) || Files.Count == 0 || Files.Count > MaxFiles ||
                Assets.Count == 0 || Assets.Count != _assetCount) {
                return "sin versión del juego o de BepInEx, sin archivos o con archivos publicados repetidos";
            }

            foreach (var asset in Assets.Values) {
                if (asset.Size <= 0 || asset.Size > MaxAssetBytes || !IsSha256(asset.Sha256)) {
                    return $"archivo publicado incompleto: {asset.Name}";
                }
            }

            if (Assets.Values.Sum(a => a.Size) > MaxTotalBytes) {
                return "la versión publicada es demasiado grande";
            }

            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Files) {
                if (!AllowedPath(file.Path) || !paths.Add(file.Path)) {
                    return $"ruta no permitida o repetida: {file.Path}";
                }

                if (file.Asset == null || !Assets.TryGetValue(file.Asset, out var asset) || file.Size <= 0 || file.Offset < 0 ||
                    file.Size > asset.Size || file.Offset > asset.Size - file.Size || !IsSha256(file.Sha256)) {
                    return $"archivo incompleto: {file.Path}";
                }
            }

            if (!paths.Contains(ModPrefix + ModName + ".dll")) {
                return $"sin {ModName}.dll";
            }

            return null;
        }

        private static bool IsSha256(string text) =>
            text is { Length: 64 } && text.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F');

        /// <summary>
        /// Solo un archivo suelto de la carpeta del mod o de <c>BepInEx/core</c>, con un nombre normal y extensión de
        /// ensamblado, o uno de los del cargador por su nombre exacto: nada de subir carpetas, rutas absolutas, otros mods,
        /// configuración ni nombres que borra la limpieza.
        /// </summary>
        private static bool AllowedPath(string path) {
            if (string.IsNullOrEmpty(path) || path.Length > 200) {
                return false;
            }

            if (LoaderFiles.Contains(path)) {
                return true;
            }

            var prefix = path.StartsWith(ModPrefix, StringComparison.Ordinal) ? ModPrefix
                : path.StartsWith(CorePrefix, StringComparison.Ordinal) ? CorePrefix
                : null;
            if (prefix == null) {
                return false;
            }

            var name = path.Substring(prefix.Length);
            return name.Length > 0 && name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) < 0 &&
                   name.IndexOfAny(new[] { '/', '\\', ':', '~' }) < 0 && !name.StartsWith(".", StringComparison.Ordinal) &&
                   AllowedExtensions.Contains(System.IO.Path.GetExtension(name)) &&
                   name.IndexOf(OwnMark, StringComparison.OrdinalIgnoreCase) < 0;
        }
    }
}
