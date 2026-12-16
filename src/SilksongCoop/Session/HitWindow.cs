using System;
using SilksongCoop.Net;

namespace SilksongCoop.Session;

/// <summary>
/// Golpes de otros PC ya aplicados a un enemigo, para no aplicar dos veces el mismo. Durante un traspaso un golpe puede
/// llegar al nuevo dueño por dos caminos (el original, dirigido al dueño anterior, y el reenvío de este) y antes se
/// aplicaban los dos. Cada golpe lleva quién pegó y un número de ese PC (<see cref="Mark"/>); por cada uno se guarda el
/// más alto visto y una máscara de 64 bits con los anteriores, como la ventana contra repeticiones de IPsec. Viaja en el
/// traspaso junto con la vida, para que el nuevo dueño sepa qué golpes ya están contados en esa vida. Lógica pura, sin
/// Unity, para probarla fuera del juego.
/// </summary>
public sealed class HitWindow {
    /// <summary>Números por detrás del más alto que se recuerdan; uno más viejo se da por repetido.</summary>
    public const int Span = 64;

    /// <summary>
    /// Distancia hacia atrás a partir de la cual el número no es un golpe atrasado sino otra cuenta (el PC volvió a
    /// conectarse con la cuenta desde cero, o el número de jugador lo tiene ahora otro PC): se empieza de nuevo con él.
    /// Ningún golpe atrasado llega tan tarde: en un traspaso pasan como mucho unos segundos.
    /// </summary>
    public const int RestartGap = 1 << 16;

    /// <summary>Quienes pegan como mucho (4 jugadores, y alguno que volvió a conectarse con otro número).</summary>
    public const int MaxHitters = 8;

    /// <summary>Bytes de cada uno al escribirla: quién (2), el más alto (4) y la máscara (8).</summary>
    public const int LaneBytes = 14;

    private struct Lane {
        public ushort Origin;
        public uint Top;

        /// <summary>Bit i: se aplicó el número Top - i (el bit 0 es el propio Top).</summary>
        public ulong Mask;

        /// <summary>
        /// Cuándo se tocó por última vez (cuenta local): los números de PC distintos no se pueden comparar entre sí, así
        /// que para elegir cuál sobra se mira esto.
        /// </summary>
        public ulong Used;
    }

    private readonly Lane[] _lanes = new Lane[MaxHitters];
    private int _count;
    private ulong _clock;

    public int Count => _count;

    /// <summary>
    /// Apunta el golpe <paramref name="seq"/> de <paramref name="origin"/> y dice si es nuevo (hay que aplicarlo). El
    /// número 0 es «sin número» (un golpe de un mensaje que no lo lleva): siempre nuevo, como antes.
    /// </summary>
    public bool Mark(ushort origin, uint seq) {
        if (seq == 0) {
            return true;
        }

        var index = Find(origin);
        if (index < 0) {
            Add(origin, seq, 1UL);
            return true;
        }

        ref var lane = ref _lanes[index];
        lane.Used = ++_clock;
        var diff = OwnershipEpoch.Compare(seq, lane.Top);
        if (diff > 0) {
            lane.Mask = diff >= Span ? 1UL : (lane.Mask << diff) | 1UL;
            lane.Top = seq;
            return true;
        }

        var back = -(long) diff;
        if (back >= RestartGap) {
            // Otra cuenta para el mismo jugador: lo de antes ya no sirve para comparar
            lane.Top = seq;
            lane.Mask = 1UL;
            return true;
        }

        if (back >= Span) {
            // Demasiado viejo para saber si se aplicó: mejor perder un golpe que contarlo dos veces
            return false;
        }

        var bit = 1UL << (int) back;
        if ((lane.Mask & bit) != 0) {
            return false;
        }

        lane.Mask |= bit;
        return true;
    }

    /// <summary>Si el golpe ya está apuntado (sin apuntarlo). El 0 nunca lo está.</summary>
    public bool Contains(ushort origin, uint seq) {
        if (seq == 0) {
            return false;
        }

        var index = Find(origin);
        if (index < 0) {
            return false;
        }

        var lane = _lanes[index];
        var diff = OwnershipEpoch.Compare(seq, lane.Top);
        if (diff > 0) {
            return false;
        }

        var back = -(long) diff;
        if (back >= RestartGap) {
            return false;
        }

        return back >= Span || (lane.Mask & (1UL << (int) back)) != 0;
    }

