using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.Features;

/// <summary>
/// La pesca del insecto del bote (Sea of Sorrow, <c>Bay_Open_Sea</c>) como competencia: todos en el mismo mar, con los
/// mismos peces en todas las pantallas, y cada pez cuenta para quien lo mata.
/// <list type="bullet">
/// <item>Para entrar, quien acepta la pesca en Bay_01 invita a los de la sala (<see cref="TravelInvite"/>: pausa →
/// Compañeros → «Viajar también»). Al llegar, el juego se queda en su primer segundo (el reloj quieto y sin peces) hasta
/// que están todos los que hay en el mar, o hasta <see cref="JoinWaitSeconds"/> si alguien sigue en Bay_01 y aún puede
/// aceptar. Quien llega con la partida empezada entra con el tiempo que queda.</item>
/// <item>Los peces los crea y los mueve el PC que manda en la sala (su FSM «Fish Spawn Control» y la «Pattern Control» de
/// cada pez). En los demás, «Fish Spawn Control» se queda quieta y cada pez es una copia que sigue al original: misma
/// variante, misma entrada, y su posición y velocidad unas 15 veces por segundo.</item>
/// <item>Un golpe en un PC que no manda da la respuesta en su Hornet (rebote y destello) y se manda al que manda, que lo
/// aplica al pez de verdad sin mover a su propia Hornet. Quien mata al pez se apunta; cuando el pez cae en la red, el punto
/// (<c>BoatbugGameScore</c> y el contador del juego) es de ese jugador, y la red se llena en todos.</item>
/// <item>El reloj del que manda vale para todos; cuando se le acaba, o cancela con el Needolin, se acaba para todos.
/// Arriba se ven los puntos de cada uno; quién ganó se dice al volver al muelle, cuando ya no hay charla. El premio y las entradas del diario son de cada personaje,
/// con sus propios puntos.</item>
/// </list>
/// </summary>
internal sealed class CatchingGameSync {
    /// <summary>El reloj y los peces vivos (el que manda → la sala, no fiable).</summary>
    public const MessageType StateMessage = (MessageType) 138;

    /// <summary>Listo, empieza, pez nuevo, golpe, muerte, red, se fue, fin y puntos (→ la sala, fiable).</summary>
    public const MessageType EventMessage = (MessageType) 139;

    /// <summary>Un golpe a un pez en un PC que no manda (→ el que manda en la sala, fiable).</summary>
    public const MessageType HitMessage = (MessageType) 140;

    public const string Room = "Bay_Open_Sea";

    /// <summary>La sala desde la que se invita (donde está el insecto del bote).</summary>
    private const string DockRoom = "Bay_01";

    private const string ControlObject = "Catching Game Control";
    private const string GameFsmName = "Game Control";
    private const string SpawnFsmName = "Fish Spawn Control";
    private const string FishFsmName = "Pattern Control";
    private const string PlayingState = "Game In Progress";
    private const string InertState = "Inert";
    private const string SpawnState = "Spawn Fish";
    private const string TimerVariable = "Game Timer";

    /// <summary>Lo que dura la partida («Begin!» pone el reloj a 45).</summary>
    private const float GameSeconds = 45f;

    /// <summary>Lo que se espera a quien sigue en Bay_01 (puede aceptar la invitación) antes de empezar sin él.</summary>
    public const float JoinWaitSeconds = 20f;

    /// <summary>
    /// Lo que dura la invitación: quien la manda tarda unos 15 s en llegar a la partida (entrada y charla del insecto) y
    /// desde ahí aún espera <see cref="JoinWaitSeconds"/>; después de empezar también se puede entrar, con el tiempo que quede.
    /// </summary>
    public const float InviteSeconds = 40f;

    /// <summary>Lo que se espera a quien ya está en el mar y aún no llegó a la partida (su entrada y su charla).</summary>
    private const float ArrivalWaitSeconds = 60f;

    private const float StateInterval = 1f / 15f;
    private const float ReadyInterval = 1f;

    /// <summary>Un «listo» más viejo que esto ya no cuenta.</summary>
    private const float ReadyExpireSeconds = 3f;

    private const float WaitNoticeInterval = 3f;
    private const float SearchSeconds = 0.5f;

    /// <summary>Tras acabar la partida propia, lo que se espera a las últimas redes antes de decir quién ganó.</summary>
    private const float ResultDelay = 4f;

    private const float ShowAfterSeconds = 6f;

    /// <summary>Lo que se extrapola como mucho una posición del que manda.</summary>
    private const float MaxExtrapolation = 0.3f;

    /// <summary>A partir de esta distancia, la copia del pez salta al sitio en vez de acercarse.</summary>
    private const float SnapDistance = 3f;

    private const int MaxFishPerState = 48;
    private const int MaxFishValue = 20;
    private const int MaxScore = 999;
    private const float MaxCoordinate = 100000f;

    private const byte KindReady = 0;
    private const byte KindGo = 1;
    private const byte KindSpawn = 2;
    private const byte KindHit = 3;
    private const byte KindDead = 4;
    private const byte KindCaught = 5;
    private const byte KindGone = 6;
    private const byte KindEnd = 7;
    private const byte KindScore = 8;

    private static readonly AccessTools.FieldRef<CatchingGameFish, BounceBalloon> BalloonRef =
        AccessTools.FieldRefAccess<CatchingGameFish, BounceBalloon>("balloon");

    private static readonly AccessTools.FieldRef<CatchingGameFish, EnemyHitEffectsRegular> HitEffectRef =
        AccessTools.FieldRefAccess<CatchingGameFish, EnemyHitEffectsRegular>("hitEffect");

    private static readonly AccessTools.FieldRef<CatchingGameFish, PlayMakerFSM> EventTargetRef =
        AccessTools.FieldRefAccess<CatchingGameFish, PlayMakerFSM>("eventTarget");

    private static readonly AccessTools.FieldRef<CatchingGameCatcher, CatchingGameNet[]> NetsRef =
        AccessTools.FieldRefAccess<CatchingGameCatcher, CatchingGameNet[]>("nets");

    private static readonly AccessTools.FieldRef<CatchingGameCatcher, SimpleCounter> CounterRef =
        AccessTools.FieldRefAccess<CatchingGameCatcher, SimpleCounter>("counter");

    private static CatchingGameSync _active;

    /// <summary>El jugador cuyo golpe se está aplicando en el pez de verdad (0: ninguno de fuera).</summary>
    private static ushort _remoteHitter;

