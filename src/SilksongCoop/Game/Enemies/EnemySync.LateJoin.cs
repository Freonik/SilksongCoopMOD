using System;
using System.Collections.Generic;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Quien entra tarde en una pelea de jefe o en una arena ya empezada (o terminada) en otro PC. Su copia de la sala
/// acaba de cargarse: el control de la pelea espera en su primer estado, la arena sin empezar y la música de siempre.
/// Los eventos que llegan después no lo mueven, porque solo valen desde el mismo estado. Así que al escanear la sala
/// pide el estado de la pelea a los demás de la sala, y quien la vio avanzar le manda:
/// <list type="bullet">
/// <item>el estado de cada FSM de la sala que avanzó con la pelea (el control y lo que movió el jefe): quien aún no se
/// movió salta a ese estado, así el final del jefe (su cadáver) y los eventos siguientes ya le valen;</item>
/// <item>cada arena empezada o terminada: la empezada arranca aquí, y sus enemigos ya muertos salen de su oleada para
/// que el juego, que cuenta los que quedan en cada una, avance solo hasta la oleada de ahora; la terminada queda como
/// al cargar una sala con la arena hecha (puertas abiertas, sin oleadas);</item>
/// <item>la última música y mezcla de audio que puso el jefe, si sigue vivo.</item>
/// </list>
/// No se repiten el título ni el rugido: eso es del principio de la pelea.
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Pedir el estado de una pelea, o mandarlo (a la sala).</summary>
    public const MessageType FightSyncMessage = (MessageType) 74;

    private const byte FightRequest = 0;
    private const byte FightState = 1;

    /// <summary>Lo más que va en un mensaje de cada cosa (FSM, arenas, acciones de audio).</summary>
    private const int MaxFightEntries = 32;

    private const byte BattleFlagStarted = 1;
    private const byte BattleFlagCompleted = 2;

    /// <summary>Acciones de audio de un jefe que se repiten a quien entra tarde.</summary>
    private static readonly string[] StickyAudioActions = { "ApplyMusicCue", "TransitionToAudioSnapshot" };

    /// <summary>Lo que hace el juego al cargar una sala con la arena ya hecha (puertas abiertas, sin oleadas).</summary>
    private static readonly System.Reflection.MethodInfo BattleCompletedMethod =
        AccessTools.Method(typeof(BattleScene), "BattleCompleted");

    /// <summary>FSM de la sala que avanzaron con la pelea (con un evento que se repite en los demás PC).</summary>
    private readonly HashSet<Fsm> _fightMoved = new();

    /// <summary>La última acción de audio de cada tipo que hizo un jefe (aquí o con su marioneta).</summary>
    private readonly Dictionary<string, EnemyFrame.RoomEvent> _stickyAudio = new(StringComparer.Ordinal);

    private int _lateJoins;

    /// <summary>Al escanear la sala: si hay pelea de jefe o arena y alguien más en la sala, se pide cómo va.</summary>
    private void RequestFightState() {
        if (_session == null || !_session.CanSend || (_bossControls.Count == 0 && _battles.Count == 0)) {
            return;
        }

        var others = false;
        foreach (var player in _session.Players) {
            others |= !player.IsLocal && player.Scene == _scene;
        }

        if (!others) {
            return;
        }

        Log.Info($"Pelea de {_scene}: se pregunta a la sala cómo va");
        var writer = _session.Begin(FightSyncMessage);
        writer.WriteByte(FightRequest);
        writer.WriteUShort(_sceneHash);
        _session.End();
    }

    /// <summary>Una FSM de la sala avanzó con la pelea (aquí o por un evento de otro PC).</summary>
    private void MarkFightMoved(Fsm fsm) {
        if (fsm != null) {
            _fightMoved.Add(fsm);
        }
    }

    /// <summary>Apunta la última acción de audio de un jefe, para repetírsela a quien entre tarde.</summary>
    private void RememberAudio(FsmStateAction action, EnemyFrame.RoomEventKind kind, uint enemyId, string state,
        string fsmName, byte index) {
        var type = action.GetType().Name;
        if (kind != EnemyFrame.RoomEventKind.Action || Array.IndexOf(StickyAudioActions, type) < 0) {
            return;
        }

        _stickyAudio[type] = new EnemyFrame.RoomEvent {
            SceneHash = _sceneHash, Kind = kind, FsmId = enemyId, FromState = state, Event = fsmName, ActionIndex = index
        };
    }

    private void OnFightSync(SessionPlayer from, PacketReader reader) {
        if (from == null) {
            return;
        }

        var kind = reader.ReadByte();
        var sceneHash = reader.ReadUShort();
        if (!InMyScene(from, sceneHash)) {
            return;
        }

        if (kind == FightRequest) {
            SendFightState(from);
        } else if (kind == FightState) {
            ApplyFightState(from, reader);
        }
    }

    private void SendFightState(SessionPlayer asker) {
        if (_session == null || !_session.CanSend) {
            return;
        }

        var fsms = new List<KeyValuePair<uint, string>>();
        foreach (var fsm in _fightMoved) {
            if (fsms.Count < MaxFightEntries && _roomFsmIds.TryGetValue(fsm, out var id) && fsm.ActiveStateName != null) {
                fsms.Add(new KeyValuePair<uint, string>(id, fsm.ActiveStateName));
            }
        }

        var battles = new List<KeyValuePair<uint, byte>>();
        foreach (var pair in _battles) {
            var battle = pair.Value;
            if (battle == null || battles.Count >= MaxFightEntries) {
                continue;
            }

            var flags = (byte) ((BattleStarted(battle) ? BattleFlagStarted : 0) |
                                (BattleCompleted(battle) ? BattleFlagCompleted : 0));
            if (flags != 0) {
                battles.Add(new KeyValuePair<uint, byte>(pair.Key, flags));
            }
        }

        var audio = new List<EnemyFrame.RoomEvent>();
        foreach (var action in _stickyAudio.Values) {
            if (_enemies.TryGetValue(action.FsmId, out var boss) && !boss.Dead) {
                audio.Add(action);
            }
        }

        if (fsms.Count == 0 && battles.Count == 0) {
            return;
        }

        Log.Info($"Pelea de {_scene} para {asker.Id}: {fsms.Count} FSM, {battles.Count} arenas, {audio.Count} de audio");
        var writer = _session.Begin(FightSyncMessage);
        writer.WriteByte(FightState);
        writer.WriteUShort(_sceneHash);
        writer.WriteByte((byte) fsms.Count);
        foreach (var pair in fsms) {
            writer.WriteUInt(pair.Key);
            writer.WriteString(EnemyFrame.Handover.ClipName(pair.Value));
        }

        writer.WriteByte((byte) battles.Count);
        foreach (var pair in battles) {
            writer.WriteUInt(pair.Key);
            writer.WriteByte(pair.Value);
        }

        writer.WriteByte((byte) audio.Count);
        foreach (var action in audio) {
            writer.WriteUInt(action.FsmId);
            writer.WriteString(EnemyFrame.Handover.ClipName(action.Event));
            writer.WriteString(EnemyFrame.Handover.ClipName(action.FromState));
            writer.WriteByte(action.ActionIndex);
        }

        _session.End();
    }

    private void ApplyFightState(SessionPlayer from, PacketReader reader) {
        var fsmCount = reader.ReadByte();
        if (fsmCount > MaxFightEntries) {
            return;
        }

        var fsms = new List<KeyValuePair<uint, string>>();
        for (var i = 0; i < fsmCount; i++) {
            var id = reader.ReadUInt();
            fsms.Add(new KeyValuePair<uint, string>(id, reader.ReadName(EnemyFrame.MaxNameBytes)));
        }

        var battleCount = reader.ReadByte();
        if (battleCount > MaxFightEntries) {
            return;
        }

        var battles = new List<KeyValuePair<uint, byte>>();
        for (var i = 0; i < battleCount; i++) {
            var id = reader.ReadUInt();
            battles.Add(new KeyValuePair<uint, byte>(id, reader.ReadByte()));
        }

        var audioCount = reader.ReadByte();
        if (audioCount > MaxFightEntries) {
            return;
        }

        var audio = new List<EnemyFrame.RoomEvent>();
        for (var i = 0; i < audioCount; i++) {
            var action = new EnemyFrame.RoomEvent { Kind = EnemyFrame.RoomEventKind.Action, FsmId = reader.ReadUInt() };
            action.Event = reader.ReadName(EnemyFrame.MaxNameBytes);
            action.FromState = reader.ReadName(EnemyFrame.MaxNameBytes);
            action.ActionIndex = reader.ReadByte();
            if (action.Event.Length > 0 && action.FromState.Length > 0 && action.ActionIndex < EnemyFrame.MaxStateActions) {
                audio.Add(action);
            }
        }

        var caughtUp = false;
        foreach (var pair in battles) {
            caughtUp |= CatchUpBattle(from, pair.Key, pair.Value);
        }

        var jumped = 0;
        foreach (var pair in fsms) {
            jumped += JumpRoomFsm(from, pair.Key, pair.Value) ? 1 : 0;
        }

        if (jumped == 0 && !caughtUp) {
            return;
        }

        _lateJoins++;
        // La música del jefe después de la sala, como en la pelea: el control la empieza y el jefe pone su música después
        _applyingRoomEvent = true;
        try {
            foreach (var action in audio) {
                ApplyAction(from, action);
            }
        } catch (Exception e) {
            Log.Warn($"Audio del jefe para quien entra tarde: {e.Message}");
        } finally {
            _applyingRoomEvent = false;
        }
    }

    /// <summary>Pone una FSM de la sala en el estado que tiene en otro PC, si aquí aún no avanzó con la pelea.</summary>
    private bool JumpRoomFsm(SessionPlayer from, uint id, string state) {
        if (!_roomFsms.TryGetValue(id, out var fsm) || fsm == null || fsm.Fsm == null || _fightMoved.Contains(fsm.Fsm) ||
            fsm.ActiveStateName == state || fsm.Fsm.GetState(state) == null) {
            return false;
        }

        var previous = fsm.ActiveStateName;
        _applyingRoomEvent = true;
        try {
            fsm.SetState(state);
            MarkFightMoved(fsm.Fsm);
            Log.Info($"Entra tarde: {fsm.name}/{fsm.FsmName} pasa de {previous} a {state}, como en el PC de {from.Id}");
            return true;
        } catch (Exception e) {
            Log.Error($"Poner {fsm.name}/{fsm.FsmName} en {state}", e);
            return false;
        } finally {
            _applyingRoomEvent = false;
        }
    }

    /// <summary>Una arena empezada o terminada en otro PC, en este que entra tarde.</summary>
    private bool CatchUpBattle(SessionPlayer from, uint id, byte flags) {
        if (!_battles.TryGetValue(id, out var battle) || battle == null || BattleCompleted(battle)) {
            return false;
        }

        try {
            if ((flags & BattleFlagCompleted) != 0) {
                // Como al cargar la sala con la arena ya hecha
                BattleCompleted(battle) = true;
                BattleCompletedMethod?.Invoke(battle, null);
                Log.Info($"Entra tarde: la arena {battle.name} ya terminó en el PC de {from.Id}");
                return true;
            }

            if ((flags & BattleFlagStarted) == 0 || BattleStarted(battle) || battle.currentWave != 0) {
                return false;
            }

            // Los muertos (escondidos al entrar) salen de su oleada: el juego cuenta los hijos de cada una
            var removed = 0;
            foreach (var enemy in _enemies.Values) {
                if (enemy.Dead && enemy.Root != null && LeaveWave(enemy.Root.transform, battle)) {
                    removed++;
                }
            }

            _startingRemoteBattle = true;
            try {
                battle.StartBattle();
            } finally {
                _startingRemoteBattle = false;
            }

            _battlesJoined++;
            Log.Info($"Entra tarde: la arena {battle.name} empieza aquí, sin {removed} enemigos ya muertos");
            return true;
        } catch (Exception e) {
            Log.Error($"Poner al día la arena {battle.name}", e);
            return false;
        }
    }

    /// <summary>Saca al enemigo de su oleada (si es de esta arena), sin destruirlo.</summary>
    private static bool LeaveWave(Transform enemy, BattleScene battle) {
        for (var node = enemy; node != null && node.parent != null; node = node.parent) {
            var wave = node.parent.GetComponent<BattleWave>();
            if (wave == null) {
                continue;
            }

            if (!battle.waves.Contains(wave)) {
                return false;
            }

            node.SetParent(null, true);
            return true;
        }

        return false;
    }
}
