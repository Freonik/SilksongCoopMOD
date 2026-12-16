using System;
using System.Collections.Generic;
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
/// Trampas que se mueven solas en bucle, con la fase que les tocó al cargar la sala en cada PC: el compañero esquivaba un
/// péndulo que en esta pantalla estaba en otro sitio. Las mueve una FSM con esperas, sin un reloj que cambiar; se alinean
/// con las del dueño de la sala en cada vuelta.
/// <list type="bullet">
/// <item><b>Péndulos de pinchos</b> (Dust_10 y el laberinto de Dust): el controlador («Spike Pendulum Controller», FSM
/// «Tick», un solo estado que se repite cada segundo) manda a los péndulos (<c>TickedPendulum</c>) el aviso «TICK» y, medio
/// segundo después, «TICK HALF»; cada aviso es medio vaivén. El dueño manda cuántos de cada uno lleva. Quien va fuera de
/// fase vuelve a empezar el estado «Tick» al recibirlo, y si sus péndulos van al lado contrario se salta un aviso: se quedan
/// quietos un vaivén y desde ahí van igual. El lado se mira en un péndulo de referencia (el de ruta menor de cada aviso):
/// en qué extremo descansa justo antes de cada aviso. Contar avisos no bastaba: cada PC empieza a contar cuando encuentra el
/// controlador (los primeros avisos de la sala no cuentan) y la mitad de las veces iban justo al revés.</item>
/// <item><b>Chorros de vapor</b> (<c>steam_vent_*</c>, FSM «Control»: Idle → Antic → Attack → Re-Idle → Antic): el dueño
/// avisa al entrar en «Antic»; quien está esperando (Idle o Re-Idle) pasa a «Antic» a la vez.</item>
/// </list>
/// En Dust_05 el controlador es un <c>TimedTicker</c> (un componente con su tiempo acumulado, <c>timeElapsed</c>): para ponerlo
/// en fase se le pone el acumulado por encima de su espera y avisa en el frame siguiente.
/// </summary>
internal sealed class LoopPhaseSync {
    /// <summary>La fase de una trampa en bucle del dueño de la sala (dueño → su sala).</summary>
    public const MessageType Message = (MessageType) 115;

    private const byte KindPendulums = 1;
    private const byte KindVent = 2;
    private const int MaxPathBytes = 400;
    private const int MaxSceneBytes = 96;

    private const string TickEvent = "TICK";
    private const string HalfEvent = "TICK HALF";

    /// <summary>Un aviso propio dentro de este margen del del dueño cuenta como en fase.</summary>
    private const float InPhaseSeconds = 0.2f;

    private static LoopPhaseSync _active;
    private static bool _applying;

    private GameSession _session;
    private string _scene = string.Empty;
    private PlayMakerFSM _controller;
    private Component _ticker;
    private static System.Reflection.FieldInfo _tickerElapsed;
    private static System.Reflection.PropertyInfo _tickerDelay;
    private static Type _tickerType;
    private bool HasController => _controller != null || _ticker != null;
    private readonly Dictionary<string, PlayMakerFSM> _vents = new(StringComparer.Ordinal);
    private readonly Dictionary<PlayMakerFSM, string> _ventStates = new();
    private float _nextScan;

    private int _ticks;
    private int _halves;
    private float _lastTick = -100f;
    private bool _skipTick;
    private bool _skipHalf;

    /// <summary>Lados de los péndulos de referencia (0: no se sabe, 1: en su ángulo de inicio, 2: en el otro extremo).</summary>
    private const byte SideUnknown = 0;
    private const byte SideStart = 1;
    private const byte SideEnd = 2;

    private TickedPendulum _refFull;
    private TickedPendulum _refHalf;
    private int _refFullId;
    private int _refHalfId;
    private bool _refsSearched;

    /// <summary>El lado del péndulo de referencia justo antes del último aviso de aquí («TICK» y «TICK HALF»).</summary>
    private byte _lastFullSide;
    private byte _lastHalfSide;

    private static readonly AccessTools.FieldRef<TickedPendulum, float> PendulumStart =
        AccessTools.FieldRefAccess<TickedPendulum, float>("angleStart");

    private static readonly AccessTools.FieldRef<TickedPendulum, float> PendulumEnd =
        AccessTools.FieldRefAccess<TickedPendulum, float>("angleEnd");

    private static readonly AccessTools.FieldRef<TickedPendulum, EventRegister> PendulumRegister =
        AccessTools.FieldRefAccess<TickedPendulum, EventRegister>("tickRegister");
    private int _sent;
    private int _aligned;
    private int _skipped;

    static LoopPhaseSync() {
        MessageRoutes.Register(Message, Route.SameScene, reliable: false);
    }

