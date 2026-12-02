using System;
using SilksongCoop.Game.Players.Visuals;
using SilksongCoop.Net;

namespace SilksongCoop.Tests;

/// <summary>El formato del espejo (lo que dibuja Hornet): ida y vuelta, partes y datos manipulados.</summary>
public static partial class Program {
    private static void RunVisualTests() {
        Run("Espejo: ida y vuelta de raíces y nodos de cada tipo", VisualRoundTrip);
        Run("Espejo: un cuadro grande va en varias partes y se junta igual", VisualSplitsInParts);
        Run("Espejo: un tipo de nodo desconocido o demasiados nodos se rechazan", VisualRejectsBadData);
        Run("Espejo: entre listas completas solo viaja lo que aparece, cambia o se quita", VisualDeltaRoundTrip);
    }

    private static VisualFrame SampleFrame(int extraRoots) {
        var frame = new VisualFrame { Tick = 1234, SceneHash = 77 };
        frame.BeginRoot(new RootRecord { Id = 0 });
        frame.AddNode(new NodeRecord {
            Path = 11, Kind = VisualKind.Tk2d, HasDetail = true, X = 1.5f, Y = -0.25f, Z = 0.01f, Angle = 90f, ScaleX = -1f,
            ScaleY = 1f, Asset = 0xABCDEF01u, SpriteId = 37, SpriteScaleX = -1f, SpriteScaleY = 1f, HasColor = true, Color = 0x11223344u
        });
        frame.AddNode(new NodeRecord { Path = 12, Kind = VisualKind.Sprite, HasDetail = true, Asset = 5, FlipX = true, ScaleX = 1, ScaleY = 1 });
        frame.AddNode(new NodeRecord { Path = 13, Kind = VisualKind.Particles, EmitState = 0x05 });
        frame.Keywords.Add(77);
        frame.Keywords.Add(78);
        frame.Props.Add(new MaterialProp { Name = 5, X = 0.25f });
        frame.Props.Add(new MaterialProp { Name = 6, IsVector = true, X = 1, Y = 0.5f, Z = 0, W = 1 });
        frame.Props.Add(new MaterialProp { Name = 7, X = 0.9f });
        frame.AddNode(new NodeRecord {
            Path = 14, Kind = VisualKind.Trail, EmitState = 1, HasDetail = true, ScaleX = 1, ScaleY = 1, HasMaterial = true,
            MaterialName = 1234, KeywordStart = 0, KeywordCount = 2, PropStart = 0, PropCount = 2, BlockStart = 2, BlockCount = 1
        });
        frame.Points.Add((0.5f, 1f));
        frame.Points.Add((-2f, 3.25f));
        frame.AddNode(new NodeRecord { Path = 15, Kind = VisualKind.Line, HasDetail = true, ScaleX = 1, ScaleY = 1, PointStart = 0, PointCount = 2 });
        for (var r = 0; r < extraRoots; r++) {
            frame.BeginRoot(new RootRecord { Id = (ushort) (r + 1), Prefab = 999, X = 100.5f + r, Y = -3f, Z = 0.004f, Angle = -45f, ScaleX = 2f, ScaleY = -1f });
            for (var n = 0; n < 12; n++) {
                frame.AddNode(new NodeRecord { Path = (uint) (1000 + n), Kind = VisualKind.Sprite, HasDetail = true, Asset = (uint) n, X = n, ScaleX = 1, ScaleY = 1 });
            }
        }

        return frame;
    }

    /// <summary>Escribe el cuadro en partes de <paramref name="limit"/> bytes y lo vuelve a leer.</summary>
    private static (VisualFrame Frame, int Parts) WriteAndRead(VisualFrame frame, int limit) {
        var read = new VisualFrame();
        var cursor = new VisualFrame.WriteCursor();
        var parts = 0;
        var reverse = new System.Collections.Generic.List<byte[]>();
        while (!cursor.Done) {
            var buffer = new byte[limit];
            var writer = new PacketWriter();
            writer.Reset(buffer, 0, buffer.Length);
            frame.WritePart(writer, ref cursor);
            var copy = new byte[writer.Length];
            Array.Copy(buffer, copy, writer.Length);
            reverse.Add(copy);
            parts++;
        }

        // Llegan desordenadas: se juntan igual
        reverse.Reverse();
        foreach (var bytes in reverse) {
            var reader = new PacketReader();
            reader.Reset(bytes, 0, bytes.Length);
            VisualFrame.ReadHeader(reader, out var tick, out var scene, out var part, out var last, out var full);
            read.Tick = tick;
            read.SceneHash = scene;
            read.FullList = full;
            read.ReadPart(reader, part, last);
        }

        return (read, parts);
    }

