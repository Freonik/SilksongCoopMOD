using System;
using System.Collections.Generic;
using System.Text;
using HutongGames.PlayMaker;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Las variables de las FSM (enteros, sí/no y decimales) del enemigo que cambia de dueño. El traspaso solo llevaba el
/// estado de cada FSM: el Cuarto Coro guarda su fase en la variable «Phase» de song_golem/Control, y al pasar al otro PC
/// seguía en la fase de antes (en uno la 3, en el otro la 2), sin las corrientes ni el suelo de la última fase.
/// Van por índice (el juego de cada PC tiene las mismas FSM) en un mensaje aparte, antes del traspaso, a toda la
/// sala: todas las marionetas quedan con las del dueño, y el que lo toma las vuelve a poner al encender sus FSM.
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Variables de las FSM del enemigo que cambia de dueño.</summary>
    public const MessageType HandoverVarsMessage = (MessageType) 141;

    /// <summary>Lo que se llena del mensaje (que es de 1.000 bytes): deja sitio a la cabecera.</summary>
    private const int HandoverVarsBudget = 900;

    /// <summary>Cuánto vale lo recibido para poner al tomar el enemigo.</summary>
    private const float HandoverVarsSeconds = 6f;

    private sealed class FsmVarsSnapshot {
        public string Key;
        public readonly List<KeyValuePair<byte, int>> Ints = new();
        public readonly List<KeyValuePair<byte, bool>> Bools = new();
        public readonly List<KeyValuePair<byte, float>> Floats = new();
    }

    /// <summary>Las últimas variables recibidas de cada enemigo (por su Id), con la hora.</summary>
    private readonly Dictionary<uint, KeyValuePair<List<FsmVarsSnapshot>, float>> _handoverVars = new();

    private void SendHandoverVars(Enemy enemy) {
        if (enemy.Puppet || enemy.Root == null) {
            return;
        }

        var writer = _session.Begin(HandoverVarsMessage);
        writer.WriteUShort(_sceneHash);
        writer.WriteUInt(enemy.Id);
        var countAt = writer.Position;
        writer.WriteByte(0);
        byte written = 0;
        var start = writer.Length;
        foreach (var fsm in HandoverVarsFsms(enemy)) {
            var variables = fsm.FsmVariables;
            if (variables == null) {
                continue;
            }

            var key = EnemyFrame.Handover.ClipName(HandoverKey(fsm));
            var used = writer.Length - start;
            var left = HandoverVarsBudget - used - (Encoding.UTF8.GetByteCount(key) + 1) - 3;
            if (left < 5) {
                break;
            }

            var ints = Math.Min(Math.Min(variables.IntVariables.Length, 255), left / 5);
            left -= ints * 5;
            var bools = Math.Min(Math.Min(variables.BoolVariables.Length, 255), left / 2);
            left -= bools * 2;
            var floats = Math.Min(Math.Min(variables.FloatVariables.Length, 255), left / 5);
            if (ints + bools + floats == 0) {
                continue;
            }

            writer.WriteString(key);
            writer.WriteByte((byte) ints);
            for (var i = 0; i < ints; i++) {
                writer.WriteByte((byte) i);
                writer.WriteInt(variables.IntVariables[i].Value);
            }

            writer.WriteByte((byte) bools);
            for (var i = 0; i < bools; i++) {
                writer.WriteByte((byte) i);
                writer.WriteBool(variables.BoolVariables[i].Value);
            }

            writer.WriteByte((byte) floats);
            for (var i = 0; i < floats; i++) {
                writer.WriteByte((byte) i);
                var value = variables.FloatVariables[i].Value;
                writer.WriteFloat(float.IsNaN(value) || float.IsInfinity(value) ? 0f : value);
            }

            written++;
            if (written == EnemyFrame.MaxHandoverFsms) {
                break;
            }
        }

        var end = writer.Position;
        writer.Seek(countAt);
        writer.WriteByte(written);
        writer.Seek(end);
        var bytes = writer.Length;
        _session.End();
        Log.Info($"{enemy.Root.name}: variables de {written} FSM con el traspaso ({bytes} bytes)");
    }

    /// <summary>Las mismas FSM que el traspaso, en el mismo orden: la principal primero y luego las encendidas.</summary>
    private static IEnumerable<PlayMakerFSM> HandoverVarsFsms(Enemy enemy) {
        if (enemy.MainFsm != null && enemy.MainFsm.enabled) {
            yield return enemy.MainFsm;
        }

        foreach (var fsm in FsmsOf(enemy)) {
            if (fsm != null && fsm.enabled && fsm != enemy.MainFsm) {
                yield return fsm;
            }
        }
    }

    private void OnHandoverVars(SessionPlayer from, PacketReader reader) {
        var sceneHash = reader.ReadUShort();
        var id = reader.ReadUInt();
        var count = reader.ReadByte();
        if (count > EnemyFrame.MaxHandoverFsms) {
            return;
        }

        var list = new List<FsmVarsSnapshot>(count);
        for (var f = 0; f < count; f++) {
            var snapshot = new FsmVarsSnapshot { Key = reader.ReadString(EnemyFrame.MaxNameBytes) };
            int n = reader.ReadByte();
            for (var i = 0; i < n; i++) {
                snapshot.Ints.Add(new KeyValuePair<byte, int>(reader.ReadByte(), reader.ReadInt()));
            }

            n = reader.ReadByte();
            for (var i = 0; i < n; i++) {
                snapshot.Bools.Add(new KeyValuePair<byte, bool>(reader.ReadByte(), reader.ReadBool()));
            }

            n = reader.ReadByte();
            for (var i = 0; i < n; i++) {
                var index = reader.ReadByte();
                var value = reader.ReadFloat();
                if (!float.IsNaN(value) && !float.IsInfinity(value)) {
                    snapshot.Floats.Add(new KeyValuePair<byte, float>(index, value));
                }
            }

            list.Add(snapshot);
        }

        if (!InMyScene(from, sceneHash) || !_enemies.TryGetValue(id, out var enemy)) {
            return;
        }

        if (_handoverVars.Count < 512 || _handoverVars.ContainsKey(id)) {
            _handoverVars[id] = new KeyValuePair<List<FsmVarsSnapshot>, float>(list, Time.unscaledTime);
        }

        // Solo en una marioneta: el dueño que ya lo mueve sigue con las suyas
        if (enemy.Puppet) {
            var changed = ApplyHandoverVars(enemy, list);
            Log.Info($"{enemy.Root.name}: variables de {list.Count} FSM del PC de {from.Id}, {changed} cambiadas");
        }
    }

    /// <summary>Al tomar el enemigo: las últimas que llegaron, si son recientes.</summary>
    private void ApplySavedHandoverVars(Enemy enemy) {
        if (!_handoverVars.TryGetValue(enemy.Id, out var saved)) {
            return;
        }

        _handoverVars.Remove(enemy.Id);
        if (Time.unscaledTime - saved.Value <= HandoverVarsSeconds) {
            var changed = ApplyHandoverVars(enemy, saved.Key);
            if (changed > 0) {
                Log.Info($"{enemy.Root.name}: {changed} variables de FSM del dueño anterior");
            }
        }
    }

    private static int ApplyHandoverVars(Enemy enemy, List<FsmVarsSnapshot> list) {
        var changed = 0;
        foreach (var fsm in FsmsOf(enemy)) {
            var variables = fsm?.FsmVariables;
            if (variables == null) {
                continue;
            }

            var key = EnemyFrame.Handover.ClipName(HandoverKey(fsm));
            foreach (var snapshot in list) {
                if (snapshot.Key != key) {
                    continue;
                }

                var ints = variables.IntVariables;
                foreach (var pair in snapshot.Ints) {
                    if (pair.Key < ints.Length && ints[pair.Key].Value != pair.Value) {
                        ints[pair.Key].Value = pair.Value;
                        changed++;
                    }
                }

                var bools = variables.BoolVariables;
                foreach (var pair in snapshot.Bools) {
                    if (pair.Key < bools.Length && bools[pair.Key].Value != pair.Value) {
                        bools[pair.Key].Value = pair.Value;
                        changed++;
                    }
                }

                var floats = variables.FloatVariables;
                foreach (var pair in snapshot.Floats) {
                    if (pair.Key < floats.Length && !Mathf.Approximately(floats[pair.Key].Value, pair.Value)) {
                        floats[pair.Key].Value = pair.Value;
                        changed++;
                    }
                }

                break;
            }
        }

        return changed;
    }
}