    /// <summary>Una copia de pez en un PC que no manda.</summary>
    private sealed class Puppet {
        public CatchingGameFish Fish;
        public Rigidbody2D Body;
        public RigidbodyType2D BodyType;
        public PlayMakerFSM Fsm;

        /// <summary>El pez del que es copia (para saber si un aviso repetido es el mismo pez).</summary>
        public string Prefab;

        public Vector2 Position;
        public Vector2 Velocity;
        public float At;
        public bool Dead;
    }

    private sealed class Score {
        public int Points;
        public bool Done;
    }

    private GameSession _session;
    private string _scene;
    private float _nextSearch;
    private PlayMakerFSM _gameFsm;
    private PlayMakerFSM _spawnFsm;
    private CatchingGameCatcher _catcher;

    /// <summary>La partida de ahora (la elige quien manda al empezar; 0: ninguna).</summary>
    private uint _round;

    private bool _started;

    /// <summary>Si en esta partida este PC siguió los peces de otro (su FSM de peces quieta en <see cref="InertState"/>).</summary>
    private bool _ranAsPuppet;

    private bool _wasPlaying;
    private bool _localDone;
    private float _holdSince = -1f;
    private float _nextReady;
    private float _nextWaitNotice;
    private float _nextState;
    private float _nextScore;
    private int _sentScore = -1;
    private bool _sentDone;

    /// <summary>Quien manda: el último «listo» de cada uno.</summary>
    private readonly Dictionary<ushort, float> _ready = new();

    /// <summary>
    /// Dueño: cuándo se le reenviaron por última vez los peces vivos a cada jugador que llega tarde. Su «listo» se repite cada
    /// segundo hasta que le llega el «ya»: sin esto, cada repetición mandaba otra vez todos los peces como mensajes fiables.
    /// </summary>
    private readonly Dictionary<ushort, float> _fishResentAt = new();

    private const float FishResendSeconds = 5f;

    /// <summary>Quien manda: los peces de la partida y quién mató a cada uno.</summary>
    private readonly Dictionary<CatchingGameFish, ushort> _ids = new();

    private readonly Dictionary<ushort, CatchingGameFish> _fishById = new();
    private readonly Dictionary<ushort, ushort> _killers = new();

    /// <summary>Quien manda: el pez y la entrada de cada uno (para enseñárselos a quien llega con la partida empezada).</summary>
    private readonly Dictionary<ushort, (string Prefab, string Entry)> _spawnInfo = new();
    private ushort _nextId;

    /// <summary>Los demás: las copias de los peces del que manda.</summary>
    private readonly Dictionary<ushort, Puppet> _puppets = new();

    private readonly Dictionary<CatchingGameFish, ushort> _puppetIds = new();
    private readonly Dictionary<string, GameObject> _prefabs = new(StringComparer.Ordinal);

    /// <summary>El reloj del que manda y cuándo llegó.</summary>
    private float _ownerTimer = GameSeconds;

    private float _ownerTimerAt = -1f;
    private bool _ownerEnded;

    private readonly Dictionary<ushort, Score> _scores = new();
    private float _resultAt = -1f;

    /// <summary>
    /// Quién ganó, guardado hasta que se pueda leer: al acabar, el insecto del bote habla y su cuadro tapa los avisos, y
    /// después viene la vuelta al muelle con la charla del premio. Se enseña al recuperar el mando fuera del mar.
    /// </summary>
    private string _pendingResult;

    private float _pendingSince;
    private RectTransform _panel;
    private Text _text;

    static CatchingGameSync() {
        MessageRoutes.Register(StateMessage, Route.SameScene, reliable: false);
        MessageRoutes.Register(EventMessage, Route.SameScene, reliable: true);
        MessageRoutes.Register(HitMessage, Route.SceneOwner, reliable: true);
        RoomIndex.Track<PlayMakerFSM>();
        RoomIndex.Track<CatchingGameCatcher>();
    }

    public static void Install(Harmony harmony) {
        var hit = AccessTools.Method(typeof(CatchingGameFish), nameof(CatchingGameFish.Hit));
        var caught = AccessTools.Method(typeof(CatchingGameCatcher), "OnTriggerEntered");
        var balloon = AccessTools.Method(typeof(BounceBalloon), nameof(BounceBalloon.Hit));
        var enter = AccessTools.Method(typeof(Fsm), "EnterState", new[] { typeof(FsmState) });
        if (hit == null || caught == null || balloon == null || enter == null) {
            Log.Warn("Pesca en coop: no se encontraron los métodos de los peces, la red o las FSM; cada uno pescará solo");
            return;
        }

        harmony.Patch(hit, prefix: new HarmonyMethod(typeof(CatchingGameSync), nameof(FishHitPrefix)),
            postfix: new HarmonyMethod(typeof(CatchingGameSync), nameof(FishHitPostfix)));
        harmony.Patch(caught, prefix: new HarmonyMethod(typeof(CatchingGameSync), nameof(CatcherPrefix)));
        harmony.Patch(balloon, prefix: new HarmonyMethod(typeof(CatchingGameSync), nameof(BalloonHitPrefix)));
        harmony.Patch(enter, postfix: new HarmonyMethod(typeof(CatchingGameSync), nameof(EnterStatePostfix)));
    }

    public void Attach(GameSession session) {
        _session = session;
        Reset();
        session.On(StateMessage, OnState);
        session.On(EventMessage, OnEvent);
        session.On(HitMessage, OnHit);
        _active = this;
    }

    public void Detach() {
        if (_session != null) {
            _session.On(StateMessage, null);
            _session.On(EventMessage, null);
            _session.On(HitMessage, null);
        }

        if (_active == this) {
            _active = null;
        }

        // Sin partida compartida la pesca sigue sola en este PC: con su FSM de peces quieta no saldría ninguno más
        if (_scene == Room) {
            ResumeLocalSpawner("se cierra la partida en coop");
        }

        Reset();
        _pendingResult = null;
        _session = null;
        Hide();
    }

    private void Reset() {
        ReleasePuppets();
        _scene = null;
        _gameFsm = null;
        _spawnFsm = null;
        _catcher = null;
        _round = 0;
        _started = false;
        _ranAsPuppet = false;
        _wasPlaying = false;
        _localDone = false;
        _holdSince = -1f;
        _sentScore = -1;
        _sentDone = false;
        _ready.Clear();
        _fishResentAt.Clear();
        _ids.Clear();
        _fishById.Clear();
        _killers.Clear();
        _spawnInfo.Clear();
        _nextId = 0;
        _ownerTimer = GameSeconds;
        _ownerTimerAt = -1f;
        _ownerEnded = false;
        _scores.Clear();
        _resultAt = -1f;
    }

