using System;
using System.Collections.Generic;
using SilksongCoop.Game.Enemies;
using SilksongCoop.Game.Players;
using SilksongCoop.Session;

namespace SilksongCoop.Tests;

/// <summary>Los mensajes de enemigos tal como viajan: ida y vuelta, y lo que llega mal se rechaza.</summary>
public static partial class Program {
    private static void RunEnemyTests() {
        Run("Enemigos: estados, dueños, golpe, vida y traspaso de ida y vuelta", EnemyRoundTrip);
        Run("Enemigos: demasiados, posiciones imposibles, daño fuera de rango y mensajes cortados", EnemyRejectsBadData);
        Run("Enemigos: la huella de la ruta es la misma siempre y distingue rutas", EnemyIdStable);
        Run("Enemigos: eventos de sala de ida y vuelta, y los imposibles se rechazan", EnemyRoomEvents);
        Run("Jugadores: el estado de ida y vuelta, con el Needolin y el banco", PlayerStateRoundTrip);
    }

    /// <summary>El estado de un jugador tal como viaja: cada marca llega sola, sin pisar a las demás.</summary>
    private static void PlayerStateRoundTrip() {
        var buffer = new byte[256];
        foreach (var performing in new[] { true, false }) {
            var sent = new PlayerSnapshot {
                Tick = 99, SceneHash = 1234, X = 4.5f, Y = -2f, FacingRight = !performing, Visible = true,
                Invulnerable = performing, AtBench = !performing, Performing = performing, Collection = 77, SpriteId = 12
            };
            var writer = NewReviveWriter(buffer);
            sent.Write(writer);
            var read = new PlayerSnapshot();
            read.Read(NewReviveReader(buffer, writer.Length));
            Assert(read.SameLook(sent) && read.Tick == 99 && read.Performing == performing && read.AtBench == !performing &&
                   read.Invulnerable == performing && read.FacingRight == !performing,
                $"el estado no llegó igual (tocando={performing})");
            var still = sent;
            still.Performing = !performing;
            Assert(!still.SameLook(sent), "dejar de tocar no cuenta como cambio y no se enviaría");
        }
    }

