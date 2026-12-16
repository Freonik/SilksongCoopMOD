using System;
using System.IO;
using System.Linq;
using SilksongCoop.Util;

namespace SilksongCoop.Tests;

/// <summary>Guardado seguro de los mundos (visto en HKMultiplayer): el anterior queda como copia y no quedan restos.</summary>
public static partial class Program {
    private static void RunSafeFileTests() {
        Run("Guardado seguro: el nuevo en su sitio, el anterior como .bak y sin .tmp", SafeFileKeepsBackup);
        Run("Guardado seguro: tras un corte entre los dos Move gana el .tmp completo sobre el .bak viejo", SafeFileCutBetweenMoves);
        Run("Guardado seguro: sustituye un archivo dañado y lo deja como .bak", SafeFileReplacesDamaged);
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
            Assert(SafeFile.Candidates(path).SequenceEqual(new[] { path, path + ".tmp", path + ".bak" }),
                "el orden de lectura no es último, .tmp y copia");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    private static void SafeFileCutBetweenMoves() {
        var dir = TempDir();
        try {
            var path = Path.Combine(dir, "world.json");
            // Estado tras cortar entre path→.bak y .tmp→path: falta el principal, el .bak es el viejo y el .tmp el nuevo
            File.WriteAllText(path + ".bak", "{\"v\":1}");
            File.WriteAllText(path + ".tmp", "{\"v\":2}");
            var first = SafeFile.Candidates(path).First(File.Exists);
            Assert(first == path + ".tmp", "con el principal ausente no se probó antes el .tmp (más nuevo)");
            Assert(File.ReadAllText(first) == "{\"v\":2}", "se leyó el guardado viejo");

            // Con el principal presente, un .tmp a medias de una escritura fallida no le gana
            File.WriteAllText(path, "{\"v\":3}");
            File.WriteAllText(path + ".tmp", "{\"v\":");
            Assert(SafeFile.Candidates(path).First(File.Exists) == path, "un .tmp a medias ganó al principal");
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
}
