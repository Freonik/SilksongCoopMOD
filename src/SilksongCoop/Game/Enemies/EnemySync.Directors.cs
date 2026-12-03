using System;
using System.Collections.Generic;
using HarmonyLib;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Directores de jefe: FSM de la sala que llevan la pelea y les dicen a los jefes qué hacer. Los Bailarines de Engranaje
/// no deciden nada: «Dancer Control» (con su reloj, «Beat Control») elige al azar el patrón, las posiciones, el combo y
/// los peligros, y les manda AIM, GO, WINDUP… Como es de la sala, corría en cada PC con sus propios dados: un PC iba por
/// un patrón y el otro por otro, y sus efectos y peligros salían a destiempo.
/// <list type="bullet">
/// <item>Corre solo en el PC que mueve al jefe que guía: cada cambio de estado de sus FSM se avisa a la sala.</item>
/// <item>En los demás, una vez que la pelea arrancó (el primer aviso), sus FSM no avanzan solas (se descartan sus eventos)
/// y van al estado que les llega. Hasta ese aviso corren como siempre, así el disparador de la pelea vale en cualquier
/// PC.</item>
/// <item>Si el jefe cambia de PC, el nuevo vuelve a entrar en el estado de ahora y sigue desde ahí.</item>
/// <item>Al seguir un estado se repiten sus acciones, también las de azar. La que cuenta es la que elige un peligro
/// (<c>GetRandomChild</c> de «Dive Patterns», que recibe ATTACK): quien lo corre avisa de qué hijo salió (antes que del
/// estado) y quien lo sigue toma ese. Lo demás al azar solo cambia variables de las marionetas, que no corren.</item>
/// </list>
/// Se reconocen por el nombre del objeto que lleva sus FSM, padre de los jefes que guía.
/// </summary>
internal sealed partial class EnemySync {
    private static readonly string[] DirectorObjects = {
        // Bailarines de Engranaje (Cog_Dancers_boss): «Control» y «Beat Control»
        "Dancer Control"
    };

    private sealed class Director {
        public GameObject Go;
        public PlayMakerFSM[] Fsms;

        /// <summary>El jefe que guía: lo mueve el mismo PC que corre el director.</summary>
        public Enemy Lead;

        /// <summary>El último estado avisado de cada FSM (en el PC que lo corre).</summary>
        public string[] Sent;

        /// <summary>Ya llegó un estado de otro PC: aquí solo se siguen.</summary>
        public bool Following;

        /// <summary>Si en el último frame este PC lo corría.</summary>
        public bool WasLeading;
    }

    private readonly List<Director> _directors = new();

    /// <summary>Se está poniendo el estado que llegó de otro PC: ese cambio sí pasa.</summary>
    private static bool _applyingDirector;

    private int _directorStatesSent;
    private int _directorStatesApplied;

    /// <summary>Lo que eligió al azar quien corre el director: «FSM/estado» → número de hijo.</summary>
    private readonly Dictionary<string, int> _directorChoices = new();

    private static void InstallDirectors(Harmony harmony) {
        var enter = AccessTools.Method(typeof(GetRandomChild), nameof(GetRandomChild.OnEnter));
        if (enter == null) {
            Log.Warn("No se encontró GetRandomChild.OnEnter: los peligros que eligen los directores de jefe pueden salir distintos");
            return;
        }

        harmony.Patch(enter, prefix: new HarmonyMethod(typeof(EnemySync), nameof(RandomChildPrefix)),
            postfix: new HarmonyMethod(typeof(EnemySync), nameof(RandomChildPostfix)));
    }

    private Director DirectorOf(Fsm fsm) {
        if (fsm == null || _directors.Count == 0) {
            return null;
        }

        foreach (var director in _directors) {
            if (director.Go != null && fsm.GameObject == director.Go) {
                return director;
            }
        }

        return null;
    }

    private static string ChoiceKey(string fsmName, string state) => fsmName + "/" + state;

