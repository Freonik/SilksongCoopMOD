using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.World;

/// <summary>
/// Los aros que suben por un riel al colgarse («Harpoon Ring VerticalRide»: Hang_01, Hang_08, Hang_13) igual en todas las
/// pantallas. Los mueve su FSM «ride» (con física): «SELF RING GRAB» lo hace subir y «SELF RING DETACH» bajar. Esos avisos
/// los manda la FSM «Control» del mismo aro cuando la Hornet de ese PC se engancha o se suelta, así que en el PC del
/// compañero el aro se quedaba abajo y la marioneta subía sola.
/// <list type="bullet">
/// <item>Cada enganche o suelta de la Hornet de este PC se avisa a la sala; los demás mandan el mismo evento a su «ride».</item>
/// <item>Al llegar arriba, «ride» le manda «RING DROP IMPACT» a la Hornet: en los demás PC esa acción se apaga, salvo que
/// su Hornet también cuelgue de ese aro.</item>
/// <item>Si la Hornet de este PC sigue colgada, la suelta del compañero no baja el aro, y al revés.</item>
/// </list>
/// </summary>
internal sealed class RingRideSync {
    /// <summary>Alguien se engancha o se suelta de un aro que sube por un riel (PC → su sala).</summary>
    public const MessageType Message = (MessageType) 126;

    private const string RideFsm = "ride";
    private const string ControlFsm = "Control";
    private const string GrabEvent = "SELF RING GRAB";
    private const string DetachEvent = "SELF RING DETACH";
    private const string TopState = "Top";
    private const string HeroImpactEvent = "RING DROP IMPACT";

    private const int MaxPathBytes = 400;
    private const int MaxSceneBytes = 96;

    private static RingRideSync _active;
    private static bool _applying;
    private static int _sent;
    private static int _applied;

    /// <summary>Aros («ride») con algún compañero colgado en su PC, y quiénes (por id de jugador).</summary>
    private static readonly Dictionary<Fsm, HashSet<ushort>> RemoteRiders = new();

    private GameSession _session;

    static RingRideSync() {
        MessageRoutes.Register(Message, Route.SameScene, reliable: true);
        RoomIndex.Track<PlayMakerFSM>();
    }

    public static void Install(Harmony harmony) {
        // Todos los eventos acaban aquí: «Control» manda los suyos a «ride» por el objeto, sin pasar por Fsm.Event(FsmEvent)
        var process = AccessTools.Method(typeof(Fsm), "ProcessEvent") ??
                      AccessTools.Method(typeof(Fsm), nameof(Fsm.Event), new[] { typeof(FsmEvent) });
        if (process == null) {
            Log.Warn("Aros que suben por un riel: no se encontró Fsm.ProcessEvent; cada PC moverá el suyo");
            return;
        }

        harmony.Patch(process, prefix: new HarmonyMethod(typeof(RingRideSync), nameof(EventPrefix)));
        Log.Info("Aros que suben por un riel compartidos en la sala");
    }

    public void Attach(GameSession session) {
        _session = session;
        _active = this;
        _sent = _applied = 0;
        RemoteRiders.Clear();
        session.On(Message, OnMessage);
        session.PlayerLeft += OnPlayerLeft;
        session.PlayerSceneChanged += OnPlayerSceneChanged;
    }

    public void Detach() {
        if (_session != null) {
            _session.On(Message, null);
            _session.PlayerLeft -= OnPlayerLeft;
            _session.PlayerSceneChanged -= OnPlayerSceneChanged;
        }

        if (_active == this) {
            _active = null;
        }

        _session = null;
        _applying = false;
        RemoteRiders.Clear();
    }

    /// <summary>Contadores para la orden de pruebas.</summary>
    public static string Describe() => $"aros con riel: enviados={_sent} repetidos={_applied} compañeros colgados={RemoteRiders.Count}";

