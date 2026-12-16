using System;
using System.Collections.Generic;
using SilksongCoop.Game.Players;
using SilksongCoop.Net;
using SilksongCoop.Session;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Formato de los mensajes de enemigos (sin Unity, se prueba fuera del juego). Todo lo que llega se valida: cuántos
/// enemigos, que las posiciones sean números razonables, el daño acotado y los textos cortos.
/// </summary>
internal static class EnemyFrame {
    /// <summary>Enemigos como mucho en un mensaje de estado (27 bytes cada uno, dentro de los 1.000 de un mensaje).</summary>
    public const int MaxStatesPerMessage = 32;

    /// <summary>Partes hijas de un enemigo cuyo encendido viaja con su estado (las primeras de su jerarquía).</summary>
    public const int MaxStateParts = 64;

    /// <summary>Entradas como mucho en un mensaje de dueños o de vidas (8 bytes cada una, dentro de los 1.000 de un mensaje).</summary>
    public const int MaxEntriesPerMessage = 100;

    /// <summary>FSM como mucho en un traspaso (cada una con dos nombres de hasta 32 letras).</summary>
    public const int MaxHandoverFsms = 10;

    /// <summary>Más allá, una posición no es de una sala del juego.</summary>
    public const float MaxCoordinate = 100000f;

    /// <summary>Daño como mucho de un golpe (el mayor del juego es de unos cientos).</summary>
    public const int MaxDamage = 10000;

    public const int MaxNameBytes = 96;

    // Bits de Extra en el estado de un enemigo
    public const byte ActiveBit = 1;
    public const byte RendererBit = 2;
    public const byte FlipXBit = 4;
    public const byte FlipYBit = 8;
    public const byte NegativeScaleYBit = 16;

    /// <summary>La caja de golpes del enemigo está encendida (el que revive espera escondido y sin ella).</summary>
    public const byte ColliderBit = 32;

    /// <summary>
    /// El juego lo da por muerto (<c>isDead</c>) aunque el mod no: los que su FSM marca muertos y esconde para reciclarlos
    /// (<c>SetIsDead</c>). En la marioneta igual, para que los golpes de aquí lo ignoren o le lleguen como en el dueño.
    /// </summary>
    public const byte IsDeadBit = 64;

    /// <summary>Se ve con hilo negro (acto 3): lo decide el dueño, que es quien lo sorteó (ver EnemySync.BlackThread).</summary>
    public const byte ThreadedBit = 128;

    /// <summary>Sin animación (el enemigo no tiene animador o no tiene clip).</summary>
    public const ushort NoClip = ushort.MaxValue;

    public struct Entry {
        public uint Id;
        public PlayerSnapshot State;

        /// <summary>Qué partes hijas están encendidas (bit i = parte i + 1 de su jerarquía).</summary>
        public ulong Parts;

        /// <summary>Si bloquea golpes y desde dónde (<see cref="Guard"/>).</summary>
        public byte Guard;

        /// <summary>
        /// Lleva color del sprite y Z: solo los enemigos a los que su FSM se los cambió alguna vez (las moscas del Maestro
        /// vuelven negras y desde el fondo y se funden a su color mientras bajan a su plano).
        /// </summary>
        public bool HasLook;

        public uint Color;
        public float Z;

        /// <summary>
        /// Lleva qué partículas suyas emiten (bit i = su sistema i en el orden de la jerarquía): solo los que tienen alguna. Su FSM las
        /// enciende y apaga con Play/Stop sin tocar el objeto, y en la marioneta, con la FSM apagada, se quedaban como
        /// estaban (el polvo del amago del Último Juez no paraba nunca).
        /// </summary>
        public bool HasEmitting;

        public ulong Emitting;

        /// <summary>Lleva el armazón del enemigo (ver <see cref="RigState"/>): solo los jefes que cuelgan de uno.</summary>
        public bool HasRig;

        public RigState Rig;

        /// <summary>Lleva sus objetos sueltos (ver <see cref="PropState"/>): solo los jefes que tienen alguno.</summary>
        public bool HasProps;

        public PropState[] Props;

        /// <summary>
        /// Lleva el daño de cada <c>DamageHero</c> suyo (en el orden de su jerarquía): su FSM lo cambia
        /// (<c>SetDamageHeroAmount</c>), como las calaveras de hueso, que escondidas no hacen daño y al salir sí. En la
        /// marioneta, con la FSM apagada, se quedaba en lo que tuviera y no hacía daño a quien la ve.
        /// </summary>
        public bool HasDamage;

        public byte[] Damage;

        /// <summary>
        /// Lleva la capa de física de su raíz: su FSM la cambia (<c>SetLayer</c>, más de 2000 veces en 236 salas). Lace 1
        /// duerme en la capa 2 y pasa a la de enemigos al empezar la pelea; las calaveras, al esconderse y salir. En la
        /// marioneta se quedaba en la de antes y ni la aguja le daba ni hacía daño al atravesarla.
        /// </summary>
        public bool HasLayer;

        public byte Layer;
    }

    /// <summary>Componentes <c>DamageHero</c> de un enemigo cuyo daño viaja, como mucho.</summary>
    public const int MaxDamagers = 16;

    /// <summary>Daño más alto que se acepta de un <c>DamageHero</c> (el juego usa 0, 1 y 2, y algo más en ataques fuertes).</summary>
    public const int MaxDamageAmount = 20;

    /// <summary>
    /// En el byte del daño de un <c>DamageHero</c>: el componente está apagado en el dueño (desde la 1.1.33404 lo apaga y
    /// enciende con retraso la acción <c>SetDamageHeroDelay</c> de sus FSM). El daño va en los 7 bits de abajo.
    /// </summary>
    public const byte DamageOffBit = 0x80;

    /// <summary>
    /// Objetos sueltos de un jefe que viajan como mucho. Eran 8 y Lace perdida maneja 13: los que quedaban fuera (sus
    /// látigos de tentáculo) no salían en los demás PC.
    /// </summary>
    public const int MaxProps = 16;

    /// <summary>
    /// Un objeto suelto de un jefe: lo maneja su FSM pero no cuelga de él (la aguja del Fantasma nace en él, su FSM la
    /// suelta al empezar y la lanza, la clava y la recoge). Dónde está, su giro en centésimas de grado, sus banderas
    /// (<see cref="PropActive"/>, <see cref="PropFlipped"/>, <see cref="PropFree"/>) y su clip tk2d (<see cref="NoClip"/>
    /// = ninguno).
    /// </summary>
    public struct PropState {
        public float X;
        public float Y;
        public ushort Rotation;
        public byte Flags;
        public ushort Clip;
    }

    /// <summary>Encendido.</summary>
    public const byte PropActive = 1;

    /// <summary>Con la escala X negativa (mira al otro lado).</summary>
    public const byte PropFlipped = 2;

