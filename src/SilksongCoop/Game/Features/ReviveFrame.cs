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

    // ---- Downed: sala, x, y, tipo (jugador → anfitrión). El anfitrión reenvía las caídas a los demás con el id del caído
    // delante. ----

    /// <summary>Cayó y espera a que lo levanten.</summary>
    public const byte DownedFall = 0;

    /// <summary>
    /// Murió de verdad porque no veía a nadie en pie: el anfitrión no lo apunta como caído (antes lo apuntaba, y si para él
    /// alguien seguía en pie, se quedaba en la lista para siempre: no podía levantar a nadie ni descansar en un banco).
    /// </summary>
    public const byte DownedRealDeath = 1;

    /// <summary>La caída acabó sin que lo levantaran (se canceló o murió por otro camino): deja de estar caído.</summary>
    public const byte DownedEnded = 2;

    public static void WriteDowned(PacketWriter writer, string scene, float x, float y, byte kind = DownedFall) {
        writer.WriteString(scene ?? string.Empty);
        writer.WriteFloat(x);
        writer.WriteFloat(y);
        writer.WriteByte(kind);
    }

    /// <summary>Lee un «cayó». False si la sala no tiene nombre o el punto es imposible.</summary>
    public static bool TryReadDowned(PacketReader reader, out string scene, out float x, out float y) =>
        TryReadDowned(reader, out scene, out x, out y, out _);

    /// <summary>Lee un «cayó» con su tipo. False si la sala no tiene nombre, el punto es imposible o el tipo no existe.</summary>
    public static bool TryReadDowned(PacketReader reader, out string scene, out float x, out float y, out byte kind) {
        scene = reader.ReadString(MaxSceneBytes);
        x = reader.ReadFloat();
        y = reader.ReadFloat();
        kind = reader.Remaining > 0 ? reader.ReadByte() : DownedFall;
        return !string.IsNullOrEmpty(scene) && IsValidCoordinate(x) && IsValidCoordinate(y) && kind <= DownedEnded;
    }

    // ---- ReviveRequest: objetivo, x, y de quien levanta (jugador → anfitrión) ----

    public static void WriteRequest(PacketWriter writer, ushort target, float x, float y) {
        writer.WriteUShort(target);
        writer.WriteFloat(x);
        writer.WriteFloat(y);
    }

    /// <summary>Lee un pedido de levantar. False si el punto de quien levanta es imposible.</summary>
    public static bool TryReadRequest(PacketReader reader, out ushort target, out float x, out float y) {
        target = reader.ReadUShort();
        x = reader.ReadFloat();
        y = reader.ReadFloat();
        return IsValidCoordinate(x) && IsValidCoordinate(y);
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

    // ---- Wipe: 0 = cada uno a su banco; 1 = banco del anfitrión (anfitrión → todos) ----

    /// <summary>
    /// El banco del anfitrión, como lo guarda el juego al descansar: sala, marcador, tipo (0 normal, 1 sentado) y las
    /// dos zonas del mapa. Las zonas viajan como número; quien lo usa comprueba que existen en su enum.
    /// </summary>
    public sealed class HostRespawn {
        public string Scene;
        public string Marker;
        public int Type;
        public int MapZone;
        public int ExtraRestZone;
    }

    /// <summary>Largo máximo, en bytes, del nombre de un marcador de reaparición.</summary>
    public const int MaxMarkerBytes = 128;

    /// <summary>Tipos de reaparición que se aceptan: 0 de pie, 1 sentada en el banco.</summary>
    public const int MaxRespawnType = 1;

    public static void WriteWipe(PacketWriter writer, HostRespawn respawn) {
        writer.WriteByte((byte) (respawn != null ? 1 : 0));
        if (respawn == null) {
            return;
        }

        writer.WriteString(respawn.Scene ?? string.Empty);
        writer.WriteString(respawn.Marker ?? string.Empty);
        writer.WriteByte((byte) Math.Max(0, Math.Min(255, respawn.Type)));
        writer.WriteInt(respawn.MapZone);
        writer.WriteInt(respawn.ExtraRestZone);
    }

    /// <summary>
    /// Lee un «caen todos». Devuelve el banco del anfitrión, o null si cada uno vuelve al suyo o si el banco no es válido
    /// (sin sala o marcador, demasiado largos o con un tipo desconocido).
    /// </summary>
    public static HostRespawn ReadWipe(PacketReader reader) {
        if (reader.Remaining < 1 || reader.ReadByte() != 1) {
            return null;
        }

        var respawn = new HostRespawn {
            Scene = reader.ReadString(MaxSceneBytes), Marker = reader.ReadString(MaxMarkerBytes),
            Type = reader.ReadByte(), MapZone = reader.ReadInt(), ExtraRestZone = reader.ReadInt()
        };
        return string.IsNullOrEmpty(respawn.Scene) || string.IsNullOrEmpty(respawn.Marker) ||
               respawn.Type > MaxRespawnType || respawn.MapZone < 0 || respawn.ExtraRestZone < 0
            ? null
            : respawn;
    }
}
