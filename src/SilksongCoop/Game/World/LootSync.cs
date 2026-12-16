using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilksongCoop.Game.Players;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.World;

/// <summary>
/// El botín igual en todas las pantallas, en vivo. Con las semillas de <see cref="LootSeeds"/> un mismo suceso sortea lo
/// mismo en todos los PC, pero el suceso tiene que ocurrir en cada uno: lo que un jugador rompe, golpea o abre se repite en
/// los PC de su sala por el camino normal del juego, así cada uno recibe su propio botín (cada uno recoge lo suyo).
/// <list type="bullet">
/// <item><b>Rompibles</b> (<c>Breakable</c>): el PC que lo rompe por su golpe manda la ruta, la semilla y los ángulos y la
/// fuerza del golpe; los demás llaman a su <c>Break</c> con esos valores (los escombros salen hacia el mismo lado), también
/// los que no se guardan en la sala (vasijas con <c>resetOnEnable</c>).</item>
/// <item><b>Rocas de rosarios</b> (FSM «Geo Rock»): el golpe se repite en los demás con el mismo evento que un golpe normal,
/// solo si a su roca le quedan más golpes que a la de quien pegó (así no se resta dos veces).</item>
/// <item><b>Depósitos de rosarios</b> (<c>RosaryCache</c>): se manda el estado nuevo y los demás avanzan hasta él.</item>
/// <item><b>Cofres</b> (FSM «Chest Control»): se abren en los demás por su estado «Open», que lleva a «Spawn Items».</item>
/// </list>
/// Lo que se aplica por un mensaje no se vuelve a mandar (<see cref="_applying"/>). Orden con <see cref="RoomRecheck"/>: el
/// mensaje va por el mismo canal ordenado que el cambio de la sala (llega antes) y se procesa antes en el mismo frame; el
/// cambio guardado de la sala, que rompe sin botín, espera mientras haya un mensaje en cola del mismo objeto
/// (<see cref="BreakPending"/>) y, si <c>Break</c> ya se hizo, no hace nada.
/// </summary>
internal sealed class LootSync {
    /// <summary>Un suceso de botín (jugador → su sala): tipo, sala, ruta del objeto y los datos de cada tipo.</summary>
    public const MessageType Message = (MessageType) 104;

    private const string RockFsm = "Geo Rock";
    private const string RockHitState = "Hit";
    private const string RockHeavyState = "Heavy Break";
    private const string RockHitEvent = "TAKE DAMAGE";
    private const string RockHeavyEvent = "HEAVY";
    private const string RockHitsVariable = "Hits";
    private const string ChestFsm = "Chest Control";
    private const string ChestOpenState = "Open";
    private const string ChestActivatedVariable = "Activated";

    private const int MaxPathBytes = 400;
    private const int MaxSceneBytes = 96;
    private const int MaxPending = 64;

    /// <summary>Lo que espera en cola un suceso hasta aplicarse (la sala aún cargando, el objeto aún sin crear).</summary>
    private const float PendingSeconds = 6f;

    /// <summary>Un golpe a una roca que esperaba un evento que su FSM no atendía se cuenta como perdido pasado esto.</summary>
    private const float ExpectSeconds = 0.5f;

    private const float RebuildSeconds = 0.3f;

    private enum Kind : byte {
        Break = 1,
        Rock = 2,
        Rosary = 3,
        Chest = 4
    }

    private sealed class Pending {
        public Kind Kind;
        public string Scene;
        public string Path;
        public int Seed;
        public float AngleMin;
        public float AngleMax;
        public float Multiplier;
        public int Value;
        public bool Heavy;
        public int Before = -1;
        public float Expires;
        public ushort From;
    }

    private static LootSync _active;

    /// <summary>Se está aplicando un suceso que llegó de otro PC: no se vuelve a mandar.</summary>
    private static bool _applying;

    /// <summary>Operaciones del mod (<see cref="RoomRecheck"/>) que rompen o abren sin mandar el suceso.</summary>
    private static int _quiet;

    /// <summary>Semilla exacta del <c>Break</c> que se está aplicando por un mensaje (la lee el parche de <c>Break</c>).</summary>
    public static int? RemoteSeed => _remoteSeed;

    private static int? _remoteSeed;

