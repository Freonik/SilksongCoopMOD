using System;
using System.Collections.Generic;
using SilksongCoop.Net;

namespace SilksongCoop.Game.Players.Visuals;

/// <summary>Qué dibuja un nodo del espejo (decide qué detalle lleva).</summary>
internal enum VisualKind : byte {
    /// <summary>Malla fija (<c>MeshRenderer</c> sin tk2d): solo transformación.</summary>
    Mesh = 0,
    Tk2d = 1,
    Sprite = 2,
    Particles = 3,
    Line = 4,
    Trail = 5,
    Mask = 6
}

/// <summary>Un renderer visible en un tick, relativo a su raíz (Hornet o algo que ella creó).</summary>
internal struct NodeRecord {
    /// <summary>Huella de la ruta desde la raíz (<see cref="VisualHash.Path"/>).</summary>
    public uint Path;

    public VisualKind Kind;

    /// <summary>Lleva transformación, sprite y color (si no, se usa el último recibido).</summary>
    public bool HasDetail;

    public float X;
    public float Y;
    public float Z;

    /// <summary>Giro en grados.</summary>
    public float Angle;

    /// <summary>Escala con signo (el signo de Y lleva el reflejo).</summary>
    public float ScaleX;

    public float ScaleY;

    /// <summary>tk2d: colección; sprite y máscara: sprite (huellas de <see cref="VisualHash"/>).</summary>
    public uint Asset;

    /// <summary>tk2d: id del sprite dentro de la colección.</summary>
    public ushort SpriteId;

    /// <summary>tk2d: su propia escala (la que cambia <c>FlipX</c>).</summary>
    public float SpriteScaleX;

    public float SpriteScaleY;

    public bool FlipX;
    public bool FlipY;

    public bool HasColor;

    /// <summary>RGBA de 8 bits.</summary>
    public uint Color;

    public bool HasFlash;

    /// <summary>Destello del material (<c>_FlashAmount</c>, 0-255).</summary>
    public byte FlashAmount;

    /// <summary>RGB de 8 bits de <c>_FlashColor</c>.</summary>
    public uint FlashColor;

    /// <summary>Partículas y estelas (siempre va): bit 0 emite, bits 1-7 contador de reinicios.</summary>
    public byte EmitState;

    /// <summary>Línea: puntos en <see cref="VisualFrame.Points"/>, en el espacio del nodo.</summary>
    public int PointStart;

    public int PointCount;
}

/// <summary>Una raíz del espejo: Hornet (id 0) o algo que ella creó, con su sitio en el mundo.</summary>
internal struct RootRecord {
    public ushort Id;

    /// <summary>Solo raíces creadas: huella del nombre de su prefab.</summary>
    public uint Prefab;

    public float X;
    public float Y;
    public float Z;
    public float Angle;
    public float ScaleX;
    public float ScaleY;

    /// <summary>Solo Hornet: color de su sprite principal (parpadeos, tintes).</summary>
    public bool HasMainColor;

    public uint MainColor;

    public bool HasMainFlash;
    public byte MainFlashAmount;
    public uint MainFlashColor;

    public int NodeStart;
    public int NodeCount;
}

/// <summary>
/// Lo que dibuja un jugador en un tick (Hornet y lo que ella creó), y su formato en la red. Puede ir en varias partes si no
/// cabe en un mensaje; solo se usa entero.
/// </summary>
internal sealed class VisualFrame {
    public const int MaxParts = 8;
    public const int MaxRoots = 64;
    public const int MaxNodes = 512;
    public const int MaxPointsPerLine = 32;

    private const byte LastPartFlag = 0x80;

    private const byte RootMainColor = 1;
    private const byte RootMainFlash = 2;
    private const byte RootPlaced = 4;

    private const byte NodeKindMask = 0x07;
    private const byte NodeDetail = 0x08;
    private const byte NodeColor = 0x10;
    private const byte NodeFlash = 0x20;
    private const byte NodeFlipX = 0x40;
    private const byte NodeFlipY = 0x80;

    /// <summary>Posiciones relativas en 1/256 de unidad (±128 u).</summary>
    private const float PositionStep = 256f;

    /// <summary>Escalas en 1/1024 (±32).</summary>
    private const float ScaleStep = 1024f;

    public uint Tick;
    public ushort SceneHash;

    /// <summary>Partes recibidas (bit por parte) y cuántas son (0 hasta recibir la última).</summary>
    public int PartsMask;

    public int PartCount;

    public readonly List<RootRecord> Roots = new();
    public readonly List<NodeRecord> Nodes = new();
    public readonly List<(float X, float Y)> Points = new();

    public bool Complete => PartCount > 0 && PartsMask == (1 << PartCount) - 1;

