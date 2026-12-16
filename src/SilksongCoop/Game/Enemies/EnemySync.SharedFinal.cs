using System;
using System.Collections.Generic;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Finales de jefe con una prueba de Hornet: el Fantasma acaba con un choque de agujas. Su FSM toma a Hornet, hace la
/// escena y en «Parry Ready» espera el parry del jugador. Si llega, lo remata y da la habilidad; si no, «Fail Hit» y el
/// jefe vuelve a pelear con algo de vida. Antes solo lo vivía el PC que lo movía: en los demás la marioneta seguía
/// peleando sin final y nadie más recibía la habilidad. Ahora todos ven la escena y hacen el parry:
/// <list type="bullet">
/// <item>Cuando el dueño entra en el estado de inicio, cada PC de la sala suelta su marioneta y sigue el final desde
/// ahí, cada uno con su Hornet.</item>
/// <item>El parry de cada PC espera al de los demás, aunque su propia ventana termine. El remate sale cuando todos lo
/// hicieron.</item>
/// <item>Si alguno no llega a tiempo, falla para todos: cada PC hace «Fail Hit» y, al salir de él, los que no lo mueven
/// vuelven a tener la marioneta del dueño.</item>
/// </list>
/// Fases del aviso (<see cref="EnemyFrame.RoomEventKind.SharedFinal"/>, en el byte de acción): 0 empieza, 1 este
/// jugador hizo el parry, 2 este jugador falló.
/// </summary>
internal sealed partial class EnemySync {
    private sealed class SharedFinalSpec {
        /// <summary>Estado de la FSM principal en que empieza la escena.</summary>
        public string Start;

        /// <summary>Estado que espera la prueba del jugador (el parry).</summary>
        public string Wait;

        /// <summary>Estado al que lleva fallarla.</summary>
        public string Fail;
    }

    private static readonly SharedFinalSpec[] SharedFinals = {
        // El Fantasma (Organ_01): choque de agujas, parry en «Parry Ready»
        new() { Start = "Final Parry", Wait = "Parry Ready", Fail = "Fail Hit" }
    };

    private const byte SharedStart = 0;
    private const byte SharedPressed = 1;
    private const byte SharedFailed = 2;

    /// <summary>Si nadie resuelve la prueba en este tiempo, se da por fallada (un aviso perdido no deja el final colgado).</summary>
    private const float SharedFinalTimeout = 40f;

    private sealed class SharedFinalRun {
        public Enemy Enemy;
        public SharedFinalSpec Spec;
        public readonly HashSet<ushort> Players = new();
        public readonly HashSet<ushort> Pressed = new();

        /// <summary>El parry de este PC, retenido hasta que lo hagan todos.</summary>
        public FsmEvent Held;

        /// <summary>La ventana de este PC terminó con su parry ya hecho: sigue esperando a los demás.</summary>
        public bool HeldPastWindow;

        public bool Succeeded;
        public bool Failed;
        public bool SawFail;
        public float Started;
        public float ResolvedAt;
    }

    private SharedFinalRun _shared;

    /// <summary>
    /// Un inicio que llegó antes de que este PC registrara al jefe (la búsqueda de la sala sin terminar): se reintenta
    /// unos segundos en vez de perderlo, que dejaba a este PC sin escena y a los demás esperando su parry.
    /// </summary>
    private sealed class PendingSharedStart {
        public ushort From;
        public uint FsmId;
        public string State;
        public string Fsm;
        public string Scene;
        public float Received;

        /// <summary>Hasta cuándo se espera el registro; mientras la sala no está buscada, sin plazo (empieza al terminar).</summary>
        public float Until;
    }

    private const float SharedStartRetrySeconds = 8f;
    private PendingSharedStart _pendingSharedStart;
    private readonly EnemyFrame.RoomEvent _pendingSharedEvent = new();

    /// <summary>
    /// Si el enemigo está en un final compartido que no falló (en curso o ya con el remate): no se le cambia quién lo
    /// mueve ni se vuelve marioneta, porque aquí lo mueve la FSM de este PC con su Hornet.
    /// </summary>
    private bool InSharedFinal(Enemy enemy) => _shared is { Failed: false } run && run.Enemy == enemy;

    /// <summary>Tras fallar, lo que se deja correr al estado de fallo antes de devolver la marioneta al dueño.</summary>
    private const float FailSettleSeconds = 0.3f;

