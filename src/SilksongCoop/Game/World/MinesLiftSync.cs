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
/// Los ascensores de plataforma con FSM «Lift Control» («Mines Lift» de los muelles de lava, Dock_01; también Belltown_06,
/// Room_Forge y el de Bonetown) iguales en todas las pantallas de una sala. Su FSM solo mira a la Hornet de su PC: al
/// pisarlo viaja al otro extremo, y si Hornet está al otro lado de la mitad («Hero Mid Y») el ascensor va solo a buscarla.
/// Cada PC lo movía con su Hornet: el compañero lo veía quieto, o el ascensor se iba a buscar a uno mientras el otro
/// estaba encima.
/// <list type="bullet">
/// <item>Cuando la FSM empieza un viaje («Bob») o lo cambia («Move Up» desde «Move Down» al chocar con alguien debajo), se
/// avisa a la sala con la dirección y la altura; los demás hacen el mismo viaje (si su Hornet está encima, va con él).</item>
/// <item>La llamada sola (Hornet al otro lado de la mitad, sin estar encima) solo vale si esta Hornet está cerca del hueco
/// del ascensor y ningún compañero está encima, al lado o junto al hueco en el piso donde está el ascensor: si no, los dos
/// PC se lo quitaban uno al otro y el ascensor subía y bajaba sin parar. Se lo lleva quien llama cuando el otro se
/// aparta del hueco.</item>
/// <item>Quien entra en la sala recibe dónde está cada uno y si va en marcha.</item>
/// <item>El de Belltown_06 empieza cerrado («Starts Locked»; la placa de la sala le manda UNLOCK por «Lift Delay»): cuando
/// se abre en un PC («Locked» → «Unlock»), los demás le mandan UNLOCK al suyo. Quien entra en la sala con el suyo aún
/// cerrado también lo recibe.</item>
/// </list>
/// </summary>
internal sealed class MinesLiftSync {
    /// <summary>Un ascensor «Lift Control» empieza o cambia un viaje, o su estado para quien entra (PC → la sala).</summary>
    public const MessageType Message = (MessageType) 131;

    private const string FsmName = "Lift Control";

    private const byte PhaseBob = 0;
    private const byte PhaseMoveUp = 1;
    private const byte PhaseMoveDown = 2;
    private const byte PhaseIdleDown = 3;
    private const byte PhaseIdleUp = 4;
    private const byte PhaseUnlock = 5;

    private static readonly string[] LockedStates = { "Locked", "Locked Bob" };

    /// <summary>Margen a cada lado del ascensor en el que una Hornet cuenta como «encima» (ancho) y alto sobre su suelo.</summary>
    private const float OnMarginX = 0.6f;
    private const float OnBelow = 0.6f;
    private const float OnAbove = 3f;

    /// <summary>Margen en el que un compañero cuenta como «al lado» del ascensor (esperándolo o recién bajado).</summary>
    private const float NearMarginX = 3f;
    private const float NearAbove = 5f;

    /// <summary>Distancia en X al hueco desde la que esta Hornet puede llamar al ascensor sin pisarlo.</summary>
    private const float CallMarginX = 7f;

    private const int MaxPathBytes = 400;
    private const int MaxSceneBytes = 96;

    private static readonly string[] IdleStates = { "Up", "Down", "Up Inactive", "Down Inactive" };

    /// <summary>Un compañero visible en la sala: dónde, quién (0 si no se sabe) y cuándo se vio por última vez.</summary>
    private struct PartnerSeen {
        public Vector2 Position;
        public ushort Id;
        public float Time;
    }

    /// <summary>Más viejo que esto (s) un dato de posición de compañero ya no cuenta.</summary>
    private const float PartnerMaxAge = 3f;

    private static readonly List<PartnerSeen> Partners = new();

    private static MinesLiftSync _active;
    private static bool _applying;
    private static int _sent;
    private static int _applied;
    private static int _held;

    private readonly List<Lift> _lifts = new();
    private GameSession _session;
    private string _scene = string.Empty;
    private float _nextScan;

    private sealed class Lift {
        public PlayMakerFSM Fsm;
        public Collider2D Collider;
        public FsmBool IsDown;
        public FsmFloat TopY;
        public FsmFloat BottomY;
        public FsmFloat MidY;
        public string Path;
        public string LastState;
        public float HeldLogged;

        /// <summary>Por qué empezó el último viaje en este PC (para el registro).</summary>
        public string Reason;
    }

