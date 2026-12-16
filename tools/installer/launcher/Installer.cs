using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using static SilksongCoop.Setup.GameFiles;
using static SilksongCoop.Setup.Lang;

namespace SilksongCoop.Setup;

/// <summary>
/// Instalación y desinstalación de SilksongCoop en la carpeta del juego. La instalación comprueba el paquete, mira qué
/// cargador hay (BepInEx 5 ya puesto se deja; si no hay ninguno o solo quedan restos de uno sin su carpeta, instala el del
/// paquete; BepInEx 6 u otro cargador no se toca y se avisa), copia el mod a BepInEx\plugins\SilksongCoop y apunta lo que puso en SilksongCoop-install\manifest.txt.
/// La desinstalación deshace solo eso: el mod siempre, y BepInEx únicamente si lo puso el instalador y no quedan otros
/// plugins. No cambia ningún archivo del juego, así que no hay copias de nada. Los ajustes del mod
/// (BepInEx\SilksongCoop.settings.json) y las skins del jugador (Skins dentro de la carpeta del mod) se quedan.
/// <para>
/// Líneas del manifiesto (una por cambio, en el orden en que se hicieron):
/// <list type="bullet">
/// <item><c>added-dir|&lt;carpeta&gt;</c> y <c>added|&lt;archivo&gt;</c>: lo del mod que no existía.</item>
/// <item><c>loader-dir|&lt;carpeta&gt;</c> y <c>loader|&lt;archivo&gt;</c>: lo de BepInEx que puso el instalador.</item>
/// </list>
/// </para>
/// </summary>
internal sealed class Installer {
    private static readonly Encoding ManifestEncoding = new UTF8Encoding(true);
    private static readonly Encoding AppendEncoding = new UTF8Encoding(false);

    private const string ModPrefix = ModRelative + "/";

    /// <summary>Archivos que BepInEx y el mod crean al funcionar: se borran con BepInEx porque ya no sirven sin él.</summary>
    private static readonly string[] GeneratedRelatives = {
        "BepInEx/LogOutput.log", "BepInEx/SilksongCoop.log", "BepInEx/SilksongCoop.prev.log", "BepInEx/config/BepInEx.cfg"
    };

    private readonly string _packageRoot;
    private readonly IOutput _output;

    internal Installer(string packageRoot, IOutput output) {
        _packageRoot = packageRoot;
        _output = output;
    }

    /// <summary>Si ya se había empezado a cambiar el juego cuando falló la instalación (entonces la desinstalación lo deshace).</summary>
    internal bool Changing { get; private set; }

    private string Source => Path.Combine(_packageRoot, "files");

    /// <summary>
    /// Versión del paquete: la del SilksongCoop.dll que trae. No va escrita en el .exe, que así es el mismo archivo en
    /// todas las versiones del mod.
    /// </summary>
    internal static string PackageVersion(string packageRoot) =>
        DllVersion(Join(Path.Combine(packageRoot, "files"), $"{ModRelative}/{ModName}.dll"));

    /// <summary>Si junto al .exe están los archivos del paquete (no si se abrió desde dentro del .zip).</summary>
    internal static bool PackagePresent(string packageRoot) =>
        File.Exists(Path.Combine(packageRoot, "SHA256SUMS.txt")) && Directory.Exists(Path.Combine(packageRoot, "files"));

    private void Step(string text) => _output.Write(LogKind.Step, text);
    private void Note(string text) => _output.Write(LogKind.Note, text);
    private void Warn(string text) => _output.Write(LogKind.Warn, text);

    private sealed class Entry {
        internal string Hash;
        internal string Path;

        internal bool IsMod => Path.StartsWith(ModPrefix, StringComparison.Ordinal);
    }

    /// <summary>Archivos del paquete con su hash (SHA256SUMS.txt, generado por tools/package.sh).</summary>
    private List<Entry> ReadPackageEntries() {
        var sums = Path.Combine(_packageRoot, "SHA256SUMS.txt");
        if (!File.Exists(sums)) {
            throw new SetupException(L("Falta SHA256SUMS.txt: el paquete está incompleto. Vuelve a descomprimirlo.",
                "SHA256SUMS.txt is missing: the package is incomplete. Extract it again."));
        }

        var entries = new List<Entry>();
        foreach (var line in File.ReadAllLines(sums)) {
            var match = Regex.Match(line, @"^([0-9a-f]{64})\s+\*?\./files/(.+)$");
            if (match.Success) {
                entries.Add(new Entry { Hash = match.Groups[1].Value, Path = match.Groups[2].Value });
            }
        }

        if (!entries.Any(entry => entry.Path == $"{ModRelative}/{ModName}.dll")) {
            throw new SetupException(L("SHA256SUMS.txt no lista SilksongCoop.dll: el paquete está incompleto.",
                "SHA256SUMS.txt doesn't list SilksongCoop.dll: the package is incomplete."));
        }

        return entries;
    }