    /// <summary>
    /// Al devolver la marioneta tras fallar: la escena tomó a la Hornet de este PC y congeló el tiempo. El estado de fallo
    /// lo devuelve, pero si algo quedó a medias (lo que sigue lo hacía la FSM, ya apagada), aquí se suelta.
    /// </summary>
    private static void FreeLocalHero() {
        try {
            var hero = HeroController.instance;
            // Una Hornet caída (revivir) sigue sin mando: devolvérselo la dejaba moverse tendida (como en Claims y Grabs)
            if (hero != null && hero.controlReqlinquished && !World.BenchSeat.LocalSitting() && !Features.Revive.LocalDowned) {
                hero.RegainControl();
                hero.StartAnimationControl();
                Log.Info("Tras el parry fallado, Hornet recupera el mando");
            }

            if (Time.timeScale > 0.01f && Time.timeScale < 0.99f) {
                Time.timeScale = 1f;
            }
        } catch (Exception e) {
            Log.Warn($"Devolver el mando tras el parry: {e.Message}");
        }
    }

    private static void InstallSharedFinals(Harmony harmony) {
        var process = AccessTools.Method(typeof(Fsm), "ProcessEvent") ??
                      AccessTools.Method(typeof(Fsm), nameof(Fsm.Event), new[] { typeof(FsmEvent) });
        if (process == null) {
            Log.Error("No se encontró Fsm.ProcessEvent ni Fsm.Event: los finales con parry solo los hará quien mueve al jefe");
            return;
        }

        harmony.Patch(process, prefix: new HarmonyMethod(typeof(EnemySync), nameof(SharedFinalPrefix)));
    }

    private static SharedFinalSpec SharedSpecFor(string state) {
        foreach (var spec in SharedFinals) {
            if (spec.Start == state) {
                return spec;
            }
        }

        return null;
    }

    private void FillSharedPlayers(SharedFinalRun run) {
        foreach (var player in _session.Players) {
            // Como en el reparto: un caído o con la pausa no puede hacer el parry y no se le espera
            if (player.Scene == _scene && Eligible(player.Id)) {
                run.Players.Add(player.Id);
            }
        }
    }

    /// <summary>Cada frame: el dueño lo empieza; todos lo cierran cuando termina o se cuelga.</summary>
    private void UpdateSharedFinal() {
        if (_session == null) {
            return;
        }

        var now = Time.unscaledTime;
        RetryPendingSharedStart(now);
        if (_shared == null) {
            foreach (var enemy in _enemies.Values) {
                if (enemy.Puppet || enemy.Dead || enemy.Controller != _session.LocalId || enemy.MainFsm == null ||
                    !enemy.MainFsm.enabled || SharedSpecFor(enemy.MainFsm.ActiveStateName) is not { } spec) {
                    continue;
                }

                var run = new SharedFinalRun { Enemy = enemy, Spec = spec, Started = now };
                FillSharedPlayers(run);
                // Quien lo mueve hace la escena con su Hornet aunque los avisos lo vean caído: cuenta siempre
                run.Players.Add(_session.LocalId);
                if (run.Players.Count <= 1) {
                    // Solo en la sala: el final de siempre
                    return;
                }

                _shared = run;
                Log.Info($"{enemy.Root.name} entra en {spec.Start}: todos ven la escena y el remate espera el parry de {run.Players.Count} jugadores");
                SendShared(run, SharedStart);
                return;
            }

            return;
        }

        var current = _shared;
        var boss = current.Enemy;
        if (boss.Root == null || boss.MainFsm == null) {
            // Se cortó a medias: la escena pudo dejar a la Hornet sin mando
            if (!current.Succeeded) {
                FreeLocalHero();
            }

            _shared = null;
            return;
        }

        var state = boss.MainFsm.ActiveStateName;
        if (current.Failed) {
            // El estado de fallo dura un frame (sus acciones son instantáneas): en cuanto pasó, la marioneta vuelve al
            // dueño; antes se esperaba a verlo y el jefe seguía peleando por su cuenta aquí unos segundos
            if (state == current.Spec.Fail) {
                current.SawFail = true;
            } else if (current.SawFail || now - current.ResolvedAt > FailSettleSeconds) {
                if (boss.Controller != _session.LocalId && !boss.Puppet && !boss.Dead) {
                    MakePuppet(boss);
                    Log.Info($"{boss.Root.name}: tras fallar el parry vuelve a moverlo el PC de {boss.Controller}");
                }

                // También en quien lo mueve: si el estado de fallo no llegó a correr, la Hornet seguía sin mando
                FreeLocalHero();
                _shared = null;
            }

            return;
        }

        if (current.Succeeded) {
            if (boss.Dead || now - current.ResolvedAt > 60f) {
                // Sigue vivo pasado el plazo: si ya no le toca a este PC, vuelve a ser marioneta (mientras duraba el final
                // no se le cambiaba)
                if (!boss.Dead && boss.Controller != _session.LocalId && !boss.Puppet) {
                    MakePuppet(boss);
                }

                _shared = null;
            }

            return;
        }

        // Si quien faltaba se fue de la sala, ya no se le espera
        ReleaseIfAllPressed(current);
        if (current.Succeeded) {
            return;
        }

        if (now - current.Started > SharedFinalTimeout) {
            Log.Warn($"{boss.Root.name}: el parry compartido no se resolvió en {SharedFinalTimeout:0} s; se da por fallado");
            FailShared(current, true);
            Notice.Info(Lang.T("El parry no llegó de todos: el jefe sigue", "Not everyone parried: the boss fights on"), 4f);
        }
    }

