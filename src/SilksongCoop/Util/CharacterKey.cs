using System.Security.Cryptography;
using System.Text;

namespace SilksongCoop.Util;

/// <summary>
/// Clave de personaje: 32 caracteres hexadecimales que identifican a un jugador dentro de los mundos coop de un host (su
/// personaje se guarda en <c>players/&lt;clave&gt;.json</c>). Solo es hexadecimal porque entra en un nombre de archivo y
/// llega de otro PC: nada más puede colarse en la ruta. No lleva datos del jugador ni de su PC y nunca va al registro.
/// </summary>
internal static class CharacterKey {
    public const int Length = 32;

    /// <summary>Clave nueva al azar (16 bytes del generador criptográfico).</summary>
    public static string New() {
        var bytes = new byte[Length / 2];
        using (var random = RandomNumberGenerator.Create()) {
            random.GetBytes(bytes);
        }

        var text = new StringBuilder(Length);
        foreach (var b in bytes) {
            text.Append(b.ToString("x2"));
        }

        return text.ToString();
    }

    /// <summary>Solo 32 caracteres hexadecimales en minúscula.</summary>
    public static bool IsValid(string key) {
        if (key == null || key.Length != Length) {
            return false;
        }

        foreach (var c in key) {
            if (!(c is >= '0' and <= '9' or >= 'a' and <= 'f')) {
                return false;
            }
        }

        return true;
    }
}
