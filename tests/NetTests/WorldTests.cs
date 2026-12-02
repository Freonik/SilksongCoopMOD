using System;
using System.IO;
using System.Linq;
using System.Text;
using SilksongCoop.Util;

namespace SilksongCoop.Tests;

/// <summary>Lo de los mundos coop que no depende del juego: la clave de personaje y el texto comprimido que llega por red.</summary>
public static partial class Program {
    private static void RunWorldTests() {
        Run("Clave de personaje: nueva es de 32 hexadecimales y distinta cada vez", CharacterKeyIsValidAndRandom);
        Run("Clave de personaje: rechaza lo que no sea 32 hexadecimales en minúscula", CharacterKeyRejectsBadValues);
        Run("Texto comprimido: ida y vuelta con tildes", GzipRoundTrip);
        Run("Texto comprimido: una bomba de descompresión pasa del tope y se rechaza", GzipRejectsBomb);
        Run("Texto comprimido: datos que no son gzip se rechazan sin colgarse", GzipRejectsGarbage);
    }

    private static void CharacterKeyIsValidAndRandom() {
        var keys = Enumerable.Range(0, 50).Select(_ => CharacterKey.New()).ToList();
        Assert(keys.All(CharacterKey.IsValid), "una clave nueva no pasó la validación");
        Assert(keys.Distinct().Count() == keys.Count, "se repitió una clave al azar");
    }

    private static void CharacterKeyRejectsBadValues() {
        // Todo lo que podría salirse de la carpeta del mundo o no ser una clave
        var bad = new[] {
            null, string.Empty, "abc", new string('a', 31), new string('a', 33), new string('A', 32), new string('g', 32),
            new string('a', 31) + "/", new string('a', 31) + "\\", new string('a', 31) + "\0", new string('a', 31) + " ",
            new string('a', 30) + ".."
        };
        foreach (var key in bad) {
            Assert(!CharacterKey.IsValid(key), $"se aceptó una clave no válida: '{key}'");
        }

        Assert(CharacterKey.IsValid("0123456789abcdef0123456789abcdef"), "se rechazó una clave válida");
    }

    private static void GzipRoundTrip() {
        const string text = "{\"playerData\":{\"respawnScene\":\"Bone_01\",\"nota\":\"cámara, canción, ñandú\"}}";
        var back = GzipText.Decompress(GzipText.Compress(text), 1024);
        Assert(back == text, "el texto no volvió igual");
    }

    private static void GzipRejectsBomb() {
        // 8 MB de la misma letra caben en unos KB comprimidos: con un tope de 1 MB tiene que rechazarse
        var bomb = GzipText.Compress(new string('a', 8 * 1024 * 1024));
        Assert(bomb.Length < 64 * 1024, $"la bomba no comprime tanto como se esperaba ({bomb.Length} bytes)");
        var rejected = false;
        try {
            GzipText.Decompress(bomb, 1024 * 1024);
        } catch (InvalidDataException) {
            rejected = true;
        }

        Assert(rejected, "se descomprimió algo que pasa del tope");
        Assert(GzipText.Decompress(bomb, 16 * 1024 * 1024).Length == 8 * 1024 * 1024, "con tope suficiente no se descomprimió entero");
    }

    private static void GzipRejectsGarbage() {
        var rejected = false;
        try {
            GzipText.Decompress(Encoding.UTF8.GetBytes("esto no es gzip"), 1024);
        } catch (InvalidDataException) {
            rejected = true;
        }

        Assert(rejected, "datos que no son gzip no lanzaron InvalidDataException");
    }
}