    public static void Install(Harmony harmony) {
        var patched = 0;
        foreach (var method in AccessTools.GetDeclaredMethods(typeof(EventRegister))) {
            var parameters = method.GetParameters();
            if (method.IsStatic && method.Name == nameof(EventRegister.SendEvent) && parameters.Length >= 1 &&
                parameters[0].ParameterType == typeof(string)) {
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(LoopPhaseSync), nameof(SendEventPrefix)));
                patched++;
            }
        }

        if (patched == 0) {
            Log.Warn("Trampas en bucle: no se encontró EventRegister.SendEvent; los péndulos irán con su propia fase");
        }
    }

    public void Attach(GameSession session) {
        _session = session;
        _active = this;
        Clear();
        session.On(Message, OnMessage);
    }

    public void Detach() {
        _session?.On(Message, null);
        if (_active == this) {
            _active = null;
        }

        _session = null;
        Clear();
    }

    private void Clear() {
        _scene = string.Empty;
        _controller = null;
        _ticker = null;
        _vents.Clear();
        _ventStates.Clear();
        _ticks = _halves = 0;
        _lastTick = -100f;
        _skipTick = _skipHalf = false;
        _nextScan = 0f;
        _refFull = _refHalf = null;
        _refFullId = _refHalfId = 0;
        _refsSearched = false;
        _lastFullSide = _lastHalfSide = SideUnknown;
    }

    /// <summary>
    /// Los péndulos de referencia de cada aviso: el activo de ruta menor de la sala, el mismo en todos los PC. Una sola
    /// búsqueda al encontrar el controlador.
    /// </summary>
    private void FindReferences() {
        _refsSearched = true;
        string fullPath = null, halfPath = null;
        try {
            foreach (var pendulum in UnityEngine.Object.FindObjectsByType<TickedPendulum>(FindObjectsInactive.Exclude,
                         FindObjectsSortMode.None)) {
                if (pendulum == null || pendulum.gameObject.scene.name != _scene) {
                    continue;
                }

                var register = PendulumRegister(pendulum);
                var listens = register != null ? register.SubscribedEvent : null;
                if (listens != TickEvent && listens != HalfEvent) {
                    continue;
                }

                var path = LootSeeds.RoomPath(pendulum.transform);
                if (listens == TickEvent) {
                    if (fullPath == null || string.CompareOrdinal(path, fullPath) < 0) {
                        fullPath = path;
                        _refFull = pendulum;
                    }
                } else if (halfPath == null || string.CompareOrdinal(path, halfPath) < 0) {
                    halfPath = path;
                    _refHalf = pendulum;
                }
            }
        } catch (Exception e) {
            Log.Warn($"Trampas en bucle: no se pudieron buscar los péndulos de referencia ({e.GetType().Name}: {e.Message}); se cuentan los avisos");
            _refFull = _refHalf = null;
        }

        _refFullId = fullPath != null ? LootSeeds.Fnv(fullPath) : 0;
        _refHalfId = halfPath != null ? LootSeeds.Fnv(halfPath) : 0;
        Log.Info($"Péndulos de {_scene}: referencia «TICK» {(fullPath ?? "ninguna")}, «TICK HALF» {(halfPath ?? "ninguna")}");
    }

    /// <summary>En qué extremo descansa el péndulo (o <see cref="SideUnknown"/> si va a medio vaivén o no está).</summary>
    private static byte SideOf(TickedPendulum pendulum) {
        if (pendulum == null || !pendulum.isActiveAndEnabled) {
            return SideUnknown;
        }

        var angle = pendulum.transform.eulerAngles.z;
        var toStart = Mathf.Abs(Mathf.DeltaAngle(angle, PendulumStart(pendulum)));
        var toEnd = Mathf.Abs(Mathf.DeltaAngle(angle, PendulumEnd(pendulum)));
        if (Mathf.Abs(toStart - toEnd) < 2f) {
            return SideUnknown;
        }

        return toStart < toEnd ? SideStart : SideEnd;
    }

    private bool IsOwner => _session != null && _session.OwnerOf(_scene) == _session.LocalId;

    private bool OthersHere() {
        foreach (var player in _session.Players) {
            if (!player.IsLocal && player.Scene == _scene) {
                return true;
            }
        }

        return false;
    }

    /// <summary>Cada frame con la sala actual.</summary>
    public void Update(string scene) {
        if (_session == null) {
            return;
        }

        if (scene != _scene) {
            Clear();
            _scene = scene ?? string.Empty;
        }

        if (_scene.Length == 0) {
            return;
        }

        var now = Time.unscaledTime;
        if (now >= _nextScan) {
            _nextScan = now + 2f;
            Scan();
        }

        if (_vents.Count > 0) {
            WatchVents();
        }
    }

    private void Scan() {
        if (!HasController) {
            FindTicker();
        }

        foreach (var fsm in LiveObjects.ActiveFsms()) {
            if (fsm == null || fsm.Fsm == null || fsm.gameObject.scene.name != _scene) {
                continue;
            }

            var name = fsm.gameObject.name;
            if (_controller == null && fsm.FsmName == "Tick" && name.IndexOf("Pendulum Controller", StringComparison.Ordinal) >= 0) {
                _controller = fsm;
                Log.Info($"Trampas en bucle: controlador de péndulos en {_scene} (fase del dueño de la sala)");
            } else if (fsm.FsmName == "Control" && name.StartsWith("steam_vent", StringComparison.Ordinal) &&
                       fsm.Fsm.GetState("Antic") != null && fsm.Fsm.GetState("Re-Idle") != null) {
                var path = LootSeeds.RoomPath(fsm.transform);
                if (!_vents.ContainsKey(path)) {
                    _vents[path] = fsm;
                    _ventStates[fsm] = fsm.ActiveStateName;
                }
            }
        }
    }

    // =====================================================================================================
    // Péndulos
    // =====================================================================================================

    private void FindTicker() {
        if (_tickerType == null) {
            _tickerType = typeof(TimedTicker);
            _tickerElapsed = _tickerType != null ? AccessTools.Field(_tickerType, "timeElapsed") : null;
            _tickerDelay = _tickerType != null ? AccessTools.Property(_tickerType, "TickDelay") : null;
        }

        if (_tickerType == null || _tickerElapsed == null || _tickerDelay == null) {
            return;
        }

        foreach (var component in LiveObjects.Live(LiveKind.Ticker)) {
            if (_tickerType.IsInstanceOfType(component) && component.gameObject.scene.name == _scene &&
                component.gameObject.name.IndexOf("Pendulum Controller", StringComparison.Ordinal) >= 0) {
                _ticker = component;
                Log.Info($"Trampas en bucle: controlador de péndulos con tiempo propio en {_scene} (fase del dueño de la sala)");
                return;
            }
        }
    }

    /// <summary>El controlador avisa ya (en el frame siguiente, con su propio «TICK»).</summary>
    private void RestartController() {
        if (_controller != null && _controller.Fsm != null) {
            _controller.Fsm.SetState(_controller.Fsm.ActiveStateName);
        } else if (_ticker != null && _tickerDelay.GetValue(_ticker) is float delay) {
            _tickerElapsed.SetValue(_ticker, delay + 0.0001f);
        }
    }

    /// <summary>Un aviso a los registros de la sala: los «TICK» del controlador se cuentan (y alguno se salta).</summary>
    /// <remarks>El nombre llega por su puesto (<c>__0</c>): <c>__args</c> creaba un array por cada aviso de la sala.</remarks>
    private static bool SendEventPrefix(string __0) {
        var sync = _active;
        var name = __0;
        if (sync == null || !sync.HasController || _applying || name is not (TickEvent or HalfEvent)) {
            return true;
        }

        try {
            return sync.OnLocalTick(name == TickEvent);
        } catch (Exception e) {
            Log.Warn($"Trampas en bucle: {e.GetType().Name}: {e.Message}");
            return true;
        }
    }

    private bool OnLocalTick(bool full) {
        if (!_refsSearched) {
            FindReferences();
        }

        // Antes de que el aviso llegue a los péndulos: el extremo en que descansan
        if (full) {
            _lastFullSide = SideOf(_refFull);
        } else {
            _lastHalfSide = SideOf(_refHalf);
        }

        if (full && _skipTick || !full && _skipHalf) {
            // Para igualar la paridad con el dueño: este aviso no llega a los péndulos
            if (full) {
                _skipTick = false;
                _lastTick = Time.unscaledTime;
            } else {
                _skipHalf = false;
            }

            _skipped++;
            return false;
        }

        if (full) {
            _ticks++;
            _lastTick = Time.unscaledTime;
            if (IsOwner && _session.CanSend && OthersHere()) {
                SendPendulums();
            }
        } else {
            _halves++;
        }

        return true;
    }

    private void SendPendulums() {
        if (Encoding.UTF8.GetByteCount(_scene) > MaxSceneBytes) {
            return;
        }

        var writer = _session.Begin(Message);
        writer.WriteByte(KindPendulums);
        writer.WriteString(_scene);
        writer.WriteInt(_ticks);
        writer.WriteInt(_halves);
        writer.WriteInt(_refFullId);
        writer.WriteByte(_lastFullSide);
        writer.WriteInt(_refHalfId);
        writer.WriteByte(_lastHalfSide);
        _session.End();
        _sent++;
    }

    private void OnPendulums(int ticks, int halves, int fullId, byte fullSide, int halfId, byte halfSide) {
        if (!HasController || IsOwner || ticks < 0 || halves < 0) {
            return;
        }

        if (!_refsSearched) {
            FindReferences();
        }

        // El lado se compara solo con el mismo péndulo de referencia y si los dos se saben; si no, la paridad de la cuenta
        var fullComparable = fullId != 0 && fullId == _refFullId && fullSide != SideUnknown;
        var now = Time.unscaledTime;
        if (now - _lastTick <= InPhaseSeconds) {
            // En fase: el «TICK» de aquí ya pasó; ¿salió del mismo extremo que el del dueño?
            _skipTick = fullComparable && _lastFullSide != SideUnknown
                ? _lastFullSide != fullSide
                : (_ticks & 1) != (ticks & 1);
        } else {
            // Fuera de fase: el estado «Tick» vuelve a empezar ahora, con su «TICK»; si el péndulo de aquí descansa en el
            // otro extremo que el del dueño, ese aviso se salta
            var sideNow = SideOf(_refFull);
            _skipTick = fullComparable && sideNow != SideUnknown
                ? sideNow != fullSide
                : ((_ticks + 1) & 1) != (ticks & 1);
            RestartController();
            _aligned++;
            if (_aligned == 1 || _aligned % 50 == 0) {
                Log.Info($"Péndulos de {_scene}: fase como la del dueño de la sala (alineados {_aligned} veces, saltados {_skipped})");
            }
        }

        // «TICK HALF» va medio segundo después del suyo: si el último salió del otro extremo, se salta el próximo
        _skipHalf = halfId != 0 && halfId == _refHalfId && halfSide != SideUnknown && _lastHalfSide != SideUnknown
            ? _lastHalfSide != halfSide
            : (_halves & 1) != (halves & 1);
    }

    // =====================================================================================================
    // Chorros de vapor
    // =====================================================================================================

    private void WatchVents() {
        List<string> gone = null;
        foreach (var pair in _vents) {
            var fsm = pair.Value;
            if (fsm == null || fsm.Fsm == null) {
                (gone ??= new List<string>()).Add(pair.Key);
                continue;
            }

            var state = fsm.ActiveStateName;
            _ventStates.TryGetValue(fsm, out var before);
            if (state == before) {
                continue;
            }

            _ventStates[fsm] = state;
            if (state == "Antic" && !_applying && IsOwner && _session.CanSend && OthersHere()) {
                SendVent(pair.Key);
            }
        }

        if (gone != null) {
            foreach (var key in gone) {
                _vents.Remove(key);
            }
        }
    }

    private void SendVent(string path) {
        if (Encoding.UTF8.GetByteCount(_scene) > MaxSceneBytes || Encoding.UTF8.GetByteCount(path) > MaxPathBytes) {
            return;
        }

        var writer = _session.Begin(Message);
        writer.WriteByte(KindVent);
        writer.WriteString(_scene);
        writer.WriteString(path);
        _session.End();
        _sent++;
    }

    private void OnVent(string path) {
        if (IsOwner || !_vents.TryGetValue(path, out var fsm) || fsm == null || fsm.Fsm == null) {
            return;
        }

        var state = fsm.ActiveStateName;
        if (state is not ("Idle" or "Re-Idle")) {
            return;
        }

        _applying = true;
        try {
            fsm.Fsm.SetState("Antic");
            _ventStates[fsm] = "Antic";
            _aligned++;
        } finally {
            _applying = false;
        }
    }

    // =====================================================================================================
    // Red
    // =====================================================================================================

    private void OnMessage(SessionPlayer from, PacketReader reader) {
        if (from == null || from.IsLocal) {
            return;
        }

        var kind = reader.ReadByte();
        var scene = reader.ReadString(MaxSceneBytes);
        if (scene != _scene || from.Id != _session.OwnerOf(_scene)) {
            return;
        }

        try {
            switch (kind) {
                case KindPendulums:
                    OnPendulums(reader.ReadInt(), reader.ReadInt(), reader.ReadInt(), reader.ReadByte(), reader.ReadInt(),
                        reader.ReadByte());
                    break;
                case KindVent:
                    OnVent(reader.ReadString(MaxPathBytes));
                    break;
            }
        } catch (Exception e) {
            Log.Warn($"Trampas en bucle: al aplicar la fase del dueño: {e.GetType().Name}: {e.Message}");
        }
    }

    public string Describe() =>
        $"bucles[péndulos={(HasController ? "sí" : "no")} vapor={_vents.Count} enviados={_sent} alineados={_aligned} saltados={_skipped}]";
}