    /// <summary>FSM de roca a las que se les acaba de mandar el evento de golpe (el siguiente «Hit» es de aquí, no suyo).</summary>
    private static readonly Dictionary<Fsm, float> Expected = new();

    public static readonly MethodInfo BreakMethod =
        Lookup("Breakable.Break", () => AccessTools.Method(typeof(Breakable), "Break", new[] { typeof(float), typeof(float), typeof(float) }));

    private static readonly FieldInfo IsBrokenField = Lookup("Breakable.isBroken", () => AccessTools.Field(typeof(Breakable), "isBroken"));
    private static readonly PropertyInfo StateProperty = Lookup("RosaryCache.State", () => AccessTools.Property(typeof(RosaryCache), "State"));
    private static readonly FieldInfo StateField =
        StateProperty == null ? Lookup("RosaryCache.State (campo)", () => AccessTools.Field(typeof(RosaryCache), "State")) : null;

    /// <summary>Busca por reflexión sin tirar la sesión si el juego cambió de nombre o hay sobrecargas ambiguas.</summary>
    private static T Lookup<T>(string what, Func<T> find) where T : class {
        try {
            return find();
        } catch (Exception e) {
            Log.Warn($"Botín: no se pudo buscar {what} ({e.GetType().Name}: {e.Message})");
            return null;
        }
    }

    private readonly List<Pending> _pending = new();
    private readonly Dictionary<string, Breakable> _breakables = new();
    private readonly Dictionary<string, RosaryCache> _caches = new();
    private readonly Dictionary<string, PlayMakerFSM> _rocks = new();
    private readonly Dictionary<string, PlayMakerFSM> _chests = new();
    private readonly int[] _sent = new int[5];
    private readonly int[] _received = new int[5];
    private readonly int[] _applied = new int[5];
    private readonly int[] _dropped = new int[5];
    private GameSession _session;
    private string _scene = string.Empty;
    private bool _mapsStale = true;
    private float _lastRebuild = float.NegativeInfinity;

    static LootSync() {
        MessageRoutes.Register(Message, Route.SameScene, reliable: true);
        RoomIndex.Track<Breakable>();
        RoomIndex.Track<RosaryCache>();
        RoomIndex.Track<PlayMakerFSM>();
    }

    public void Attach(GameSession session) {
        _session = session;
        _active = this;
        Clear();
        LootSeeds.Reset();
        LootSeeds.Enabled = true;
        session.On(Message, OnMessage);
        Log.Info($"Botín: sembrado del azar activo (Break={(BreakMethod != null ? "sí" : "NO")}, isBroken={(IsBrokenField != null ? "sí" : "NO")})");
    }

    public void Detach() {
        if (_session != null) {
            _session.On(Message, null);
        }

        if (_active == this) {
            _active = null;
        }

        LootSeeds.Enabled = false;
        LootSeeds.Reset();
        _session = null;
        Clear();
        Array.Clear(_sent, 0, _sent.Length);
        Array.Clear(_received, 0, _received.Length);
        Array.Clear(_applied, 0, _applied.Length);
        Array.Clear(_dropped, 0, _dropped.Length);
    }

    private void Clear() {
        _pending.Clear();
        _breakables.Clear();
        _caches.Clear();
        _rocks.Clear();
        _chests.Clear();
        Expected.Clear();
        _mapsStale = true;
        _applying = false;
        _quiet = 0;
        _remoteSeed = null;
        _scene = string.Empty;
    }

    /// <summary>Si <see cref="RoomRecheck"/> debe esperar con el cambio guardado de este rompible: hay un mensaje en cola suyo.</summary>
    public static bool BreakPending(Breakable breakable) {
        var sync = _active;
        if (sync == null || sync._pending.Count == 0 || breakable == null) {
            return false;
        }

        var path = LootSeeds.RoomPath(breakable.transform);
        foreach (var pending in sync._pending) {
            if (pending.Kind == Kind.Break && pending.Path == path) {
                return true;
            }
        }

        return false;
    }

    /// <summary>Rompe o abre sin avisar a los demás (lo que hace el mod al aplicar el cambio guardado de otro PC).</summary>
    public static void Quiet(Action action) {
        _quiet++;
        try {
            action();
        } finally {
            _quiet--;
        }
    }

