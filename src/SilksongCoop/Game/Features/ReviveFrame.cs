using System;
using SilksongCoop.Net;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Formato de los mensajes de «caer y revivir» en la red, sin nada de Unity para probarlo fuera del juego (NetTests). Todo
/// lo que llega se valida: sala sin nombre o demasiado larga, números imposibles (NaN, infinito, fuera del mundo) y bytes
/// que no son una bandera. Los ids de jugador los comprueba quien los usa, que es quien sabe quién está en la partida.
/// </summary>
internal static class ReviveFrame {
    /// <summary>Largo máximo, en bytes, del nombre de una sala.</summary>
    public const int MaxSceneBytes = 128;

    /// <summary>Más lejos que esto del origen no hay nada en ningún mapa: se descarta.</summary>
    public const float MaxCoordinate = 10000f;

    /// <summary>Si un número es una coordenada posible del mundo.</summary>
    public static bool IsValidCoordinate(float value) =>
        !float.IsNaN(value) && !float.IsInfinity(value) && Math.Abs(value) <= MaxCoordinate;

    // ---- Downed: sala, x, y (jugador → anfitrión). El anfitrión lo reenvía a los demás con el id del caído delante. ----

    public static void WriteDowned(PacketWriter writer, string scene, float x, float y) {
        writer.WriteString(scene ?? string.Empty);
        writer.WriteFloat(x);
        writer.WriteFloat(y);
    }

    /// <summary>Lee un «cayó». False si la sala no tiene nombre o el punto es imposible.</summary>
    public static bool TryReadDowned(PacketReader reader, out string scene, out float x, out float y) {
        scene = reader.ReadString(MaxSceneBytes);
        x = reader.ReadFloat();
        y = reader.ReadFloat();
        return !string.IsNullOrEmpty(scene) && IsValidCoordinate(x) && IsValidCoordinate(y);
    }

    // ---- Revived: objetivo, completo, por (anfitrión → todos) ----

    public static void WriteRevived(PacketWriter writer, ushort target, bool full, ushort by) {
        writer.WriteUShort(target);
        writer.WriteBool(full);
        writer.WriteUShort(by);
    }

    public static void ReadRevived(PacketReader reader, out ushort target, out bool full, out ushort by) {
        target = reader.ReadUShort();
        var flag = reader.ReadByte();
        // Cualquier cosa que no sea 0 o 1 es un mensaje roto: se toma como «no completo»
        full = flag == 1;
        by = reader.ReadUShort();
    }

    // ---- BenchRest: sala (jugador → anfitrión) ----

    public static void WriteScene(PacketWriter writer, string scene) => writer.WriteString(scene ?? string.Empty);

    /// <summary>Lee una sala. False si viene vacía.</summary>
    public static bool TryReadScene(PacketReader reader, out string scene) {
        scene = reader.ReadString(MaxSceneBytes);
        return !string.IsNullOrEmpty(scene);
    }
}
