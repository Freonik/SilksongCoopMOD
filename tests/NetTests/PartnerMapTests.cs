using SilksongCoop.Game.Features;
using SilksongCoop.Net;

namespace SilksongCoop.Tests;

/// <summary>La posición de un compañero en el mapa tal como viaja: ida y vuelta, límites y lo que llega mal.</summary>
public static partial class Program {
    private static void RunPartnerMapTests() {
        Run("Compañeros en el mapa: ida y vuelta", PartnerMapRoundTrip);
        Run("Compañeros en el mapa: fuera de la sala se acota y lo que llega mal se descarta", PartnerMapRejectsBadData);
    }

    private static PacketReader PartnerMapPacket(byte state, string scene, float x, float y, out int length) {
        var buffer = new byte[128];
        var writer = new PacketWriter();
        writer.Reset(buffer, 0, buffer.Length);
        PartnerMapCodec.Write(writer, state, scene, x, y);
        length = writer.Length;
        var reader = new PacketReader();
        reader.Reset(buffer, 0, writer.Length);
        return reader;
    }

    private static void PartnerMapRoundTrip() {
        var reader = PartnerMapPacket(PartnerMapCodec.StateDowned, "Bone_04", 0.25f, 0.8f, out _);
        Assert(PartnerMapCodec.TryRead(reader, 64, out var state, out var scene, out var x, out var y), "no se leyó");
        Assert(state == PartnerMapCodec.StateDowned && scene == "Bone_04", $"llegó {state} {scene}");
        Assert(System.Math.Abs(x - 0.25f) < 0.0001f && System.Math.Abs(y - 0.8f) < 0.0001f, $"llegó {x} {y}");

        // Oculto: solo el estado, sin sala ni posición
        reader = PartnerMapPacket(PartnerMapCodec.StateHidden, "Bone_04", 0.5f, 0.5f, out var length);
        Assert(length == 1, $"oculto ocupa {length} bytes");
        Assert(PartnerMapCodec.TryRead(reader, 64, out state, out scene, out _, out _), "oculto no se leyó");
        Assert(state == PartnerMapCodec.StateHidden && scene.Length == 0, $"oculto llegó {state} «{scene}»");
    }

    private static void PartnerMapRejectsBadData() {
        var reader = PartnerMapPacket(PartnerMapCodec.StateStanding, "Bone_04", 9f, float.NaN, out _);
        Assert(PartnerMapCodec.TryRead(reader, 64, out _, out _, out var x, out var y), "no se leyó");
        Assert(System.Math.Abs(x - 1.5f) < 0.0001f && System.Math.Abs(y + 0.5f) < 0.0001f, $"no se acotó: {x} {y}");

        // Estado desconocido
        var buffer = new byte[16];
        var writer = new PacketWriter();
        writer.Reset(buffer, 0, buffer.Length);
        writer.WriteByte(9);
        reader = new PacketReader();
        reader.Reset(buffer, 0, writer.Length);
        Assert(!PartnerMapCodec.TryRead(reader, 64, out _, out _, out _, out _), "aceptó un estado desconocido");

        // Sala vacía
        reader = PartnerMapPacket(PartnerMapCodec.StateStanding, "", 0.5f, 0.5f, out _);
        Assert(!PartnerMapCodec.TryRead(reader, 64, out _, out _, out _, out _), "aceptó una sala vacía");

        // Sala más larga que el límite: el lector la rechaza
        reader = PartnerMapPacket(PartnerMapCodec.StateStanding, new string('a', 80), 0.5f, 0.5f, out _);
        var threw = false;
        try {
            PartnerMapCodec.TryRead(reader, 64, out _, out _, out _, out _);
        } catch (PacketException) {
            threw = true;
        }

        Assert(threw, "aceptó una sala demasiado larga");
    }
}