    private static void AssertGameFolder(string game) {
        if (!File.Exists(Path.Combine(game, ExeName)) || !Directory.Exists(Path.Combine(game, DataName))) {
            throw new SetupException(L($"En '{game}' no están {ExeName} y {DataName}: no parece la carpeta del juego.",
                $"'{game}' doesn't have {ExeName} and {DataName}: it doesn't look like the game folder."));
        }
    }

    /// <summary>Archivos de arranque de Doorstop, el que carga BepInEx (y otros cargadores) al abrir el juego.</summary>
    private static readonly string[] BootFiles = { "winhttp.dll", "doorstop_config.ini", ".doorstop_version" };

    private static SetupException BepInEx6Error() => new(L(
        "Hay BepInEx 6 instalado y SilksongCoop es para BepInEx 5. No lo cambio por no romper tus otros mods: " +
        "quita BepInEx 6 tú y vuelve a instalar.",
        "BepInEx 6 is installed and SilksongCoop is for BepInEx 5. I won't replace it so your other mods keep " +
        "working: remove BepInEx 6 yourself and install again."));

    /// <summary>
    /// Si los archivos de arranque son restos de un BepInEx al que le borraron la carpeta: doorstop_config.ini apunta a
    /// BepInEx\ y en BepInEx\core no queda ningún .dll. Sin cargador al que llamar no hacen nada, así que se pueden cambiar
    /// por los del paquete. Sin doorstop_config.ini no se sabe a quién arrancaban y no se tocan.
    /// </summary>
    private static bool IsBepInExLeftover(string game) {
        var config = Join(game, "doorstop_config.ini");
        if (!File.Exists(config)) {
            return false;
        }

        var target = File.ReadLines(config)
            .Select(line => Regex.Match(line, @"^\s*target_assembly\s*=\s*(.*?)\s*$", RegexOptions.IgnoreCase))
            .Where(match => match.Success).Select(match => match.Groups[1].Value.Trim('"').Replace('/', '\\'))
            .LastOrDefault();
        if (target == null || !target.StartsWith(@"BepInEx\", StringComparison.OrdinalIgnoreCase)) {
            return false;
        }

        var core = Join(game, "BepInEx/core");
        return !Directory.Exists(core) || !Directory.EnumerateFiles(core, "*.dll").Any();
    }

    /// <summary>
    /// Qué cargador hay en la carpeta. Devuelve la versión de BepInEx 5 que ya está, o null si no hay ninguno (hay que
    /// instalarlo). Con BepInEx 6 u otro cargador lanza una excepción: no se mezclan dos cargadores. Los restos de un
    /// BepInEx sin su carpeta cuentan como ningún cargador y se devuelven en <paramref name="leftovers"/>: la
    /// instalación los cambia por los del paquete.
    /// </summary>
    private static string DetectLoader(string game, out List<string> leftovers) {
        leftovers = new List<string>();
        var core = Join(game, "BepInEx/core/BepInEx.dll");
        if (File.Exists(core)) {
            var info = FileVersionInfo.GetVersionInfo(core);
            if (File.Exists(Join(game, "BepInEx/core/BepInEx.Core.dll")) || info.FileMajorPart >= 6) {
                throw BepInEx6Error();
            }

            if (info.FileMajorPart != 5) {
                throw new SetupException(L(
                    $"No reconozco el BepInEx de esta carpeta (versión {info.FileVersion}); SilksongCoop necesita BepInEx 5.",
                    $"I don't recognize the BepInEx in this folder (version {info.FileVersion}); SilksongCoop needs BepInEx 5."));
            }

            return info.FileVersion ?? "5";
        }

        // BepInEx 6 no trae BepInEx.dll sino BepInEx.Core.dll
        if (File.Exists(Join(game, "BepInEx/core/BepInEx.Core.dll"))) {
            throw BepInEx6Error();
        }

        if (Directory.Exists(Join(game, "MelonLoader"))) {
            throw new SetupException(L(
                "Hay MelonLoader en esta carpeta y SilksongCoop usa BepInEx 5. No mezclo los dos: quita MelonLoader tú " +
                "(la carpeta MelonLoader y version.dll) y vuelve a instalar.",
                "MelonLoader is in this folder and SilksongCoop uses BepInEx 5. I won't mix them: remove MelonLoader " +
                "yourself (the MelonLoader folder and version.dll) and install again."));
        }

        var found = BootFiles.Where(name => File.Exists(Join(game, name))).ToList();
        if (found.Count == 0) {
            return null;
        }

        if (IsBepInExLeftover(game)) {
            leftovers = found;
            return null;
        }

        var names = string.Join(", ", found);
        throw new SetupException(L(
            $"Hay otro cargador de mods en esta carpeta ({names}) y SilksongCoop usa BepInEx 5. No mezclo los dos: " +
            "quita el otro cargador tú y vuelve a instalar.",
            $"Another mod loader is in this folder ({names}) and SilksongCoop uses BepInEx 5. I won't mix " +
            "them: remove the other loader yourself and install again."));
    }

    /// <summary>Instala en la carpeta del juego (ya comprobada). Lanza una excepción si algo falla.</summary>
    /// <summary>Otros mods cooperativos conocidos de Silksong: nombre que se muestra y fragmento del nombre de su carpeta o dll.</summary>
    private static readonly (string Label, string Marker)[] OtherCoopMods = {
        ("SSMP", "SSMP"), ("SilklessCoop", "Silkless")
    };

    /// <summary>
    /// Otros mods cooperativos en <c>BepInEx\plugins</c>, por el nombre de su carpeta o de su dll. Solo mira nombres: no
    /// abre ni carga nada. Lo nuestro (SilksongCoop) no coincide con ninguno.
    /// </summary>
    private static List<string> DetectOtherCoop(string game) {
        var found = new List<string>();
        try {
            var plugins = Path.Combine(game, "BepInEx", "plugins");
            if (!Directory.Exists(plugins)) {
                return found;
            }

            var names = Directory.GetFileSystemEntries(plugins, "*", SearchOption.AllDirectories)
                .Where(path => Directory.Exists(path) || path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetFileName)
                .ToList();
            foreach (var (label, marker) in OtherCoopMods) {
                if (names.Any(name => name.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0)) {
                    found.Add(label);
                }
            }
        } catch (Exception) {
            // Solo es un aviso: si no se puede mirar la carpeta, no se avisa
        }

        return found;
    }

    internal void Install(string game) {
        var source = Source;
        Changing = false;

        Note(L("Carpeta del juego: ", "Game folder: ") + game);
        AssertGameFolder(game);
        AssertGameClosed(game);

        var build = KnownGameVersion(game);
        if (build == null) {
            Warn(L($"Este mod está comprobado con Hollow Knight: Silksong {SupportedLabels}. Con otra versión se apaga solo y el juego va normal; se instala igual por si sale una versión del mod para la tuya.",
                $"This mod is verified with Hollow Knight: Silksong {SupportedLabels}. With another version it turns itself off and the game runs normally; it is installed anyway in case a mod version for yours comes out."));
        }

        // 1. El paquete está completo y sin cambios
        Step(L("Comprobando los archivos del paquete...", "Checking the package files..."));
        var entries = ReadPackageEntries();
        foreach (var entry in entries) {
            var file = Path.Combine(source, entry.Path.Replace('/', '\\'));
            if (!File.Exists(file)) {
                throw new SetupException(L($"Falta en el paquete: {entry.Path}. Vuelve a descomprimirlo entero.",
                    $"Missing from the package: {entry.Path}. Extract the whole package again."));
            }

            if (Sha256(file) != entry.Hash) {
                throw new SetupException(L($"Archivo dañado en el paquete: {entry.Path}. Vuelve a descargarlo.",
                    $"Damaged file in the package: {entry.Path}. Download it again."));
            }
        }

        Note(L($"{entries.Count} archivos correctos", $"{entries.Count} files OK"));

        // 2. Cargador: BepInEx 5 ya puesto se deja; sin cargador se instala el del paquete
        var existing = DetectLoader(game, out var leftovers);
        var installLoader = existing == null;
        if (leftovers.Count > 0) {
            Note(L($"Hay restos de un BepInEx al que le borraron la carpeta ({string.Join(", ", leftovers)}): se cambian por el BepInEx del paquete.",
                $"There are leftovers of a BepInEx whose folder was deleted ({string.Join(", ", leftovers)}): they are replaced by the BepInEx in the package."));
        } else if (installLoader) {
            Note(L("No hay BepInEx en esta carpeta: se instala el del paquete.", "There is no BepInEx in this folder: the one in the package is installed."));
        } else {
            var packaged = Version.TryParse(Regex.Match(ReadLoaderVersion(), @"\d+(\.\d+){1,3}").Value, out var wanted) ? wanted : null;
            Note(L($"Ya hay BepInEx {existing}: se deja como está.", $"BepInEx {existing} is already there: it is left as it is."));
            if (packaged != null && Version.TryParse(existing, out var have) && have < packaged) {
                Warn(L($"Es más viejo que el del paquete ({packaged}). Si el mod no carga, actualiza BepInEx 5 o quítalo y vuelve a instalar.",
                    $"It is older than the one in the package ({packaged}). If the mod doesn't load, update BepInEx 5 or remove it and install again."));
            }
        }

        // Otro mod cooperativo en la misma carpeta: solo se avisa (se miran nombres, no se abre ni se ejecuta nada)
        var otherCoop = DetectOtherCoop(game);
        if (otherCoop.Count > 0) {
            Warn(L($"Hay otro mod cooperativo instalado ({string.Join(", ", otherCoop)}): pueden chocar; quítalo si algo falla.",
                $"Another co-op mod is installed ({string.Join(", ", otherCoop)}): they can clash; remove it if something fails."));
        }

        // 3. La lista de lo que se pone. Si ya se instaló antes (actualización) se sigue la misma lista
        var registryDir = Path.Combine(game, RegistryName);
        var manifest = Path.Combine(registryDir, ManifestName);
        var update = File.Exists(manifest);
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (update) {
            foreach (var line in File.ReadAllLines(manifest)) {
                var parts = line.Split('|');
                if (line.Length > 0 && !line.StartsWith("#", StringComparison.Ordinal) && parts.Length >= 2) {
                    known.Add(parts[1]);
                }
            }
        } else {
            Directory.CreateDirectory(registryDir);
            File.WriteAllLines(manifest, new[] {
                "# SilksongCoop: lo que puso el instalador en la carpeta del juego. La desinstalación lo quita.",
                "# SilksongCoop: what the installer put in the game folder. Uninstalling removes it.",
                "# No borres esta carpeta mientras el mod esté instalado. / Do not delete this folder while the mod is installed."
            }, ManifestEncoding);
        }

        void Record(string line) => File.AppendAllText(manifest, line + "\r\n", AppendEncoding);

        // Desde aquí sí se cambia el juego (el manifiesto ya está): un fallo antes no deja nada a medias
        Changing = true;

        Step(L("Copiando los archivos...", "Copying the files..."));
        var targets = (installLoader ? entries.Where(entry => !entry.IsMod) : Enumerable.Empty<Entry>())
            .Concat(entries.Where(entry => entry.IsMod)).ToList();
        foreach (var entry in targets) {
            var kind = entry.IsMod ? "added" : "loader";
            // Carpetas que hay que crear, de fuera hacia dentro
            var segments = entry.Path.Split('/');
            for (var i = 1; i < segments.Length; i++) {
                var parentRelative = string.Join("/", segments, 0, i);
                var parentPath = Join(game, parentRelative);
                if (!Directory.Exists(parentPath)) {
                    Record($"{kind}-dir|{parentRelative}");
                    known.Add(parentRelative);
                    Directory.CreateDirectory(parentPath);
                }
            }

            // Un archivo que ya estaba y no está en la lista (el mod puesto a mano) pasa a ser del instalador: al
            // actualizar se cambia por el nuevo, y al desinstalar se quita
            if (known.Add(entry.Path)) {
                Record($"{kind}|{entry.Path}");
            }

            CopyFile(Join(source, entry.Path), Join(game, entry.Path));
        }

        // 4. Comprobar lo copiado
        foreach (var entry in targets) {
            if (Sha256(Join(game, entry.Path)) != entry.Hash) {
                throw new SetupException(L($"No se copió bien: {entry.Path}", $"Not copied correctly: {entry.Path}"));
            }
        }

        Note(L($"{targets.Count} archivos copiados y comprobados", $"{targets.Count} files copied and verified"));

        // 5. Lo que una versión anterior dejó y la nueva ya no trae, y lo que apartó el actualizador del juego
        RemoveStaleModFiles(game, entries);
        CleanUpdaterLeftovers(game);
        Changing = false;
    }

    /// <summary>
    /// Ensamblados (.dll, .pdb, .xml) sueltos de la carpeta del mod que el paquete nuevo ya no trae: BepInEx carga todos los
    /// .dll de plugins, así que uno viejo que sobra puede chocar con los nuevos. Solo esa carpeta y solo esas extensiones.
    /// </summary>
    private void RemoveStaleModFiles(string game, List<Entry> entries) {
        var modDir = Join(game, ModRelative);
        if (!Directory.Exists(modDir)) {
            return;
        }

        var keep = new HashSet<string>(entries.Where(entry => entry.IsMod).Select(entry => entry.Path.Substring(ModPrefix.Length)),
            StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.GetFiles(modDir)) {
            var name = Path.GetFileName(file);
            var extension = Path.GetExtension(name).ToLowerInvariant();
            if (extension is ".dll" or ".pdb" or ".xml" && !keep.Contains(name) && !UpdaterLeftover(name)) {
                DeleteFile(file);
                Note(L($"Se quitó {name}: la versión nueva ya no lo trae.", $"Removed {name}: the new version no longer ships it."));
            }
        }
    }

    /// <summary>Si el nombre es de un archivo temporal del actualizador del juego (<c>.sscoop-new</c>, <c>.sscoop-old-</c>, <c>.sscoop-gone-</c>).</summary>
    private static bool UpdaterLeftover(string name) =>
        name.EndsWith(".sscoop-new", StringComparison.OrdinalIgnoreCase) ||
        name.IndexOf(".sscoop-old-", StringComparison.OrdinalIgnoreCase) > 0 ||
        name.IndexOf(".sscoop-gone-", StringComparison.OrdinalIgnoreCase) > 0;

    /// <summary>
    /// Borra lo que deja el actualizador del juego (Updater.cs) en la carpeta del mod, en BepInEx\core y en la del juego:
    /// lo que esperaba (<c>.sscoop-new</c>), lo que ya no se usa (<c>.sscoop-gone-</c>) y las copias apartadas
    /// (<c>.sscoop-old-</c>), estas solo si el archivo con su nombre original está en su sitio (si no, es la única copia).
    /// Solo archivos sueltos de esas tres carpetas.
    /// </summary>
    private void CleanUpdaterLeftovers(string game) {
        var removed = 0;
        foreach (var folder in new[] { Join(game, ModRelative), Join(game, "BepInEx/core"), game }) {
            if (!Directory.Exists(folder)) {
                continue;
            }

            foreach (var file in Directory.GetFiles(folder)) {
                var name = Path.GetFileName(file);
                if (!UpdaterLeftover(name)) {
                    continue;
                }

                var oldAt = name.LastIndexOf(".sscoop-old-", StringComparison.OrdinalIgnoreCase);
                if (oldAt > 0 && !name.EndsWith(".sscoop-new", StringComparison.OrdinalIgnoreCase) &&
                    !File.Exists(Path.Combine(folder, name.Substring(0, oldAt)))) {
                    continue;
                }

                DeleteFile(file);
                removed++;
            }
        }

        if (removed > 0) {
            Note(L($"Se borraron {removed} archivos temporales del actualizador del juego.",
                $"Deleted {removed} temporary files left by the in-game updater."));
        }
    }

    /// <summary>La versión de BepInEx del paquete (la de su BepInEx.dll), para compararla con la que ya hay.</summary>
    private string ReadLoaderVersion() {
        var dll = Join(Source, "BepInEx/core/BepInEx.dll");
        return File.Exists(dll) ? FileVersionInfo.GetVersionInfo(dll).FileVersion ?? string.Empty : string.Empty;
    }

    /// <summary>Borra las subcarpetas vacías y luego la carpeta si quedó vacía. Devuelve true si la borró.</summary>
    private static bool RemoveEmptyTree(string path) {
        if (!Directory.Exists(path)) {
            return true;
        }

        foreach (var child in Directory.GetDirectories(path)) {
            RemoveEmptyTree(child);
        }

        if (Directory.EnumerateFileSystemEntries(path).Any()) {
            return false;
        }

        Directory.Delete(path);
        return true;
    }

    /// <summary>
    /// Carpeta del mod. Los archivos del paquete ya los borraron sus líneas "added" del manifiesto; aquí se borra la caché de
    /// skins de los compañeros (SkinCache, la crea el mod) y los .dll, .pdb y .xml sueltos que no están en la lista: los que
    /// trajo el botón «Actualizar» del juego (no los apunta, solo apunta los de BepInEx) o todos si se instaló a mano. Sin
    /// esto, un .dll así dejaba la carpeta del mod entre los plugins y BepInEx no se quitaba. Lo demás se queda: las skins
    /// del jugador y cualquier archivo que haya puesto ahí. Devuelve true si la carpeta se queda.
    /// </summary>
    private bool RemoveModFolder(string modDir) {
        if (!Directory.Exists(modDir)) {
            return false;
        }

        DeleteTree(Path.Combine(modDir, "SkinCache"));
        foreach (var file in Directory.GetFiles(modDir)) {
            var extension = Path.GetExtension(file).ToLowerInvariant();
            if (extension is ".dll" or ".pdb" or ".xml") {
                DeleteFile(file);
            }
        }

        if (RemoveEmptyTree(modDir)) {
            return false;
        }

        var left = Directory.EnumerateFileSystemEntries(modDir).Select(Path.GetFileName);
        Note(L("Se deja la carpeta del mod con lo que no puso el instalador (tus skins y tus archivos): ",
            "The mod folder is kept with what the installer did not put there (your skins and files): ") +
            $"{modDir} ({string.Join(", ", left)})");
        return true;
    }

    /// <summary>Lo que queda en las carpetas de plugins y parches de BepInEx: si hay algo, BepInEx no se quita.</summary>
    private static List<string> LoaderUsers(string game) {
        var users = new List<string>();
        foreach (var relative in new[] { PluginsRelative, "BepInEx/patchers", "BepInEx/monomod" }) {
            var dir = Join(game, relative);
            if (Directory.Exists(dir)) {
                users.AddRange(Directory.EnumerateFileSystemEntries(dir).Select(path => relative.Substring("BepInEx/".Length) + "/" + Path.GetFileName(path)));
            }
        }

        return users;
    }

    /// <summary>Desinstala de la carpeta del juego. Devuelve true si todo se quitó; lanza una excepción si algo falla.</summary>
    internal bool Uninstall(string game) {
        Note(L("Carpeta del juego: ", "Game folder: ") + game);
        AssertGameClosed(game);

        var registryDir = Path.Combine(game, RegistryName);
        var manifest = Path.Combine(registryDir, ManifestName);
        var modDir = Join(game, ModRelative);

        if (!File.Exists(manifest)) {
            // Instalado a mano (sin el instalador): solo se puede quitar el mod
            if (!Directory.Exists(modDir)) {
                Warn(L($"No encontré SilksongCoop instalado en esta carpeta (ni la lista {RegistryName}).",
                    $"SilksongCoop isn't installed in this folder (and there is no {RegistryName} list)."));
                return false;
            }

            CleanUpdaterLeftovers(game);
            RemoveModFolder(modDir);
            Warn(L("Mod quitado. No había lista del instalador, así que BepInEx se deja donde está.",
                "Mod removed. There was no installer list, so BepInEx is left where it is."));
            return true;
        }

        Step(L("Quitando lo que puso la instalación...", "Removing what the install put there..."));
        CleanUpdaterLeftovers(game);
        var lines = File.ReadAllLines(manifest).Where(line => line.Length > 0 && !line.StartsWith("#", StringComparison.Ordinal))
            .Reverse().ToList();
        var problems = new List<string>();
        var modFolderHandled = false;

        // Primero el mod; BepInEx después, porque solo se quita si el mod ya no está entre los plugins
        foreach (var line in lines.Where(line => !line.StartsWith("loader", StringComparison.Ordinal))) {
            var parts = line.Split('|');
            if (parts.Length < 2) {
                problems.Add(L($"línea desconocida en el manifiesto: {line}", $"unknown manifest line: {line}"));
                continue;
            }

            var target = Join(game, parts[1]);
            switch (parts[0]) {
                case "added":
                    DeleteFile(target);
                    break;
                case "added-dir":
                    if (Same(target, modDir)) {
                        RemoveModFolder(modDir);
                        modFolderHandled = true;
                    } else if (!RemoveEmptyTree(target)) {
                        Note(L($"Se deja {parts[1]}: tiene archivos que no puso el instalador.",
                            $"{parts[1]} is kept: it has files the installer didn't put there."));
                    }

                    break;
                default:
                    problems.Add(L($"línea desconocida en el manifiesto: {line}", $"unknown manifest line: {line}"));
                    break;
            }
        }

        // La caché de skins de los compañeros la crea el mod: se borra también si la carpeta del mod ya existía antes de
        // instalar (entonces no es una carpeta añadida)
        if (!modFolderHandled) {
            RemoveModFolder(modDir);
        }

        // BepInEx: solo si lo puso el instalador (tiene líneas "loader") y no quedan otros plugins
        var loaderLines = lines.Where(line => line.StartsWith("loader", StringComparison.Ordinal)).ToList();
        var keepLoader = false;
        if (loaderLines.Count > 0) {
            var users = LoaderUsers(game);
            if (users.Count > 0) {
                keepLoader = true;
                Note(L($"BepInEx se queda: hay otros plugins o parches ({string.Join(", ", users)}). Cuando los quites, \"Desinstalar\" de nuevo quita también BepInEx.",
                    $"BepInEx stays: there are other plugins or patchers ({string.Join(", ", users)}). Once you remove them, \"Uninstall\" again also removes BepInEx."));
            } else {
                foreach (var relative in GeneratedRelatives) {
                    DeleteFile(Join(game, relative));
                }

                DeleteTree(Join(game, "BepInEx/cache"));
                foreach (var line in loaderLines) {
                    var parts = line.Split('|');
                    if (parts.Length < 2) {
                        problems.Add(L($"línea desconocida en el manifiesto: {line}", $"unknown manifest line: {line}"));
                        continue;
                    }

                    var target = Join(game, parts[1]);
                    if (parts[0] == "loader") {
                        DeleteFile(target);
                    } else if (parts[0] == "loader-dir") {
                        RemoveEmptyTree(target);
                    } else {
                        problems.Add(L($"línea desconocida en el manifiesto: {line}", $"unknown manifest line: {line}"));
                    }
                }

                var left = Join(game, "BepInEx");
                if (Directory.Exists(left)) {
                    var names = Directory.EnumerateFileSystemEntries(left).Select(Path.GetFileName);
                    Note(L($"Se deja la carpeta BepInEx con lo que no puso el instalador ({string.Join(", ", names)}): son tus ajustes del mod.",
                        $"The BepInEx folder is kept with what the installer did not put there ({string.Join(", ", names)}): it holds your mod settings."));
                }

                Note(L("BepInEx también se quitó (lo había puesto el instalador y no quedaban otros plugins).",
                    "BepInEx was removed too (the installer had put it there and no other plugins were left)."));
            }
        } else {
            Note(L("BepInEx ya estaba antes de instalar: se deja.", "BepInEx was already there before the install: it is left."));
        }

        if (problems.Count > 0) {
            Warn(L("Algo no se pudo quitar:", "Something could not be removed:"));
            foreach (var problem in problems) {
                Warn("- " + problem);
            }

            Warn(L($"Se conserva la lista en {registryDir}.", $"The list in {registryDir} is kept."));
            return false;
        }

        if (keepLoader) {
            // La lista se queda solo con BepInEx, para poder quitarlo después
            File.WriteAllLines(manifest, new[] {
                "# SilksongCoop: lo que puso el instalador en la carpeta del juego. La desinstalación lo quita.",
                "# SilksongCoop: what the installer put in the game folder. Uninstalling removes it.",
                "# No borres esta carpeta mientras el mod esté instalado. / Do not delete this folder while the mod is installed."
            }.Concat(Enumerable.Reverse(loaderLines)), ManifestEncoding);
        } else {
            DeleteTree(registryDir);
        }

        Note(L("Tus ajustes y tus skins no se han tocado.", "Your settings and skins were not touched."));
        return true;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