    private static void VisualRoundTrip() {
        var frame = SampleFrame(1);
        var (read, parts) = WriteAndRead(frame, 1000);
        Assert(parts == 1, $"cabía en una parte y salieron {parts}");
        Assert(read.Complete, "el cuadro no quedó completo");
        Assert(read.Tick == 1234 && read.SceneHash == 77, "tick o sala distintos");
        Assert(read.Roots.Count == 2 && read.Nodes.Count == frame.Nodes.Count, $"raíces {read.Roots.Count}, nodos {read.Nodes.Count}");
        Assert(read.Roots[0].Id == 0, "la primera raíz no es Hornet");
        var tk = read.Nodes[0];
        Assert(tk.Kind == VisualKind.Tk2d && tk.Path == 11 && tk.Asset == 0xABCDEF01u && tk.SpriteId == 37, "nodo tk2d distinto");
        Assert(Math.Abs(tk.X - 1.5f) < 0.01f && Math.Abs(tk.Y + 0.25f) < 0.01f && Math.Abs(tk.Angle - 90f) < 0.02f, "transformación tk2d distinta");
        Assert(Math.Abs(tk.ScaleX + 1f) < 0.002f && Math.Abs(tk.SpriteScaleX + 1f) < 0.002f && tk.Color == 0x11223344u, "escala o color tk2d distintos");
        Assert(read.Nodes[1].FlipX && !read.Nodes[1].FlipY && read.Nodes[1].Asset == 5, "nodo sprite distinto");
        Assert(!read.Nodes[2].HasDetail && read.Nodes[2].EmitState == 0x05, "estado de partículas sin detalle distinto");
        var trail = read.Nodes[3];
        Assert(trail.EmitState == 1 && trail.HasMaterial && trail.MaterialName == 1234 && trail.KeywordCount == 2 &&
               read.Keywords[trail.KeywordStart + 1] == 78, "estela o sus palabras clave distintas");
        Assert(trail.PropCount == 2 && read.Props[trail.PropStart + 1].IsVector && Math.Abs(read.Props[trail.PropStart + 1].Y - 0.5f) < 1e-6f,
            "valores del material distintos");
        Assert(trail.BlockCount == 1 && Math.Abs(read.Props[trail.BlockStart].X - 0.9f) < 1e-6f, "bloque de propiedades distinto");
        Assert(read.SignatureOf(trail) == frame.SignatureOf(frame.Nodes[3]), "la huella del material no coincide en los dos lados");
        var line = read.Nodes[4];
        Assert(line.PointCount == 2 && Math.Abs(read.Points[line.PointStart + 1].Y - 3.25f) < 0.01f, "puntos de la línea distintos");
        var spawned = read.Roots[1];
        Assert(spawned.Id == 1 && spawned.Prefab == 999 && Math.Abs(spawned.X - 100.5f) < 1e-4f && Math.Abs(spawned.ScaleY + 1f) < 0.002f,
            "raíz creada distinta");
    }

