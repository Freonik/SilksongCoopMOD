using System;
using System.Collections.Generic;
using SilksongCoop.Net;

namespace SilksongCoop.Game.Players.Sounds;

/// <summary>Qué pasa con un sonido de Hornet.</summary>
internal enum SoundEventKind : byte {
    /// <summary>Un sonido suelto (<c>PlayOneShot</c>).</summary>
    Shot = 0,

    /// <summary>Una fuente empieza a sonar (<c>Play()</c>), desde un punto del clip.</summary>
    Start = 1,

    /// <summary>Una fuente deja de sonar.</summary>
    Stop = 2,

    /// <summary>Una fuente que suena cambia de volumen o tono.</summary>
    Change = 3
}

/// <summary>De dónde sale el sonido, para copiar en el otro PC su mezclador y su 2D/3D.</summary>
internal enum SoundSourceKind : byte {
    /// <summary>Una fuente de Hornet: la misma ruta en la Hornet de cada PC.</summary>
    HeroPath = 0,

    /// <summary>Una fuente del pool o de algo que creó: por el nombre de su objeto.</summary>
    Prefab = 1
}

internal struct SoundEvent {
    public SoundEventKind Kind;
    public SoundSourceKind SourceKind;

    /// <summary>Huella de la ruta bajo Hornet o del nombre del objeto de la fuente.</summary>
    public uint Source;

    /// <summary>Fuente que suena (para pararla o cambiarla después); 0 en los sueltos.</summary>
    public ushort Id;

    /// <summary>Huella del nombre del clip.</summary>
    public uint Clip;

    public float Volume;
    public float Pitch;

    /// <summary>Punto del clip al empezar, en segundos.</summary>
    public float Time;

    public bool Loop;

    /// <summary>Dónde suena respecto a Hornet (las de Hornet suenan en ella: 0).</summary>
    public float OffsetX;

    public float OffsetY;
}

/// <summary>
/// Formato de los sonidos de un tick: tick, sala y eventos. Lo que llega de otro jugador se valida (número de eventos,
/// tipos, números finitos y acotados).
/// </summary>
internal static class SoundFrame {
    public const int MaxEvents = 48;

    private const float OffsetStep = 64f;
    private const float PitchStep = 1000f;
    private const float TimeStep = 1000f;

    private const byte LoopFlag = 0x80;
    private const byte PrefabFlag = 0x40;
    private const byte KindMask = 0x03;

    /// <summary>Bytes como mucho de un evento (para no pasarse del mensaje).</summary>
    public const int MaxEventSize = 1 + 4 + 2 + 4 + 1 + 2 + 4 + 4;

    public static void Write(PacketWriter writer, uint tick, ushort scene, List<SoundEvent> events, int start, int count) {
        writer.WriteUInt(tick);
        writer.WriteUShort(scene);
        writer.WriteByte((byte) count);
        for (var i = start; i < start + count; i++) {
            var e = events[i];
            var head = (byte) ((byte) e.Kind & KindMask);
            if (e.SourceKind == SoundSourceKind.Prefab) {
                head |= PrefabFlag;
            }

            if (e.Loop) {
                head |= LoopFlag;
            }

            writer.WriteByte(head);
            writer.WriteUInt(e.Source);
            writer.WriteUShort(e.Id);
            if (e.Kind == SoundEventKind.Stop) {
                continue;
            }

            if (e.Kind != SoundEventKind.Change) {
                writer.WriteUInt(e.Clip);
            }

            writer.WriteByte(Volume(e.Volume));
            writer.WriteShort(Quantize(e.Pitch, PitchStep));
            if (e.Kind == SoundEventKind.Change) {
                continue;
            }

            writer.WriteUShort((ushort) Math.Max(0, Math.Min(ushort.MaxValue, Math.Round(e.Time * TimeStep))));
            if (e.SourceKind == SoundSourceKind.Prefab) {
                writer.WriteShort(Quantize(e.OffsetX, OffsetStep));
                writer.WriteShort(Quantize(e.OffsetY, OffsetStep));
            }
        }
    }

    public static void Read(PacketReader reader, out uint tick, out ushort scene, List<SoundEvent> events) {
        tick = reader.ReadUInt();
        scene = reader.ReadUShort();
        var count = reader.ReadByte();
        if (count > MaxEvents) {
            throw new PacketException($"Demasiados sonidos en un tick ({count})");
        }

        for (var i = 0; i < count; i++) {
            var head = reader.ReadByte();
            var e = new SoundEvent {
                Kind = (SoundEventKind) (head & KindMask),
                SourceKind = (head & PrefabFlag) != 0 ? SoundSourceKind.Prefab : SoundSourceKind.HeroPath,
                Loop = (head & LoopFlag) != 0,
                Source = reader.ReadUInt(),
                Id = reader.ReadUShort()
            };
            if ((head & ~(KindMask | PrefabFlag | LoopFlag)) != 0) {
                throw new PacketException("Sonido con marcas desconocidas");
            }

            if (e.Kind != SoundEventKind.Stop) {
                if (e.Kind != SoundEventKind.Change) {
                    e.Clip = reader.ReadUInt();
                }

                e.Volume = reader.ReadByte() / 100f;
                e.Pitch = Math.Max(-3f, Math.Min(3f, reader.ReadShort() / PitchStep));
                if (e.Kind != SoundEventKind.Change) {
                    e.Time = reader.ReadUShort() / TimeStep;
                    if (e.SourceKind == SoundSourceKind.Prefab) {
                        e.OffsetX = reader.ReadShort() / OffsetStep;
                        e.OffsetY = reader.ReadShort() / OffsetStep;
                    }
                }
            }

            events.Add(e);
        }
    }

    /// <summary>Volumen en centésimas, de 0 a 2,55.</summary>
    private static byte Volume(float value) =>
        float.IsNaN(value) ? (byte) 0 : (byte) Math.Max(0, Math.Min(255, Math.Round(value * 100f)));

    private static short Quantize(float value, float step) {
        if (float.IsNaN(value) || float.IsInfinity(value)) {
            return 0;
        }

        return (short) Math.Max(short.MinValue, Math.Min(short.MaxValue, Math.Round(value * step)));
    }
}