    private void KeepPendingSharedStart(SessionPlayer from, EnemyFrame.RoomEvent received, bool scanned) {
        var now = Time.unscaledTime;
        _pendingSharedStart = new PendingSharedStart {
            From = from.Id, FsmId = received.FsmId, State = received.FromState, Fsm = received.Event, Scene = _scene,
            Received = now, Until = scanned ? now + SharedStartRetrySeconds : float.MaxValue
        };
    }

    /// <summary>Un aviso que no se aplicó por llegar con la sala aún sin buscar: si es un inicio de final compartido, se guarda.</summary>
    private void KeepEarlySharedStart(SessionPlayer from, EnemyFrame.RoomEvent received) {
        if (from == null || received.Kind != EnemyFrame.RoomEventKind.SharedFinal || _scanned || _scene.Length == 0 ||
            received.SceneHash != _sceneHash || from.Scene != _scene) {
            return;
        }

        if (received.ActionIndex == SharedStart) {
            KeepPendingSharedStart(from, received, false);
        } else if (received.ActionIndex == SharedFailed && _pendingSharedStart?.FsmId == received.FsmId) {
            _pendingSharedStart = null;
        }
    }

    private void RetryPendingSharedStart(float now) {
        var pending = _pendingSharedStart;
        if (pending == null) {
            return;
        }

        if (pending.Until == float.MaxValue) {
            // La sala ya está buscada (esto solo corre entonces): desde ahora cuenta el plazo
            pending.Until = now + SharedStartRetrySeconds;
        }

        // Tras el tiempo máximo del final, quien lo empezó ya lo dio por fallado
        if (now > pending.Until || now - pending.Received > SharedFinalTimeout || pending.Scene != _scene ||
            !_session.TryGetPlayer(pending.From, out var from) || from.Scene != _scene) {
            _pendingSharedStart = null;
            return;
        }

        if (!_enemies.ContainsKey(pending.FsmId)) {
            return;
        }

        _pendingSharedStart = null;
        var received = _pendingSharedEvent;
        received.Kind = EnemyFrame.RoomEventKind.SharedFinal;
        received.FsmId = pending.FsmId;
        received.FromState = pending.State;
        received.Event = pending.Fsm;
        received.ActionIndex = SharedStart;
        Log.Info($"Final compartido del PC de {pending.From}: el jefe ya está registrado; empieza aquí con retraso");
        var applying = _applyingRoomEvent;
        _applyingRoomEvent = true;
        try {
            ApplySharedFinal(from, received);
        } finally {
            _applyingRoomEvent = applying;
        }
    }