    public static bool IsBroken(Breakable breakable) {
        try {
            return IsBrokenField != null && breakable != null && (bool) IsBrokenField.GetValue(breakable);
        } catch (Exception) {
            return false;
        }
    }

    // =====================================================================================================
    // Enviar (lo llaman los ganchos de LootHooks)
    // =====================================================================================================

    /// <summary>Un rompible se rompe en este PC por su propio golpe: se avisa con la semilla de su botín.</summary>
    public static void OnLocalBreak(Breakable breakable, LootSeeds.Scope scope, float angleMin, float angleMax, float multiplier) {
        var sync = _active;
        if (sync == null || _applying || _quiet > 0 || !scope.Active) {
            return;
        }

        var path = LootSeeds.RoomPath(breakable.transform);
        sync.Send(Kind.Break, path, writer => {
            writer.WriteInt(scope.Seed);
            writer.WriteFloat(angleMin);
            writer.WriteFloat(angleMax);
            writer.WriteFloat(multiplier);
        }, $"rotura (semilla {scope.Seed})");
    }

    /// <summary>Un golpe de aquí cambió el estado de un depósito de rosarios: se avisa del estado nuevo.</summary>
    public static void OnLocalRosary(RosaryCache cache, int before) {
        var sync = _active;
        if (sync == null || _applying || _quiet > 0 || cache == null || Coop.IsMirrorCopy(cache.transform)) {
            return;
        }

        var state = GetState(cache);
        sync.Send(Kind.Rosary, LootSeeds.RoomPath(cache.transform), writer => {
            writer.WriteInt(state);
            writer.WriteInt(before);
        }, $"depósito en estado {state} (antes {before})");
    }

    /// <summary>Entró en un estado una FSM de roca o de cofre de este PC: si es un golpe o una apertura de aquí, se avisa.</summary>
    public static void OnStateEntered(Fsm fsm, FsmState state) {
        var sync = _active;
        if (sync == null || fsm == null || state == null) {
            return;
        }

        var name = fsm.Name;
        var go = fsm.GameObject;
        if (go == null || Coop.IsMirrorCopy(go.transform)) {
            return;
        }

        if (name == RockFsm && (state.Name == RockHitState || state.Name == RockHeavyState)) {
            if (_applying) {
                // El golpe repetido entró ya durante el evento: la marca de eco ya no hace falta, y si se quedaba se tragaba
                // el siguiente golpe de verdad de este PC
                Expected.Remove(fsm);
                return;
            }

            if (ConsumeExpected(fsm)) {
                return;
            }

            var hits = fsm.Variables.FindFsmInt(RockHitsVariable);
            var after = hits != null ? hits.Value : -1;
            var heavy = state.Name == RockHeavyState;
            sync.Send(Kind.Rock, LootSeeds.RoomPath(go.transform), writer => {
                writer.WriteBool(heavy);
                writer.WriteInt(after);
            }, $"{(heavy ? "golpe fuerte" : "golpe")} a una roca (le quedan {after})");
        } else if (name == ChestFsm && state.Name == ChestOpenState) {
            if (_applying) {
                return;
            }

            sync.Send(Kind.Chest, LootSeeds.RoomPath(go.transform), _ => { }, "cofre abierto");
        }
    }

    private static bool ConsumeExpected(Fsm fsm) {
        if (Expected.Count == 0 || !Expected.TryGetValue(fsm, out var until)) {
            return false;
        }

        Expected.Remove(fsm);
        return Time.unscaledTime <= until;
    }

    private bool Send(Kind kind, string path, Action<PacketWriter> body, string what) {
        if (_session == null || !_session.CanSend) {
            return false;
        }

        var scene = LootSeeds.SceneName();
        if (scene.Length == 0 || Encoding.UTF8.GetByteCount(path) > MaxPathBytes || Encoding.UTF8.GetByteCount(scene) > MaxSceneBytes) {
            return false;
        }

        try {
            var writer = _session.Begin(Message);
            writer.WriteByte((byte) kind);
            writer.WriteString(scene);
            writer.WriteString(path);
            body(writer);
            _session.End();
        } catch (Exception e) {
            Log.Error($"Botín: no se pudo enviar {what} en {scene}/{path}", e);
            return false;
        }

        _sent[(int) kind]++;
        Log.Info($"Botín: envío {what} en {scene}/{path}");
        return true;
    }