    private static void EnemyRoundTrip() {
        var buffer = new byte[2048];
        var writer = NewReviveWriter(buffer);
        EnemyFrame.WriteStatesHeader(writer, 77, 1234, 2);
        var a = new PlayerSnapshot {
            X = 12.5f, Y = -3.25f, FacingRight = true, Visible = true, Extra = EnemyFrame.ActiveBit | EnemyFrame.FlipXBit,
            SpriteId = 7, Collection = 3, Rotation = 9000
        };
        var b = new PlayerSnapshot { X = 1f, Y = 2f, SpriteId = EnemyFrame.NoClip };
        EnemyFrame.WriteState(writer, 0xDEADBEEF, a, 0x8000000000000005UL, EnemyFrame.Guard(true, 13, holding: true));
        EnemyFrame.WriteState(writer, 5, b, 0, EnemyFrame.Guard(false, 0, busy: true));
        var states = new List<EnemyFrame.Entry>();
        Assert(EnemyFrame.ReadStates(NewReviveReader(buffer, writer.Length), out var scene, states), "estados rechazados");
        Assert(scene == 77 && states.Count == 2, $"llegaron {states.Count} estados de la sala {scene}");
        var read = states[0].State;
        Assert(states[0].Id == 0xDEADBEEF && read.Tick == 1234 && read.X == 12.5f && read.Y == -3.25f && read.FacingRight &&
               read.Visible && read.Extra == a.Extra && read.SpriteId == 7 && read.Collection == 3 && read.Rotation == 9000 &&
               states[0].Parts == 0x8000000000000005UL && EnemyFrame.GuardInvincible(states[0].Guard) &&
               EnemyFrame.GuardDirection(states[0].Guard) == 13 && EnemyFrame.GuardHolding(states[0].Guard) &&
               !EnemyFrame.GuardBusy(states[0].Guard),
            "el primer estado no llegó igual");
        // Visible: si en el dueño se ve (encendido en la jerarquía); el segundo está dentro de una carpeta apagada
        Assert(states[1].Id == 5 && !states[1].State.FacingRight && !states[1].State.Visible && states[1].State.SpriteId == EnemyFrame.NoClip &&
               !EnemyFrame.GuardInvincible(states[1].Guard) && EnemyFrame.GuardDirection(states[1].Guard) == 0 &&
               !EnemyFrame.GuardHolding(states[1].Guard) && EnemyFrame.GuardBusy(states[1].Guard),
            "el segundo estado no llegó igual");

        writer = NewReviveWriter(buffer);
        EnemyFrame.WriteControlHeader(writer, 77, 2);
        EnemyFrame.WriteControl(writer, 10, 1, 5);
        EnemyFrame.WriteControl(writer, 11, 2, uint.MaxValue);
        var control = new List<(uint Id, ushort Controller, uint Epoch)>();
        Assert(EnemyFrame.ReadControl(NewReviveReader(buffer, writer.Length), out scene, control) && control.Count == 2 &&
               control[0].Epoch == 5 && control[1].Id == 11 && control[1].Controller == 2 && control[1].Epoch == uint.MaxValue,
            "los dueños no llegaron igual");

        // Dice que trae 2 pero solo hay sitio para 1: se rechaza entero
        writer = NewReviveWriter(buffer);
        EnemyFrame.WriteControlHeader(writer, 77, 2);
        EnemyFrame.WriteControl(writer, 10, 1, 5);
        Assert(!EnemyFrame.ReadControl(NewReviveReader(buffer, writer.Length), out _, control), "aceptó un reparto cortado");

        var hit = new EnemyFrame.Hit {
        // Tipo especial por encima de 255 (RapidStorm = 0x100): antes viajaba en un byte y se cortaba
            SceneHash = 77, Id = 9, Controller = 2, Damage = 13, AttackType = 4, NailElement = 1, SpecialType = 0x144,
            Direction = 180f, Magnitude = 1.5f, StunDamage = 1f, IgnoreInvulnerable = true, Blocked = true
        };
        writer = NewReviveWriter(buffer);
        hit.Write(writer);
        var hitRead = new EnemyFrame.Hit();
        Assert(hitRead.Read(NewReviveReader(buffer, writer.Length)), "golpe rechazado");
        Assert(hitRead.Id == 9 && hitRead.Controller == 2 && hitRead.Damage == 13 && hitRead.AttackType == 4 &&
               hitRead.NailElement == 1 && hitRead.SpecialType == 0x144 && hitRead.Direction == 180f && hitRead.Magnitude == 1.5f &&
               hitRead.IgnoreInvulnerable && !hitRead.NonLethal && hitRead.Blocked && hitRead.Kind == EnemyFrame.HitKind.Hit,
            "el golpe no llegó igual");
        Assert(hitRead.Origin == 0 && hitRead.Seq == 0, "un golpe sin quién ni número llegó con ellos");

        // Quién pegó y su número viajan al final; un mensaje de antes (sin ellos) se lee como golpe sin número
        hit.Origin = 3;
        hit.Seq = uint.MaxValue - 2;
        writer = NewReviveWriter(buffer);
        hit.Write(writer);
        Assert(hitRead.Read(NewReviveReader(buffer, writer.Length)) && hitRead.Origin == 3 && hitRead.Seq == uint.MaxValue - 2 &&
               hitRead.Damage == 13 && hitRead.Kind == EnemyFrame.HitKind.Hit, "quién pegó o su número no llegaron igual");
        Assert(hitRead.Read(NewReviveReader(buffer, writer.Length - EnemyFrame.Hit.IdentityBytes)) && hitRead.Origin == 0 &&
               hitRead.Seq == 0 && hitRead.Damage == 13 && hitRead.Part == hit.Part,
            "un golpe del formato de antes no se leyó como golpe sin número");

        foreach (var hitKind in new[] { EnemyFrame.HitKind.Extra, EnemyFrame.HitKind.Parried }) {
            var other = new EnemyFrame.Hit { SceneHash = 77, Id = 9, Controller = 2, Damage = 3, Kind = hitKind, Part = 41 };
            writer = NewReviveWriter(buffer);
            other.Write(writer);
            var otherRead = new EnemyFrame.Hit();
            Assert(otherRead.Read(NewReviveReader(buffer, writer.Length)) && otherRead.Kind == hitKind && otherRead.Part == 41 &&
                   otherRead.Damage == 3, $"el golpe de tipo {hitKind} no llegó igual");
        }

        writer = NewReviveWriter(buffer);
        EnemyFrame.WriteHealthHeader(writer, 77, EnemyFrame.HealthKind.Died, 1);
        EnemyFrame.WriteHealth(writer, EnemyFrame.HealthKind.Died,
            new EnemyFrame.Health { Id = 3, Hp = -4, Direction = float.NaN, AttackType = 2 });
        var health = new List<EnemyFrame.Health>();
        Assert(EnemyFrame.ReadHealth(NewReviveReader(buffer, writer.Length), out scene, out var kind, health) &&
               kind == EnemyFrame.HealthKind.Died && health.Count == 1 && health[0].Id == 3 && health[0].Hp == -4 &&
               float.IsNaN(health[0].Direction) && health[0].AttackType == 2, "la muerte no llegó igual");
        Assert(!health[0].EpochKnown && health[0].Epoch == 0, "una muerte sin asignación llegó con ella");

        // Con la asignación de quien lo mató (al final, después de todas las entradas)
        writer = NewReviveWriter(buffer);
        EnemyFrame.WriteHealthHeader(writer, 77, EnemyFrame.HealthKind.Died, 2);
        var died = new[] {
            new EnemyFrame.Health { Id = 3, Hp = 0, Direction = 90f, AttackType = 1, EpochKnown = true, Epoch = 41 },
            new EnemyFrame.Health { Id = 4, Hp = -1, Direction = float.NaN, AttackType = 0, EpochKnown = false, Epoch = 0 }
        };
        foreach (var entry in died) {
            EnemyFrame.WriteHealth(writer, EnemyFrame.HealthKind.Died, entry);
        }

        foreach (var entry in died) {
            EnemyFrame.WriteHealthEpoch(writer, entry);
        }

        Assert(EnemyFrame.ReadHealth(NewReviveReader(buffer, writer.Length), out scene, out kind, health) && health.Count == 2 &&
               health[0].Id == 3 && health[0].EpochKnown && health[0].Epoch == 41 && health[0].Direction == 90f &&
               health[1].Id == 4 && !health[1].EpochKnown, "la asignación de la muerte no llegó igual");
        // Del formato de antes (sin la asignación): se lee igual, sin número
        Assert(EnemyFrame.ReadHealth(NewReviveReader(buffer, writer.Length - 2 * EnemyFrame.HealthEpochBytes), out scene,
                   out kind, health) && health.Count == 2 && health[0].Id == 3 && !health[0].EpochKnown && health[0].Epoch == 0,
            "una muerte del formato de antes no se leyó como muerte sin número");

        // Estado con color y Z (lo que la FSM cambió) y sin ellos, en el mismo mensaje
        writer = NewReviveWriter(buffer);
        EnemyFrame.WriteStatesHeader(writer, 77, 5, 2);
        var looked = new PlayerSnapshot { X = 1f, Y = 2f, FacingRight = true, Extra = EnemyFrame.ThreadedBit };
        EnemyFrame.WriteState(writer, 11, looked, 3, 0, hasLook: true, color: 0x000000FF, z: -25f);
        EnemyFrame.WriteState(writer, 12, looked, 3);
        var entries = new List<EnemyFrame.Entry>();
        Assert(EnemyFrame.ReadStates(NewReviveReader(buffer, writer.Length), out scene, entries) && entries.Count == 2 &&
               entries[0].HasLook && entries[0].Color == 0x000000FF && entries[0].Z == -25f && entries[0].State.FacingRight &&
               entries[0].State.Extra == EnemyFrame.ThreadedBit && !entries[1].HasLook && entries[1].State.FacingRight,
            "el color y la Z del enemigo no llegaron igual");

        // Partículas que emiten, con y sin color, y un enemigo sin ellas en el mismo mensaje
        writer = NewReviveWriter(buffer);
        EnemyFrame.WriteStatesHeader(writer, 77, 5, 3);
        EnemyFrame.WriteState(writer, 11, looked, 3, 0, hasEmitting: true, emitting: 0x8000000000000002UL);
        EnemyFrame.WriteState(writer, 12, looked, 3, 0, hasLook: true, color: 7, z: 2f, hasEmitting: true, emitting: 0);
        EnemyFrame.WriteState(writer, 13, looked, 3);
        Assert(EnemyFrame.ReadStates(NewReviveReader(buffer, writer.Length), out scene, entries) && entries.Count == 3 &&
               entries[0].HasEmitting && entries[0].Emitting == 0x8000000000000002UL && !entries[0].HasLook &&
               entries[1].HasEmitting && entries[1].Emitting == 0 && entries[1].HasLook && entries[1].Z == 2f &&
               !entries[2].HasEmitting && entries[2].Id == 13,
            "las partículas que emiten no llegaron igual");

        // Daño de cada DamageHero (la calavera escondida no hace daño y al salir sí), con partículas y sin nada
        writer = NewReviveWriter(buffer);
        EnemyFrame.WriteStatesHeader(writer, 77, 5, 3);
        EnemyFrame.WriteState(writer, 11, looked, 3, 0, damage: new byte[] { 0, 1, 2 });
        EnemyFrame.WriteState(writer, 12, looked, 3, 0, hasEmitting: true, emitting: 6, damage: new byte[] { 1 });
        EnemyFrame.WriteState(writer, 13, looked, 3, 0, damage: Array.Empty<byte>());
        Assert(EnemyFrame.ReadStates(NewReviveReader(buffer, writer.Length), out scene, entries) && entries.Count == 3 &&
               entries[0].HasDamage && entries[0].Damage.Length == 3 && entries[0].Damage[0] == 0 && entries[0].Damage[2] == 2 &&
               entries[1].HasDamage && entries[1].Damage[0] == 1 && entries[1].HasEmitting && entries[1].Emitting == 6 &&
               !entries[2].HasDamage && entries[2].Id == 13,
            "el daño de los DamageHero no llegó igual");
        // Un DamageHero apagado en el dueño (SetDamageHeroDelay, 1.1.33404): el bit alto viaja con el daño
        writer = NewReviveWriter(buffer);
        EnemyFrame.WriteStatesHeader(writer, 77, 5, 1);
        EnemyFrame.WriteState(writer, 11, looked, 3, 0, damage: new byte[] { (byte) (1 | EnemyFrame.DamageOffBit), 2 });
        Assert(EnemyFrame.ReadStates(NewReviveReader(buffer, writer.Length), out scene, entries) && entries.Count == 1 &&
               entries[0].Damage[0] == (1 | EnemyFrame.DamageOffBit) && entries[0].Damage[1] == 2,
            "el DamageHero apagado no llegó igual");
        writer = NewReviveWriter(buffer);
        EnemyFrame.WriteStatesHeader(writer, 77, 5, 1);
        EnemyFrame.WriteState(writer, 11, looked, 3, 0, damage: new byte[] { EnemyFrame.MaxDamageAmount + 1 });
        Assert(!EnemyFrame.ReadStates(NewReviveReader(buffer, writer.Length), out scene, entries),
            "un daño fuera de rango se aceptó");
        Assert(EnemyFrame.StateSize(false, false, false, default, false, null, 3) ==
               EnemyFrame.StateSize(false, false, false, default, false, null) + 4, "el tamaño no cuenta el daño");

        // Daño fuera de rango o con cero DamageHero: se descarta el mensaje
        foreach (var bad in new[] { (byte) (EnemyFrame.MaxDamageAmount + 1), (byte) 0 }) {
            writer = NewReviveWriter(buffer);
            EnemyFrame.WriteStatesHeader(writer, 77, 5, 1);
            EnemyFrame.WriteState(writer, 11, looked, 3, 0, damage: new byte[] { 1 });
            var damageAt = writer.Length - 2; // cantidad y el único daño, al final
            buffer[bad == 0 ? damageAt : damageAt + 1] = bad == 0 ? (byte) 0 : bad;
            Assert(!EnemyFrame.ReadStates(NewReviveReader(buffer, writer.Length), out scene, entries),
                bad == 0 ? "aceptó cero DamageHero" : "aceptó un daño fuera de rango");
        }

        // Capa de la raíz (Lace dormida en la 2 y en pelea en la 11), detrás del daño, y un enemigo sin ella
        writer = NewReviveWriter(buffer);
        EnemyFrame.WriteStatesHeader(writer, 77, 5, 3);
        EnemyFrame.WriteState(writer, 11, looked, 3, 0, damage: new byte[] { 1 }, layer: 2);
        EnemyFrame.WriteState(writer, 12, looked, 3, 0, layer: 11);
        EnemyFrame.WriteState(writer, 13, looked, 3);
        Assert(EnemyFrame.ReadStates(NewReviveReader(buffer, writer.Length), out scene, entries) && entries.Count == 3 &&
               entries[0].HasLayer && entries[0].Layer == 2 && entries[0].HasDamage && entries[0].Damage[0] == 1 &&
               entries[1].HasLayer && entries[1].Layer == 11 && !entries[1].HasDamage &&
               !entries[2].HasLayer && entries[2].Id == 13,
            "la capa no llegó igual");
        Assert(EnemyFrame.StateSize(false, false, false, default, false, null, 0, true) ==
               EnemyFrame.StateSize(false, false, false, default, false, null) + 1, "el tamaño no cuenta la capa");

        // Capa fuera de las 32 de Unity: se descarta el mensaje
        writer = NewReviveWriter(buffer);
        EnemyFrame.WriteStatesHeader(writer, 77, 5, 1);
        EnemyFrame.WriteState(writer, 11, looked, 3, 0, layer: 11);
        buffer[writer.Length - 1] = 32;
        Assert(!EnemyFrame.ReadStates(NewReviveReader(buffer, writer.Length), out scene, entries), "aceptó una capa fuera de rango");

        // Armazón (cuerpo del Cuarto Coro) detrás de las partículas, y otro enemigo sin él
        writer = NewReviveWriter(buffer);
        EnemyFrame.WriteStatesHeader(writer, 77, 5, 2);
        var rig = new EnemyFrame.RigState {
            X = 80.5f, Y = -7.25f, ScaleX = -1f, ScaleY = 1.5f, Hash = -123456789, Time = 200, Fade = 90, FadeLength = 250,
            Count = 3,
            Clips = new ushort[] { 4, EnemyFrame.NoClip, 0 }
        };
        EnemyFrame.WriteState(writer, 21, looked, 3, 0, hasEmitting: true, emitting: 5, hasRig: true);
        EnemyFrame.WriteRig(writer, rig);
        EnemyFrame.WriteState(writer, 22, looked, 3);
        Assert(EnemyFrame.ReadStates(NewReviveReader(buffer, writer.Length), out scene, entries) && entries.Count == 2 &&
               entries[0].HasRig && entries[0].Emitting == 5 && entries[0].Rig.X == 80.5f && entries[0].Rig.Y == -7.25f &&
               entries[0].Rig.ScaleX == -1f && entries[0].Rig.ScaleY == 1.5f &&
               entries[0].Rig.Hash == -123456789 && entries[0].Rig.Time == 200 && entries[0].Rig.Fade == 90 &&
               entries[0].Rig.FadeLength == 250 && entries[0].Rig.Count == 3 &&
               entries[0].Rig.Clips[0] == 4 && entries[0].Rig.Clips[1] == EnemyFrame.NoClip && entries[0].Rig.Clips[2] == 0 &&
               !entries[1].HasRig && entries[1].Id == 22,
            "el armazón del enemigo no llegó igual");

        writer = NewReviveWriter(buffer);
        EnemyFrame.WriteStatesHeader(writer, 77, 5, 1);
        EnemyFrame.WriteState(writer, 21, looked, 3, 0, hasRig: true);
        writer.WriteFloat(1f);
        writer.WriteFloat(float.PositiveInfinity);
        writer.WriteFloat(1f);
        writer.WriteFloat(1f);
        writer.WriteInt(1);
        writer.WriteByte(0);
        writer.WriteByte(0);
        writer.WriteUShort(0);
        writer.WriteByte(0);
        Assert(!EnemyFrame.ReadStates(NewReviveReader(buffer, writer.Length), out scene, entries),
            "un armazón con una posición que no es un número no se rechazó");

        writer = NewReviveWriter(buffer);
        EnemyFrame.WriteStatesHeader(writer, 77, 5, 1);
        EnemyFrame.WriteState(writer, 21, looked, 3, 0, hasRig: true);
        EnemyFrame.WriteRig(writer, new EnemyFrame.RigState { Count = 0, Clips = new ushort[0] });
        buffer[writer.Length - 1] = EnemyFrame.MaxRigPieces + 1;
        Assert(!EnemyFrame.ReadStates(NewReviveReader(buffer, writer.Length), out scene, entries),
            "un armazón con demasiadas piezas no se rechazó");

        // Objetos sueltos (la aguja del Fantasma) detrás del armazón, y otro enemigo sin ellos
        writer = NewReviveWriter(buffer);
        EnemyFrame.WriteStatesHeader(writer, 77, 5, 2);
        var props = new[] {
            new EnemyFrame.PropState {
                X = 74.5f, Y = 104.25f, Rotation = 18000,
                Flags = EnemyFrame.PropActive | EnemyFrame.PropFlipped | EnemyFrame.PropFree, Clip = 2
            },
            new EnemyFrame.PropState { X = -1f, Y = 0f, Rotation = 0, Flags = 0, Clip = EnemyFrame.NoClip }
        };
        EnemyFrame.WriteState(writer, 31, looked, 3, 0, hasRig: true, hasProps: true);
        EnemyFrame.WriteRig(writer, rig);
        EnemyFrame.WriteProps(writer, props);
        EnemyFrame.WriteState(writer, 32, looked, 3);
        Assert(EnemyFrame.ReadStates(NewReviveReader(buffer, writer.Length), out scene, entries) && entries.Count == 2 &&
               entries[0].HasRig && entries[0].Rig.Count == 3 && entries[0].HasProps && entries[0].Props.Length == 2 &&
               entries[0].Props[0].X == 74.5f && entries[0].Props[0].Y == 104.25f && entries[0].Props[0].Rotation == 18000 &&
               entries[0].Props[0].Flags == (EnemyFrame.PropActive | EnemyFrame.PropFlipped | EnemyFrame.PropFree) &&
               entries[0].Props[0].Clip == 2 && entries[0].Props[1].Clip == EnemyFrame.NoClip && entries[0].Props[1].Flags == 0 &&
               !entries[1].HasProps && entries[1].Id == 32,
            "los objetos sueltos del jefe no llegaron igual");

        writer = NewReviveWriter(buffer);
        EnemyFrame.WriteStatesHeader(writer, 77, 5, 1);
        EnemyFrame.WriteState(writer, 31, looked, 3, 0, hasProps: true);
        EnemyFrame.WriteProps(writer, new EnemyFrame.PropState[0]);
        buffer[writer.Length - 1] = EnemyFrame.MaxProps + 1;
        Assert(!EnemyFrame.ReadStates(NewReviveReader(buffer, writer.Length), out scene, entries),
            "demasiados objetos sueltos no se rechazaron");

        writer = NewReviveWriter(buffer);
        EnemyFrame.WriteStatesHeader(writer, 77, 5, 1);
        EnemyFrame.WriteState(writer, 31, looked, 3, 0, hasProps: true);
        EnemyFrame.WriteProps(writer, new[] { new EnemyFrame.PropState { X = float.NaN, Clip = EnemyFrame.NoClip } });
        Assert(!EnemyFrame.ReadStates(NewReviveReader(buffer, writer.Length), out scene, entries),
            "un objeto suelto con una posición que no es un número no se rechazó");

        writer = NewReviveWriter(buffer);
        EnemyFrame.WriteStatesHeader(writer, 77, 5, 1);
        EnemyFrame.WriteState(writer, 31, looked, 3, 0, hasProps: true);
        EnemyFrame.WriteProps(writer, new[] { new EnemyFrame.PropState { Flags = 0x80, Clip = EnemyFrame.NoClip } });
        Assert(!EnemyFrame.ReadStates(NewReviveReader(buffer, writer.Length), out scene, entries),
            "un objeto suelto con banderas desconocidas no se rechazó");

        writer = NewReviveWriter(buffer);
        EnemyFrame.WriteStatesHeader(writer, 77, 5, 1);
        EnemyFrame.WriteState(writer, 11, looked, 3, 0, hasLook: true, color: 1, z: float.NaN);
        Assert(!EnemyFrame.ReadStates(NewReviveReader(buffer, writer.Length), out scene, entries),
            "una Z que no es un número no se rechazó");

        writer = NewReviveWriter(buffer);
        EnemyFrame.WriteHealthHeader(writer, 77, EnemyFrame.HealthKind.Revived, 1);
        EnemyFrame.WriteHealth(writer, EnemyFrame.HealthKind.Revived, new EnemyFrame.Health { Id = 5, Hp = 50 });
        Assert(EnemyFrame.ReadHealth(NewReviveReader(buffer, writer.Length), out scene, out kind, health) &&
               kind == EnemyFrame.HealthKind.Revived && health.Count == 1 && health[0].Id == 5 && health[0].Hp == 50,
            "la vuelta a la vida no llegó igual");

        writer = NewReviveWriter(buffer);
        EnemyFrame.WriteHealthHeader(writer, 77, (EnemyFrame.HealthKind) 4, 0);
        Assert(!EnemyFrame.ReadHealth(NewReviveReader(buffer, writer.Length), out scene, out kind, health),
            "un tipo de vida desconocido no se rechazó");

        var handover = new EnemyFrame.Handover {
            SceneHash = 77, Id = 3, To = 2, EpochKnown = true, Epoch = 41, VelocityX = -4f, VelocityY = 1f
        };
        handover.States.Add(new KeyValuePair<string, string>("Control", "Attack Antic"));
        handover.States.Add(new KeyValuePair<string, string>("Berry Sprite", ""));
        writer = NewReviveWriter(buffer);
        handover.Write(writer);
        var handoverRead = new EnemyFrame.Handover();
        Assert(handoverRead.Read(NewReviveReader(buffer, writer.Length)) && handoverRead.To == 2 &&
               handoverRead.EpochKnown && handoverRead.Epoch == 41 && handoverRead.VelocityX == -4f && handoverRead.States.Count == 2 &&
               handoverRead.States[0].Value == "Attack Antic" && handoverRead.States[1].Value == "",
            "el traspaso no llegó igual");
        Assert(!handoverRead.HasHp && !handoverRead.Dead && handoverRead.Hits.Count == 0, "un traspaso sin vida llegó con ella");

        // Con la vida, la muerte y los golpes ya contados (al final)
        handover.Hp = 37;
        handover.Dead = true;
        handover.Hits.Mark(2, 10);
        handover.Hits.Mark(2, 12);
        handover.Hits.Mark(3, 5);
        writer = NewReviveWriter(buffer);
        handover.Write(writer);
        Assert(handoverRead.Read(NewReviveReader(buffer, writer.Length)) && handoverRead.HasHp && handoverRead.Hp == 37 &&
               handoverRead.Dead && handoverRead.Hits.Count == 2 && handoverRead.Hits.Contains(2, 10) &&
               handoverRead.Hits.Contains(2, 12) && !handoverRead.Hits.Contains(2, 11) && handoverRead.Hits.Contains(3, 5) &&
               handoverRead.Layer == handover.Layer && handoverRead.States.Count == 2,
            "la vida, la muerte o los golpes del traspaso no llegaron igual");
        var savedCopy = handoverRead.Clone();
        Assert(savedCopy.Hp == 37 && savedCopy.Dead && savedCopy.Hits.Contains(3, 5) && savedCopy.Hits != handoverRead.Hits,
            "la copia guardada del traspaso perdió la vida o los golpes");

        // Del formato de antes (sin vida, muerte ni golpes): se lee igual, sin vida
        var trailing = 4 + 1 + 1 + 2 * HitWindow.LaneBytes;
        Assert(handoverRead.Read(NewReviveReader(buffer, writer.Length - trailing)) && !handoverRead.HasHp &&
               !handoverRead.Dead && handoverRead.Hits.Count == 0 && handoverRead.Layer == handover.Layer,
            "un traspaso del formato de antes no se leyó sin vida");
        // Con la ventana cortada: la vida sin saber qué golpes cuenta no vale
        Assert(handoverRead.Read(NewReviveReader(buffer, writer.Length - 1)) && !handoverRead.HasHp &&
               handoverRead.Hits.Count == 0, "un traspaso con la ventana cortada trajo la vida");

        // Con el mensaje casi lleno: la vida va si cabe, y los golpes que quepan
        var big = new EnemyFrame.Handover { SceneHash = 77, Id = 3, To = 2, Hp = 5 };
        for (var i = 0; i < EnemyFrame.MaxHandoverFsms; i++) {
            big.States.Add(new KeyValuePair<string, string>(new string('F', 32), new string('S', 32)));
        }

        for (ushort origin = 1; origin <= 6; origin++) {
            big.Hits.Mark(origin, 1);
        }

        var small = new byte[1000];
        writer = NewReviveWriter(small);
        big.Write(writer);
        var bigRead = new EnemyFrame.Handover();
        Assert(bigRead.Read(NewReviveReader(small, writer.Length)) && bigRead.Hp == 5 &&
               bigRead.Hits.Count == EnemyFrame.Handover.MaxHitters && bigRead.Hits.Contains(6, 1),
            "el traspaso lleno no llevó la vida o llevó más golpes de los que caben");
    }