    /// <summary>Un enganche o suelta de la Hornet de este PC llega a la FSM «ride» (<c>Fsm.ProcessEvent</c>): se avisa a la sala.</summary>
    /// <returns>False si la suelta de este PC no debe bajar el aro (un compañero sigue colgado).</returns>
    /// <remarks>El evento es el primer argumento (<c>__0</c>, como <c>object</c>: vale para ProcessEvent y para Event) sin el
    /// array de argumentos que Harmony reservaría en cada evento de cada FSM del juego.</remarks>
    private static bool EventPrefix(Fsm __instance, object __0) {
        if (_applying || __instance == null || __instance.Name != RideFsm || __0 is not FsmEvent fsmEvent) {
            return true;
        }

        var name = fsmEvent.Name;
        var grab = name == GrabEvent;
        if (!grab && name != DetachEvent) {
            return true;
        }

        var sync = _active;
        try {
            if (grab) {
                // La Hornet de este PC cuelga de este aro: al llegar arriba, el aviso va a ella
                SetHeroImpact(__instance, true);
            }

            sync?.Send(__instance, grab);
            if (!grab && RemoteRiders.ContainsKey(__instance)) {
                // El compañero sigue colgado en su PC: el aro se queda arriba, como allí
                return false;
            }
        } catch (Exception e) {
            Log.Warn($"Aros que suben por un riel: {e.GetType().Name}: {e.Message}");
        }

        return true;
    }

    private void Send(Fsm ride, bool grab) {
        var go = ride.GameObject;
        if (_session == null || !_session.CanSend || go == null || Coop.IsMirrorCopy(go.transform)) {
            return;
        }

        var scene = LootSeeds.SceneName();
        var path = LootSeeds.RoomPath(go.transform);
        if (scene.Length == 0 || path.Length == 0 || Encoding.UTF8.GetByteCount(scene) > MaxSceneBytes ||
            Encoding.UTF8.GetByteCount(path) > MaxPathBytes) {
            return;
        }

        var writer = _session.Begin(Message);
        writer.WriteString(scene);
        writer.WriteString(path);
        writer.WriteBool(grab);
        _session.End();
        _sent++;
        Log.Info($"{scene}/{go.name}: aro con riel, Hornet {(grab ? "se engancha" : "se suelta")} aquí; se repite en la sala");
    }

    private void OnMessage(SessionPlayer from, PacketReader reader) {
        var scene = reader.ReadString(MaxSceneBytes);
        var path = reader.ReadString(MaxPathBytes);
        var grab = reader.ReadBool();
        if (from == null || from.IsLocal || path.Length == 0 || scene != LootSeeds.SceneName()) {
            return;
        }

        var ride = Find(path, out var control);
        if (ride == null) {
            return;
        }

        _applying = true;
        try {
            var localOn = control != null && control.FsmVariables.FindFsmBool("Is Connected") is { Value: true };
            if (grab) {
                if (!RemoteRiders.TryGetValue(ride.Fsm, out var riders)) {
                    riders = new HashSet<ushort>();
                    RemoteRiders[ride.Fsm] = riders;
                }

                riders.Add(from.Id);
                if (!localOn) {
                    SetHeroImpact(ride.Fsm, false);
                }

                ride.SendEvent(GrabEvent);
            } else {
                // El aro solo baja cuando no queda nadie colgado (ni aquí ni otro compañero)
                var remaining = RemoveRider(ride.Fsm, from.Id);
                if (!localOn && remaining == 0) {
                    ride.SendEvent(DetachEvent);
                }
            }

            _applied++;
            Log.Info($"Aro con riel {ride.gameObject.name}: {(grab ? "sube" : "baja")} como en el PC de {from.Id}" +
                     (localOn ? " (Hornet de este PC colgada)" : string.Empty));
        } catch (Exception e) {
            Log.Warn($"Aro con riel {path}: no se pudo repetir ({e.GetType().Name}: {e.Message})");
        } finally {
            _applying = false;
        }
    }

