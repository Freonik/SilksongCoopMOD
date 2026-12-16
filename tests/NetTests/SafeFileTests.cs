using System;
using System.IO;
using System.Linq;
using SilksongCoop.Util;

namespace SilksongCoop.Tests;

/// <summary>Guardado seguro de los mundos (visto en HKMultiplayer): el anterior queda como copia y no quedan restos.</summary>
public static partial class Program {
    private static void RunSafeFileTests() {
        Run("Guardado seguro: el nuevo en su sitio, el anterior como .bak y sin .tmp", SafeFileKeepsBackup);
        Run("Guardado seguro: sustituye un archivo dañado y lo deja como .bak", SafeFileReplacesDamaged);
        Run("Guardado seguro: cierre entre los dos movimientos, se lee el .tmp (más nuevo) antes que el .bak", SafeFilePrefersTmpWhenMissing);
        Run("Guardado en segundo plano: avisa cuando ya está en el disco, o de que falló", SafeFileWrittenCallback);
    }

    private static void SafeFileWrittenCallback() {
        var dir = TempDir();
        try {
            var path = Path.Combine(dir, "player.json");
            var results = new System.Collections.Concurrent.ConcurrentQueue<(string Seen, bool Ok)>();
            var gate = new System.Threading.ManualResetEventSlim(false);
            // El primero espera a que se encolen los demás: los tres van en una sola escritura, la última
            SafeFile.WriteLater(path, () => {
                gate.Wait(5000);
                return "uno";
            }, ok => results.Enqueue((File.Exists(path) ? File.ReadAllText(path) : null, ok)));
            System.Threading.Thread.Sleep(100);
            SafeFile.WriteLater(path, () => "dos", ok => results.Enqueue((File.ReadAllText(path), ok)));
            SafeFile.WriteLater(path, () => "tres", ok => results.Enqueue((File.ReadAllText(path), ok)));
            gate.Set();
            Assert(SafeFile.WaitFor(path, 5000), "no se escribió a tiempo");
            System.Threading.Thread.Sleep(50);
            var all = results.ToArray();
            Assert(all.Length == 3, $"se avisó {all.Length} veces en lugar de 3");
            Assert(all[0].Ok && all[0].Seen == "uno", "el primero no avisó con su archivo ya en el disco");
            Assert(all.Skip(1).All(r => r.Ok && r.Seen == "tres"), "los que se juntaron no avisaron con el último en el disco");

            // Si falla (aquí, una carpeta que no existe), avisa con false
            var bad = Path.Combine(dir, "no-existe", "player.json");
            var failed = new System.Threading.ManualResetEventSlim(false);
            var result = true;
            SafeFile.WriteLater(bad, () => "x", ok => {
                result = ok;
                failed.Set();
            });
            Assert(failed.Wait(5000), "no avisó tras fallar");
            Assert(!result, "avisó de guardado sin estar en el disco");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    private static string TempDir() {
        var dir = Path.Combine(AppContext.BaseDirectory, "safefile-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void SafeFileKeepsBackup() {
        var dir = TempDir();
        try {
            var path = Path.Combine(dir, "info.json");
            SafeFile.Write(path, "{\"Name\":\"uno\"}");
            Assert(File.ReadAllText(path) == "{\"Name\":\"uno\"}", "el primer guardado no quedó");
            Assert(!File.Exists(path + ".bak"), "el primer guardado dejó una copia sin haber anterior");

            SafeFile.Write(path, "{\"Name\":\"dos\"}");
            SafeFile.Write(path, "{\"Name\":\"tres\"}");
            Assert(File.ReadAllText(path) == "{\"Name\":\"tres\"}", "el último guardado no quedó en su sitio");
            Assert(File.ReadAllText(path + ".bak") == "{\"Name\":\"dos\"}", "la copia no es el guardado anterior");
            Assert(!File.Exists(path + ".tmp"), "quedó el .tmp");

            var bytes = File.ReadAllBytes(path);
            Assert(bytes[0] == (byte) '{', "el archivo empieza con una marca de UTF-8 u otra cosa");
            Assert(SafeFile.Candidates(path).SequenceEqual(new[] { path, path + ".bak", path + ".tmp" }),
                "el orden de lectura no es último, copia y .tmp");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    private static void SafeFileReplacesDamaged() {
        var dir = TempDir();
        try {
            var path = Path.Combine(dir, "world.json");
            // Como lo deja un apagón: el tamaño correcto, pero todo ceros
            File.WriteAllBytes(path, new byte[64]);
            File.WriteAllText(path + ".tmp", "{\"resto\":");
            SafeFile.Write(path, "{\"ok\":true}");
            Assert(File.ReadAllText(path) == "{\"ok\":true}", "no sustituyó el archivo dañado");
            Assert(File.ReadAllBytes(path + ".bak").All(b => b == 0), "el dañado no quedó como copia");
            Assert(!File.Exists(path + ".tmp"), "quedó el .tmp viejo");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    private static void SafeFilePrefersTmpWhenMissing() {
        var dir = TempDir();
        try {
            var path = Path.Combine(dir, "world.json");
            SafeFile.Write(path, "{\"v\":1}");
            // Como lo deja un cierre de golpe a mitad del guardado 2: el .tmp ya entero en el disco y el 1 apartado a .bak,
            // pero sin llegar a mover el .tmp a su sitio
            File.WriteAllText(path + ".tmp", "{\"v\":2}");
            File.Move(path, path + ".bak");

            var first = SafeFile.Candidates(path).Where(File.Exists).First();
            Assert(first == path + ".tmp", $"se leería {Path.GetFileName(first)} en vez del .tmp, más nuevo");
            Assert(SafeFile.Candidates(path).SequenceEqual(new[] { path, path + ".tmp", path + ".bak" }),
                "sin el último, el orden no es último, .tmp y copia");

            // El siguiente guardado deja todo en orden
            SafeFile.Write(path, "{\"v\":3}");
            Assert(File.ReadAllText(path) == "{\"v\":3}", "el siguiente guardado no quedó en su sitio");
            Assert(!File.Exists(path + ".tmp"), "quedó el .tmp");
            Assert(SafeFile.Candidates(path).SequenceEqual(new[] { path, path + ".bak", path + ".tmp" }),
                "con el último, el orden no es último, copia y .tmp");
        } finally {
            Directory.Delete(dir, true);
        }
    }
}