    private static void EnemyRejectsBadData() {
        var buffer = new byte[4096];
        var states = new List<EnemyFrame.Entry>();

        // Más estados de los que caben
        var writer = NewReviveWriter(buffer);
        EnemyFrame.WriteStatesHeader(writer, 1, 1, EnemyFrame.MaxStatesPerMessage + 1);
        Assert(!EnemyFrame.ReadStates(NewReviveReader(buffer, writer.Length), out _, states), "aceptó demasiados estados");

        // Posición imposible o rotación fuera de rango
        foreach (var bad in new[] {
                     new PlayerSnapshot { X = float.NaN },
                     new PlayerSnapshot { Y = float.PositiveInfinity },
                     new PlayerSnapshot { X = 1e9f },
                     new PlayerSnapshot { Rotation = 36000 }
                 }) {
            writer = NewReviveWriter(buffer);
            EnemyFrame.WriteStatesHeader(writer, 1, 1, 1);
            EnemyFrame.WriteState(writer, 1, bad, 0);
            Assert(!EnemyFrame.ReadStates(NewReviveReader(buffer, writer.Length), out _, states),
                $"aceptó un estado roto ({bad.X}, {bad.Y}, {bad.Rotation})");
        }

        // Guardia imposible: dirección fuera de las 14 del juego o bits sin uso
        foreach (var guard in new byte[] { 14 << 4, 8, 8 | 4 }) {
            writer = NewReviveWriter(buffer);
            EnemyFrame.WriteStatesHeader(writer, 1, 1, 1);
            EnemyFrame.WriteState(writer, 1, new PlayerSnapshot(), 0, guard);
            Assert(!EnemyFrame.ReadStates(NewReviveReader(buffer, writer.Length), out _, states), $"aceptó la guardia {guard}");
        }

        // Golpes imposibles
        foreach (var bad in new[] {
                     new EnemyFrame.Hit { Kind = (EnemyFrame.HitKind) 7 },
                     new EnemyFrame.Hit { Damage = -1 },
                     new EnemyFrame.Hit { Damage = EnemyFrame.MaxDamage + 1 },
                     new EnemyFrame.Hit { Direction = float.NaN },
                     new EnemyFrame.Hit { Magnitude = 1000f },
                     new EnemyFrame.Hit { StunDamage = -1f }
                 }) {
            writer = NewReviveWriter(buffer);
            bad.Write(writer);
            Assert(!new EnemyFrame.Hit().Read(NewReviveReader(buffer, writer.Length)),
                $"aceptó un golpe roto ({bad.Damage}, {bad.Direction}, {bad.Magnitude}, {bad.StunDamage})");
        }

        // Tipo de vida desconocido y vidas imposibles
        var health = new List<EnemyFrame.Health>();
        writer = NewReviveWriter(buffer);
        EnemyFrame.WriteHealthHeader(writer, 1, (EnemyFrame.HealthKind) 9, 0);
        Assert(!EnemyFrame.ReadHealth(NewReviveReader(buffer, writer.Length), out _, out _, health),
            "aceptó un tipo de vida desconocido");
        writer = NewReviveWriter(buffer);
        EnemyFrame.WriteHealthHeader(writer, 1, EnemyFrame.HealthKind.Update, 1);
        EnemyFrame.WriteHealth(writer, EnemyFrame.HealthKind.Update, new EnemyFrame.Health { Id = 1, Hp = int.MaxValue });
        Assert(!EnemyFrame.ReadHealth(NewReviveReader(buffer, writer.Length), out _, out _, health), "aceptó una vida imposible");

        // Traspaso con demasiadas FSM o velocidad imposible
        writer = NewReviveWriter(buffer);
        writer.WriteUShort(1);
        writer.WriteUInt(1);
        writer.WriteUShort(1);
        writer.WriteBool(false);
        writer.WriteUInt(0);
        writer.WriteFloat(0f);
        writer.WriteFloat(0f);
        writer.WriteByte(EnemyFrame.MaxHandoverFsms + 1);
        Assert(!new EnemyFrame.Handover().Read(NewReviveReader(buffer, writer.Length)), "aceptó un traspaso con demasiadas FSM");
        var fast = new EnemyFrame.Handover { VelocityX = float.NaN };
        writer = NewReviveWriter(buffer);
        fast.Write(writer);
        Assert(!new EnemyFrame.Handover().Read(NewReviveReader(buffer, writer.Length)), "aceptó una velocidad imposible");

        // Un mensaje cortado lanza en vez de leer basura
        writer = NewReviveWriter(buffer);
        EnemyFrame.WriteStatesHeader(writer, 1, 1, 1);
        EnemyFrame.WriteState(writer, 1, new PlayerSnapshot(), 0);
        var threw = false;
        try {
            EnemyFrame.ReadStates(NewReviveReader(buffer, writer.Length - 3), out _, states);
        } catch (Exception) {
            threw = true;
        }

        Assert(threw, "leyó un estado cortado");
    }