    private bool IsOwner => _session != null && _session.OwnerOf(Room) == _session.LocalId;

    /// <summary>En este PC los peces son copias de los del que manda.</summary>
    private bool PuppetMode => _started && _scene == Room && !IsOwner;

    /// <summary>En este PC están los peces de verdad de una partida compartida.</summary>
    private bool OwnerMode => _started && _scene == Room && IsOwner;

    /// <summary>Llamar cada frame con la sala actual.</summary>
    public void Update(string scene) {
        if (_session == null) {
            return;
        }

        if (scene != _scene) {
            if (_scene == Room) {
                Log.Info("Pesca en coop: este jugador sale del mar");
            }

            Reset();
            _scene = scene;
        }

        if (scene != Room) {
            ShowPendingResult();
            DrawScores();
            return;
        }

        if (!Find()) {
            return;
        }

        var now = Time.unscaledTime;
        var playing = _gameFsm.ActiveStateName == PlayingState;
        if (playing && !_started) {
            Hold(now);
        } else if (_started) {
            Run(now, playing);
        }

        if (_wasPlaying && !playing && _started && !_localDone) {
            LocalEnded(now);
        }

        _wasPlaying = playing;
        SendScore(now);
        if (_resultAt > 0f && now >= _resultAt) {
            _resultAt = -1f;
            Decide();
        }

        DrawScores();
    }

    private bool Find() {
        if (_gameFsm != null && _spawnFsm != null) {
            return true;
        }

        // Con la lista de la sala anterior podría tomar el juego de una escena igual que ya se va
        if (Time.unscaledTime < _nextSearch || !RoomIndex.IsReady<PlayMakerFSM>()) {
            return false;
        }

        _nextSearch = Time.unscaledTime + SearchSeconds;
        foreach (var fsm in RoomIndex.All<PlayMakerFSM>()) {
            if (fsm == null || fsm.gameObject.name != ControlObject || fsm.gameObject.scene.name != Room) {
                continue;
            }

            if (fsm.FsmName == GameFsmName) {
                _gameFsm = fsm;
            } else if (fsm.FsmName == SpawnFsmName) {
                _spawnFsm = fsm;
            }
        }

        _catcher = null;
        foreach (var catcher in RoomIndex.All<CatchingGameCatcher>()) {
            if (catcher != null) {
                _catcher = catcher;
                break;
            }
        }

        if (_gameFsm == null || _spawnFsm == null) {
            return false;
        }

        Log.Info($"Pesca en coop: juego encontrado (manda el jugador {_session.OwnerOf(Room)}; red {(_catcher != null ? "sí" : "no")})");
        return true;
    }

    // =====================================================================================================
    // Antes de empezar: todos juntos
    // =====================================================================================================

    /// <summary>La partida propia ya va, pero aún no empezó para todos: el reloj quieto y sin peces.</summary>
    private void Hold(float now) {
        if (_holdSince < 0f) {
            _holdSince = now;
            Log.Info("Pesca en coop: este jugador llega a la partida; se espera a los demás antes de soltar los peces");
        }

        SetTimer(GameSeconds);
        KeepSpawnerQuiet();
        if (!IsOwner) {
            if (now >= _nextReady) {
                _nextReady = now + ReadyInterval;
                SendEvent(KindReady, writer => { });
            }

            return;
        }

        var waiting = new List<string>();
        var atDock = false;
        var others = _session.Players.Where(player => !player.IsLocal).ToList();
        foreach (var player in others) {
            var inSea = player.Scene == Room;
            var ready = _ready.TryGetValue(player.Id, out var at) && now - at <= ReadyExpireSeconds;
            if (inSea && !ready && now - _holdSince < ArrivalWaitSeconds) {
                waiting.Add(player.Name);
            } else if (player.Scene == DockRoom && HostSettings.TravelTogether && now - _holdSince < JoinWaitSeconds) {
                waiting.Add(player.Name);
                atDock = true;
            }
        }

        if (waiting.Count == 0) {
            Start(now);
            return;
        }

        if (now >= _nextWaitNotice) {
            _nextWaitNotice = now + WaitNoticeInterval;
            // La cuenta atrás solo vale para quien sigue en el muelle; a quien ya está en el mar se le espera hasta que llegue
            var left = Mathf.CeilToInt(Mathf.Max(0f, JoinWaitSeconds - (now - _holdSince)));
            Notice.Show(atDock
                ? Lang.F("Pesca: esperando a {0} ({1} s)", "Fishing: waiting for {0} ({1} s)", string.Join(", ", waiting), left)
                : Lang.F("Pesca: esperando a {0}", "Fishing: waiting for {0}", string.Join(", ", waiting)),
                WaitNoticeInterval + 0.5f);
        }
    }

    /// <summary>Quien manda suelta los peces: empieza para todos.</summary>
    private void Start(float now) {
        _started = true;
        _round = (uint) UnityEngine.Random.Range(1, int.MaxValue);
        _scores.Clear();
        _ownerTimer = GameSeconds;
        _ownerTimerAt = now;
        SetTimer(GameSeconds);
        if (_spawnFsm.ActiveStateName == InertState) {
            _spawnFsm.SendEvent("BEGIN GAME");
        }

        var with = _session.Players.Where(player => !player.IsLocal && player.Scene == Room).Select(player => player.Name).ToList();
        Log.Info(with.Count == 0
            ? "Pesca en coop: empieza la partida (este jugador solo en el mar)"
            : $"Pesca en coop: empieza la partida con {string.Join(", ", with)}; los peces los lleva este PC");
        if (with.Count > 0) {
            Notice.Show(Lang.T("¡A pescar! Gana quien atrape más", "Start fishing! Whoever catches the most wins"), 3f);
        }

        SendGo();
    }

    private void SendGo() {
        var timer = CurrentTimer();
        SendEvent(KindGo, writer => {
            writer.WriteUInt(_round);
            writer.WriteFloat(timer);
        });
    }

    // =====================================================================================================
    // La partida
    // =====================================================================================================

