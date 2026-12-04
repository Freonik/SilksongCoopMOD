using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilksongCoop.Game.World;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Escenas juntos: las escenas de historia dentro de una sala (Hornet herida que se desmaya, el encuentro con los
/// chamanes, la Iglesia de los huesos, la inmersión del Abismo, el Doctor, el reto de la Cuna…) empiezan cuando Hornet
/// entra en una zona de la sala y le quitan el control. Antes cada PC la vivía por su cuenta: quien llegaba después ya no
/// la veía, porque lo hecho es del mundo y se comparte.
/// <list type="bullet">
/// <item>Al cargar la sala se buscan esas escenas: un estado que espera el aviso de una zona (<c>Trigger2dEvent</c>,
/// <c>TriggerEnterEventSubscribe</c>) y con ese aviso pasa a uno que toma el control de Hornet (<c>Take Control</c>,
/// <c>Capture Hero</c>, <c>RelinquishControl</c>…). Los bancos, los viajes y las FSM de enemigos no cuentan.</item>
/// <item>Si la dispara uno y falta alguien en la sala, no empieza: abajo a la derecha sale «Esperando a X para la escena»
/// y a quien falta, «X te espera para una escena». Los dos avisos se quedan hasta que llegan todos o hasta que quien
/// espera sale de la zona de la escena (entonces se deja de esperar; al volver a entrar, se espera otra vez).</item>
/// <item>Cuando están todos, empieza a la vez en todos los PC de la sala (a quien está lejos se le pone donde la
/// disparó el otro). Cada uno la vive con su Hornet y sus diálogos; lo que cambia en el mundo ya se comparte.</item>
/// </list>
/// El anfitrión lo puede apagar («Escenas: esperar a todos»). Sin compañeros, el juego sigue como siempre.
/// </summary>
internal sealed class SharedScenes {
    /// <summary>Una escena de la sala: empieza, se espera a alguien o se deja de esperar (jugador → todos).</summary>
    public const MessageType Message = (MessageType) 107;

    private const byte KindStart = 0;
    private const byte KindWaiting = 1;
    private const byte KindClear = 2;

    /// <summary>Cada cuánto quien espera lo vuelve a decir (y cuánto dura el aviso en los demás si deja de llegar).</summary>
    private const float WaitingRepeatSeconds = 3f;

    private const float WaitingExpireSeconds = 10f;

    /// <summary>Cuando ya están todos, un momento para que quien acaba de llegar tenga la sala lista.</summary>
    private const float AllPresentDelay = 1.5f;

    /// <summary>Lo que se guarda un «empieza» que llegó antes de tener la sala lista.</summary>
    private const float LateStartSeconds = 10f;

    /// <summary>A partir de esta distancia, a quien no estaba en la zona se le pone donde la disparó el otro.</summary>
    private const float PlaceDistance = 4f;

    private static readonly Regex CaptureName = new("take control|capture hero|disable control|capture|grab hero",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly string[] SkippedNames = { "bench", "bone beast", "door_", "tube", "caravan", "toll" };

    private sealed class Start {
        public int Id;
        public PlayMakerFSM Fsm;
        public string State;
        public string Event;
        public string Label;

        /// <summary>Las zonas de la escena (los colliders del disparador), para saber si Hornet sigue dentro.</summary>
        public Collider2D[] Zones;
    }

    private sealed class Pending {
        public Start Start;
        public float Since;
        public float AllPresentSince = -1f;
        public float NextAnnounce;

        /// <summary>Dónde estaba Hornet al dispararla (si no se encontró la zona, se mira la distancia a este punto).</summary>
        public Vector2 Origin;
    }

    private sealed class RemoteStart {
        public string Scene;
        public int Id;
        public string State;
        public string Event;
        public Vector2 Position;
        public float At;
    }

    private static SharedScenes _active;
    private static bool _firing;
    private static int _held;
    private static int _started;
    private static int _joined;

    private readonly Dictionary<Fsm, Start> _starts = new();
    private readonly Dictionary<int, Start> _byId = new();
    private readonly Dictionary<ushort, (string Scene, float At)> _waitingForMe = new();
    private GameSession _session;
    private string _scene = string.Empty;
    private string _scanned = string.Empty;
    private Pending _pending;
    private RemoteStart _lateStart;

    /// <summary>Aviso de espera que se ve ahora (para quitarlo al acabar).</summary>
    private string _noticeShown;

    static SharedScenes() {
        MessageRoutes.Register(Message, Route.Everyone, reliable: true);
    }

    public static void Install(Harmony harmony) {
        var process = AccessTools.Method(typeof(Fsm), "ProcessEvent");
        var single = AccessTools.Method(typeof(Fsm), nameof(Fsm.Event), new[] { typeof(FsmEvent) });
        var hooked = process ?? single;
        if (hooked == null) {
            Log.Error("Escenas juntos: no se encontró Fsm.ProcessEvent ni Fsm.Event; cada PC vivirá las escenas por su cuenta");
            return;
        }

        harmony.Patch(hooked, prefix: new HarmonyMethod(typeof(SharedScenes), nameof(EventPrefix)));
        Log.Info($"Escenas juntos: gancho en Fsm.{hooked.Name}");
    }

    public void Attach(GameSession session) {
        _session = session;
        _active = this;
        _starts.Clear();
        _byId.Clear();
        _waitingForMe.Clear();
        _scanned = string.Empty;
        _pending = null;
        _lateStart = null;
        session.On(Message, OnMessage);
    }

    public void Detach() {
        if (_session != null) {
            if (_pending != null) {
                SendSimple(KindClear);
            }

            _session.On(Message, null);
        }

        _session = null;
        if (_active == this) {
            _active = null;
        }

        _pending = null;
        _waitingForMe.Clear();
        ShowNotice(null);
    }

    // =====================================================================================================
    // Buscar las escenas de la sala
    // =====================================================================================================

    public void Update(string scene) {
        if (_session == null) {
            return;
        }

        if (scene != _scene) {
            if (_pending != null) {
                Log.Info($"Escenas juntos: se deja de esperar en {_scene} (cambio de sala)");
                SendSimple(KindClear);
                _pending = null;
            }

            _scene = scene;
            _starts.Clear();
            _byId.Clear();
            _scanned = string.Empty;
        }

        var gm = GameManager.instance;
        if (_scanned != _scene && _scene.Length > 0 && gm != null && HeroController.instance != null &&
            !gm.IsInSceneTransition && gm.GameState == GlobalEnums.GameState.PLAYING) {
            _scanned = _scene;
            try {
                Scan();
            } catch (Exception e) {
                Log.Error($"Escenas juntos: no se pudieron buscar las escenas de {_scene}", e);
            }

            ApplyLateStart();
        }

        UpdatePending();
        UpdateNotice();
    }

    private void Scan() {
        foreach (var fsm in UnityEngine.Object.FindObjectsByType<PlayMakerFSM>(FindObjectsInactive.Include, FindObjectsSortMode.None)) {
            if (fsm == null || fsm.Fsm == null || !InRoom(fsm.gameObject.scene.name) || Skipped(fsm)) {
                continue;
            }

            foreach (var state in fsm.FsmStates ?? Array.Empty<FsmState>()) {
                var zoneAction = state?.Transitions != null ? ZoneAction(state) : null;
                if (zoneAction == null) {
                    continue;
                }

                foreach (var transition in state.Transitions) {
                    if (transition == null || string.IsNullOrEmpty(transition.EventName) ||
                        !TakesControl(fsm.Fsm, transition.ToState, 0)) {
                        continue;
                    }

                    var path = LootSeeds.RoomPath(fsm.transform) + "|" + fsm.FsmName + "|" + state.Name + "|" + transition.EventName;
                    var start = new Start {
                        Id = LootSeeds.Fnv(path), Fsm = fsm, State = state.Name, Event = transition.EventName,
                        Label = $"{fsm.gameObject.name}/{fsm.FsmName} {state.Name} -{transition.EventName}-> {transition.ToState}",
                        Zones = ZonesOf(fsm, zoneAction)
                    };
                    if (_byId.ContainsKey(start.Id) || _starts.ContainsKey(fsm.Fsm)) {
                        continue;
                    }

                    _byId[start.Id] = start;
                    _starts[fsm.Fsm] = start;
                }
            }
        }

        if (_starts.Count > 0) {
            Log.Info($"Escenas juntos en {_scene}: {_starts.Count} ({string.Join("; ", _starts.Values.Select(s => s.Label))})");
        }
    }

    private bool InRoom(string name) =>
        name != null && _scene.Length > 0 && (name == _scene ||
                                              name.Length > _scene.Length + 1 && name[_scene.Length] == '_' &&
                                              name.StartsWith(_scene, StringComparison.Ordinal));

    /// <summary>Bancos, viajes, puertas, enemigos y copias del espejo no son escenas de historia.</summary>
    private static bool Skipped(PlayMakerFSM fsm) {
        if (Coop.IsMirrorCopy(fsm.transform) || fsm.GetComponentInParent<HealthManager>(true) != null) {
            return true;
        }

        var names = (fsm.FsmName + " " + fsm.gameObject.name + " " + (fsm.transform.parent != null ? fsm.transform.parent.name : ""))
            .ToLowerInvariant();
        return SkippedNames.Any(names.Contains);
    }

    /// <summary>La acción con la que el estado espera el aviso de una zona de la sala (Hornet entra en ella), o null.</summary>
    private static FsmStateAction ZoneAction(FsmState state) {
        foreach (var action in state.Actions ?? Array.Empty<FsmStateAction>()) {
            var name = action?.GetType().Name;
            if (name != null && name.IndexOf("Trigger", StringComparison.Ordinal) >= 0 &&
                name.IndexOf("Event", StringComparison.Ordinal) >= 0) {
                return action;
            }
        }

        return null;
    }

    /// <summary>
    /// Los colliders de la zona: los del objeto al que mira la acción (su dueño, un objeto o el componente del disparador)
    /// o, si no tiene campos así, los del objeto de la FSM. Vacío si no hay ninguno.
    /// </summary>
    private static Collider2D[] ZonesOf(PlayMakerFSM fsm, FsmStateAction action) {
        GameObject target = null;
        foreach (var field in action.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance)) {
            object value;
            try {
                value = field.GetValue(action);
            } catch {
                continue;
            }

            target = value switch {
                FsmOwnerDefault owner => fsm.Fsm.GetOwnerDefaultTarget(owner),
                FsmGameObject fsmObject => fsmObject.Value,
                GameObject gameObject => gameObject,
                Component component => component != null ? component.gameObject : null,
                FsmObject boxed => boxed.Value is Component c ? c.gameObject : boxed.Value as GameObject,
                _ => null
            };
            if (target != null) {
                break;
            }
        }

        target ??= fsm.gameObject;
        return target.GetComponentsInChildren<Collider2D>(true).Where(c => c.isTrigger).ToArray();
    }

    /// <summary>Si ese estado (o el que le sigue sin esperar nada) le quita el control a Hornet.</summary>
    private static bool TakesControl(Fsm fsm, string stateName, int depth) {
        var state = fsm.GetState(stateName);
        if (state == null) {
            return false;
        }

        if (CaptureName.IsMatch(state.Name)) {
            return true;
        }

        foreach (var action in state.Actions ?? Array.Empty<FsmStateAction>()) {
            if (action != null && Relinquishes(action)) {
                return true;
            }
        }

        if (depth >= 2 || state.Transitions == null) {
            return false;
        }

        foreach (var transition in state.Transitions) {
            if (transition?.EventName == "FINISHED" && TakesControl(fsm, transition.ToState, depth + 1)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>La acción llama a <c>RelinquishControl</c> del héroe (por nombre de método o por su enumerado).</summary>
    private static bool Relinquishes(FsmStateAction action) {
        var type = action.GetType();
        if (type.Name.IndexOf("RelinquishControl", StringComparison.Ordinal) >= 0) {
            return true;
        }

        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance)) {
            object value;
            try {
                value = field.GetValue(action);
            } catch {
                continue;
            }

            var text = value switch {
                string s => s,
                FsmString fs => fs.Value,
                Enum e => e.ToString(),
                _ => null
            };
            if (text == "RelinquishControl") {
                return true;
            }
        }

        return false;
    }

    // =====================================================================================================
    // Retener la escena hasta que estén todos
    // =====================================================================================================

    private static bool EventPrefix(Fsm __instance, object[] __args) {
        var active = _active;
        if (active == null || _firing || active._starts.Count == 0 || __instance == null || __args.Length == 0 ||
            __args[0] is not FsmEvent fsmEvent || !active._starts.TryGetValue(__instance, out var start)) {
            return true;
        }

        try {
            if (fsmEvent.Name != start.Event || __instance.ActiveStateName != start.State) {
                return true;
            }

            return active.OnLocalStart(start);
        } catch (Exception e) {
            Log.Error("Escenas juntos: al empezar una escena", e);
            return true;
        }
    }

    /// <summary>La escena va a empezar en este PC: si falta alguien se retiene; si no, empieza en todos.</summary>
    private bool OnLocalStart(Start start) {
        if (_session == null || !HostSettings.SharedScenes || !HasPartners()) {
            return true;
        }

        if (_pending != null) {
            // Ya se espera a alguien (esta u otra escena de la sala): no empieza otra
            return false;
        }

        var missing = Missing();
        if (missing.Count > 0) {
            var hero = HeroController.instance;
            _pending = new Pending {
                Start = start, Since = Time.unscaledTime,
                Origin = hero != null ? (Vector2) hero.transform.position : Vector2.zero
            };
            _held++;
            Log.Info($"Escenas juntos: {start.Label} en {_scene} espera a {string.Join(", ", missing)}");
            return false;
        }

        _started++;
        Log.Info($"Escenas juntos: {start.Label} empieza en {_scene} con todos");
        SendStart(start);
        return true;
    }

    private void UpdatePending() {
        if (_pending == null) {
            return;
        }

        var start = _pending.Start;
        if (start.Fsm == null || start.Fsm.Fsm == null || start.Fsm.Fsm.ActiveStateName != start.State ||
            !HostSettings.SharedScenes || !HasPartners()) {
            var reason = start.Fsm == null || start.Fsm.Fsm == null ? "la escena ya no está"
                : start.Fsm.Fsm.ActiveStateName != start.State ? "la escena cambió sola"
                : "ya no hay a quién esperar";
            Log.Info($"Escenas juntos: se deja de esperar ({reason})");
            SendSimple(KindClear);
            var wasHeld = _pending;
            _pending = null;
            if (start.Fsm != null && start.Fsm.Fsm != null && start.Fsm.Fsm.ActiveStateName == start.State) {
                Fire(wasHeld.Start, broadcast: false);
            }

            return;
        }

        if (!InZone(_pending)) {
            Log.Info($"Escenas juntos: se deja de esperar en {_scene} (Hornet salió de la zona de la escena)");
            SendSimple(KindClear);
            _pending = null;
            return;
        }

        var now = Time.unscaledTime;
        if (Missing().Count > 0) {
            _pending.AllPresentSince = -1f;
            if (now >= _pending.NextAnnounce) {
                _pending.NextAnnounce = now + WaitingRepeatSeconds;
                SendSimple(KindWaiting);
            }

            return;
        }

        if (_pending.AllPresentSince < 0f) {
            _pending.AllPresentSince = now;
            return;
        }

        if (now - _pending.AllPresentSince < AllPresentDelay) {
            return;
        }

        _pending = null;
        _started++;
        Log.Info($"Escenas juntos: {start.Label} empieza en {_scene}: ya están todos");
        Fire(start, broadcast: true);
    }

    private void Fire(Start start, bool broadcast) {
        if (broadcast) {
            SendStart(start);
        }

        _firing = true;
        try {
            start.Fsm.Fsm.Event(start.Event);
        } finally {
            _firing = false;
        }
    }

    /// <summary>Si Hornet sigue en la zona de la escena que espera (con un margen, para no cortar por un paso).</summary>
    private static bool InZone(Pending pending) {
        var hero = HeroController.instance;
        if (hero == null) {
            return false;
        }

        Vector2 position = hero.transform.position;
        // Una zona apagada (algunas se apagan al dispararse) no tiene medidas: entonces cuenta la distancia al punto de
        // donde se disparó
        var zones = pending.Start.Zones?.Where(z => z != null && z.enabled && z.gameObject.activeInHierarchy).ToArray();
        if (zones == null || zones.Length == 0) {
            return Vector2.Distance(position, pending.Origin) <= 8f;
        }

        foreach (var zone in zones) {
            var bounds = zone.bounds;
            bounds.Expand(new Vector3(1.5f, 1.5f, 1000f));
            if (bounds.Contains(new Vector3(position.x, position.y, bounds.center.z))) {
                return true;
            }
        }

        return false;
    }

    private bool HasPartners() => _session.Players.Any(p => !p.IsLocal);

    /// <summary>Los compañeros que no están en esta sala.</summary>
    private List<string> Missing() =>
        _session.Players.Where(p => !p.IsLocal && p.Scene != _scene).Select(NameOf).ToList();

    // =====================================================================================================
    // Red
    // =====================================================================================================

    private void SendStart(Start start) {
        if (!_session.CanSend) {
            return;
        }

        var hero = HeroController.instance;
        var position = hero != null ? (Vector2) hero.transform.position : Vector2.zero;
        var writer = _session.Begin(Message);
        writer.WriteByte(KindStart);
        writer.WriteString(_scene);
        writer.WriteInt(start.Id);
        writer.WriteString(start.State);
        writer.WriteString(start.Event);
        writer.WriteFloat(position.x);
        writer.WriteFloat(position.y);
        _session.End();
    }

    private void SendSimple(byte kind) {
        if (_session == null || !_session.CanSend) {
            return;
        }

        var writer = _session.Begin(Message);
        writer.WriteByte(kind);
        writer.WriteString(_scene);
        _session.End();
    }

    private void OnMessage(SessionPlayer from, PacketReader reader) {
        var kind = reader.ReadByte();
        var scene = reader.ReadString(64);
        switch (kind) {
            case KindWaiting:
                _waitingForMe[from.Id] = (scene, Time.unscaledTime);
                return;
            case KindClear:
                _waitingForMe.Remove(from.Id);
                return;
            case KindStart:
                break;
            default:
                return;
        }

        _waitingForMe.Remove(from.Id);
        var start = new RemoteStart {
            Scene = scene, Id = reader.ReadInt(), State = reader.ReadString(64), Event = reader.ReadString(64),
            At = Time.unscaledTime
        };
        var x = reader.ReadFloat();
        var y = reader.ReadFloat();
        if (float.IsNaN(x) || float.IsNaN(y) || Mathf.Abs(x) > 100000f || Mathf.Abs(y) > 100000f) {
            return;
        }

        start.Position = new Vector2(x, y);
        if (scene != _scene) {
            return;
        }

        if (_scanned != _scene) {
            // Aún se está cargando la sala aquí: se aplica en cuanto esté lista
            _lateStart = start;
            return;
        }

        ApplyRemoteStart(start, from);
    }

    private void ApplyLateStart() {
        var late = _lateStart;
        _lateStart = null;
        if (late != null && late.Scene == _scene && Time.unscaledTime - late.At <= LateStartSeconds) {
            ApplyRemoteStart(late, null);
        }
    }

    private void ApplyRemoteStart(RemoteStart remote, SessionPlayer from) {
        if (!_byId.TryGetValue(remote.Id, out var start) || start.Fsm == null || start.Fsm.Fsm == null) {
            Log.Info($"Escenas juntos: {(from != null ? NameOf(from) : "otro")} empezó una escena de {remote.Scene} que aquí no está");
            return;
        }

        if (start.Fsm.Fsm.ActiveStateName != remote.State || start.Event != remote.Event) {
            Log.Info($"Escenas juntos: {start.Label}: aquí ya está en {start.Fsm.Fsm.ActiveStateName}, no se repite");
            return;
        }

        if (_pending != null && _pending.Start == start) {
            _pending = null;
        }

        var hero = HeroController.instance;
        if (hero != null && Vector2.Distance(hero.transform.position, remote.Position) > PlaceDistance) {
            hero.transform.position = new Vector3(remote.Position.x, remote.Position.y, hero.transform.position.z);
        }

        _joined++;
        Log.Info($"Escenas juntos: {start.Label} empieza también aquí (la disparó {(from != null ? NameOf(from) : "otro")})");
        Fire(start, broadcast: false);
    }

    private string NameOf(SessionPlayer player) =>
        player.Name.Length > 0 ? player.Name : Lang.F("jugador {0}", "player {0}", player.Id);

    // =====================================================================================================
    // Aviso de la espera (abajo a la derecha, como los demás avisos)
    // =====================================================================================================

    private void UpdateNotice() {
        if (_session == null) {
            ShowNotice(null);
            return;
        }

        if (_pending != null) {
            var missing = Missing();
            ShowNotice(missing.Count > 0
                ? Lang.F("Esperando a {0} para la escena", "Waiting for {0} for the scene", string.Join(", ", missing))
                : null);
            return;
        }

        var now = Time.unscaledTime;
        foreach (var id in _waitingForMe.Where(w => now - w.Value.At > WaitingExpireSeconds).Select(w => w.Key).ToList()) {
            _waitingForMe.Remove(id);
        }

        var waiting = _waitingForMe.Where(w => w.Value.Scene != _scene).Select(w => w.Key).FirstOrDefault();
        ShowNotice(waiting != 0 && _session.TryGetPlayer(waiting, out var player)
            ? Lang.F("{0} te espera para una escena", "{0} is waiting for you for a scene", NameOf(player))
            : null);
    }

    /// <summary>Mantiene el aviso de la espera mientras dure y lo quita al acabar.</summary>
    private void ShowNotice(string text) {
        if (text == null) {
            if (_noticeShown != null) {
                Notice.Hide(_noticeShown);
                _noticeShown = null;
            }

            return;
        }

        if (_noticeShown != null && _noticeShown != text) {
            Notice.Hide(_noticeShown);
        }

        _noticeShown = text;
        Notice.Keep(text);
    }

    public string Describe() =>
        $"escenas[sala={_scene} encontradas={_starts.Count} esperando={(_pending != null ? _pending.Start.Label : "-")} " +
        $"me-esperan={_waitingForMe.Count} retenidas={_held} empezadas={_started} unidas={_joined}" +
        (_starts.Count > 0 ? " | " + string.Join("; ", _starts.Values.Select(s => $"{s.Label} @{s.Fsm.Fsm.ActiveStateName}")) : "") + "]";
}
