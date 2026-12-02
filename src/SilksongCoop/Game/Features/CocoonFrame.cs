using SilksongCoop.Net;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Formato del capullo de cada jugador en la red, sin nada de Unity para probarlo fuera del juego (NetTests). Lo que llega
/// se valida: sala demasiado larga, punto imposible, marcador que no mide 16 bytes y tipos que no existen.
/// </summary>
internal static class CocoonFrame {
    /// <summary>Bytes del identificador de un marcador de capullo (un Guid).</summary>
    public const int GuidBytes = 16;

    /// <summary>Tipos de capullo del juego como banderas: normal 0, rosarios 1, maldito 2.</summary>
    public const byte MaxType = 3;

    /// <summary>El capullo de un jugador tal como lo cuenta su dueño.</summary>
    public sealed class State {
        public bool Has;
        public string Scene = string.Empty;
        public float X;
        public float Y;

        /// <summary>Marcador de la sala donde se coloca (sin él, el punto y el juego lo aparta de las paredes).</summary>
        public readonly byte[] Marker = new byte[GuidBytes];

        public bool HasMarker;
        public byte Type;

        public bool SameAs(State other) {
            if (Has != other.Has || Scene != other.Scene || X != other.X || Y != other.Y || HasMarker != other.HasMarker ||
                Type != other.Type) {
                return false;
            }

            for (var i = 0; i < GuidBytes; i++) {
                if (Marker[i] != other.Marker[i]) {
                    return false;
                }
            }

            return true;
        }

        public void CopyFrom(State other) {
            Has = other.Has;
            Scene = other.Scene;
            X = other.X;
            Y = other.Y;
            HasMarker = other.HasMarker;
            Type = other.Type;
            System.Array.Copy(other.Marker, Marker, GuidBytes);
        }
    }

    public static void Write(PacketWriter writer, State state) {
        writer.WriteBool(state.Has);
        if (!state.Has) {
            return;
        }

        writer.WriteString(state.Scene ?? string.Empty);
        writer.WriteFloat(state.X);
        writer.WriteFloat(state.Y);
        writer.WriteByte(state.Type);
        writer.WriteBool(state.HasMarker);
        if (state.HasMarker) {
            writer.WriteBytes(state.Marker, 0, GuidBytes);
        }
    }

    /// <summary>Lee un capullo. False si es imposible (y entonces no se usa).</summary>
    public static bool TryRead(PacketReader reader, State state) {
        state.Has = reader.ReadByte() == 1;
        if (!state.Has) {
            state.Scene = string.Empty;
            state.HasMarker = false;
            return true;
        }

        state.Scene = reader.ReadString(ReviveFrame.MaxSceneBytes);
        state.X = reader.ReadFloat();
        state.Y = reader.ReadFloat();
        state.Type = reader.ReadByte();
        var marker = reader.ReadByte();
        if (marker > 1) {
            return false;
        }

        state.HasMarker = marker == 1;
        if (state.HasMarker) {
            reader.ReadBytes(state.Marker, 0, GuidBytes);
        } else {
            System.Array.Clear(state.Marker, 0, GuidBytes);
        }

        return !string.IsNullOrEmpty(state.Scene) && ReviveFrame.IsValidCoordinate(state.X) &&
               ReviveFrame.IsValidCoordinate(state.Y) && state.Type <= MaxType;
    }
}
