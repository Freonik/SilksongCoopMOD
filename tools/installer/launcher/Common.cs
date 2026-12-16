using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SilksongCoop.Setup;

/// <summary>Textos en el idioma de Windows: español si es español; si no, inglés.</summary>
internal static class Lang {
    internal static readonly bool Spanish = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "es";

    internal static string L(string spanish, string english) => Spanish ? spanish : english;
}

/// <summary>Tipo de cada línea que escribe el instalador (en la ventana o en la consola, con su color).</summary>
internal enum LogKind {
    Step,
    Note,
    Warn,
    Ok,
    Error
}

/// <summary>Dónde escribe el instalador lo que va haciendo.</summary>
internal interface IOutput {
    void Write(LogKind kind, string text);
}

/// <summary>Error del instalador con un mensaje ya pensado para el jugador.</summary>
internal sealed class SetupException : Exception {
    internal SetupException(string message) : base(message) { }
}

/// <summary>Nombres, rutas y comprobaciones de la carpeta del juego que usan la instalación y la desinstalación.</summary>
internal static class GameFiles {
    internal const string ModName = "SilksongCoop";
    internal const string GameName = "Hollow Knight Silksong";
    internal const string ExeName = GameName + ".exe";
    internal const string DataName = GameName + "_Data";

    /// <summary>Carpeta (dentro de la del juego) con la lista de lo que puso el instalador.</summary>
    internal const string RegistryName = "SilksongCoop-install";

    internal const string ManifestName = "manifest.txt";
    internal const string PluginsRelative = "BepInEx/plugins";
    internal const string ModRelative = PluginsRelative + "/" + ModName;

    /// <summary>
    /// Versiones del juego comprobadas: huella SHA-256 de su Assembly-CSharp.dll. Es la misma lista que usa el mod
    /// (src/SilksongCoop/Plugin/SupportedGameBuilds.cs, que este proyecto compila enlazado).
    /// </summary>
    private static (string Sha256, string Label)[] SupportedBuilds => SilksongCoop.Plugin.SupportedGameBuilds.All;

    /// <summary>Versiones comprobadas para los textos ("1.0.30000").</summary>
    internal static string SupportedLabels => string.Join(", ", SupportedBuilds.Select(build => build.Label));

    internal static string Join(string gameDir, string relative) => Path.Combine(gameDir, relative.Replace('/', '\\'));

    internal static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    /// <summary>
    /// Ruta que da el jugador: admite la del .exe, la de Hollow Knight Silksong_Data o la de Managed, con o sin comillas.
    /// Devuelve la carpeta del juego (la que tiene Hollow Knight Silksong.exe) o null.
    /// </summary>
    internal static string ToGameDir(string path) {
        try {
            if (string.IsNullOrWhiteSpace(path)) {
                return null;
            }

            path = path.Trim().Trim('"').Trim().TrimEnd('\\', '/');
            if (path.Length == 0) {
                return null;
            }

            // "C:" a secas es la carpeta actual de esa unidad, no su raíz
            if (path.EndsWith(":", StringComparison.Ordinal)) {
                path += "\\";
            }

            if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) {
                path = Path.GetDirectoryName(path);
            }

            for (var i = 0; i < 3 && !string.IsNullOrEmpty(path); i++) {
                if (File.Exists(Path.Combine(path, ExeName))) {
                    return Path.GetFullPath(path);
                }

                path = Path.GetDirectoryName(path);
            }
        } catch (ArgumentException) {
            // Caracteres que no valen en una ruta
        } catch (NotSupportedException) {
        } catch (IOException) {
        }