    /// <summary>Suelto del jefe (sin colgar de él): en la marioneta se suelta igual.</summary>
    public const byte PropFree = 4;

    /// <summary>Piezas animadas del armazón que viajan como mucho.</summary>
    public const int MaxRigPieces = 16;

    /// <summary>
    /// El armazón de un jefe cuya vida está en una pieza de un cuerpo con su propio Animator y su FSM (la cabeza del Cuarto
    /// Coro cuelga de <c>song_golem</c>): dónde está, en qué estado de su Animator (capa 0, con el tiempo en 1/255) y qué
    /// clip tk2d lleva cada pieza (en el orden de su jerarquía; <see cref="NoClip"/> = ninguno).
    /// </summary>
    public struct RigState {
        public float X;
        public float Y;

        /// <summary>Escala del armazón: el Cuarto Coro se voltea entero (SetScale x=±1) antes de cada barrido y golpe.</summary>
        public float ScaleX;
        public float ScaleY;
        public int Hash;
        public byte Time;

        /// <summary>
        /// Fundido del Animator hacia <see cref="Hash"/>: cuánto lleva (en 1/255) y cuánto dura (en milésimas del estado
        /// del que sale; 0 = sin fundido). El dueño manda el estado siguiente en cuanto empieza el fundido; sin esto, la
        /// marioneta saltaba a él de golpe y las manos del Cuarto Coro cruzaban la sala unos 300 ms antes que en el dueño.
        /// </summary>
        public byte Fade;
        public ushort FadeLength;
        public byte Count;
        public ushort[] Clips;
    }

    /// <summary>
    /// Guardia de un enemigo: bit 0, invencible (bloquea golpes); bit 1, tiene agarrada a la Hornet de su dueño (no
    /// cambia de dueño hasta soltarla); bit 2, jefe a mitad de un ataque (cambia de dueño solo en calma); bits 4 a 7,
    /// desde qué dirección bloquea (<c>HealthManager.InvincibleFromDirection</c>, 0 = desde todas). La pone la FSM del
    /// dueño; la marioneta la copia para que un golpe bloqueado no le quite vida antes de que el dueño lo rechace.
    /// </summary>
    public static byte Guard(bool invincible, int fromDirection, bool holding = false, bool busy = false) =>
        (byte) ((invincible ? 1 : 0) | (holding ? 2 : 0) | (busy ? 4 : 0) | ((fromDirection & 0x0F) << 4));

    public static bool GuardInvincible(byte guard) => (guard & 1) != 0;

    public static bool GuardHolding(byte guard) => (guard & 2) != 0;

    public static bool GuardBusy(byte guard) => (guard & 4) != 0;

    public static int GuardDirection(byte guard) => guard >> 4;

    // =====================================================================================================
    // Estado continuo: sceneHash, tick, n × (id, x, y, flags, guardia, extra, clip, fotograma, rotación, partes)
    // =====================================================================================================

    public static void WriteStatesHeader(PacketWriter writer, ushort sceneHash, uint tick, int count) {
        writer.WriteUShort(sceneHash);
        writer.WriteUInt(tick);
        writer.WriteByte((byte) count);
    }

    /// <summary>Bit del byte de orientación: detrás del estado van el color del sprite y la Z (ver <see cref="Entry.HasLook"/>).</summary>
    private const byte LookBit = 2;

    /// <summary>Bit del byte de orientación: detrás va la máscara de partículas que emiten (ver <see cref="Entry.HasEmitting"/>).</summary>
    private const byte EmitBit = 4;

    /// <summary>Bit del byte de orientación: detrás va el armazón (lo escribe <see cref="WriteRig"/> justo después).</summary>
    private const byte RigBit = 8;

    /// <summary>Bit del byte de orientación: detrás del armazón van los objetos sueltos (<see cref="WriteProps"/>).</summary>
    private const byte PropBit = 16;

    /// <summary>Se ve en el PC que lo mueve: encendido en la jerarquía (<see cref="ActiveBit"/> es solo el suyo propio).</summary>
    private const byte ShownBit = 32;

    /// <summary>Bit del byte de orientación: detrás de las partículas va el daño de cada <c>DamageHero</c> (<see cref="Entry.HasDamage"/>).</summary>
    private const byte DamageBit = 64;

    /// <summary>Bit del byte de orientación: detrás del daño va la capa de física (<see cref="Entry.HasLayer"/>).</summary>
    private const byte LayerBit = 128;

    /// <summary>Capa más alta de Unity.</summary>
    private const int MaxLayer = 31;

    /// <summary>Z más lejos de la que se acepta (las salas usan unas decenas).</summary>
    public const float MaxZ = 1000f;

    /// <param name="color">Color del sprite en RGBA, un byte cada uno (R en el más alto).</param>
    public static void WriteState(PacketWriter writer, uint id, in PlayerSnapshot state, ulong parts, byte guard = 0,
        bool hasLook = false, uint color = 0, float z = 0f, bool hasEmitting = false, ulong emitting = 0, bool hasRig = false,
        bool hasProps = false, byte[] damage = null, int layer = -1) {
        var damageCount = Math.Min(MaxDamagers, damage?.Length ?? 0);
        var hasLayer = layer >= 0 && layer <= MaxLayer;
        writer.WriteUInt(id);
        writer.WriteFloat(state.X);
        writer.WriteFloat(state.Y);
        writer.WriteByte((byte) ((state.FacingRight ? 1 : 0) | (hasLook ? LookBit : 0) | (hasEmitting ? EmitBit : 0) | (hasRig ? RigBit : 0) |
                                (hasProps ? PropBit : 0) | (state.Visible ? ShownBit : 0) | (damageCount > 0 ? DamageBit : 0) |
                                (hasLayer ? LayerBit : 0)));
        writer.WriteByte(guard);
        writer.WriteByte(state.Extra);
        writer.WriteUShort(state.SpriteId);
        writer.WriteByte((byte) state.Collection);
        writer.WriteUShort(state.Rotation);
        writer.WriteULong(parts);
        if (hasLook) {
            writer.WriteUInt(color);
            writer.WriteFloat(z);
        }

        if (hasEmitting) {
            writer.WriteULong(emitting);
        }

        if (damageCount > 0) {
            writer.WriteByte((byte) damageCount);
            for (var i = 0; i < damageCount; i++) {
                writer.WriteByte(damage[i]);
            }
        }

        if (hasLayer) {
            writer.WriteByte((byte) layer);
        }
    }

