using SilksongCoop.Game.Features;
using SilksongCoop.Net;

namespace SilksongCoop.Tests;

/// <summary>Los ajustes del anfitrión tal como viajan: ida y vuelta, y lo que llega mal se queda en su valor por defecto.</summary>
public static partial class Program {
    private static void RunHostOptionTests() {
        Run("Ajustes del anfitrión: ida y vuelta", HostOptionsRoundTrip);
        Run("Ajustes del anfitrión: valores fuera de rango, de menos o de más", HostOptionsRejectBadValues);
    }

    private static void HostOptionsRoundTrip() {
        var buffer = new byte[32];
        var writer = new PacketWriter();
        writer.Reset(buffer, 0, buffer.Length);
        HostOptionCodec.Write(writer, new[] { 0, 1, 1 });
        var reader = new PacketReader();
        reader.Reset(buffer, 0, writer.Length);
        var values = new int[3];
        Assert(HostOptionCodec.Read(reader, values, new[] { 2, 2, 2 }, new[] { 1, 0, 0 }), "no leyó el formato");
        Assert(values[0] == 0 && values[1] == 1 && values[2] == 1, $"llegó {string.Join(",", values)}");
    }

    private static void HostOptionsRejectBadValues() {
        // Uno fuera de rango (7 con 2 opciones), y solo 2 de 3: el que falta y el malo, por defecto
        var buffer = new byte[32];
        var writer = new PacketWriter();
        writer.Reset(buffer, 0, buffer.Length);
        writer.WriteByte(HostOptionCodec.FormatVersion);
        writer.WriteByte(2);
        writer.WriteByte(7);
        writer.WriteByte(1);
        var reader = new PacketReader();
        reader.Reset(buffer, 0, writer.Length);
        var values = new int[3];
        Assert(HostOptionCodec.Read(reader, values, new[] { 2, 2, 2 }, new[] { 1, 0, 0 }), "no leyó el formato");
        Assert(values[0] == 1 && values[1] == 1 && values[2] == 0, $"llegó {string.Join(",", values)}");

        // De una versión más nueva con más ajustes: los de más se saltan
        writer.Reset(buffer, 0, buffer.Length);
        HostOptionCodec.Write(writer, new[] { 0, 0, 1, 1, 1 });
        reader.Reset(buffer, 0, writer.Length);
        Assert(HostOptionCodec.Read(reader, values, new[] { 2, 2, 2 }, new[] { 1, 0, 0 }), "no leyó el formato");
        Assert(values[0] == 0 && values[1] == 0 && values[2] == 1, $"llegó {string.Join(",", values)}");

        // Versión 0: no se entiende
        writer.Reset(buffer, 0, buffer.Length);
        writer.WriteByte(0);
        reader.Reset(buffer, 0, writer.Length);
        Assert(!HostOptionCodec.Read(reader, values, new[] { 2, 2, 2 }, new[] { 1, 0, 0 }), "aceptó la versión 0");
    }
}
