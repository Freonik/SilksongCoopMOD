using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using SilksongCoop.Game.Features;
using SilksongCoop.Game.Players;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Enemigos compartidos. Cada enemigo lo mueve un solo PC, el de su dueño (el jugador más cercano), y allí corre su IA
/// contra la Hornet de ese PC. En los demás es una marioneta: IA y física paradas, y se dibuja donde dice el dueño.
/// <para>
/// Los golpes a una marioneta corren en local (efectos, seda para quien pega) y la vida que quitaron viaja al dueño, que
/// la aplica con un golpe de verdad. La vida la manda el dueño y en la marioneta nunca baja de 1. Cuando muere en el dueño,
/// cada PC corre su propia muerte: cadáver, botín de cada uno y diario.
/// </para>
/// <para>
/// El reparto lo hace el dueño de la sala (el primero que entró): el más cercano y en pie, con margen para no cambiar a
/// cada paso, y quien acaba de pegarle cuenta como más cerca. Al cambiar de dueño, el que lo soltaba manda en qué
/// estado estaba cada FSM y el nuevo sigue desde ahí.
/// </para>
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Estado continuo de los enemigos que mueve un PC (no fiable).</summary>
    public const MessageType States = (MessageType) 63;

    /// <summary>Quién mueve cada enemigo (dueño de la sala → sala).</summary>
    public const MessageType Control = (MessageType) 64;

    /// <summary>Golpe a una marioneta, para el PC que mueve ese enemigo.</summary>
    public const MessageType HitMessage = (MessageType) 65;

    /// <summary>Vida, muertes y muertos de antes.</summary>
    public const MessageType Health = (MessageType) 66;

    /// <summary>Traspaso: en qué estado estaba cada FSM, para el nuevo dueño.</summary>
    public const MessageType Handover = (MessageType) 67;

    /// <summary>Espera tras cargar la sala antes de buscar sus enemigos.</summary>
    private const float ScanDelay = 0.5f;

    /// <summary>
    /// Segundos tras la llegada de alguien en los que se repite el envío de vida y directores: lo que se manda al momento le
    /// llega antes de escanear la sala (<see cref="ScanDelay"/> más la carga) y lo descarta.
    /// </summary>
    private const float JoinCatchUpDelay = 2f;

    private const float RescanInterval = 1f;

    /// <summary>Estados por segundo del dueño.</summary>
    private const float StatesPerSecond = 30f;

    /// <summary>
    /// Ticks entre dos estados de un enemigo que se mueve (60 ticks por segundo, 30 estados): un hueco mayor es que estuvo
    /// quieto (no se manda lo que no cambia), y la marioneta lo deja quieto hasta este tanto antes del estado nuevo.
    /// </summary>
    private const uint HoldGapTicks = 3;

    /// <summary>
    /// Retraso mínimo de dibujo de las marionetas: los 2 ticks entre estados más uno y medio de margen por los cuadros del
    /// juego. Con 2,5 la cabeza del Cuarto Coro, que se mueve en arco y rápido, a veces adelantaba al último estado, seguía
    /// su velocidad en línea recta, se pasaba y volvía.
    /// </summary>
    private const double EnemyMinDelayTicks = 3.5;

    /// <summary>Un enemigo quieto se reenvía igual cada tanto (por si se perdió el último).</summary>
    private const double KeepAliveSeconds = 1;

    private const float AssignInterval = 0.5f;

    /// <summary>Reparto completo cada tanto, para quien acaba de entrar o perdió un mensaje.</summary>
    private const float ControlResendInterval = 2f;

    private const float HealthResendInterval = 10f;

    /// <summary>Lo que tiene que estar otro más cerca, y durante cuánto, para quitarle el enemigo al dueño.</summary>
    private const float SwitchMargin = 4f;

    /// <summary>Hasta esta distancia, al tomar un enemigo se pone donde estaba en el PC que lo movía.</summary>
    private const float HandoverSnapDistance = 4f;

    /// <summary>
    /// Lo que tiene que durar esa ventaja para cambiar. Eran 5 s: el usuario subía a una plataforma y el enemigo lo seguía
    /// buscando a él con su amigo al lado (07/12). El margen de <see cref="SwitchMargin"/> evita que vaya y venga.
    /// </summary>
    private const float SwitchSeconds = 1.5f;

    /// <summary>
    /// Para un enemigo que camina (con gravedad), la altura cuenta tanto más que la distancia en horizontal: quien está en
    /// una plataforma encima no está a su alcance, aunque en línea recta quede cerca.
    /// </summary>
    private const float GroundHeightWeight = 2f;

    /// <summary>Quien le pegó hace poco cuenta como tanto más cerca, durante este tiempo.</summary>
    private const float ThreatBonus = 7f;

    private const float ThreatSeconds = 3f;

    /// <summary>Lo que espera el nuevo dueño el traspaso antes de seguir con lo que tiene.</summary>
    private const float HandoverWait = 1f;

    /// <summary>
    /// Hasta dónde un enemigo cuenta como «agarrando» a la Hornet de su dueño cuando ella está sin mando (agarres, la
    /// Mosca de Losa con Hornet en la jaula). Mientras tanto no cambia de dueño: el PC nuevo seguiría la FSM a mitad del
    /// agarre con su propia Hornet.
    /// </summary>
    private const float HoldRange = 8f;

    /// <summary>Lo que se guarda lo que llega antes de encontrar al enemigo (sala aún sin escanear).</summary>
    private const int MaxPending = 256;

    private const double TickRate = 60;

    /// <summary>Lo que se queda funcionando en una marioneta (por nombre de clase o su comienzo).</summary>
    private static readonly string[] KeepOnPuppet = {
        "HealthManager", "tk2d", "DamageHero", "SpriteFlash", "EnemyHitEffects", "EnemyDeathEffects", "PersistentBoolItem",
        "SilksongCoop"
    };

    /// <summary>
    /// FSM de un enemigo que siguen encendidas en su marioneta: las que hieren a la Hornet de cada PC con varios golpes
    /// seguidos. La carga con garras de la Primera Pecadora activa su hijo «Slice Effect», cuya FSM «hornet_multi_wounder»
    /// ve a Hornet por su collider, le manda «MULTI WOUND 3» y le avisa al jefe («MULTI HIT CONNECT») para que se pare a
    /// acuchillarla. Apagada en la marioneta, la carga atravesaba a la Hornet de los demás PC sin herirla. El aviso al jefe
    /// no se le pasa al PC que lo mueve: allí atraparía y acuchillaría a la Hornet de ese PC ({Hero}), no a esta.
    /// </summary>
    private static readonly string[] LocalOnPuppetFsms = { "hornet_multi_wounder", "cog_multihitter" };

    private static bool IsLocalOnPuppet(PlayMakerFSM fsm) =>
        Array.IndexOf(LocalOnPuppetFsms, fsm.FsmName) >= 0 || InLocalObject(fsm.transform);

    private sealed class Enemy {
        public uint Id;

        /// <summary>Número de asignación (ver <see cref="OwnershipEpoch"/>): decide qué traspaso vale en cada cambio.</summary>
        public OwnershipEpoch Ownership;

        /// <summary>Invocado o creado después de mirar la sala: viene y va, no entra en el resumen de desincronía.</summary>
        public bool CameLater;
        public string Path;
        public HealthManager Health;
        public GameObject Root;
        public Transform Transform;
        public tk2dSpriteAnimator Animator;
        public tk2dBaseSprite Sprite;
        public Renderer Renderer;
        public Rigidbody2D Body;

        /// <summary>Su caja de golpes: su FSM la apaga al esconderlo (muerto esperando volver), y la marioneta igual.</summary>
        public Collider2D Collider;

        /// <summary>Su hilo negro, si puede tenerlo (acto 3), y cuántas veces se le quitó en la marioneta.</summary>
        public BlackThreadState Thread;

        public int ThreadResets;

        /// <summary>Marioneta: lo último que dijo el dueño de su hilo (para transformarla una sola vez).</summary>
        public bool ThreadAsked;

        /// <summary>Marioneta: ya se le puso el material sin hilo (lo que haría su BlackThreadState, que aquí no corre).</summary>
        public bool ThreadVisualSet;

        /// <summary>Veces que se encendieron las carpetas que lo contienen (ver ActivateAncestors).</summary>
        public int AncestorActivations;

        /// <summary>Desde cuándo el dueño lo tiene encendido y aquí está dentro de una carpeta apagada (0: no lo está).</summary>
        public float ShownSince;

        /// <summary>Desde cuándo el dueño no lo ve (una carpeta suya apagada) y aquí sí (0: no lo está).</summary>
        public float HiddenSince;

        /// <summary>Escondido aquí porque en el dueño no se ve (ver MatchOwnerPresence).</summary>
        public bool HiddenByOwner;

        /// <summary>Cuándo se avisó por última vez de que aquí está y en el dueño no (ver EnemySync.Absence).</summary>
        public float AbsentSentAt = -100f;

        /// <summary>En el dueño de la sala: hasta cuándo vale que la sala del PC de cada jugador no lo tiene.</summary>
        public Dictionary<ushort, float> AbsentAt;

        /// <summary>Color del sprite (RGBA) y Z al registrarlo; si su FSM los cambió alguna vez, viajan en su estado.</summary>
        public uint InitialColor;

        public float InitialZ;
        public bool LookTouched;
        public uint LastSentColor;
        public float LastSentZ;

        /// <summary>
        /// Enemigo cuya FSM lo maneja (lo creó, lo recicla o le manda órdenes): lo mueve siempre el mismo PC que a él. Ver
        /// EnemySync.Followers.
        /// </summary>
        public Enemy Leader;

        /// <summary>Reparto: a quién le toca en esta vuelta (para que sus seguidores vayan con él).</summary>
        public ushort Planned;

        /// <summary>PC que lo mueve (0 = aún no se sabe).</summary>
        public ushort Controller;

        public bool Puppet;
        public readonly SnapshotBuffer Buffer = new(EnemyMinDelayTicks, waitForLate: true);
        public bool HasState;

        /// <summary>Recién hecho marioneta, sin estados aún del dueño: se queda donde estaba (ver <see cref="HoldReleased"/>).</summary>
        public bool HoldRelease;
        public float ReleaseAt;
        public Vector3 ReleasePosition;
        public Vector3 ReleaseRigPosition;
        public float ReleaseBest;
        public int LoggedWaits;
        public int LoggedSnaps;

        /// <summary>Lo que se apagó al hacerlo marioneta, para encenderlo igual.</summary>
        public readonly List<Behaviour> Disabled = new();

        public readonly List<KeyValuePair<PlayMakerFSM, bool>> Paused = new();

        /// <summary>Dónde estaba al apagar sus FSM (ver <see cref="ResumeStaleBoss"/>); null si no están apagadas.</summary>
        public Vector2? PausedPosition;

        /// <summary>Sus fuentes de sonido (índice = el que viaja) y lo último visto en cada una.</summary>
        public readonly List<KeyValuePair<AudioSource, SourceState>> Sources = new();

        /// <summary>Su jerarquía al registrarlo (índice = el que viaja como padre de lo que crea).</summary>
        public readonly List<Transform> Parts = new();

        /// <summary>
        /// Las partes que se encienden y apagan igual que en el dueño (bit = índice), como mucho
        /// <see cref="EnemyFrame.MaxStateParts"/>: ver <see cref="ChooseMaskParts"/>.
        /// </summary>
        public Transform[] MaskParts = Array.Empty<Transform>();
        public RigidbodyType2D BodyType;
        public bool BodyChanged;

        // Dueño: lo último enviado
        public PlayerSnapshot LastSent;
        public ulong LastSentParts;
        public ulong LastSentEmitting;
        public byte LastSentGuard;

        /// <summary>
        /// Sus sistemas de partículas en el orden de su jerarquía (índice = bit de la máscara; los 64 primeros, aunque su
        /// parte quede fuera de la máscara de partes) y la máscara de los que hay.
        /// </summary>
        public ParticleSystem[] PartParticles;
        public ulong ParticleParts;

        /// <summary>
        /// Sus <c>DamageHero</c> en el orden de su jerarquía (los <see cref="EnemyFrame.MaxDamagers"/> primeros; null si no
        /// tiene) y lo último que se envió (dueño) de su daño. Ver <see cref="ReadDamage"/>.
        /// </summary>
        public DamageHero[] Damagers;

        public byte[] DamageSent;

        /// <summary>Marioneta: ya se avisó de que el dueño manda otro número de DamageHero.</summary>
        public bool DamageMismatchLogged;

        /// <summary>Dueño: la capa de la raíz que se envió la última vez (viaja en cada estado; ver EnemyFrame.Entry.HasLayer).</summary>
        public int LayerSent = -1;

        /// <summary>Dueño: si el último estado enviado se había movido respecto al anterior (el primero quieto sale igual).</summary>
        public bool LastSentMoving;

        /// <summary>Armazón del que cuelga (ver EnemySync.Rigs; null si no tiene), su Animator y sus piezas animadas.</summary>
        public Transform Rig;
        public Animator RigAnimator;
        public tk2dSpriteAnimator[] RigPieces;

        /// <summary>Dueño: lo último que se vio del armazón. Marioneta: el último estado del Animator que puso el dueño.</summary>
        public EnemyFrame.RigState RigSent;
        public int RigAppliedHash;
        public float RigAppliedAt = -10f;

        /// <summary>
        /// Marioneta: dónde estaba el armazón en los últimos estados del dueño, con su tick, para dibujarlo en el mismo
        /// instante del pasado que la pieza con la vida (ver EnemySync.Rigs).
        /// </summary>
        public readonly uint[] RigTicks = new uint[RigHistory];
        public readonly Vector2[] RigPositions = new Vector2[RigHistory];
        public readonly Vector2[] RigScales = new Vector2[RigHistory];

        /// <summary>
        /// Marioneta: la pose de cada uno de esos estados (estado y momento del Animator, clip de cada pieza; los clips en
        /// filas de <see cref="EnemyFrame.MaxRigPieces"/>). Se pone en el mismo instante que la cabeza: puesta al llegar, el
        /// cuerpo iba unos 100 ms por delante de la cabeza.
        /// </summary>
        public readonly int[] RigHashes = new int[RigHistory];
        public readonly byte[] RigTimes = new byte[RigHistory];
        public readonly byte[] RigFades = new byte[RigHistory];
        public readonly ushort[] RigFadeLengths = new ushort[RigHistory];
        public readonly byte[] RigClipCounts = new byte[RigHistory];
        public readonly ushort[] RigClips = new ushort[RigHistory * EnemyFrame.MaxRigPieces];
        public int RigCount;

        /// <summary>Marioneta: el tick de la pose del armazón que está puesta (para ponerla una sola vez).</summary>
        public uint RigPoseTick = uint.MaxValue;

        /// <summary>Sus objetos sueltos (ver EnemySync.Props; null si no tiene), con su animador, su cuerpo y su tipo.</summary>
        public Transform[] Props;
        public tk2dSpriteAnimator[] PropAnimators;
        public Rigidbody2D[] PropBodies;
        public RigidbodyType2D[] PropBodyTypes;

        /// <summary>De quién colgaba cada objeto suelto al registrarlo (para volver a colgarlo como en el dueño).</summary>
        public Transform[] PropParents;

        /// <summary>En la marioneta: velocidad estimada de cada objeto suelto (para seguir igual al tomarlo).</summary>
        public Vector2[] PropVelocities;

        public Vector2[] PropLastPositions;
        public float[] PropLastTimes;

        /// <summary>Dueño: lo último que se vio de sus objetos sueltos.</summary>
        public EnemyFrame.PropState[] PropsSent;

        /// <summary>Tiene agarrada a la Hornet de su dueño (lo dice el dueño): no cambia de dueño.</summary>
        public bool Holding;

        /// <summary>Jefe: su FSM principal y sus estados de calma (null si no es jefe). Ver EnemySync.Bosses.</summary>
        public PlayMakerFSM MainFsm;

        /// <summary>Las FSM de las NPC de charla que lleva dentro (ver EnemySync.RangeStarts); null si aún no se buscaron.</summary>
        public PlayMakerFSM[] NpcFsms;

        /// <summary>Desde cuándo hay solo compañeros en la zona de su NPC de intro (-1 = nadie). Ver EnemySync.RangeStarts.</summary>
        public float RangeRemoteSince = -1f;

        /// <summary>
        /// Un jefe que muere por su propia FSM (sin <c>Die</c>, como el corazón del Rey de Coral): cada PC hace su final
        /// por su cuenta desde el mismo estado y nadie lo mueve ya.
        /// </summary>
        public bool Released;

        /// <summary>
        /// Final propio: en el PC que lo movía, hasta cuándo manda dónde está (-1 si no); en los demás, adónde lo lleva
        /// (EnemySync.FinalSequence). Cada FSM hace su final, pero el cuerpo queda donde en ese PC.
        /// </summary>
        public float FinalLeadUntil = -1f;
        public float FinalPoseAt;
        public Vector2 FinalPoseSent;
        public bool FinalFollow;
        public bool HasFinalTarget;
        public Vector2 FinalTarget;

        /// <summary>Marioneta: dónde se dibujó por última vez con lo que llega del dueño (para ver si la sala la movió aquí).</summary>
        public Vector2 Drawn;
        public bool HasDrawn;

        public HashSet<string> CalmStates;

        /// <summary>Jefe a mitad de un ataque (lo dice el dueño): solo cambia de dueño en calma.</summary>
        public bool Busy;

        /// <summary>Ya se miró si es una NPC que ofrece combate (<see cref="NpcFighter"/>).</summary>
        public bool NpcChecked;

        /// <summary>Jefe que es también una NPC con charla (Shakra, Garmond): ver EnemySync.NpcFights.</summary>
        public bool NpcFighter;

        /// <summary>Vida y partes encendidas al encontrarlo en la sala, para dejarlo como al entrar.</summary>
        public int InitialHp;

        public ulong InitialParts;

        /// <summary>Marioneta: lo último que dijo el dueño de sus partes (solo se cambia lo que él cambió).</summary>
        public ulong KnownParts;

        public bool HasParts;

        /// <summary>Marioneta: lo último que dijo el dueño de sus partículas (solo se cambia lo que él cambió).</summary>
        public ulong KnownEmitting;
        public bool HasEmitting;
        public bool HasSent;
        public double LastSentAt;
        public int LastSentHp = int.MinValue;

        /// <summary>Vida que dice el dueño (en una marioneta).</summary>
        public int KnownHp = int.MinValue;

        /// <summary>Murió en esta visita (por mensaje o aquí).</summary>
        public bool Dead;

        /// <summary>Quién lo reclamó para una escena suya (EnemySync.Claims) y hasta cuándo; 0 si nadie.</summary>
        public ushort ClaimedBy;
        public float ClaimUntil = -1f;
        public float ClaimSentAt = -100f;

        /// <summary>
        /// En el dueño: está en la muerte especial que lleva su FSM (como los husks de la pelea del Conductor, que caen y
        /// vuelven a su carpeta). No se avisa como muerte: la marioneta copia la caída con el estado de cada frame.
        /// </summary>
        public bool SpecialDying;

        // Nuevo dueño esperando el traspaso
        public float TakeDeadline = -1f;

        /// <summary>
        /// Golpes, paradas y daños sin golpe que llegaron mientras este PC esperaba el traspaso (aún marioneta): se aplican
        /// en orden al tomar el control. Nulo si no hay.
        /// </summary>
        public List<PendingHit> PendingHits;

        /// <summary>Ya se avisó en el registro de un golpe encolado o reenviado en este traspaso (para no inundarlo).</summary>
        public bool HandoverHitLogged;

        /// <summary>
        /// Golpes de otros PC que cuenta la vida de aquí (los aplicados como dueño y los que traía el traspaso): en un
        /// traspaso un golpe puede llegar dos veces (el original y el reenvío) y solo se aplica la primera. Nulo si no hay.
        /// </summary>
        public HitWindow Hits;

        /// <summary>
        /// Quién lo movía antes del controlador actual (0 si no se sabe). Su muerte vale aunque llegue después del reparto:
        /// lo mató justo antes de enterarse de que ya no era suyo.
        /// </summary>
        public ushort PreviousController;

        /// <summary>
        /// Este PC lo movía (o iba a moverlo) y lo soltó, y no lo ha vuelto a tomar: un golpe que aún le llega lo reenvía a
        /// quien lo mueve ahora. Si no lo soltó, un golpe para él es que el que pegó vio el reparto antes: se guarda.
        /// </summary>
        public bool ReleasedHere;

        // Reparto (solo el dueño de la sala)
        public ushort Candidate;
        public float CandidateSince;

        /// <summary>Turnos de un jefe (en el host): a quién ataca ahora y desde cuándo.</summary>
        public ushort TurnOwner;

        public float TurnSince;
        public ushort LastHitter;
        public float LastHitAt = -100f;

        public bool Alive => Root != null && Health != null && !Health.isDead && !Dead;
    }

    private static EnemySync _current;

    private readonly Dictionary<uint, Enemy> _enemies = new();
    private readonly Dictionary<HealthManager, Enemy> _byHealth = new();
    private readonly Dictionary<uint, (ushort Controller, uint Epoch)> _pendingControl = new();
    private readonly HashSet<uint> _pendingDead = new();
    private readonly Dictionary<tk2dSpriteAnimation, Dictionary<tk2dSpriteAnimationClip, ushort>> _clipIndex = new();
    private readonly List<EnemyFrame.Entry> _readStates = new();
    private readonly List<(uint Id, ushort Controller, uint Epoch)> _readControl = new();
    private readonly List<EnemyFrame.Health> _readHealth = new();
    private readonly List<Enemy> _batch = new();
    private readonly EnemyFrame.Hit _readHit = new();
    private readonly EnemyFrame.Handover _readHandover = new();

    private GameSession _session;
    private PlayerSync _players;
    private PartnerVitals _vitals;
    private string _scene = string.Empty;
    private ushort _sceneHash;
    private float _scanAt = -1f;
    /// <summary>Desde cuándo espera el primer escaneo a que se reparta la sala (-1 si no espera).</summary>
    private float _scanWaitSince = -1f;

    /// <summary>
    /// El primer escaneo se hizo sin dueño de la sala (pasó <see cref="OwnerWaitLimit"/>): todo quedó como propio. Cuando
    /// llegue el dueño, lo que este PC tomó así pasa a él (ver <see cref="HandToLateOwner"/>).
    /// </summary>
    private bool _scannedWithoutOwner;
    /// <summary>Lo máximo que el primer escaneo espera al dueño de la sala si hay alguien más en ella.</summary>
    private const float OwnerWaitLimit = 2f;
    private float _nextRescan;
    private float _nextStates;
    private float _nextAssign;
    private float _nextControlResend;

    /// <summary>
    /// Cuándo repetir «ya muerto» a quien acaba de entrar. El aviso de la entrada llega cuando aún carga la sala (con la de
    /// antes): se perdía y veía vivos, quietos, a los que el dueño ya había matado (Song_02, el Mite).
    /// </summary>
    private readonly List<float> _alreadyDeadResends = new();
    private float _nextHealthResend;
    /// <summary>Cuándo repetir vida y directores para quien acaba de entrar (-1 si no toca).</summary>
    private float _joinCatchUpAt = -1f;
    private bool _forceSend;
    private bool _scanned;

    /// <summary>Objeto que hace de «quien pega» en los golpes que llegan de otro PC (el juego necesita uno).</summary>
    private GameObject _remoteSource;

    // Diagnóstico
    private int _hitsSent;
    private int _hitsApplied;

    /// <summary>Golpes que llegaron dos veces (original y reenvío en un traspaso) y no se aplicaron la segunda.</summary>
    private int _duplicateHits;

    /// <summary>
    /// Número del próximo golpe que manda este PC (a cualquier enemigo; 0 no se usa: es «sin número»). Empieza en el
    /// reloj del sistema y no en 1: si este PC vuelve a conectarse, los demás aún recuerdan sus números de antes y unos
    /// más bajos se tomarían por viejos (ver <see cref="HitWindow"/>).
    /// </summary>
    private uint _nextHitSeq = unchecked((uint) Environment.TickCount);

    private uint NextHitSeq() {
        if (_nextHitSeq == 0) {
            _nextHitSeq = 1;
        }

        return _nextHitSeq++;
    }

    private int _hitEffectsSent;
    private int _hitEffectsShown;
    private int _deathsReceived;
    private int _takeovers;

    static EnemySync() {
        MessageRoutes.Register(States, Route.SameScene, reliable: false);
        MessageRoutes.Register(Control, Route.SameScene, reliable: true);
        MessageRoutes.Register(HitMessage, Route.SameScene, reliable: true);
        MessageRoutes.Register(Health, Route.SameScene, reliable: true);
        MessageRoutes.Register(Handover, Route.SameScene, reliable: true);
        MessageRoutes.Register(HandoverVarsMessage, Route.SameScene, reliable: true);
        MessageRoutes.Register(Sounds, Route.SameScene, reliable: true);
        MessageRoutes.Register(Spawns, Route.SameScene, reliable: true);
        MessageRoutes.Register(LaunchedEvent, Route.SameScene, reliable: true);
        MessageRoutes.Register(BattleEvent, Route.SameScene, reliable: true);
        MessageRoutes.Register(RoomEventMessage, Route.SameScene, reliable: true);
        MessageRoutes.Register(FightSyncMessage, Route.SameScene, reliable: true);
        MessageRoutes.Register(DirectorSpawnsMessage, Route.SameScene, reliable: false);
        MessageRoutes.Register(PartEventMessage, Route.SameScene, reliable: true);
        MessageRoutes.Register(LocalBreakMessage, Route.SameScene, reliable: true);
    }

    public void Attach(GameSession session, PlayerSync players, PartnerVitals vitals) {
        // El escaneo completo lee los enemigos del índice de sala: que ya estén en el primer recorrido
        Util.RoomIndex.Track<HealthManager>();
        Util.RoomIndex.Track<BattleScene>();
        Util.RoomIndex.Track<PlayMakerFSM>();
        _session = session;
        _players = players;
        _vitals = vitals;
        _current = this;
        session.On(States, OnStates);
        session.On(Control, OnControl);
        session.On(HitMessage, OnHit);
        session.On(Health, OnHealth);
        session.On(Handover, OnHandover);
        session.On(HandoverVarsMessage, OnHandoverVars);
        session.On(Sounds, OnSounds);
        session.On(Spawns, OnSpawns);
        session.On(LaunchedEvent, OnLaunched);
        session.On(BattleEvent, OnBattle);
        session.On(RoomEventMessage, OnRoomEvent);
        session.On(DirectorSpawnsMessage, OnDirectorSpawns);
        session.On(FightSyncMessage, OnFightSync);
        session.On(PartEventMessage, OnPartEvent);
        session.On(LocalBreakMessage, OnLocalBreak);
        session.PlayerSceneChanged += OnPlayerSceneChanged;
        session.PlayerLeft += OnPlayerLeft;
        _scene = string.Empty;
    }

    public void Detach() {
        if (_session != null) {
            _session.On(States, null);
            _session.On(Control, null);
            _session.On(HitMessage, null);
            _session.On(Health, null);
            _session.On(Handover, null);
            _session.On(HandoverVarsMessage, null);
            _session.On(Sounds, null);
            _session.On(Spawns, null);
            _session.On(LaunchedEvent, null);
            _session.On(BattleEvent, null);
            _session.On(RoomEventMessage, null);
            _session.On(FightSyncMessage, null);
            _session.On(PartEventMessage, null);
            _session.On(LocalBreakMessage, null);
            _session.On(DirectorSpawnsMessage, null);
            _session.PlayerSceneChanged -= OnPlayerSceneChanged;
            _session.PlayerLeft -= OnPlayerLeft;
            _session = null;
        }

        // Sin coop, todos los enemigos vuelven a moverse solos
        foreach (var enemy in _enemies.Values) {
            try {
                if (enemy.Puppet) {
                    TakeControl(enemy, null, "fin del coop");
                }
            } catch (Exception e) {
                Log.Error($"Devolver el enemigo {enemy.Path}", e);
            }
        }

        Clear();
        if (_remoteSource != null) {
            Object.Destroy(_remoteSource);
            _remoteSource = null;
        }

        if (_current == this) {
            _current = null;
        }
    }

    private void Clear() {
        _alreadyDeadResends.Clear();
        ClearReleasedPieces();
        _waitingSounds.Clear();
        _joinCatchUpAt = -1f;
        _layoutResends.Clear();
        _savedHandovers.Clear();
        _handoverVars.Clear();
        _enemies.Clear();
        _pausedNpcFsms.Clear();
        _npcEventsLogged.Clear();
        _byHealth.Clear();
        _pendingControl.Clear();
        _pendingDead.Clear();
        _clipIndex.Clear();
        _fsmOwners.Clear();
        _rigs.Clear();
        _shared = null;
        _pendingSharedStart = null;
        _directors.Clear();
        _directorChoices.Clear();
        _directorChoiceNames.Clear();
        _directorValues.Clear();
        PuppetSpawnFsms.Clear();
        _sourceOwners.Clear();
        PendingSounds.Clear();
        PendingSpawns.Clear();
        ClearLaunched();
        _battles.Clear();
        _battleIds.Clear();
        _fightMoved.Clear();
        _stickyAudio.Clear();
        _deferredFight = null;
        ClearLateIntros();
        _alertFlagsSent.Clear();
        _prefabs.Clear();
        _prefabIndex = null;
        _context = null;
        ContextStack.Clear();
        _localEvents.Clear();
        _forwarded.Clear();
        _scanned = false;
        _fullStage = -1;
        _roomFsmsBegun = false;
        _roomFsmSweep?.Stop();
        _roomFsmVisited.Clear();
    }

    /// <summary>Llamar cada frame, después de la red y de dibujar a los compañeros.</summary>
    public void Update(string scene) {
        if (_session == null) {
            return;
        }

        if (scene != _scene) {
            Log.Info($"Enemigos: sala {(scene.Length > 0 ? scene : "cargando")}");
            _scene = scene;
            _sceneHash = PlayerSnapshot.HashScene(scene);
            Clear();
            _scanAt = scene.Length > 0 ? Time.unscaledTime + ScanDelay : -1f;
            _scanWaitSince = -1f;
            _scannedWithoutOwner = false;
        }

        if (_scene.Length == 0) {
            return;
        }

        var now = Time.unscaledTime;
        var gm = GameManager.instance;
        if (gm != null && gm.IsInSceneTransition) {
            if (!_leavingSent && _scanned) {
                _leavingSent = true;
                SendLeavingHandovers();
            }
        } else {
            _leavingSent = false;
        }

        RetryWaitingSounds(now);
        var scanStart = FrameCost.Now;
        UpdateOrphanGrab(now);
        if (_scanAt >= 0f && now >= _scanAt && ShouldWaitForOwner(now)) {
            // Sin dueño y con compañía: se espera al reparto para no registrar todo como propio
        } else if (_scanAt >= 0f && now >= _scanAt) {
            // Con la sala ya en el índice: el escaneo completo se reparte en varios cuadros (ver StepFullScan)
            if (Util.RoomIndex.IsReady<HealthManager>()) {
                _scanAt = -1f;
                BeginFullScan();
            }
        } else if (_fullStage >= 0) {
            if (StepFullScan()) {
                _nextRescan = now + RescanInterval;
            }
        } else if (_scanned && now >= _nextRescan) {
            _nextRescan = now + RescanInterval;
            Scan(false);
        }

        FrameCost.Probe("Enemies.Scan", scanStart);

        if (!_scanned) {
            return;
        }

        if (_scannedWithoutOwner && _session.OwnerOf(_scene) != 0) {
            _scannedWithoutOwner = false;
            HandToLateOwner(_session.OwnerOf(_scene));
        }

        if (_session.IsLocalSceneOwner && now >= _nextAssign) {
            _nextAssign = now + AssignInterval;
            Assign(now);
        }

        var step = FrameCost.Now;
        UpdateAbsence(now);
        step = FrameCost.Step("Enemies.UpdateAbsence", step);
        UpdateTakeovers(now);
        step = FrameCost.Step("Enemies.UpdateTakeovers", step);
        RefreshAlerts();
        step = FrameCost.Step("Enemies.RefreshAlerts", step);
        ResendAlreadyDead();
        step = FrameCost.Step("Enemies.ResendAlreadyDead", step);
        SendPendingReleases();
        step = FrameCost.Step("Enemies.SendPendingReleases", step);
        ResendLocalLayouts(now);
        step = FrameCost.Step("Enemies.ResendLocalLayouts", step);
        UpdatePuppets();
        step = FrameCost.Step("Enemies.UpdatePuppets", step);
        GuardPuppetFsms(now);
        step = FrameCost.Step("Enemies.GuardPuppetFsms", step);
        UpdateFinalFollow();
        step = FrameCost.Step("Enemies.UpdateFinalFollow", step);
        UpdateSharedFinal();
        step = FrameCost.Step("Enemies.UpdateSharedFinal", step);
        UpdateDirectors();
        step = FrameCost.Step("Enemies.UpdateDirectors", step);
        UpdateFollowedScenes();
        step = FrameCost.Step("Enemies.UpdateFollowedScenes", step);
        SendDirectorSpawns(now);
        step = FrameCost.Step("Enemies.SendDirectorSpawns", step);
        SweepLaunched(now);
        step = FrameCost.Step("Enemies.SweepLaunched", step);
        UpdateLifetimes();
        step = FrameCost.Step("Enemies.UpdateLifetimes", step);
        CheckDeferredFight();
        step = FrameCost.Step("Enemies.CheckDeferredFight", step);
        ApplyLateIntros();
        step = FrameCost.Step("Enemies.ApplyLateIntros", step);
        if (_session.CanSend) {
            CheckRevived();
            step = FrameCost.Step("Enemies.CheckRevived", step);
            CheckSpecialDeaths();
            step = FrameCost.Step("Enemies.CheckSpecialDeaths", step);
            CheckFinalSequences();
            step = FrameCost.Step("Enemies.CheckFinalSequences", step);
            SendFinalPoses(now);
            step = FrameCost.Step("Enemies.SendFinalPoses", step);
            CheckRangeStarts(now);
            step = FrameCost.Step("Enemies.CheckRangeStarts", step);
            CheckWakeRanges(now);
            step = FrameCost.Step("Enemies.CheckWakeRanges", step);
            CheckNpcClaims(now);
            step = FrameCost.Step("Enemies.CheckNpcClaims", step);
            SendRoomChoices(now);
            step = FrameCost.Step("Enemies.SendRoomChoices", step);
            SendStates(now);
            step = FrameCost.Step("Enemies.SendStates", step);
            if (_joinCatchUpAt >= 0f && now >= _joinCatchUpAt) {
                // Quien entró ya escaneó: vida y directores otra vez, que lo del momento lo descartó
                _joinCatchUpAt = -1f;
                _nextHealthResend = 0f;
                ResendDirectorStates();
            }

            SendHealth(now);
            step = FrameCost.Step("Enemies.SendHealth", step);
            SendSpawns();
            step = FrameCost.Step("Enemies.SendSpawns", step);
        } else {
            PendingSpawns.Clear();
        }
    }

    // =====================================================================================================
    // Enemigos de la sala
    // =====================================================================================================

    /// <summary>
    /// De la sala: su escena o una de las que el juego le carga encima con su nombre (<c>Bone_05_boss</c> con la Bestia
    /// Campana, <c>Bone_East_08_boss_golem</c>, <c>Greymoor_05_boss</c>). Sin ellas, esos jefes iban por libre en cada PC.
    /// </summary>
    private bool InRoom(UnityEngine.SceneManagement.Scene scene) {
        var name = scene.name;
        return name != null && _scene.Length > 0 && (name == _scene ||
               name.Length > _scene.Length + 1 && name[_scene.Length] == '_' && name.StartsWith(_scene, StringComparison.Ordinal));
    }

    /// <summary>Lo que puede tardar el registro de enemigos del escaneo completo en un cuadro.</summary>
    private const double FullScanBudgetMs = 1.5;

    /// <summary>Paso del escaneo completo en marcha: -1 ninguno, 0 registrando enemigos, 1 a 4 lo demás de la sala.</summary>
    private int _fullStage = -1;

    /// <summary>Por dónde va el registro en la lista del índice, y de qué recorrido es esa lista.</summary>
    private int _fullCursor;

    private int _fullGeneration;

    /// <summary>Si ya empezó a mirar las FSM de la sala en el paso 2.</summary>
    private bool _roomFsmsBegun;
    private int _fullFound;
    private int _fullFrames;
    private double _fullWorstMs;

    /// <summary>Lo más que tardó cada paso en un cuadro (registro, arenas, FSM de la sala, seguidores, directores).</summary>
    private readonly double[] _fullStageMs = new double[5];

    /// <summary>
    /// Empieza el escaneo completo de la sala: todos los enemigos (también los inactivos), con la ruta tal como está al
    /// cargar. En un solo cuadro eran 21–34 ms; ahora se registran a trozos de <see cref="FullScanBudgetMs"/> y cada paso
    /// de después (arenas, peleas de jefe, seguidores, directores) va en su cuadro. Hasta el final no cuenta como
    /// escaneada, como mientras se esperaba al principio: lo que llega para esta sala espera igual.
    /// </summary>
    private void BeginFullScan() {
        _fullStage = 0;
        _roomFsmsBegun = false;
        _fullCursor = 0;
        _fullGeneration = Util.RoomIndex.Generation;
        _fullFound = 0;
        _fullFrames = 0;
        _fullWorstMs = 0;
        Array.Clear(_fullStageMs, 0, _fullStageMs.Length);
    }

    /// <summary>Un trozo del escaneo completo; true al terminar.</summary>
    private bool StepFullScan() {
        // Cada paso, en un cuadro en el que no corra otra búsqueda grande de la sala
        if (!RoomWork.TryClaim()) {
            return false;
        }

        var start = FrameCost.Now;
        var done = false;
        var stage = _fullStage;
        switch (_fullStage) {
            case 0:
                if (RegisterSome(start)) {
                    _fullStage = 1;
                }

                break;
            case 1:
                // Las FSM que corrieron antes de registrar a su enemigo se apuntaron como «de nadie»
                _fsmOwners.Clear();
                try {
                    ScanBattles();
                } catch (Exception e) {
                    Log.Error($"Arenas de {_scene}", e);
                }

                _fullStage = 2;
                break;
            case 2:
                try {
                    // Las FSM de la sala, también a trozos; al terminar, la vida máxima y qué es jefe
                    if (!_roomFsmsBegun) {
                        _roomFsmsBegun = true;
                        BeginRoomFsms();
                    }

                    if (!StepRoomFsms()) {
                        break;
                    }

                    _roomFsmsBegun = false;
                    _roomMaxHp = 0;
                    foreach (var enemy in _enemies.Values) {
                        // Lo que no se puede matar no cuenta: el jefe de verdad sería el de más vida sin eso
                        if (enemy.InitialHp < UnkillableHp) {
                            _roomMaxHp = Math.Max(_roomMaxHp, enemy.InitialHp);
                        }
                    }

                    foreach (var enemy in _enemies.Values) {
                        if (enemy.Root != null) {
                            ClassifyBoss(enemy);
                            HideNpcTalk(enemy);
                        }
                    }
                } catch (Exception e) {
                    _roomFsmsBegun = false;
                    Log.Error($"Peleas de jefe de {_scene}", e);
                }

                _fullStage = 3;
                break;
            case 3:
                try {
                    LinkFollowers();
                } catch (Exception e) {
                    Log.Error($"Enemigos que maneja otro en {_scene}", e);
                }

                _fullStage = 4;
                break;
            default:
                try {
                    ScanDirectors();
                } catch (Exception e) {
                    Log.Error($"Directores de jefe de {_scene}", e);
                }

                _scanned = true;
                ScheduleLocalLayouts();
                try {
                    RequestFightState();
                } catch (Exception e) {
                    Log.Error($"Preguntar cómo va la pelea de {_scene}", e);
                }

                _fullStage = -1;
                done = true;
                break;
        }

        _fullFrames++;
        var ms = (FrameCost.Now - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        _fullWorstMs = Math.Max(_fullWorstMs, ms);
        _fullStageMs[Math.Min(stage, _fullStageMs.Length - 1)] = Math.Max(_fullStageMs[Math.Min(stage, _fullStageMs.Length - 1)], ms);
        if (done) {
            Log.Info($"Enemigos de {_scene}: {_fullFound}; los mueve {Describe(OwnerOfScene())} (escaneo en {_fullFrames} cuadros, " +
                     $"máx. {_fullWorstMs:0.0} ms: registro {_fullStageMs[0]:0.0}, arenas {_fullStageMs[1]:0.0}, FSM {_fullStageMs[2]:0.0}, " +
                     $"seguidores {_fullStageMs[3]:0.0}, directores {_fullStageMs[4]:0.0})");
        }

        return done;
    }

    /// <summary>
    /// Registra enemigos de la lista del índice hasta gastar el presupuesto del cuadro; true cuando no queda ninguno. El
    /// orden es el de la sala (escena a escena, raíz a raíz, como GetComponentsInChildren), el mismo en todos los PC: dos
    /// con la misma ruta reciben la misma identidad en cada uno.
    /// </summary>
    private bool RegisterSome(long start) {
        var all = Util.RoomIndex.All<HealthManager>();
        if (Util.RoomIndex.Generation != _fullGeneration) {
            // Terminó otro recorrido a mitad: se sigue en la lista nueva desde el principio (los ya registrados se saltan)
            _fullGeneration = Util.RoomIndex.Generation;
            _fullCursor = 0;
        }

        var limit = start + (long) (FullScanBudgetMs * System.Diagnostics.Stopwatch.Frequency / 1000.0);
        while (_fullCursor < all.Count) {
            var health = all[_fullCursor++];
            if (health == null || !InRoom(health.gameObject.scene)) {
                continue;
            }

            _fullFound += Register(health) ? 1 : 0;
            if (FrameCost.Now > limit) {
                return false;
            }
        }

        return true;
    }

    /// <summary>Busca los enemigos activos de la sala que aún no estaban (el escaneo completo es <see cref="BeginFullScan"/>).</summary>
    private void Scan(bool full) {
        var found = 0;
        {
            var registerStart = FrameCost.Now;
            foreach (var health in HealthManager.EnumerateActiveEnemies()) {
                // Una invocación recién creada la apunta su envío, con la identidad que llevará a los otros PC
                if (health != null && !_byHealth.ContainsKey(health) && InRoom(health.gameObject.scene) &&
                    !IsPendingSummon(health)) {
                    found += Register(health) ? 1 : 0;
                }
            }

            if (found > 0) {
                FrameCost.Probe("Enemies.Register (enemigos nuevos)", registerStart);
                _fsmOwners.Clear();
                Log.Info($"Enemigos nuevos en {_scene}: {found}");
                var linkStart = FrameCost.Now;
                try {
                    LinkFollowers();
                } catch (Exception e) {
                    Log.Error($"Enemigos que maneja otro en {_scene}", e);
                }

                FrameCost.Probe("Enemies.LinkFollowers", linkStart);
            }
        }
    }

    /// <param name="summonId">Una invocación: su identidad (la misma en todos los PC); 0 si no lo es.</param>
    /// <param name="summonController">Una invocación: quién la mueve (el PC que la creó).</param>
    private bool Register(HealthManager health, uint summonId = 0, ushort summonController = 0) {
        if (_byHealth.TryGetValue(health, out var old)) {
            // Una invocación que sale otra vez del pool con el mismo objeto es otra: la anterior se olvida
            if (summonId == 0) {
                return false;
            }

            Forget(old);
        }

        if (summonId != 0 && _enemies.TryGetValue(summonId, out var clash)) {
            Forget(clash);
        }

        // Un segundo HealthManager en el mismo objeto no es otro enemigo
        var first = health.GetComponent<HealthManager>();
        if (first != health) {
            return false;
        }

        var path = PathOf(health.transform);
        var id = summonId != 0 ? summonId : EnemyFrame.Hash(path);
        while (summonId == 0 && _enemies.ContainsKey(id)) {
            // Dos con la misma ruta (clones con el mismo nombre): el orden de búsqueda es el mismo en todos los PC
            id = EnemyFrame.Hash(path + "#" + id);
        }

        var enemy = new Enemy {
            Id = id,
            Path = path,
            Health = health,
            Root = health.gameObject,
            Transform = health.transform,
            Animator = health.GetComponent<tk2dSpriteAnimator>(),
            Sprite = health.GetComponent<tk2dBaseSprite>(),
            Renderer = health.GetComponent<Renderer>(),
            Body = health.GetComponent<Rigidbody2D>(),
            Collider = health.GetComponent<Collider2D>(),
            Thread = health.GetComponent<BlackThreadState>(),
            Controller = summonId != 0 ? summonController : OwnerOfScene(),
            CameLater = summonId != 0 || _scanned
        };
        AdoptChildSprite(enemy);
        _enemies[id] = enemy;
        _byHealth[health] = enemy;
        RegisterSources(enemy);
        foreach (var part in health.GetComponentsInChildren<Transform>(true)) {
            if (enemy.Parts.Count >= MaxParts) {
                break;
            }

            // Las púas que crea (con FSM propia en cada PC) no son partes: cada PC tiene un número distinto
            if (InLocalObject(part, health.transform)) {
                continue;
            }

            enemy.Parts.Add(part);
        }

        ChooseMaskParts(enemy);
        enemy.InitialHp = health.hp;
        enemy.InitialParts = ReadParts(enemy);
        FindParticles(enemy);
        FindDamagers(enemy);
        RegisterRig(enemy);
        RegisterProps(enemy);
        enemy.InitialColor = ColorOf(enemy);
        enemy.InitialZ = enemy.Transform.position.z;
        if (_scanned) {
            // Uno que aparece después del escaneo (los demás se clasifican al terminar, con la sala ya mirada)
            ClassifyBoss(enemy);
            HideNpcTalk(enemy);
        }
        if (summonId == 0 && _pendingControl.TryGetValue(id, out var pendingControl)) {
            _pendingControl.Remove(id);
            enemy.Ownership.Observe(pendingControl.Epoch);
            enemy.Controller = pendingControl.Controller;
        }

        if (_pendingDead.Remove(id)) {
            HideDead(enemy);
            return true;
        }

        if (enemy.Controller != _session.LocalId && !health.isDead) {
            MakePuppet(enemy);
        }

        return true;
    }

    /// <summary>Deja de seguir a un enemigo (una invocación cuyo objeto se reutiliza para otra).</summary>
    private void Forget(Enemy enemy) {
        _enemies.Remove(enemy.Id);
        if (enemy.Health != null) {
            _byHealth.Remove(enemy.Health);
        }

        foreach (var source in enemy.Sources) {
            if (source.Key != null) {
                _sourceOwners.Remove(source.Key);
            }
        }

        // El armazón: si el objeto lo reutiliza el pool para otro enemigo, no debe seguir atribuido a este
        if (enemy.Rig != null && _rigs.TryGetValue(enemy.Rig, out var rigOwner) && rigOwner == enemy) {
            _rigs.Remove(enemy.Rig);
        }

        _fsmOwners.Clear();
    }

    /// <summary>Sala + jerarquía con el índice entre hermanos: la misma en todos los PC para el mismo enemigo.</summary>
    private static string PathOf(Transform transform) {
        var path = new StringBuilder();
        for (var node = transform; node != null; node = node.parent) {
            path.Insert(0, "/" + node.name + "#" + node.GetSiblingIndex());
        }

        return transform.gameObject.scene.name + path;
    }

    /// <summary>
    /// Si el primer escaneo debe esperar: la sala aún no tiene dueño y hay otro jugador en ella. Con el dueño sin repartir,
    /// este PC registraría todo como suyo y el dueño real ignoraría lo que mandara. Espera como mucho
    /// <see cref="OwnerWaitLimit"/> segundos.
    /// </summary>
    private bool ShouldWaitForOwner(float now) {
        if (_session == null || _session.OwnerOf(_scene) != 0) {
            return false;
        }

        var others = false;
        foreach (var player in _session.Players) {
            others |= !player.IsLocal && player.Scene == _scene;
        }

        if (!others) {
            return false;
        }

        if (_scanWaitSince < 0f) {
            _scanWaitSince = now;
        }

        if (now - _scanWaitSince >= OwnerWaitLimit) {
            Log.Warn($"Enemigos de {_scene}: la sala sigue sin dueño tras {OwnerWaitLimit:0} s; se escanea igual");
            _scannedWithoutOwner = true;
            return false;
        }

        return true;
    }

    /// <summary>
    /// Llegó el dueño de una sala escaneada sin él. Si es otro PC, los enemigos que este tomó por defecto (de la sala, sin
    /// reparto conocido) pasan a él: si no, los dos PC movían los mismos enemigos y nadie lo corregía.
    /// </summary>
    private void HandToLateOwner(ushort owner) {
        var me = _session.LocalId;
        if (owner == me) {
            return;
        }

        var moved = 0;
        foreach (var enemy in new List<Enemy>(_enemies.Values)) {
            if (enemy.Controller == me && !enemy.CameLater && !enemy.Ownership.Known) {
                SetController(enemy, owner);
                moved++;
            }
        }

        Log.Info($"Enemigos de {_scene}: llegó el dueño (jugador {owner}); {moved} tomados por defecto pasan a él");
    }

    private ushort OwnerOfScene() {
        var owner = _session.OwnerOf(_scene);
        return owner != 0 ? owner : _session.LocalId;
    }

    // =====================================================================================================
    // Marioneta
    // =====================================================================================================

    /// <summary>La IA en C# de la raíz que apaga la marioneta (en el orden de GetComponents, igual en todos los PC).</summary>
    private static List<MonoBehaviour> RootAi(Enemy enemy) {
        var list = new List<MonoBehaviour>();
        if (enemy.Root == null) {
            return list;
        }

        foreach (var behaviour in enemy.Root.GetComponents<MonoBehaviour>()) {
            if (behaviour != null && !(behaviour is PlayMakerFSM) && !Keep(behaviour)) {
                list.Add(behaviour);
            }
        }

        return list;
    }

    /// <summary>
    /// Al tomarlo: la IA en C# y las FSM, encendidas o apagadas como en el PC que lo movía (si las cuentas coinciden). Lo
    /// guardado al hacerlo marioneta podía ser viejo: un Walker que su FSM encendió al despertar seguía apagado aquí.
    /// </summary>
    private void ApplyEnabledMasks(Enemy enemy, EnemyFrame.Handover handover) {
        var changed = 0;
        try {
            var behaviours = RootAi(enemy);
            if (handover.RootCount != 255 && handover.RootCount == behaviours.Count) {
                for (var i = 0; i < behaviours.Count; i++) {
                    var on = (handover.RootMask & (1UL << i)) != 0;
                    if (behaviours[i] != null && behaviours[i].enabled != on) {
                        behaviours[i].enabled = on;
                        changed++;
                    }
                }
            }

            var fsms = new List<PlayMakerFSM>(FsmsOf(enemy));
            if (handover.FsmCount != 255 && handover.FsmCount == fsms.Count) {
                for (var i = 0; i < fsms.Count; i++) {
                    var on = (handover.FsmMask & (1UL << i)) != 0;
                    if (fsms[i] != null && fsms[i].enabled != on) {
                        if (on) {
                            // Sigue desde su estado, no desde el inicial
                            fsms[i].Fsm.RestartOnEnable = false;
                        }

                        fsms[i].enabled = on;
                        changed++;
                    }
                }
            }
        } catch (Exception e) {
            Log.Warn($"Traspaso de {enemy.Path}: no se pudo poner lo encendido como en el dueño ({e.Message})");
        }

        if (changed > 0) {
            Log.Info($"Traspaso de {enemy.Root.name}: {changed} componentes o FSM encendidos o apagados como en el dueño");
        }
    }

    private static bool Keep(Behaviour behaviour) {
        var name = behaviour.GetType().Name;
        var space = behaviour.GetType().Namespace;
        if (space != null && space.StartsWith("SilksongCoop", StringComparison.Ordinal)) {
            return true;
        }

        foreach (var keep in KeepOnPuppet) {
            if (name.StartsWith(keep, StringComparison.Ordinal)) {
                return true;
            }
        }

        return false;
    }

    private void MakePuppet(Enemy enemy) {
        if (enemy.Puppet || enemy.Root == null) {
            return;
        }

        enemy.Puppet = true;
        enemy.HasState = false;
        enemy.HasParts = false;
        enemy.HasEmitting = false;
        // Lo movía este PC (lo dibujaba en el presente): sin volver de golpe al pasado del otro PC
        enemy.Buffer.Clear(startAtNewest: true);
        enemy.RigCount = 0;
        enemy.RigPoseTick = uint.MaxValue;
        if (enemy.Transform != null) {
            enemy.HoldRelease = true;
            enemy.ReleaseAt = Time.unscaledTime;
            enemy.ReleasePosition = enemy.Transform.position;
            enemy.ReleaseRigPosition = enemy.Rig != null ? enemy.Rig.position : Vector3.zero;
            enemy.ReleaseBest = float.MaxValue;
        }

        ReleaseSilkUse(enemy);
        PauseFsms(enemy);

        // La IA en C# (Walker, Crawler, Recoil...): solo la del propio enemigo
        foreach (var behaviour in enemy.Root.GetComponents<MonoBehaviour>()) {
            if (behaviour == null || !behaviour.enabled || behaviour is PlayMakerFSM || Keep(behaviour)) {
                continue;
            }

            behaviour.enabled = false;
            enemy.Disabled.Add(behaviour);
        }

        HideNpcTalk(enemy);
        if (enemy.Body != null) {
            // Ya marioneta (se repite): lo guardado es el de antes, no el Kinematic que puso el mod
            if (!enemy.BodyChanged) {
                enemy.BodyType = enemy.Body.bodyType;
            }

            enemy.BodyChanged = true;
            enemy.Body.linearVelocity = Vector2.zero;
            enemy.Body.angularVelocity = 0f;
            enemy.Body.bodyType = RigidbodyType2D.Kinematic;
        }
    }

    /// <summary>
    /// Apaga las FSM encendidas del enemigo sin que vuelvan a su estado inicial al encenderlas (el traspaso dice desde dónde
    /// seguir). Se puede repetir: lo que ya estaba apagado por el mod no se apunta dos veces.
    /// </summary>
    private void PauseFsms(Enemy enemy) {
        foreach (var fsm in FsmsOf(enemy)) {
            if (!fsm.enabled || IsLocalOnPuppet(fsm)) {
                continue;
            }

            if (!enemy.Paused.Exists(p => p.Key == fsm)) {
                enemy.Paused.Add(new KeyValuePair<PlayMakerFSM, bool>(fsm, fsm.Fsm.RestartOnEnable));
                if (enemy.PausedPosition == null && enemy.Transform != null) {
                    enemy.PausedPosition = enemy.Transform.position;
                }
            }

            // Se apaga sin haber empezado: su estado inicial no llegaría a guardar con qué objetos trabaja
            // (EnemySync.StartGetters); se buscan ya, como al cargar la sala en el PC del dueño
            if (!fsm.Fsm.Started) {
                RunStartGetters(enemy, fsm);
            }

            NotePausedNpcFsm(fsm);

            fsm.Fsm.RestartOnEnable = false;
            fsm.enabled = false;
        }
    }

    /// <summary>
    /// Al tomarlo, antes de aplicar los golpes guardados: la vida con la que lo soltó el dueño anterior y los golpes de
    /// otros PC que ya cuenta (esos no se aplican otra vez aunque también estén guardados o lleguen reenviados). Solo de
    /// un traspaso dirigido a este PC: el de quien se fue de la sala puede ser de hace unos segundos, con otro dueño en
    /// medio, y su vida lo curaría.
    /// </summary>
    private void TakeHandoverHealth(Enemy enemy, EnemyFrame.Handover handover) {
        if (_session == null || enemy.Health == null) {
            return;
        }

        var me = _session.LocalId;
        if (handover != null && handover.HasHp && handover.To == me) {
            // Como la de las marionetas: sin bajar de 1 (la muerte la manda quien lo mata)
            enemy.Health.hp = Math.Max(1, handover.Hp);
            enemy.KnownHp = handover.Hp;
            (enemy.Hits ??= new HitWindow()).Merge(handover.Hits);
            return;
        }

        // Sin esa vida, la de aquí ya cuenta los golpes de mi Hornet a la marioneta (no se cura al tomarlo): si alguno
        // vuelve guardado o reenviado, no se aplica otra vez. Como antes, se pierde si el dueño anterior no lo contó
        var lastSent = unchecked(_nextHitSeq - 1);
        if (lastSent != 0) {
            (enemy.Hits ??= new HitWindow()).MarkThrough(me, lastSent);
        }
    }

    /// <summary>Este PC pasa a mover el enemigo: se enciende lo apagado y, con traspaso, cada FSM sigue en su estado.</summary>
    private void TakeControl(Enemy enemy, EnemyFrame.Handover handover, string why) {
        enemy.TakeDeadline = -1f;
        if (!enemy.Puppet) {
            return;
        }

        if (handover == null) {
            // Un traspaso que llegó antes, o el que dejó al irse quien lo movía
            handover = TakeSavedHandover(enemy);
            if (handover != null) {
                why += ", con el traspaso guardado";
            }
        } else {
            _savedHandovers.Remove(enemy.Id);
        }

        enemy.Puppet = false;
        // Tenía agarrada a la Hornet de su dueño (que se fue, cayó o está en pausa; allí la suelta GrabRelease). Aquí no se
        // sigue desde el agarre: su FSM se llevaría a la Hornet de este PC a la boca. Sigue desde su estado de aquí.
        if (enemy.Holding && handover != null) {
            Log.Info($"{enemy.Path}: pasa a este PC con la Hornet de su dueño agarrada; no sigue desde el agarre");
            var held = handover;
            handover = new EnemyFrame.Handover {
                To = held.To, VelocityX = 0f, VelocityY = 0f, BodyType = held.BodyType, GravityScale = held.GravityScale,
                Hp = held.Hp
            };
            handover.Hits.Merge(held.Hits);
        }

        enemy.Holding = false;
        if (enemy.Root == null) {
            return;
        }

        TakeHandoverHealth(enemy, handover);

        // Aquí estaba escondido porque el dueño no lo veía (con 3 jugadores, el que lo toma puede verlo): ahora manda este PC
        if (enemy.HiddenByOwner) {
            enemy.HiddenByOwner = false;
            enemy.HiddenSince = 0f;
            if (!enemy.Root.activeSelf) {
                enemy.Root.SetActive(true);
            }

            Log.Info($"{enemy.Path}: estaba escondido por su dueño anterior; este PC lo mueve y se vuelve a ver");
        }

        if (handover != null && handover.Layer != 255 && enemy.Root.layer != handover.Layer) {
            enemy.Root.layer = handover.Layer;
        }

        if (handover != null && enemy.Body != null) {
            if (handover.Constraints != 255) {
                enemy.Body.constraints = (RigidbodyConstraints2D) handover.Constraints;
            }

            if (handover.Simulated != 255) {
                enemy.Body.simulated = handover.Simulated == 1;
            }
        }

        // Donde estaba en el PC que lo movía, si está cerca (la marioneta iba un poco por detrás)
        if (handover != null && !float.IsNaN(handover.PositionX) && enemy.Transform != null) {
            var position = enemy.Transform.position;
            var owner = new Vector3(handover.PositionX, handover.PositionY, position.z);
            if (Vector2.Distance(position, owner) < HandoverSnapDistance) {
                enemy.Transform.position = owner;
                if (enemy.Body != null) {
                    enemy.Body.position = owner;
                }
            }
        }

        if (enemy.BodyChanged && enemy.Body != null) {
            enemy.Body.bodyType = handover != null && handover.BodyType <= 2 ? (RigidbodyType2D) handover.BodyType : enemy.BodyType;
            if (handover != null && !float.IsNaN(handover.GravityScale)) {
                enemy.Body.gravityScale = handover.GravityScale;
            }

            enemy.BodyChanged = false;
            if (handover != null) {
                enemy.Body.linearVelocity = new Vector2(handover.VelocityX, handover.VelocityY);
            }
        }

        foreach (var behaviour in enemy.Disabled) {
            if (behaviour != null) {
                behaviour.enabled = true;
                if (behaviour is InteractableBase interactable) {
                    RefreshInteraction(enemy, interactable);
                }
            }
        }

        enemy.Disabled.Clear();
        RestorePropBodies(enemy);
        QueueAlertRefresh(enemy);
        ApplySavedHandoverVars(enemy);
        var setStates = 0;
        foreach (var pair in enemy.Paused) {
            var fsm = pair.Key;
            if (fsm == null) {
                continue;
            }

            fsm.enabled = true;
            fsm.Fsm.RestartOnEnable = pair.Value;
            if (handover == null) {
                continue;
            }

            // Los nombres viajan cortados a 32 letras (EnemyFrame.Handover.ClipName): se comparan igual de cortados. Un objeto
            // puede tener dos FSM con el mismo nombre (el Bone Hunter Child de las oleadas de Ant_05b lleva una «Control» de
            // dos estados y la de verdad): las dos van con la misma clave, y cada una toma el estado que tiene
            var key = EnemyFrame.Handover.ClipName(HandoverKey(fsm));
            var current = EnemyFrame.Handover.ClipName(fsm.ActiveStateName);
            string missing = null;
            var done = false;
            foreach (var state in handover.States) {
                if (state.Key != key || state.Value.Length == 0) {
                    continue;
                }

                if (state.Value == current) {
                    done = true;
                    break;
                }

                var target = FullStateName(fsm, state.Value);
                if (target == null) {
                    missing ??= state.Value;
                    continue;
                }

                try {
                    fsm.SetState(target);
                    setStates++;
                } catch (Exception e) {
                    Log.Warn($"Traspaso de {enemy.Path}: la FSM {fsm.FsmName} no pudo ir a {state.Value} ({e.Message})");
                }

                done = true;
                break;
            }

            if (!done && missing != null) {
                Log.Warn($"Traspaso de {enemy.Path}: la FSM {fsm.FsmName} no tiene un estado «{missing}»");
            }
        }

        enemy.Paused.Clear();
        if (handover == null) {
            ResumeStaleBoss(enemy);
            ContinueSpineVolley(enemy);
        } else {
            ApplyEnabledMasks(enemy, handover);
            ResumeSilkUse(enemy);
        }

        enemy.PausedPosition = null;
        ResumeThreadAttacks(enemy);
        // Lo que ya suena no se vuelve a anunciar: los demás lo oyen igual desde que era suyo
        foreach (var source in enemy.Sources) {
            source.Value.Playing = source.Key != null && source.Key.isPlaying && source.Key.clip != null;
            source.Value.Clip = source.Value.Playing ? source.Key.clip : null;
        }

        enemy.HasSent = false;
        enemy.LastSentHp = int.MinValue;
        _takeovers++;
        var states = handover != null && handover.States.Count > 0
            ? ": " + string.Join(", ", handover.States.ConvertAll(s => $"{s.Key}={s.Value}"))
            : string.Empty;
        // Cómo se dibujó mientras era marioneta (para ver tirones en el registro de un jugador)
        var buffer = enemy.Buffer;
        var drawing = buffer.Waits != enemy.LoggedWaits || buffer.Snaps != enemy.LoggedSnaps
            ? $"; de marioneta esperó {buffer.Waits - enemy.LoggedWaits} cuadros, {buffer.Snaps - enemy.LoggedSnaps} saltos del reloj, retraso {buffer.Delay:0.0} ticks, variación {buffer.Jitter:0.0}"
            : $"; de marioneta, retraso {buffer.Delay:0.0} ticks";
        enemy.LoggedWaits = buffer.Waits;
        enemy.LoggedSnaps = buffer.Snaps;
        Log.Info($"Muevo {enemy.Root.name} ({why}{(handover != null ? $", {setStates} FSM cambiadas{states}" : string.Empty)}{drawing})");
        ApplyPendingHits(enemy);
    }

    /// <summary>Dibuja cada marioneta donde dice su dueño, un poco en el pasado para que el movimiento sea continuo.</summary>
    private void UpdatePuppets() {
        var time = Time.unscaledTimeAsDouble;
        foreach (var enemy in _enemies.Values) {
            if (enemy.HoldRelease) {
                if (!enemy.Puppet || Time.unscaledTime - enemy.ReleaseAt > ReleaseHoldSeconds) {
                    enemy.HoldRelease = false;
                } else if (!enemy.Dead && enemy.Root != null) {
                    HoldReleased(enemy);
                    continue;
                }
            }

            if (!enemy.Puppet || enemy.Dead || enemy.Root == null || !enemy.HasState) {
                continue;
            }

            if (!enemy.Buffer.Sample(time, out var state)) {
                continue;
            }

            try {
                // Primero el armazón: la pieza con la vida cuelga de él y moverlo después la desplazaría
                PlaceRig(enemy);
                Apply(enemy, state);
            } catch (Exception e) {
                Log.Error($"Dibujar el enemigo {enemy.Path}", e);
                enemy.HasState = false;
            }
        }
    }

    /// <summary>Lo más que una marioneta recién hecha espera quieta a que su nuevo dueño llegue a donde la dejó.</summary>
    private const float ReleaseHoldSeconds = 0.5f;

    /// <summary>A esta distancia del sitio donde se soltó, el nuevo dueño ya llegó.</summary>
    private const float ReleaseMatchDistance = 0.35f;

    /// <summary>A menos de esta distancia, que vuelva a alejarse es que pasó por el sitio (entre dos estados).</summary>
    private const float ReleasePassDistance = 1.5f;

    /// <summary>
    /// ¿El nuevo dueño llegó a donde este PC dejó el enemigo? Quien lo toma lo mostraba un poco en el pasado (como toda
    /// marioneta) y sigue desde ahí: sus primeros estados son lo que este PC ya enseñó. Dibujarlos hacía volver atrás y
    /// repetir el último movimiento (la cabeza del Cuarto Coro bajaba 2 unidades y volvía a subir al traspasarse).
    /// </summary>
    private static bool CaughtUp(Enemy enemy, in PlayerSnapshot state) {
        var distance = Vector2.Distance(new Vector2(state.X, state.Y), enemy.ReleasePosition);
        var caught = distance < ReleaseMatchDistance || (distance > enemy.ReleaseBest && enemy.ReleaseBest < ReleasePassDistance);
        enemy.ReleaseBest = Math.Min(enemy.ReleaseBest, distance);
        if (caught) {
            enemy.HoldRelease = false;
        }

        return caught;
    }

    /// <summary>
    /// Al pasar el enemigo al otro PC, hasta que el nuevo dueño llega a donde estaba (<see cref="CaughtUp"/>): ahí, quieto.
    /// Sin nada que lo pusiera, su animación lo movía sola (la cabeza del Cuarto Coro iba casi una unidad a un lado un
    /// cuadro y volvía).
    /// </summary>
    private static void HoldReleased(Enemy enemy) {
        if (enemy.Rig != null) {
            var rig = enemy.Rig.position;
            if ((Vector2) rig != (Vector2) enemy.ReleaseRigPosition) {
                enemy.Rig.position = new Vector3(enemy.ReleaseRigPosition.x, enemy.ReleaseRigPosition.y, rig.z);
            }
        }

        var t = enemy.Transform;
        if (t != null && (Vector2) t.position != (Vector2) enemy.ReleasePosition) {
            t.position = new Vector3(enemy.ReleasePosition.x, enemy.ReleasePosition.y, t.position.z);
        }
    }

    private void Apply(Enemy enemy, in PlayerSnapshot state) {
        var active = (state.Extra & EnemyFrame.ActiveBit) != 0;
        if (active) {
            MatchOwnerPresence(enemy, state.Visible);
        } else {
            enemy.ShownSince = enemy.HiddenSince = 0f;
        }

        if (enemy.HiddenByOwner) {
            active = false;
        }

        if (enemy.Root.activeSelf != active) {
            enemy.Root.SetActive(active);
        }

        if (!active) {
            return;
        }

        var t = enemy.Transform;
        t.position = new Vector3(state.X, state.Y, t.position.z);
        enemy.Drawn = new Vector2(state.X, state.Y);
        enemy.HasDrawn = true;
        var scale = t.localScale;
        var sx = Mathf.Abs(scale.x) * (state.FacingRight ? 1f : -1f);
        var sy = Mathf.Abs(scale.y) * ((state.Extra & EnemyFrame.NegativeScaleYBit) != 0 ? -1f : 1f);
        if (sx != scale.x || sy != scale.y) {
            t.localScale = new Vector3(sx, sy, scale.z);
        }

        var angles = t.localEulerAngles;
        var rotation = state.Rotation / 100f;
        if (Mathf.Abs(Mathf.DeltaAngle(angles.z, rotation)) > 0.01f) {
            t.localEulerAngles = new Vector3(angles.x, angles.y, rotation);
        }

        if (enemy.Renderer != null) {
            enemy.Renderer.enabled = (state.Extra & EnemyFrame.RendererBit) != 0;
        }

        if (enemy.Collider != null) {
            enemy.Collider.enabled = (state.Extra & EnemyFrame.ColliderBit) != 0;
        }

        if (enemy.Health != null) {
            enemy.Health.isDead = (state.Extra & EnemyFrame.IsDeadBit) != 0;
        }

        SyncThread(enemy, (state.Extra & EnemyFrame.ThreadedBit) != 0);

        if (enemy.Sprite != null) {
            var flipX = (state.Extra & EnemyFrame.FlipXBit) != 0;
            var flipY = (state.Extra & EnemyFrame.FlipYBit) != 0;
            if (enemy.Sprite.FlipX != flipX) {
                enemy.Sprite.FlipX = flipX;
            }

            if (enemy.Sprite.FlipY != flipY) {
                enemy.Sprite.FlipY = flipY;
            }
        }

        if (enemy.Body != null) {
            enemy.Body.linearVelocity = Vector2.zero;
        }

        var animator = enemy.Animator;
        if (animator == null || animator.Library == null || state.SpriteId == EnemyFrame.NoClip) {
            return;
        }

        var clips = animator.Library.clips;
        if (clips == null || state.SpriteId >= clips.Length) {
            return;
        }

        var clip = clips[state.SpriteId];
        var frame = (int) state.Collection;
        if (clip == null || clip.frames == null || clip.frames.Length == 0) {
            return;
        }

        frame = Mathf.Clamp(frame, 0, clip.frames.Length - 1);
        if (animator.CurrentClip != clip) {
            animator.PlayFromFrame(clip, frame);
        } else if (Math.Abs(animator.CurrentFrame - frame) > 1) {
            animator.SetFrame(frame);
        }
    }

    // =====================================================================================================
    // Dueño: estado y vida
    // =====================================================================================================

    private void SendStates(float now) {
        if (now < _nextStates) {
            return;
        }

        _nextStates = now + 1f / StatesPerSecond;
        var time = Time.unscaledTimeAsDouble;
        var tick = (uint) (time * TickRate);
        _batch.Clear();
        foreach (var enemy in _enemies.Values) {
            if (enemy.Puppet || enemy.Dead || enemy.Root == null || enemy.Controller != _session.LocalId) {
                continue;
            }

            PollSources(enemy);
            var state = Read(enemy);
            var parts = ReadParts(enemy);
            var emitting = ReadEmitting(enemy);
            var rigChanged = enemy.Rig != null && ReadRig(enemy);
            var propsChanged = enemy.Props != null && ReadProps(enemy);
            var damageChanged = enemy.Damagers != null && ReadDamage(enemy);
            var layer = enemy.Root.layer;
            var layerChanged = layer != enemy.LayerSent;
            enemy.Holding = HoldsLocalHero(enemy);
            enemy.Busy = BossBusy(enemy);
            var guard = EnemyFrame.Guard(enemy.Health.IsInvincible, enemy.Health.InvincibleFromDirection, enemy.Holding,
                enemy.Busy);
            var color = ColorOf(enemy);
            var z = enemy.Transform.position.z;
            if (!enemy.LookTouched && (color != enemy.InitialColor || Mathf.Abs(z - enemy.InitialZ) > 0.001f)) {
                enemy.LookTouched = true;
            }

            var sameLook = !enemy.LookTouched || color == enemy.LastSentColor && Mathf.Abs(z - enemy.LastSentZ) < 0.001f;
            // Si el último que salió aún se movía, el primero quieto también sale: sin él, la marioneta sigue la velocidad
            // de los dos últimos, se pasa y vuelve de golpe (la cabeza del Cuarto Coro, cuando su golpe congela el juego
            // un instante en este PC)
            if (!_forceSend && enemy.HasSent && !enemy.LastSentMoving && SameLook(state, enemy.LastSent) && parts == enemy.LastSentParts &&
                emitting == enemy.LastSentEmitting && !rigChanged && !propsChanged && !damageChanged && !layerChanged && guard == enemy.LastSentGuard && sameLook && time - enemy.LastSentAt < KeepAliveSeconds) {
                continue;
            }

            enemy.LastSentColor = color;
            enemy.LastSentZ = z;
            enemy.LastSentMoving = enemy.HasSent &&
                                   (Mathf.Abs(state.X - enemy.LastSent.X) >= 0.001f || Mathf.Abs(state.Y - enemy.LastSent.Y) >= 0.001f);
            enemy.LastSent = state;
            enemy.LastSentParts = parts;
            enemy.LastSentEmitting = emitting;
            enemy.LastSentGuard = guard;
            enemy.LayerSent = layer;
            enemy.HasSent = true;
            enemy.LastSentAt = time;
            _batch.Add(enemy);
        }

        _forceSend = false;
        SendSounds();
        // Se llenan por tamaño: los que llevan objetos sueltos o armazón ocupan mucho más (las moscas de la Madre de
        // moscas desbordaban el paquete con 32 estados fijos)
        var next = 0;
        while (next < _batch.Count) {
            var writer = _session.Begin(States);
            EnemyFrame.WriteStatesHeader(writer, _sceneHash, tick, 0);
            var countAt = writer.Position - 1;
            var count = 0;
            while (next < _batch.Count && count < EnemyFrame.MaxStatesPerMessage) {
                var sent = _batch[next];
                var size = EnemyFrame.StateSize(sent.LookTouched, sent.ParticleParts != 0, sent.Rig != null, sent.RigSent,
                    sent.Props != null, sent.PropsSent, sent.DamageSent?.Length ?? 0, sent.LayerSent >= 0);
                if (size > writer.Remaining) {
                    if (count == 0) {
                        // Ni solo cabe: se salta (no debería pasar) para no atascar a los demás
                        Log.Warn($"El estado de {sent.Path} no cabe en un mensaje ({size} bytes)");
                        next++;
                        continue;
                    }

                    break;
                }

                next++;
                count++;
                EnemyFrame.WriteState(writer, sent.Id, sent.LastSent, sent.LastSentParts, sent.LastSentGuard,
                    sent.LookTouched, sent.LastSentColor, sent.LastSentZ, sent.ParticleParts != 0, sent.LastSentEmitting,
                    sent.Rig != null, sent.Props != null, sent.DamageSent, sent.LayerSent);
                if (sent.Rig != null) {
                    EnemyFrame.WriteRig(writer, sent.RigSent);
                }

                if (sent.Props != null) {
                    EnemyFrame.WriteProps(writer, sent.PropsSent);
                }
            }

            var end = writer.Position;
            writer.Seek(countAt);
            writer.WriteByte((byte) count);
            writer.Seek(end);
            _session.End();
        }
    }

    /// <summary>Si este enemigo (de este PC) tiene agarrada a Hornet local: ella sin mando y pegada a él.</summary>
    private static bool HoldsLocalHero(Enemy enemy) {
        var hero = HeroController.instance;
        var pd = PlayerData.instance;
        if (hero == null || pd == null || !hero.controlReqlinquished || World.BenchSeat.LocalSitting() || Features.Revive.LocalDowned ||
            enemy.Transform == null) {
            return false;
        }

        return Vector2.Distance(hero.transform.position, enemy.Transform.position) < HoldRange;
    }

    /// <summary>Color del sprite en RGBA, un byte cada uno (blanco si no tiene sprite).</summary>
    private static uint ColorOf(Enemy enemy) {
        if (enemy.Sprite == null) {
            return uint.MaxValue;
        }

        Color32 c = enemy.Sprite.color;
        return (uint) c.r << 24 | (uint) c.g << 16 | (uint) c.b << 8 | c.a;
    }

    /// <summary>Marioneta: el color y la Z que le puso su FSM en el dueño.</summary>
    private static void ApplyLook(Enemy enemy, uint color, float z) {
        if (enemy.Sprite != null && ColorOf(enemy) != color) {
            enemy.Sprite.color = new Color32((byte) (color >> 24), (byte) (color >> 16), (byte) (color >> 8), (byte) color);
        }

        var position = enemy.Transform.position;
        if (Mathf.Abs(position.z - z) > 0.0001f) {
            enemy.Transform.position = new Vector3(position.x, position.y, z);
        }
    }

    private static bool SameLook(in PlayerSnapshot a, in PlayerSnapshot b) =>
        Mathf.Abs(a.X - b.X) < 0.001f && Mathf.Abs(a.Y - b.Y) < 0.001f && a.FacingRight == b.FacingRight &&
        a.Extra == b.Extra && a.Visible == b.Visible && a.SpriteId == b.SpriteId && a.Collection == b.Collection && a.Rotation == b.Rotation;

    private PlayerSnapshot Read(Enemy enemy) {
        var t = enemy.Transform;
        var position = t.position;
        var scale = t.localScale;
        var active = enemy.Root.activeInHierarchy;
        byte extra = 0;
        if (enemy.Root.activeSelf) {
            extra |= EnemyFrame.ActiveBit;
        }

        if (enemy.Renderer != null && enemy.Renderer.enabled) {
            extra |= EnemyFrame.RendererBit;
        }

        if (enemy.Sprite != null) {
            if (enemy.Sprite.FlipX) {
                extra |= EnemyFrame.FlipXBit;
            }

            if (enemy.Sprite.FlipY) {
                extra |= EnemyFrame.FlipYBit;
            }
        }

        if (scale.y < 0f) {
            extra |= EnemyFrame.NegativeScaleYBit;
        }

        if (enemy.Collider != null && enemy.Collider.enabled) {
            extra |= EnemyFrame.ColliderBit;
        }

        if (enemy.Health != null && enemy.Health.isDead) {
            extra |= EnemyFrame.IsDeadBit;
        }

        if (enemy.Thread != null && enemy.Thread.IsVisiblyThreaded) {
            extra |= EnemyFrame.ThreadedBit;
        }

        var clip = EnemyFrame.NoClip;
        byte frame = 0;
        if (active && enemy.Animator != null && enemy.Animator.CurrentClip != null && enemy.Animator.Library != null) {
            clip = ClipIndex(enemy.Animator.Library, enemy.Animator.CurrentClip);
            frame = (byte) Mathf.Clamp(enemy.Animator.CurrentFrame, 0, 255);
        }

        var rotation = Mathf.Repeat(t.localEulerAngles.z, 360f);
        return new PlayerSnapshot {
            X = position.x,
            Y = position.y,
            FacingRight = scale.x >= 0f,
            // En los enemigos: si en este PC se ve (encendido en la jerarquía, no solo él)
            Visible = active,
            Extra = extra,
            SpriteId = clip,
            Collection = frame,
            Rotation = (ushort) Mathf.Min(35999, Mathf.RoundToInt(rotation * 100f))
        };
    }

    /// <summary>Qué partes hijas están encendidas (las que enciende y apaga su FSM: brillos, ondas, cajas de daño).</summary>
    /// <summary>
    /// Qué partes van en la máscara. Caben 64 y hay jefes con más (la Primera Pecadora tiene 98): con las 64 primeras de la
    /// jerarquía, sus garras («Slice Effect», la 93) no se encendían nunca en la marioneta. Van primero las que sus FSM
    /// encienden y apagan con «ActivateGameObject» (el látigo diagonal de Lace perdida, «Whip Attack A», no tiene collider
    /// ni dibujo propio, solo hijos, y se quedaba fuera), luego las que cuentan (con collider, daño, FSM o algo que se ve),
    /// en el orden de la jerarquía, y luego las demás hasta llenarla. Sale de sus componentes y de sus FSM tal como vienen
    /// en la sala, no de su estado: es la misma en todos los PC.
    /// </summary>
    private static void ChooseMaskParts(Enemy enemy) {
        var driven = new HashSet<Transform>();
        foreach (var fsm in enemy.Root.GetComponentsInChildren<PlayMakerFSM>(true)) {
            if (fsm.Fsm == null || fsm.FsmStates == null) {
                continue;
            }

            foreach (var state in fsm.FsmStates) {
                if (state?.Actions == null) {
                    continue;
                }

                foreach (var action in state.Actions) {
                    if (action == null || action.GetType().Name != "ActivateGameObject") {
                        continue;
                    }

                    foreach (var field in FieldsOf(action.GetType())) {
                        var target = field.GetValue(action) switch {
                            HutongGames.PlayMaker.FsmOwnerDefault owner => fsm.Fsm.GetOwnerDefaultTarget(owner),
                            HutongGames.PlayMaker.FsmGameObject variable => variable.Value,
                            _ => null
                        };
                        if (target != null) {
                            driven.Add(target.transform);
                        }
                    }
                }
            }
        }

        var first = new List<Transform>();
        var important = new List<Transform>();
        var rest = new List<Transform>();
        for (var i = 1; i < enemy.Parts.Count; i++) {
            var part = enemy.Parts[i];
            if (part == null) {
                continue;
            }

            if (driven.Contains(part)) {
                first.Add(part);
                continue;
            }

            var counts = part.GetComponent<Collider2D>() != null || part.GetComponent<DamageHero>() != null ||
                         part.GetComponent<PlayMakerFSM>() != null || part.GetComponent<Renderer>() != null &&
                         part.GetComponent<ParticleSystem>() == null;
            (counts ? important : rest).Add(part);
        }

        first.AddRange(important);
        first.AddRange(rest);
        if (first.Count > EnemyFrame.MaxStateParts) {
            var fromFsm = first.Count - important.Count - rest.Count;
            var left = new List<string>();
            for (var i = EnemyFrame.MaxStateParts; i < first.Count && left.Count < 12; i++) {
                if (!rest.Contains(first[i])) {
                    left.Add(first[i].name);
                }
            }

            Log.Info($"{enemy.Root.name}: {first.Count} partes; en la máscara van {EnemyFrame.MaxStateParts} ({fromFsm} que " +
                     $"encienden sus FSM primero){(left.Count > 0 ? "; fuera, con collider o dibujo: " + string.Join(", ", left) : string.Empty)}");
            first.RemoveRange(EnemyFrame.MaxStateParts, first.Count - EnemyFrame.MaxStateParts);
        }

        enemy.MaskParts = first.ToArray();
    }

    private static ulong ReadParts(Enemy enemy) {
        ulong mask = 0;
        var count = enemy.MaskParts.Length;
        for (var i = 0; i < count; i++) {
            var part = enemy.MaskParts[i];
            if (part != null && part.gameObject.activeSelf) {
                mask |= 1UL << i;
            }
        }

        return mask;
    }

    /// <summary>
    /// En la marioneta se cambia solo lo que cambió en el dueño: lo que la marioneta enciende o apaga por su cuenta (sus
    /// efectos de golpe, su cadáver) no se pisa en cada estado.
    /// </summary>
    private static void ApplyParts(Enemy enemy, ulong mask) {
        if (enemy.Dead || enemy.Root == null) {
            return;
        }

        var changed = enemy.HasParts ? mask ^ enemy.KnownParts : ulong.MaxValue;
        enemy.KnownParts = mask;
        enemy.HasParts = true;
        if (changed == 0) {
            return;
        }

        var count = enemy.MaskParts.Length;
        for (var i = 0; i < count; i++) {
            if ((changed & (1UL << i)) == 0) {
                continue;
            }

            var part = enemy.MaskParts[i];
            var on = (mask & (1UL << i)) != 0;
            if (part != null && part.gameObject.activeSelf != on && part.GetComponent<HealthManager>() == null) {
                part.gameObject.SetActive(on);
            }
        }
    }

    /// <summary>Sus sistemas de partículas, en el orden de su jerarquía (el mismo en todos los PC).</summary>
    private static void FindParticles(Enemy enemy) {
        var systems = enemy.Root.GetComponentsInChildren<ParticleSystem>(true);
        var count = Math.Min(systems.Length, EnemyFrame.MaxStateParts);
        enemy.PartParticles = new ParticleSystem[count];
        Array.Copy(systems, enemy.PartParticles, count);
        enemy.ParticleParts = count == 0 ? 0 : count >= 64 ? ulong.MaxValue : (1UL << count) - 1;
    }

    /// <summary>Sus <c>DamageHero</c>, en el orden de su jerarquía (el mismo en todos los PC).</summary>
    private static void FindDamagers(Enemy enemy) {
        // Sin las de las púas que crea: cada una lleva el suyo y su número cambia (5 en un PC y 7 en el otro)
        var damagers = Array.FindAll(enemy.Root.GetComponentsInChildren<DamageHero>(true),
            d => !InLocalObject(d.transform, enemy.Root.transform));
        if (damagers.Length == 0) {
            return;
        }

        var count = Math.Min(damagers.Length, EnemyFrame.MaxDamagers);
        enemy.Damagers = new DamageHero[count];
        Array.Copy(damagers, enemy.Damagers, count);
        enemy.DamageSent = new byte[count];
        for (var i = 0; i < count; i++) {
            enemy.DamageSent[i] = DamageByte(enemy.Damagers[i]);
        }
    }

    /// <summary>El daño (7 bits de abajo) y si el componente está apagado (<see cref="EnemyFrame.DamageOffBit"/>).</summary>
    private static byte DamageByte(DamageHero damager) =>
        damager == null
            ? (byte) 0
            : (byte) (Mathf.Clamp(damager.damageDealt, 0, EnemyFrame.MaxDamageAmount) | (damager.enabled ? 0 : EnemyFrame.DamageOffBit));

    /// <summary>
    /// Dueño: el daño de cada DamageHero ahora (lo cambia su FSM: las calaveras de hueso lo ponen a 0 al esconderse y a 1
    /// al salir). Lo guarda en <c>DamageSent</c>, que viaja en cada estado, y dice si cambió.
    /// </summary>
    private static bool ReadDamage(Enemy enemy) {
        var changed = false;
        for (var i = 0; i < enemy.Damagers.Length; i++) {
            var amount = DamageByte(enemy.Damagers[i]);
            if (amount != enemy.DamageSent[i]) {
                enemy.DamageSent[i] = amount;
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>
    /// En la marioneta, el daño que tiene cada DamageHero en el dueño. Se pone en cada estado, no solo al cambiar: los que
    /// tienen <c>resetOnEnable</c> vuelven a su valor de inicio cada vez que su parte se enciende.
    /// </summary>
    private static void ApplyDamage(Enemy enemy, byte[] damage) {
        if (enemy.Dead || enemy.Damagers == null || damage == null) {
            return;
        }

        if (damage.Length != enemy.Damagers.Length) {
            // Otra jerarquía que la del dueño: no se sabe qué número es de cuál
            if (!enemy.DamageMismatchLogged) {
                enemy.DamageMismatchLogged = true;
                Log.Warn($"Daño de {enemy.Path}: el dueño tiene {damage.Length} DamageHero y aquí hay {enemy.Damagers.Length}; se deja el de aquí");
            }

            return;
        }

        for (var i = 0; i < damage.Length; i++) {
            var damager = enemy.Damagers[i];
            if (damager == null) {
                continue;
            }

            var amount = damage[i] & ~EnemyFrame.DamageOffBit;
            if (damager.damageDealt != amount) {
                damager.damageDealt = amount;
            }

            // Encendido o apagado como en el dueño: si no, la marioneta hiere cuando allí no (o al revés)
            var enabled = (damage[i] & EnemyFrame.DamageOffBit) == 0;
            if (damager.enabled != enabled) {
                damager.enabled = enabled;
            }
        }
    }

    /// <summary>Cuáles de sus partículas emiten ahora (las enciende y apaga su FSM con Play/Stop).</summary>
    private static ulong ReadEmitting(Enemy enemy) {
        if (enemy.ParticleParts == 0) {
            return 0;
        }

        ulong mask = 0;
        for (var i = 0; i < enemy.PartParticles.Length; i++) {
            var system = enemy.PartParticles[i];
            if (system != null && system.isEmitting) {
                mask |= 1UL << i;
            }
        }

        return mask;
    }

    /// <summary>
    /// En la marioneta, las partículas que el dueño encendió o apagó (solo esas: los efectos que la marioneta lanza por
    /// su cuenta, como los de un golpe, no se pisan). Se paran sin borrar las que ya salieron, como hace el juego.
    /// </summary>
    private static void ApplyEmitting(Enemy enemy, ulong mask) {
        if (enemy.Dead || enemy.Root == null || enemy.ParticleParts == 0) {
            return;
        }

        var changed = (enemy.HasEmitting ? mask ^ enemy.KnownEmitting : ulong.MaxValue) & enemy.ParticleParts;
        enemy.KnownEmitting = mask;
        enemy.HasEmitting = true;
        if (changed == 0) {
            return;
        }

        for (var i = 0; i < enemy.PartParticles.Length; i++) {
            var system = enemy.PartParticles[i];
            if ((changed & (1UL << i)) == 0 || system == null) {
                continue;
            }

            if ((mask & (1UL << i)) != 0) {
                if (!system.isEmitting && system.gameObject.activeInHierarchy) {
                    system.Play(false);
                }
            } else if (system.isEmitting) {
                system.Stop(false, ParticleSystemStopBehavior.StopEmitting);
            }
        }
    }

    private ushort ClipIndex(tk2dSpriteAnimation library, tk2dSpriteAnimationClip clip) {
        if (!_clipIndex.TryGetValue(library, out var map)) {
            map = new Dictionary<tk2dSpriteAnimationClip, ushort>();
            if (library.clips != null) {
                for (var i = 0; i < library.clips.Length && i < EnemyFrame.NoClip; i++) {
                    if (library.clips[i] != null && !map.ContainsKey(library.clips[i])) {
                        map[library.clips[i]] = (ushort) i;
                    }
                }
            }

            _clipIndex[library] = map;
        }

        return map.TryGetValue(clip, out var index) ? index : EnemyFrame.NoClip;
    }

    private void SendHealth(float now) {
        var full = now >= _nextHealthResend;
        if (full) {
            _nextHealthResend = now + HealthResendInterval;
        }

        _batch.Clear();
        foreach (var enemy in _enemies.Values) {
            if (enemy.Puppet || enemy.Dead || enemy.Health == null || enemy.Controller != _session.LocalId) {
                continue;
            }

            var hp = enemy.Health.hp;
            if (hp != enemy.LastSentHp || full) {
                enemy.LastSentHp = hp;
                _batch.Add(enemy);
            }
        }

        for (var start = 0; start < _batch.Count; start += EnemyFrame.MaxEntriesPerMessage) {
            var count = Math.Min(EnemyFrame.MaxEntriesPerMessage, _batch.Count - start);
            var writer = _session.Begin(Health);
            EnemyFrame.WriteHealthHeader(writer, _sceneHash, EnemyFrame.HealthKind.Update, count);
            for (var i = start; i < start + count; i++) {
                EnemyFrame.WriteHealth(writer, EnemyFrame.HealthKind.Update,
                    new EnemyFrame.Health { Id = _batch[i].Id, Hp = _batch[i].Health.hp });
            }

            _session.End();
        }
    }

    // =====================================================================================================
    // Recibir
    // =====================================================================================================

    private bool InMyScene(SessionPlayer from, ushort sceneHash) =>
        _scanned && sceneHash == _sceneHash && from != null && from.Scene == _scene;

    private void OnStates(SessionPlayer from, PacketReader reader) {
        if (!EnemyFrame.ReadStates(reader, out var sceneHash, _readStates) || !InMyScene(from, sceneHash)) {
            return;
        }

        var time = Time.unscaledTimeAsDouble;
        foreach (var entry in _readStates) {
            // Solo vale el de quien lo mueve: un estado atrasado del dueño anterior no lo devuelve atrás
            if (!_enemies.TryGetValue(entry.Id, out var enemy) || enemy.Controller != from.Id || !enemy.Puppet) {
                continue;
            }

            if (enemy.HoldRelease && !CaughtUp(enemy, in entry.State)) {
                // Lo que el nuevo dueño hace antes de llegar a donde lo dejó este PC no se dibuja: se empieza en el que llegue
                enemy.Buffer.Clear(startAtNewest: true);
            }

            enemy.Buffer.Add(entry.State, time, holdGapTicks: HoldGapTicks);
            enemy.HasState = true;
            try {
                ApplyParts(enemy, entry.Parts);
                if (entry.HasEmitting) {
                    ApplyEmitting(enemy, entry.Emitting);
                }

                if (entry.HasRig) {
                    ApplyRig(enemy, entry.Rig, entry.State.Tick);
                }

                if (entry.HasProps) {
                    ApplyProps(enemy, entry.Props);
                }

                if (entry.HasLook) {
                    ApplyLook(enemy, entry.Color, entry.Z);
                }

                if (entry.HasDamage) {
                    ApplyDamage(enemy, entry.Damage);
                }

                // La capa de la raíz que puso la FSM del dueño (dormida, escondida, en pelea): con ella la aguja y el
                // contacto chocan aquí igual que allí
                if (entry.HasLayer && enemy.Root.layer != entry.Layer) {
                    enemy.Root.layer = entry.Layer;
                }

                // La guardia la pone la FSM del dueño: con ella, un golpe bloqueado tampoco quita vida aquí
                enemy.Health.IsInvincible = EnemyFrame.GuardInvincible(entry.Guard);
                enemy.Health.InvincibleFromDirection = EnemyFrame.GuardDirection(entry.Guard);
                enemy.Holding = EnemyFrame.GuardHolding(entry.Guard);
                enemy.Busy = EnemyFrame.GuardBusy(entry.Guard);
            } catch (Exception e) {
                Log.Warn($"Partes de {enemy.Path}: {e.Message}");
            }
        }
    }

    private void OnControl(SessionPlayer from, PacketReader reader) {
        if (!EnemyFrame.ReadControl(reader, out var sceneHash, _readControl) || sceneHash != _sceneHash ||
            from == null || from.Scene != _scene || _session.OwnerOf(_scene) != from.Id) {
            return;
        }

        foreach (var entry in _readControl) {
            if (!_session.TryGetPlayer(entry.Controller, out _)) {
                continue;
            }

            if (_enemies.TryGetValue(entry.Id, out var enemy)) {
                ApplyControl(enemy, entry.Controller, entry.Epoch);
            } else {
                // Aún no creado aquí: se aplica al crearse (si ya había uno pendiente, vale el más nuevo)
                var hasPending = _pendingControl.TryGetValue(entry.Id, out var pending);
                if ((hasPending && OwnershipEpoch.Compare(entry.Epoch, pending.Epoch) >= 0) ||
                    (!hasPending && _pendingControl.Count < MaxPending)) {
                    _pendingControl[entry.Id] = (entry.Controller, entry.Epoch);
                }
            }
        }
    }

    /// <summary>
    /// Un reparto que llega del dueño de la sala, con su número de asignación: uno más viejo que el conocido se ignora
    /// (llegó tarde, tras otro cambio).
    /// </summary>
    private void ApplyControl(Enemy enemy, ushort controller, uint epoch) {
        var verdict = enemy.Ownership.Observe(epoch);
        if (verdict == EpochVerdict.Stale) {
            Log.Info($"{enemy.Root.name}: reparto con número {epoch}, pero ya se conocía el {enemy.Ownership.Current}: se ignora");
            return;
        }

        // Número nuevo sin cambio de controlador según este PC: no se sabe cuál fue la asignación anterior
        if (verdict == EpochVerdict.Newer && enemy.Controller == controller) {
            enemy.Ownership.ForgetPrevious();
        }

        SetController(enemy, controller);
    }

    private void SetController(Enemy enemy, ushort controller) {
        if (enemy.Controller == controller) {
            return;
        }

        var previous = enemy.Controller;
        enemy.Controller = controller;
        enemy.PreviousController = previous;
        var me = _session.LocalId;
        if (controller != me) {
            // Una espera de traspaso vieja (le tocó y enseguida pasó a otro): sin borrarla, este PC lo tomaba igual al
            // cumplirse y dos PC movían el mismo enemigo
            enemy.TakeDeadline = -1f;
            // Los golpes guardados que eran para este PC los aplica ya quien lo mueve ahora (antes se perdían); los que
            // iban al dueño anterior los reenvía él
            ForwardPendingHits(enemy, controller);
            if (previous == me) {
                enemy.ReleasedHere = true;
            }
        } else {
            enemy.ReleasedHere = false;
        }

        enemy.HandoverHitLogged = false;
        if (enemy.Dead || enemy.Health == null || enemy.Health.isDead) {
            // Lo mató este PC justo antes de enterarse del reparto: sin traspaso, el nuevo dueño lo tomaba vivo al acabar
            // la espera (si no le valía la muerte). Se le dice que murió. Una muerte de FSM que puede volver no cuenta
            // Tampoco durante el parry final compartido: allí todos los PC mueven al jefe con su propia escena de muerte, y el
            // traspaso «muerto» lo mataba de golpe en el otro PC en mitad de esa escena
            if (previous == me && controller != me && !enemy.Puppet && enemy.Dead && !enemy.SpecialDying &&
                enemy.Health != null && !InSharedFinalScene(enemy)) {
                SendDeadHandover(enemy, controller);
            }

            return;
        }

        // Final compartido sin resolver: cada PC lo mueve con su Hornet. El reparto ya no lo cambia (Assign), pero un
        // dueño de la sala que no está en el final (llegó tarde, o caído) sí puede: volverlo marioneta congelaba aquí la
        // escena y el parry. Al terminar, UpdateSharedFinal lo devuelve a quien toque
        if (InSharedFinal(enemy)) {
            return;
        }

        if (previous == me && controller != me && !enemy.Puppet) {
            // El traspaso lleva el número de la asignación en la que este PC lo movía: la anterior a la que empieza
            SendHandoverTo(enemy, controller, enemy.Ownership.PreviousKnown, enemy.Ownership.Previous);
            MakePuppet(enemy);
            Log.Info($"Suelto {enemy.Root.name} → {controller}");
        } else if (controller == me && enemy.Puppet) {
            // Si el que lo movía sigue en la sala, se espera su traspaso; si no, se sigue desde aquí
            var previousHere = _session.TryGetPlayer(previous, out var player) && player.Scene == _scene && previous != me;
            if (previousHere && HasUsableSavedHandover(enemy)) {
                // El traspaso llegó antes que el reparto: no hace falta esperar
                TakeControl(enemy, null, "traspaso ya recibido");
            } else if (previousHere) {
                enemy.TakeDeadline = Time.unscaledTime + HandoverWait;
            } else if (enemy.Holding) {
                // Se fue con el enemigo agarrándolo (la Mosca de Losa se lo llevó a la jaula): en su PC la sala se
                // descargó; aquí el enemigo vuelve a como estaba al entrar, no a mitad del agarre
                TakeControl(enemy, null, "el que lo movía se fue agarrado");
                ResetAfterHold(enemy);
            } else {
                TakeControl(enemy, null, "el que lo movía se fue");
            }
        } else if (controller != me && !enemy.Puppet) {
            MakePuppet(enemy);
        }
    }

    /// <summary>El enemigo como al entrar en la sala: vida, partes, FSM en su estado inicial y su animación de siempre.</summary>
    private void ResetAfterHold(Enemy enemy) {
        try {
            if (enemy.InitialHp > 0) {
                enemy.Health.hp = enemy.InitialHp;
                enemy.KnownHp = enemy.InitialHp;
            }

            enemy.Health.IsInvincible = false;
            enemy.HasParts = false;
            ApplyParts(enemy, enemy.InitialParts);
            foreach (var fsm in enemy.Root.GetComponentsInChildren<PlayMakerFSM>(true)) {
                var start = fsm.Fsm.StartState;
                if (fsm.enabled && !string.IsNullOrEmpty(start)) {
                    fsm.SetState(start);
                }
            }

            if (enemy.Animator != null && enemy.Animator.DefaultClip != null) {
                enemy.Animator.Play(enemy.Animator.DefaultClip);
            }

            Log.Info($"{enemy.Root.name} vuelve a como estaba al entrar (vida {enemy.Health.hp})");
        } catch (Exception e) {
            Log.Warn($"Reiniciar {enemy.Path} tras el agarre: {e.Message}");
        }
    }

    private void UpdateTakeovers(float now) {
        foreach (var enemy in _enemies.Values) {
            if (enemy.TakeDeadline >= 0f && now >= enemy.TakeDeadline) {
                // Murió mientras se esperaba (el dueño anterior lo mató justo al soltarlo): no se toma un muerto
                if (enemy.Controller != _session.LocalId || enemy.Dead) {
                    enemy.TakeDeadline = -1f;
                    enemy.PendingHits = null;
                    continue;
                }

                TakeControl(enemy, null, "sin traspaso");
            }
        }
    }

    /// <summary>
    /// Cómo se nombra una FSM en el traspaso: objeto y FSM, porque un jefe puede tener dos «Control» (el suyo y el de
    /// una pieza o de su armazón).
    /// </summary>
    private static string HandoverKey(PlayMakerFSM fsm) => fsm.name + "/" + fsm.FsmName;

    /// <summary>El estado de la FSM cuyo nombre, cortado como viaja, es ese.</summary>
    private static string FullStateName(PlayMakerFSM fsm, string clipped) {
        if (fsm.Fsm.GetState(clipped) != null) {
            return clipped;
        }

        foreach (var state in fsm.FsmStates) {
            if (EnemyFrame.Handover.ClipName(state.Name) == clipped) {
                return state.Name;
            }
        }

        return null;
    }

    /// <summary>
    /// Sin número (<paramref name="epochKnown"/> falso) el que lo recibe lo acepta siempre: así va el de un enemigo que
    /// vuelve a la vida aquí y lo sigue moviendo otro PC, que no es un cambio de asignación.
    /// </summary>
    private void SendHandoverTo(Enemy enemy, ushort to, bool epochKnown = false, uint epoch = 0) {
        var handover = new EnemyFrame.Handover {
            SceneHash = _sceneHash, Id = enemy.Id, To = to, EpochKnown = epochKnown, Epoch = epoch
        };
        if (enemy.Body != null) {
            handover.VelocityX = enemy.Body.linearVelocity.x;
            handover.VelocityY = enemy.Body.linearVelocity.y;
            // El de verdad: si ya es marioneta aquí, el que tenía al dejar de moverlo
            handover.BodyType = (byte) (enemy.BodyChanged ? enemy.BodyType : enemy.Body.bodyType);
            handover.GravityScale = enemy.Body.gravityScale;
        }

        // Dónde está de verdad (solo si lo movía este PC: en una marioneta es la posición interpolada) y lo que sus FSM
        // cambiaron del cuerpo y de la capa
        if (!enemy.Puppet && enemy.Transform != null) {
            handover.PositionX = enemy.Transform.position.x;
            handover.PositionY = enemy.Transform.position.y;
            handover.Layer = (byte) enemy.Root.layer;
            if (enemy.Body != null) {
                handover.Constraints = (byte) enemy.Body.constraints;
                handover.Simulated = (byte) (enemy.Body.simulated ? 1 : 0);
            }
        }

        // Qué estaba encendido aquí (IA en C# de la raíz y FSM), por su orden
        var behaviours = RootAi(enemy);
        if (behaviours.Count <= 64) {
            handover.RootCount = (byte) behaviours.Count;
            for (var i = 0; i < behaviours.Count; i++) {
                if (behaviours[i] != null && behaviours[i].enabled) {
                    handover.RootMask |= 1UL << i;
                }
            }
        }

        var allFsms = new List<PlayMakerFSM>(FsmsOf(enemy));
        if (allFsms.Count <= 64) {
            handover.FsmCount = (byte) allFsms.Count;
            for (var i = 0; i < allFsms.Count; i++) {
                if (allFsms[i] != null && allFsms[i].enabled) {
                    handover.FsmMask |= 1UL << i;
                }
            }
        }

        // La principal primero: caben como mucho MaxHandoverFsms y un jefe con armazón tiene muchas
        if (enemy.MainFsm != null && enemy.MainFsm.enabled) {
            handover.States.Add(new KeyValuePair<string, string>(EnemyFrame.Handover.ClipName(HandoverKey(enemy.MainFsm)),
                enemy.MainFsm.ActiveStateName ?? string.Empty));
        }

        foreach (var fsm in FsmsOf(enemy)) {
            if (fsm.enabled && fsm != enemy.MainFsm && handover.States.Count < EnemyFrame.MaxHandoverFsms) {
                handover.States.Add(new KeyValuePair<string, string>(EnemyFrame.Handover.ClipName(HandoverKey(fsm)),
                    fsm.ActiveStateName ?? string.Empty));
            }
        }

        // La vida al soltarlo y los golpes de otros PC que ya cuenta: el nuevo dueño parte de ella (la última que le llegó
        // podía no tener el daño del último momento) y no aplica otra vez esos golpes si también le llegan
        if (!enemy.Puppet && enemy.Health != null) {
            handover.Hp = enemy.Health.hp;
            handover.Hits.Merge(enemy.Hits);
        }

        // Las variables de sus FSM van antes, para que el nuevo dueño las tenga al tomarlo
        SendHandoverVars(enemy);

        // Lo último del estado y la vida antes de soltarlo, para que el nuevo dueño parta de lo mismo
        handover.Write(_session.Begin(Handover));
        _session.End();
    }

    /// <summary>
    /// Traspaso de un enemigo que este PC mató justo antes de enterarse del reparto: solo dice que murió (y con qué vida y
    /// golpes), con el número de la asignación en la que lo movía. Su muerte ya salió antes por el mismo canal; esto es por
    /// si al nuevo dueño no le valió (no sabía que este PC lo movía).
    /// </summary>
    private void SendDeadHandover(Enemy enemy, ushort to) {
        if (_session == null || !_session.CanSend) {
            return;
        }

        var handover = new EnemyFrame.Handover {
            SceneHash = _sceneHash, Id = enemy.Id, To = to, EpochKnown = enemy.Ownership.PreviousKnown,
            Epoch = enemy.Ownership.Previous, Dead = true, Hp = enemy.Health.hp
        };
        handover.Hits.Merge(enemy.Hits);
        handover.Write(_session.Begin(Handover));
        _session.End();
        Log.Info($"Suelto {enemy.Path} → {to}, pero ya murió aquí: se lo digo en el traspaso");
    }

    /// <summary>
    /// Para el traspaso «muerto»: el final compartido de ese enemigo sigue en pantalla, también tras el parry de todos
    /// (el remate, en el que cada PC lo mata con su propia escena) hasta que se cierra. <see cref="InSharedFinal"/> ya no
    /// cuenta el remate (desde ahí el reparto vuelve a valer), pero matarlo de golpe en mitad de esa escena la cortaba.
    /// </summary>
    private bool InSharedFinalScene(Enemy enemy) => _shared is { Failed: false } run && run.Enemy == enemy;

    /// <summary>El dueño anterior lo mató justo al soltarlo (ver <see cref="SendDeadHandover"/>): aquí también muere.</summary>
    private void OnDeadHandover(SessionPlayer from, Enemy enemy) {
        if (_readHandover.To != _session.LocalId) {
            return;
        }

        if (enemy.Dead) {
            enemy.TakeDeadline = -1f;
            enemy.PendingHits = null;
            return;
        }

        if (enemy.Controller != _session.LocalId || InSharedFinalScene(enemy) ||
            !enemy.Ownership.AcceptsHandover(_readHandover.EpochKnown, _readHandover.Epoch)) {
            return;
        }

        Log.Info($"{enemy.Path}: {from.Id} lo mató justo al soltarlo; aquí también muere");
        DieHere(enemy, new EnemyFrame.Health {
            Id = enemy.Id, Hp = _readHandover.Hp, Direction = float.NaN, AttackType = (byte) AttackTypes.Generic
        });
    }

    /// <summary>
    /// Traspasos que llegaron antes de que este PC fuera el dueño (con 3 o más jugadores el traspaso y el reparto vienen de
    /// PC distintos) o «para quien lo tome» (de quien se va de la sala): se usan al tomar el enemigo, si son recientes.
    /// </summary>
    private readonly Dictionary<uint, KeyValuePair<EnemyFrame.Handover, float>> _savedHandovers = new();

    private const float SavedHandoverSeconds = 6f;

    /// <summary>Destinatario de un traspaso sin dueño decidido: quien se va de la sala lo deja para el que lo tome.</summary>
    private const ushort AnyTaker = 0;

    private bool _leavingSent;

    /// <summary>
    /// Este PC deja la sala (empieza la transición, con la sala aún cargada): los enemigos que mueve se quedan sin dueño y
    /// el que los tome después no tenía traspaso, así que seguían desde el estado en que se apagaron aquí (a veces de antes
    /// de despertar). Se manda el traspaso de cada uno para quien lo tome.
    /// </summary>
    private void SendLeavingHandovers() {
        if (_session == null || !_session.CanSend) {
            return;
        }

        var sent = 0;
        foreach (var enemy in _enemies.Values) {
            if (enemy.Root == null || enemy.Puppet || enemy.Dead || enemy.Controller != _session.LocalId) {
                continue;
            }

            try {
                SendHandoverTo(enemy, AnyTaker);
                sent++;
            } catch (Exception e) {
                Log.Warn($"Traspaso al salir de {enemy.Path}: {e.Message}");
            }
        }

        if (sent > 0) {
            Log.Info($"Salgo de {_scene}: traspaso de {sent} enemigos para quien los tome");
        }
    }

    /// <summary>Un traspaso guardado y reciente para este enemigo, o nulo (se gasta al usarlo).</summary>
    private EnemyFrame.Handover TakeSavedHandover(Enemy enemy) {
        if (!_savedHandovers.TryGetValue(enemy.Id, out var saved)) {
            return null;
        }

        _savedHandovers.Remove(enemy.Id);
        return Time.unscaledTime - saved.Value <= SavedHandoverSeconds ? saved.Key : null;
    }

    /// <summary>Hay un traspaso guardado, reciente y de la asignación inmediatamente anterior a la de este PC (no se gasta).</summary>
    private bool HasUsableSavedHandover(Enemy enemy) {
        return _savedHandovers.TryGetValue(enemy.Id, out var saved) &&
               Time.unscaledTime - saved.Value <= SavedHandoverSeconds &&
               saved.Key.To == _session.LocalId &&
               enemy.Ownership.AcceptsHandover(saved.Key.EpochKnown, saved.Key.Epoch);
    }

    private void OnHandover(SessionPlayer from, PacketReader reader) {
        if (!_readHandover.Read(reader) || (_readHandover.To != _session.LocalId && _readHandover.To != AnyTaker)) {
            return;
        }

        // El de quien se va puede llegar con su sala ya cambiada: basta con que sea de esta sala
        var sameRoom = _readHandover.To == AnyTaker
            ? _scanned && from != null && _readHandover.SceneHash == _sceneHash
            : InMyScene(from, _readHandover.SceneHash);
        if (!sameRoom) {
            return;
        }

        if (!_enemies.TryGetValue(_readHandover.Id, out var enemy)) {
            return;
        }

        // Un traspaso de un muerto no se guarda ni se toma: solo puede matarlo aquí también
        if (_readHandover.Dead) {
            OnDeadHandover(from, enemy);
            return;
        }

        // Muerto aquí no se toma (moverlo un muerto lo dejaba vivo): se guarda como los demás, por si vuelve a la vida
        if (_readHandover.To == AnyTaker || enemy.Controller != _session.LocalId || !enemy.Puppet || enemy.Dead) {
            // Aún no es de este PC (o es para quien lo tome): se guarda para cuando lo sea
            if (_savedHandovers.Count < 512) {
                _savedHandovers[enemy.Id] = new KeyValuePair<EnemyFrame.Handover, float>(_readHandover.Clone(), Time.unscaledTime);
            }

            return;
        }

        // El mismo remitente puede aparecer dos veces como anterior (A→B→A→D rápido): solo vale el traspaso de la
        // asignación inmediatamente anterior a la de este PC; si no, se sigue sin traspaso al acabar la espera
        if (!enemy.Ownership.AcceptsHandover(_readHandover.EpochKnown, _readHandover.Epoch)) {
            _staleHandovers++;
            Log.Info($"{enemy.Root.name}: traspaso de {from.Id} de la asignación {_readHandover.Epoch}, pero la anterior " +
                     $"era la {enemy.Ownership.Previous}: se descarta");
            return;
        }

        TakeControl(enemy, _readHandover, $"traspaso de {from.Id}");
    }

    private void OnHealth(SessionPlayer from, PacketReader reader) {
        if (!EnemyFrame.ReadHealth(reader, out var sceneHash, out var kind, _readHealth) || from == null) {
            return;
        }

        if (sceneHash != _sceneHash || from.Scene != _scene) {
            if (kind == EnemyFrame.HealthKind.AlreadyDead) {
                Log.Info($"«Ya muertos» de {from.Id} para otra sala ({from.Scene}; aquí {_scene}): se ignora");
            }

            return;
        }

        if (!_scanned) {
            // Llegó antes de buscar los enemigos de la sala: los muertos se esconden al encontrarlos
            foreach (var health in _readHealth) {
                NotePending(kind, health.Id);
            }

            return;
        }

        foreach (var health in _readHealth) {
            if (!_enemies.TryGetValue(health.Id, out var enemy)) {
                NotePending(kind, health.Id);
                continue;
            }

            switch (kind) {
                case EnemyFrame.HealthKind.Update:
                    if (enemy.Controller == from.Id && enemy.Puppet && enemy.Health != null && !enemy.Dead) {
                        enemy.KnownHp = health.Hp;
                        enemy.Health.hp = Math.Max(1, health.Hp);
                    }

                    break;
                case EnemyFrame.HealthKind.Died:
                    if (enemy.Controller == from.Id) {
                        DieHere(enemy, health);
                    } else if (from.Id == enemy.PreviousController && !enemy.Dead &&
                               enemy.Ownership.AcceptsHandover(health.EpochKnown, health.Epoch)) {
                        // Lo mató el que lo movía antes, justo antes de enterarse del reparto: la muerte vale (sin esto
                        // el nuevo dueño lo tomaba vivo al acabar la espera y seguía vivo para todos menos para él)
                        Log.Info($"{enemy.Path}: lo mató {from.Id} (lo movía antes de {enemy.Controller}); muere aquí también");
                        DieHere(enemy, health);
                    }

                    break;
                case EnemyFrame.HealthKind.AlreadyDead:
                    if (!enemy.Dead && enemy.Puppet) {
                        HideDead(enemy);
                    }

                    break;
                case EnemyFrame.HealthKind.Revived:
                    ReviveHere(from, enemy, health.Hp);
                    break;
            }
        }
    }

    /// <summary>Vida o muerte de un enemigo que aún no está registrado aquí: los muertos se esconden al encontrarlos.</summary>
    private void NotePending(EnemyFrame.HealthKind kind, uint id) {
        if (kind == EnemyFrame.HealthKind.Revived) {
            _pendingDead.Remove(id);
        } else if (kind != EnemyFrame.HealthKind.Update && _pendingDead.Count < MaxPending) {
            _pendingDead.Add(id);
        }
    }

    /// <summary>Murió en el PC que lo mueve: aquí corre su propia muerte (cadáver, botín de este jugador, diario).</summary>
    private void DieHere(Enemy enemy, in EnemyFrame.Health health) {
        enemy.Dead = true;
        // Si se esperaba su traspaso, ya no: un muerto no se toma, y sus golpes guardados ya no hacen nada
        enemy.TakeDeadline = -1f;
        enemy.PendingHits = null;
        _deathsReceived++;
        if (enemy.Health == null || enemy.Health.isDead || enemy.Root == null) {
            return;
        }

        // El cadáver sale de donde estaba el enemigo en el otro PC (el último estado, sin el retraso de dibujo)
        if (enemy.Buffer.TryGetNewest(out var newest)) {
            enemy.Transform.position = new Vector3(newest.X, newest.Y, enemy.Transform.position.z);
        }

        if (!enemy.Root.activeSelf) {
            enemy.Root.SetActive(true);
        }

        float? direction = float.IsNaN(health.Direction) ? null : health.Direction;
        var attack = Enum.IsDefined(typeof(AttackTypes), (int) health.AttackType)
            ? (AttackTypes) health.AttackType
            : AttackTypes.Generic;
        // Las piezas apagadas (como la plantilla del cadáver de un jefe) recuperan sus FSM antes de morir: lo que el juego
        // copie de ellas al morir (Instantiate copia también la FSM apagada) tiene que funcionar como en el dueño
        foreach (var paused in enemy.Paused) {
            var fsm = paused.Key;
            if (fsm != null && !fsm.gameObject.activeInHierarchy) {
                fsm.Fsm.RestartOnEnable = paused.Value;
                fsm.enabled = true;
            }
        }

        WakeRigForDeath(enemy);
        KeepReleasablePieces(enemy);
        _allowDie = true;
        try {
            // Con la muerte especial de un jefe, el dueño ya pasó su secuencia: aquí es la muerte de verdad
            enemy.Health.Die(direction, attack, NailElements.None, null, ignoreEvasion: true, overrideSpecialDeath: true);
        } finally {
            _allowDie = false;
        }

        RigZeroHp(enemy);
        Log.Info($"Murió {enemy.Root.name} (lo movía {enemy.Controller})");
    }

    private static void HideDead(Enemy enemy) {
        enemy.Dead = true;
        if (enemy.Health != null) {
            enemy.Health.isDead = true;
        }

        if (enemy.Root != null && enemy.Root.activeSelf) {
            enemy.Root.SetActive(false);
        }
    }

    private void OnPlayerSceneChanged(SessionPlayer player) {
        if (player.IsLocal || player.Scene != _scene || !_scanned) {
            return;
        }

        // Alguien entró: estado y vida al momento, y el dueño de la sala le cuenta quién mueve qué y qué murió ya
        _forceSend = true;
        ScheduleLocalLayouts();
        ResendDirectorStates();
        _nextHealthResend = 0f;
        _joinCatchUpAt = Time.unscaledTime + JoinCatchUpDelay;
        if (_session.IsLocalSceneOwner) {
            _nextControlResend = 0f;
            _nextAssign = 0f;
            SendAlreadyDead();
            var now = Time.unscaledTime;
            _alreadyDeadResends.Add(now + 3f);
            _alreadyDeadResends.Add(now + 6f);
        }
    }

    private void ResendAlreadyDead() {
        if (_alreadyDeadResends.Count == 0) {
            return;
        }

        var now = Time.unscaledTime;
        var due = false;
        for (var i = _alreadyDeadResends.Count - 1; i >= 0; i--) {
            if (now >= _alreadyDeadResends[i]) {
                _alreadyDeadResends.RemoveAt(i);
                due = true;
            }
        }

        if (due && _scanned && _session != null && _session.IsLocalSceneOwner) {
            SendAlreadyDead();
        }
    }

    private void OnPlayerLeft(SessionPlayer player) {
        // El dueño de la sala lo reparte en la siguiente vuelta (su jugador ya no está en la sala)
        _nextAssign = 0f;
    }

    private void SendAlreadyDead() {
        _batch.Clear();
        foreach (var enemy in _enemies.Values) {
            if (enemy.Dead) {
                _batch.Add(enemy);
            }
        }

        for (var start = 0; start < _batch.Count; start += EnemyFrame.MaxEntriesPerMessage) {
            var count = Math.Min(EnemyFrame.MaxEntriesPerMessage, _batch.Count - start);
            var writer = _session.Begin(Health);
            EnemyFrame.WriteHealthHeader(writer, _sceneHash, EnemyFrame.HealthKind.AlreadyDead, count);
            for (var i = start; i < start + count; i++) {
                EnemyFrame.WriteHealth(writer, EnemyFrame.HealthKind.AlreadyDead, new EnemyFrame.Health { Id = _batch[i].Id });
            }

            _session.End();
        }

        if (_batch.Count > 0) {
            Log.Info($"Alguien entró en {_scene}: se le dice que {_batch.Count} enemigos ya murieron");
        }
    }

    // =====================================================================================================
    // Reparto (solo el dueño de la sala)
    // =====================================================================================================

    private readonly List<KeyValuePair<ushort, Vector2>> _candidates = new();
    private readonly List<(uint Id, ushort Controller, uint Epoch)> _changes = new();
    private int _staleHandovers;

    private void Assign(float now) {
        _candidates.Clear();
        foreach (var player in _session.Players) {
            if (player.Scene != _scene || !Eligible(player.Id)) {
                continue;
            }

            if (player.IsLocal) {
                var hero = HeroController.instance;
                if (hero != null) {
                    _candidates.Add(new KeyValuePair<ushort, Vector2>(player.Id, hero.transform.position));
                }
            } else if (_players.TryGetAvatarPosition(player.Id, out var position)) {
                _candidates.Add(new KeyValuePair<ushort, Vector2>(player.Id, position));
            }
        }

        // Nadie en pie en la sala (caídos o con la pausa): no se reparte, pero lo que movía alguien que ya no está en la sala
        // lo toma el dueño de la sala. Antes no se hacía nada: un enemigo del que se fue seguía apuntado a él, y al volver
        // ese PC lo creía del dueño de la sala; cada uno lo veía como marioneta del otro y nadie lo movía ni podía matarlo
        // (arena de Ant_05b con el invitado caído y el anfitrión saliendo y entrando, reporte del 14/12)
        var nobodyUp = _candidates.Count == 0;
        var resendAll = now >= _nextControlResend;
        if (resendAll) {
            _nextControlResend = now + ControlResendInterval;
        }

        _changes.Clear();
        foreach (var enemy in _enemies.Values) {
            if (enemy.Root == null) {
                continue;
            }

            ushort target;
            if (InSharedFinal(enemy)) {
                // Durante el final compartido no cambia de dueño: cada PC sigue la escena con su Hornet y un traspaso a
                // medias deja el parry de alguien sin jefe que lo reciba
                target = enemy.Controller;
            } else if (nobodyUp) {
                target = InRoom(enemy.Controller) ? enemy.Controller : _session.LocalId;
            } else {
                // Escondido aquí porque su dueño no lo tiene en su sala: también se reparte, para que lo mueva quien sí
                target = enemy.Alive && (enemy.Root.activeInHierarchy || AbsentFor(enemy, enemy.Controller, now))
                    ? Pick(enemy, now)
                    : enemy.Controller;
            }

            enemy.Planned = target != 0 ? target : _session.LocalId;
        }

        foreach (var enemy in _enemies.Values) {
            if (enemy.Root == null) {
                continue;
            }

            // Los que maneja otro enemigo van con él (también muertos: vuelven a la vida en su PC)
            var target = FollowTarget(enemy);
            if (target == 0) {
                target = enemy.Planned;
            }

            if (target != enemy.Controller) {
                // Cambio de controlador: estrena un número de asignación (sigue la cuenta del más alto que conoce)
                _changes.Add((enemy.Id, target, enemy.Ownership.Advance()));
            } else if (resendAll && enemy.Ownership.Known) {
                _changes.Add((enemy.Id, enemy.Controller, enemy.Ownership.Current));
            } else if (resendAll && enemy.Controller != _session.LocalId) {
                // Sin número y movido por otro: quien entra en la sala lo cree del dueño de la sala (lo que supone al
                // encontrarlo), así que se le da un número para repetirlo. Sin número y del dueño no hace falta
                _changes.Add((enemy.Id, enemy.Controller, enemy.Ownership.Advance()));
            }
        }

        for (var start = 0; start < _changes.Count; start += EnemyFrame.MaxEntriesPerMessage) {
            var count = Math.Min(EnemyFrame.MaxEntriesPerMessage, _changes.Count - start);
            var writer = _session.Begin(Control);
            EnemyFrame.WriteControlHeader(writer, _sceneHash, count);
            for (var i = start; i < start + count; i++) {
                EnemyFrame.WriteControl(writer, _changes[i].Id, _changes[i].Controller, _changes[i].Epoch);
            }

            _session.End();
        }

        // Y aquí mismo (el mensaje no vuelve a quien lo manda)
        foreach (var change in _changes) {
            if (_enemies.TryGetValue(change.Id, out var enemy)) {
                if (enemy.Controller != change.Controller) {
                    Log.Info($"Reparto: {enemy.Root.name} {enemy.Controller} → {change.Controller} (asignación {change.Epoch})");
                }

                SetController(enemy, change.Controller);
            }
        }
    }

    /// <summary>
    /// Si camina por el suelo (cuerpo con gravedad): los que vuelan llegan igual arriba que a un lado. En la marioneta el
    /// mod pone el cuerpo en Kinematic: cuenta el tipo que tenía antes (la gravedad no se toca).
    /// </summary>
    private static bool Walks(Enemy enemy) =>
        enemy.Body != null && (enemy.BodyChanged ? enemy.BodyType : enemy.Body.bodyType) == RigidbodyType2D.Dynamic &&
        enemy.Body.gravityScale > 0.01f;

    /// <summary>Si ese jugador está en esta sala.</summary>
    private bool InRoom(ushort id) => id != 0 && _session.TryGetPlayer(id, out var player) && player.Scene == _scene;

    private bool Eligible(ushort id) {
        var vitals = _vitals?.Get(id);
        return vitals == null || (!vitals.Dead && !vitals.Paused);
    }

    /// <summary>El más cercano (quien le pegó hace poco cuenta como más cerca), con margen para no cambiar a cada paso.</summary>
    private ushort Pick(Enemy enemy, float now) {
        // Lo reclamó un PC para una escena suya: con él, sin esperas
        var claimed = ClaimedController(enemy, now);
        if (claimed != 0) {
            enemy.Candidate = 0;
            return claimed;
        }

        var at = (Vector2) enemy.Transform.position;
        ushort best = 0;
        var bestDistance = float.MaxValue;
        var currentDistance = float.MaxValue;
        var walks = Walks(enemy);
        var someoneHasIt = SomeoneHasIt(enemy, now);
        foreach (var candidate in _candidates) {
            if (someoneHasIt && AbsentFor(enemy, candidate.Key, now)) {
                // En su sala no está (otro estado de la sala, como la isla hundida de quien ya ganó): que lo mueva quien lo tiene
                continue;
            }

            var offset = candidate.Value - at;
            if (walks) {
                offset.y *= GroundHeightWeight;
            }

            var distance = offset.magnitude;
            if (candidate.Key == enemy.LastHitter && now - enemy.LastHitAt < ThreatSeconds) {
                distance -= ThreatBonus;
            }

            if (candidate.Key == enemy.Controller) {
                currentDistance = distance;
            }

            if (distance < bestDistance) {
                bestDistance = distance;
                best = candidate.Key;
            }
        }

        // El dueño actual ya no está (se fue, cayó o está en pausa): cambia ya
        if (currentDistance == float.MaxValue) {
            enemy.Candidate = 0;
            return best;
        }

        // Tiene agarrada a la Hornet de su dueño: sigue con él hasta soltarla
        if (enemy.Holding) {
            enemy.Candidate = 0;
            return enemy.Controller;
        }

        var turn = BossTurn(enemy, at, now);
        if (turn != 0) {
            enemy.Candidate = 0;
            return turn;
        }

        if (best == enemy.Controller || currentDistance - bestDistance < SwitchMargin) {
            enemy.Candidate = 0;
            return enemy.Controller;
        }

        if (enemy.Candidate != best) {
            enemy.Candidate = best;
            enemy.CandidateSince = now;
        }

        // Un jefe tarda más en cambiar, y solo en calma (o si lleva demasiado sin parar)
        var waited = now - enemy.CandidateSince;
        if (enemy.CalmStates == null) {
            return waited >= SwitchSeconds ? best : enemy.Controller;
        }

        return waited >= BossSwitchSeconds && (!enemy.Busy || waited >= BossMaxWait) ? best : enemy.Controller;
    }

    // =====================================================================================================
    // Diagnóstico
    // =====================================================================================================

    private static string Describe(ushort player) => $"jugador {player}";

    public string Describe() {
        var text = new StringBuilder();
        var mine = 0;
        var puppets = 0;
        foreach (var enemy in _enemies.Values) {
            if (enemy.Puppet) {
                puppets++;
            } else if (enemy.Controller == _session?.LocalId) {
                mine++;
            }
        }

        text.Append($"enemigos de {_scene}: {_enemies.Count}, muevo {mine}, marionetas {puppets}; golpes enviados {_hitsSent}, " +
                    $"aplicados {_hitsApplied}, dobles descartados {_duplicateHits}, efectos avisados {_hitEffectsSent}, vistos {_hitEffectsShown}, agarres soltados {_grabsReleased}, golpes pasados al director {_directorEventsForwarded}, avisos a púas enviados {_partEventsSent}, repetidos {_partEventsApplied}, púas rotas avisadas {_localBreaksSent}, rotas aquí {_localBreaksApplied}, creados por directores seguidos {_directorSpawnsShown}, sobrantes {_directorSpawnsHidden}, muertes recibidas {_deathsReceived}, tomas {_takeovers}, jefes empezados por zona {_rangeStarts}, despertados por un compañero {_partnerWakes}, FSM de marionetas reapagadas {_puppetFsmsStopped}, carpetas encendidas como en el dueño {_ancestorsActivated}, escondidos como en el dueño {_hiddenByOwner}, traspasos viejos descartados {_staleHandovers}, elecciones de la sala avisadas {_choicesSent}, tomadas {_choicesApplied}; sonidos enviados {_soundsSent}, " +
                    $"oídos {_soundsPlayed}; creados enviados {_spawnsSent}, copiados {_spawnsMade}, piezas propias mandadas a quien entró {_layoutsSent}; invocaciones enviadas {_summonsSent}, adoptadas {_summonsMade}; entradas tarde {_lateJoins}; vuelven a la vida aquí {_revivesSent}, en otro PC {_revivesReceived}; hilo negro copiado {_threadsApplied}; explosiones avisadas {_launchedEnds}, forzadas {_launchedForced}; daño sin golpe enviado {_extraSent}, paradas {_parriesSent}; arenas empezadas {_battlesStarted}, seguidas {_battlesJoined}; eventos de sala enviados {_roomEventsSent}, repetidos {_roomEventsApplied}; de marionetas al dueño {_eventsToOwner}, recibidos {_eventsFromPuppets}; reclamos enviados {_claimsSent}, recibidos {_claimsReceived}; marcas de jefe enviadas {_flagsSent}, puestas {_flagsApplied}");
        foreach (var enemy in _enemies.Values) {
            if (enemy.Root == null) {
                continue;
            }

            text.Append($" [{enemy.Root.name} {enemy.Id:x8} mueve={enemy.Controller}{(enemy.Puppet ? " marioneta" : string.Empty)}" +
                        $" hp={(enemy.Health != null ? enemy.Health.hp : 0)}{(enemy.Dead ? " muerto" : string.Empty)}" +
                        $"{(enemy.Root.activeSelf ? string.Empty : " inactivo")}]");
        }

        return text.ToString();
    }
}