    /// <summary>
    /// Bytes que ocupa un estado con lo que lleva detrás (<see cref="WriteState"/>, <see cref="WriteRig"/> y
    /// <see cref="WriteProps"/>): los mensajes se llenan por tamaño, no solo por número.
    /// </summary>
    public static int StateSize(bool hasLook, bool hasEmitting, bool hasRig, in RigState rig, bool hasProps,
        PropState[] props, int damagers = 0, bool hasLayer = false) {
        var size = 4 + 4 + 4 + 1 + 1 + 1 + 2 + 1 + 2 + 8;
        if (hasLook) {
            size += 4 + 4;
        }

        if (hasEmitting) {
            size += 8;
        }

        var damageCount = Math.Min(MaxDamagers, damagers);
        if (damageCount > 0) {
            size += 1 + damageCount;
        }

        if (hasLayer) {
            size += 1;
        }

        if (hasRig) {
            size += 4 + 4 + 4 + 4 + 4 + 1 + 1 + 2 + 1 + 2 * Math.Min((int) rig.Count, Math.Min(MaxRigPieces, rig.Clips?.Length ?? 0));
        }

        if (hasProps) {
            size += 1 + (4 + 4 + 2 + 1 + 2) * Math.Min(MaxProps, props?.Length ?? 0);
        }

        return size;
    }

    /// <summary>El armazón, justo detrás de un <see cref="WriteState"/> con <c>hasRig</c>.</summary>
    public static void WriteRig(PacketWriter writer, in RigState rig) {
        writer.WriteFloat(rig.X);
        writer.WriteFloat(rig.Y);
        writer.WriteFloat(rig.ScaleX);
        writer.WriteFloat(rig.ScaleY);
        writer.WriteInt(rig.Hash);
        writer.WriteByte(rig.Time);
        writer.WriteByte(rig.Fade);
        writer.WriteUShort(rig.FadeLength);
        var count = Math.Min((int) rig.Count, Math.Min(MaxRigPieces, rig.Clips?.Length ?? 0));
        writer.WriteByte((byte) count);
        for (var i = 0; i < count; i++) {
            writer.WriteUShort(rig.Clips[i]);
        }
    }

    /// <summary>Los objetos sueltos, detrás del armazón (si lo hay) de un <see cref="WriteState"/> con <c>hasProps</c>.</summary>
    public static void WriteProps(PacketWriter writer, PropState[] props) {
        var count = Math.Min(MaxProps, props?.Length ?? 0);
        writer.WriteByte((byte) count);
        for (var i = 0; i < count; i++) {
            writer.WriteFloat(props[i].X);
            writer.WriteFloat(props[i].Y);
            writer.WriteUShort(props[i].Rotation);
            writer.WriteByte(props[i].Flags);
            writer.WriteUShort(props[i].Clip);
        }
    }

    /// <summary>Lee un mensaje de estados en <paramref name="into"/>.</summary>
    /// <returns>false si viene mal formado (se descarta entero).</returns>
    public static bool ReadStates(PacketReader reader, out ushort sceneHash, List<Entry> into) {
        into.Clear();
        sceneHash = reader.ReadUShort();
        var tick = reader.ReadUInt();
        var count = reader.ReadByte();
        if (count > MaxStatesPerMessage) {
            return false;
        }

        for (var i = 0; i < count; i++) {
            var entry = new Entry { Id = reader.ReadUInt() };
            ref var state = ref entry.State;
            state.Tick = tick;
            state.SceneHash = sceneHash;
            state.X = reader.ReadFloat();
            state.Y = reader.ReadFloat();
            var facing = reader.ReadByte();
            state.FacingRight = (facing & 1) != 0;
            entry.HasLook = (facing & LookBit) != 0;
            entry.HasEmitting = (facing & EmitBit) != 0;
            entry.HasRig = (facing & RigBit) != 0;
            entry.HasProps = (facing & PropBit) != 0;
            entry.Guard = reader.ReadByte();
            state.Visible = (facing & ShownBit) != 0;
            state.Extra = reader.ReadByte();
            state.SpriteId = reader.ReadUShort();
            state.Collection = reader.ReadByte();
            state.Rotation = reader.ReadUShort();
            entry.Parts = reader.ReadULong();
            if (entry.HasLook) {
                entry.Color = reader.ReadUInt();
                entry.Z = reader.ReadFloat();
            }

            if (entry.HasEmitting) {
                entry.Emitting = reader.ReadULong();
            }

            entry.HasDamage = (facing & DamageBit) != 0;
            if (entry.HasDamage) {
                var damagers = reader.ReadByte();
                if (damagers == 0 || damagers > MaxDamagers) {
                    return false;
                }

                entry.Damage = new byte[damagers];
                for (var d = 0; d < damagers; d++) {
                    entry.Damage[d] = reader.ReadByte();
                    if ((entry.Damage[d] & ~DamageOffBit) > MaxDamageAmount) {
                        return false;
                    }
                }
            }

            entry.HasLayer = (facing & LayerBit) != 0;
            if (entry.HasLayer) {
                entry.Layer = reader.ReadByte();
                if (entry.Layer > MaxLayer) {
                    return false;
                }
            }

            if (entry.HasRig) {
                ref var rig = ref entry.Rig;
                rig.X = reader.ReadFloat();
                rig.Y = reader.ReadFloat();
                rig.ScaleX = reader.ReadFloat();
                rig.ScaleY = reader.ReadFloat();
                rig.Hash = reader.ReadInt();
                rig.Time = reader.ReadByte();
                rig.Fade = reader.ReadByte();
                rig.FadeLength = reader.ReadUShort();
                rig.Count = reader.ReadByte();
                if (rig.Count > MaxRigPieces || !Finite(rig.X) || !Finite(rig.Y) || !Finite(rig.ScaleX) || !Finite(rig.ScaleY) ||
                    Math.Abs(rig.ScaleX) > 100f || Math.Abs(rig.ScaleY) > 100f) {
                    return false;
                }

                rig.Clips = new ushort[rig.Count];
                for (var c = 0; c < rig.Count; c++) {
                    rig.Clips[c] = reader.ReadUShort();
                }
            }

            if (entry.HasProps) {
                var props = reader.ReadByte();
                if (props > MaxProps) {
                    return false;
                }

                entry.Props = new PropState[props];
                for (var p = 0; p < props; p++) {
                    ref var prop = ref entry.Props[p];
                    prop.X = reader.ReadFloat();
                    prop.Y = reader.ReadFloat();
                    prop.Rotation = reader.ReadUShort();
                    prop.Flags = reader.ReadByte();
                    prop.Clip = reader.ReadUShort();
                    if (!Finite(prop.X) || !Finite(prop.Y) || prop.Rotation >= 36000 ||
                        (prop.Flags & ~(PropActive | PropFlipped | PropFree)) != 0) {
                        return false;
                    }
                }
            }

            if (!Finite(state.X) || !Finite(state.Y) || state.Rotation >= 36000 || GuardDirection(entry.Guard) > 13 ||
                (entry.Guard & 0x08) != 0 || (facing & ~(1 | LookBit | EmitBit | RigBit | PropBit | ShownBit | DamageBit | LayerBit)) != 0 ||
                entry.HasLook && (!Finite(entry.Z) || Math.Abs(entry.Z) > MaxZ)) {
                return false;
            }

            into.Add(entry);
        }

        return true;
    }