    static MinesLiftSync() {
        MessageRoutes.Register(Message, Route.SameScene, reliable: true);
    }

    public static void Install(Harmony harmony) {
        var process = AccessTools.Method(typeof(Fsm), "ProcessEvent") ??
                      AccessTools.Method(typeof(Fsm), nameof(Fsm.Event), new[] { typeof(FsmEvent) });
        if (process == null) {
            Log.Warn("Ascensores de plataforma: no se encontró Fsm.ProcessEvent; cada PC moverá el suyo");
            return;
        }

        harmony.Patch(process, prefix: new HarmonyMethod(typeof(MinesLiftSync), nameof(ProcessEventPrefix)) { priority = Priority.High });
        Log.Info("Ascensores de plataforma (Lift Control) compartidos en la sala");
    }

    /// <summary>Cada frame, desde <c>PlayerSync.UpdateAvatars</c>: vacía la lista de compañeros visibles de la sala.</summary>
    public static void BeginFrame() => Partners.Clear();

    public static void AddPartner(Vector2 heroPosition) => AddPartner(heroPosition, 0);

    /// <summary>Un compañero visible esta vez: con su id se descartan los caídos y los que ya no están en la sala.</summary>
    public static void AddPartner(Vector2 heroPosition, ushort playerId) =>
        Partners.Add(new PartnerSeen { Position = heroPosition, Id = playerId, Time = UnityEngine.Time.unscaledTime });

    /// <summary>Si el compañero cuenta para retener el ascensor: reciente, en la sala de este PC, en la sesión y de pie.</summary>
    private bool PartnerCounts(PartnerSeen partner) {
        if (UnityEngine.Time.unscaledTime - partner.Time > PartnerMaxAge) {
            return false;
        }

        if (partner.Id == 0 || _session == null) {
            return true;
        }

        if (!_session.TryGetPlayer(partner.Id, out var player) || player.IsLocal || player.Scene != _session.LocalPlayer?.Scene) {
            return false;
        }

        return CoopRunner.Instance?.Revive.IsDowned(partner.Id) != true;
    }

    public void Attach(GameSession session) {
        _session = session;
        _active = this;
        _sent = _applied = _held = 0;
        _lifts.Clear();
        _scene = string.Empty;
        session.On(Message, OnMessage);
        session.PlayerSceneChanged += OnPlayerSceneChanged;
    }

    public void Detach() {
        if (_session != null) {
            _session.On(Message, null);
            _session.PlayerSceneChanged -= OnPlayerSceneChanged;
        }

        if (_active == this) {
            _active = null;
        }

        _session = null;
        _lifts.Clear();
        _applying = false;
    }

    /// <summary>Cada frame: busca los ascensores de la sala nueva y avisa de los viajes que empiezan aquí.</summary>
    public void Update(string scene) {
        if (_session == null) {
            return;
        }

        if (scene != _scene) {
            _scene = scene ?? string.Empty;
            _lifts.Clear();
            _nextScan = 0f;
        }

        // Los ascensores pueden activarse un poco después de cargar la sala: se buscan unas veces en los primeros segundos
        if (_lifts.Count == 0 && Time.unscaledTime >= _nextScan && _scene.Length > 0) {
            _nextScan = Time.unscaledTime + 2f;
            Scan();
        }

        foreach (var lift in _lifts) {
            if (lift.Fsm == null) {
                continue;
            }

            var state = lift.Fsm.ActiveStateName;
            if (state == lift.LastState) {
                continue;
            }

            var previous = lift.LastState;
            lift.LastState = state;
            if (_applying || !_session.CanSend) {
                continue;
            }

            if (state == "Unlock" && Array.IndexOf(LockedStates, previous) >= 0) {
                Log.Info($"Ascensor {lift.Fsm.name}: se abre aquí; se avisa a la sala");
                Send(lift, PhaseUnlock, lift.IsDown.Value);
            } else if (state == "Bob") {
                if (_sent < 30) {
                    Log.Info($"Ascensor {lift.Fsm.name}: viaje desde {previous} ({lift.Reason ?? "sin evento visto"})");
                }

                lift.Reason = null;
                Send(lift, PhaseBob, lift.IsDown.Value);
            } else if (state == "Move Up" && previous == "Move Down") {
                // Chocó con alguien debajo («SEND COLLIDE»): vuelve a subir sin pasar por «Bob»
                Send(lift, PhaseMoveUp, true);
            }
        }
    }