    private static void EnemyRoomEvents() {
        var buffer = new byte[512];
        var sent = new EnemyFrame.RoomEvent {
            SceneHash = 77, Kind = EnemyFrame.RoomEventKind.Fsm, FsmId = 0xABCD, FromState = "Idle", Event = "BATTLE START"
        };
        var writer = NewReviveWriter(buffer);
        sent.Write(writer);
        var read = new EnemyFrame.RoomEvent();
        Assert(read.Read(NewReviveReader(buffer, writer.Length)) && read.SceneHash == 77 &&
               read.Kind == EnemyFrame.RoomEventKind.Fsm && read.FsmId == 0xABCD && read.FromState == "Idle" &&
               read.Event == "BATTLE START", "el evento de FSM no llegó igual");

        sent = new EnemyFrame.RoomEvent { SceneHash = 77, Kind = EnemyFrame.RoomEventKind.Register, Event = "BEAST DEFEATED" };
        writer = NewReviveWriter(buffer);
        sent.Write(writer);
        Assert(read.Read(NewReviveReader(buffer, writer.Length)) && read.Kind == EnemyFrame.RoomEventKind.Register &&
               read.FsmId == 0 && read.Event == "BEAST DEFEATED", "el registro no llegó igual");

        sent = new EnemyFrame.RoomEvent {
            SceneHash = 77, Kind = EnemyFrame.RoomEventKind.Action, FsmId = 0x1234, FromState = "Roar 4", Event = "Control",
            ActionIndex = 5, Text = "CORAL_KING"
        };
        writer = NewReviveWriter(buffer);
        sent.Write(writer);
        Assert(read.Read(NewReviveReader(buffer, writer.Length)) && read.Kind == EnemyFrame.RoomEventKind.Action &&
               read.FsmId == 0x1234 && read.FromState == "Roar 4" && read.Event == "Control" && read.ActionIndex == 5 &&
               read.Text == "CORAL_KING",
            "la acción no llegó igual");
        sent.Kind = EnemyFrame.RoomEventKind.ActionExit;
        writer = NewReviveWriter(buffer);
        sent.Write(writer);
        Assert(read.Read(NewReviveReader(buffer, writer.Length)) && read.Kind == EnemyFrame.RoomEventKind.ActionExit &&
               read.ActionIndex == 5 && read.Text.Length == 0, "la salida de la acción no llegó igual");

        // Estado de un director: con y sin marca de reentrada
        foreach (var reentry in new[] { false, true }) {
            sent = new EnemyFrame.RoomEvent {
                SceneHash = 77, Kind = EnemyFrame.RoomEventKind.Director, FsmId = 0x99, FromState = "Slam", Event = "Control",
                Reentry = reentry
            };
            writer = NewReviveWriter(buffer);
            sent.Write(writer);
            Assert(read.Read(NewReviveReader(buffer, writer.Length)) && read.Kind == EnemyFrame.RoomEventKind.Director &&
                   read.FromState == "Slam" && read.Reentry == reentry, $"el estado del director (reentrada {reentry}) no llegó igual");
        }

        // Al dueño de una marioneta y el final propio de un jefe: enemigo, FSM y estado/evento
        foreach (var kind in new[] { EnemyFrame.RoomEventKind.ToOwner, EnemyFrame.RoomEventKind.FinalSequence }) {
            sent = new EnemyFrame.RoomEvent { SceneHash = 77, Kind = kind, FsmId = 0x55, FromState = "Control", Event = "CHALLENGE" };
            writer = NewReviveWriter(buffer);
            sent.Write(writer);
            Assert(read.Read(NewReviveReader(buffer, writer.Length)) && read.Kind == kind && read.FsmId == 0x55 &&
                   read.FromState == "Control" && read.Event == "CHALLENGE" && read.Text.Length == 0, $"{kind} no llegó igual");
        }

        // El dueño no tiene al enemigo en su sala: enemigo, número del dueño y «1»
        sent = new EnemyFrame.RoomEvent { SceneHash = 77, Kind = EnemyFrame.RoomEventKind.Absent, FsmId = 0x66, FromState = "2", Event = "1" };
        writer = NewReviveWriter(buffer);
        sent.Write(writer);
        Assert(read.Read(NewReviveReader(buffer, writer.Length)) && read.Kind == EnemyFrame.RoomEventKind.Absent &&
               read.FsmId == 0x66 && read.FromState == "2" && read.Event == "1", "el aviso de ausencia no llegó igual");

        // Se borró solo en el PC que lo mueve: enemigo, número de quien lo movía y «1»
        sent = new EnemyFrame.RoomEvent { SceneHash = 77, Kind = EnemyFrame.RoomEventKind.Removed, FsmId = 0x67, FromState = "1", Event = "1" };
        writer = NewReviveWriter(buffer);
        sent.Write(writer);
        Assert(read.Read(NewReviveReader(buffer, writer.Length)) && read.Kind == EnemyFrame.RoomEventKind.Removed &&
               read.FsmId == 0x67 && read.FromState == "1" && read.Event == "1", "el aviso de borrado no llegó igual");

        // Suelta una pieza: enemigo, ruta de la pieza y «x;y;encendida»
        sent = new EnemyFrame.RoomEvent {
            SceneHash = 77, Kind = EnemyFrame.RoomEventKind.Released, FsmId = 0x68, FromState = "Mossberry Pickup",
            Event = EnemyFrame.FormatRelease(58.2f, -15.25f, true)
        };
        writer = NewReviveWriter(buffer);
        sent.Write(writer);
        Assert(read.Read(NewReviveReader(buffer, writer.Length)) && read.Kind == EnemyFrame.RoomEventKind.Released &&
               read.FsmId == 0x68 && read.FromState == "Mossberry Pickup" &&
               EnemyFrame.TryParseRelease(read.Event, out var releaseX, out var releaseY, out var releaseActive) &&
               Math.Abs(releaseX - 58.2f) < 0.01f && Math.Abs(releaseY + 15.25f) < 0.01f && releaseActive,
            "el aviso de pieza soltada no llegó igual");

        // Sin evento, tipo desconocido, registro con FSM, FSM sin huella, acción sin estado o fuera de rango
        foreach (var bad in new[] {
                     new EnemyFrame.RoomEvent { Kind = EnemyFrame.RoomEventKind.Fsm, FsmId = 1 },
                     new EnemyFrame.RoomEvent { Kind = EnemyFrame.RoomEventKind.Released + 1, FromState = "S", FsmId = 1, Event = "X" },
                     new EnemyFrame.RoomEvent { Kind = EnemyFrame.RoomEventKind.Released, FromState = "", FsmId = 1, Event = "1;2;1" },
                     new EnemyFrame.RoomEvent { Kind = EnemyFrame.RoomEventKind.Released, FromState = "P", FsmId = 1, Event = "1;2;3" },
                     new EnemyFrame.RoomEvent { Kind = EnemyFrame.RoomEventKind.Released, FromState = "P", FsmId = 1, Event = "NaN;2;1" },
                     new EnemyFrame.RoomEvent { Kind = EnemyFrame.RoomEventKind.Released, FromState = "P", FsmId = 1, Event = "1;2" },
                     new EnemyFrame.RoomEvent { Kind = EnemyFrame.RoomEventKind.Released, FromState = "P", FsmId = 0, Event = "1;2;1" },
                     new EnemyFrame.RoomEvent { Kind = EnemyFrame.RoomEventKind.Removed, FromState = "1", FsmId = 1, Event = "X" },
                     new EnemyFrame.RoomEvent { Kind = EnemyFrame.RoomEventKind.Removed, FromState = "S", FsmId = 1, Event = "1" },
                     new EnemyFrame.RoomEvent { Kind = EnemyFrame.RoomEventKind.Removed, FromState = "1", FsmId = 0, Event = "1" },
                     new EnemyFrame.RoomEvent { Kind = EnemyFrame.RoomEventKind.Absent, FromState = "2", FsmId = 1, Event = "X" },
                     new EnemyFrame.RoomEvent { Kind = EnemyFrame.RoomEventKind.Absent, FromState = "S", FsmId = 1, Event = "1" },
                     new EnemyFrame.RoomEvent { Kind = EnemyFrame.RoomEventKind.ToOwner, FsmId = 0, FromState = "S", Event = "X" },
                     new EnemyFrame.RoomEvent { Kind = EnemyFrame.RoomEventKind.Action, FsmId = 1, Event = "X" },
                     new EnemyFrame.RoomEvent {
                         Kind = EnemyFrame.RoomEventKind.Action, FsmId = 1, FromState = "S", Event = "X",
                         ActionIndex = EnemyFrame.MaxStateActions
                     },
                     new EnemyFrame.RoomEvent { Kind = EnemyFrame.RoomEventKind.Register, FsmId = 1, Event = "X" },
                     new EnemyFrame.RoomEvent { Kind = EnemyFrame.RoomEventKind.Fsm, FsmId = 0, Event = "X" }
                 }) {
            writer = NewReviveWriter(buffer);
            bad.Write(writer);
            Assert(!read.Read(NewReviveReader(buffer, writer.Length)), $"aceptó el evento de sala {bad.Kind} {bad.FsmId} «{bad.Event}»");
        }

        // Nombres más largos de lo que cabe: se rechazan
        writer = NewReviveWriter(buffer);
        writer.WriteUShort(77);
        writer.WriteByte(0);
        writer.WriteUInt(1);
        writer.WriteString(new string('a', 200));
        writer.WriteString("X");
        var cut = false;
        try {
            cut = !read.Read(NewReviveReader(buffer, writer.Length));
        } catch (Net.PacketException) {
            cut = true;
        }

        Assert(cut, "aceptó un estado de 200 letras");
    }

    private static void EnemyIdStable() {
        var a = EnemyFrame.Hash("Bone_11/Pilgrim 03#0");
        Assert(a == EnemyFrame.Hash("Bone_11/Pilgrim 03#0"), "la misma ruta dio otra huella");
        Assert(a != EnemyFrame.Hash("Bone_11/Pilgrim 03#1"), "dos rutas dieron la misma huella");
        // FNV-1a de 32 bits: valor fijo, igual en cualquier PC y versión de .NET
        Assert(EnemyFrame.Hash("a") == 0xE40C292C, $"la huella de «a» es {EnemyFrame.Hash("a"):x8}");
        Assert(EnemyFrame.Hash(string.Empty) != 0, "la huella vacía es 0");
    }
}