    public void Clear() {
        Tick = 0;
        SceneHash = 0;
        PartsMask = 0;
        PartCount = 0;
        Roots.Clear();
        Nodes.Clear();
        Points.Clear();
    }

    /// <summary>Añade una raíz; sus nodos son los que se añadan hasta la siguiente.</summary>
    public void BeginRoot(in RootRecord root) {
        var record = root;
        record.NodeStart = Nodes.Count;
        record.NodeCount = 0;
        Roots.Add(record);
    }

    public void AddNode(in NodeRecord node) {
        Nodes.Add(node);
        var last = Roots.Count - 1;
        var root = Roots[last];
        root.NodeCount++;
        Roots[last] = root;
    }

    // =====================================================================================================
    // Escritura
    // =====================================================================================================

    /// <summary>Cursor de escritura entre partes.</summary>
    public struct WriteCursor {
        public int Root;
        public int Node;
        public int Part;
        public bool Done;
    }

    /// <summary>
    /// Escribe la siguiente parte en <paramref name="writer"/> (cabecera incluida) con lo que quepa. Una raíz que no
    /// cabe entera sigue en la parte siguiente, con su cabecera repetida.
    /// </summary>
    public void WritePart(PacketWriter writer, ref WriteCursor cursor) {
        writer.WriteUInt(Tick);
        writer.WriteUShort(SceneHash);
        var partPosition = writer.Position;
        writer.WriteByte(0);
        var wroteSomething = false;
        while (cursor.Root < Roots.Count) {
            var root = Roots[cursor.Root];
            var remainingNodes = root.NodeCount - cursor.Node;
            var headerSize = RootHeaderSize(root) + 2;
            if (writer.Remaining < headerSize + 1) {
                break;
            }

            // Cuántos nodos de esta raíz caben
            var budget = writer.Remaining - headerSize;
            var fit = 0;
            for (var i = 0; i < remainingNodes; i++) {
                var size = NodeSize(Nodes[root.NodeStart + cursor.Node + i]);
                if (size > budget) {
                    break;
                }

                budget -= size;
                fit++;
            }

            if (fit == 0 && remainingNodes > 0) {
                if (!wroteSomething) {
                    // Un nodo que no cabe ni solo en un mensaje: se salta (no pasa con los límites de puntos)
                    cursor.Node++;
                    continue;
                }

                break;
            }

            WriteRootHeader(writer, root);
            writer.WriteVarUInt((uint) fit);
            for (var i = 0; i < fit; i++) {
                WriteNode(writer, Nodes[root.NodeStart + cursor.Node + i]);
            }

            wroteSomething = true;
            cursor.Node += fit;
            if (cursor.Node >= root.NodeCount) {
                cursor.Root++;
                cursor.Node = 0;
            } else {
                break;
            }
        }

        cursor.Done = cursor.Root >= Roots.Count || cursor.Part + 1 >= MaxParts;
        var end = writer.Position;
        writer.Seek(partPosition);
        writer.WriteByte((byte) (cursor.Part | (cursor.Done ? LastPartFlag : 0)));
        writer.Seek(end);
        cursor.Part++;
    }

    private static int RootHeaderSize(in RootRecord root) {
        var size = 3;
        if (root.HasMainColor) {
            size += 4;
        }

        if (root.HasMainFlash) {
            size += 4;
        }

        if (root.Id != 0) {
            size += 4 + 12 + 6;
        }

        return size;
    }

    private int NodeSize(in NodeRecord node) {
        var size = 5;
        if (node.Kind is VisualKind.Particles or VisualKind.Trail) {
            size++;
        }

        if (!node.HasDetail) {
            return size;
        }

        size += 12;
        switch (node.Kind) {
            case VisualKind.Tk2d:
                size += 10;
                break;
            case VisualKind.Sprite:
            case VisualKind.Mask:
                size += 4;
                break;
            case VisualKind.Line:
                size += 1 + Math.Min(node.PointCount, MaxPointsPerLine) * 4;
                break;
        }

        if (node.HasColor) {
            size += 4;
        }

        if (node.HasFlash) {
            size += 4;
        }

        return size;
    }

    private static void WriteRootHeader(PacketWriter writer, in RootRecord root) {
        writer.WriteUShort(root.Id);
        var flags = (byte) ((root.HasMainColor ? RootMainColor : 0) | (root.HasMainFlash ? RootMainFlash : 0) |
                            (root.Id != 0 ? RootPlaced : 0));
        writer.WriteByte(flags);
        if (root.HasMainColor) {
            writer.WriteUInt(root.MainColor);
        }

        if (root.HasMainFlash) {
            writer.WriteByte(root.MainFlashAmount);
            WriteRgb(writer, root.MainFlashColor);
        }

        if (root.Id != 0) {
            writer.WriteUInt(root.Prefab);
            writer.WriteFloat(root.X);
            writer.WriteFloat(root.Y);
            writer.WriteFloat(root.Z);
            writer.WriteShort(Angle(root.Angle));
            writer.WriteShort(Quantize(root.ScaleX, ScaleStep));
            writer.WriteShort(Quantize(root.ScaleY, ScaleStep));
        }
    }

