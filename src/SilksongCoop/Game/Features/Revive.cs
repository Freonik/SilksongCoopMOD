using System;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using GlobalEnums;
using HarmonyLib;
using SilksongCoop.Game.Players;
using SilksongCoop.Game.World;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Caer y revivir. Con el ajuste «Revivir a los caídos», cuando Hornet se queda sin vida no muere: cae (tendida, sin
/// control, invulnerable y con la vida en 1) y un compañero puede levantarla haciendo bind a su lado. Si ya no queda nadie
/// en pie, todos mueren de verdad con la lógica del juego (capullo, modo acero y vuelta al banco).
/// <list type="bullet">
/// <item>Caer: prefijo en <c>HeroController.Die</c>. Memorias y daño no letal siguen el flujo del juego. La tendida no es
/// <c>cState.dead</c> (con eso <c>RelinquishControl</c> no haría nada): es una bandera del mod.</item>
/// <item>Levantar: prefijo en <c>HeroController.AddHealth</c>. Si Hornet hace bind junto a un caído, esa curación no es para
/// ella: se pide al anfitrión levantarlo (el bind cuesta seda como siempre).</item>
/// <item>El anfitrión decide: lleva el conjunto de caídos, valida las peticiones, levanta con el banco y avisa de que no
/// queda nadie en pie.</item>
/// </list>
/// Los demás ven la Hornet tendida por el espejo del compañero: no hace falta un cuerpo aparte.
/// </summary>
internal sealed partial class Revive {
    /// <summary>Un jugador cayó: sala y punto (jugador → anfitrión; el anfitrión lo reenvía con el id delante).</summary>
    public const MessageType Downed = (MessageType) 53;

    /// <summary>Levantar a este caído (jugador → anfitrión).</summary>
    public const MessageType ReviveRequest = (MessageType) 54;

    /// <summary>Este caído se levanta: objetivo, si con la vida completa y quién (anfitrión → todos).</summary>
    public const MessageType Revived = (MessageType) 55;

    /// <summary>No queda nadie en pie: los caídos mueren de verdad (anfitrión → todos).</summary>
    public const MessageType Wipe = (MessageType) 56;

    /// <summary>Me senté en un banco en esta sala (jugador → anfitrión).</summary>
    public const MessageType BenchRest = (MessageType) 57;

    /// <summary>No se pudo levantar a ese caído (anfitrión → quien lo pidió).</summary>
    public const MessageType ReviveDenied = (MessageType) 58;

    /// <summary>Estoy haciendo bind junto a este caído (a la sala, sin fiabilidad: se repite mientras dure).</summary>
    public const MessageType Reviving = (MessageType) 59;

    /// <summary>Hasta dónde llega el bind para levantar (unidades del mundo, medidas entre las dos Hornet).</summary>
    private const float HelpReach = 2.5f;

    /// <summary>
    /// Margen extra con el que el anfitrión acepta un pedido de levantar (sobre <see cref="HelpReach"/>): evita rechazos
    /// falsos por la latencia o por lo que se mueve el caído.
    /// </summary>
    private const float HostReachSlack = 4f;

    /// <summary>Desde dónde se ve el texto «haz bind para levantar».</summary>
    private const float PromptReach = 4f;

    /// <summary>Cada cuánto se avisa «estoy levantando» mientras se hace bind.</summary>
    private const float RevivingInterval = 0.1f;

    /// <summary>
    /// Lo que hay que mantener Enlazar nadando junto a un caído para levantarlo, si el anfitrión no fijó otro tiempo: lo que
    /// dura más o menos el bind del juego.
    /// </summary>
    private const float SwimReviveTime = 1.2f;

    /// <summary>Un «está levantando» recibido vale este tiempo (se repite cada 0,1 s).</summary>
    private const float RevivingFresh = 0.6f;

    /// <summary>Si el anfitrión no responde a una petición en este tiempo, la curación se devuelve a quien hizo bind.</summary>
    private const float RequestTimeout = 5f;

    private const float DownedNoticeSeconds = 6f;

    /// <summary>Si Hornet local está caída ahora (para el estado que se envía y para cancelar la muerte).</summary>
    public static bool LocalDowned { get; private set; }

    /// <summary>
    /// Si Hornet caída ya está fuera del alcance de los enemigos: capa 2, sin caja de golpes y quieta, como hace el juego al
    /// morir (HC:9378-9389). Así ningún enemigo la detecta ni le pega mientras espera.
    /// </summary>
    private static bool _hidden;

    /// <summary>Dónde quedó tendida la caída al apartarla de los enemigos.</summary>
    private static Vector3 _hiddenAt;

    private static int _keptHidden;

    private static int _savedLayer = 9;
    private static float _fellAt;

    /// <summary>
    /// La caída cambió de sala (viaje con el grupo, ir con un amigo, la orden de pruebas…). Quieta y sin choques, Hornet
    /// seguía de largo con el empujón de la puerta y la sala no terminaba de entrar: durante el cambio vuelve al mundo y,
    /// ya en la sala nueva, se tiende otra vez.
    /// </summary>
    private static bool _downedTransition;

    private static Revive _instance;
    private static bool _installed;
    private static bool _quitting;

    /// <summary>Se deja morir de verdad (el parche de <c>Die</c> no cancela).</summary>
    private static bool _allowRealDeath;

    /// <summary>La curación que se devuelve o se aplica al levantarse no se intercepta.</summary>
    private static bool _passHeal;

    private static MethodInfo _dieMethod;
    private static MethodInfo _startInvulnerable;

    /// <summary>
    /// La corrutina de muerte de Hornet. Cambió entre versiones: <c>Die(bool nonLethal, bool frostDeath)</c> en la
    /// 1.0.30000 y <c>Die(bool nonLethal, DeathTypes)</c> en la 1.1.33339, que suma la muerte por sal. Se busca por
    /// nombre y forma (corrutina con dos parámetros y el primero <c>nonLethal</c>) para que sirva con las dos; los
    /// parches solo leen <c>nonLethal</c>.
    /// </summary>
    internal static MethodInfo FindHeroDie() =>
        AccessTools.GetDeclaredMethods(typeof(HeroController)).FirstOrDefault(m => {
            if (m.Name != "Die" || m.ReturnType != typeof(IEnumerator)) {
                return false;
            }

            var parameters = m.GetParameters();
            return parameters.Length == 2 && parameters[0].ParameterType == typeof(bool) &&
                   parameters[0].Name == "nonLethal";
        });

    /// <summary>
    /// Argumentos de una muerte normal para <see cref="FindHeroDie"/>: no evitable y ni por hielo ni por sal (el valor 0
    /// del segundo parámetro, sea <c>false</c> o <c>DeathTypes.Normal</c>).
    /// </summary>
    private static object[] NormalDeathArgs(MethodInfo die) {
        var kind = die.GetParameters()[1].ParameterType;
        return new[] { false, kind.IsEnum ? Enum.ToObject(kind, 0) : Activator.CreateInstance(kind) };
    }

    /// <summary>Fuente de invulnerabilidad del mod mientras se está caída.</summary>
    private static readonly object InvulnerabilitySource = new();

    private static HazardType _lastHazard;

    /// <summary>El último golpe que recibió Hornet (objeto, tipo, daño y marcas), para el registro al caer.</summary>
    private static string _lastDamage = string.Empty;

    /// <summary>El golpe que está procesando <c>TakeDamage</c> es de un enemigo y le toca el ajuste «Daño recibido».</summary>
    /// <summary>
    /// Hasta cuándo el siguiente <c>TakeHealth</c> es el de un golpe que toca escalar. El juego resta la vida después de
    /// la pausa del golpe, cuando <c>TakeDamage</c> ya terminó: por eso es una ventana y no una marca dentro del método.
    /// </summary>
    private static float _scaleHitUntil = -1f;

    private const float ScaleHitWindow = 0.5f;

    /// <summary>Lo que no llegó a una máscara en los golpes anteriores (se suma al siguiente).</summary>
    private static float _damageCarry;
    private static float _lastHazardAt = -100f;

    private struct Reviver {
        public ushort By;
        public float At;
    }

    private GameSession _session;
    private PartnerVitals _vitals;
    private PlayerSync _players;

    /// <summary>Anfitrión: quién está caído.</summary>
    private readonly Dictionary<ushort, DownedPoint> _downed = new();

    /// <summary>Dónde cayó un jugador (sala y punto), para comprobar la distancia de quien lo levanta.</summary>
    private readonly struct DownedPoint {
        public readonly string Scene;
        public readonly Vector2 Position;

        /// <summary>Cuándo cayó (hora sin escala).</summary>
        public readonly float At;

        public DownedPoint(string scene, Vector2 position, float at) {
            Scene = scene;
            Position = position;
            At = at;
        }
    }

    /// <summary>
    /// Anfitrión: desde cuándo el estado de un jugador apuntado como caído lo muestra en pie. Red de seguridad por si el aviso
    /// de que la caída terminó no llega (o lo manda una versión que no lo tiene): pasado <see cref="StaleDownedSeconds"/>
    /// deja de contar como caído.
    /// </summary>
    private readonly Dictionary<ushort, float> _standingSince = new();

    private const float StaleDownedSeconds = 2f;

    private float _nextStaleCheck;
    private readonly List<ushort> _staleDowned = new();

    /// <summary>Anfitrión, cada 0,25 s: quita de la lista a quien lleva un rato en pie según su propio estado.</summary>
    private void PruneStaleDowned(float now) {
        if (_downed.Count == 0 || now < _nextStaleCheck) {
            return;
        }

        _nextStaleCheck = now + 0.25f;
        _staleDowned.Clear();
        foreach (var pair in _downed) {
            var id = pair.Key;
            bool standing;
            if (id == _session.LocalId) {
                standing = !LocalDowned;
            } else {
                var vitals = _vitals?.Get(id);
                standing = vitals != null && !vitals.Dead;
            }

            // Recién caído, su estado aún puede ser el de antes de caer
            if (!standing || now - pair.Value.At < StaleDownedSeconds) {
                _standingSince.Remove(id);
                continue;
            }

            if (!_standingSince.TryGetValue(id, out var since)) {
                _standingSince[id] = now;
            } else if (now - since >= StaleDownedSeconds) {
                _staleDowned.Add(id);
            }
        }

        foreach (var id in _staleDowned) {
            _downed.Remove(id);
            _standingSince.Remove(id);
            Log.Warn($"{id} seguía apuntado como caído pero lleva {StaleDownedSeconds:0} s en pie: deja de contar como caído");
        }
    }

    private bool _reviveWasOn = true;
    private bool _wasAtBench;

    // Una petición de levantar en curso: la curación del bind espera la respuesta del anfitrión
    private int _pendingAmount;
    private ushort _pendingTarget;

    /// <summary>Seda que costó el bind pendiente (0 si no se sabe), por si el anfitrión no deja levantar.</summary>
    private int _pendingSilk;
    private float _pendingAt;

    /// <summary>
    /// La última petición que caducó sin respuesta (ya devueltas la curación y la seda): si su «Revived» llega tarde, la seda
    /// se vuelve a cobrar para no levantar gratis.
    /// </summary>
    private ushort _lapsedTarget;

    private int _lapsedSilk;

    private float _nextReviving;

    /// <summary>Desde cuándo Hornet local mantiene Enlazar nadando junto a un caído (-1 si no).</summary>
    private float _swimHoldSince = -1f;
    private readonly Dictionary<ushort, Reviver> _revivers = new();

    /// <summary>Cuándo termina la animación de levantarse (0: no hay).</summary>
    private float _wakeUntil;

    /// <summary>Si Hornet local está con la animación de levantarse (el control vuelve al acabar).</summary>
    public bool Waking => _wakeUntil > 0f;

    /// <summary>Si un compañero está caído o sin vida (lo que se sepa en este PC: la lista del anfitrión o su vida).</summary>
    public bool IsDowned(ushort id) => _downed.ContainsKey(id) || (_vitals?.Get(id) is { Dead: true } && !RecentlyRevived(id));

    static Revive() {
        RoomIndex.Track<DarknessRegion>();
        RoomIndex.Track<SaltWater>();
        MessageRoutes.Register(Downed, Route.Server, reliable: true);
        MessageRoutes.Register(ReviveRequest, Route.Server, reliable: true);
        MessageRoutes.Register(Revived, Route.Everyone, reliable: true);
        MessageRoutes.Register(Wipe, Route.Everyone, reliable: true);
        MessageRoutes.Register(BenchRest, Route.Server, reliable: true);
        MessageRoutes.Register(ReviveDenied, Route.Server, reliable: true);
        MessageRoutes.Register(Reviving, Route.SameScene, reliable: false);
    }

    // =====================================================================================================
    // Parches
    // =====================================================================================================

    public static void Install(Harmony harmony) {
        if (_installed) {
            return;
        }

        _installed = true;
        Application.quitting += () => _quitting = true;
        _dieMethod = FindHeroDie();
        _startInvulnerable = AccessTools.Method(typeof(HeroController), "StartInvulnerable", new[] { typeof(float) });
        if (_dieMethod == null) {
            Log.Error("No se encontró HeroController.Die: no se podrá caer ni revivir (se muere como siempre)");
            return;
        }

        harmony.Patch(_dieMethod, prefix: new HarmonyMethod(typeof(Revive), nameof(DiePrefix)));
        var addHealth = AccessTools.Method(typeof(HeroController), "AddHealth", new[] { typeof(int) });
        if (addHealth != null) {
            harmony.Patch(addHealth, prefix: new HarmonyMethod(typeof(Revive), nameof(AddHealthPrefix)));
        } else {
            Log.Error("No se encontró HeroController.AddHealth: no se podrá levantar a un compañero con bind");
        }

        var takeDamage = AccessTools.Method(typeof(HeroController), "TakeDamage");
        if (takeDamage != null) {
            harmony.Patch(takeDamage, prefix: new HarmonyMethod(typeof(Revive), nameof(TakeDamagePrefix)),
                finalizer: new HarmonyMethod(typeof(Revive), nameof(TakeDamageFinalizer)));
        } else {
            Log.Warn("No se encontró HeroController.TakeDamage: al caer por un peligro no se llevará a Hornet al suelo seguro");
        }

        // El daño recibido se escala donde el juego lo resta, ya con lo que cambian el blasón, las herramientas y los dados
        var takeHealth = AccessTools.Method(typeof(PlayerData), "TakeHealth", new[] { typeof(int), typeof(bool), typeof(bool) });
        if (takeHealth != null) {
            harmony.Patch(takeHealth, prefix: new HarmonyMethod(typeof(Revive), nameof(TakeHealthPrefix)));
        } else {
            Log.Warn("No se encontró PlayerData.TakeHealth: el ajuste «Daño recibido» no tendrá efecto");
        }

        if (_startInvulnerable == null) {
            Log.Warn("No se encontró HeroController.StartInvulnerable: al levantarse no habrá invulnerabilidad");
        }

        InstallBind(harmony);
    }

    /// <summary>
    /// Apunta el último peligro que hizo daño (para llevar al suelo seguro a quien cae por él) y si el golpe es de un enemigo
    /// y le toca «Daño recibido». Los peligros del escenario (pinchos, ácido, lava...) y el duelo amistoso no cambian, y un
    /// golpe que ya llega con 0 (lo ignora el juego) tampoco.
    /// </summary>
    private static void TakeDamagePrefix(HazardType hazardType, int damageAmount, object[] __args) {
        try {
            var source = __args != null && __args.Length > 0 ? __args[0] as GameObject : null;
            // Las marcas del golpe se buscan por tipo: en la 1.1.33339 detrás de ellas va playWoundAudio
            var flags = __args?.FirstOrDefault(arg => arg is DamagePropertyFlags);
            _lastDamage = $"{(source != null ? source.name : "?")} ({hazardType}, {damageAmount}, {flags})";
        } catch (Exception) {
            _lastDamage = string.Empty;
        }

        _lastHazard = hazardType;
        _lastHazardAt = Time.unscaledTime;
        var scale = damageAmount > 0 && _instance != null && _instance._session != null && !FriendlyDuel.HitInProgress &&
                    hazardType is HazardType.NON_HAZARD or HazardType.ENEMY or HazardType.EXPLOSION;
        _scaleHitUntil = scale ? Time.unscaledTime + ScaleHitWindow : -1f;
    }

    private static Exception TakeDamageFinalizer(Exception __exception) {
        if (__exception != null) {
            _scaleHitUntil = -1f;
        }

        return __exception;
    }

    /// <summary>
    /// «Daño recibido»: la vida que resta un golpe de enemigo (la primera llamada de <c>TakeDamage</c>; la segunda, del
    /// sobrante de las máscaras azules, ya cuenta). Lo que no llega a una máscara se acumula para el golpe siguiente: con
    /// 0,5× los golpes de 1 quitan una máscara cada dos; con 1,5×, uno quita 1 y el siguiente 2. Con 0 el golpe se recibe
    /// igual (retroceso e invulnerabilidad: si no, el enemigo volvería a pegar al frame siguiente) pero sin quitar vida.
    /// </summary>
    private static bool TakeHealthPrefix(ref int amount) {
        if (_scaleHitUntil < 0f || Time.unscaledTime > _scaleHitUntil) {
            return true;
        }

        _scaleHitUntil = -1f;
        try {
            var multiplier = HostSettings.DamageTaken;
            if (amount <= 0 || amount >= 9999 || Mathf.Approximately(multiplier, 1f)) {
                return true;
            }

            var exact = amount * multiplier + _damageCarry;
            var whole = Mathf.FloorToInt(exact + 0.001f);
            _damageCarry = Mathf.Max(0f, exact - whole);
            if (whole <= 0) {
                Log.Info($"Daño recibido {multiplier:0.##}×: un golpe de {amount} no quita vida (se acumula {_damageCarry:0.##})");
                return false;
            }

            amount = whole;
        } catch (Exception e) {
            Log.Error("Al escalar el daño recibido (se recibe como siempre)", e);
        }

        return true;
    }

    /// <summary>Hornet iba a morir: si puede, cae en su lugar. Un fallo aquí deja morir como siempre.</summary>
    private static bool DiePrefix(HeroController __instance, ref IEnumerator __result, bool nonLethal) {
        try {
            return _instance == null || _instance.OnDie(__instance, ref __result, nonLethal);
        } catch (Exception e) {
            Log.Error("Al caer en vez de morir (se deja morir)", e);
            LocalDowned = false;
            return true;
        }
    }

    /// <summary>La curación de un bind junto a un caído es para levantarlo, no para quien hace bind.</summary>
    private static bool AddHealthPrefix(HeroController __instance, int amount) {
        try {
            return _instance == null || _passHeal || _instance.OnHeal(__instance, amount);
        } catch (Exception e) {
            Log.Error("Al levantar con bind (se cura como siempre)", e);
            return true;
        }
    }

    private static IEnumerator Nothing() {
        yield break;
    }

    // =====================================================================================================
    // Conectar
    // =====================================================================================================

    public void Attach(GameSession session, PartnerVitals vitals, PlayerSync players) {
        _session = session;
        _vitals = vitals;
        _players = players;
        _instance = this;
        _downed.Clear();
        _revivedAt.Clear();
        _standingSince.Clear();
        _revivers.Clear();
        _pendingTarget = 0;
        _pendingAmount = 0;
        _lapsedTarget = 0;
        _lapsedSilk = 0;
        _reviveWasOn = true;
        _wasAtBench = false;
        session.On(Downed, OnDowned);
        session.On(ReviveRequest, OnReviveRequest);
        session.On(Revived, OnRevived);
        session.On(Wipe, OnWipe);
        session.On(BenchRest, OnBenchRest);
        session.On(ReviveDenied, OnReviveDenied);
        session.On(Reviving, OnReviving);
        session.PlayerLeft += OnPlayerLeft;
    }

    public void Detach() {
        // Si la partida se cierra estando caída (el host la cierra, expulsa o se corta la red), se levanta con 1 máscara: no
        // fue culpa suya y morir de verdad le costaría el carrete y los rosarios. Al salir al menú o cerrar el juego, igual
        if (LocalDowned) {
            var gm = GameManager.instance;
            var playing = !_quitting && HeroController.instance != null && gm != null && gm.GameState == GameState.PLAYING;
            CancelFall(playing ? "se cerró la partida estando caída" : "salida al menú o cierre del juego");
            if (playing) {
                Notice.Show(Lang.T("Se cerró la partida: te levantas con 1 máscara", "The game was closed: you get up with 1 mask"));
            }
        }

        // El agua se reanuda en Update, que sin partida ya no corre: sin esto Hornet seguía sin agua hasta la siguiente
        if (_waterPaused) {
            ResumeWater(HeroController.instance);
        }

        _revivedAt.Clear();
        _standingSince.Clear();
        FinishWake(false);
        ReviveAudio.Stop(true);
        if (_session != null) {
            _session.On(Downed, null);
            _session.On(ReviveRequest, null);
            _session.On(Revived, null);
            _session.On(Wipe, null);
            _session.On(BenchRest, null);
            _session.On(ReviveDenied, null);
            _session.On(Reviving, null);
            _session.PlayerLeft -= OnPlayerLeft;
        }

        DetachHud();
        _session = null;
        _vitals = null;
        _players = null;
        if (_instance == this) {
            _instance = null;
        }

        _downed.Clear();
        _revivers.Clear();
        _pendingTarget = 0;
        _pendingAmount = 0;
        _lapsedTarget = 0;
        _lapsedSilk = 0;
    }

    // =====================================================================================================
    // Caer
    // =====================================================================================================

    private bool OnDie(HeroController hero, ref IEnumerator __result, bool nonLethal) {
        if (_allowRealDeath) {
            return true;
        }

        // Ya caída: nada la remata (CheckDeathCatch vuelve a llamar a Die con la vida en 0)
        if (LocalDowned) {
            __result = Nothing();
            return false;
        }

        var pd = PlayerData.instance;
        var gm = GameManager.instance;
        if (_session == null || !_session.CanSend || pd == null || gm == null || hero.cState.dead) {
            return true;
        }

        if (!HostSettings.ReviveEnabled) {
            return true;
        }

        // Memorias y daño no letal: no se pierde nada, siguen el flujo del juego
        if (nonLethal || gm.IsMemoryScene()) {
            Log.Info($"Muerte no letal ({(nonLethal ? "golpe no letal" : "memoria")}): sigue el juego, sin caer");
            return true;
        }

        if (!string.IsNullOrEmpty(pd.nonLethalRespawnScene) && pd.nonLethalRespawnScene == CoopRunner.CurrentScene()) {
            // Diagnóstico: hay un punto de reaparición no letal en la sala (duelo con una NPC) y el golpe no lo era
            var frames = new System.Diagnostics.StackTrace(2, false).GetFrames() ?? Array.Empty<System.Diagnostics.StackFrame>();
            var caller = string.Join(" < ", frames.Take(5).Select(f => f.GetMethod() is { } m ? m.DeclaringType?.Name + "." + m.Name : "?"));
            Log.Info($"Muerte letal en una sala con punto no letal («{pd.nonLethalRespawnMarker}»); viene de {caller}");
        }

        var scene = CoopRunner.CurrentScene();
        if (scene.Length == 0) {
            return true;
        }

        if (!OthersStanding()) {
            // Se avisa igual al host: al no quedar nadie en pie, manda morir también a los caídos (si no, se quedaban
            // tendidos mientras este reaparecía en su banco)
            Log.Info("Sin vida y sin nadie en pie: muerte normal");
            var position = hero.transform.position;
            var writer = _session.Begin(Downed);
            ReviveFrame.WriteDowned(writer, scene, position.x, position.y, ReviveFrame.DownedRealDeath);
            _session.End();
            return true;
        }

        BeginFall(hero, pd, scene);
        __result = Nothing();
        return false;
    }

    /// <summary>
    /// Si queda algún compañero en pie (conectado y sin estar caído ni muerto). El que Hornet local acaba de pedir levantar
    /// cuenta como en pie: su «Revived» aún no ha llegado, y si el anfitrión al final no lo levanta, al llegarle esta caída
    /// ve que no queda nadie y caen todos.
    /// </summary>
    private bool OthersStanding() {
        foreach (var player in _session.Players) {
            if (player.IsLocal) {
                continue;
            }

            var vitals = _vitals?.Get(player.Id);
            if (vitals == null || !vitals.Dead || RecentlyRevived(player.Id) ||
                (_pendingTarget != 0 && player.Id == _pendingTarget)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Cuánto tiempo, tras levantarse, cuenta alguien como en pie aunque su estado aún lo diga caído: el estado del compañero
    /// tarda unos 0,25 s más la latencia en llegar. Sin esto, un golpe letal justo después de levantar a alguien lo daba por
    /// caído, «no quedaba nadie en pie» y quien levantó moría de verdad.
    /// </summary>
    private const float RevivedGrace = 1.5f;

    /// <summary>Cuándo se levantó cada jugador (hora sin escala), para <see cref="RevivedGrace"/>.</summary>
    private readonly Dictionary<ushort, float> _revivedAt = new();

    private bool RecentlyRevived(ushort id) =>
        _revivedAt.TryGetValue(id, out var at) && Time.unscaledTime - at < RevivedGrace;

    /// <summary>Si su estado lo da por caído o muerto, salvo que se acabe de levantar (ver <see cref="RevivedGrace"/>).</summary>
    private bool SeenDown(ushort id) => _vitals?.Get(id) is { Dead: true } && !RecentlyRevived(id);

    /// <summary>
    /// Avisa al anfitrión de que la caída acabó sin que lo levantaran: si no, lo seguía teniendo por caído y le negaba
    /// levantar a otros y descansar en los bancos.
    /// </summary>
    private void SendFallEnded(HeroController hero, string reason) {
        if (_session == null || !_session.CanSend) {
            return;
        }

        var scene = CoopRunner.CurrentScene();
        var position = hero != null ? hero.transform.position : Vector3.zero;
        var writer = _session.Begin(Downed);
        ReviveFrame.WriteDowned(writer, scene.Length > 0 ? scene : "-", position.x, position.y, ReviveFrame.DownedEnded);
        _session.End();
        Log.Info($"Se avisa al anfitrión de que la caída terminó ({reason})");
    }

    private void BeginFall(HeroController hero, PlayerData pd, string scene) {
        // Si cae otra vez mientras se levanta, el final de esa animación ya no le devuelve el mando: antes la ponía de pie
        // estando caída y se quedaba parada sin poder moverse
        if (_wakeUntil > 0f) {
            Log.Info("Cae otra vez mientras se levantaba: se deja de levantar");
            FinishWake(false);
        }

        LocalDowned = true;
        _fellAt = Time.unscaledTime;
        _downedTransition = false;
        pd.health = 1;
        hero.AddInvulnerabilitySource(InvulnerabilitySource);
        var body = hero.GetComponent<Rigidbody2D>();
        if (body != null) {
            body.linearVelocity = Vector2.zero;
        }

        // Antes de quitarle el mando: al salir del agua el juego se lo devuelve
        var salt = hero.cState.inSaltWater || hero.cState.isSalted;
        var swimming = LeaveWater(hero);
        hero.RelinquishControl();
        hero.StopAnimationControl();

        // Si cayó por un peligro (pinchos, ácido, vacío…), a Hornet la llevaría el juego al último suelo seguro: no se queda
        // tendida encima de ellos, donde nadie podría levantarla
        var hazard = Time.unscaledTime - _lastHazardAt < 1f && _lastHazard != HazardType.NON_HAZARD &&
                     _lastHazard != HazardType.ENEMY && _lastHazard != HazardType.EXPLOSION;
        // La sal de Sea of Sorrow (aguas y cascadas saladas) mata sin pasar por TakeDamage. Tendida dentro, la sal le
        // seguía llenando la pantalla y quien la levantara tenía que meterse en ella: también va al suelo seguro, sin sal
        // Lo mismo si cayó nadando: tendida en el agua, el agua la mecía y nadie podía llegar a ella
        if ((hazard || salt || swimming || OverVoid(hero)) && pd.hazardRespawnLocation != Vector3.zero) {
            SceneTravel.PlaceHere(hero, (Vector2) pd.hazardRespawnLocation);
        }

        if (salt) {
            hero.ResetSaltEffect();
        }

        hero.AnimCtrl.PlayClipForced("Prostrate");
        var position = hero.transform.position;
        var cause = hazard ? _lastHazard.ToString() : salt ? "sal" : swimming ? "daño nadando" : "daño";
        Log.Info($"Cae en {scene} ({position.x:0.0}, {position.y:0.0}), por {cause}; último golpe: {_lastDamage}");
        var writer = _session.Begin(Downed);
        ReviveFrame.WriteDowned(writer, scene, position.x, position.y);
        _session.End();
    }

    /// <summary>Si Hornet está en el aire y bajo ella no hay suelo (cayó al vacío).</summary>
    private static bool OverVoid(HeroController hero) {
        if (hero.cState.onGround) {
            return false;
        }

        var terrain = LayerMask.GetMask("Terrain");
        return terrain != 0 && Physics2D.Raycast(hero.transform.position, Vector2.down, 40f, terrain).collider == null;
    }

    /// <summary>Deja la caída sin más (salida al menú): ni muerte ni levantarse.</summary>
    private static void CancelFall(string reason) {
        Log.Info($"Se cancela la caída: {reason}");
        LocalDowned = false;
        var hero = HeroController.instance;
        ShowToEnemies(hero);
        ReleaseCamera();
        if (hero == null) {
            return;
        }

        try {
            hero.RemoveInvulnerabilitySource(InvulnerabilitySource);
            hero.StartAnimationControl();
            hero.RegainControl();
        } catch (Exception e) {
            Log.Warn($"Al cancelar la caída: {e.Message}");
        }
    }

    // =====================================================================================================
    // Cada frame
    // =====================================================================================================

    /// <summary>Llamar cada frame.</summary>
    public void Update() {
        if (_session == null) {
            return;
        }

        var hero = HeroController.instance;
        var pd = PlayerData.instance;
        var gm = GameManager.instance;
        var now = Time.unscaledTime;
        if (_waterPaused && !LocalDowned) {
            // Se levantó, murió o la caída se canceló: el agua vuelve a funcionar
            ResumeWater(hero);
        }

        // Anfitrión: con el ajuste apagado, los caídos mueren
        var on = HostSettings.ReviveEnabled;
        if (_session.IsHost && _reviveWasOn && !on && _downed.Count > 0) {
            HostWipe("se apagó «Revivir a los caídos»");
        }

        _reviveWasOn = on;
        if (_session.IsHost) {
            PruneStaleDowned(now);
        }

        if (LocalDowned) {
            if (hero == null || pd == null || gm == null || gm.GameState == GameState.MAIN_MENU) {
                CancelFall("sin partida en marcha");
                SendFallEnded(hero, "sin partida en marcha");
            } else if (hero.cState.dead) {
                // Murió de verdad por otro camino: ya no está caída. La física vuelve a ser la normal (antes solo se olvidaba
                // que estaba apartada, y Hornet podía quedar sin gravedad), y el anfitrión deja de tenerla por caída
                LocalDowned = false;
                ShowToEnemies(hero);
                ReleaseCamera(restoreMode: false);
                hero.RemoveInvulnerabilitySource(InvulnerabilitySource);
                SendFallEnded(hero, "murió por otro camino");
            } else if (pd.health <= 0) {
                pd.health = 1;
            }

            var inTransition = gm != null && (gm.IsInSceneTransition || gm.GameState is GameState.ENTERING_LEVEL or
                GameState.EXITING_LEVEL or GameState.LOADING);
            if (LocalDowned && hero != null && inTransition) {
                if (_hidden) {
                    Log.Info("Caída: cambia de sala; vuelve al mundo para entrar por la puerta");
                    ShowToEnemies(hero);
                }

                _downedTransition = true;
            } else if (LocalDowned && hero != null && _downedTransition && gm is { GameState: GameState.PLAYING }) {
                // Al terminar de entrar, el juego le devuelve el mando: se tiende otra vez
                _downedTransition = false;
                _fellAt = Time.unscaledTime;
                try {
                    hero.RelinquishControl();
                    hero.StopAnimationControl();
                    hero.AnimCtrl.PlayClipForced("Prostrate");
                    Log.Info($"Caída: en {CoopRunner.CurrentScene()}, tendida otra vez");
                } catch (Exception e) {
                    Log.Warn($"Al tender a la caída tras cambiar de sala: {e.Message}");
                }
            }

            // En el suelo (o pasado un momento, si quedó en el agua o enganchada), fuera del alcance de los enemigos
            if (LocalDowned && !_hidden && !inTransition && hero != null && !hero.cState.dead &&
                (hero.cState.onGround || Time.unscaledTime - _fellAt > 2f)) {
                HideFromEnemies(hero);
            } else if (LocalDowned && _hidden && !inTransition && hero != null && !hero.cState.dead) {
                KeepHidden(hero);
            }

            // La cámara mira al compañero de la sala (en pausa o en transición se queda como está)
            if (LocalDowned && gm != null && hero != null) {
                UpdateSpectator(hero, gm, CoopRunner.CurrentScene());
            }
        }

        if (_wakeUntil > 0f && now >= _wakeUntil) {
            FinishWake(true);
        }

        if (_pendingTarget != 0 && now - _pendingAt > RequestTimeout) {
            Log.Warn($"El anfitrión no respondió a levantar a {_pendingTarget}: la curación y la seda vuelven a quien hizo bind");
            _lapsedTarget = _pendingTarget;
            _lapsedSilk = _pendingSilk;
            HandleDenied(_pendingTarget);
        }

        UpdateReviveSound(hero, gm, now);

        if (hero == null || pd == null || gm == null || gm.GameState != GameState.PLAYING || LocalDowned) {
            _wasAtBench = false;
            _swimHoldSince = -1f;
            return;
        }

        UpdateSwimRevive(hero, pd, now);

        // Hacer bind junto a un caído: se avisa a la sala cada 0,1 s
        if ((hero.cState.isBinding || _swimHoldSince >= 0f) && now >= _nextReviving && _session.CanSend) {
            var target = FindNearestDowned(hero, HelpReach, out _);
            if (target != 0) {
                _nextReviving = now + RevivingInterval;
                var writer = _session.Begin(Reviving);
                writer.WriteUShort(target);
                _session.End();
            }
        }

        // Sentarse en un banco levanta a los caídos de la sala (lo decide el anfitrión)
        var scene = CoopRunner.CurrentScene();
        if (scene.Length > 0) {
            // Sentada de verdad: atBench se queda puesto al cargar o viajar y entonces sentarse no se notaba
            var atBench = World.BenchSeat.LocalSitting();
            if (atBench && !_wasAtBench && on && HostSettings.ReviveAtBench && _session.CanSend) {
                var writer = _session.Begin(BenchRest);
                ReviveFrame.WriteScene(writer, scene);
                _session.End();
            }

            _wasAtBench = atBench;
        }
    }

    /// <summary>
    /// Levantar desde el agua. Nadando, el agua le quita el mando a Hornet y el juego no deja hacer bind, así que un caído que
    /// se hundió en un estanque solo se levantaría con el banco: mantener Enlazar nadando a su lado lo levanta igual, con el
    /// mismo tiempo y la misma seda que el bind. Lo valida el anfitrión, como siempre.
    /// </summary>
    private void UpdateSwimRevive(HeroController hero, PlayerData pd, float now) {
        try {
            var input = InputHandler.Instance?.inputActions;
            if (!hero.cState.swimming || !HostSettings.ReviveEnabled || _pendingTarget != 0 || !_session.CanSend ||
                input == null || !input.Cast.IsPressed) {
                StopSwimRevive("suelta Enlazar o sale del agua");
                return;
            }

            var target = FindNearestDowned(hero, HelpReach + ReviveBindSlack, out _, true);
            var cost = ReviveSilkCost();
            if (target == 0 || pd.silk < cost) {
                StopSwimRevive(target == 0 ? "no hay caído al lado" : "falta seda");
                return;
            }

            if (_swimHoldSince < 0f) {
                _swimHoldSince = now;
                Log.Info($"Enlazar nadando junto al caído {target}: se empieza a levantarlo ({cost} de seda)");
            }

            var needed = HostSettings.ReviveTime > 0f ? HostSettings.ReviveTime : SwimReviveTime;
            if (now - _swimHoldSince < needed) {
                return;
            }

            _swimHoldSince = -1f;
            hero.TakeSilk(cost);
            _pendingAmount = 0;
            _pendingSilk = cost;
            _pendingTarget = target;
            _pendingAt = now;
            Log.Info($"Enlazar nadando junto al caído {target}: se pide levantarlo");
            var writer = _session.Begin(ReviveRequest);
            ReviveFrame.WriteRequest(writer, target, hero.transform.position.x, hero.transform.position.y);
            _session.End();
        } catch (Exception e) {
            _swimHoldSince = -1f;
            Log.Error("Al levantar a un caído desde el agua", e);
        }
    }

    private void StopSwimRevive(string why) {
        if (_swimHoldSince < 0f) {
            return;
        }

        _swimHoldSince = -1f;
        Log.Info($"Se deja de levantar desde el agua: {why}");
    }

    /// <summary>
    /// El sonido de revivir de este PC: suena mientras Hornet local hace bind junto a un caído, o mientras un compañero lo
    /// hace junto a Hornet local caída. Si se corta (suelta el bind, la golpean, el caído desaparece o se pausa) se apaga solo.
    /// </summary>
    private void UpdateReviveSound(HeroController hero, GameManager gm, float now) {
        try {
            var wanted = false;
            if (LocalDowned) {
                wanted = _revivers.TryGetValue(_session.LocalId, out var reviver) && now - reviver.At < RevivingFresh;
            } else if (hero != null && gm != null && gm.GameState == GameState.PLAYING &&
                       (hero.cState.isBinding || _swimHoldSince >= 0f)) {
                wanted = FindNearestDowned(hero, HelpReach, out _) != 0;
            }

            ReviveAudio.Set(wanted);
        } catch (Exception e) {
            Log.Error("Al actualizar el sonido de revivir", e);
        }
    }

    /// <summary>
    /// El caído más cercano a Hornet local que esté en su misma sala, a menos de <paramref name="reach"/>: su id, o 0 si no
    /// hay (con <paramref name="skipBusy"/>, sin contar a los que otro jugador está levantando ahora). Se sabe que está caído por su estado (muerto = caído o muerto de verdad: el anfitrión lo comprueba al pedir).
    /// </summary>
    private ushort FindNearestDowned(HeroController hero, float reach, out float distance, bool skipBusy = false) {
        distance = float.MaxValue;
        ushort best = 0;
        var scene = CoopRunner.CurrentScene();
        // Con revivir apagado no hay a quién levantar: quien está en el suelo está muriendo de verdad (sin «Necesitas
        // seda» ni bind de revivir junto a él)
        if (scene.Length == 0 || _session == null || !HostSettings.ReviveEnabled) {
            return best;
        }

        var mine = (Vector2) hero.transform.position;
        foreach (var player in _session.Players) {
            if (player.IsLocal || player.Scene != scene || !SeenDown(player.Id) ||
                !_players.TryGetAvatarPosition(player.Id, out var position)) {
                continue;
            }

            // Otro ya lo está levantando: el anfitrión rechazaría un segundo bind
            if (skipBusy && _revivers.TryGetValue(player.Id, out var busy) && busy.By != _session.LocalId &&
                Time.unscaledTime - busy.At < RevivingFresh) {
                continue;
            }

            var away = Vector2.Distance(mine, position);
            if (away <= reach && away < distance) {
                distance = away;
                best = player.Id;
            }
        }

        return best;
    }

    // =====================================================================================================
    // Levantar (quien hace bind)
    // =====================================================================================================

    private bool OnHeal(HeroController hero, int amount) {
        if (_reviveBind) {
            FindNearestDowned(hero, 100f, out var away);
            Log.Info($"Curación de un bind junto a un caído: {amount}, atando={hero.cState.isBinding}, pendiente={_pendingTarget}, " +
                     $"caído más cercano a {away:0.0} u");
        }

        if (_session == null || !_session.CanSend || LocalDowned || !HostSettings.ReviveEnabled || !hero.cState.isBinding ||
            _pendingTarget != 0) {
            return true;
        }

        // Si el bind empezó junto al caído (ver Revive.Bind), algo más de margen: en el aire Hornet sube mientras ata
        var target = FindNearestDowned(hero, _reviveBind ? HelpReach + ReviveBindSlack : HelpReach, out _);
        // Si este bind ya devolvió su seda, una curación posterior tampoco levanta: sería levantar gratis
        if (target == 0 || (_reviveBind && _reviveBindRefunded)) {
            if (_reviveBind) {
                // El bind empezó para levantar a alguien que ya no está caído (lo levantó otro o se fue): no cura con el coste
                // de revivir, que no es el de un bind normal; la seda vuelve entera, una sola vez por bind (con varias
                // curaciones en el mismo bind volvía en cada una)
                if (!_reviveBindRefunded) {
                    _reviveBindRefunded = true;
                    var silk = ReviveSilkCost();
                    Log.Info($"El bind de revivir se quedó sin caído: no cura y vuelven {silk} de seda");
                    try {
                        hero.AddSilk(silk, false);
                    } catch (Exception e) {
                        Log.Warn($"Al devolver la seda del bind sin caído: {e.Message}");
                    }
                }

                return false;
            }

            return true;
        }

        if (_reviveBind) {
            // Este bind ya usó su seda de revivir en esta petición: si después cura otra vez (herramienta de varias
            // curaciones) y el caído ya está en pie, no se le devuelve (sería revivir gratis); si se rechaza, la devuelve
            // HandleDenied una sola vez
            _reviveBindRefunded = true;
        }

        _pendingAmount = amount;
        _pendingSilk = _reviveBind ? ReviveSilkCost() : 0;
        _pendingTarget = target;
        _pendingAt = Time.unscaledTime;
        Log.Info($"Bind junto al caído {target}: se pide levantarlo (la curación de {amount} no es para Hornet)");
        var writer = _session.Begin(ReviveRequest);
        ReviveFrame.WriteRequest(writer, target, hero.transform.position.x, hero.transform.position.y);
        _session.End();
        return false;
    }

    /// <summary>La petición no prosperó: la curación del bind vuelve a quien lo hizo.</summary>
    private void GiveBackHeal() {
        var amount = _pendingAmount;
        _pendingAmount = 0;
        _pendingSilk = 0;
        _pendingTarget = 0;
        var hero = HeroController.instance;
        if (amount <= 0 || hero == null) {
            return;
        }

        _passHeal = true;
        try {
            hero.AddHealth(amount);
        } catch (Exception e) {
            Log.Warn($"Al devolver la curación del bind: {e.Message}");
        } finally {
            _passHeal = false;
        }
    }

    private void OnReviveDenied(SessionPlayer from, PacketReader reader) {
        if (_session == null || _session.IsHost || from == null || from.Id != GameSession.HostPlayerId) {
            return;
        }

        HandleDenied(reader.ReadUShort());
    }

    private void HandleDenied(ushort target) {
        if (target != _pendingTarget) {
            return;
        }

        Log.Info($"El anfitrión no deja levantar a {target}: la curación y la seda vuelven a quien hizo bind");
        var silk = _pendingSilk;
        GiveBackHeal();
        var hero = HeroController.instance;
        if (silk > 0 && hero != null) {
            try {
                hero.AddSilk(silk, false);
            } catch (Exception e) {
                Log.Warn($"Al devolver la seda del bind: {e.Message}");
            }
        }
    }

    /// <summary>
    /// Llegó tarde el «Revived» de una petición que ya había caducado: el caído se levantó y la seda ya se había devuelto,
    /// así que se vuelve a cobrar (la que haya). La curación no se quita: podría dejar a Hornet sin vida.
    /// </summary>
    private void ChargeLapsed() {
        var silk = _lapsedSilk;
        _lapsedTarget = 0;
        _lapsedSilk = 0;
        var hero = HeroController.instance;
        var pd = PlayerData.instance;
        if (silk <= 0 || hero == null || pd == null) {
            return;
        }

        var take = Math.Min(silk, pd.silk);
        Log.Info($"Llegó tarde el levantar de una petición caducada: se vuelven a cobrar {take} de seda");
        if (take > 0) {
            try {
                hero.TakeSilk(take);
            } catch (Exception e) {
                Log.Warn($"Al volver a cobrar la seda del bind: {e.Message}");
            }
        }
    }

    // =====================================================================================================
    // Anfitrión
    // =====================================================================================================

    private void OnDowned(SessionPlayer from, PacketReader reader) {
        if (_session == null || from == null) {
            return;
        }

        if (!_session.IsHost) {
            // El anfitrión avisa de que otro cayó: id, sala y punto
            if (from.Id != GameSession.HostPlayerId) {
                return;
            }

            var fallenId = reader.ReadUShort();
            if (!ReviveFrame.TryReadDowned(reader, out _, out _, out _) || !_session.TryGetPlayer(fallenId, out var fallen) ||
                fallen.IsLocal) {
                return;
            }

            // Volvió a caer: ya no cuenta como recién levantado
            _revivedAt.Remove(fallenId);
            AnnounceFall(fallen);
            return;
        }

        if (!ReviveFrame.TryReadDowned(reader, out var scene, out var px, out var py, out var kind)) {
            Log.Warn($"Cayó {from.Id} con datos imposibles: se ignora");
            return;
        }

        if (kind == ReviveFrame.DownedEnded) {
            _standingSince.Remove(from.Id);
            if (_downed.Remove(from.Id)) {
                Log.Info($"La caída de {from.Id} terminó sin levantarlo; caídos: {_downed.Count}");
            }

            if (_downed.Count > 0 && CountStanding(0) == 0) {
                HostWipe("no queda nadie en pie");
            }

            return;
        }

        if (kind == ReviveFrame.DownedRealDeath) {
            // Murió de verdad (no veía a nadie en pie): no se apunta como caído. Si de verdad no queda nadie, mueren también
            // los caídos; si alguien sigue en pie, reaparece en su banco y nada más
            _standingSince.Remove(from.Id);
            _downed.Remove(from.Id);
            Log.Info($"{from.Id} murió de verdad en {scene}; caídos: {_downed.Count}");
            if (_downed.Count > 0 && CountStanding(from.Id) == 0) {
                HostWipe("no queda nadie en pie");
            }

            return;
        }

        if (!HostSettings.ReviveEnabled) {
            // Su PC tenía el ajuste viejo: que muera de verdad
            Log.Info($"Cayó {from.Id} con revivir apagado: muere de verdad");
            if (from.IsLocal) {
                HandleWipe(null);
            } else {
                var writer = _session.BeginTo(from, Wipe);
                ReviveFrame.WriteWipe(writer, null);
                _session.EndTo();
            }

            return;
        }

        _downed[from.Id] = new DownedPoint(scene, new Vector2(px, py), Time.unscaledTime);
        _standingSince.Remove(from.Id);
        _revivedAt.Remove(from.Id);
        Log.Info($"Cayó {from.Id} en {scene} ({px:0.0}, {py:0.0}); caídos: {_downed.Count}");
        foreach (var player in _session.Players) {
            if (player.IsLocal || player.Id == from.Id) {
                continue;
            }

            var writer = _session.BeginTo(player, Downed);
            writer.WriteUShort(from.Id);
            ReviveFrame.WriteDowned(writer, scene, px, py);
            _session.EndTo();
        }

        if (!from.IsLocal) {
            AnnounceFall(from);
        }

        if (CountStanding(0) == 0) {
            HostWipe("no queda nadie en pie");
        }
    }

    /// <summary>Cuántos jugadores siguen en pie (sin contar a <paramref name="except"/>, el que se fue).</summary>
    private int CountStanding(ushort except) {
        var count = 0;
        foreach (var player in _session.Players) {
            if (player.Id == except || _downed.ContainsKey(player.Id) ||
                (_vitals?.Get(player.Id) is { Dead: true } && !RecentlyRevived(player.Id))) {
                continue;
            }

            count++;
        }

        return count;
    }

    private void OnReviveRequest(SessionPlayer from, PacketReader reader) {
        if (_session == null || !_session.IsHost || from == null) {
            return;
        }

        if (!ReviveFrame.TryReadRequest(reader, out var target, out var rx, out var ry)) {
            Log.Warn($"{from.Id} pidió levantar con un punto imposible: se ignora");
            return;
        }

        string reason = null;
        SessionPlayer fallen = null;
        if (!HostSettings.ReviveEnabled) {
            reason = "revivir está apagado";
        } else if (target == from.Id) {
            reason = "pidió levantarse a sí mismo";
        } else if (!_session.TryGetPlayer(target, out fallen)) {
            reason = "ese jugador no existe";
        } else if (!_downed.ContainsKey(target)) {
            reason = "no está caído";
        } else if (_downed.ContainsKey(from.Id)) {
            reason = "quien pide está caído";
        } else if (from.Scene.Length == 0 || from.Scene != fallen.Scene) {
            reason = "no están en la misma sala";
        } else {
            // El propio anfitrión usa su posición local; los demás, la que mandan en el pedido
            var hero = HeroController.instance;
            var requester = from.IsLocal && hero != null ? (Vector2) hero.transform.position : new Vector2(rx, ry);
            // Solo vale el punto de caída si el caído sigue en esa sala (puede cruzar puertas tendido)
            if (_downed.TryGetValue(target, out var point) && point.Scene == fallen.Scene &&
                Vector2.Distance(requester, point.Position) > HelpReach + HostReachSlack) {
                reason = $"está demasiado lejos ({Vector2.Distance(requester, point.Position):0.0} u)";
            }
        }

        if (reason != null) {
            Log.Info($"{from.Id} pidió levantar a {target}: no ({reason})");
            if (from.IsLocal) {
                HandleDenied(target);
            } else {
                var writer = _session.BeginTo(from, ReviveDenied);
                writer.WriteUShort(target);
                _session.EndTo();
            }

            return;
        }

        _downed.Remove(target);
        Log.Info($"{from.Id} levanta a {target}");
        HostRevived(target, false, from.Id);
    }

    private void OnBenchRest(SessionPlayer from, PacketReader reader) {
        if (_session == null || !_session.IsHost || from == null) {
            return;
        }

        if (!ReviveFrame.TryReadScene(reader, out var scene)) {
            return;
        }

        if (!HostSettings.ReviveEnabled || !HostSettings.ReviveAtBench || _downed.ContainsKey(from.Id) || from.Scene != scene) {
            return;
        }

        List<ushort> rise = null;
        foreach (var id in _downed.Keys) {
            if (_session.TryGetPlayer(id, out var fallen) && fallen.Scene == scene) {
                (rise ??= new List<ushort>()).Add(id);
            }
        }

        if (rise == null) {
            return;
        }

        foreach (var id in rise) {
            _downed.Remove(id);
            Log.Info($"El banco de {from.Id} levanta a {id} con la vida completa");
            HostRevived(id, true, from.Id);
        }
    }

    /// <summary>
    /// Anfitrión: la Mosca de Losa atrapó a un jugador en esa sala y, con la captura en grupo, los de la sala van también.
    /// Los caídos de esa sala se levantan antes con la vida completa (como el banco), para ir con el grupo.
    /// </summary>
    public void RaiseForCapture(string scene, ushort by) {
        if (_session == null || !_session.IsHost || !HostSettings.GroupCapture || string.IsNullOrEmpty(scene)) {
            return;
        }

        List<ushort> rise = null;
        foreach (var id in _downed.Keys) {
            if (id != by && _session.TryGetPlayer(id, out var fallen) && fallen.Scene == scene) {
                (rise ??= new List<ushort>()).Add(id);
            }
        }

        if (rise == null) {
            return;
        }

        foreach (var id in rise) {
            _downed.Remove(id);
            Log.Info($"Captura en grupo en {scene}: se levanta a {id} con la vida completa para ir a la Losa");
            HostRevived(id, true, by);
        }
    }

    private void OnPlayerLeft(SessionPlayer player) {
        _revivers.Remove(player.Id);
        if (_pendingTarget == player.Id) {
            // Vuelven la curación y la seda, como al caducar: el «no» del anfitrión ya no llegaría a nada pendiente
            HandleDenied(player.Id);
        }

        if (_lapsedTarget == player.Id) {
            _lapsedTarget = 0;
            _lapsedSilk = 0;
        }

        if (_session == null || !_session.IsHost) {
            return;
        }

        if (_downed.Remove(player.Id)) {
            Log.Info($"Se fue el caído {player.Id}");
        }

        // Si el que se fue era el último en pie, los caídos que quedan no tienen quién los levante
        if (_downed.Count > 0 && CountStanding(player.Id) == 0) {
            HostWipe("se fue el último en pie");
        }
    }

    private void HostRevived(ushort target, bool full, ushort by) {
        if (_session.CanSend) {
            var writer = _session.Begin(Revived);
            ReviveFrame.WriteRevived(writer, target, full, by);
            _session.End();
        }

        HandleRevived(target, full, by);
    }

    private void HostWipe(string reason) {
        Log.Info($"Wipe: {reason}");
        _downed.Clear();
        if (_session.CanSend) {
            var writer = _session.Begin(Wipe);
            ReviveFrame.WriteWipe(writer, HostSettings.RespawnWithHost ? OwnRespawn() : null);
            _session.End();
        }

        HandleWipe(null);
    }

    // =====================================================================================================
    // Llegan al caído (y a todos)
    // =====================================================================================================

    private void OnRevived(SessionPlayer from, PacketReader reader) {
        if (_session == null || _session.IsHost || from == null || from.Id != GameSession.HostPlayerId) {
            return;
        }

        ReviveFrame.ReadRevived(reader, out var target, out var full, out var by);
        if (!_session.TryGetPlayer(target, out _)) {
            return;
        }

        HandleRevived(target, full, by);
    }

    private void HandleRevived(ushort target, bool full, ushort by) {
        _revivers.Remove(target);
        _revivedAt[target] = Time.unscaledTime;
        _standingSince.Remove(target);
        // Terminó el revivir: suena la segunda parte a quien levantó y al levantado
        if (_session != null && (by == _session.LocalId || target == _session.LocalId)) {
            ReviveAudio.Done();
        }

        if (_pendingTarget == target) {
            if (_session != null && by != _session.LocalId) {
                // Lo levantó otro a la vez: la curación y la seda de este bind vuelven (antes se perdían, porque la
                // negativa del anfitrión llegaba después y ya no había nada pendiente)
                HandleDenied(target);
            } else {
                // Ya está levantado: la curación del bind era para él y no se devuelve
                _pendingTarget = 0;
                _pendingAmount = 0;
            }

            if (_lapsedTarget == target) {
                // Este «Revived» es el de la petición de ahora: la caducada ya no cobra nada
                _lapsedTarget = 0;
                _lapsedSilk = 0;
            }
        } else if (_lapsedTarget == target) {
            // Con «full» es el banco o la captura (no cuestan seda), no el bind de la petición caducada; si lo levantó otro,
            // la caducada ya no puede prosperar
            if (_session != null && by == _session.LocalId && !full) {
                ChargeLapsed();
            } else {
                _lapsedTarget = 0;
                _lapsedSilk = 0;
            }
        }

        if (_session == null || target != _session.LocalId || !LocalDowned) {
            return;
        }

        var byName = _session.TryGetPlayer(by, out var helper) ? helper.Name : "?";
        Rise(full, byName);
    }

    private void OnWipe(SessionPlayer from, PacketReader reader) {
        if (_session == null || _session.IsHost || from == null || from.Id != GameSession.HostPlayerId) {
            return;
        }

        HandleWipe(ReviveFrame.ReadWipe(reader));
    }

    /// <summary>
    /// Caen todos: muerte de verdad. Con <paramref name="hostRespawn"/> (ajuste «Reaparecer con el host»), antes se toma
    /// el banco del host como propio, igual que al descansar en él: así el grupo vuelve junto.
    /// </summary>
    private void HandleWipe(ReviveFrame.HostRespawn hostRespawn) {
        _pendingTarget = 0;
        _pendingAmount = 0;
        _lapsedTarget = 0;
        _lapsedSilk = 0;
        _revivers.Clear();
        if (LocalDowned) {
            UseHostRespawn(hostRespawn);
            RealDeath("no queda nadie en pie");
        }
    }

    /// <summary>El banco de este jugador, como lo guardó el juego al descansar (null sin partida).</summary>
    private static ReviveFrame.HostRespawn OwnRespawn() {
        var pd = PlayerData.instance;
        if (pd == null || string.IsNullOrEmpty(pd.respawnScene) || string.IsNullOrEmpty(pd.respawnMarkerName)) {
            return null;
        }

        return new ReviveFrame.HostRespawn {
            Scene = pd.respawnScene, Marker = pd.respawnMarkerName, Type = pd.respawnType, MapZone = (int) pd.mapZone,
            ExtraRestZone = (int) pd.extraRestZone
        };
    }

    /// <summary>
    /// Pone el banco del host como el de este jugador: los mismos cinco campos que escribe el juego al descansar, y sin
    /// reaparición temporal (que ganaría al banco). Si algo no es válido, cada uno vuelve a su banco.
    /// </summary>
    private static void UseHostRespawn(ReviveFrame.HostRespawn respawn) {
        var pd = PlayerData.instance;
        if (respawn == null || pd == null) {
            return;
        }

        if (!Enum.IsDefined(typeof(GlobalEnums.MapZone), respawn.MapZone) ||
            !Enum.IsDefined(typeof(GlobalEnums.ExtraRestZones), respawn.ExtraRestZone)) {
            Log.Warn($"Banco del host con zonas desconocidas ({respawn.MapZone}, {respawn.ExtraRestZone}): se reaparece en el propio");
            return;
        }

        pd.respawnScene = respawn.Scene;
        pd.respawnMarkerName = respawn.Marker;
        pd.respawnType = respawn.Type;
        pd.mapZone = (GlobalEnums.MapZone) respawn.MapZone;
        pd.extraRestZone = (GlobalEnums.ExtraRestZones) respawn.ExtraRestZone;
        pd.tempRespawnScene = string.Empty;
        pd.tempRespawnMarker = string.Empty;
        pd.tempRespawnType = -1;
        Log.Info($"Caen todos: se reaparece en el banco del host ({respawn.Scene}, {respawn.Marker}, tipo {respawn.Type})");
    }

    private void OnReviving(SessionPlayer from, PacketReader reader) {
        if (_session == null || from == null || from.IsLocal) {
            return;
        }

        var target = reader.ReadUShort();
        if (!_session.TryGetPlayer(target, out _) || _revivers.Count > 16) {
            return;
        }

        _revivers[target] = new Reviver { By = from.Id, At = Time.unscaledTime };
    }

    /// <summary>Hornet local se levanta: vida, invulnerabilidad y la animación de levantarse; el control vuelve al acabar.</summary>
    private void Rise(bool full, string byName) {
        var hero = HeroController.instance;
        var pd = PlayerData.instance;
        LocalDowned = false;
        ShowToEnemies(hero);
        ReleaseCamera();
        if (hero == null || pd == null) {
            return;
        }

        try {
            var masks = full ? 0 : HostSettings.ReviveMasks;
            var wanted = masks == 0 ? pd.maxHealth : Math.Min(masks, pd.maxHealth);
            var add = wanted - pd.health;
            if (add > 0) {
                _passHeal = true;
                try {
                    hero.AddHealth(add);
                } finally {
                    _passHeal = false;
                }
            }

            hero.RemoveInvulnerabilitySource(InvulnerabilitySource);
            const string clip = "Wake Up Ground";
            var duration = hero.AnimCtrl.GetClipDuration(clip);
            if (duration <= 0f || duration > 5f) {
                duration = 1f;
            }

            // La invulnerabilidad cubre al menos la animación de levantarse (y un poco más para moverse): mientras se levanta
            // no puede esquivar, y la animación dura más que los 2 s de antes
            var seconds = Math.Max(HostSettings.ReviveInvulnerableSeconds, duration + 1f);
            if (_startInvulnerable != null) {
                _startInvulnerable.Invoke(hero, new object[] { seconds });
            }

            hero.AnimCtrl.PlayClipForced(clip);
            _wakeUntil = Time.unscaledTime + duration;
            Log.Info($"Se levanta ({byName}): vida {pd.health}, invulnerable {seconds:0} s, animación {duration:0.0} s{(full ? ", por el banco" : string.Empty)}");
            Notice.Info(Lang.F("{0} te levantó", "{0} revived you", byName));
        } catch (Exception e) {
            Log.Error("Al levantarse", e);
            // No vale FinishWake: si el fallo llegó antes de apuntar _wakeUntil, sale sin hacer nada y el jugador se queda
            // sin control y quizá invulnerable para siempre. Se deshace directamente, como al cancelar la caída
            _wakeUntil = 0f;
            try {
                hero.RemoveInvulnerabilitySource(InvulnerabilitySource);
                hero.StartAnimationControl();
                hero.RegainControl();
            } catch (Exception again) {
                Log.Warn($"Al devolver el control tras fallar al levantarse: {again.Message}");
            }
        }
    }

    /// <summary>Termina la animación de levantarse: vuelven la animación normal y el control.</summary>
    private void FinishWake(bool giveControl) {
        if (_wakeUntil <= 0f) {
            return;
        }

        _wakeUntil = 0f;
        var hero = HeroController.instance;
        if (!giveControl || hero == null) {
            return;
        }

        try {
            hero.StartAnimationControl();
            hero.RegainControl();
        } catch (Exception e) {
            Log.Warn($"Al devolver el control tras levantarse: {e.Message}");
        }
    }

    private static void HideFromEnemies(HeroController hero) {
        try {
            _savedLayer = hero.gameObject.layer;
            hero.gameObject.layer = 2;
            if (hero.heroBox != null) {
                hero.heroBox.HeroBoxOff();
            }

            HeroBox.Inactive = true;
            hero.AffectedByGravity(false);
            hero.Body.linearVelocity = Vector2.zero;
            hero.Body.isKinematic = true;
            _hiddenAt = hero.transform.position;
            _hidden = true;
            Log.Info("Caída: fuera del alcance de los enemigos (capa 2, sin caja de golpes)");
        } catch (Exception e) {
            Log.Warn($"Al apartar a la caída de los enemigos: {e.Message}");
        }
    }

    /// <summary>
    /// Mientras está tendida y apartada, nada la mueve: con la capa 2 no choca con el suelo, y algo que le devuelva la
    /// gravedad (el rugido que aturde de un jefe, por ejemplo) la hacía caer sin fin a través del mundo.
    /// </summary>
    private static void KeepHidden(HeroController hero) {
        try {
            var body = hero.Body;
            var moved = (hero.transform.position - _hiddenAt).sqrMagnitude > 0.25f;
            if (body.isKinematic && body.linearVelocity.sqrMagnitude < 0.01f && !moved && hero.gameObject.layer == 2) {
                return;
            }

            hero.gameObject.layer = 2;
            hero.AffectedByGravity(false);
            body.linearVelocity = Vector2.zero;
            body.isKinematic = true;
            if (moved) {
                hero.transform.position = _hiddenAt;
            }

            if (_keptHidden++ < 10) {
                Log.Info($"Caída: algo le devolvió la física (o la movió); se queda tendida en ({_hiddenAt.x:0.0}, {_hiddenAt.y:0.0})");
            }
        } catch (Exception e) {
            Log.Warn($"Al mantener tendida a la caída: {e.Message}");
        }
    }

    /// <summary>Si el control del agua de Hornet está pausado mientras está caída.</summary>
    private static bool _waterPaused;

    /// <summary>
    /// Saca a Hornet del agua al caer (devuelve si estaba nadando). El control del agua la ponía en la superficie en cada
    /// paso de física aunque el mod la llevara al último suelo seguro, y la sal seguía contando porque la región no sabe que
    /// salió (solo se entera con el trigger, y tendida está en la capa 2). Se sale como al caminar fuera del agua (sin
    /// voltereta), se la quita de la sal y el control del agua se pausa hasta que se levante (si no, a los 0,5 s del golpe
    /// la volvía a meter en el agua).
    /// </summary>
    private static readonly List<SaltWater> SaltFound = new();

    private static bool LeaveWater(HeroController hero) {
        var swimming = hero.cState.swimming;
        try {
            var water = hero.WaterCtrl;
            if (water != null) {
                water.ExitWaterRegionIfInside();
                water.enabled = false;
                _waterPaused = true;
            }

            foreach (var salt in RoomIndex.ActiveNow(SaltFound)) {
                if (salt == null) {
                    continue;
                }

                salt.ForceNotInside(hero.gameObject);
            }

            hero.cState.inSaltWater = false;
            hero.cState.isSalted = false;
        } catch (Exception e) {
            Log.Warn($"Al sacar a la caída del agua: {e.Message}");
        }

        if (swimming) {
            Log.Info("Caída: estaba nadando; sale del agua");
        }

        return swimming;
    }

    /// <summary>Lo contrario de la pausa de <see cref="LeaveWater"/>: el agua vuelve a funcionar para Hornet.</summary>
    private static void ResumeWater(HeroController hero) {
        _waterPaused = false;
        try {
            if (hero != null && hero.WaterCtrl != null) {
                hero.WaterCtrl.enabled = true;
            }
        } catch (Exception e) {
            Log.Warn($"Al devolver el agua a Hornet: {e.Message}");
        }
    }

    /// <summary>Lo contrario de <see cref="HideFromEnemies"/> (como hace el juego al reaparecer, HC:7144).</summary>
    private static void ShowToEnemies(HeroController hero) {
        // Sin Hornet (saliendo al menú, por ejemplo) se queda pendiente: RestoreIfLeftHidden la devuelve en cuanto exista.
        // Antes se daba por hecho y Hornet seguía sin gravedad, cinemática y en la capa 2: al volver a entrar volaba
        if (!_hidden || hero == null) {
            return;
        }

        _hidden = false;
        // Primero la física, cada parte por separado: si fallaba la caja de golpes, Hornet se quedaba sin gravedad
        try {
            hero.Body.isKinematic = false;
            hero.AffectedByGravity(true);
        } catch (Exception e) {
            Log.Warn($"Al devolver la física a la caída: {e.Message}");
        }

        try {
            hero.gameObject.layer = _savedLayer;
            HeroBox.Inactive = false;
            if (hero.heroBox != null) {
                hero.heroBox.HeroBoxNormal();
            }
        } catch (Exception e) {
            Log.Warn($"Al devolver a la caída al mundo: {e.Message}");
        }
    }

    /// <summary>
    /// Llamar cada frame, con o sin partida: si Hornet quedó apartada (capa 2, cinemática, sin gravedad ni caja de golpes)
    /// sin estar caída, se la devuelve al mundo. Pasa si la caída se cancela sin Hornet, al salir al menú.
    /// </summary>
    public static void RestoreIfLeftHidden() {
        if (!_hidden || LocalDowned) {
            return;
        }

        var hero = HeroController.instance;
        var gm = GameManager.instance;
        if (hero == null || gm == null || gm.GameState != GameState.PLAYING || gm.IsInSceneTransition) {
            return;
        }

        if (hero.gameObject.layer != 2) {
            // Es otra Hornet (el juego la creó de nuevo) o algo ya la devolvió: no hay nada que deshacer
            _hidden = false;
            HeroBox.Inactive = false;
            return;
        }

        Log.Info("Hornet seguía apartada sin estar caída: vuelve la física normal");
        ShowToEnemies(hero);
    }

    /// <summary>Muerte de verdad con la lógica del juego: capullo, modo acero y vuelta al banco.</summary>
    private static void RealDeath(string reason) {
        Log.Info($"Muerte de verdad estando caída: {reason}");
        LocalDowned = false;
        var hero = HeroController.instance;
        ShowToEnemies(hero);
        ReleaseCamera();
        var pd = PlayerData.instance;
        if (hero == null || pd == null || _dieMethod == null) {
            return;
        }

        try {
            hero.RemoveInvulnerabilitySource(InvulnerabilitySource);
            hero.StartAnimationControl();
            pd.health = 0;
            _allowRealDeath = true;
            hero.StartCoroutine((IEnumerator) _dieMethod.Invoke(hero, NormalDeathArgs(_dieMethod)));
        } catch (Exception e) {
            Log.Error("Al morir de verdad estando caída", e);
        } finally {
            _allowRealDeath = false;
        }
    }

    /// <summary>Aviso en el PC de los demás cuando alguien cae.</summary>
    private void AnnounceFall(SessionPlayer fallen) {
        if (LocalDowned) {
            return;
        }

        var text = Lang.F("{0} cayó. Ve a su lado y usa Enlazar para levantarla",
            "{0} went down. Go to her side and bind to revive her", fallen.Name);
        // Si está en otra sala, se dice en qué zona
        var vitals = _vitals?.Get(fallen.Id);
        if (fallen.Scene != CoopRunner.CurrentScene() && vitals != null && vitals.Zone != (ushort) MapZone.NONE) {
            text += Lang.F(" (en {0})", " (in {0})", Zones.Name(vitals.Zone));
        }

        Notice.Info(text, DownedNoticeSeconds);
    }

    /// <summary>Resumen para el registro de pruebas.</summary>
    public string Describe() =>
        $"caída={LocalDowned} caídos(host)={_downed.Count} petición={_pendingTarget} levantándose={_wakeUntil > 0f} cámara={_spectating}";
}