    // =====================================================================================================
    // Recibir
    // =====================================================================================================

    private void OnMessage(SessionPlayer from, PacketReader reader) {
        var kind = (Kind) reader.ReadByte();
        var scene = reader.ReadString(MaxSceneBytes);
        var path = reader.ReadString(MaxPathBytes);
        var pending = new Pending { Kind = kind, Scene = scene, Path = path, Expires = Time.unscaledTime + PendingSeconds };
        switch (kind) {
            case Kind.Break:
                pending.Seed = reader.ReadInt();
                pending.AngleMin = reader.ReadFloat();
                pending.AngleMax = reader.ReadFloat();
                pending.Multiplier = reader.ReadFloat();
                if (!Valid(pending.AngleMin, 1000f) || !Valid(pending.AngleMax, 1000f) || !Valid(pending.Multiplier, 100f)) {
                    return;
                }

                break;
            case Kind.Rock:
                pending.Heavy = reader.ReadBool();
                pending.Value = reader.ReadInt();
                if (pending.Value < -1 || pending.Value > 10000) {
                    return;
                }

                break;
            case Kind.Rosary:
                pending.Value = reader.ReadInt();
                pending.Before = reader.ReadInt();
                if (pending.Value < 0 || pending.Value > 64) {
                    return;
                }

                break;
            case Kind.Chest:
                break;
            default:
                return;
        }

        if (from == null || from.IsLocal || scene.Length == 0 || path.Length == 0 || _pending.Count >= MaxPending) {
            return;
        }

        pending.From = from.Id;
        _received[(int) kind]++;
        Log.Info($"Botín: recibo {Describe(pending)} en {scene}/{path} de {from.Id}");
        _pending.Add(pending);
    }

    private static bool Valid(float value, float limit) => !float.IsNaN(value) && !float.IsInfinity(value) && Mathf.Abs(value) <= limit;

    private static string Describe(Pending p) => p.Kind switch {
        Kind.Break => $"rotura (semilla {p.Seed})",
        Kind.Rock => $"{(p.Heavy ? "golpe fuerte" : "golpe")} a una roca (le quedan {p.Value})",
        Kind.Rosary => $"depósito en estado {p.Value}",
        _ => "cofre abierto"
    };

    /// <summary>Llamar cada frame con la sala actual, antes que <see cref="RoomRecheck"/>.</summary>
    public void Update(string scene) {
        if (_session == null) {
            return;
        }

        if (scene != _scene) {
            _scene = scene;
            _mapsStale = true;
            Expected.Clear();
        }

        if (_pending.Count == 0) {
            return;
        }

        var hero = HeroController.instance;
        var gm = GameManager.instance;
        if (hero == null || gm == null || gm.IsInSceneTransition) {
            return;
        }

        var now = Time.unscaledTime;
        for (var i = 0; i < _pending.Count; i++) {
            var pending = _pending[i];
            if (now > pending.Expires) {
                _dropped[(int) pending.Kind]++;
                Log.Warn($"Botín: se descarta {Describe(pending)} en {pending.Scene}/{pending.Path}: no se pudo aplicar a tiempo");
                _pending.RemoveAt(i--);
                continue;
            }

            if (scene.Length == 0) {
                continue;
            }

            if (pending.Scene != scene) {
                _dropped[(int) pending.Kind]++;
                Log.Info($"Botín: se descarta {Describe(pending)} en {pending.Scene}/{pending.Path}: este PC ya no está en esa sala");
                _pending.RemoveAt(i--);
                continue;
            }

            bool done;
            try {
                done = TryApply(pending);
            } catch (Exception e) {
                Log.Error($"Botín: aplicar {Describe(pending)} en {pending.Scene}/{pending.Path}", e);
                _dropped[(int) pending.Kind]++;
                done = true;
            }

            if (done) {
                _pending.RemoveAt(i--);
            }
        }
    }

