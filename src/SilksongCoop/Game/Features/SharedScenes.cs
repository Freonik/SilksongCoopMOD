using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilksongCoop.Game.Enemies;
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
/// Igual con los jefes y las arenas (<c>BattleScene.StartBattle</c>): si quien entra está solo en la sala, la pelea no
/// empieza hasta que lleguen todos; al empezar, la arena arranca en todos los de la sala (eso ya lo hace
/// <c>EnemySync</c>).
/// Va siempre activo (ya no es un ajuste del anfitrión), pero la espera tiene un límite (<see cref="MaxWaitSeconds"/>):
/// pasado ese tiempo empieza sin quien falta, para que uno ausente o cargando no deje a todos sin jefes ni escenas. Sin
/// compañeros, el juego sigue como siempre.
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

    /// <summary>
    /// Lo más que se retiene un arranque esperando a quien falta; pasado esto empieza igual (y lo siguen los que estén en
    /// la sala). Sin límite, un compañero ausente, lejos o cargando dejaba a todos sin jefes ni escenas de historia, y en
    /// las que se retienen en cualquier sitio (<see cref="KnownStart.HoldAnywhere"/>) solo se salía dejando la sala.
    /// </summary>
    private const float MaxWaitSeconds = 45f;

    /// <summary>Lo que se guarda un «empieza» que llegó antes de tener la sala lista.</summary>
    private const float LateStartSeconds = 10f;

    /// <summary>A partir de esta distancia, a quien no estaba en la zona se le pone donde la disparó el otro.</summary>
    private const float PlaceDistance = 4f;

    private static readonly Regex CaptureName = new("take control|capture hero|disable control|capture|grab hero",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Eventos con los que una zona despierta a un jefe o arranca su pelea. Los del Cuarto Coro (Bone_East_08) van por
    /// registro: en el reencuentro, «Remeet Ready» -ENTER-> «Remeet 1» manda GOLEM FIGHT START y, 3 s después, ACTIVATE
    /// GOLEM, que enciende al jefe saliendo de la lava. Sin reconocerlos, cada PC lo empezaba cuando su Hornet pisaba la
    /// zona: el invitado no veía la lava ni al jefe subir, y el jefe le aparecía de golpe ya rugiendo.
    /// </summary>
    private static readonly HashSet<string> BossEvents = new(StringComparer.OrdinalIgnoreCase) {
        "WAKE", "BATTLE START", "START BATTLE", "BOSS START", "CHALLENGE", "REFIGHT", "BATTLE START REFIGHT", "PHANTOM START",
        "GOLEM FIGHT START", "ACTIVATE GOLEM"
    };

    /// <summary>Lo que un estado manda (o llama) cuando arranca la pelea de un jefe: cerrar las rejas o empezar la arena.</summary>
    private static readonly HashSet<string> BossStartSignals = new(StringComparer.OrdinalIgnoreCase) {
        "BG CLOSE", "BOSS GATES CLOSE", "StartBattle"
    };

    /// <summary>Hasta dónde baja la zona de un disparador de C# que cuelga en el aire (el orbe a 19 de su plataforma).</summary>
    private const float TriggerReachBelow = 24f;

    /// <summary>Lo que se ensancha a los lados esa zona, para quien espera en la plataforma de abajo.</summary>
    private const float TriggerReachSide = 6f;

    /// <summary>
    /// Lo que no es una escena de historia aunque quite el control. Los minijuegos de las pulgas («flea game»): cada uno juega
    /// su ronda en su sitio a la vez (competencia); el final de la ronda («GAME END») esperaba a que el otro entrara en la
    /// zona del que acabó y lo dejaba congelado hasta entonces. Las trampas de los cazadores («hunter trap»): la jaula atrapa a
    /// la Hornet que pisa la placa y se quedaba esperando a la otra («te espera para una escena») en vez de cerrarse. El
    /// encuentro con Shakra («Ring Shout» de «Mapper NPC»): acaba en su charla, que solo tiene quien la mueve; en el otro PC
    /// la escena le quitaba el mando y se quedaba en «Do Meet» esperando una charla que no llegaba, con Hornet sin moverse.
    /// La escena débil del prólogo («Weakness Scene», en Tut_01, Tut_03 y Bonetown): Hornet anda débil, su ataque no golpea
    /// («Weak TryAttack») y la cámara se queda fija (<c>CamLock</c>) hasta que se desmaya al final de la sala. Es de quien
    /// vive el prólogo; repetida en un compañero que ya lo pasó, lo dejaba así (un jugador contó que ni pegaba ni le
    /// pegaban, con la cámara muy abajo). Igual las otras de Hornet débil («Weakness Scene Act3 Final» en Song_25 y
    /// «Weakness Cog Drop Scene» en Cog_09_Destroyed): ponían al compañero en el sitio de quien se desmayaba.
    /// Los santuarios donde se gana una habilidad («Shrine Weaver …»: lanza, esprint, garra, salto de pared…), los de los
    /// blasones («Crest Get Shrine») y el del hechizo de la Cuna («Silk Needle Spell Get»): la habilidad es de cada personaje,
    /// así que cada uno hace la suya cuando llega; antes ponía al compañero delante del santuario y le quitaba el mando.
    /// Revisión de todas las escenas detectadas (Modding/docs/silksong/escenas-juntos.md, 06/12): siguen esperando a todos
    /// las peleas de jefe y sus retos, las cinemáticas y escenas de historia (chamanes, ascensor de la Bodega, inmersión del
    /// Abismo…), los recuerdos y los corazones de seda. Son de cada uno los despertares de enemigos o personajes sueltos
    /// (pulgas, crías de la Bestia Campana, eruditos, faroles…), los fragmentos de máscara y la mejora de blasones, las
    /// charlas con un personaje (Doctor, Costurera, Garmond, Bibliotecaria, Hija de la Forja, borde del mundo: la charla solo
    /// la tiene quien habla y el otro se quedaba sin mando) y la carrera del Maestro de esprint.
    /// </summary>
    private static readonly string[] SkippedNames = {
        "bench", "bone beast", "door_", "tube", "caravan", "toll", "flea game", "hunter trap", "ring shout", "weakness",
        "shrine weaver", "crest get shrine", "spell get",
        // Despertares de enemigos o personajes sueltos (no son peleas de jefe ni escenas de historia)
        "flea distressed", "flea rescue", "bellbeast child", "zaza beckon", "dustroach fg", "wisp flame lantern", "scholar",
        "wake range", "song pilgrim scene", "initial servitor scene", "wake scene", "garmond fighter",
        // Lo que gana o mejora cada personaje
        "heart piece", "crest upgrade shrine",
        // Charlas con un personaje: solo las tiene quien habla
        "world edge", "doctor fly", "seamstress", "garmond sleep", "librarian", "forge daughter",
        // Minijuegos de uno
        "sprintmaster"
    };

    /// <summary>
    /// Lo que se espera, siguiendo una escena de otro PC, con la FSM en un estado sin salida, Hornet sin mando y sin charla
    /// abierta, antes de devolverle el mando: la escena terminó aquí sin hacerlo (lo que lo devolvía pasa en el otro PC).
    /// </summary>
    private const float StuckFollowSeconds = 4f;

    /// <summary>Lo que se vigila una escena seguida: pasado esto, si sigue sin mando es cosa de la escena, no del seguro.</summary>
    private const float FollowWatchSeconds = 300f;

    /// <summary>
    /// Escenas que el buscador no ve (no empiezan por una zona ni le quitan el control a Hornet en su primer paso) y que
    /// todos tienen que vivir juntos. En los demás PC su FSM puede estar en cualquier estado anterior: se la pone en el
    /// estado al que lleva, salvo si ya pasó por él (<see cref="KnownStart.After"/>).
    /// </summary>
    private sealed class KnownStart {
        public string Object;
        public string FsmName;
        public string State;
        public string Event;
        public string ToState;

        /// <summary>Estados en los que la escena ya empezó o terminó en ese PC (no se repite).</summary>
        public string[] After;

        public string Label;

        /// <summary>Quien la sigue en otro PC tiene que poder hacerla (el juego no deja a un maldito).</summary>
        public bool NotWhenCursed;

        /// <summary>
        /// Quien la sigue conserva el mando: la escena no se lo quita (en el ascensor de la Bodega hay que moverse para
        /// golpear la palanca). Sin esto, quien la sigue queda sin mando como en el ritual, donde va sentada.
        /// </summary>
        public bool KeepControl;

        /// <summary>
        /// Su evento llega una sola vez (no lo repite la zona): si quien espera se aleja, se sigue esperando en vez de
        /// soltarlo, porque soltado no volvería a empezar y la FSM se quedaría parada.
        /// </summary>
        public bool HoldAnywhere;

        /// <summary>
        /// La zona es la del propio objeto (sus colliders de disparo) en vez de la distancia a donde empezó, y llega sin
        /// límite hacia arriba: quien ya subió por encima de una franja que hay que cruzar trepando también la pasó.
        /// </summary>
        public bool ZoneUpward;

        /// <summary>
        /// No se retiene: empieza aquí en el acto y los que están en la sala la siguen. El estado manda otro evento justo
        /// después (las estatuas del ascensor: retenido UNLOCK READY, llegaba CANCEL y la escena se perdía).
        /// </summary>
        public bool NoHold;
    }

    private static readonly KnownStart[] KnownStarts = {
        // El ritual de los corazones (Tut_04, acto 3): quien se sienta en el banco falso de los chamanes lo empieza; el
        // banco manda FAKE BENCH SIT ya con Hornet sentada. «Memory Bench Sit» no depende de Hornet (precarga
        // Memory_Red, quita el HUD y cuenta 1,3 s) y lleva al vídeo, a quitar los corazones y a la memoria roja
        new() {
            Object = "Snail Shamans Set", FsmName = "Dialogue", State = "Can Sit?", Event = "FAKE BENCH SIT",
            ToState = "Memory Bench Sit",
            After = new[] { "Memory Bench Sit", "Play Ritual", "Cinematic", "Advance Quest", "Load Memory Scene" },
            Label = "ritual de los corazones", NotWhenCursed = true
        },
        // El ascensor que se rompe (Under_01): entra quien pisa su detector, la puerta se cierra y lo lleva hasta el fondo,
        // donde se rompe y deja a Hornet tendida. Sin esperar, quien entraba primero bajaba solo y el compañero se quedaba
        // arriba sin poder seguirlo. Ahora espera a que estén todos dentro y empieza a la vez; los golpes a la palanca se
        // repiten en todos los PC (EnemySync.MirroredRoomEvents)
        new() {
            Object = "Understore_lift", FsmName = "Control", State = "Idle", Event = "ENTER", ToState = "Entered",
            After = new[] { "Entered", "Ready 1", "Rise Pause", "Rise", "Rise Stop", "Drop 1", "Broken" },
            Label = "ascensor de la Bodega", KeepControl = true
        },
        // El comienzo de Sea of Sorrow (Bay_02): al enlazar en el santuario de la capilla, el santuario manda CREST EVENT a
        // la secuencia de la capilla, que trae los arpones, tira de Hornet y la lleva atada a Bay_Pirate_Intro. Sin esperar,
        // solo se iba quien enlazaba y el compañero se quedaba en la capilla. Ahora espera a que estén los dos junto al
        // santuario y los lleva a la vez; quien sigue no tiene que enlazar
        new() {
            Object = "Present", FsmName = "Sequence Control", State = "Idle", Event = "CREST EVENT",
            ToState = "Harpoons Arrive",
            After = new[] { "Harpoons Arrive", "Harpoons Strain", "Harpoons Pull", "Blackout", "Change Scene" },
            Label = "comienzo del mar (arpones)", HoldAnywhere = true
        },
        // El mar que sube en la isla del tesoro (Bay_Treasure_Island): la franja «Start Range» lo pone en marcha al cruzarla
        // trepando. Sin esperar, empezaba con el compañero aún en el submarino, que se ahogaba sin poder evitarlo. Ahora espera
        // a que todos hayan llegado a la franja (o estén más arriba: quien llega tarde no espera a los que ya subieron). El
        // mar es uno para todos (LavaSync)
        new() {
            Object = "Start Range", FsmName = "Control", State = "Idle", Event = "ENTER", ToState = "Rumble Start",
            After = new[] { "Rumble Start", "End" }, Label = "mar que sube (isla del tesoro)", KeepControl = true,
            ZoneUpward = true
        },
        // La melodía del Arquitecto (Cog_09): con los cilindros completos sube una placa; quien la pisa empieza el coro y
        // el Needolin. La placa es de cada PC y solo la pisa su Hornet: sin esto, el compañero seguía con la placa subida
        // y el coro no sonaba en su sala. Ahora empieza a la vez en todos y cada uno toca su Needolin y recibe la melodía.
        // La FSM bloquea y devuelve el mando ella misma (rugido y luego «Needolin Prompt»)
        new() {
            Object = "puzzle cylinders", FsmName = "Cylinder States", State = "Pressure Plate Raise",
            Event = "PLATE DROPPED", ToState = "Start Lock",
            After = new[] {
                "Start Lock", "Singing", "Singing End 2", "Needolin Prompt", "Needolin Play", "Needolin Cancel",
                "Needolin End", "Singing 2", "BG Choir On", "Show Prompt", "Singing End", "BG Choir Off", "Has Melody",
                "Has Melody Idle", "Has Melody Sing", "Stop Choir"
            },
            Label = "melodía del Arquitecto", KeepControl = true, HoldAnywhere = true
        },
        // El ascensor de las melodías (Cog_Dancers): con las tres melodías, quien habla con el atril toca el Needolin, las
        // estatuas cantan y se abre el ascensor. Sin esto el compañero seguía viendo el ascensor cerrado hasta volver a
        // entrar. «NPC Talks End» manda CANCEL justo después de UNLOCK READY: no se retiene (NoHold), empieza en el acto y
        // la siguen los de la sala, cada uno con su Needolin
        new() {
            Object = "Boss Scene", FsmName = "Sequence", State = "NPC Talks End", Event = "UNLOCK READY",
            ToState = "Needolin Prompted Full",
            After = new[] {
                "Needolin Prompted Full", "Statues Start Singing", "Needolin End", "All Statues Singing",
                "Statues End Singing", "All Talk A 2", "All Talk A End 2", "Return Control", "Break Lock Pt1",
                "Raise Shortcut", "Break Lock Pt2", "Idle Unlocked", "Get In Lift Start", "Get In Lift Move", "In Lift",
                "Lift Start", "Lift Moving", "Fade Down", "Travel Instant", "Wait for hero pos", "Door Entry",
                "Move Down Start", "Hero Pos", "Move Down", "Hero Exit", "Hero Exited", "Gates Opened"
            },
            Label = "ascensor de las melodías", KeepControl = true, NoHold = true
        }
    };

    private sealed class Start {
        public int Id;
        public PlayMakerFSM Fsm;
        public string State;
        public string Event;
        public string Label;

        /// <summary>Las zonas de la escena (los colliders del disparador), para saber si Hornet sigue dentro.</summary>
        public Collider2D[] Zones;

        /// <summary>Despierta a un jefe (no toma el control): al estar todos solo empieza aquí, la pelea ya la reparte el coop.</summary>
        public bool IsBossStart;

        /// <summary>
        /// El arranque del jefe lo lleva una FSM de la sala, no la del jefe (el reencuentro del Cuarto Coro: «Boss
        /// Scene/Control» saca al jefe de la lava). La sincronía de enemigos no la lleva a los demás: cada PC la empezaba
        /// cuando su Hornet pisaba la zona, segundos después. Esta sí se manda a todos al empezar.
        /// </summary>
        public bool RoomIntro;

        /// <summary>Si es una arena o un jefe en vez de una escena de FSM.</summary>
        public BattleScene Battle;

        public bool IsBattle;

        /// <summary>El estado al que lleva (para ponerlo en un PC donde la FSM espera en otro estado de inicio).</summary>
        public string ToState;

        /// <summary>
        /// Cuánto baja la zona por debajo del disparador. Un orbe que cuelga en el aire (el que cierra las memorias) se
        /// toca de un salto: quien lo toca cae a la plataforma de abajo y el compañero llega por ahí.
        /// </summary>
        public float ReachBelow;

        /// <summary>La zona llega sin límite hacia arriba (<see cref="KnownStart.ZoneUpward"/>).</summary>
        public bool ReachAbove;

        /// <summary>
        /// Las rejas que cierra el arranque del jefe. Entre ellas está la arena: quien está ahí cuenta como dentro aunque no
        /// pise el disparador, que suele ser más estrecho (el de la Bestia Campana, en Bone_05, cubre solo el centro).
        /// </summary>
        public Transform[] Gates;

        /// <summary>De <see cref="KnownStarts"/>: en los demás PC se sigue desde cualquier estado anterior.</summary>
        public KnownStart Known;

        /// <summary>Si sigue sin empezar (y se puede lanzar al estar todos).</summary>
        public bool StillWaiting => IsBattle
            ? !Gone && !EnemySync.BattleStarted(Battle) && !EnemySync.BattleCompleted(Battle)
            : Fsm != null && Fsm.Fsm != null && Fsm.Fsm.ActiveStateName == State;

        public bool Gone => IsBattle ? Battle == null : Fsm == null || Fsm.Fsm == null;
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

    /// <summary>Por FSM, sus arranques (un jefe puede despertar por la zona, por un golpe o por la aguja).</summary>
    private readonly Dictionary<Fsm, List<Start>> _starts = new();
    private readonly Dictionary<int, Start> _byId = new();
    private readonly Dictionary<ushort, (string Scene, float At, bool Battle)> _waitingForMe = new();
    private GameSession _session;
    private string _scene = string.Empty;
    private string _scanned = string.Empty;
    private Pending _pending;
    private Start _lastStartLogged;
    private float _lastStartLoggedAt;
    private RemoteStart _lateStart;

    /// <summary>Aviso de espera que se ve ahora (para quitarlo al acabar).</summary>
    private string _noticeShown;

    /// <summary>La escena de otro PC que se está siguiendo aquí (y le quitó el mando a Hornet), para el seguro.</summary>
    private Start _followed;

    private float _followedAt;
    private float _stuckSince = -1f;

    public SharedScenes() {
        _sweep = new RoomSweep<PlayMakerFSM>(ScanFsm);
    }

    static SharedScenes() {
        MessageRoutes.Register(Message, Route.Everyone, reliable: true);
        RoomIndex.Track<PlayMakerFSM>();
    }

    public static void Install(Harmony harmony) {
        var process = AccessTools.Method(typeof(Fsm), "ProcessEvent");
        var single = AccessTools.Method(typeof(Fsm), nameof(Fsm.Event), new[] { typeof(FsmEvent) });
        var hooked = process ?? single;
        if (hooked == null) {
            Log.Error("Escenas juntos: no se encontró Fsm.ProcessEvent ni Fsm.Event; cada PC vivirá las escenas por su cuenta");
            return;
        }

        // Antes que los eventos de sala de EnemySync: un arranque retenido aquí no se le avisa a la sala
        harmony.Patch(hooked, prefix: new HarmonyMethod(typeof(SharedScenes), nameof(EventPrefix)) { priority = Priority.First });
        Log.Info($"Escenas juntos: gancho en Fsm.{hooked.Name}");

        var battle = AccessTools.Method(typeof(BattleScene), nameof(BattleScene.StartBattle));
        if (battle == null) {
            Log.Warn("Escenas juntos: no está BattleScene.StartBattle; las arenas y los jefes no esperan a todos");
            return;
        }

        harmony.Patch(battle, prefix: new HarmonyMethod(typeof(SharedScenes), nameof(BattlePrefix)));
    }

    public void Attach(GameSession session) {
        _session = session;
        _active = this;
        _starts.Clear();
        _byId.Clear();
        _waitingForMe.Clear();
        _scanned = string.Empty;
        _sweep.Stop();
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
            _startedFsms.Clear();
            _gaveUpFsms.Clear();
            _scanned = string.Empty;
            _sweep.Stop();
            _followed = null;
        }

        UpdateFollowed();

        var gm = GameManager.instance;
        if (_scanned != _scene && _scene.Length > 0 && gm != null && HeroController.instance != null &&
            !gm.IsInSceneTransition && gm.GameState == GlobalEnums.GameState.PLAYING && RoomWork.TryClaim()) {
            _scanned = _scene;
            try {
                Scan();
            } catch (Exception e) {
                Log.Error($"Escenas juntos: no se pudieron buscar las escenas de {_scene}", e);
            }
        } else if (_sweep.Running && RoomWork.TryClaim()) {
            try {
                StepScan();
            } catch (Exception e) {
                _sweep.Stop();
                Log.Error($"Escenas juntos: no se pudieron buscar las escenas de {_scene}", e);
            }
        }

        UpdatePending();
        UpdateNotice();
    }

    /// <summary>Apunta la escena de otro PC que se empieza a seguir aquí, para el seguro de <see cref="UpdateFollowed"/>.</summary>
    private void Follow(Start start) {
        _followed = start;
        _followedAt = Time.unscaledTime;
        _stuckSince = -1f;
    }

    /// <summary>
    /// Seguro de las escenas seguidas: si aquí la FSM se queda en un estado sin salida y Hornet sigue sin mando, sin charla
    /// abierta, la escena acabó en este PC sin devolverlo (lo que lo devolvía, como la charla con una NPC que mueve otro PC,
    /// pasa allí). Pasados unos segundos se le devuelve el mando, como lo haría la escena.
    /// </summary>
    private void UpdateFollowed() {
        var start = _followed;
        if (start == null) {
            return;
        }

        var hero = HeroController.instance;
        var gm = GameManager.instance;
        if (start.Fsm == null || hero == null || gm == null || Time.unscaledTime - _followedAt > FollowWatchSeconds) {
            _followed = null;
            return;
        }

        if (!hero.controlReqlinquished) {
            // La escena ya lo devolvió: nada que vigilar
            _followed = null;
            return;
        }

        var fsm = start.Fsm.Fsm;
        var state = fsm?.ActiveState;
        var deadEnd = !start.Fsm.enabled || fsm == null || fsm.Finished || state == null ||
                      state.Transitions == null || state.Transitions.Length == 0;
        var busy = gm.isPaused || gm.IsInSceneTransition || gm.GameState != GlobalEnums.GameState.PLAYING ||
                   hero.cState.dead || hero.cState.transitioning || Revive.LocalDowned || LocalDialogue.OpenRecently(1f);
        if (!deadEnd || busy) {
            _stuckSince = -1f;
            return;
        }

        if (_stuckSince < 0f) {
            _stuckSince = Time.unscaledTime;
            return;
        }

        if (Time.unscaledTime - _stuckSince < StuckFollowSeconds) {
            return;
        }

        _followed = null;
        Log.Warn($"Escenas juntos: {start.Label} acabó aquí en {state?.Name ?? "(sin estado)"} sin devolver el mando a Hornet; " +
                 "se le devuelve");
        try {
            hero.StartAnimationControl();
            hero.RegainControl();
            if (PlayerData.instance is { disableInventory: true } pd) {
                pd.disableInventory = false;
            }
        } catch (Exception e) {
            Log.Warn($"Al devolver el mando tras una escena seguida: {e.Message}");
        }
    }

    /// <summary>Las FSM de la sala se miran a trozos (en un cuadro eran 11–18 ms): ver <see cref="ScanFsm"/>.</summary>
    private readonly RoomSweep<PlayMakerFSM> _sweep;

    /// <summary>Las ya miradas en este recorrido (si el índice publica otro a mitad, se vuelve a empezar sin repetirlas).</summary>
    private readonly HashSet<PlayMakerFSM> _sweptFsms = new();

    private void Scan() {
        if (PartnerTravel.IsMinigameRoom(_scene)) {
            // Un minijuego con su propia entrada: sus diálogos no esperan a nadie (la pesca espera a los suyos en
            // CatchingGameSync)
            Log.Info($"Escenas juntos: {_scene} es un minijuego; sus escenas no esperan a nadie");
            return;
        }

        _sweptFsms.Clear();
        _sweep.Begin();
    }

    /// <summary>Un trozo de la búsqueda; al terminar, el resumen y la escena que ya iba empezada.</summary>
    private void StepScan() {
        if (!_sweep.Step()) {
            return;
        }

        _sweptFsms.Clear();

        if (_starts.Count > 0) {
            Log.Info($"Escenas juntos en {_scene}: {_byId.Count} ({string.Join("; ", _byId.Values.Select(s => s.Label))})");
        }

        ApplyLateStart();
    }

    /// <summary>Una FSM de la sala: si alguna de sus escenas debe esperar a los demás.</summary>
    private void ScanFsm(PlayMakerFSM fsm) {
        if (fsm.Fsm == null || !_sweptFsms.Add(fsm)) {
            return;
        }

        if (fsm == null || fsm.Fsm == null || !InRoom(fsm.gameObject.scene.name) || Coop.IsMirrorCopy(fsm.transform) ||
            SkippedByName(fsm)) {
            return;
        }

        AddKnownStarts(fsm);
        var health = fsm.GetComponentInParent<HealthManager>(true);
        // En un enemigo solo cuenta si la FSM es de jefe (título, arena o rejas) o el coop ya lo tiene por jefe
        var bossFsm = health == null || LooksLikeBoss(fsm.Fsm) || EnemySync.IsBoss(health) || HolderLooksLikeBoss(health);

        // Una FSM que espera la aguja (memorias del hilo): la entrada no sale del estado de la zona sino de uno
        // posterior («Burst? Hold.» -TRUE-> «Deep Memory Enter»), mientras Hornet sigue tocando dentro de la zona
        var needolinZone = (fsm.FsmStates ?? Array.Empty<FsmState>())
            .Select(s => s != null ? ZoneAction(s) : null)
            .FirstOrDefault(a => a != null && a.GetType().Name.IndexOf("PerformanceRegion", StringComparison.Ordinal) >= 0);

        // Un disparador de C# que le manda el evento a la FSM sin acción propia (el orbe que cierra las memorias:
        // «Handle Collect» con TriggerEnterEvent manda TOUCH y la FSM pasa de Idle a Take Control)
        Collider2D[] triggerZones = null;

        foreach (var state in fsm.FsmStates ?? Array.Empty<FsmState>()) {
            if (state?.Transitions == null) {
                continue;
            }

            var zoneAction = ZoneAction(state);
            var afterNeedolin = false;
            Collider2D[] zones = null;
            if (zoneAction == null) {
                if (needolinZone != null) {
                    zoneAction = needolinZone;
                } else {
                    triggerZones ??= TriggerComponentZones(fsm);
                    if (triggerZones.Length == 0) {
                        continue;
                    }

                    zones = triggerZones;
                }

                afterNeedolin = true;
            }

            foreach (var transition in state.Transitions) {
                if (transition == null || string.IsNullOrEmpty(transition.EventName) ||
                    afterNeedolin && transition.EventName == "FINISHED") {
                    continue;
                }

                // Con el disparador de C# solo cuentan las escenas, nunca un jefe
                if (zones != null && (health != null || !TakesControl(fsm.Fsm, transition.ToState, 0))) {
                    continue;
                }

                // Una escena (le quita el control a Hornet; nunca en un enemigo) o el despertar de un jefe
                var scene = health == null && TakesControl(fsm.Fsm, transition.ToState, 0);
                // Una NPC (la bicho de la galería de pines despierta con WAKE al acercarse Hornet) no es un jefe: retenerla
                // dejaba a la NPC dormida y avisaba de una «pelea» que no hay
                var boss = !scene && bossFsm && !IsNpc(fsm) && StartsBoss(fsm.Fsm, transition, 0);
                if (!scene && !boss) {
                    continue;
                }

                var path = LootSeeds.RoomPath(fsm.transform) + "|" + fsm.FsmName + "|" + state.Name + "|" + transition.EventName;
                var start = new Start {
                    Id = LootSeeds.Fnv(path), Fsm = fsm, State = state.Name, Event = transition.EventName,
                    Label = (boss ? "jefe " : "") +
                            $"{fsm.gameObject.name}/{fsm.FsmName} {state.Name} -{transition.EventName}-> {transition.ToState}",
                    Zones = zones ?? ZonesOf(fsm, zoneAction), IsBossStart = boss, RoomIntro = boss && health == null,
                    ToState = transition.ToState,
                    ReachBelow = zones != null ? TriggerReachBelow : 0f,
                    Gates = boss ? GatesOf(fsm.Fsm, transition.ToState) : null
                };
                if (_byId.ContainsKey(start.Id)) {
                    continue;
                }

                _byId[start.Id] = start;
                if (!_starts.TryGetValue(fsm.Fsm, out var list)) {
                    _starts[fsm.Fsm] = list = new List<Start>();
                }

                list.Add(start);
                if (start.Gates != null) {
                    Log.Info($"Escenas juntos: {start.Label}: la arena va entre {start.Gates.Length} rejas " +
                             $"(x {start.Gates.Min(g => g.position.x):0.0} a {start.Gates.Max(g => g.position.x):0.0})");
                }
            }
        }
    }

    /// <summary>Las escenas de <see cref="KnownStarts"/> que tiene esta FSM.</summary>
    private void AddKnownStarts(PlayMakerFSM fsm) {
        foreach (var known in KnownStarts) {
            if (fsm.FsmName != known.FsmName || fsm.gameObject.name != known.Object || fsm.Fsm.GetState(known.State) == null ||
                fsm.Fsm.GetState(known.ToState) == null) {
                continue;
            }

            var path = LootSeeds.RoomPath(fsm.transform) + "|" + fsm.FsmName + "|" + known.State + "|" + known.Event;
            var start = new Start {
                Id = LootSeeds.Fnv(path), Fsm = fsm, State = known.State, Event = known.Event, ToState = known.ToState,
                Label = $"{known.Label} ({fsm.gameObject.name}/{fsm.FsmName} {known.State} -{known.Event}-> {known.ToState})",
                Known = known, ReachAbove = known.ZoneUpward,
                Zones = known.ZoneUpward ? fsm.GetComponents<Collider2D>().Where(c => c.isTrigger).ToArray() : null
            };
            if (_byId.ContainsKey(start.Id)) {
                continue;
            }

            _byId[start.Id] = start;
            if (!_starts.TryGetValue(fsm.Fsm, out var list)) {
                _starts[fsm.Fsm] = list = new List<Start>();
            }

            list.Add(start);
        }
    }

    private bool InRoom(string name) =>
        name != null && _scene.Length > 0 && (name == _scene ||
                                              name.Length > _scene.Length + 1 && name[_scene.Length] == '_' &&
                                              name.StartsWith(_scene, StringComparison.Ordinal));

    /// <summary>Bancos, viajes y puertas no son escenas de historia.</summary>
    /// <summary>Si la FSM es de una NPC del juego (con su componente de NPC o de conversación), sin vida de enemigo.</summary>
    private static bool IsNpc(PlayMakerFSM fsm) {
        if (fsm.GetComponentInParent<HealthManager>(true) != null) {
            return false;
        }

        foreach (var component in fsm.GetComponents<MonoBehaviour>()) {
            var name = component != null ? component.GetType().Name : string.Empty;
            if (name is "PlayMakerNPC" or "NPCControlBase" || name.EndsWith("NPC", StringComparison.Ordinal)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>Si la FSM es de una escena que cada uno vive por su cuenta (<see cref="SkippedNames"/>).</summary>
    internal static bool SkippedByName(PlayMakerFSM fsm) {
        // Las FSM de la propia Hornet nunca son escenas de la sala. Con el juego 1.1 varias parecían una («Mantle Facing»,
        // la de agarrarse a un borde, o «Roar and Wound States»): esperan una zona de C# y pasan a un estado que quita el
        // mando. Retenerlas dejaba a la Hornet de ese PC a medio movimiento, con «Esperando a X para la escena»
        if (fsm.GetComponentInParent<HeroController>(true) != null) {
            return true;
        }

        var names = (fsm.FsmName + " " + fsm.gameObject.name + " " + (fsm.transform.parent != null ? fsm.transform.parent.name : ""))
            .ToLowerInvariant();
        return SkippedNames.Any(names.Contains);
    }

    /// <summary>
    /// La acción con la que el estado espera a Hornet: el aviso de una zona (<c>Trigger2dEvent</c>), un rango con nombre
    /// (<c>CheckAlertRangeByName</c>, como la Madre Musgosa) o la aguja cantando cerca (<c>CheckHeroPerformanceRegion</c>,
    /// como la Guerrera Gris). Null si no espera nada así.
    /// </summary>
    private static FsmStateAction ZoneAction(FsmState state) {
        foreach (var action in state.Actions ?? Array.Empty<FsmStateAction>()) {
            var name = action?.GetType().Name;
            if (name != null && (name.IndexOf("Trigger", StringComparison.Ordinal) >= 0 &&
                                 name.IndexOf("Event", StringComparison.Ordinal) >= 0 ||
                                 name.IndexOf("AlertRange", StringComparison.Ordinal) >= 0 ||
                                 name.IndexOf("PerformanceRegion", StringComparison.Ordinal) >= 0)) {
                return action;
            }
        }

        return null;
    }

    /// <summary>
    /// Los colliders de los disparadores de C# (<c>TriggerEnterEvent</c>) dentro del objeto de la FSM, que le mandan su
    /// evento al entrar Hornet. Vacío si no tiene.
    /// </summary>
    private static Collider2D[] TriggerComponentZones(PlayMakerFSM fsm) =>
        fsm.GetComponentsInChildren<MonoBehaviour>(true)
            .Where(m => m != null && m.GetType().Name == "TriggerEnterEvent")
            .SelectMany(m => m.GetComponents<Collider2D>())
            .Where(c => c != null && c.isTrigger)
            .Distinct()
            .ToArray();

    /// <summary>
    /// Los colliders de la zona: los del objeto al que mira la acción (su dueño, un objeto o el componente del disparador)
    /// o, si no tiene campos así, los del objeto de la FSM. Vacío si no hay ninguno.
    /// </summary>
    private static Collider2D[] ZonesOf(PlayMakerFSM fsm, FsmStateAction action) {
        // Un rango por nombre (CheckAlertRangeByName): el objeto con ese nombre dentro del dueño. Solo en acciones de
        // rango: en otras un texto puede nombrar otra cosa de la sala (el taladro de Coral_27 tomaba «Fly Tinker»)
        var typeName = action.GetType().Name;
        var byName = typeName.IndexOf("AlertRange", StringComparison.Ordinal) >= 0 ||
                     typeName.IndexOf("ByName", StringComparison.Ordinal) >= 0;
        foreach (var field in byName ? action.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance) : Array.Empty<FieldInfo>()) {
            var rangeName = field.GetValue(action) switch {
                FsmString { Value: { Length: > 0 } text } => text,
                string { Length: > 0 } text => text,
                _ => null
            };
            if (rangeName == null) {
                continue;
            }

            // Dentro del dueño o, si no, el más cercano con ese nombre en la misma escena
            var named = fsm.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == rangeName) ??
                        fsm.gameObject.scene.GetRootGameObjects()
                            .SelectMany(root => root.GetComponentsInChildren<Transform>(true))
                            .Where(t => t.name == rangeName)
                            .OrderBy(t => (t.position - fsm.transform.position).sqrMagnitude)
                            .FirstOrDefault();
            if (named != null) {
                var colliders = named.GetComponentsInChildren<Collider2D>(true);
                if (colliders.Length > 0) {
                    return colliders;
                }
            }
        }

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

    /// <summary>
    /// Si el aviso de la zona despierta a un jefe: el evento es de despertar (WAKE, BATTLE START…) o el estado al que
    /// lleva (o el que le sigue sin esperar nada) enseña el título de un jefe o le manda uno de esos eventos a otro.
    /// También tras una charla corta: la intro del capitán pirata (Bay_Treasure_Island, «Final Intro NPC») atrapa a Hornet,
    /// le habla (LINE_END, CONVO_END) y solo entonces manda BATTLE START. Sin verla, empezaba con el compañero abajo en el
    /// submarino, y el mar que sube con la pelea lo dejaba bajo el agua y con la pantalla a oscuras.
    /// </summary>
    private static bool StartsBoss(Fsm fsm, FsmTransition transition, int depth, int talk = 0) {
        if (depth == 0 && BossEvents.Contains(transition.EventName)) {
            return true;
        }

        var state = fsm.GetState(transition.ToState);
        if (state == null) {
            return false;
        }

        foreach (var action in state.Actions ?? Array.Empty<FsmStateAction>()) {
            if (action == null) {
                continue;
            }

            var type = action.GetType().Name;
            if (type.IndexOf("BossTitle", StringComparison.Ordinal) >= 0 ||
                (type.IndexOf("SendEvent", StringComparison.Ordinal) >= 0 || type.IndexOf("CallMethod", StringComparison.Ordinal) >= 0) &&
                SendsBossEvent(action)) {
                return true;
            }
        }

        if (state.Transitions == null) {
            return false;
        }

        foreach (var next in state.Transitions) {
            var name = next?.EventName;
            if (name == "FINISHED" && depth < 2 && StartsBoss(fsm, next, depth + 1, talk) ||
                (name == "LINE_END" || name == "CONVO_END") && talk < MaxTalkSteps && StartsBoss(fsm, next, depth, talk + 1)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>Cuántos pasos de charla (fin de línea o de charla) se siguen buscando el arranque de un jefe.</summary>
    private const int MaxTalkSteps = 4;

    /// <summary>Lo que manda el arranque de un jefe a sus rejas para cerrarlas.</summary>
    private static readonly HashSet<string> GateCloseSignals = new(StringComparer.OrdinalIgnoreCase) {
        "BG CLOSE", "BOSS GATES CLOSE"
    };

    /// <summary>
    /// Las rejas a las que el arranque de un jefe (su estado y los que le siguen solos) manda cerrarse. Solo si son dos o
    /// más: con una sola no hay un «entre» que sea la arena.
    /// </summary>
    private static Transform[] GatesOf(Fsm fsm, string toState) {
        var gates = new List<Transform>();
        var state = fsm.GetState(toState);
        for (var depth = 0; state != null && depth < 3; depth++) {
            foreach (var action in state.Actions ?? Array.Empty<FsmStateAction>()) {
                if (action == null || !SendsSignal(action, GateCloseSignals)) {
                    continue;
                }

                foreach (var field in action.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance)) {
                    if (field.FieldType != typeof(FsmEventTarget)) {
                        continue;
                    }

                    try {
                        if (field.GetValue(action) is FsmEventTarget { target: FsmEventTarget.EventTarget.GameObject } target &&
                            fsm.GetOwnerDefaultTarget(target.gameObject) is { } gate && !gates.Contains(gate.transform)) {
                            gates.Add(gate.transform);
                        }
                    } catch {
                        // Un destino que no se puede leer no es una reja
                    }
                }
            }

            var next = state.Transitions?.FirstOrDefault(t => t?.EventName == "FINISHED");
            state = next != null ? fsm.GetState(next.ToState) : null;
        }

        return gates.Count >= 2 ? gates.ToArray() : null;
    }

    /// <summary>Lo que se mira por debajo y por encima de las rejas para contar a alguien dentro de la arena.</summary>
    private const float ArenaBelow = 4f;

    private const float ArenaAbove = 10f;

    /// <summary>
    /// Lo que se deja sin contar junto a cada reja, hacia dentro: quien está debajo de una reja al cerrarse puede quedar a
    /// cualquier lado. Pasada la reja ya es fuera: tras la de la derecha de la Bestia Campana (x 103,0) sigue un pasillo y
    /// quien se para en 103,5 se queda fuera de la pelea.
    /// </summary>
    private const float ArenaSide = 1f;

    /// <summary>
    /// Si un punto está en la arena de un jefe: entre sus rejas a lo ancho y, a lo alto, entre lo que cubren las rejas y el
    /// disparador, con algo de margen para quien salta. Las rejas cierran justo eso: quien está ahí queda dentro.
    /// </summary>
    private static bool InArena(Start start, Vector2 position) {
        if (start.Gates == null) {
            return false;
        }

        float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
        foreach (var gate in start.Gates) {
            if (gate == null) {
                return false;
            }

            var at = gate.position;
            minX = Mathf.Min(minX, at.x);
            maxX = Mathf.Max(maxX, at.x);
            minY = Mathf.Min(minY, at.y);
            maxY = Mathf.Max(maxY, at.y);
        }

        foreach (var zone in start.Zones ?? Array.Empty<Collider2D>()) {
            // Un collider apagado no tiene medidas (sus límites quedan en el origen)
            if (zone != null && zone.enabled && zone.gameObject.activeInHierarchy) {
                // Unas rejas que no rodean el disparador no son su arena: entonces solo cuenta el disparador
                var centre = zone.bounds.center.x;
                if (centre < minX || centre > maxX) {
                    return false;
                }

                minY = Mathf.Min(minY, zone.bounds.min.y);
                maxY = Mathf.Max(maxY, zone.bounds.max.y);
            }
        }

        return position.x >= minX + ArenaSide && position.x <= maxX - ArenaSide &&
               position.y >= minY - ArenaBelow && position.y <= maxY + ArenaAbove;
    }

    /// <summary>
    /// Si el enemigo que lleva esa FSM tiene en su propio objeto una de jefe. La NPC de intro del capitán pirata va dentro de
    /// él: si la sala se revisaba antes de que el coop lo tuviera por jefe (pasaba en un PC sí y en otro no), no contaba.
    /// </summary>
    private static bool HolderLooksLikeBoss(HealthManager health) {
        if (health == null) {
            return false;
        }

        foreach (var own in health.GetComponents<PlayMakerFSM>()) {
            if (own != null && own.Fsm != null && LooksLikeBoss(own.Fsm)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>Si alguna parte de la FSM es de pelea de jefe: enseña su título, arranca una arena o cierra las rejas.</summary>
    private static bool LooksLikeBoss(Fsm fsm) {
        foreach (var state in fsm.States ?? Array.Empty<FsmState>()) {
            foreach (var action in state?.Actions ?? Array.Empty<FsmStateAction>()) {
                if (action == null) {
                    continue;
                }

                var type = action.GetType().Name;
                if (type.IndexOf("BossTitle", StringComparison.Ordinal) >= 0 ||
                    (type.IndexOf("SendEvent", StringComparison.Ordinal) >= 0 || type.IndexOf("CallMethod", StringComparison.Ordinal) >= 0) &&
                    SendsSignal(action, BossStartSignals)) {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>La acción manda un evento de despertar (por campo FsmEvent o por nombre).</summary>
    private static bool SendsBossEvent(FsmStateAction action) =>
        SendsSignal(action, BossEvents) || SendsSignal(action, BossStartSignals);

    private static bool SendsSignal(FsmStateAction action, HashSet<string> names) {
        foreach (var field in action.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance)) {
            object value;
            try {
                value = field.GetValue(action);
            } catch {
                continue;
            }

            var name = value switch {
                FsmEvent e => e.Name,
                FsmString fs => fs.Value,
                string text => text,
                _ => null
            };
            if (name != null && names.Contains(name)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Si algún estado de la FSM le quita el control a Hornet (una escena: el desmayo del prólogo, una captura, un
    /// santuario…). Lo usan otras sincronías para no repetir en otro PC lo que es una escena de quien la vive.
    /// </summary>
    internal static bool AnyStateTakesControl(Fsm fsm) {
        foreach (var state in fsm?.States ?? Array.Empty<FsmState>()) {
            if (state == null) {
                continue;
            }

            if (CaptureName.IsMatch(state.Name)) {
                return true;
            }

            foreach (var action in state.Actions ?? Array.Empty<FsmStateAction>()) {
                if (action != null && Relinquishes(action)) {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Si alguna acción de la FSM coloca, frena o anima a Hornet (su variable «Hero»): el santuario de la Tejedora la pone
    /// delante y le pone la animación de rezar sin pasar por <c>RelinquishControl</c> (eso lo hace su interacción).
    /// </summary>
    internal static bool ActsOnHero(Fsm fsm) {
        foreach (var state in fsm?.States ?? Array.Empty<FsmState>()) {
            foreach (var action in state?.Actions ?? Array.Empty<FsmStateAction>()) {
                if (action == null) {
                    continue;
                }

                var type = action.GetType().Name;
                if (type != "SetPosition" && type != "SetVelocity2d" && !type.StartsWith("Tk2dPlayAnimation", StringComparison.Ordinal)) {
                    continue;
                }

                foreach (var field in action.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance)) {
                    if (field.FieldType == typeof(FsmOwnerDefault) && field.GetValue(action) is FsmOwnerDefault owner &&
                        owner.OwnerOption == OwnerDefaultOption.SpecifyGameObject && owner.GameObject?.Name == "Hero") {
                        return true;
                    }
                }
            }
        }

        return false;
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
            __args[0] is not FsmEvent fsmEvent || !active._starts.TryGetValue(__instance, out var starts)) {
            return true;
        }

        try {
            var state = __instance.ActiveStateName;
            var start = starts.Find(s => s.Event == fsmEvent.Name && s.State == state);
            if (start == null) {
                return true;
            }


            return active.OnLocalStart(start);
        } catch (Exception e) {
            Log.Error("Escenas juntos: al empezar una escena", e);
            return true;
        }
    }

    /// <summary>Si esa FSM tiene retenido su arranque esperando a alguien.</summary>
    public static bool IsHolding(Fsm fsm) => !_firing && fsm != null && _active?._pending?.Start.Fsm?.Fsm == fsm;

    /// <summary>Si esa arena está retenida esperando a alguien (no empezó).</summary>
    public static bool IsHeld(BattleScene battle) => !_firing && _active?._pending?.Start.Battle == battle && battle != null;

    /// <summary>Una arena (o un jefe) va a empezar en este PC por su cuenta: como una escena, espera a todos.</summary>
    private static bool BattlePrefix(BattleScene __instance) {
        var active = _active;
        // Una pelea en marcha que espera a que Hornet entre la pone en marcha EnemySync: no se retiene
        if (active == null || _firing || EnemySync.StartingRemoteBattle || EnemySync.LateFightPending || __instance == null) {
            return true;
        }

        try {
            if (EnemySync.BattleStarted(__instance) || EnemySync.BattleCompleted(__instance) ||
                !active.InRoom(__instance.gameObject.scene.name)) {
                return true;
            }

            if (active._pending != null && active._pending.Start.Battle == __instance) {
                return false;
            }

            var start = new Start {
                Battle = __instance, IsBattle = true, Label = $"arena {__instance.name}",
                Zones = __instance.GetComponents<Collider2D>().Where(c => c.isTrigger).ToArray()
            };
            return active.OnLocalStart(start);
        } catch (Exception e) {
            Log.Error("Escenas juntos: al empezar una arena", e);
            return true;
        }
    }

    /// <summary>La escena va a empezar en este PC: si falta alguien se retiene; si no, empieza en todos.</summary>
    private bool OnLocalStart(Start start) {
        if (_session == null || !HostSettings.SharedScenes || !HasPartners()) {
            return true;
        }

        // Lo repite un evento de sala: en el otro PC ya empezó (allí estaban todos, o lo dejó pasar). Si aquí se esperaba
        // lo mismo, la espera acaba: la Reina Flor empezaba en el PC del que llegó y el que esperaba se quedaba fuera
        if (EnemySync.ApplyingRoomEvent) {
            if (_pending != null && _pending.Start.Fsm == start.Fsm && start.Fsm != null) {
                Log.Info($"Escenas juntos: {start.Label} empieza también aquí (empezó en otro PC)");
                _pending = null;
                _started++;
                if (start.IsBossStart) {
                    _startedFsms.Add(start.Fsm);
                }
                SendSimple(KindClear);
            }

            if (start.IsBossStart && start.Fsm != null) {
                _startedFsms.Add(start.Fsm);
            }

            return true;
        }

        if (start.IsBossStart && start.Event == "FINISHED" && start.Fsm != null && _startedFsms.Contains(start.Fsm)) {
            // Un paso más de una intro que ya empezó
            return true;
        }

        if (_pending != null) {
            // Ya se espera a alguien (esta u otra escena de la sala): no empieza otra
            return false;
        }

        var hero = HeroController.instance;
        var origin = hero != null ? (Vector2) hero.transform.position : Vector2.zero;
        var missing = Missing(start, origin);
        if (missing.Count > 0 && start.Known is { NoHold: true }) {
            _started++;
            Log.Info($"Escenas juntos: {start.Label} empieza en {_scene} sin esperar a {string.Join(", ", missing.Select(NameOf))} " +
                     "(no se puede retener); la siguen los que estén en la sala");
            SendStart(start);
            return true;
        }

        if (missing.Count > 0 && start.Fsm != null && _gaveUpFsms.Contains(start.Fsm)) {
            _started++;
            Log.Info($"Escenas juntos: {start.Label} sigue en {_scene} sin esperar (ya se esperó el máximo en esta escena)");
            SendStart(start);
            return true;
        }

        if (missing.Count > 0) {
            _pending = new Pending { Start = start, Since = Time.unscaledTime, Origin = origin };
            _held++;
            Log.Info($"Escenas juntos: {start.Label} en {_scene} espera a {string.Join(", ", missing.Select(NameOf))}");
            return false;
        }

        _started++;
        if (start.IsBossStart && start.Fsm != null) {
            _startedFsms.Add(start.Fsm);
        }

        // Un mismo aviso puede llegar varias veces seguidas (un evento por capullo): se anota una vez
        if (_lastStartLogged != start || Time.unscaledTime - _lastStartLoggedAt > 2f) {
            Log.Info($"Escenas juntos: {start.Label} empieza en {_scene} con todos");
        }

        _lastStartLogged = start;
        _lastStartLoggedAt = Time.unscaledTime;
        // Si alguien esperaba a este jugador para algo de esta sala, ya empezó con todos
        _waitingForMe.Clear();
        if (!start.IsBattle && (!start.IsBossStart || start.RoomIntro)) {
            SendStart(start);
        }

        return true;
    }

    /// <summary>
    /// FSM de jefe de esta sala cuyo arranque ya pasó (con todos o porque se dejó de esperar). Los pasos siguientes de su
    /// intro que avanzan solos (FINISHED) ya no esperan: retenerlos paraba la intro en un PC (Voltvyrm se quedaba en
    /// «Intro Pause» esperando a que el otro entrara en su zona).
    /// </summary>
    private readonly HashSet<PlayMakerFSM> _startedFsms = new();

    /// <summary>
    /// FSM de esta sala con la que ya se dejó de esperar por tiempo (<see cref="MaxWaitSeconds"/>): sus pasos siguientes no
    /// vuelven a esperar otros 45 s cada uno mientras quien falta sigue sin llegar (una escena con varios estados retenidos).
    /// </summary>
    private readonly HashSet<PlayMakerFSM> _gaveUpFsms = new();

    private void UpdatePending() {
        if (_pending == null) {
            return;
        }

        var start = _pending.Start;
        if (start.Gone || !start.StillWaiting || !HostSettings.SharedScenes || !HasPartners()) {
            var reason = start.Gone ? "la escena ya no está"
                : !start.StillWaiting ? "la escena cambió sola (o la empezó otro)"
                : "ya no hay a quién esperar";
            Log.Info($"Escenas juntos: se deja de esperar ({reason})");
            SendSimple(KindClear);
            _pending = null;
            if (!start.Gone && start.StillWaiting) {
                Fire(start, broadcast: false);
            }

            return;
        }

        if (start.Known is not { HoldAnywhere: true } && !HeroInZone(_pending)) {
            SendSimple(KindClear);
            _pending = null;
            if (start.Event == "FINISHED" && !start.Gone && start.StillWaiting) {
                // Un FINISHED no vuelve a llegar: soltarlo sin que pase dejaba la FSM parada para siempre
                Log.Info($"Escenas juntos: {start.Label} pasa sin esperar en {_scene} (Hornet salió de la zona y no se repetiría)");
                Fire(start, broadcast: false);
                return;
            }

            Log.Info($"Escenas juntos: se deja de esperar en {_scene} (Hornet salió de la zona de la escena)");
            return;
        }

        var now = Time.unscaledTime;
        var missing = Missing(_pending.Start, _pending.Origin);
        if (missing.Count > 0) {
            _pending.AllPresentSince = -1f;
            if (now - _pending.Since >= MaxWaitSeconds) {
                // Se esperó bastante: empieza sin quien falta, igual que cuando ya están todos (con aviso a la sala, así
                // la siguen los que estén y a quien faltaba se le quita el «te espera»). Si otro PC esperaba lo mismo,
                // su espera acaba al llegarle el arranque, como en el caso de todos presentes
                var names = string.Join(", ", missing.Select(NameOf));
                if (start.Fsm != null) {
                    _gaveUpFsms.Add(start.Fsm);
                }

                _pending = null;
                _started++;
                Log.Info($"Escenas juntos: {start.Label} empieza en {_scene} sin esperar más a {names} " +
                         $"(pasaron {MaxWaitSeconds:0} s)");
                ShowNotice(null);
                Notice.Show(start.IsBattle || start.IsBossStart
                    ? Lang.F("La pelea empieza sin {0}", "The fight starts without {0}", names)
                    : Lang.F("La escena empieza sin {0}", "The scene starts without {0}", names));
                Fire(start, broadcast: true);
                return;
            }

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
        if (start.IsBossStart) {
            if (start.Fsm != null) {
                _startedFsms.Add(start.Fsm);
            }

            // Solo aquí: el coop ya lleva la pelea del jefe a los demás de la sala, salvo la intro de una FSM de la sala
            if (broadcast) {
                if (start.RoomIntro) {
                    SendStart(start);
                } else {
                    SendSimple(KindClear);
                }
            }

            _firing = true;
            try {
                start.Fsm.Fsm.Event(start.Event);
            } finally {
                _firing = false;
            }

            return;
        }

        if (start.IsBattle) {
            // La arena avisa sola a la sala al empezar (EnemySync); a quien veía «te espera» se le quita el aviso
            if (broadcast) {
                SendSimple(KindClear);
            }

            _firing = true;
            try {
                start.Battle.StartBattle();
            } finally {
                _firing = false;
            }

            return;
        }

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

    /// <summary>Si Hornet sigue en la zona de lo que espera (con margen, para no soltarlo por un paso o un empujón).</summary>
    private static bool HeroInZone(Pending pending) {
        var hero = HeroController.instance;
        return hero != null && InZone(pending.Start, pending.Origin, hero.transform.position, 3f);
    }

    /// <summary>
    /// Si un punto está en la zona de una escena o pelea (sus colliders con el margen dado). Una zona apagada (algunas se
    /// apagan al dispararse) no tiene medidas: entonces cuenta la distancia al punto donde se disparó.
    /// </summary>
    private static bool InZone(Start start, Vector2 origin, Vector2 position, float margin) {
        // Entre las rejas del jefe ya se está dentro: si no, quien entraba por el disparador y seguía hasta el fondo de la
        // arena dejaba de esperar, el disparador no volvía a saltar y el compañero se quedaba esperándolo (Bestia Campana)
        if (start.IsBossStart && InArena(start, position)) {
            return true;
        }

        var zones = start.Zones?.Where(z => z != null && z.enabled && z.gameObject.activeInHierarchy).ToArray();
        if (zones == null || zones.Length == 0) {
            return Vector2.Distance(position, origin) <= (start.IsBattle ? 10f : 6f) + margin;
        }

        foreach (var zone in zones) {
            var bounds = zone.bounds;
            bounds.Expand(new Vector3(margin * 2f, margin * 2f, 1000f));
            if (start.ReachBelow > 0f) {
                bounds.SetMinMax(bounds.min - new Vector3(TriggerReachSide, start.ReachBelow, 0f),
                    bounds.max + new Vector3(TriggerReachSide, 0f, 0f));
            }

            if (start.ReachAbove) {
                bounds.SetMinMax(bounds.min, bounds.max + new Vector3(0f, 10000f, 0f));
            }
            if (bounds.Contains(new Vector3(position.x, position.y, bounds.center.z))) {
                return true;
            }
        }

        return false;
    }

    private bool HasPartners() => _session.Players.Any(p => !p.IsLocal);

    /// <summary>
    /// Los compañeros que faltan: no están en la sala o, si están, aún no llegaron a la zona de la escena o de la pelea
    /// (estar en la sala no basta: la arena puede quedar lejos de la puerta).
    /// </summary>
    private List<SessionPlayer> Missing(Start start, Vector2 origin) =>
        _session.Players.Where(p => !p.IsLocal && (p.Scene != _scene ||
                                                   !Coop.TryGetPartnerPosition(p.Id, out var position) ||
                                                   !InZone(start, origin, position, 1.5f))).ToList();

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
        if (kind == KindWaiting) {
            // Si lo que espera es una pelea (para decirlo así en el aviso) y a quiénes se espera (solo ellos ven el aviso)
            writer.WriteBool(_pending != null && (_pending.Start.IsBattle || _pending.Start.IsBossStart));
            var missing = _pending != null ? Missing(_pending.Start, _pending.Origin) : new List<SessionPlayer>();
            writer.WriteByte((byte) Math.Min(missing.Count, 8));
            foreach (var player in missing.Take(8)) {
                writer.WriteUShort(player.Id);
            }
        }

        _session.End();
    }

    private void OnMessage(SessionPlayer from, PacketReader reader) {
        var kind = reader.ReadByte();
        var scene = reader.ReadString(64);
        switch (kind) {
            case KindWaiting: {
                var battle = reader.ReadBool();
                var count = Math.Min((int) reader.ReadByte(), 8);
                var forMe = false;
                for (var i = 0; i < count; i++) {
                    forMe |= reader.ReadUShort() == _session.LocalId;
                }

                if (forMe) {
                    _waitingForMe[from.Id] = (scene, Time.unscaledTime, battle);
                } else {
                    _waitingForMe.Remove(from.Id);
                }

                return;
            }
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

        var current = start.Fsm.Fsm.ActiveStateName;
        if (start.Known != null) {
            FollowKnown(start, current, remote, from);
            return;
        }

        var jumpTo = (string) null;
        if (current != remote.State || start.Event != remote.Event) {
            // El mismo arranque desde otro estado de espera (el corazón de seda sube y baja: «Bob Up» / «Bob Down»)
            var same = _starts.TryGetValue(start.Fsm.Fsm, out var list)
                ? list.Find(s => s.State == current && s.Event == remote.Event && s.ToState == start.ToState)
                : null;
            if (same != null) {
                start = same;
            } else if (CanJump(start, current)) {
                // Aquí aún espera en otro punto (no tocaba la aguja): se pone donde empieza en el otro PC
                jumpTo = start.ToState;
            } else {
                Log.Info($"Escenas juntos: {start.Label}: aquí ya está en {current}, no se repite");
                return;
            }
        }

        if (_pending != null && _pending.Start == start) {
            // Quien faltaba la empezó al llegar: ya no se espera (y se le quita el aviso)
            _pending = null;
            SendSimple(KindClear);
        }

        var hero = HeroController.instance;
        if (hero != null && Vector2.Distance(hero.transform.position, remote.Position) > PlaceDistance) {
            hero.transform.position = new Vector3(remote.Position.x, remote.Position.y, hero.transform.position.z);
        }

        _joined++;
        Follow(start);
        Log.Info($"Escenas juntos: {start.Label} empieza también aquí (la disparó {(from != null ? NameOf(from) : "otro")})" +
                 (jumpTo != null ? $", desde {current}" : ""));
        if (jumpTo == null) {
            Fire(start, broadcast: false);
            return;
        }

        _firing = true;
        try {
            start.Fsm.SetState(jumpTo);
        } finally {
            _firing = false;
        }
    }

    /// <summary>
    /// Una escena de <see cref="KnownStarts"/> que empezó en otro PC: aquí se pone en su estado de inicio desde donde esté
    /// la FSM (quien no se sentó en el banco está de pie o hablando), con Hornet quieta donde la empezó el otro.
    /// </summary>
    private void FollowKnown(Start start, string current, RemoteStart remote, SessionPlayer from) {
        var who = from != null ? NameOf(from) : "otro";
        if (Array.IndexOf(start.Known.After, current) >= 0) {
            Log.Info($"Escenas juntos: {start.Label}: aquí ya está en {current}, no se repite");
            return;
        }

        if (start.Known.NotWhenCursed && PlayerData.instance is { IsAnyCursed: true }) {
            // El juego no deja hacerlo con el blasón maldito: aquí no empieza (lo hace quien no lo está)
            Log.Warn($"Escenas juntos: {start.Label} la empezó {who}, pero aquí Hornet está maldita y el juego no la deja");
            return;
        }

        if (_pending != null && _pending.Start == start) {
            _pending = null;
            SendSimple(KindClear);
        }

        var hero = HeroController.instance;
        if (hero != null) {
            if (Vector2.Distance(hero.transform.position, remote.Position) > PlaceDistance) {
                hero.transform.position = new Vector3(remote.Position.x, remote.Position.y, hero.transform.position.z);
            }

            // Como quien se sienta: sin control hasta la memoria (la escena oculta a Hornet y la devuelve al cambiar de sala),
            // salvo en las escenas en que Hornet sigue jugando (el ascensor)
            if (!start.Known.KeepControl) {
                hero.RelinquishControl();
            }
        }

        _joined++;
        if (!start.Known.KeepControl) {
            Follow(start);
        }

        Log.Info($"Escenas juntos: {start.Label} empieza también aquí (la empezó {who}), desde {current}");
        _firing = true;
        try {
            if (current == start.State) {
                start.Fsm.Fsm.Event(start.Event);
            } else {
                start.Fsm.SetState(start.ToState);
            }
        } finally {
            _firing = false;
        }
    }

    /// <summary>
    /// Si la FSM, en otro estado, aún está antes de la escena: en su primer estado, en uno que espera la zona o en otro
    /// de los arranques conocidos. Así no se repite una escena que aquí ya pasó.
    /// </summary>
    private bool CanJump(Start start, string current) {
        if (string.IsNullOrEmpty(start.ToState) || start.Fsm.Fsm.GetState(start.ToState) == null || current == start.ToState) {
            return false;
        }

        if (current == start.Fsm.Fsm.StartState) {
            return true;
        }

        var state = start.Fsm.Fsm.GetState(current);
        return state != null && ZoneAction(state) != null ||
               _starts.TryGetValue(start.Fsm.Fsm, out var list) && list.Any(s => s.State == current);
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
            var missing = Missing(_pending.Start, _pending.Origin).Select(NameOf).ToList();
            ShowNotice(missing.Count > 0
                ? _pending.Start.IsBattle || _pending.Start.IsBossStart
                    ? Lang.F("Esperando a {0} para la pelea", "Waiting for {0} for the fight", string.Join(", ", missing))
                    : Lang.F("Esperando a {0} para la escena", "Waiting for {0} for the scene", string.Join(", ", missing))
                : null);
            return;
        }

        var now = Time.unscaledTime;
        foreach (var id in _waitingForMe.Where(w => now - w.Value.At > WaitingExpireSeconds).Select(w => w.Key).ToList()) {
            _waitingForMe.Remove(id);
        }

        var waiting = _waitingForMe.Select(w => w.Key).FirstOrDefault();
        ShowNotice(waiting != 0 && _session.TryGetPlayer(waiting, out var player)
            ? _waitingForMe[waiting].Battle
                ? Lang.F("{0} te espera para una pelea", "{0} is waiting for you for a fight", NameOf(player))
                : Lang.F("{0} te espera para una escena", "{0} is waiting for you for a scene", NameOf(player))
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

    /// <summary>Dónde está la zona de una escena (centro y tamaño de la primera), para las pruebas.</summary>
    private static string ZoneText(Start start) {
        var zone = start.Zones?.FirstOrDefault(z => z != null);
        if (zone == null) {
            return "zona=-";
        }

        var bounds = zone.bounds;
        return $"zona={zone.name}({bounds.center.x:0.#},{bounds.center.y:0.#} {bounds.size.x:0.#}x{bounds.size.y:0.#}" +
               $"{(zone.enabled && zone.gameObject.activeInHierarchy ? "" : " apagada")})";
    }

    public string Describe() =>
        $"escenas[sala={_scene} encontradas={_byId.Count} esperando={(_pending != null ? _pending.Start.Label : "-")} " +
        $"me-esperan={_waitingForMe.Count} retenidas={_held} empezadas={_started} unidas={_joined}" +
        (_byId.Count > 0 ? " | " + string.Join("; ", _byId.Values.Select(s => $"{s.Label} @{s.Fsm?.Fsm?.ActiveStateName} {ZoneText(s)}")) : "") + "]";
}
