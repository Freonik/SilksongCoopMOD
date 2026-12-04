using System;
using SilksongCoop.Net;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Formato del mensaje de los compañeros en el mapa (<c>PartnerMap</c>): estado, sala y posición como fracción del tamaño de la sala (de -0,5 a
/// 1,5, en 16 bits). Sin nada de Unity, para probarlo fuera del juego (NetTests).
/// </summary>
internal static class PartnerMapCodec {
    public const byte StateHidden = 0;
    public const byte StateStanding = 1;
    public const byte StateDowned = 2;

    private const float Min = -0.5f;
    private const float Range = 2f;

    public static void Write(PacketWriter writer, byte state, string scene, float x, float y) {
        writer.WriteByte(state);
        if (state == StateHidden) {
            return;
        }

        writer.WriteString(scene ?? string.Empty);
        writer.WriteUShort(Pack(x));
        writer.WriteUShort(Pack(y));
    }

    /// <summary>False si no se entiende (estado desconocido, sala vacía o demasiado larga).</summary>
    public static bool TryRead(PacketReader reader, int maxSceneBytes, out byte state, out string scene, out float x,
        out float y) {
        scene = string.Empty;
        x = y = 0f;
        state = reader.ReadByte();
        if (state == StateHidden) {
            return true;
        }

        if (state > StateDowned) {
            return false;
        }

        scene = reader.ReadString(maxSceneBytes);
        if (string.IsNullOrEmpty(scene)) {
            return false;
        }

        x = Unpack(reader.ReadUShort());
        y = Unpack(reader.ReadUShort());
        return true;
    }

    public static ushort Pack(float value) {
        if (float.IsNaN(value)) {
            value = Min;
        }

        var t = (value - Min) / Range;
        t = t < 0f ? 0f : t > 1f ? 1f : t;
        return (ushort) Math.Round(t * ushort.MaxValue);
    }

    public static float Unpack(ushort value) => Min + value / (float) ushort.MaxValue * Range;
}