    /// <summary>Quien sigue al director: el hijo que salió en el PC que lo corre.</summary>
    private static bool RandomChildPrefix(GetRandomChild __instance) {
        var sync = _current;
        if (sync == null || sync._directors.Count == 0) {
            return true;
        }

        try {
            var fsm = __instance.Fsm;
            var director = sync.DirectorOf(fsm);
            if (director == null || !director.Following || sync.Leads(director) ||
                !sync._directorChoices.TryGetValue(ChoiceKey(fsm.Name, fsm.ActiveStateName), out var index)) {
                return true;
            }

            var parent = fsm.GetOwnerDefaultTarget(__instance.gameObject);
            if (parent == null || index >= parent.transform.childCount) {
                return true;
            }

            __instance.storeResult.Value = parent.transform.GetChild(index).gameObject;
            __instance.Finish();
            return false;
        } catch (Exception e) {
            Log.Warn($"Elección del director: {e.Message}");
            return true;
        }
    }

    /// <summary>Quien corre el director: avisa del hijo que salió.</summary>
    private static void RandomChildPostfix(GetRandomChild __instance) {
        var sync = _current;
        if (sync == null || sync._directors.Count == 0 || sync._session == null) {
            return;
        }

        try {
            var fsm = __instance.Fsm;
            var director = sync.DirectorOf(fsm);
            var chosen = __instance.storeResult.Value;
            if (director == null || !sync.Leads(director) || chosen == null || !sync._session.CanSend) {
                return;
            }

            var index = chosen.transform.GetSiblingIndex();
            if (index + 1 >= EnemyFrame.MaxStateActions) {
                return;
            }

            sync._writeRoomEvent.SceneHash = sync._sceneHash;
            sync._writeRoomEvent.Kind = EnemyFrame.RoomEventKind.Director;
            sync._writeRoomEvent.FsmId = director.Lead.Id;
            sync._writeRoomEvent.FromState = fsm.ActiveStateName;
            sync._writeRoomEvent.Event = fsm.Name;
            sync._writeRoomEvent.ActionIndex = (byte) (index + 1);
            sync._writeRoomEvent.Write(sync._session.Begin(RoomEventMessage));
            sync._session.End();
        } catch (Exception e) {
            Log.Warn($"Avisar de la elección del director: {e.Message}");
        }
    }

    private void ScanDirectors() {
        _directors.Clear();
        foreach (var enemy in _enemies.Values) {
            if (enemy.Root == null) {
                continue;
            }

            for (var t = enemy.Root.transform.parent; t != null; t = t.parent) {
                if (Array.IndexOf(DirectorObjects, t.name) < 0 || HasDirector(t.gameObject)) {
                    continue;
                }

                var fsms = t.GetComponents<PlayMakerFSM>();
                if (fsms.Length == 0) {
                    continue;
                }

                // El estado de ahora no se avisa: el primer aviso es cuando arranca (hasta ahí corren en todos)
                var sent = new string[fsms.Length];
                for (var i = 0; i < fsms.Length; i++) {
                    sent[i] = fsms[i].ActiveStateName;
                }

                _directors.Add(new Director {
                    Go = t.gameObject, Fsms = fsms, Lead = enemy, Sent = sent, WasLeading = enemy.Controller == _session?.LocalId
                });
                Log.Info($"{t.name} dirige a {enemy.Root.name}: sus {fsms.Length} FSM corren solo en el PC que lo mueve");
            }
        }
    }

    private bool HasDirector(GameObject go) {
        foreach (var director in _directors) {
            if (director.Go == go) {
                return true;
            }
        }

        return false;
    }

    private bool Leads(Director director) =>
        director.Lead.Root != null && !director.Lead.Puppet && director.Lead.Controller == _session.LocalId;

