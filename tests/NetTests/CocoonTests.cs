using SilksongCoop.Game.Features;
using SilksongCoop.Net;

namespace SilksongCoop.Tests;

/// <summary>El formato del capullo compartido: ida y vuelta y datos manipulados.</summary>
public static partial class Program {
    private static void RunCocoonTests() {
        Run("Capullo: ida y vuelta, con y sin marcador, y sin capullo", CocoonRoundTrip);
        Run("Capullo: sala vacía, punto imposible, tipo o marcador raros se rechazan", CocoonRejectsBadData);
    }

    private static CocoonFrame.State CocoonPass(CocoonFrame.State state, out bool ok) {
        var buffer = new byte[256];
        var writer = new PacketWriter();
        writer.Reset(buffer, 0, buffer.Length);
        CocoonFrame.Write(writer, state);
        var reader = new PacketReader();
        reader.Reset(buffer, 0, writer.Length);
        var read = new CocoonFrame.State();
        ok = CocoonFrame.TryRead(reader, read);
        return read;
    }

    private static void CocoonRoundTrip() {
        var state = new CocoonFrame.State { Has = true, Scene = "Abyss_12", X = 16.77f, Y = 8.5f, Type = 3, HasMarker = true };
        for (var i = 0; i < CocoonFrame.GuidBytes; i++) {
            state.Marker[i] = (byte) (i * 7);
        }

        var read = CocoonPass(state, out var ok);
        Assert(ok && read.SameAs(state), "el capullo con marcador no vuelve igual");

        state.HasMarker = false;
        System.Array.Clear(state.Marker, 0, CocoonFrame.GuidBytes);
        read = CocoonPass(state, out ok);
        Assert(ok && read.SameAs(state), "el capullo sin marcador no vuelve igual");

        read = CocoonPass(new CocoonFrame.State(), out ok);
        Assert(ok && !read.Has && read.Scene.Length == 0, "«sin capullo» no vuelve igual");
    }

    private static void CocoonRejectsBadData() {
        CocoonPass(new CocoonFrame.State { Has = true, Scene = "", X = 1, Y = 1 }, out var ok);
        Assert(!ok, "se aceptó un capullo sin sala");
        CocoonPass(new CocoonFrame.State { Has = true, Scene = "Bone_11", X = float.NaN, Y = 1 }, out ok);
        Assert(!ok, "se aceptó un punto NaN");
        CocoonPass(new CocoonFrame.State { Has = true, Scene = "Bone_11", X = 1, Y = 1e9f }, out ok);
        Assert(!ok, "se aceptó un punto fuera del mundo");
        CocoonPass(new CocoonFrame.State { Has = true, Scene = "Bone_11", X = 1, Y = 1, Type = 9 }, out ok);
        Assert(!ok, "se aceptó un tipo que no existe");

        // Bandera de marcador que no es 0 ni 1
        var buffer = new byte[64];
        var writer = new PacketWriter();
        writer.Reset(buffer, 0, buffer.Length);
        writer.WriteBool(true);
        writer.WriteString("Bone_11");
        writer.WriteFloat(1f);
        writer.WriteFloat(1f);
        writer.WriteByte(0);
        writer.WriteByte(5);
        var reader = new PacketReader();
        reader.Reset(buffer, 0, writer.Length);
        Assert(!CocoonFrame.TryRead(reader, new CocoonFrame.State()), "se aceptó una bandera de marcador rara");
    }
}