    private void Scan() {
        foreach (var fsm in LiveObjects.ActiveFsms()) {
            if (fsm == null || fsm.FsmName != FsmName || fsm.Fsm.GetState("Bob") == null || fsm.Fsm.GetState("Move Up") == null) {
                continue;
            }

            var vars = fsm.FsmVariables;
            var isDown = vars.FindFsmBool("Is Down");
            var top = vars.FindFsmFloat("Top Start Y");
            var bottom = vars.FindFsmFloat("Bot Start Y");
            var collider = fsm.GetComponent<Collider2D>();
            var mid = vars.FindFsmFloat("Hero Mid Y");
            if (isDown == null || top == null || bottom == null || collider == null || mid == null) {
                continue;
            }

            _lifts.Add(new Lift {
                Fsm = fsm, Collider = collider, IsDown = isDown, TopY = top, BottomY = bottom, MidY = mid,
                Path = LootSeeds.RoomPath(fsm.transform), LastState = fsm.ActiveStateName
            });
        }

        if (_lifts.Count > 0) {
            Log.Info($"Ascensores de plataforma en {_scene}: {_lifts.Count} compartidos");
        }
    }

    private Lift Of(Fsm fsm) {
        foreach (var lift in _lifts) {
            if (lift.Fsm != null && lift.Fsm.Fsm == fsm) {
                return lift;
            }
        }

        return null;
    }

    /// <summary>
    /// Para la llamada sola del ascensor («TOUCHED» o «CANCEL» en reposo, con esta Hornet lejos de él): no se hace si un
    /// compañero lo está usando o esta Hornet está lejos del hueco. Pisarlo sí vale siempre.
    /// </summary>
    /// <remarks>El evento es el primer argumento (<c>__0</c>, como <c>object</c>: vale para ProcessEvent y para Event) sin el
    /// array de argumentos que Harmony reservaría en cada evento de cada FSM del juego.</remarks>
    private static bool ProcessEventPrefix(Fsm __instance, object __0) {
        var sync = _active;
        if (sync == null || _applying || sync._lifts.Count == 0 || __instance == null ||
            __0 is not FsmEvent fsmEvent || fsmEvent.Name is not ("TOUCHED" or "CANCEL")) {
            return true;
        }

        try {
            var lift = sync.Of(__instance);
            if (lift == null || Array.IndexOf(IdleStates, __instance.ActiveStateName) < 0) {
                return true;
            }

            var hero = HeroController.instance;
            if (hero == null) {
                return true;
            }

            var bounds = lift.Collider.bounds;
            Vector2 at = hero.transform.position;
            if (Inside(at, bounds, OnMarginX, OnBelow, OnAbove)) {
                lift.Reason = $"{fsmEvent.Name} en {__instance.ActiveStateName}, Hornet encima";
                return true;
            }

            // El piso donde está ahora (el de abajo o el de arriba, según la mitad que usa su FSM)
            var liftY = lift.Fsm.transform.position.y;
            var atBottom = Mathf.Abs(liftY - lift.BottomY.Value) < Mathf.Abs(liftY - lift.TopY.Value);
            string why = null;
            foreach (var seen in Partners) {
                if (!sync.PartnerCounts(seen)) {
                    continue;
                }

                var partner = seen.Position;
                if (Inside(partner, bounds, NearMarginX, OnBelow, NearAbove)) {
                    why = "un compañero lo está usando";
                    break;
                }

                // Un compañero en ese piso junto al hueco lo espera o acaba de bajarse: se queda con él. Si no, los dos PC
                // se lo quitaban uno al otro y subía y bajaba sin parar
                if (partner.y < lift.MidY.Value == atBottom && Mathf.Abs(partner.x - bounds.center.x) <= bounds.extents.x + CallMarginX) {
                    why = "un compañero lo espera en su piso";
                    break;
                }
            }

            if (why == null && Mathf.Abs(at.x - bounds.center.x) > bounds.extents.x + CallMarginX) {
                why = "Hornet está lejos del hueco";
            }

            if (why == null) {
                lift.Reason = $"{fsmEvent.Name} en {__instance.ActiveStateName}, llamada con Hornet en ({at.x:0.0}, {at.y:0.0}), " +
                              $"ascensor x={bounds.center.x:0.0}±{bounds.extents.x:0.0} suelo={bounds.max.y:0.0}";
                return true;
            }

            _held++;
            if (Time.unscaledTime - lift.HeldLogged > 10f) {
                lift.HeldLogged = Time.unscaledTime;
                Log.Info($"Ascensor {lift.Fsm.name}: no va solo a buscar a Hornet ({why})");
            }

            return false;
        } catch (Exception e) {
            Log.Warn($"Ascensor de plataforma: {e.Message}");
            return true;
        }
    }

