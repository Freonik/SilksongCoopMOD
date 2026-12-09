using System;
using SilksongCoop.Net;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Formato de los ajustes del anfitrión en la red: versión, cuántos hay y un byte por ajuste, en el orden de
/// <see cref="HostSettings.Options"/>. Lo que llega se valida: un valor fuera de su rango o un ajuste que falta se queda
/// con su valor por defecto, y los de más (de una versión más nueva) se ignoran. Sin nada de Unity, para probarlo fuera del
/// juego (NetTests).
/// </summary>
internal static class HostOptionCodec {
    /// <summary>
    /// Versión del formato: una distinta se ignora (se sigue con los valores por defecto). La 2 quitó «Aturdir a los
    /// enemigos» y «Escenas y jefes» (ya fijos) y corrió el orden; la 3 añadió «Ponerse al nivel del host» tras «Regalar rosarios».
    /// </summary>
    public const byte FormatVersion = 3;

    /// <summary>Más ajustes de los que se leen como mucho (lo demás se salta).</summary>
    public const int MaxOptions = 64;

    public static void Write(PacketWriter writer, int[] values) {
        writer.WriteByte(FormatVersion);
        var count = Math.Min(values.Length, MaxOptions);
        writer.WriteByte((byte) count);
        for (var i = 0; i < count; i++) {
            writer.WriteByte((byte) Math.Max(0, Math.Min(255, values[i])));
        }
    }

    /// <summary>
    /// Lee los ajustes en <paramref name="values"/>: cada uno debe ser menor que su número de opciones
    /// (<paramref name="choices"/>); si no, o si falta, se pone su valor por defecto. False si el formato no se entiende.
    /// </summary>
    public static bool Read(PacketReader reader, int[] values, int[] choices, int[] defaults) =>
        Read(reader, values, choices, defaults, out _);

    /// <summary>Como el otro, y devuelve en <paramref name="version"/> la versión de formato leída (para el registro).</summary>
    public static bool Read(PacketReader reader, int[] values, int[] choices, int[] defaults, out byte version) {
        version = reader.ReadByte();
        if (version != FormatVersion) {
            return false;
        }

        var count = Math.Min((int) reader.ReadByte(), MaxOptions);
        for (var i = 0; i < values.Length; i++) {
            values[i] = defaults[i];
        }

        for (var i = 0; i < count; i++) {
            var value = reader.ReadByte();
            if (i < values.Length && value < choices[i]) {
                values[i] = value;
            }
        }

        return true;
    }
}