    // =====================================================================================================
    // Dueños: sceneHash, n × (id, jugador, número de asignación)
    // =====================================================================================================

    /// <summary>Bytes de cada entrada del reparto: id (4), jugador (2) y número de asignación (4).</summary>
    public const int ControlEntryBytes = 10;

    public static void WriteControlHeader(PacketWriter writer, ushort sceneHash, int count) {
        writer.WriteUShort(sceneHash);
        writer.WriteByte((byte) count);
    }

    public static void WriteControl(PacketWriter writer, uint id, ushort controller, uint epoch) {
        writer.WriteUInt(id);
        writer.WriteUShort(controller);
        writer.WriteUInt(epoch);
    }

    public static bool ReadControl(PacketReader reader, out ushort sceneHash, List<(uint Id, ushort Controller, uint Epoch)> into) {
        into.Clear();
        sceneHash = reader.ReadUShort();
        var count = reader.ReadByte();
        if (count > MaxEntriesPerMessage || reader.Remaining < count * ControlEntryBytes) {
            return false;
        }

        for (var i = 0; i < count; i++) {
            into.Add((reader.ReadUInt(), reader.ReadUShort(), reader.ReadUInt()));
        }

        return true;
    }

    // =====================================================================================================
    // Golpe a una marioneta, para su dueño
    // =====================================================================================================

    /// <summary>Qué le pasó a la marioneta en el PC de quien manda el golpe.</summary>
    public enum HitKind : byte {
        /// <summary>Golpe normal: el dueño lo aplica con <c>HealthManager.Hit</c>.</summary>
        Hit = 0,

        /// <summary>
        /// Daño sin golpe (veneno, descargas, golpes retardados de herramientas): el dueño lo resta con
        /// <c>ApplyExtraDamage</c>, sin bloqueo ni invencibilidad, igual que en el juego.
        /// </summary>
        Extra = 1,

        /// <summary>Hornet chocó su aguja con un ataque del enemigo: el dueño manda «PARRIED» a esa parte.</summary>
        Parried = 2,

        /// <summary>
        /// Al revés: el dueño avisa a la sala de un golpe que hizo daño, para que las marionetas muestren sus efectos
        /// (engranajes, sangre, destello, sonido) sin tocar la vida. <see cref="Hit.Controller"/> es quien pegó, que ya
        /// los vio en su PC (0 si fue un peligro de la sala).
        /// </summary>
        Effect = 3
    }

    public sealed class Hit {
        public ushort SceneHash;
        public uint Id;

        /// <summary>A quién va (el PC que mueve al enemigo); los demás lo ignoran.</summary>
        public ushort Controller;

        /// <summary>Vida que quitó en la marioneta (ya con la aguja, las herramientas y el crítico de quien pega).</summary>
        public int Damage;

        public byte AttackType;
        public byte NailElement;
        /// <summary>Tipos especiales del golpe (banderas: Piercer, RapidStorm...). Algunos pasan de 255: va entero.</summary>
        public int SpecialType;
        public float Direction;
        public float Magnitude;
        public float StunDamage;
        public bool IgnoreInvulnerable;

        /// <summary>El golpe atraviesa el bloqueo por dirección del enemigo (<c>HitInstance.IgnoreBlock</c>, 1.1.33339).</summary>
        public bool IgnoreBlock;

        public bool NonLethal;

        /// <summary>En la marioneta el golpe no hizo daño (lo paró su invencibilidad); el dueño decide igual.</summary>
        public bool Blocked;

        public HitKind Kind;

        /// <summary>En una parada: la parte del enemigo con la que chocó (0 = el enemigo, i = su parte i).</summary>
        public byte Part;

        /// <summary>
        /// Quién pegó de verdad (0 = no se sabe: se toma el remitente). Un reenvío lo conserva: antes el golpe reenviado
        /// contaba como del dueño anterior (para el reparto y para dónde está «quien pega»).
        /// </summary>
        public ushort Origin;

        /// <summary>
        /// Número del golpe en el PC de <see cref="Origin"/> (0 = sin número: no se comprueba si se repite). Con él, el dueño
        /// no aplica dos veces el mismo golpe cuando le llega por dos caminos en un traspaso (ver <c>HitWindow</c>).
        /// </summary>
        public uint Seq;

        /// <summary>Bytes de <see cref="Origin"/> y <see cref="Seq"/>, al final del mensaje.</summary>
        public const int IdentityBytes = 6;

        private const byte IgnoreInvulnerableBit = 1;
        private const byte NonLethalBit = 2;
        private const byte BlockedBit = 4;
        private const byte IgnoreBlockBit = 8;

        public void Write(PacketWriter writer) {
            writer.WriteUShort(SceneHash);
            writer.WriteUInt(Id);
            writer.WriteUShort(Controller);
            writer.WriteInt(Damage);
            writer.WriteByte(AttackType);
            writer.WriteByte(NailElement);
            writer.WriteInt(SpecialType);
            writer.WriteFloat(Direction);
            writer.WriteFloat(Magnitude);
            writer.WriteFloat(StunDamage);
            writer.WriteByte((byte) ((IgnoreInvulnerable ? IgnoreInvulnerableBit : 0) | (NonLethal ? NonLethalBit : 0) |
                                     (Blocked ? BlockedBit : 0) | (IgnoreBlock ? IgnoreBlockBit : 0)));
            writer.WriteByte((byte) Kind);
            writer.WriteByte(Part);
            // Al final: un mensaje sin ellos (más corto) se lee igual, como golpe sin número
            writer.WriteUShort(Origin);
            writer.WriteUInt(Seq);
        }

        /// <returns>false si los valores no son de un golpe del juego.</returns>
        public bool Read(PacketReader reader) {
            SceneHash = reader.ReadUShort();
            Id = reader.ReadUInt();
            Controller = reader.ReadUShort();
            Damage = reader.ReadInt();
            AttackType = reader.ReadByte();
            NailElement = reader.ReadByte();
            SpecialType = reader.ReadInt();
            Direction = reader.ReadFloat();
            Magnitude = reader.ReadFloat();
            StunDamage = reader.ReadFloat();
            var flags = reader.ReadByte();
            IgnoreInvulnerable = (flags & IgnoreInvulnerableBit) != 0;
            NonLethal = (flags & NonLethalBit) != 0;
            Blocked = (flags & BlockedBit) != 0;
            IgnoreBlock = (flags & IgnoreBlockBit) != 0;
            Kind = (HitKind) reader.ReadByte();
            Part = reader.ReadByte();
            if (reader.Remaining >= IdentityBytes) {
                Origin = reader.ReadUShort();
                Seq = reader.ReadUInt();
            } else {
                Origin = 0;
                Seq = 0;
            }

            return (Kind is HitKind.Hit or HitKind.Extra or HitKind.Parried or HitKind.Effect) && Damage >= 0 && Damage <= MaxDamage &&
                   Finite(Direction) && Math.Abs(Direction) <= 3600f &&
                   Finite(Magnitude) && Magnitude >= 0f && Magnitude <= 100f && Finite(StunDamage) &&
                   StunDamage >= 0f && StunDamage <= MaxDamage;
        }
    }