    private static bool Inside(Vector2 at, Bounds bounds, float marginX, float below, float above) =>
        Mathf.Abs(at.x - bounds.center.x) <= bounds.extents.x + marginX && at.y >= bounds.max.y - below &&
        at.y <= bounds.max.y + above;

    private void Send(Lift lift, byte phase, bool isDown) {
        if (!Fits(_scene, lift.Path)) {
            return;
        }

        var writer = _session.Begin(Message);
        writer.WriteString(_scene);
        writer.WriteString(lift.Path);
        writer.WriteByte(phase);
        writer.WriteByte(isDown ? (byte) 1 : (byte) 0);
        writer.WriteFloat(lift.Fsm.transform.position.y);
        _session.End();
        _sent++;
        if (_sent <= 30) {
            Log.Info($"Ascensor {lift.Fsm.name}: {Describe(phase, isDown)} en y={lift.Fsm.transform.position.y:0.0}; se avisa a la sala");
        }
    }

    private static string Describe(byte phase, bool isDown) => phase switch {
        PhaseBob => isDown ? "empieza a subir" : "empieza a bajar",
        PhaseMoveUp => "sube",
        PhaseMoveDown => "baja",
        PhaseIdleDown => "quieto abajo",
        PhaseUnlock => "abierto",
        _ => "quieto arriba"
    };

    /// <summary>Alguien entra en la sala de este PC: el dueño de la sala le dice dónde está cada ascensor y si va en marcha.</summary>
    private void OnPlayerSceneChanged(SessionPlayer player) {
        var local = _session?.LocalPlayer;
        if (player == null || player.IsLocal || local == null || !_session.CanSend || !_session.IsLocalSceneOwner ||
            string.IsNullOrEmpty(local.Scene) ||
            player.Scene != local.Scene || local.Scene != _scene) {
            return;
        }

        foreach (var lift in _lifts) {
            if (lift.Fsm == null) {
                continue;
            }

            var state = lift.Fsm.ActiveStateName;
            if (state is "Init" or "Pause" or "Wait Persistent" or "Start Locked?" or "Start Unlocked" or "Start Up" or "Start Down") {
                // Todavía colocándose al cargar: no dice nada fiable
                continue;
            }

            if (Array.IndexOf(LockedStates, state) < 0 && lift.Fsm.Fsm.GetState("Locked") != null) {
                // Abierto aquí: si en su PC sigue cerrado, se abre (no hace nada si ya lo está)
                Send(lift, PhaseUnlock, lift.IsDown.Value);
            }

            var phase = state switch {
                "Move Up" => PhaseMoveUp,
                "Move Down" => PhaseMoveDown,
                // En «Bob» o al llegar, Is Down todavía dice de dónde sale
                "Bob" or "Up or Down?" => lift.IsDown.Value ? PhaseMoveUp : PhaseMoveDown,
                _ => lift.IsDown.Value ? PhaseIdleDown : PhaseIdleUp
            };
            Send(lift, phase, lift.IsDown.Value);
        }
    }

    private static bool Fits(string scene, string path) =>
        scene.Length > 0 && path.Length > 0 && Encoding.UTF8.GetByteCount(path) <= MaxPathBytes &&
        Encoding.UTF8.GetByteCount(scene) <= MaxSceneBytes;