    /// <summary>Quita a un jugador de los que cuelgan de un aro y devuelve cuántos quedan.</summary>
    private static int RemoveRider(Fsm ride, ushort id) {
        if (!RemoteRiders.TryGetValue(ride, out var riders)) {
            return 0;
        }

        riders.Remove(id);
        if (riders.Count == 0) {
            RemoteRiders.Remove(ride);
        }

        return riders.Count;
    }

    private void OnPlayerLeft(SessionPlayer player) => ReleaseRidersOf(player);

    private void OnPlayerSceneChanged(SessionPlayer player) {
        if (player == null) {
            return;
        }

        if (player.IsLocal) {
            // Sala nueva en este PC: los aros de la anterior ya no existen
            RemoteRiders.Clear();
            return;
        }

        if (player.Scene != _session?.LocalPlayer?.Scene) {
            ReleaseRidersOf(player);
        }
    }

    /// <summary>Un compañero se fue o cambió de sala colgado: nadie manda su suelta, así que se baja el aro aquí si no queda nadie.</summary>
    private void ReleaseRidersOf(SessionPlayer player) {
        if (player == null || player.IsLocal || RemoteRiders.Count == 0) {
            return;
        }

        List<Fsm> held = null;
        foreach (var pair in RemoteRiders) {
            if (pair.Value.Contains(player.Id)) {
                (held ??= new List<Fsm>()).Add(pair.Key);
            }
        }

        if (held == null) {
            return;
        }

        foreach (var fsm in held) {
            var remaining = RemoveRider(fsm, player.Id);
            var ride = fsm.FsmComponent;
            if (remaining > 0 || ride == null) {
                continue;
            }

            var localOn = false;
            foreach (var other in ride.GetComponents<PlayMakerFSM>()) {
                if (other != null && other.FsmName == ControlFsm && other.FsmVariables.FindFsmBool("Is Connected") is { Value: true }) {
                    localOn = true;
                }
            }

            if (localOn) {
                continue;
            }

            _applying = true;
            try {
                ride.SendEvent(DetachEvent);
                Log.Info($"Aro con riel {ride.gameObject.name}: baja porque {player.Id} se fue o cambió de sala colgado");
            } catch (Exception e) {
                Log.Warn($"Aro con riel: no se pudo bajar tras irse {player.Id} ({e.GetType().Name}: {e.Message})");
            } finally {
                _applying = false;
            }
        }
    }

    /// <summary>Enciende o apaga, en el estado «Top» de «ride», la acción que le manda «RING DROP IMPACT» a Hornet.</summary>
    private static void SetHeroImpact(Fsm ride, bool enabled) {
        var top = ride.GetState(TopState);
        if (top?.Actions == null) {
            return;
        }

        foreach (var action in top.Actions) {
            if (action != null && SendsHeroImpact(action)) {
                action.Enabled = enabled;
            }
        }
    }

    private static readonly Dictionary<Type, FieldInfo> EventFields = new();

    private static bool SendsHeroImpact(FsmStateAction action) {
        var type = action.GetType();
        if (!EventFields.TryGetValue(type, out var field)) {
            field = AccessTools.Field(type, "sendEvent");
            EventFields[type] = field;
        }

        return field?.GetValue(action) switch {
            FsmString text => text.Value == HeroImpactEvent,
            FsmEvent ev => ev.Name == HeroImpactEvent,
            string text => text == HeroImpactEvent,
            _ => false,
        };
    }

    private static readonly List<PlayMakerFSM> FindFound = new();

    private static PlayMakerFSM Find(string path, out PlayMakerFSM control) {
        control = null;
        foreach (var fsm in RoomIndex.ActiveNow(FindFound)) {
            if (fsm == null || fsm.FsmName != RideFsm || Coop.IsMirrorCopy(fsm.transform) || LootSeeds.RoomPath(fsm.transform) != path) {
                continue;
            }

            foreach (var other in fsm.GetComponents<PlayMakerFSM>()) {
                if (other != null && other.FsmName == ControlFsm) {
                    control = other;
                }
            }

            return fsm;
        }

        return null;
    }
}