    // =====================================================================================================
    // Vida y muerte: sceneHash, tipo, n × (id, vida) y, en una muerte, dirección y tipo de ataque
    // =====================================================================================================

    public enum HealthKind : byte {
        /// <summary>Vida actual (cambió o foto periódica).</summary>
        Update = 0,

        /// <summary>Murió ahora en el PC que lo mueve: cada copia corre su propia muerte (cadáver y botín).</summary>
        Died = 1,

        /// <summary>Ya estaba muerto cuando entró este jugador: se esconde sin botín.</summary>
        AlreadyDead = 2,

        /// <summary>
        /// Volvió a la vida en el PC donde corre su FSM (los que reviven solos o los hijos que su creador recicla): en
        /// las copias deja de estar muerto, con esta vida.
        /// </summary>
        Revived = 3
    }

    public struct Health {
        public uint Id;
        public int Hp;

        /// <summary>Solo en <see cref="HealthKind.Died"/>: dirección del golpe final (NaN si no la hay).</summary>
        public float Direction;

        public byte AttackType;

        /// <summary>
        /// Solo en <see cref="HealthKind.Died"/>: número de la asignación en la que lo movía quien lo mató, si lo sabía (ver
        /// <c>OwnershipEpoch</c>). Si lo mata justo antes de enterarse de que ya no es suyo, el nuevo dueño ya no lo tiene
        /// por quien lo mueve y descartaba la muerte; con el número sabe que es la del dueño anterior y la acepta.
        /// </summary>
        public bool EpochKnown;

        public uint Epoch;
    }

    /// <summary>Bytes de la asignación de cada muerte, al final del mensaje (después de todas las entradas).</summary>
    public const int HealthEpochBytes = 5;

    public static void WriteHealthHeader(PacketWriter writer, ushort sceneHash, HealthKind kind, int count) {
        writer.WriteUShort(sceneHash);
        writer.WriteByte((byte) kind);
        writer.WriteByte((byte) count);
    }

    public static void WriteHealth(PacketWriter writer, HealthKind kind, in Health health) {
        writer.WriteUInt(health.Id);
        writer.WriteInt(health.Hp);
        if (kind == HealthKind.Died) {
            writer.WriteFloat(health.Direction);
            writer.WriteByte(health.AttackType);
        }
    }

    /// <summary>
    /// En una muerte, después de escribir todas las entradas: la asignación de cada una, en el mismo orden. Va al final
    /// para que un mensaje sin ella (más corto) se lea igual, como muerte sin número.
    /// </summary>
    public static void WriteHealthEpoch(PacketWriter writer, in Health health) {
        writer.WriteBool(health.EpochKnown);
        writer.WriteUInt(health.Epoch);
    }

    public static bool ReadHealth(PacketReader reader, out ushort sceneHash, out HealthKind kind, List<Health> into) {
        into.Clear();
        sceneHash = reader.ReadUShort();
        kind = (HealthKind) reader.ReadByte();
        var count = reader.ReadByte();
        if (kind > HealthKind.Revived || count > MaxEntriesPerMessage) {
            return false;
        }

        for (var i = 0; i < count; i++) {
            var health = new Health { Id = reader.ReadUInt(), Hp = reader.ReadInt(), Direction = float.NaN };
            if (kind == HealthKind.Died) {
                health.Direction = reader.ReadFloat();
                health.AttackType = reader.ReadByte();
                if (!float.IsNaN(health.Direction) && (!Finite(health.Direction) || Math.Abs(health.Direction) > 3600f)) {
                    return false;
                }
            }

            if (health.Hp < -100000 || health.Hp > 100000000) {
                return false;
            }

            into.Add(health);
        }

        if (kind == HealthKind.Died && count > 0 && reader.Remaining >= count * HealthEpochBytes) {
            for (var i = 0; i < count; i++) {
                var health = into[i];
                health.EpochKnown = reader.ReadBool();
                health.Epoch = reader.ReadUInt();
                into[i] = health;
            }
        }

        return true;
    }

    // =====================================================================================================
    // Traspaso: el que lo movía cuenta en qué estado estaba cada FSM, para seguir desde ahí
    // =====================================================================================================

    public sealed class Handover {
        public ushort SceneHash;
        public uint Id;

        /// <summary>A quién va (el nuevo dueño).</summary>
        public ushort To;

        /// <summary>
        /// Número de la asignación en la que el remitente movía el enemigo, si lo sabía (ver <c>OwnershipEpoch</c>): quien
        /// lo recibe solo lo usa si es el de la asignación anterior a la suya.
        /// </summary>
        public bool EpochKnown;

        public uint Epoch;

        public float VelocityX;
        public float VelocityY;

        /// <summary>(nombre de la FSM, estado activo).</summary>
        public readonly List<KeyValuePair<string, string>> States = new();

        /// <summary>
        /// El tipo de cuerpo que tenía en el PC que lo movía (<c>RigidbodyType2D</c>; 255 = no se sabe, de un mensaje de
        /// antes). Lo que se guardó al hacerlo marioneta puede ser viejo: el del escudo de Dock_08 se guardó dormido en su
        /// arena (Kinematic), el juego lo despertó solo en el PC del dueño, y al pasar a otro PC saltaba sin gravedad ni
        /// choques hasta perderse.
        /// </summary>
        public byte BodyType = 255;

        /// <summary>La gravedad del cuerpo en el PC que lo movía (las FSM la cambian: voladores, saltos); NaN = no se sabe.</summary>
        public float GravityScale = float.NaN;

        /// <summary>
        /// Qué IA en C# de la raíz (Walker, Crawler…) y qué FSM estaban encendidas en el PC que lo movía, por su orden; con
        /// cuántas había (255 = no se sabe). Lo que el juego enciende o apaga después de hacerse marioneta no se veía aquí.
        /// </summary>
        public byte RootCount = 255;

        public ulong RootMask;
        public byte FsmCount = 255;
        public ulong FsmMask;

        /// <summary>
        /// Dónde estaba en el PC que lo movía (NaN = no se sabe). La marioneta va un poco por detrás (interpolación): sin
        /// esto, al tomarlo daba un salto atrás.
        /// </summary>
        public float PositionX = float.NaN;

        public float PositionY = float.NaN;