        return null;
    }

    /// <summary>Carpetas de Steam: la del registro, las bibliotecas de libraryfolders.vdf y las de siempre.</summary>
    private static List<string> SteamLibraries() {
        var roots = new List<string>();
        AddRegistryValue(roots, RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamPath");
        AddRegistryValue(roots, RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
        AddRegistryValue(roots, RegistryHive.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath");
        roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"));
        roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam"));

        var libraries = new List<string>();
        foreach (var root in roots) {
            libraries.Add(root);
            var vdf = Path.Combine(root, @"steamapps\libraryfolders.vdf");
            try {
                if (!File.Exists(vdf)) {
                    continue;
                }

                foreach (var line in File.ReadAllLines(vdf, Encoding.UTF8)) {
                    var match = Regex.Match(line, "\"path\"\\s+\"([^\"]+)\"");
                    if (match.Success) {
                        libraries.Add(match.Groups[1].Value.Replace(@"\\", @"\"));
                    }
                }
            } catch (IOException) {
            } catch (UnauthorizedAccessException) {
            }
        }

        return libraries;
    }

    private static void AddRegistryValue(List<string> list, RegistryHive hive, string keyPath, string name) {
        try {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var key = root.OpenSubKey(keyPath);
            if (key?.GetValue(name) is string value && value.Length > 0) {
                list.Add(value.Replace('/', '\\'));
            }
        } catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) {
        }
    }

    /// <summary>Todas las carpetas del juego que se encuentran (sin repetir): Steam, la desinstalación de Steam y rutas típicas.</summary>
    internal static List<string> FindGameDirs() {
        var candidates = SteamLibraries().Select(library => Path.Combine(library, @"steamapps\common\" + GameName)).ToList();
        AddRegistryValue(candidates, RegistryHive.LocalMachine,
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 1030300", "InstallLocation");
        AddRegistryValue(candidates, RegistryHive.LocalMachine,
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 1030300", "InstallLocation");

        // Solo discos locales: una unidad de red desconectada haría esperar al instalador
        string[] relatives = {
            @"SteamLibrary\steamapps\common\" + GameName, @"Steam\steamapps\common\" + GameName,
            @"Games\Steam\steamapps\common\" + GameName, @"Juegos\Steam\steamapps\common\" + GameName,
            @"Program Files (x86)\Steam\steamapps\common\" + GameName, @"GOG Games\" + GameName,
            @"Program Files (x86)\GOG Galaxy\Games\" + GameName, @"Games\" + GameName, @"Juegos\" + GameName
        };
        foreach (var drive in DriveInfo.GetDrives()) {
            try {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) {
                    continue;
                }
            } catch (IOException) {
                continue;
            }

            candidates.AddRange(relatives.Select(relative => Path.Combine(drive.RootDirectory.FullName, relative)));
        }

        var found = new List<string>();
        foreach (var candidate in candidates) {
            var game = ToGameDir(candidate);
            if (game != null && !found.Any(dir => string.Equals(dir, game, StringComparison.OrdinalIgnoreCase))) {
                found.Add(game);
            }
        }

        return found;
    }

    /// <summary>
    /// Procesos del juego abiertos desde esa carpeta (los de otras carpetas no molestan). Uno del que no se puede
    /// leer la ruta (abierto como administrador y el instalador no) cuenta: puede ser este, y si no se decía, el bloqueo
    /// salía después como un error de archivo.
    /// </summary>
    private static int GameProcesses(string gameDir) {
        var prefix = gameDir.TrimEnd('\\') + "\\";
        var count = 0;
        foreach (var process in Process.GetProcessesByName(GameName)) {
            using (process) {
                string path = null;
                try {
                    path = process.MainModule?.FileName;
                } catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) {
                }

                if (string.IsNullOrEmpty(path) || path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) {
                    count++;
                }
            }
        }

        return count;
    }

    internal static void AssertGameClosed(string gameDir) {
        if (GameProcesses(gameDir) > 0) {
            throw new SetupException(Lang.L("Hollow Knight: Silksong está abierto. Ciérralo y vuelve a intentarlo.",
                "Hollow Knight: Silksong is running. Close it and try again."));
        }
    }

    internal static string Sha256(string file) {
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(file);
        return string.Concat(sha.ComputeHash(stream).Select(b => b.ToString("x2")));
    }

    /// <summary>
    /// Versión del juego si su Assembly-CSharp.dll es una de las comprobadas; null si es otra (el mod se apaga solo con
    /// ella, así que solo se avisa) o si no se puede leer.
    /// </summary>
    internal static string KnownGameVersion(string gameDir) {
        try {
            var assembly = Join(gameDir, DataName + "/Managed/Assembly-CSharp.dll");
            if (!File.Exists(assembly)) {
                return null;
            }

            var hash = Sha256(assembly);
            foreach (var (sha, label) in SupportedBuilds) {
                if (string.Equals(sha, hash, StringComparison.OrdinalIgnoreCase)) {
                    return label;
                }
            }
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }

        return null;
    }

    /// <summary>Versión de un SilksongCoop.dll (la de su archivo, sin el ".0" del final): vacío si no está, "?" si no la tiene.</summary>
    internal static string DllVersion(string dll) {
        if (!File.Exists(dll)) {
            return string.Empty;
        }

        var version = FileVersionInfo.GetVersionInfo(dll).FileVersion;
        // Fork: el cuarto número es la release del fork («0.70.0.1» se enseña como «0.70.0-freonik.1»)
        return string.IsNullOrEmpty(version) ? "?" : Releases.Display(Regex.Replace(version, @"\.0$", string.Empty));
    }

    /// <summary>Versión del mod instalada en esa carpeta (vacío si no está).</summary>
    internal static string InstalledVersion(string gameDir) =>
        DllVersion(Join(gameDir, $"{ModRelative}/{ModName}.dll"));

    /// <summary>Mensaje de un error para el jugador, con lo que hay que hacer si es de permisos o de un archivo en uso.</summary>
    internal static string ErrorText(Exception error) {
        var inner = error;
        while (inner.InnerException != null) {
            inner = inner.InnerException;
        }

        if (inner is UnauthorizedAccessException) {
            return Lang.L(
                $"Windows no deja escribir en la carpeta del juego. Cierra el instalador, haz clic derecho en 'SilksongCoop Setup.exe' y elige 'Ejecutar como administrador'. ({inner.Message})",
                $"Windows won't let the installer write to the game folder. Close the installer, right-click 'SilksongCoop Setup.exe' and choose 'Run as administrator'. ({inner.Message})");
        }

        // Archivo en uso (ERROR_SHARING_VIOLATION 32 o ERROR_LOCK_VIOLATION 33): por el código, porque el texto del
        // mensaje va en el idioma de Windows
        if (inner is IOException && (inner.HResult & 0xFFFF) is 32 or 33) {
            return Lang.L(
                $"Un archivo del juego está en uso. Cierra Hollow Knight: Silksong (y Steam si sigue bloqueado) y vuelve a probar. ({inner.Message})",
                $"A game file is in use. Close Hollow Knight: Silksong (and Steam if it is still locked) and try again. ({inner.Message})");
        }

        return error.Message;
    }

    /// <summary>Copia un archivo encima de otro aunque el de destino sea de solo lectura.</summary>
    internal static void CopyFile(string source, string destination) {
        if (File.Exists(destination)) {
            var attributes = File.GetAttributes(destination);
            if ((attributes & FileAttributes.ReadOnly) != 0) {
                File.SetAttributes(destination, attributes & ~FileAttributes.ReadOnly);
            }
        }

        File.Copy(source, destination, true);
    }

    internal static void DeleteFile(string path) {
        if (!File.Exists(path)) {
            return;
        }

        File.SetAttributes(path, FileAttributes.Normal);
        File.Delete(path);
    }

    /// <summary>Borra una carpeta con todo lo que tiene, también los archivos de solo lectura.</summary>
    internal static void DeleteTree(string path) {
        if (!Directory.Exists(path)) {
            return;
        }

        foreach (var file in Directory.GetFiles(path, "*", SearchOption.AllDirectories)) {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(path, true);
    }
}