    /// <summary>Aplica un suceso; false si hay que reintentar (el objeto aún no existe o la FSM no atiende el evento).</summary>
    private bool TryApply(Pending p) {
        switch (p.Kind) {
            case Kind.Break: {
                var breakable = Find(_breakables, p.Path, RebuildKind.Breakables);
                if (breakable == null) {
                    return false;
                }

                if (IsBroken(breakable)) {
                    Log.Info($"Botín: {p.Path} ya estaba roto aquí; no se repite");
                    _applied[(int) p.Kind]++;
                    return true;
                }

                if (BreakMethod == null) {
                    return true;
                }

                _applying = true;
                _remoteSeed = p.Seed;
                try {
                    PartnerVibration.Mute(() => BreakMethod.Invoke(breakable, new object[] { p.AngleMin, p.AngleMax, p.Multiplier }));
                } finally {
                    _remoteSeed = null;
                    _applying = false;
                }

                _applied[(int) p.Kind]++;
                Log.Info($"Botín: {p.Path} se rompe aquí con la semilla {p.Seed}");
                return true;
            }

            case Kind.Rock: {
                var fsm = Find(_rocks, p.Path, RebuildKind.Fsms);
                if (fsm == null) {
                    return false;
                }

                var hits = fsm.FsmVariables.FindFsmInt(RockHitsVariable);
                if (hits != null && p.Value >= 0 && hits.Value <= p.Value) {
                    Log.Info($"Botín: la roca {p.Path} ya tiene {hits.Value} golpes (≤ {p.Value}); no se resta otra vez");
                    _applied[(int) p.Kind]++;
                    return true;
                }

                // El golpe fuerte va por el mismo evento que el del juego («HEAVY» → «Heavy Break»): con el mismo contador de
                // golpes sortea con la misma semilla
                var rockEvent = p.Heavy && ListensTo(fsm, RockHeavyEvent) ? RockHeavyEvent : RockHitEvent;
                if (!ListensTo(fsm, rockEvent)) {
                    return false;
                }

                _applying = true;
                Expected[fsm.Fsm] = Time.unscaledTime + ExpectSeconds;
                try {
                    PartnerVibration.Mute(() => fsm.SendEvent(rockEvent));
                } finally {
                    _applying = false;
                }

                _applied[(int) p.Kind]++;
                Log.Info($"Botín: la roca {p.Path} recibe el golpe de otro PC ({(p.Heavy ? "fuerte" : "normal")})");
                return true;
            }

            case Kind.Rosary: {
                var cache = Find(_caches, p.Path, RebuildKind.Caches);
                if (cache == null) {
                    return false;
                }

                var before = GetState(cache);
                if (before >= p.Value) {
                    Log.Info($"Botín: el depósito {p.Path} ya está en el estado {before} (≥ {p.Value})");
                    _applied[(int) p.Kind]++;
                    return true;
                }

                // Vaciado de un solo golpe (explosión, golpe fuerte, rayo): se repite igual, con un solo golpe que lo vacía, así
                // sortea con la misma semilla (la del estado de antes) y los rosarios caen en el mismo sitio
                if (p.Before >= 0 && before == p.Before && p.Value - p.Before > 1) {
                    var previous = _applying;
                    _applying = true;
                    try {
                        PartnerVibration.Mute(() => cache.Hit(FakeHit(AttackTypes.Explosion)));
                    } catch (Exception e) {
                        Log.Warn($"Botín: la explosión de mentira al depósito falló ({e.GetType().Name}: {e.Message})");
                    } finally {
                        _applying = previous;
                    }
                }

                AdvanceRosary(cache, p.Value);
                _applied[(int) p.Kind]++;
                Log.Info($"Botín: el depósito {p.Path} pasa del estado {before} al {GetState(cache)} (pedido {p.Value})");
                return true;
            }

            case Kind.Chest: {
                var fsm = Find(_chests, p.Path, RebuildKind.Fsms);
                if (fsm == null) {
                    return false;
                }

                if (OpenChest(fsm.gameObject)) {
                    _applied[(int) p.Kind]++;
                    Log.Info($"Botín: el cofre {p.Path} se abre aquí");
                } else {
                    Log.Info($"Botín: el cofre {p.Path} ya estaba abierto aquí");
                }

                return true;
            }
        }

        return true;
    }

    // =====================================================================================================
    // Cofres, depósitos y rocas
    // =====================================================================================================