        /// <summary>
        /// Lo que las FSM cambian del cuerpo y que la marioneta no ve (con la FSM apagada): restricciones
        /// (<c>RigidbodyConstraints2D</c>), si la física lo mueve (<c>simulated</c>: 0/1, 255 = no se sabe) y su capa (255 =
        /// no se sabe). Un enemigo enterrado o atravesable que pasaba a otro PC se quedaba como al registrarlo.
        /// </summary>
        public byte Constraints = 255;

        public byte Simulated = 255;
        public byte Layer = 255;

        /// <summary>Vida que no se sabe (traspaso de un mensaje de antes, o de un PC que no lo movía).</summary>
        public const int UnknownHp = int.MinValue;

        /// <summary>Cuántos jugadores de la ventana de golpes caben en el traspaso (hasta 4 en la partida).</summary>
        public const int MaxHitters = 4;

        /// <summary>
        /// La vida que tenía en el PC que lo movía al soltarlo. Antes el nuevo dueño partía de la última que le llegó (cada
        /// poco) y el daño del último momento se perdía. Va con <see cref="Hits"/>: esta vida ya cuenta esos golpes.
        /// </summary>
        public int Hp = UnknownHp;

        /// <summary>
        /// Ya estaba muerto en el PC que lo movía cuando le llegó el reparto (lo mató justo antes): el nuevo dueño no lo
        /// toma y lo da por muerto, en vez de seguir moviéndolo vivo tras esperar un traspaso que no llegaba.
        /// </summary>
        public bool Dead;

        /// <summary>Golpes de otros PC que ya cuenta <see cref="Hp"/>: el nuevo dueño no los aplica otra vez.</summary>
        public readonly HitWindow Hits = new();

        /// <summary>Si trae la vida (y con ella la ventana de golpes).</summary>
        public bool HasHp => Hp != UnknownHp;

        /// <summary>Una copia para guardarla (el que se lee se reutiliza en cada mensaje).</summary>
        public Handover Clone() {
            var copy = new Handover {
                SceneHash = SceneHash, Id = Id, To = To, EpochKnown = EpochKnown, Epoch = Epoch, VelocityX = VelocityX,
                VelocityY = VelocityY, BodyType = BodyType, GravityScale = GravityScale, RootCount = RootCount,
                RootMask = RootMask, FsmCount = FsmCount, FsmMask = FsmMask, PositionX = PositionX, PositionY = PositionY,
                Constraints = Constraints, Simulated = Simulated, Layer = Layer, Hp = Hp, Dead = Dead
            };
            copy.States.AddRange(States);
            copy.Hits.Merge(Hits);
            return copy;
        }

        public void Write(PacketWriter writer) {
            writer.WriteUShort(SceneHash);
            writer.WriteUInt(Id);
            writer.WriteUShort(To);
            writer.WriteBool(EpochKnown);
            writer.WriteUInt(Epoch);
            writer.WriteFloat(VelocityX);
            writer.WriteFloat(VelocityY);
            var count = Math.Min(States.Count, MaxHandoverFsms);
            writer.WriteByte((byte) count);
            for (var i = 0; i < count; i++) {
                writer.WriteString(ClipName(States[i].Key));
                writer.WriteString(ClipName(States[i].Value));
            }

            writer.WriteByte(BodyType);
            writer.WriteFloat(GravityScale);
            writer.WriteByte(RootCount);
            writer.WriteULong(RootMask);
            writer.WriteByte(FsmCount);
            writer.WriteULong(FsmMask);
            writer.WriteFloat(PositionX);
            writer.WriteFloat(PositionY);
            writer.WriteByte(Constraints);
            writer.WriteByte(Simulated);
            writer.WriteByte(Layer);
            // Al final: vida, muerte y golpes ya contados. Con muchas FSM de nombre largo el mensaje va justo: van los
            // jugadores de la ventana que quepan (los que pegaron hace menos), y si ni la vida cabe, se lee como de antes
            if (writer.Remaining >= 6) {
                writer.WriteInt(Hp);
                writer.WriteByte((byte) (Dead ? 1 : 0));
                Hits.Write(writer, Math.Min(MaxHitters, (writer.Remaining - 1) / HitWindow.LaneBytes));
            }
        }

        public bool Read(PacketReader reader) {
            States.Clear();
            SceneHash = reader.ReadUShort();
            Id = reader.ReadUInt();
            To = reader.ReadUShort();
            EpochKnown = reader.ReadBool();
            Epoch = reader.ReadUInt();
            VelocityX = reader.ReadFloat();
            VelocityY = reader.ReadFloat();
            var count = reader.ReadByte();
            if (count > MaxHandoverFsms || !Finite(VelocityX) || !Finite(VelocityY) ||
                Math.Abs(VelocityX) > 1000f || Math.Abs(VelocityY) > 1000f) {
                return false;
            }

            for (var i = 0; i < count; i++) {
                var fsm = reader.ReadString(MaxNameBytes);
                var state = reader.ReadString(MaxNameBytes);
                States.Add(new KeyValuePair<string, string>(fsm, state));
            }

            BodyType = reader.Remaining > 0 ? reader.ReadByte() : (byte) 255;
            if (BodyType > 2 && BodyType != 255) {
                BodyType = 255;
            }

            GravityScale = reader.Remaining >= 4 ? reader.ReadFloat() : float.NaN;
            if (float.IsInfinity(GravityScale) || Math.Abs(GravityScale) > 100f) {
                GravityScale = float.NaN;
            }

            if (reader.Remaining >= 18) {
                RootCount = reader.ReadByte();
                RootMask = reader.ReadULong();
                FsmCount = reader.ReadByte();
                FsmMask = reader.ReadULong();
            } else {
                RootCount = FsmCount = 255;
                RootMask = FsmMask = 0;
            }

            if (reader.Remaining >= 8) {
                PositionX = reader.ReadFloat();
                PositionY = reader.ReadFloat();
                if (!Finite(PositionX) || !Finite(PositionY) || Math.Abs(PositionX) > 100000f || Math.Abs(PositionY) > 100000f) {
                    PositionX = PositionY = float.NaN;
                }
            } else {
                PositionX = PositionY = float.NaN;
            }

            if (reader.Remaining >= 3) {
                Constraints = reader.ReadByte();
                Simulated = reader.ReadByte();
                Layer = reader.ReadByte();
                if (Simulated > 1) {
                    Simulated = 255;
                }

                if (Layer > 31) {
                    Layer = 255;
                }
            } else {
                Constraints = Simulated = Layer = 255;
            }

            Hits.Clear();
            if (reader.Remaining >= 5) {
                Hp = reader.ReadInt();
                Dead = reader.ReadByte() == 1;
                if (Hp != UnknownHp && (Hp < -100000 || Hp > 100000000)) {
                    Hp = UnknownHp;
                }

                // Una ventana que no se puede leer no invalida el traspaso, pero sin ella la vida no vale: no se sabría qué
                // golpes ya cuenta
                if (reader.Remaining < 1 || !Hits.Read(reader)) {
                    Hits.Clear();
                    Hp = UnknownHp;
                }
            } else {
                Hp = UnknownHp;
                Dead = false;
            }

            return true;
        }