    private void Run(float now, bool playing) {
        if (IsOwner) {
            if (_puppets.Count > 0) {
                // Quien mandaba se fue a mitad: sin sus peces no hay partida
                Log.Info("Pesca en coop: el que llevaba los peces salió; la partida se acaba aquí");
                ReleasePuppets();
                EndLocalGame();
                return;
            }

            if (_ranAsPuppet) {
                // Quien mandaba se fue entre dos tandas (sin peces vivos aquí): este PC pasa a llevar los peces de la
                // partida. Su FSM de peces estaba quieta en Inert; sin despertarla no salía ningún pez más
                _ranAsPuppet = false;
                if (playing && !_ownerEnded) {
                    ResumeLocalSpawner("este PC pasa a llevar los peces");
                }
            }

            if (playing) {
                _ownerTimer = CurrentTimer();
                _ownerTimerAt = now;
            }

            ForgetGoneFish();
            if (now >= _nextState && (playing || _ids.Count > 0)) {
                _nextState = now + StateInterval;
                SendState();
            }

            return;
        }

        _ranAsPuppet = true;
        KeepSpawnerQuiet();
        if (playing && _ownerTimerAt >= 0f) {
            SetTimer(Mathf.Max(0f, _ownerTimer - (now - _ownerTimerAt)));
        }

        if (playing && _ownerEnded) {
            EndLocalGame();
        }

        MovePuppets(now);
    }

    private void LocalEnded(float now) {
        _localDone = true;
        _resultAt = now + ResultDelay;
        Log.Info($"Pesca en coop: la partida acaba en este PC con {PlayerData.instance?.BoatbugGameScore ?? 0} peces");
        if (IsOwner) {
            _ownerEnded = true;
            SendEvent(KindEnd, writer => writer.WriteUInt(_round));
        }
    }

    /// <summary>Acaba la partida de este PC como cuando se le acaba el reloj.</summary>
    private void EndLocalGame() {
        if (_gameFsm != null && _gameFsm.ActiveStateName == PlayingState) {
            SetTimer(0f);
            _gameFsm.SendEvent("GAME END");
        }
    }

    private float CurrentTimer() {
        var timer = _gameFsm != null ? _gameFsm.FsmVariables.GetFsmFloat(TimerVariable) : null;
        return timer != null ? timer.Value : GameSeconds;
    }

    private void SetTimer(float value) {
        var timer = _gameFsm != null ? _gameFsm.FsmVariables.GetFsmFloat(TimerVariable) : null;
        if (timer != null) {
            timer.Value = value;
        }
    }

    /// <summary>Que la FSM de los peces de este PC no suelte ninguno (antes de empezar, o en los PC que no mandan).</summary>
    private void KeepSpawnerQuiet() {
        if (_spawnFsm != null && _spawnFsm.ActiveStateName != InertState) {
            _spawnFsm.Fsm.SetState(InertState);
        }
    }

    /// <summary>Despierta la FSM de los peces de este PC si la partida propia va y el mod la dejó quieta.</summary>
    private void ResumeLocalSpawner(string why) {
        if (_gameFsm == null || _spawnFsm == null || _gameFsm.ActiveStateName != PlayingState ||
            _spawnFsm.ActiveStateName != InertState) {
            return;
        }

        Log.Info($"Pesca en coop: {why}; los peces vuelven a salir en este PC");
        _spawnFsm.SendEvent("BEGIN GAME");
    }

    // =====================================================================================================
    // Quien manda: los peces de verdad
    // =====================================================================================================

    private static void EnterStatePostfix(Fsm __instance, FsmState __0) {
        try {
            if (__0 == null || __0.Name != SpawnState || __instance?.Name != SpawnFsmName) {
                return;
            }

            _active?.OwnerSpawned(__instance);
        } catch (Exception e) {
            Log.Warn($"Pesca en coop: no se pudo avisar de un pez nuevo ({e.GetType().Name}: {e.Message})");
        }
    }

    private void OwnerSpawned(Fsm fsm) {
        if (!OwnerMode || _session == null || !_session.CanSend) {
            return;
        }

        var spawned = fsm.Variables.GetFsmGameObject("Spawned Fish")?.Value;
        var prefab = fsm.Variables.GetFsmGameObject("Prefab")?.Value;
        var fish = spawned != null ? spawned.GetComponent<CatchingGameFish>() : null;
        if (fish == null || prefab == null) {
            return;
        }

        if (_ids.TryGetValue(fish, out var old)) {
            _fishById.Remove(old);
            _killers.Remove(old);
            _spawnInfo.Remove(old);
        }

        _nextId = (ushort) (_nextId == ushort.MaxValue ? 1 : _nextId + 1);
        var id = _nextId;
        _ids[fish] = id;
        _fishById[id] = fish;
        var entry = fsm.Variables.GetFsmString("Entry Event")?.Value ?? string.Empty;
        _spawnInfo[id] = (Cut(prefab.name, 64), Cut(entry, 32));
        SendSpawn(id, fish);
    }

    /// <summary>Avisa de un pez (su variante, su entrada y dónde está ahora).</summary>
    private void SendSpawn(ushort id, CatchingGameFish fish) {
        if (!_spawnInfo.TryGetValue(id, out var info) || fish == null) {
            return;
        }

        var transform = fish.transform;
        var position = transform.position;
        var scale = transform.localScale.x;
        var angle = transform.eulerAngles.z;
        SendEvent(KindSpawn, writer => {
            writer.WriteUInt(_round);
            writer.WriteUShort(id);
            writer.WriteString(info.Prefab);
            writer.WriteString(info.Entry);
            writer.WriteFloat(position.x);
            writer.WriteFloat(position.y);
            writer.WriteFloat(position.z);
            writer.WriteFloat(scale);
            writer.WriteFloat(angle);
        });
    }

    /// <summary>
    /// Quien llega con la partida empezada solo recibía los peces nuevos: los que ya estaban vivos no los veía. Se le vuelven
    /// a avisar (los que ya los tienen no crean otra copia: <see cref="SpawnPuppet"/> con el mismo pez solo lo recoloca).
    /// </summary>
    private void ResendLiveFish() {
        foreach (var entry in _ids) {
            var fish = entry.Key;
            if (fish != null && fish.gameObject.activeInHierarchy && !fish.IsDead) {
                SendSpawn(entry.Value, fish);
            }
        }
    }

    /// <summary>Los peces que volvieron a la reserva (se fueron al agua o cayeron en la red) se avisan como idos.</summary>
    private void ForgetGoneFish() {
        List<CatchingGameFish> gone = null;
        foreach (var entry in _ids) {
            if (entry.Key == null || !entry.Key.gameObject.activeInHierarchy) {
                (gone ??= new List<CatchingGameFish>()).Add(entry.Key);
            }
        }

        if (gone == null) {
            return;
        }

        foreach (var fish in gone) {
            var id = _ids[fish];
            _ids.Remove(fish);
            _fishById.Remove(id);
            _killers.Remove(id);
            _spawnInfo.Remove(id);
            SendEvent(KindGone, writer => {
                writer.WriteUInt(_round);
                writer.WriteUShort(id);
            });
        }
    }

