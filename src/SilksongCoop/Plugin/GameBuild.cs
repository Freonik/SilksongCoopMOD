using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;

namespace SilksongCoop.Plugin;

/// <summary>
/// Identifica la versión del juego por la huella SHA-256 de <c>Assembly-CSharp.dll</c>, no por la tienda ni el
/// lanzador. El mod solo se activa en versiones comprobadas: con cualquier otra se apaga y el juego sigue normal.
/// </summary>
internal static partial class GameBuild {
    /// <summary>Huellas de <c>Assembly-CSharp.dll</c> comprobadas (la lista vive en <see cref="SupportedGameBuilds"/>).</summary>
    private static (string Sha256, string Label)[] Supported => SupportedGameBuilds.All;

    /// <summary>Huella en mayúsculas del archivo, o null si no se pudo leer (se registra quien llama).</summary>
    public static string HashFile(string path) {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) {
            return null;
        }

        using var stream = File.OpenRead(path);
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", string.Empty);
    }

    /// <summary>
    /// En macOS y Linux: la versión comprobada que dice el propio <c>Assembly-CSharp.dll</c> del juego
    /// (<c>Constants.GAME_VERSION</c>, leída del archivo cargado y no la de la compilación del mod), o null. Su
    /// <c>Assembly-CSharp.dll</c> no es el de Windows y su huella no está en la lista hasta que alguien la mida; el código
    /// del juego es el mismo para cada versión, así que basta con que la versión coincida con una comprobada.
    /// </summary>
    public static string MatchByVersion(Assembly game, bool windows) {
        if (windows || game == null) {
            return null;
        }

        var version = VersionOf(game);
        if (string.IsNullOrEmpty(version)) {
            return null;
        }

        foreach (var (_, label) in Supported) {
            if (label == version) {
                return label;
            }
        }

        return null;
    }

    /// <summary>
    /// <c>Constants.GAME_VERSION</c> del juego cargado (no la de la compilación del mod: el compilador copia las constantes
    /// dentro, y el mod se activa en varias versiones del juego). Null si no se pudo leer.
    /// </summary>
    public static string VersionOf(Assembly game) {
        try {
            var field = game?.GetType("Constants")?.GetField("GAME_VERSION", BindingFlags.Public | BindingFlags.Static);
            return field?.IsLiteral == true ? field.GetRawConstantValue() as string : field?.GetValue(null) as string;
        } catch (Exception) {
            return null;
        }
    }

    /// <summary>La versión comprobada que corresponde a la huella, o null si no es ninguna.</summary>
    public static string Match(string sha256) {
        if (sha256 == null) {
            return null;
        }

        foreach (var (hash, label) in Supported) {
            if (string.Equals(hash, sha256, StringComparison.OrdinalIgnoreCase)) {
                return label;
            }
        }

        return null;
    }
}