        /// <summary>
        /// Nombre para un mensaje con muchos (el traspaso lleva hasta <see cref="MaxHandoverFsms"/> pares): 32 letras,
        /// que en el peor caso de UTF-8 son <see cref="MaxNameBytes"/> bytes, para no pasar del tamaño de un mensaje.
        /// </summary>
        internal static string ClipName(string text) {
            if (text == null) {
                return string.Empty;
            }

            // Por bytes en UTF-8: nombres de estado del juego, casi siempre ASCII
            return text.Length > MaxNameBytes / 3 ? text.Substring(0, MaxNameBytes / 3) : text;
        }

        /// <summary>
        /// Nombre para un evento de sala (lleva solo tres): entero hasta <see cref="MaxNameBytes"/> bytes en UTF-8. Con el
        /// corte de 32 letras, una marca larga («BlueAssistantEnemyEncountered») llegaba mutilada.
        /// </summary>
        internal static string ClipEventName(string text) {
            if (text == null) {
                return string.Empty;
            }

            if (System.Text.Encoding.UTF8.GetByteCount(text) <= MaxNameBytes) {
                return text;
            }

            var length = Math.Min(text.Length, MaxNameBytes);
            while (length > 0 && System.Text.Encoding.UTF8.GetByteCount(text.Substring(0, length)) > MaxNameBytes) {
                length--;
            }

            // Sin partir un par sustituto por la mitad
            if (length > 0 && char.IsHighSurrogate(text[length - 1])) {
                length--;
            }

            return text.Substring(0, length);
        }
    }

    // =====================================================================================================
    // Eventos de sala: lo que una FSM de jefe o de control de la sala recibió en un PC, para repetirlo en los demás
    // =====================================================================================================

    /// <summary>A quién va el evento de sala.</summary>
    public enum RoomEventKind : byte {
        /// <summary>A una FSM de la sala (por su ruta y su nombre), si está en el mismo estado.</summary>
        Fsm = 0,

        /// <summary>A un registro de eventos del juego (<c>EventRegister.SendEvent</c>).</summary>
        Register = 1,

        /// <summary>
        /// Una acción de la FSM de un jefe que se ve u oye en toda la sala (título, rugido, música): se hace también con
        /// su marioneta. <see cref="RoomEvent.FsmId"/> es el enemigo y <see cref="RoomEvent.Event"/>, el nombre de su FSM.
        /// </summary>
        Action = 2,

        /// <summary>Como <see cref="Action"/>, al salir de su estado (el rugido se apaga ahí).</summary>
        ActionExit = 3,

        /// <summary>
        /// Una FSM de la sala de un PC le mandó un evento a un enemigo que allí es marioneta (aceptar el reto de un
        /// jefe): lo hace el PC que lo mueve. <see cref="RoomEvent.FsmId"/> es el enemigo, <see cref="RoomEvent.FromState"/>
        /// el nombre de su FSM y <see cref="RoomEvent.Event"/> el evento.
        /// </summary>
        ToOwner = 4,

        /// <summary>
        /// Un jefe sin vida entra en la muerte de su propia FSM: cada PC suelta su marioneta y sigue esa FSM desde el
        /// mismo estado. <see cref="RoomEvent.FsmId"/> es el enemigo, <see cref="RoomEvent.Event"/> el nombre de su FSM
        /// principal y <see cref="RoomEvent.FromState"/>, el estado.
        /// </summary>
        FinalSequence = 5,

        /// <summary>
        /// Final de jefe con una prueba de Hornet que hacen todos (el parry del Fantasma, ver EnemySync.SharedFinal).
        /// <see cref="RoomEvent.FsmId"/> es el enemigo, <see cref="RoomEvent.Event"/> el nombre de su FSM principal,
        /// <see cref="RoomEvent.FromState"/> el estado y <see cref="RoomEvent.ActionIndex"/> la fase (0 empieza, 1 hizo
        /// el parry, 2 falló).
        /// </summary>
        SharedFinal = 6,

        /// <summary>
        /// Estado de una FSM que dirige a un jefe (EnemySync.Directors): <see cref="RoomEvent.FsmId"/> es el enemigo que
        /// la guía, <see cref="RoomEvent.Event"/> el nombre de la FSM y <see cref="RoomEvent.FromState"/> su estado.
        /// </summary>
        Director = 7,

        /// <summary>
        /// Lo que salió al azar en una acción de un director de la sala (<c>RandomFloat</c>, <c>RandomInt</c>…):
        /// <see cref="RoomEvent.ActionIndex"/> es la acción del estado y <see cref="RoomEvent.Text"/> el valor.
        /// </summary>
        DirectorValue = 8,

        /// <summary>
        /// Una escena que empezó un PC (la Hornet de allí sin mando) mueve a un enemigo que allí es marioneta: ese PC lo
        /// reclama y el reparto se lo da un rato (EnemySync.Claims). <see cref="RoomEvent.FsmId"/> es el enemigo,
        /// <see cref="RoomEvent.FromState"/> la FSM de la sala y <see cref="RoomEvent.Event"/>, su estado.
        /// </summary>
        Claim = 9,

        /// <summary>
        /// Estado de la FSM de la sala que lleva la escena de un reclamo (el santuario de la Primera Tejedora): los demás
        /// PC la siguen desde ahí, sin la parte de antes (diálogo, enlace). <see cref="RoomEvent.FsmId"/> es la FSM de la
        /// sala, <see cref="RoomEvent.FromState"/> el estado y <see cref="RoomEvent.Event"/>, el nombre de la FSM.
        /// </summary>
        SceneState = 10,

        /// <summary>
        /// Una marca de la FSM de un enemigo que otras FSM de la sala leen (la alerta de las moscas reparadoras de Cog_07,
        /// que la escena mira al salir): en la marioneta, con la FSM apagada, no cambiaba. <see cref="RoomEvent.FsmId"/>
        /// es el enemigo, <see cref="RoomEvent.Event"/> el nombre de su FSM y <see cref="RoomEvent.FromState"/>, la
        /// variable (sí/no) que pasa a verdadero.
        /// </summary>
        Flag = 11,

        /// <summary>
        /// Este PC tiene al enemigo en su sala y su dueño no (otro estado de la sala: la isla del pirata hundida para quien
        /// ya ganó): el reparto no se lo da a ese dueño mientras otro sí lo tenga (EnemySync.Absence).
        /// <see cref="RoomEvent.FsmId"/> es el enemigo, <see cref="RoomEvent.FromState"/> el número del dueño y
        /// <see cref="RoomEvent.Event"/>, «1».
        /// </summary>
        Absent = 12,