    private void OnMessage(SessionPlayer from, PacketReader reader) {
        var scene = reader.ReadString(MaxSceneBytes);
        var path = reader.ReadString(MaxPathBytes);
        var phase = reader.ReadByte();
        var isDown = reader.ReadByte() == 1;
        var y = reader.ReadFloat();
        if (from == null || from.IsLocal || scene != _scene || path.Length == 0 || phase > PhaseUnlock || float.IsNaN(y) ||
            float.IsInfinity(y) || Mathf.Abs(y) > 100000f) {
            return;
        }

        var lift = _lifts.Find(l => l.Fsm != null && l.Path == path);
        if (phase == PhaseUnlock) {
            if (lift != null && Array.IndexOf(LockedStates, lift.Fsm.ActiveStateName) >= 0) {
                lift.Fsm.SendEvent("UNLOCK");
                lift.LastState = lift.Fsm.ActiveStateName;
                _applied++;
                Log.Info($"Ascensor {lift.Fsm.name}: abierto como en el PC de {from.Id} ({lift.LastState})");
            }

            return;
        }

        if (lift == null || lift.Fsm.ActiveStateName is "Init" or "Pause" or "Wait Persistent" or "Locked" or "Locked Bob" or
                "Start Locked?") {
            // Todavía arrancando o cerrado con llave en este PC: lo deja como está
            return;
        }

        var aboard = LiftSync.HeroAboard(lift.Fsm.transform);
        if (phase is PhaseBob or PhaseMoveUp or PhaseMoveDown) {
            var state = lift.Fsm.ActiveStateName;
            var localTravelling = state is "Bob" or "Move Up" or "Move Down";
            var localUp = state == "Move Up" || state != "Move Down" && lift.IsDown.Value;
            var remoteUp = phase == PhaseMoveUp || phase == PhaseBob && isDown;
            if (localTravelling && localUp != remoteUp) {
                // Dos PC mandaron el ascensor en direcciones contrarias casi a la vez: manda el dueño de la sala
                if (_session != null && _session.IsLocalSceneOwner) {
                    Log.Info($"Ascensor {lift.Fsm.name}: el viaje de {from.Id} choca con el de aquí; lo decide el dueño de la sala (se mantiene el de aquí)");
                    Send(lift, localUp ? PhaseMoveUp : PhaseMoveDown, lift.IsDown.Value);
                    return;
                }

                if (_session == null || _session.OwnerOf(_session.LocalPlayer?.Scene) != from.Id) {
                    return;
                }

                Log.Info($"Ascensor {lift.Fsm.name}: cambia de dirección porque lo decide el dueño de la sala ({from.Id})");
                aboard = true; // a medio camino no se recoloca la altura
            }
        }

        var low = Mathf.Min(lift.BottomY.Value, lift.TopY.Value) - 1f;
        var high = Mathf.Max(lift.BottomY.Value, lift.TopY.Value) + 1f;
        y = Mathf.Clamp(y, low, high);
        _applying = true;
        try {
            var transform = lift.Fsm.transform;
            switch (phase) {
                case PhaseBob:
                    if (!aboard) {
                        MoveTo(transform, y);
                    }

                    lift.IsDown.Value = isDown;
                    lift.Fsm.SetState("Bob");
                    break;
                case PhaseMoveUp:
                case PhaseMoveDown:
                    if (!aboard) {
                        MoveTo(transform, y);
                    }

                    lift.IsDown.Value = phase == PhaseMoveUp;
                    lift.Fsm.SetState(phase == PhaseMoveUp ? "Move Up" : "Move Down");
                    break;
                default:
                    var down = phase == PhaseIdleDown;
                    if (Array.IndexOf(IdleStates, lift.Fsm.ActiveStateName) >= 0 && lift.IsDown.Value == down) {
                        // Ya está en el mismo extremo
                        return;
                    }

                    if (aboard) {
                        // La Hornet va montada: viaja con el ascensor en vez de saltar de golpe
                        lift.IsDown.Value = !down;
                        lift.Fsm.SetState(down ? "Move Down" : "Move Up");
                        break;
                    }

                    MoveTo(transform, down ? lift.BottomY.Value : lift.TopY.Value);
                    lift.IsDown.Value = down;
                    lift.Fsm.SetState(down ? "Down Inactive" : "Up Inactive");
                    break;
            }

            lift.LastState = lift.Fsm.ActiveStateName;
            _applied++;
            if (_applied <= 30) {
                Log.Info($"Ascensor {lift.Fsm.name}: {Describe(phase, isDown)} como en el PC de {from.Id} (y={y:0.0})");
            }
        } catch (Exception e) {
            Log.Warn($"Ascensor de plataforma: no se pudo repetir lo de {scene}/{path} ({e.GetType().Name}: {e.Message})");
        } finally {
            _applying = false;
        }
    }

    private static void MoveTo(Transform transform, float y) {
        var position = transform.position;
        if (Mathf.Abs(position.y - y) < 0.01f) {
            return;
        }

        position.y = y;
        transform.position = position;
        var body = transform.GetComponent<Rigidbody2D>();
        if (body != null) {
            body.position = position;
        }
    }

    /// <summary>Contadores para la orden de pruebas.</summary>
    public static string Status() => $"ascensores de plataforma: enviados={_sent} repetidos={_applied} llamadas retenidas={_held}";
}