    private void WriteNode(PacketWriter writer, in NodeRecord node) {
        writer.WriteUInt(node.Path);
        var flags = (byte) ((byte) node.Kind & NodeKindMask);
        if (node.HasDetail) {
            flags |= NodeDetail;
            if (node.HasColor) {
                flags |= NodeColor;
            }

            if (node.HasFlash) {
                flags |= NodeFlash;
            }

            if (node.FlipX) {
                flags |= NodeFlipX;
            }

            if (node.FlipY) {
                flags |= NodeFlipY;
            }
        }

        writer.WriteByte(flags);
        if (node.Kind is VisualKind.Particles or VisualKind.Trail) {
            writer.WriteByte(node.EmitState);
        }

        if (!node.HasDetail) {
            return;
        }

        writer.WriteShort(Quantize(node.X, PositionStep));
        writer.WriteShort(Quantize(node.Y, PositionStep));
        writer.WriteShort(Quantize(node.Z, PositionStep));
        writer.WriteShort(Angle(node.Angle));
        writer.WriteShort(Quantize(node.ScaleX, ScaleStep));
        writer.WriteShort(Quantize(node.ScaleY, ScaleStep));
        switch (node.Kind) {
            case VisualKind.Tk2d:
                writer.WriteUInt(node.Asset);
                writer.WriteUShort(node.SpriteId);
                writer.WriteShort(Quantize(node.SpriteScaleX, ScaleStep));
                writer.WriteShort(Quantize(node.SpriteScaleY, ScaleStep));
                break;
            case VisualKind.Sprite:
            case VisualKind.Mask:
                writer.WriteUInt(node.Asset);
                break;
            case VisualKind.Line:
                var count = Math.Min(node.PointCount, MaxPointsPerLine);
                writer.WriteByte((byte) count);
                for (var i = 0; i < count; i++) {
                    var (x, y) = Points[node.PointStart + i];
                    writer.WriteShort(Quantize(x, PositionStep));
                    writer.WriteShort(Quantize(y, PositionStep));
                }

                break;
        }

        if (node.HasColor) {
            writer.WriteUInt(node.Color);
        }

        if (node.HasFlash) {
            writer.WriteByte(node.FlashAmount);
            WriteRgb(writer, node.FlashColor);
        }
    }

    private static void WriteRgb(PacketWriter writer, uint rgb) {
        writer.WriteByte((byte) (rgb >> 16));
        writer.WriteByte((byte) (rgb >> 8));
        writer.WriteByte((byte) rgb);
    }

    private static short Quantize(float value, float step) {
        if (float.IsNaN(value)) {
            return 0;
        }

        var scaled = Math.Round(value * step);
        return (short) Math.Max(short.MinValue, Math.Min(short.MaxValue, scaled));
    }

    /// <summary>Grados en centésimas, entre -180 y 180.</summary>
    private static short Angle(float degrees) {
        if (float.IsNaN(degrees) || float.IsInfinity(degrees)) {
            return 0;
        }

        var a = degrees % 360f;
        if (a > 180f) {
            a -= 360f;
        } else if (a < -180f) {
            a += 360f;
        }

        return (short) Math.Max(-18000, Math.Min(18000, Math.Round(a * 100f)));
    }

    // =====================================================================================================
    // Lectura
    // =====================================================================================================

    /// <summary>Lee la cabecera de una parte: tick, sala, número de parte y si es la última.</summary>
    public static void ReadHeader(PacketReader reader, out uint tick, out ushort scene, out int part, out bool last) {
        tick = reader.ReadUInt();
        scene = reader.ReadUShort();
        var info = reader.ReadByte();
        part = info & 0x0F;
        last = (info & LastPartFlag) != 0;
    }