    private void SendState() {
        if (!_session.CanSend) {
            return;
        }

        var live = _ids.Where(entry => entry.Key != null && entry.Key.gameObject.activeInHierarchy).Take(MaxFishPerState).ToList();
        var writer = _session.Begin(StateMessage);
        writer.WriteUInt(_round);
        writer.WriteFloat(_ownerTimer);
        writer.WriteBool(_ownerEnded);
        writer.WriteByte((byte) live.Count);
        foreach (var entry in live) {
            var body = entry.Key.GetComponent<Rigidbody2D>();
            Vector2 position = entry.Key.transform.position;
            var velocity = body != null ? body.linearVelocity : Vector2.zero;
            writer.WriteUShort(entry.Value);
            writer.WriteFloat(position.x);
            writer.WriteFloat(position.y);
            writer.WriteFloat(velocity.x);
            writer.WriteFloat(velocity.y);
        }

        _session.End();
    }

    private static bool FishHitPrefix(CatchingGameFish __instance, HitInstance damageInstance,
        ref IHitResponder.HitResponse __result, out bool __state) {
        __state = __instance != null && __instance.IsDead;
        try {
            var sync = _active;
            if (sync == null || !sync.PuppetMode || __instance == null || !sync._puppetIds.TryGetValue(__instance, out var id)) {
                return true;
            }

            __result = sync.PuppetHit(__instance, id, damageInstance);
            return false;
        } catch (Exception e) {
            Log.Warn($"Pesca en coop: no se pudo mandar un golpe a un pez ({e.GetType().Name}: {e.Message})");
            return true;
        }
    }

    private static void FishHitPostfix(CatchingGameFish __instance, HitInstance damageInstance, bool __state) {
        try {
            var sync = _active;
            if (sync == null || !sync.OwnerMode || __instance == null || __state ||
                damageInstance.AttackType == AttackTypes.RuinsWater || !sync._ids.TryGetValue(__instance, out var id)) {
                return;
            }

            var hitter = _remoteHitter != 0 ? _remoteHitter : sync._session.LocalId;
            var dead = __instance.IsDead;
            if (dead) {
                sync._killers[id] = hitter;
            }

            var direction = damageInstance.Direction;
            sync.SendEvent(dead ? KindDead : KindHit, writer => {
                writer.WriteUInt(sync._round);
                writer.WriteUShort(id);
                writer.WriteUShort(hitter);
                writer.WriteFloat(direction);
            });
        } catch (Exception e) {
            Log.Warn($"Pesca en coop: no se pudo avisar de un golpe a un pez ({e.GetType().Name}: {e.Message})");
        }
    }

    /// <summary>El globo del pez hace rebotar a la Hornet de este PC: con un golpe de otro, no.</summary>
    private static bool BalloonHitPrefix(ref IHitResponder.HitResponse __result) {
        if (_remoteHitter == 0) {
            return true;
        }

        __result = IHitResponder.Response.None;
        return false;
    }

    private static bool CatcherPrefix(CatchingGameCatcher __instance, Collider2D col) {
        try {
            var sync = _active;
            if (sync == null || col == null || (!sync.OwnerMode && !sync.PuppetMode)) {
                return true;
            }

            var fish = col.GetComponentInParent<CatchingGameFish>();
            if (fish == null || !fish.IsDead) {
                // Las copias nunca mueren en este PC: la red no las cuenta (las quita el aviso del que manda)
                return false;
            }

            if (!sync.OwnerMode || !sync._ids.TryGetValue(fish, out var id)) {
                return true;
            }

            sync.OwnerCaught(__instance, fish, id);
            return false;
        } catch (Exception e) {
            Log.Warn($"Pesca en coop: no se pudo contar un pez en la red ({e.GetType().Name}: {e.Message})");
            return true;
        }
    }

    /// <summary>Un pez muerto cae en la red: el punto es de quien lo mató.</summary>
    private void OwnerCaught(CatchingGameCatcher catcher, CatchingGameFish fish, ushort id) {
        var killer = _killers.TryGetValue(id, out var who) ? who : _session.LocalId;
        fish.Caught(out var net);
        _ids.Remove(fish);
        _fishById.Remove(id);
        _killers.Remove(id);
        _spawnInfo.Remove(id);
        if (net == null) {
            return;
        }

        net.AddFish();
        var value = fish.Value;
        if (killer == _session.LocalId) {
            AddLocalPoints(catcher, value);
        }

        var nets = NetsRef(catcher);
        var netIndex = nets != null ? Array.IndexOf(nets, net) : -1;
        SendEvent(KindCaught, writer => {
            writer.WriteUInt(_round);
            writer.WriteUShort(id);
            writer.WriteUShort(killer);
            writer.WriteByte((byte) Mathf.Clamp(value, 0, MaxFishValue));
            writer.WriteByte((byte) (netIndex < 0 ? 255 : netIndex));
        });
    }

    private static void AddLocalPoints(CatchingGameCatcher catcher, int value) {
        var pd = PlayerData.instance;
        if (pd != null) {
            pd.BoatbugGameScore += value;
        }

        var counter = catcher != null ? CounterRef(catcher) : null;
        if (counter != null) {
            counter.Add(value);
        }
    }

    /// <summary>Un golpe de otro PC: se aplica al pez de verdad, sin mover a la Hornet de este PC.</summary>
    private void OnHit(SessionPlayer from, PacketReader reader) {
        var round = reader.ReadUInt();
        var id = reader.ReadUShort();
        var attack = reader.ReadByte();
        var direction = reader.ReadFloat();
        var special = reader.ReadInt();
        var nonLethal = reader.ReadBool();
        if (from == null || from.IsLocal || !OwnerMode || round != _round || !_fishById.TryGetValue(id, out var fish) ||
            fish == null || !fish.gameObject.activeInHierarchy || fish.IsDead) {
            return;
        }

        if (!Enum.IsDefined(typeof(AttackTypes), (int) attack) || float.IsNaN(direction) || float.IsInfinity(direction)) {
            Log.Warn($"Pesca en coop: golpe no válido del jugador {from.Id} ({attack}, {direction})");
            return;
        }

        var hit = new HitInstance {
            AttackType = (AttackTypes) attack,
            Direction = Mathf.Repeat(direction, 360f),
            SpecialType = (SpecialTypes) special,
            NonLethal = nonLethal,
            IsFirstHit = true,
            Multiplier = 1f,
            MagnitudeMultiplier = 1f
        };
        _remoteHitter = from.Id;
        try {
            fish.Hit(hit);
        } finally {
            _remoteHitter = 0;
        }
    }