    /// <summary>
    /// Abre un cofre como si lo hubiera golpeado un compañero: su FSM entra en «Open» (pone «Activated» y sigue a «Spawn
    /// Items», que suelta su botín sembrado). Desde «Range?» no se puede: allí se mira la distancia a la Hornet de aquí.
    /// Devuelve false si no es un cofre, no se puede o ya está abierto.
    /// </summary>
    public static bool OpenChest(GameObject go) {
        if (go == null) {
            return false;
        }

        foreach (var fsm in go.GetComponents<PlayMakerFSM>()) {
            if (fsm.FsmName != ChestFsm || fsm.Fsm == null) {
                continue;
            }

            var inner = fsm.Fsm;
            if (inner.GetState(ChestOpenState) == null || !fsm.gameObject.activeInHierarchy ||
                fsm.FsmVariables.FindFsmBool(ChestActivatedVariable) is { Value: true }) {
                return false;
            }

            var previous = _applying;
            _applying = true;
            FsmExecutionStack.PushFsm(inner);
            try {
                PartnerVibration.Mute(() => {
                    inner.SetState(ChestOpenState);
                    inner.UpdateStateChanges();
                });
            } finally {
                FsmExecutionStack.PopFsm();
                _applying = previous;
            }

            return true;
        }

        return false;
    }

    public static int GetState(RosaryCache cache) {
        try {
            if (StateProperty != null) {
                return Convert.ToInt32(StateProperty.GetValue(cache, null));
            }

            return StateField != null ? Convert.ToInt32(StateField.GetValue(cache)) : 0;
        } catch (Exception) {
            return 0;
        }
    }

    private static void SetState(RosaryCache cache, int value) {
        if (StateProperty != null) {
            StateProperty.SetValue(cache, Convert.ChangeType(value, StateProperty.PropertyType), null);
        } else if (StateField != null) {
            StateField.SetValue(cache, Convert.ChangeType(value, StateField.FieldType));
        }
    }

    /// <summary>
    /// El depósito avanza hasta <paramref name="target"/> con su propio <c>Hit</c> (efectos, sonido, guardado y su
    /// lanzamiento sembrado con el mismo estado de partida); si no avanza con un golpe de mentira, solo se iguala el estado.
    /// </summary>
    private static void AdvanceRosary(RosaryCache cache, int target) {
        var previous = _applying;
        _applying = true;
        try {
            for (var tries = 0; tries < 16 && GetState(cache) < target; tries++) {
                var before = GetState(cache);
                try {
                    PartnerVibration.Mute(() => cache.Hit(FakeNailHit()));
                } catch (Exception e) {
                    Log.Warn($"Botín: el golpe de mentira al depósito falló ({e.GetType().Name}: {e.Message}); se sube el estado a mano");
                    break;
                }

                if (GetState(cache) == before) {
                    break;
                }
            }

            var current = GetState(cache);
            if (current < target) {
                // Sin su golpe no hay lanzamiento que repetir (DoFling vive dentro de Hit): solo se iguala el estado
                Log.Warn($"Botín: el depósito no avanzó con el golpe de mentira; se pone a mano de {current} a {target}, sin su lanzamiento");
                SetState(cache, target);
            }
        } finally {
            _applying = previous;
        }
    }

    private static HitInstance FakeNailHit() => FakeHit(AttackTypes.Nail);

    private static HitInstance FakeHit(AttackTypes type) {
        var hero = HeroController.instance;
        return new HitInstance {
            Source = hero != null ? hero.gameObject : null,
            AttackType = type,
            DamageDealt = 1,
            Multiplier = 1f,
            MagnitudeMultiplier = 1f,
            IsFirstHit = true
        };
    }

    private static bool ListensTo(PlayMakerFSM fsm, string eventName) {
        var state = fsm.Fsm?.ActiveState;
        if (state == null) {
            return false;
        }

        foreach (var transition in state.Transitions) {
            if (transition.EventName == eventName) {
                return true;
            }
        }

        return false;
    }

    // =====================================================================================================
    // Buscar por ruta
    // =====================================================================================================

    private enum RebuildKind {
        Breakables,
        Caches,
        Fsms
    }