    /// <summary>Un aviso del final compartido de otro PC.</summary>
    private void ApplySharedFinal(SessionPlayer from, EnemyFrame.RoomEvent received) {
        if (!_enemies.ContainsKey(received.FsmId)) {
            if (received.ActionIndex == SharedStart) {
                // Aún sin registrar: se guarda y se reintenta
                KeepPendingSharedStart(from, received, true);
            } else if (received.ActionIndex == SharedFailed && _pendingSharedStart?.FsmId == received.FsmId) {
                // Ya falló antes de que llegara a empezar aquí
                _pendingSharedStart = null;
            }

            return;
        }

        if (!_enemies.TryGetValue(received.FsmId, out var enemy) || enemy.Root == null || enemy.Dead || enemy.MainFsm == null ||
            enemy.MainFsm.FsmName != received.Event) {
            return;
        }

        switch (received.ActionIndex) {
            case SharedStart: {
                var spec = SharedSpecFor(received.FromState);
                if (spec == null || _shared != null && _shared.Enemy == enemy && !_shared.Failed) {
                    return;
                }

                if (!Eligible(_session.LocalId)) {
                    // Caída o con la pausa: no puede hacer el parry; los demás tampoco la cuentan (FillSharedPlayers) y
                    // aquí sigue la marioneta del dueño
                    Log.Info($"{enemy.Root.name}: escena de {spec.Start} en el PC de {from.Id}, pero estoy caída o en pausa; no me uno");
                    return;
                }

                var run = new SharedFinalRun { Enemy = enemy, Spec = spec, Started = Time.unscaledTime };
                FillSharedPlayers(run);
                _shared = run;
                if (enemy.Puppet) {
                    TakeControl(enemy, null, $"escena del final con mi Hornet, como en el PC de {from.Id}");
                }

                try {
                    if (enemy.MainFsm.ActiveStateName != spec.Start) {
                        enemy.MainFsm.SetState(spec.Start);
                    }

                    Log.Info($"{enemy.Root.name}: escena de {spec.Start} aquí también; el remate espera el parry de {run.Players.Count} jugadores");
                } catch (Exception e) {
                    Log.Warn($"Final compartido de {enemy.Path}: no pudo ir a {spec.Start} ({e.Message})");
                }

                return;
            }

            case SharedPressed: {
                var run = _shared;
                if (run == null || run.Enemy != enemy || run.Failed || run.Succeeded) {
                    return;
                }

                run.Pressed.Add(from.Id);
                Log.Info($"{enemy.Root.name}: el jugador {from.Id} hizo el parry ({run.Pressed.Count}/{run.Players.Count})");
                ReleaseIfAllPressed(run);
                if (!run.Succeeded) {
                    TellSharedProgress(run, from);
                }
                return;
            }

            case SharedFailed: {
                var run = _shared;
                if (run == null || run.Enemy != enemy || run.Failed || run.Succeeded) {
                    return;
                }

                Log.Info($"{enemy.Root.name}: el jugador {from.Id} no hizo el parry a tiempo; falla para todos");
                FailShared(run, false);
                Notice.Info(Lang.F("{0} no hizo el parry a tiempo: el jefe sigue", "{0} missed the parry: the boss fights on",
                    NameOf(from)), 4f);
                return;
            }
        }
    }

    private void SendShared(SharedFinalRun run, byte phase) {
        if (_session == null || !_session.CanSend) {
            return;
        }

        _writeRoomEvent.ActionIndex = phase;
        SendRoomEvent(EnemyFrame.RoomEventKind.SharedFinal, run.Enemy.Id, run.Enemy.MainFsm.ActiveStateName is { Length: > 0 } state
            ? state
            : run.Spec.Start, run.Enemy.MainFsm.FsmName);
    }

    private bool AllPressed(SharedFinalRun run) {
        foreach (var id in run.Players) {
            // Los que se fueron de la sala no cuentan
            if (!run.Pressed.Contains(id) && StillHere(id)) {
                return false;
            }
        }

        return true;
    }

    private void ReleaseIfAllPressed(SharedFinalRun run) {
        if (run.Held == null || !AllPressed(run)) {
            return;
        }

        run.Succeeded = true;
        run.ResolvedAt = Time.unscaledTime;
        var held = run.Held;
        run.Held = null;
        Log.Info($"{run.Enemy.Root.name}: todos hicieron el parry; sale el remate");
        run.Enemy.MainFsm.Fsm.Event(held);
    }

    private static string NameOf(SessionPlayer player) => player.Name.Length > 0 ? player.Name : Lang.F("jugador {0}", "player {0}", player.Id);

    /// <summary>
    /// En pantalla, para que se sepa por qué no sale el remate: quien ya hizo el parry ve a quién espera; quien aún no lo
    /// hizo, que los demás ya están (<paramref name="from"/>: quien acaba de hacerlo, o null si fui yo).
    /// </summary>
    private void TellSharedProgress(SharedFinalRun run, SessionPlayer from) {
        try {
            if (run.Pressed.Contains(_session.LocalId)) {
                var pending = new List<string>();
                foreach (var player in _session.Players) {
                    if (player.Id != _session.LocalId && run.Players.Contains(player.Id) && !run.Pressed.Contains(player.Id) &&
                        player.Scene == _scene) {
                        pending.Add(NameOf(player));
                    }
                }

                if (pending.Count > 0) {
                    Notice.Show(Lang.F("Hiciste el parry: esperando a {0}", "Parry done: waiting for {0}", string.Join(", ", pending)), 6f);
                }
            } else if (from != null) {
                Notice.Show(Lang.F("{0} ya hizo el parry: ¡te toca!", "{0} already parried: your turn!", NameOf(from)), 4f);
            }
        } catch (Exception e) {
            Log.Warn($"Aviso del parry compartido: {e.Message}");
        }
    }