    // =====================================================================================================
    // Los demás: las copias
    // =====================================================================================================

    /// <summary>Un golpe a una copia: la respuesta en la Hornet de este PC ya, y el golpe al que manda.</summary>
    private IHitResponder.HitResponse PuppetHit(CatchingGameFish fish, ushort id, HitInstance damageInstance) {
        if (!_puppets.TryGetValue(id, out var puppet) || puppet.Dead || damageInstance.AttackType == AttackTypes.RuinsWater) {
            return IHitResponder.Response.None;
        }

        var harpoon = (damageInstance.SpecialType & SpecialTypes.HarpoonDash) != 0;
        var bounce = damageInstance;
        if (harpoon) {
            bounce.Direction = 270f;
            bounce.IsHarpoon = true;
        }

        var balloon = BalloonRef(fish);
        if (balloon != null) {
            balloon.PreventBounce = false;
            balloon.Hit(bounce);
            balloon.PreventBounce = true;
        }

        HitEffectRef(fish)?.ReceiveHitEffect(damageInstance);
        puppet.Fsm?.SendEvent("HIT");
        FSMUtility.SendEventToGameObject(damageInstance.Source, "HIT LANDED");
        if (_session.CanSend) {
            var writer = _session.Begin(HitMessage);
            writer.WriteUInt(_round);
            writer.WriteUShort(id);
            writer.WriteByte((byte) damageInstance.AttackType);
            writer.WriteFloat(damageInstance.Direction);
            writer.WriteInt((int) damageInstance.SpecialType);
            writer.WriteBool(damageInstance.NonLethal);
            _session.End();
        }

        return IHitResponder.Response.DamageEnemy;
    }

    private void SpawnPuppet(ushort id, string prefabName, string entry, Vector3 position, float scale, float angle) {
        var prefab = FindPrefab(prefabName);
        if (prefab == null) {
            Log.Warn($"Pesca en coop: no se encontró el pez «{prefabName}»; ese no se verá aquí");
            return;
        }

        if (_puppets.TryGetValue(id, out var old)) {
            if (old.Prefab == prefabName && old.Fish != null && old.Fish.gameObject.activeInHierarchy && !old.Dead) {
                // El mismo pez avisado otra vez (para quien llegó tarde): no se crea otra copia
                old.Position = position;
                old.At = Time.unscaledTime;
                return;
            }

            Release(old);
            _puppets.Remove(id);
            if (old.Fish != null && old.Fish.gameObject.activeInHierarchy) {
                // Si no, la copia vieja se quedaba suelta como un pez más de este PC
                old.Fsm?.SendEvent("CAUGHT");
            }
        }

        var spawned = prefab.Spawn(position);
        spawned.transform.eulerAngles = new Vector3(0f, 0f, angle);
        var localScale = spawned.transform.localScale;
        localScale.x = scale;
        spawned.transform.localScale = localScale;
        var fish = spawned.GetComponent<CatchingGameFish>();
        if (fish == null) {
            return;
        }

        var body = spawned.GetComponent<Rigidbody2D>();
        var puppet = new Puppet {
            Fish = fish,
            Body = body,
            BodyType = body != null ? body.bodyType : RigidbodyType2D.Dynamic,
            Fsm = EventTargetRef(fish),
            Prefab = prefabName,
            Position = position,
            Velocity = Vector2.zero,
            At = Time.unscaledTime
        };
        if (body != null) {
            // La copia la mueve el mod: sin física propia que la desvíe (la gravedad al morir, los empujones)
            body.bodyType = RigidbodyType2D.Kinematic;
        }

        _puppets[id] = puppet;
        _puppetIds[fish] = id;
        if (puppet.Fsm != null && entry.Length > 0) {
            puppet.Fsm.SendEvent(entry);
        }
    }

    private GameObject FindPrefab(string name) {
        if (_prefabs.TryGetValue(name, out var cached) && cached != null) {
            return cached;
        }

        _prefabs.Clear();
        if (_spawnFsm == null) {
            return null;
        }

        // Las variantes son las que elige la FSM de los peces de este mismo PC
        foreach (var state in _spawnFsm.FsmStates) {
            foreach (var action in state.Actions) {
                if (action is not HutongGames.PlayMaker.Actions.SelectRandomGameObjectFair select || select.GameObjects == null) {
                    continue;
                }

                foreach (var option in select.GameObjects) {
                    if (option?.GameObject != null) {
                        _prefabs[option.GameObject.name] = option.GameObject;
                    }
                }
            }
        }

        return _prefabs.TryGetValue(name, out var found) ? found : null;
    }

    private void MovePuppets(float now) {
        List<ushort> gone = null;
        foreach (var entry in _puppets) {
            var puppet = entry.Value;
            if (puppet.Fish == null || !puppet.Fish.gameObject.activeInHierarchy) {
                (gone ??= new List<ushort>()).Add(entry.Key);
                continue;
            }

            var age = Mathf.Clamp(now - puppet.At, 0f, MaxExtrapolation);
            var target = puppet.Position + puppet.Velocity * age;
            var transform = puppet.Fish.transform;
            Vector2 current = transform.position;
            var next = (target - current).magnitude > SnapDistance
                ? target
                : Vector2.Lerp(current, target, Mathf.Clamp01(Time.unscaledDeltaTime * 15f));
            transform.position = new Vector3(next.x, next.y, transform.position.z);
            if (puppet.Body != null) {
                puppet.Body.position = next;
                puppet.Body.linearVelocity = puppet.Velocity;
            }
        }

        if (gone == null) {
            return;
        }

        foreach (var id in gone) {
            Release(_puppets[id]);
            _puppets.Remove(id);
        }
    }

    private void Release(Puppet puppet) {
        if (puppet.Fish != null) {
            _puppetIds.Remove(puppet.Fish);
        }

        if (puppet.Body != null) {
            puppet.Body.bodyType = puppet.BodyType;
        }
    }