    private static void VisualSplitsInParts() {
        var frame = SampleFrame(6);
        var (read, parts) = WriteAndRead(frame, 300);
        Assert(parts > 1, "no hizo falta partirlo: la prueba no prueba nada");
        Assert(read.Complete, "el cuadro partido no quedó completo");
        Assert(read.Nodes.Count == frame.Nodes.Count, $"nodos {read.Nodes.Count} de {frame.Nodes.Count}");
        // Una raíz partida entre dos mensajes llega como dos registros con el mismo id: se cuentan sus nodos
        for (ushort id = 1; id <= 6; id++) {
            var count = 0;
            foreach (var root in read.Roots) {
                if (root.Id == id) {
                    count += root.NodeCount;
                }
            }

            Assert(count == 12, $"la raíz {id} llegó con {count} nodos");
        }

        // Falta una parte: no se usa
        var partial = new VisualFrame();
        var cursor = new VisualFrame.WriteCursor();
        var buffer = new byte[300];
        var writer = new PacketWriter();
        writer.Reset(buffer, 0, buffer.Length);
        frame.WritePart(writer, ref cursor);
        var reader = new PacketReader();
        reader.Reset(buffer, 0, writer.Length);
        VisualFrame.ReadHeader(reader, out _, out _, out var part, out var last, out _);
        partial.ReadPart(reader, part, last);
        Assert(!partial.Complete, "con una sola parte de varias se dio por completo");
    }

    private static void VisualRejectsBadData() {
        var buffer = new byte[64];
        var writer = new PacketWriter();
        writer.Reset(buffer, 0, buffer.Length);
        writer.WriteUInt(1);
        writer.WriteUShort(1);
        writer.WriteByte(0x80);
        writer.WriteUShort(0);
        writer.WriteByte(0);
        writer.WriteVarUInt(1);
        writer.WriteUInt(5);
        writer.WriteByte(0x0F); // tipo 7 con detalle: no existe (un 7 solo, sin más marcas, es «ya no se ve»)
        Assert(Throws(buffer, writer.Length), "se aceptó un tipo de nodo desconocido");

        writer.Reset(buffer, 0, buffer.Length);
        writer.WriteUInt(1);
        writer.WriteUShort(1);
        writer.WriteByte(0x80);
        writer.WriteUShort(0);
        writer.WriteByte(0);
        writer.WriteVarUInt(100000);
        Assert(Throws(buffer, writer.Length), "se aceptaron 100000 nodos");
    }

    private static void VisualDeltaRoundTrip() {
        var full = SampleFrame(1);
        full.FullList = true;
        var (readFull, _) = WriteAndRead(full, 1000);
        Assert(readFull.FullList, "la lista completa llegó como parcial");

        var frame = new VisualFrame { Tick = 1240, SceneHash = 77 };
        frame.BeginRoot(new RootRecord { Id = 0 });
        frame.AddNode(new NodeRecord { Path = 11, Kind = VisualKind.Tk2d, HasDetail = true, Asset = 9, SpriteId = 38, ScaleX = 1, ScaleY = 1 });
        frame.AddNode(new NodeRecord { Path = 12, Kind = VisualKind.Sprite, Omit = true });
        frame.AddNode(new NodeRecord { Path = 13, Removed = true });
        frame.BeginRoot(new RootRecord { Id = 3, Prefab = 999, X = 1, ScaleX = 1, ScaleY = 1 });
        frame.AddNode(new NodeRecord { Path = 1000, Kind = VisualKind.Sprite, Omit = true });
        var (read, parts) = WriteAndRead(frame, 1000);
        Assert(parts == 1 && read.Complete && !read.FullList, "el cuadro parcial no llegó como parcial");
        Assert(read.Roots.Count == 2, $"raíces {read.Roots.Count}: también va la que no trae cambios");
        Assert(read.Roots[0].NodeCount == 2 && read.Roots[1].NodeCount == 0, "los nodos omitidos viajaron");
        Assert(read.Nodes[0].Path == 11 && read.Nodes[0].SpriteId == 38 && !read.Nodes[0].Removed, "el nodo que cambió llegó distinto");
        Assert(read.Nodes[1].Path == 13 && read.Nodes[1].Removed, "el nodo quitado no llegó como quitado");
    }

    private static bool Throws(byte[] buffer, int length) {
        var reader = new PacketReader();
        reader.Reset(buffer, 0, length);
        VisualFrame.ReadHeader(reader, out _, out _, out var part, out var last, out _);
        try {
            new VisualFrame().ReadPart(reader, part, last);
            return false;
        } catch (PacketException) {
            return true;
        }
    }
}
