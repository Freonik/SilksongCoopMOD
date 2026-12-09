using System;
using System.IO;
using System.Security.Cryptography;

namespace SilksongCoop.Plugin;

/// <summary>
/// Identifica la versión del juego por la huella SHA-256 de <c>Assembly-CSharp.dll</c>, no por la tienda ni el
/// lanzador. El mod solo se activa en versiones comprobadas: con cualquier otra se apaga y el juego sigue normal.
/// </summary>
internal static class GameBuild {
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