    /// <summary>Cada frame: quien lo corre avisa de sus cambios de estado; quien pasa a correrlo sigue desde ahí.</summary>
    private void UpdateDirectors() {
        if (_session == null || _directors.Count == 0) {
            return;
        }

        foreach (var director in _directors) {
            if (director.Go == null) {
                continue;
            }

            var leading = Leads(director);
            if (leading && !director.WasLeading && director.Following) {
                // Ahora lo mueve este PC: sus FSM estaban paradas siguiendo al otro; vuelven a entrar donde están
                foreach (var fsm in director.Fsms) {
                    RestartState(fsm);
                }

                Log.Info($"{director.Go.name}: ahora lo corre este PC, desde donde iba");
            }

            director.WasLeading = leading;
            if (!leading) {
                continue;
            }

            for (var i = 0; i < director.Fsms.Length; i++) {
                var fsm = director.Fsms[i];
                if (fsm == null || !fsm.enabled) {
                    continue;
                }

                var state = fsm.ActiveStateName;
                if (string.IsNullOrEmpty(state) || state == director.Sent[i]) {
                    continue;
                }

                director.Sent[i] = state;
                _directorStatesSent++;
                SendDirectorState(director, fsm, state);
            }
        }
    }

    private void SendDirectorState(Director director, PlayMakerFSM fsm, string state) {
        if (!_session.CanSend) {
            return;
        }

        // Sin registro por estado: van varios por segundo
        _writeRoomEvent.SceneHash = _sceneHash;
        _writeRoomEvent.Kind = EnemyFrame.RoomEventKind.Director;
        _writeRoomEvent.FsmId = director.Lead.Id;
        _writeRoomEvent.FromState = state;
        _writeRoomEvent.Event = fsm.FsmName;
        _writeRoomEvent.ActionIndex = 0;
        _writeRoomEvent.Write(_session.Begin(RoomEventMessage));
        _session.End();
    }

    private static void RestartState(PlayMakerFSM fsm) {
        if (fsm == null || !fsm.enabled || string.IsNullOrEmpty(fsm.ActiveStateName)) {
            return;
        }

        try {
            var state = fsm.ActiveStateName;
            _applyingDirector = true;
            fsm.Fsm.SwitchState(fsm.Fsm.GetState(state));
        } catch (Exception e) {
            Log.Warn($"Volver a entrar en {fsm.FsmName}: {e.Message}");
        } finally {
            _applyingDirector = false;
        }
    }

    /// <summary>Un estado de un director que corre otro PC.</summary>
    private void ApplyDirector(SessionPlayer from, EnemyFrame.RoomEvent received) {
        foreach (var director in _directors) {
            if (director.Lead.Id != received.FsmId || director.Go == null || Leads(director)) {
                continue;
            }

            if (received.ActionIndex > 0) {
                // Lo que salió al azar en ese estado: se usa al entrar en él
                _directorChoices[ChoiceKey(received.Event, received.FromState)] = received.ActionIndex - 1;
                return;
            }

            foreach (var fsm in director.Fsms) {
                if (fsm == null || fsm.FsmName != received.Event) {
                    continue;
                }

                if (!director.Following) {
                    director.Following = true;
                    Log.Info($"{director.Go.name}: lo corre el PC de {from.Id}; aquí sigue sus estados");
                }

                if (fsm.ActiveStateName == received.FromState || fsm.Fsm.GetState(received.FromState) == null) {
                    return;
                }

                _applyingDirector = true;
                try {
                    if (!fsm.enabled) {
                        fsm.enabled = true;
                    }

                    fsm.SetState(received.FromState);
                    _directorStatesApplied++;
                } catch (Exception e) {
                    Log.Warn($"{director.Go.name}/{fsm.FsmName} a {received.FromState}: {e.Message}");
                } finally {
                    _applyingDirector = false;
                }

                return;
            }
        }
    }

    /// <summary>En los PC que siguen a un director: sus FSM no avanzan con sus propios eventos.</summary>
    private bool BlocksDirectorEvent(Fsm fsm) {
        if (_applyingDirector) {
            return false;
        }

        foreach (var director in _directors) {
            if (!director.Following || director.Go == null || fsm.GameObject != director.Go || Leads(director)) {
                continue;
            }

            return true;
        }

        return false;
    }
}