    private T Find<T>(Dictionary<string, T> map, string path, RebuildKind kind) where T : Component {
        if (_mapsStale) {
            Rebuild();
        }

        if (map.TryGetValue(path, out var found) && found != null) {
            return found;
        }

        // Puede que el objeto se creara después de mirar la sala: se vuelve a mirar, como mucho cada 0,3 s
        if (Time.unscaledTime - _lastRebuild >= RebuildSeconds) {
            Rebuild();
            if (map.TryGetValue(path, out found) && found != null) {
                return found;
            }
        }

        return null;
    }

    private void Rebuild() {
        _mapsStale = false;
        _lastRebuild = Time.unscaledTime;
        _breakables.Clear();
        _caches.Clear();
        _rocks.Clear();
        _chests.Clear();
        // Con la lista de la sala anterior los mapas saldrían con objetos que ya no son: se queda por rehacer
        if (!RoomIndex.Ready) {
            _mapsStale = true;
            return;
        }

        foreach (var breakable in AllInRoom<Breakable>()) {
            Add(_breakables, LootSeeds.RoomPath(breakable.transform), breakable);
        }

        foreach (var cache in AllInRoom<RosaryCache>()) {
            Add(_caches, LootSeeds.RoomPath(cache.transform), cache);
        }

        foreach (var fsm in AllInRoom<PlayMakerFSM>()) {
            if (fsm.FsmName == RockFsm) {
                Add(_rocks, LootSeeds.RoomPath(fsm.transform), fsm);
            } else if (fsm.FsmName == ChestFsm) {
                Add(_chests, LootSeeds.RoomPath(fsm.transform), fsm);
            }
        }
    }

    /// <summary>Apunta el objeto con su ruta; si dos comparten ruta (clones del mismo nombre), gana el primero.</summary>
    private static void Add<T>(Dictionary<string, T> map, string path, T item) {
        if (!map.ContainsKey(path)) {
            map[path] = item;
        }
    }

    private static IEnumerable<T> AllInRoom<T>() where T : Component {
        foreach (var item in RoomIndex.All<T>()) {
            if (item == null) {
                continue;
            }

            var scene = item.gameObject.scene;
            if (scene.IsValid() && scene.name != "DontDestroyOnLoad" && scene.name != "HideAndDontSave" &&
                !Coop.IsMirrorCopy(item.transform)) {
                yield return item;
            }
        }
    }

    // =====================================================================================================
    // Órdenes de prueba
    // =====================================================================================================

    /// <summary>Diagnóstico del botín: <c>info|seed|break &lt;ruta&gt;|rock &lt;ruta&gt;|chest &lt;ruta&gt;|near</c>.</summary>
    public string Command(string arg) {
        arg = (arg ?? string.Empty).Trim();
        var space = arg.IndexOf(' ');
        var verb = (space < 0 ? arg : arg.Substring(0, space)).ToLowerInvariant();
        var rest = space < 0 ? string.Empty : arg.Substring(space + 1).Trim();
        switch (verb) {
            case "info":
            case "":
                return Info();
            case "seed":
                return LootSeeds.Describe(true);
            case "near":
                return Near();
            case "break":
                return TestBreak(rest);
            case "rock":
                return TestRock(rest);
            case "chest":
                return TestChest(rest);
            default:
                return "loot info|seed|break <ruta>|rock <ruta>|chest <ruta>|near";
        }
    }

    private string Info() {
        var text = new StringBuilder();
        text.Append(LootSeeds.Describe(false));
        string[] names = { "", "rotura", "roca", "depósito", "cofre" };
        for (var i = 1; i < names.Length; i++) {
            text.Append($"\n  {names[i]}: enviados {_sent[i]}, recibidos {_received[i]}, aplicados {_applied[i]}, descartados {_dropped[i]}");
        }

        text.Append($"\n  en cola {_pending.Count}");
        return text.ToString();
    }

    /// <summary>Busca por ruta exacta o, si no, por la única que la contiene (para escribirla corta).</summary>
    private T FindForTest<T>(Dictionary<string, T> map, string path, RebuildKind kind, out string error) where T : Component {
        error = null;
        Rebuild();
        if (map.TryGetValue(path, out var exact)) {
            return exact;
        }

        T match = null;
        foreach (var pair in map) {
            if (pair.Key.IndexOf(path, StringComparison.OrdinalIgnoreCase) < 0) {
                continue;
            }

            if (match != null) {
                error = $"«{path}» coincide con varios (pruebe con near)";
                return null;
            }

            match = pair.Value;
        }

        if (match == null) {
            error = $"no hay nada con la ruta «{path}» en esta sala";
        }

        return match;
    }