    /// <summary>
    /// Añade al cuadro el contenido de una parte (tras <see cref="ReadHeader"/>). Lo que llega de otro jugador se valida:
    /// límites de raíces, nodos y puntos, y números finitos.
    /// </summary>
    public void ReadPart(PacketReader reader, int part, bool last) {
        if (part >= MaxParts || (PartsMask & (1 << part)) != 0) {
            return;
        }

        while (reader.Remaining > 0) {
            if (Roots.Count >= MaxRoots) {
                throw new PacketException("Demasiadas raíces en el espejo");
            }

            var root = new RootRecord { Id = reader.ReadUShort() };
            var flags = reader.ReadByte();
            if ((flags & RootMainColor) != 0) {
                root.HasMainColor = true;
                root.MainColor = reader.ReadUInt();
            }

            if ((flags & RootMainFlash) != 0) {
                root.HasMainFlash = true;
                root.MainFlashAmount = reader.ReadByte();
                root.MainFlashColor = ReadRgb(reader);
            }

            if ((flags & RootPlaced) != 0) {
                root.Prefab = reader.ReadUInt();
                root.X = Finite(reader.ReadFloat());
                root.Y = Finite(reader.ReadFloat());
                root.Z = Finite(reader.ReadFloat());
                root.Angle = reader.ReadShort() / 100f;
                root.ScaleX = reader.ReadShort() / ScaleStep;
                root.ScaleY = reader.ReadShort() / ScaleStep;
            }

            var count = reader.ReadVarUInt();
            if (count > MaxNodes || Nodes.Count + count > MaxNodes) {
                throw new PacketException($"Demasiados nodos en el espejo ({count})");
            }

            BeginRoot(root);
            for (var i = 0; i < count; i++) {
                AddNode(ReadNode(reader));
            }
        }

        PartsMask |= 1 << part;
        if (last) {
            PartCount = part + 1;
        }
    }

    private NodeRecord ReadNode(PacketReader reader) {
        var node = new NodeRecord { Path = reader.ReadUInt() };
        var flags = reader.ReadByte();
        var kind = flags & NodeKindMask;
        if (kind > (int) VisualKind.Mask) {
            throw new PacketException($"Tipo de nodo desconocido ({kind})");
        }

        node.Kind = (VisualKind) kind;
        if (node.Kind is VisualKind.Particles or VisualKind.Trail) {
            node.EmitState = reader.ReadByte();
        }

        if ((flags & NodeDetail) == 0) {
            return node;
        }

        node.HasDetail = true;
        node.FlipX = (flags & NodeFlipX) != 0;
        node.FlipY = (flags & NodeFlipY) != 0;
        node.X = reader.ReadShort() / PositionStep;
        node.Y = reader.ReadShort() / PositionStep;
        node.Z = reader.ReadShort() / PositionStep;
        node.Angle = reader.ReadShort() / 100f;
        node.ScaleX = reader.ReadShort() / ScaleStep;
        node.ScaleY = reader.ReadShort() / ScaleStep;
        switch (node.Kind) {
            case VisualKind.Tk2d:
                node.Asset = reader.ReadUInt();
                node.SpriteId = reader.ReadUShort();
                node.SpriteScaleX = reader.ReadShort() / ScaleStep;
                node.SpriteScaleY = reader.ReadShort() / ScaleStep;
                break;
            case VisualKind.Sprite:
            case VisualKind.Mask:
                node.Asset = reader.ReadUInt();
                break;
            case VisualKind.Line:
                var count = reader.ReadByte();
                if (count > MaxPointsPerLine) {
                    throw new PacketException($"Línea con demasiados puntos ({count})");
                }

                node.PointStart = Points.Count;
                node.PointCount = count;
                for (var i = 0; i < count; i++) {
                    Points.Add((reader.ReadShort() / PositionStep, reader.ReadShort() / PositionStep));
                }

                break;
        }

        if ((flags & NodeColor) != 0) {
            node.HasColor = true;
            node.Color = reader.ReadUInt();
        }

        if ((flags & NodeFlash) != 0) {
            node.HasFlash = true;
            node.FlashAmount = reader.ReadByte();
            node.FlashColor = ReadRgb(reader);
        }

        return node;
    }

    private static uint ReadRgb(PacketReader reader) =>
        ((uint) reader.ReadByte() << 16) | ((uint) reader.ReadByte() << 8) | reader.ReadByte();

    private static float Finite(float value) =>
        float.IsNaN(value) || float.IsInfinity(value) ? 0f : Math.Max(-100000f, Math.Min(100000f, value));
}

/// <summary>Huellas FNV-1a de 32 bits de rutas y nombres: iguales en todos los PC.</summary>
internal static class VisualHash {
    public static uint Of(string text) {
        var hash = 2166136261u;
        if (text != null) {
            foreach (var c in text) {
                hash = (hash ^ c) * 16777619u;
            }
        }

        return hash == 0 ? 1u : hash;
    }

    /// <summary>Huella de un sprite: nombre y textura (dos sprites distintos pueden llamarse igual).</summary>
    public static uint Sprite(string name, string texture) => Of((name ?? string.Empty) + "\n" + (texture ?? string.Empty));
}