        /// <summary>
        /// El enemigo se borró solo sin morir en el PC que lo mueve (la acción <c>DestroySelf</c> de su FSM: el Bone Hunter
        /// Child que huye del campamento de Ant_05b): los demás borran su copia (EnemySync.Removed).
        /// <see cref="RoomEvent.FsmId"/> es el enemigo, <see cref="RoomEvent.FromState"/> el número de quien lo movía y
        /// <see cref="RoomEvent.Event"/>, «1».
        /// </summary>
        Removed = 13,

        /// <summary>
        /// La FSM del enemigo soltó una pieza suya con FSM propia en el PC que lo mueve (la baya del Aspid Collector al
        /// morir): los demás sueltan su copia (EnemySync.Released). <see cref="RoomEvent.FsmId"/> es el enemigo,
        /// <see cref="RoomEvent.FromState"/> la ruta de la pieza dentro de él y <see cref="RoomEvent.Event"/>, dónde quedó
        /// y si quedó encendida (<see cref="FormatRelease"/>).
        /// </summary>
        Released = 14
    }

    /// <summary>Posición y si quedó encendida, para <see cref="RoomEventKind.Released"/>: «x;y;1».</summary>
    public static string FormatRelease(float x, float y, bool active) =>
        string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:F2};{1:F2};{2}", x, y, active ? 1 : 0);

    /// <summary>Lee lo que escribe <see cref="FormatRelease"/>; false si viene mal formado.</summary>
    public static bool TryParseRelease(string text, out float x, out float y, out bool active) {
        x = y = 0f;
        active = false;
        var parts = text?.Split(';');
        if (parts == null || parts.Length != 3 || parts[2] is not ("0" or "1")) {
            return false;
        }

        const System.Globalization.NumberStyles style = System.Globalization.NumberStyles.Float;
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        if (!float.TryParse(parts[0], style, culture, out x) || !float.TryParse(parts[1], style, culture, out y) ||
            float.IsNaN(x) || float.IsInfinity(x) || float.IsNaN(y) || float.IsInfinity(y)) {
            return false;
        }

        active = parts[2] == "1";
        return true;
    }

    /// <summary>Un número de jugador escrito con cifras (de 1 a 5 cifras).</summary>
    private static bool IsPlayerNumber(string text) {
        if (text.Length is 0 or > 5) {
            return false;
        }

        foreach (var c in text) {
            if (c is < '0' or > '9') {
                return false;
            }
        }

        return true;
    }

    /// <summary>Acciones como mucho en un estado de FSM (los del juego tienen unas decenas).</summary>
    public const int MaxStateActions = 128;

    public sealed class RoomEvent {
        public ushort SceneHash;
        public RoomEventKind Kind;

        /// <summary>Huella de la ruta del objeto y el nombre de la FSM (0 en un registro).</summary>
        public uint FsmId;

        /// <summary>Estado en que estaba la FSM al recibirlo (vacío en un registro).</summary>
        public string FromState = string.Empty;

        public string Event = string.Empty;

        /// <summary>Solo en <see cref="RoomEventKind.Action"/>: qué acción del estado.</summary>
        public byte ActionIndex;

        /// <summary>
        /// Solo en <see cref="RoomEventKind.Action"/>: el texto que usó la acción en el dueño (la clave del título del
        /// jefe, que su FSM rellena justo antes y en la marioneta está vacía). Vacío si no hace falta.
        /// </summary>
        public string Text = string.Empty;

        /// <summary>
        /// Solo en <see cref="RoomEventKind.Director"/>: el director volvió a entrar en el mismo estado en que ya estaba. Sin
        /// la marca, quien lo sigue ya está ahí y se saltaría la reentrada.
        /// </summary>
        public bool Reentry;

        public void Write(PacketWriter writer) {
            writer.WriteUShort(SceneHash);
            writer.WriteByte((byte) Kind);
            writer.WriteUInt(FsmId);
            writer.WriteString(Handover.ClipEventName(FromState));
            writer.WriteString(Handover.ClipEventName(Event));
            if (Kind >= RoomEventKind.Action) {
                writer.WriteByte(ActionIndex);
            }

            if (Kind is RoomEventKind.Action or RoomEventKind.DirectorValue) {
                writer.WriteString(Handover.ClipEventName(Text));
            }

            if (Kind == RoomEventKind.Director) {
                writer.WriteByte((byte) (Reentry ? 1 : 0));
            }
        }

        /// <returns>false si viene mal formado.</returns>
        public bool Read(PacketReader reader) {
            SceneHash = reader.ReadUShort();
            var kind = reader.ReadByte();
            FsmId = reader.ReadUInt();
            FromState = reader.ReadName(MaxNameBytes);
            Event = reader.ReadName(MaxNameBytes);
            if (kind > (byte) RoomEventKind.Released || Event.Length == 0) {
                return false;
            }

            Kind = (RoomEventKind) kind;
            var action = Kind >= RoomEventKind.Action;
            ActionIndex = action ? reader.ReadByte() : (byte) 0;
            // (ToOwner lleva el byte de acción sin uso, por tener el mismo formato que las acciones; FinalSequence, si el jefe
            // ya estaba marcado muerto en el dueño)
            Text = Kind is RoomEventKind.Action or RoomEventKind.DirectorValue ? reader.ReadName(MaxNameBytes) : string.Empty;
            Reentry = false;
            if (Kind == RoomEventKind.Director) {
                var reentry = reader.ReadByte();
                if (reentry > 1) {
                    return false;
                }

                Reentry = reentry == 1;
            }

            if (action && (FromState.Length == 0 || ActionIndex >= MaxStateActions) ||
                Kind == RoomEventKind.SharedFinal && ActionIndex > 2) {
                return false;
            }

            // El aviso de que el dueño no lo tiene: «1» y el número del dueño
            if (Kind is RoomEventKind.Absent or RoomEventKind.Removed && (Event != "1" || !IsPlayerNumber(FromState))) {
                return false;
            }

            // La pieza soltada: su ruta y dónde quedó
            if (Kind == RoomEventKind.Released && (FromState.Length == 0 || !TryParseRelease(Event, out _, out _, out _))) {
                return false;
            }

            return Kind == RoomEventKind.Register ? FsmId == 0 : FsmId != 0;
        }
    }

    // =====================================================================================================
    // Identidad
    // =====================================================================================================

    /// <summary>Huella FNV-1a de 32 bits (igual en todos los PC, no como <c>string.GetHashCode</c>).</summary>
    public static uint Hash(string text) {
        var hash = 2166136261u;
        foreach (var c in text) {
            hash = (hash ^ c) * 16777619u;
        }

        return hash == 0 ? 1u : hash;
    }

    private static bool Finite(float value) =>
        !float.IsNaN(value) && !float.IsInfinity(value) && Math.Abs(value) <= MaxCoordinate;
}