    private string TestBreak(string path) {
        var breakable = FindForTest(_breakables, path, RebuildKind.Breakables, out var error);
        if (breakable == null) {
            return error;
        }

        if (IsBroken(breakable) || BreakMethod == null) {
            return $"{LootSeeds.RoomPath(breakable.transform)} ya está roto";
        }

        BreakMethod.Invoke(breakable, new object[] { 70f, 110f, 1f });
        return $"roto {LootSeeds.RoomPath(breakable.transform)} (como un golpe de aquí: se avisa a los demás)";
    }

    private string TestRock(string path) {
        var fsm = FindForTest(_rocks, path, RebuildKind.Fsms, out var error);
        if (fsm == null) {
            return error;
        }

        if (!ListensTo(fsm, RockHitEvent)) {
            return $"{LootSeeds.RoomPath(fsm.transform)}: su FSM está en {fsm.ActiveStateName} y no atiende el golpe";
        }

        fsm.SendEvent(RockHitEvent);
        return $"golpe a {LootSeeds.RoomPath(fsm.transform)} (como uno de aquí: se avisa a los demás)";
    }

    private string TestChest(string path) {
        var fsm = FindForTest(_chests, path, RebuildKind.Fsms, out var error);
        if (fsm == null) {
            return error;
        }

        // Como un golpe de aquí: entra en «Open» sin marcar el suceso como llegado de fuera
        var inner = fsm.Fsm;
        if (inner.GetState(ChestOpenState) == null || fsm.FsmVariables.FindFsmBool(ChestActivatedVariable) is { Value: true }) {
            return $"{LootSeeds.RoomPath(fsm.transform)} ya está abierto o no tiene «Open»";
        }

        FsmExecutionStack.PushFsm(inner);
        try {
            inner.SetState(ChestOpenState);
            inner.UpdateStateChanges();
        } finally {
            FsmExecutionStack.PopFsm();
        }

        return $"abierto {LootSeeds.RoomPath(fsm.transform)} (se avisa a los demás)";
    }

    private string Near() {
        Rebuild();
        var hero = HeroController.instance;
        var origin = hero != null ? hero.transform.position : Vector3.zero;
        var text = new StringBuilder($"sala {LootSeeds.SceneName()}: {_breakables.Count} rompibles, {_rocks.Count} rocas, " +
                                     $"{_caches.Count} depósitos, {_chests.Count} cofres");
        AppendNear(text, "rompible", _breakables, origin, b => IsBroken(b) ? "roto" : "entero");
        AppendNear(text, "roca", _rocks, origin, f => {
            var hits = f.FsmVariables.FindFsmInt(RockHitsVariable);
            return $"{f.ActiveStateName}, golpes {(hits != null ? hits.Value.ToString() : "?")}";
        });
        AppendNear(text, "depósito", _caches, origin, c => $"estado {GetState(c)}");
        AppendNear(text, "cofre", _chests, origin, f => {
            var activated = f.FsmVariables.FindFsmBool(ChestActivatedVariable);
            return $"{f.ActiveStateName}, abierto {(activated != null ? activated.Value.ToString() : "?")}";
        });
        return text.ToString();
    }

    private static void AppendNear<T>(StringBuilder text, string label, Dictionary<string, T> map, Vector3 origin, Func<T, string> state)
        where T : Component {
        var list = new List<KeyValuePair<string, T>>(map);
        list.RemoveAll(pair => pair.Value == null);
        list.Sort((a, b) => (a.Value.transform.position - origin).sqrMagnitude.CompareTo((b.Value.transform.position - origin).sqrMagnitude));
        for (var i = 0; i < list.Count && i < 15; i++) {
            var at = list[i].Value.transform.position;
            var distance = Vector3.Distance(at, origin);
            text.Append($"\n  {label} {list[i].Key} ({distance:0.0} u, en {at.x:0.0} {at.y:0.0}): {state(list[i].Value)}");
        }
    }
}
