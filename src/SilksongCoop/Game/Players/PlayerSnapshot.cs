using System;
using SilksongCoop.Net;

namespace SilksongCoop.Game.Players;

/// <summary>Estado del jugador en un tick: lo que hace falta para dibujarlo en otro PC.</summary>
internal struct PlayerSnapshot {
    /// <summary>Tick del remitente (60 por segundo): marca el momento exacto del estado.</summary>
    public uint Tick;

    /// <summary>Huella de la sala en la que está (se descartan los estados de otra sala).</summary>
    public ushort SceneHash;

    public float X;
    public float Y;

    /// <summary>Solo enemigos: profundidad (no viaja en el estado de los jugadores).</summary>
    public float Z;

    public bool FacingRight;
    public bool Visible;

    /// <summary>
    /// Sin el sprite principal, Hornet se ve con otro suyo: el «Tool Hornet» de las herramientas (la caña, el cañón de
    /// rosarios…), que el espejo copia. Sirve para no esconder su nombre mientras tanto.
    /// </summary>
    public bool BodyShown;

    /// <summary>Invulnerable tras un golpe o al revivir: su sprite parpadea (como <see cref="InvulnerablePulse"/>).</summary>
    public bool Invulnerable;

    /// <summary>Sentado en un banco (para sentarlo al lado si el que mira está en el mismo banco).</summary>
    public bool AtBench;

    /// <summary>Tocando el Needolin: lo que escucha en la sala reacciona también a él (<see cref="PartnerNeedolin"/>).</summary>
    public bool Performing;

    /// <summary>
    /// Sprite que se ve: huella del nombre de su colección (<see cref="Visuals.VisualHash"/>, 0 si no tiene) e id dentro
    /// de ella. Por nombre y no por un número de una lista, porque cada blasón, el viento y algunas escenas dibujan a
    /// Hornet con colecciones de otras bibliotecas: así llega cualquiera.
    /// </summary>
    public uint Collection;

    public ushort SpriteId;

    /// <summary>Solo enemigos: giro en centésimas de grado (no viaja en el estado de los jugadores).</summary>
    public ushort Rotation;

    /// <summary>Solo enemigos: si se dibuja, si choca, si es invencible y desde dónde (no viaja con los jugadores).</summary>
    public byte Extra;

    /// <summary>Solo enemigos: daño al tocarlo (lo cambia su lógica; no viaja con los jugadores).</summary>
    public byte Damage;

    private const byte FacingRightFlag = 1;
    private const byte VisibleFlag = 2;
    private const byte PerformingFlag = 4;
    private const byte InvulnerableFlag = 8;
    private const byte AtBenchFlag = 16;
    private const byte BodyShownFlag = 32;

    /// <summary>Tamaño en bytes.</summary>
    public const int Size = 4 + 2 + 4 + 4 + 1 + 4 + 2;

    public void Write(PacketWriter writer) {
        writer.WriteUInt(Tick);
        writer.WriteUShort(SceneHash);
        writer.WriteFloat(X);
        writer.WriteFloat(Y);
        writer.WriteByte((byte) ((FacingRight ? FacingRightFlag : 0) | (Visible ? VisibleFlag : 0) |
                                 (Invulnerable ? InvulnerableFlag : 0) |
                                 (AtBench ? AtBenchFlag : 0) | (Performing ? PerformingFlag : 0) |
                                 (BodyShown ? BodyShownFlag : 0)));
        writer.WriteUInt(Collection);
        writer.WriteUShort(SpriteId);
    }

    /// <summary>Lee un estado; falso si la posición no es un número válido (NaN, infinito o fuera del mundo).</summary>
    public bool Read(PacketReader reader) {
        Tick = reader.ReadUInt();
        SceneHash = reader.ReadUShort();
        X = reader.ReadFloat();
        Y = reader.ReadFloat();
        var flags = reader.ReadByte();
        FacingRight = (flags & FacingRightFlag) != 0;
        Visible = (flags & VisibleFlag) != 0;
        Invulnerable = (flags & InvulnerableFlag) != 0;
        AtBench = (flags & AtBenchFlag) != 0;
        Performing = (flags & PerformingFlag) != 0;
        BodyShown = (flags & BodyShownFlag) != 0;
        Collection = reader.ReadUInt();
        SpriteId = reader.ReadUShort();
        return Finite(X) && Finite(Y);
    }

    private static bool Finite(float value) =>
        !float.IsNaN(value) && !float.IsInfinity(value) && Math.Abs(value) <= Enemies.EnemyFrame.MaxCoordinate;

    /// <summary>Si dibujarían lo mismo (para no repetir estados de un jugador quieto).</summary>
    public bool SameLook(in PlayerSnapshot other) =>
        X == other.X && Y == other.Y && FacingRight == other.FacingRight && Visible == other.Visible &&
        Invulnerable == other.Invulnerable && AtBench == other.AtBench && Performing == other.Performing &&
        BodyShown == other.BodyShown &&
        Collection == other.Collection && SpriteId == other.SpriteId && SceneHash == other.SceneHash;

    /// <summary>Huella de 16 bits del nombre de una sala (FNV-1a).</summary>
    public static ushort HashScene(string scene) {
        if (string.IsNullOrEmpty(scene)) {
            return 0;
        }

        var hash = 2166136261u;
        foreach (var c in scene) {
            hash = (hash ^ c) * 16777619u;
        }

        var folded = (ushort) (hash ^ (hash >> 16));
        return folded == 0 ? (ushort) 1 : folded;
    }
}