    /// <summary>Quita las copias (vuelven a la reserva con su física de siempre).</summary>
    private void ReleasePuppets() {
        foreach (var puppet in _puppets.Values) {
            Release(puppet);
            if (puppet.Fish != null && puppet.Fish.gameObject.activeInHierarchy && puppet.Fsm != null) {
                puppet.Fsm.SendEvent("CAUGHT");
            }
        }

        _puppets.Clear();
        _puppetIds.Clear();
    }

    private void OnState(SessionPlayer from, PacketReader reader) {
        var round = reader.ReadUInt();
        var timer = reader.ReadFloat();
        var ended = reader.ReadBool();
        int count = reader.ReadByte();
        if (from == null || from.IsLocal || _scene != Room || from.Id != _session.OwnerOf(Room) || count > MaxFishPerState) {
            return;
        }

        if (round != _round || !_started) {
            return;
        }

        var now = Time.unscaledTime;
        if (!float.IsNaN(timer) && !float.IsInfinity(timer)) {
            _ownerTimer = Mathf.Clamp(timer, 0f, GameSeconds);
            _ownerTimerAt = now;
        }

        _ownerEnded |= ended;
        for (var i = 0; i < count; i++) {
            var id = reader.ReadUShort();
            var position = new Vector2(reader.ReadFloat(), reader.ReadFloat());
            var velocity = new Vector2(reader.ReadFloat(), reader.ReadFloat());
            if (!Valid(position) || !Valid(velocity) || !_puppets.TryGetValue(id, out var puppet)) {
                continue;
            }

            puppet.Position = position;
            puppet.Velocity = velocity;
            puppet.At = now;
        }
    }

    private void OnEvent(SessionPlayer from, PacketReader reader) {
        if (from == null || from.IsLocal) {
            return;
        }

        var kind = reader.ReadByte();
        switch (kind) {
            case KindReady:
                if (_scene == Room && IsOwner) {
                    var first = !_ready.ContainsKey(from.Id);
                    _ready[from.Id] = Time.unscaledTime;
                    if (first) {
                        Log.Info($"Pesca en coop: {from.Name} está listo para pescar");
                    }

                    // Llega con la partida empezada: entra con el tiempo que queda y con los peces que ya hay
                    if (_started) {
                        SendGo();
                        var now = Time.unscaledTime;
                        if (!_fishResentAt.TryGetValue(from.Id, out var resentAt) || now - resentAt >= FishResendSeconds) {
                            _fishResentAt[from.Id] = now;
                            ResendLiveFish();
                        }
                    }
                }

                return;
            case KindGo:
                OnGo(from, reader.ReadUInt(), reader.ReadFloat());
                return;
            case KindScore:
                OnScore(from, reader.ReadUInt(), reader.ReadUShort(), reader.ReadBool());
                return;
        }

        var round = reader.ReadUInt();
        if (_scene != Room || !_started || round != _round || from.Id != _session.OwnerOf(Room) || IsOwner) {
            return;
        }

        switch (kind) {
            case KindSpawn: {
                var id = reader.ReadUShort();
                var prefab = reader.ReadString(64);
                var entry = reader.ReadString(32);
                var position = new Vector3(reader.ReadFloat(), reader.ReadFloat(), reader.ReadFloat());
                var scale = reader.ReadFloat();
                var angle = reader.ReadFloat();
                if (!Valid(position) || float.IsNaN(scale) || Mathf.Abs(scale) > 10f || float.IsNaN(angle) ||
                    !entry.StartsWith("ENTER ", StringComparison.Ordinal)) {
                    Log.Warn($"Pesca en coop: pez no válido del jugador {from.Id} ({prefab}, {entry})");
                    return;
                }

                SpawnPuppet(id, prefab, entry, position, scale, angle);
                return;
            }
            case KindHit:
            case KindDead: {
                var id = reader.ReadUShort();
                var hitter = reader.ReadUShort();
                var direction = reader.ReadFloat();
                if (!_puppets.TryGetValue(id, out var puppet) || puppet.Fish == null) {
                    return;
                }

                if (kind == KindDead) {
                    puppet.Dead = true;
                    puppet.Fsm?.SendEvent("DEAD");
                } else if (hitter != _session.LocalId) {
                    // El propio golpe ya se vio al darlo
                    if (!float.IsNaN(direction)) {
                        HitEffectRef(puppet.Fish)?.ReceiveHitEffect(Mathf.Repeat(direction, 360f));
                    }

                    puppet.Fsm?.SendEvent("HIT");
                }

                return;
            }
            case KindCaught: {
                var id = reader.ReadUShort();
                var killer = reader.ReadUShort();
                int value = reader.ReadByte();
                int netIndex = reader.ReadByte();
                if (_puppets.TryGetValue(id, out var puppet)) {
                    Release(puppet);
                    _puppets.Remove(id);
                    if (puppet.Fish != null && puppet.Fish.gameObject.activeInHierarchy) {
                        puppet.Fsm?.SendEvent("CAUGHT");
                    }
                }

                var nets = _catcher != null ? NetsRef(_catcher) : null;
                if (nets != null && netIndex < nets.Length && nets[netIndex] != null) {
                    nets[netIndex].AddFish();
                }

                if (killer == _session.LocalId) {
                    AddLocalPoints(_catcher, Mathf.Clamp(value, 0, MaxFishValue));
                }

                return;
            }
            case KindGone: {
                var id = reader.ReadUShort();
                if (_puppets.TryGetValue(id, out var puppet)) {
                    Release(puppet);
                    _puppets.Remove(id);
                    if (puppet.Fish != null && puppet.Fish.gameObject.activeInHierarchy) {
                        puppet.Fsm?.SendEvent("CAUGHT");
                    }
                }

                return;
            }
            case KindEnd:
                _ownerEnded = true;
                return;
            default:
                Log.Warn($"Pesca en coop: aviso desconocido ({kind}) del jugador {from.Id}");
                return;
        }
    }

    private void OnGo(SessionPlayer from, uint round, float timer) {
        if (_scene != Room || IsOwner || from.Id != _session.OwnerOf(Room) || round == 0) {
            return;
        }

        if (_started && round == _round) {
            return;
        }

        if (_started) {
            ReleasePuppets();
        }

        _started = true;
        _round = round;
        _ownerEnded = false;
        _scores.Clear();
        if (!float.IsNaN(timer) && !float.IsInfinity(timer)) {
            _ownerTimer = Mathf.Clamp(timer, 0f, GameSeconds);
            _ownerTimerAt = Time.unscaledTime;
        }

        Log.Info($"Pesca en coop: empieza la partida de {from.Name} (quedan {_ownerTimer:0} s); los peces los lleva su PC");
        Notice.Show(Lang.T("¡A pescar! Gana quien atrape más", "Start fishing! Whoever catches the most wins"), 3f);
    }

