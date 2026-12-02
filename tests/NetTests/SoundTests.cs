using System;
using System.Collections.Generic;
using SilksongCoop.Game.Players.Sounds;
using SilksongCoop.Net;

namespace SilksongCoop.Tests;

/// <summary>El formato de los sonidos del compañero: ida y vuelta y datos manipulados.</summary>
public static partial class Program {
    private static void RunSoundTests() {
        Run("Sonidos: ida y vuelta de cada tipo de evento", SoundRoundTrip);
        Run("Sonidos: marcas desconocidas o demasiados eventos se rechazan", SoundRejectsBadData);
    }

    private static void SoundRoundTrip() {
        var events = new List<SoundEvent> {
            new() {
                Kind = SoundEventKind.Shot, SourceKind = SoundSourceKind.Prefab, Source = 7, Clip = 0xDEADBEEF, Volume = 0.7f,
                Pitch = 0.96f, OffsetX = 1.5f, OffsetY = -0.25f
            },
            new() {
                Kind = SoundEventKind.Start, SourceKind = SoundSourceKind.HeroPath, Source = 9, Id = 42, Clip = 5, Volume = 1f,
                Pitch = 1.05f, Time = 0.35f, Loop = true
            },
            new() { Kind = SoundEventKind.Change, Id = 42, Volume = 0.5f, Pitch = 1.2f },
            new() { Kind = SoundEventKind.Stop, Id = 42 }
        };
        var buffer = new byte[1000];
        var writer = new PacketWriter();
        writer.Reset(buffer, 0, buffer.Length);
        SoundFrame.Write(writer, 1234, 77, events, 0, events.Count);
        Assert(writer.Length <= 7 + events.Count * SoundFrame.MaxEventSize, "un evento ocupa más de lo previsto");
        var reader = new PacketReader();
        reader.Reset(buffer, 0, writer.Length);
        var read = new List<SoundEvent>();
        SoundFrame.Read(reader, out var tick, out var scene, read);
        Assert(tick == 1234 && scene == 77 && read.Count == 4, "cabecera o número de eventos distintos");
        var shot = read[0];
        Assert(shot.Kind == SoundEventKind.Shot && shot.SourceKind == SoundSourceKind.Prefab && shot.Clip == 0xDEADBEEF &&
               Math.Abs(shot.Volume - 0.7f) < 0.01f && Math.Abs(shot.Pitch - 0.96f) < 0.002f &&
               Math.Abs(shot.OffsetX - 1.5f) < 0.02f && Math.Abs(shot.OffsetY + 0.25f) < 0.02f, "sonido suelto distinto");
        var start = read[1];
        Assert(start.Kind == SoundEventKind.Start && start.SourceKind == SoundSourceKind.HeroPath && start.Id == 42 &&
               start.Loop && Math.Abs(start.Time - 0.35f) < 0.002f && start.OffsetX == 0f, "inicio de fuente distinto");
        Assert(read[2].Kind == SoundEventKind.Change && Math.Abs(read[2].Volume - 0.5f) < 0.01f &&
               Math.Abs(read[2].Pitch - 1.2f) < 0.002f, "cambio de fuente distinto");
        Assert(read[3].Kind == SoundEventKind.Stop && read[3].Id == 42, "parada distinta");
    }

    private static void SoundRejectsBadData() {
        var buffer = new byte[64];
        var writer = new PacketWriter();
        writer.Reset(buffer, 0, buffer.Length);
        writer.WriteUInt(1);
        writer.WriteUShort(1);
        writer.WriteByte(1);
        writer.WriteByte(0x10); // marca que no existe
        writer.WriteUInt(1);
        writer.WriteUShort(1);
        Assert(SoundThrows(buffer, writer.Length), "se aceptó una marca desconocida");

        writer.Reset(buffer, 0, buffer.Length);
        writer.WriteUInt(1);
        writer.WriteUShort(1);
        writer.WriteByte(200);
        Assert(SoundThrows(buffer, writer.Length), "se aceptaron 200 sonidos en un tick");
    }

    private static bool SoundThrows(byte[] buffer, int length) {
        var reader = new PacketReader();
        reader.Reset(buffer, 0, length);
        try {
            SoundFrame.Read(reader, out _, out _, new List<SoundEvent>());
            return false;
        } catch (PacketException) {
            return true;
        }
    }
}