    private bool StillHere(ushort id) {
        foreach (var player in _session.Players) {
            if (player.Id == id) {
                return player.Scene == _scene;
            }
        }

        return false;
    }

    /// <summary>
    /// Falla para todos: si lo falló este PC, avisa a los demás; si no lo mueve ya el propio evento de fallo, la FSM va a
    /// su estado de fallo.
    /// </summary>
    private void FailShared(SharedFinalRun run, bool tell, bool move = true) {
        run.Failed = true;
        run.Held = null;
        run.ResolvedAt = Time.unscaledTime;
        if (tell) {
            SendShared(run, SharedFailed);
        }

        if (!move) {
            return;
        }

        var fsm = run.Enemy.MainFsm;
        if (fsm == null || !fsm.enabled || fsm.ActiveStateName == run.Spec.Fail) {
            return;
        }

        try {
            fsm.SetState(run.Spec.Fail);
        } catch (Exception e) {
            Log.Warn($"Final compartido de {run.Enemy.Path}: no pudo ir a {run.Spec.Fail} ({e.Message})");
        }
    }

    /// <summary>
    /// En la FSM principal del jefe, en el estado de la prueba: el parry de este PC se retiene hasta que lo hagan todos
    /// (y avisa); el fallo pasa y falla para todos.
    /// </summary>
    private static bool SharedFinalPrefix(Fsm __instance, object[] __args) {
        var sync = _current;
        if (sync != null && sync._lateIntros.Count > 0 && sync.RedirectLateIntro(__instance, __args)) {
            // Quien entra tarde no repite la intro del jefe: va al tramo corto en el próximo frame
            return false;
        }

        if (sync != null && sync._directors.Count > 0 && sync.BlocksDirectorEvent(__instance, __args.Length > 0 && __args[0] is FsmEvent blocked ? blocked.Name : null)) {
            return false;
        }

        var run = sync?._shared;
        if (run == null || run.Failed || run.Succeeded || __args.Length == 0 || __args[0] is not FsmEvent fsmEvent ||
            run.Enemy.MainFsm == null || run.Enemy.MainFsm.Fsm != __instance || __instance.ActiveStateName != run.Spec.Wait) {
            return true;
        }

        try {
            var target = TransitionTarget(__instance, fsmEvent.Name);
            if (target == null) {
                return true;
            }

            if (target == run.Spec.Fail) {
                if (run.Held != null) {
                    // Ya hice el parry: mi ventana se acabó, pero espero a los demás, como un jefe que no empieza hasta
                    // que llegan todos. Falla solo si se acaba la ventana de otro (su aviso) o el tiempo máximo.
                    if (!run.HeldPastWindow) {
                        run.HeldPastWindow = true;
                        Log.Info($"{run.Enemy.Root.name}: mi ventana del parry terminó, pero ya lo hice; espero a los demás");
                    }

                    return false;
                }

                Log.Info($"{run.Enemy.Root.name}: no hice el parry a tiempo; falla para todos");
                sync.FailShared(run, true, false);
                Notice.Info(Lang.T("No hiciste el parry a tiempo: el jefe sigue", "You missed the parry: the boss fights on"), 4f);
                return true;
            }

            if (run.Held != null) {
                return false;
            }

            run.Pressed.Add(sync._session.LocalId);
            sync.SendShared(run, SharedPressed);
            if (sync.AllPressed(run)) {
                run.Succeeded = true;
                run.ResolvedAt = Time.unscaledTime;
                Log.Info($"{run.Enemy.Root.name}: hice el parry el último con {fsmEvent.Name} → {target}; sale el remate");
                return true;
            }

            run.Held = fsmEvent;
            Log.Info($"{run.Enemy.Root.name}: hice el parry con {fsmEvent.Name} → {target} ({run.Pressed.Count}/{run.Players.Count}); espero a los demás");
            sync.TellSharedProgress(run, null);
            return false;
        } catch (Exception e) {
            Log.Warn($"Parry compartido de {run.Enemy.Path}: {e.Message}");
            return true;
        }
    }

    /// <summary>A qué estado lleva el evento desde el estado actual (o una transición global); null si no lo mueve.</summary>
    private static string TransitionTarget(Fsm fsm, string name) {
        var state = fsm.ActiveState;
        if (state?.Transitions != null) {
            foreach (var transition in state.Transitions) {
                if (transition.EventName == name) {
                    return transition.ToState;
                }
            }
        }

        if (fsm.GlobalTransitions != null) {
            foreach (var transition in fsm.GlobalTransitions) {
                if (transition.EventName == name) {
                    return transition.ToState;
                }
            }
        }

        return null;
    }
}
