using System;
using SilksongCoop.Game.Features;
using SilksongCoop.Net;

namespace SilksongCoop.Tests;

/// <summary>Los mensajes de caer y revivir tal como viajan: ida y vuelta, y lo que llega mal se rechaza.</summary>
public static partial class Program {
    private static void RunReviveTests() {
        Run("Caer y revivir: «cayó» y «levantado» de ida y vuelta", ReviveRoundTrip);
        Run("Caer y revivir: salas vacías, números imposibles y banderas rotas", ReviveRejectsBadData);
    }

    private static PacketWriter NewReviveWriter(byte[] buffer) {
        var writer = new PacketWriter();
        writer.Reset(buffer, 0, buffer.Length);
        return writer;
    }

    private static PacketReader NewReviveReader(byte[] buffer, int length) {
        var reader = new PacketReader();
        reader.Reset(buffer, 0, length);
        return reader;
    }

    private static void ReviveRoundTrip() {
        var buffer = new byte[256];
        var writer = NewReviveWriter(buffer);
        ReviveFrame.WriteDowned(writer, "Bone_01", 12.5f, -3.25f);
        var reader = NewReviveReader(buffer, writer.Length);
        Assert(ReviveFrame.TryReadDowned(reader, out var scene, out var x, out var y), "no leyó «cayó»");
        Assert(scene == "Bone_01" && x == 12.5f && y == -3.25f, $"llegó {scene} {x} {y}");

        writer = NewReviveWriter(buffer);
        ReviveFrame.WriteRevived(writer, 3, true, 7);
        reader = NewReviveReader(buffer, writer.Length);
        ReviveFrame.ReadRevived(reader, out var target, out var full, out var by);
        Assert(target == 3 && full && by == 7, $"llegó {target} {full} {by}");

        writer = NewReviveWriter(buffer);
        ReviveFrame.WriteRevived(writer, 2, false, 1);
        reader = NewReviveReader(buffer, writer.Length);
        ReviveFrame.ReadRevived(reader, out target, out full, out by);
        Assert(target == 2 && !full && by == 1, $"llegó {target} {full} {by}");

        writer = NewReviveWriter(buffer);
        ReviveFrame.WriteScene(writer, "Dock_03");
        reader = NewReviveReader(buffer, writer.Length);
        Assert(ReviveFrame.TryReadScene(reader, out scene) && scene == "Dock_03", $"llegó {scene}");
    }

    private static void ReviveRejectsBadData() {
        var buffer = new byte[512];

        // Sala sin nombre
        var writer = NewReviveWriter(buffer);
        ReviveFrame.WriteDowned(writer, string.Empty, 1f, 1f);
        Assert(!ReviveFrame.TryReadDowned(NewReviveReader(buffer, writer.Length), out _, out _, out _), "aceptó una sala vacía");

        // NaN, infinito y fuera del mundo
        foreach (var bad in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, 50000f, -10001f }) {
            writer = NewReviveWriter(buffer);
            ReviveFrame.WriteDowned(writer, "Bone_01", bad, 0f);
            Assert(!ReviveFrame.TryReadDowned(NewReviveReader(buffer, writer.Length), out _, out _, out _), $"aceptó x={bad}");
            writer = NewReviveWriter(buffer);
            ReviveFrame.WriteDowned(writer, "Bone_01", 0f, bad);
            Assert(!ReviveFrame.TryReadDowned(NewReviveReader(buffer, writer.Length), out _, out _, out _), $"aceptó y={bad}");
        }

        // Los límites valen
        writer = NewReviveWriter(buffer);
        ReviveFrame.WriteDowned(writer, "Bone_01", 10000f, -10000f);
        Assert(ReviveFrame.TryReadDowned(NewReviveReader(buffer, writer.Length), out _, out _, out _), "rechazó el límite del mundo");

        // Una sala demasiado larga no se lee (el lector corta por bytes)
        writer = NewReviveWriter(buffer);
        ReviveFrame.WriteDowned(writer, new string('a', 300), 0f, 0f);
        var threw = false;
        try {
            ReviveFrame.TryReadDowned(NewReviveReader(buffer, writer.Length), out _, out _, out _);
        } catch (Exception) {
            threw = true;
        }

        Assert(threw, "aceptó una sala de 300 bytes");

        // Una bandera que no es 0 ni 1 es «no completo»
        writer = NewReviveWriter(buffer);
        writer.WriteUShort(4);
        writer.WriteByte(9);
        writer.WriteUShort(5);
        ReviveFrame.ReadRevived(NewReviveReader(buffer, writer.Length), out var target, out var full, out var by);
        Assert(target == 4 && !full && by == 5, $"llegó {target} {full} {by}");

        // Un mensaje cortado lanza en vez de leer basura
        threw = false;
        try {
            ReviveFrame.ReadRevived(NewReviveReader(buffer, 2), out _, out _, out _);
        } catch (Exception) {
            threw = true;
        }

        Assert(threw, "leyó un «levantado» cortado");
    }
}