    /// <summary>
    /// Da por aplicados todos los golpes de <paramref name="origin"/> hasta <paramref name="seq"/> incluido: los que la
    /// vida de aquí ya cuenta aunque nadie los haya aplicado como dueño (los de la Hornet de este PC a la marioneta).
    /// </summary>
    public void MarkThrough(ushort origin, uint seq) {
        if (seq == 0) {
            return;
        }

        var index = Find(origin);
        if (index < 0) {
            Add(origin, seq, ulong.MaxValue);
            return;
        }

        ref var lane = ref _lanes[index];
        lane.Used = ++_clock;
        var diff = OwnershipEpoch.Compare(seq, lane.Top);
        if (diff >= 0) {
            lane.Top = seq;
            lane.Mask = ulong.MaxValue;
            return;
        }

        var back = -(long) diff;
        if (back < Span) {
            // Del bit de seq hacia atrás, todos
            lane.Mask |= ulong.MaxValue << (int) back;
        }
    }

    /// <summary>Añade lo apuntado en <paramref name="other"/> (el del traspaso): queda apuntado lo de las dos.</summary>
    public void Merge(HitWindow other) {
        if (other == null || other == this) {
            return;
        }

        for (var i = 0; i < other._count; i++) {
            var theirs = other._lanes[i];
            var index = Find(theirs.Origin);
            if (index < 0) {
                Add(theirs.Origin, theirs.Top, theirs.Mask);
                continue;
            }

            ref var lane = ref _lanes[index];
            lane.Used = ++_clock;
            var diff = OwnershipEpoch.Compare(theirs.Top, lane.Top);
            var back = diff >= 0 ? (long) diff : -(long) diff;
            if (back >= RestartGap) {
                // Cuentas distintas: vale la más nueva de las dos
                if (diff > 0) {
                    lane.Top = theirs.Top;
                    lane.Mask = theirs.Mask;
                }

                continue;
            }

            if (diff > 0) {
                lane.Mask = (back >= Span ? 0UL : lane.Mask << (int) back) | theirs.Mask;
                lane.Top = theirs.Top;
            } else if (back < Span) {
                lane.Mask |= theirs.Mask << (int) back;
            }
        }
    }

    public void Clear() {
        _count = 0;
    }

    /// <summary>Escribe como mucho <paramref name="maxHitters"/> (los tocados más recientemente, que son los de ahora).</summary>
    public void Write(PacketWriter writer, int maxHitters = MaxHitters) {
        var count = Math.Max(0, Math.Min(_count, Math.Min(maxHitters, MaxHitters)));
        writer.WriteByte((byte) count);
        // Pocos (4 jugadores): se eligen los más altos sin ordenar la lista guardada
        var written = 0;
        var used = 0UL;
        while (written < count) {
            var best = -1;
            for (var i = 0; i < _count; i++) {
                if ((used & (1UL << i)) == 0 && (best < 0 || _lanes[i].Used > _lanes[best].Used)) {
                    best = i;
                }
            }

            used |= 1UL << best;
            writer.WriteUShort(_lanes[best].Origin);
            writer.WriteUInt(_lanes[best].Top);
            writer.WriteULong(_lanes[best].Mask);
            written++;
        }
    }

    /// <summary>Lee una ventana escrita con <see cref="Write"/>; false (y vacía) si no cabe o trae demasiados.</summary>
    public bool Read(PacketReader reader) {
        Clear();
        var count = reader.ReadByte();
        if (count > MaxHitters || reader.Remaining < count * LaneBytes) {
            return false;
        }

        for (var i = 0; i < count; i++) {
            var origin = reader.ReadUShort();
            var top = reader.ReadUInt();
            var mask = reader.ReadULong();
            if (Find(origin) < 0) {
                Add(origin, top, mask);
            }
        }

        // Llegan del más reciente al más viejo: que sigan en ese orden aquí
        for (var i = 0; i < _count; i++) {
            _lanes[i].Used = (ulong) (_count - i);
        }

        _clock = (ulong) _count;
        return true;
    }

    /// <summary>Copia exacta (la que se lee de un mensaje se reutiliza).</summary>
    public HitWindow Clone() {
        var copy = new HitWindow();
        copy.Merge(this);
        return copy;
    }

    private int Find(ushort origin) {
        for (var i = 0; i < _count; i++) {
            if (_lanes[i].Origin == origin) {
                return i;
            }
        }

        return -1;
    }

    private void Add(ushort origin, uint top, ulong mask) {
        var index = _count;
        if (_count == MaxHitters) {
            // Llena: se va el que lleva más tiempo sin pegar (casi siempre alguien que ya se fue)
            index = 0;
            for (var i = 1; i < _count; i++) {
                if (_lanes[i].Used < _lanes[index].Used) {
                    index = i;
                }
            }
        } else {
            _count++;
        }

        _lanes[index] = new Lane { Origin = origin, Top = top, Mask = mask, Used = ++_clock };
    }
}