    // =====================================================================================================
    // Puntos y quién ganó
    // =====================================================================================================

    private void SendScore(float now) {
        if (!_started || _round == 0 || !_session.CanSend || _session.LocalPlayer == null) {
            return;
        }

        var points = Mathf.Clamp(PlayerData.instance?.BoatbugGameScore ?? 0, 0, MaxScore);
        Track(_session.LocalId, points, _localDone);
        if (points == _sentScore && _localDone == _sentDone && now < _nextScore) {
            return;
        }

        _sentScore = points;
        _sentDone = _localDone;
        _nextScore = now + 2f;
        SendEvent(KindScore, writer => {
            writer.WriteUInt(_round);
            writer.WriteUShort((ushort) points);
            writer.WriteBool(_localDone);
        });
    }

    private void OnScore(SessionPlayer from, uint round, ushort points, bool done) {
        if (_scene != Room || !_started || round != _round) {
            return;
        }

        Track(from.Id, Mathf.Min(points, MaxScore), done);
    }

    private void Track(ushort player, int points, bool done) {
        if (!_scores.TryGetValue(player, out var score)) {
            score = new Score();
            _scores[player] = score;
        }

        score.Points = points;
        score.Done = done;
    }

    private void Decide() {
        if (_session == null || _scores.Count < 2) {
            return;
        }

        var ordered = _scores.OrderByDescending(entry => entry.Value.Points).ToList();
        var best = ordered[0].Value.Points;
        var winners = ordered.Where(entry => entry.Value.Points == best).Select(entry => entry.Key).ToList();
        string text;
        if (winners.Count > 1) {
            text = Lang.F("Pesca: empate a {0} entre {1}", "Fishing: {1} tied at {0}", best,
                string.Join(Lang.T(" y ", " and "), winners.Select(NameOf)));
        } else if (winners[0] == _session.LocalId) {
            text = Lang.F("Pesca: ¡ganaste con {0}!", "Fishing: you won with {0}!", best);
        } else {
            text = Lang.F("Pesca: ganó {0} con {1}", "Fishing: {0} won with {1}", NameOf(winners[0]), best);
        }

        var others = ordered.Where(entry => !winners.Contains(entry.Key)).ToList();
        if (others.Count > 0) {
            text += " (" + string.Join(", ", others.Select(entry => $"{NameOf(entry.Key)} {entry.Value.Points}")) + ")";
        }

        Log.Info($"Pesca en coop: {string.Join(", ", ordered.Select(entry => $"jugador {entry.Key} {entry.Value.Points}"))}; " +
                 "se dice al volver al muelle");
        _pendingResult = text;
        _pendingSince = Time.unscaledTime;
    }

    /// <summary>Plazo tras el que el resultado se enseña aunque el jugador siga sin mando (una charla larga, un menú).</summary>
    private const float PendingResultMaxSeconds = 120f;

    private void ShowPendingResult() {
        if (_pendingResult == null) {
            return;
        }

        var hero = HeroController.instance;
        var free = hero != null && !hero.controlReqlinquished && hero.acceptingInput && !Revive.LocalDowned;
        if (!free && Time.unscaledTime - _pendingSince < PendingResultMaxSeconds) {
            return;
        }

        Log.Info($"Pesca en coop: resultado a la vista ({(free ? "con mando" : "por plazo")})");
        Notice.Info(_pendingResult, ShowAfterSeconds);
        _pendingResult = null;
    }

    private string NameOf(ushort player) {
        if (_session != null && player == _session.LocalId) {
            return Lang.T("tú", "you");
        }

        return _session != null && _session.TryGetPlayer(player, out var info) && info.Name.Length > 0
            ? info.Name
            : Lang.F("jugador {0}", "player {0}", player);
    }

    private void DrawScores() {
        var show = _scores.Count >= 2 && _scene == Room && (_started && !_localDone || _resultAt > 0f);
        if (!show) {
            Hide();
            return;
        }

        if (_panel == null) {
            Create();
        }

        var text = new StringBuilder(Lang.T("Pesca:  ", "Fishing:  "));
        text.Append(string.Join("   ", _scores.OrderByDescending(entry => entry.Value.Points)
            .Select(entry => $"{NameOf(entry.Key)} {entry.Value.Points}")));
        _text.text = text.ToString();
        _panel.gameObject.SetActive(true);
    }

    private void Create() {
        _panel = CoopHudCanvas.NewGroup("SilksongCoopCatchingScores");
        _panel.anchorMin = _panel.anchorMax = new Vector2(0.5f, 1f);
        _panel.anchoredPosition = new Vector2(0f, -70f);
        _text = CoopHudCanvas.NewText("Scores", _panel, 34, TextAnchor.UpperCenter);
        ((RectTransform) _text.transform).anchorMin = ((RectTransform) _text.transform).anchorMax = new Vector2(0.5f, 0.5f);
        ((RectTransform) _text.transform).sizeDelta = new Vector2(1400f, 60f);
    }

    private void Hide() {
        if (_panel != null && _panel.gameObject.activeSelf) {
            _panel.gameObject.SetActive(false);
        }
    }

    // =====================================================================================================
    // Ayudas
    // =====================================================================================================

    private void SendEvent(byte kind, Action<PacketWriter> body) {
        if (_session == null || !_session.CanSend) {
            return;
        }

        var writer = _session.Begin(EventMessage);
        writer.WriteByte(kind);
        body(writer);
        _session.End();
    }

    private static bool Valid(Vector2 value) =>
        !float.IsNaN(value.x) && !float.IsNaN(value.y) && Mathf.Abs(value.x) < MaxCoordinate && Mathf.Abs(value.y) < MaxCoordinate;

    private static bool Valid(Vector3 value) => Valid((Vector2) value) && !float.IsNaN(value.z) && Mathf.Abs(value.z) < MaxCoordinate;

    private static string Cut(string text, int max) =>
        string.IsNullOrEmpty(text) ? string.Empty : text.Length <= max ? text : text.Substring(0, max);

    public string Describe() =>
        _scene != Room
            ? "fuera del mar"
            : $"{(_started ? "en partida" : "esperando")} ronda {_round} manda {_session?.OwnerOf(Room)} peces {_ids.Count}/{_puppets.Count} " +
              $"reloj {CurrentTimer():0.0} fin {_ownerEnded}";
}
