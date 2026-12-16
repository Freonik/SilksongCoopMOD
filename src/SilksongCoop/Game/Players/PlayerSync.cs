using System.Collections.Generic;
using System.Diagnostics;
using SilksongCoop.Game.Players.Visuals;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Players;

/// <summary>
/// Sincroniza a los jugadores: envía el estado de Hornet local a 60 Hz (menos si está quieta) y dibuja a los remotos que
/// están en la misma sala, interpolados con <see cref="SnapshotBuffer"/>. Sin memoria nueva por frame.
/// </summary>
internal sealed partial class PlayerSync {
    /// <summary>Si el jugador está quieto, se repite su estado cada tantos ticks (para que se sepa que sigue ahí).</summary>
    private const int IdleResendTicks = 6;

    /// <summary>
    /// Al dejar de cambiar el estado se sigue mandando tantos ticks más, aunque sea igual: el receptor extrapola unos ticks
    /// pasado el último estado y, sin esto, al frenar en seco la marioneta se pasaría y volvería.
    /// </summary>
    private const int SettleTicks = 3;

    /// <summary>Cuadros medidos de una marioneta nueva y lo que ya cuenta como lento (va al registro).</summary>
    private const int MeasuredFrames = 30;

    private const double SlowAvatarMs = 10.0;
    private static readonly double MsPerTick = 1000.0 / Stopwatch.Frequency;

    private sealed class Remote {
        public SessionPlayer Player;
        public readonly SnapshotBuffer Buffer = new();
        public RemoteAvatar Avatar;

        /// <summary>Cuadros que quedan por medir de la marioneta recién creada, y lo peor de cada parte en ellos.</summary>
        public int MeasureFrames;

        public double MeasureMs;
        public double MeasureMirrorMs;
        public double MeasureSoundsMs;
        public double MeasureCreateMs;
        public double MeasureFontMs;

        /// <summary>X a la que se la dibuja sentada en el banco compartido (null si no comparte banco con esta Hornet).</summary>
        public float? BenchX;

        public float BenchVelocity;

        /// <summary>Nombres de rutas y prefabs que anunció (para copiar lo que esta Hornet no tiene).</summary>
        public readonly Dictionary<uint, string> Names = new();

        public VisualMirror Mirror;

        public Sounds.RemoteSounds Sounds;
    }

    /// <summary>Nombres guardados por jugador remoto, como mucho (se ignoran los demás).</summary>
    private const int MaxNamesPerPlayer = 8192;

    private readonly Dictionary<ushort, Remote> _remotes = new();
    private readonly MessageHandler _onState;
    private readonly MessageHandler _onVisuals;
    private readonly MessageHandler _onVisualNames;
    private readonly MessageHandler _onSounds;
    private GameSession _session;

    // Jugador local
    private HeroController _hero;
    private tk2dSprite _heroSprite;
    private MeshRenderer _heroRenderer;

    /// <summary>Los sprites con que el juego dibuja a Hornet al usar herramientas (con el principal apagado).</summary>
    private readonly List<MeshRenderer> _toolBodies = new();

    private uint _tick;
    private PlayerSnapshot _lastSent;
    private uint _lastSentTick;
    private bool _hasLastSent;
    private int _settleLeft;

    private string _localScene = string.Empty;
    private ushort _localSceneHash;

    private PlayerSnapshot _incoming;
    private readonly List<(Remote Remote, PlayerSnapshot State)> _sampled = new();

    /// <summary>Lo que reacciona al paso de las marionetas en este PC, sin red: pasto y oscuridad.</summary>
    private readonly PartnerGrass _grass = new();
    private readonly PartnerPlatforms _platforms = new();

    private readonly PartnerDarkness _darkness = new();
    private readonly List<Vector3> _darknessPartners = new();
    private Font _font;

    public PlayerSync() {
        RoomIndex.Track<tk2dSprite>();
        _onState = OnState;
        _onVisuals = OnVisuals;
        _onVisualNames = OnVisualNames;
        _onSounds = OnSounds;
    }

    /// <summary>Espejo de lo que dibuja Hornet local (lado del que envía).</summary>
    public LocalVisuals Visuals { get; } = new();

    /// <summary>Lo que suena de Hornet local.</summary>
    public Sounds.LocalSounds Sounds { get; } = new();

    /// <summary>Número de jugadores remotos dibujados en la sala.</summary>
    public int VisibleCount { get; private set; }

    /// <summary>Estados enviados y recibidos (diagnóstico).</summary>
    public int Sent { get; private set; }

    public int Received { get; private set; }

    public void Attach(GameSession session) {
        _session = session;
        session.On(MessageType.PlayerState, _onState);
        LocalVisuals.RegisterRoutes();
        session.On(LocalVisuals.VisualsMessage, _onVisuals);
        session.On(LocalVisuals.NamesMessage, _onVisualNames);
        global::SilksongCoop.Game.Players.Sounds.LocalSounds.RegisterRoutes();
        session.On(global::SilksongCoop.Game.Players.Sounds.LocalSounds.SoundsMessage, _onSounds);
        Visuals.Reset();
        session.PlayerJoined += OnPlayerJoined;
        session.PlayerLeft += OnPlayerLeft;
        session.PlayerSceneChanged += OnPlayerSceneChanged;
        foreach (var player in session.Players) {
            if (!player.IsLocal) {
                OnPlayerJoined(player);
            }
        }
    }

    public void Detach() {
        if (_session != null) {
            _session.On(MessageType.PlayerState, null);
            _session.On(LocalVisuals.VisualsMessage, null);
            _session.On(LocalVisuals.NamesMessage, null);
            _session.On(global::SilksongCoop.Game.Players.Sounds.LocalSounds.SoundsMessage, null);
            _session.PlayerJoined -= OnPlayerJoined;
            _session.PlayerLeft -= OnPlayerLeft;
            _session.PlayerSceneChanged -= OnPlayerSceneChanged;
            _session = null;
        }

        foreach (var remote in _remotes.Values) {
            // Antes de destruir la marioneta: lo que pisaba se levanta (si no, una tilt_plat quedaba hundida y la TiltPlat
            // con heroTrans apuntando a una raíz destruida) y el pasto que tocaba vuelve a su sitio
            _grass.Forget(remote.Player.Id);
            _platforms.Forget(remote.Player.Id, AvatarTransform(remote.Player.Id));
            DestroyAvatar(remote);
            remote.Sounds?.Destroy();
        }

        _remotes.Clear();
        // Sin esto, al volver a hospedar o unirse en la misma sala SetLocalScene no hacía nada (misma sala) y ni el pasto
        // ni las plataformas se volvían a buscar, ni se reiniciaba lo de Hornet local
        _grass.SetScene(string.Empty);
        _platforms.SetScene(string.Empty);
        _localScene = string.Empty;
        _localSceneHash = 0;
        // Las posiciones de los compañeros de este frame (Needolin a dúo, puertas de canción, ascensor de las minas) solo se
        // vaciaban en UpdateAvatars, que sin partida ya no corre: un Needolin que sonaba al cortarse seguía oyéndose en esas
        // coordenadas en cualquier sala hasta la siguiente partida
        PartnerNeedolin.BeginFrame();
        SilksongCoop.Game.World.MinesLiftSync.BeginFrame();
        _hasLastSent = false;
        HeroOwnership.SetHero(null);
        _grass.Destroy();
        _darkness.Destroy();
    }

    /// <summary>Posición de la marioneta de un jugador remoto dibujada en la sala.</summary>
    public bool TryGetAvatarPosition(ushort id, out Vector3 position) {
        if (_remotes.TryGetValue(id, out var remote) && remote.Avatar != null) {
            position = remote.Avatar.Position;
            return true;
        }

        position = default;
        return false;
    }

    /// <summary>El sprite principal de la marioneta de un jugador remoto (para el color de la capa).</summary>
    public tk2dSprite AvatarSprite(ushort id) =>
        _remotes.TryGetValue(id, out var remote) && remote.Avatar != null ? remote.Avatar.MainSprite : null;

    /// <summary>El cuerpo de la marioneta de un jugador remoto (para quien pregunte quién golpeó).</summary>
    public GameObject AvatarBody(ushort id) =>
        _remotes.TryGetValue(id, out var remote) && remote.Avatar?.Body != null ? remote.Avatar.Body.gameObject : null;

    /// <summary>La raíz de la marioneta de un jugador remoto, con todo lo que cuelga de ella (para las skins).</summary>
    public GameObject AvatarRoot(ushort id) =>
        _remotes.TryGetValue(id, out var remote) && remote.Avatar?.Root != null ? remote.Avatar.Root : null;

    /// <summary>La sala local cambió (vacía si no se está jugando).</summary>
    public void SetLocalScene(string scene) {
        if (scene == _localScene) {
            return;
        }

        _localScene = scene;
        _localSceneHash = PlayerSnapshot.HashScene(scene);
        _grass.SetScene(scene);
        _platforms.SetScene(scene);
        _hasLastSent = false;
        HeroOwnership.Clear();
        Sounds.Reset();
        // Los nombres viajan solo a la misma sala: los que se anunciaron estando separados nunca llegaron a quien esté en
        // la sala nueva (y antes solo se repetían cuando era el otro quien entraba en la de esta Hornet)
        Visuals.ResetAnnouncements();
        Visuals.ForgetDestroyed();
        foreach (var remote in _remotes.Values) {
            remote.Buffer.Clear();
            DestroyAvatar(remote);
        }
    }

    // =====================================================================================================
    // Jugador local → red
    // =====================================================================================================

    /// <summary>Envía el estado de Hornet local si toca. Llamar en LateUpdate, antes de actualizar la red.</summary>
    public void SendLocalState(double time) {
        var tickNow = (uint) (time * NetConstants.TickRate);
        if (tickNow == _tick) {
            return;
        }

        _tick = tickNow;
        if (_session == null || !_session.CanSend || _localScene.Length == 0 || !RefreshHero()) {
            return;
        }

        var position = _hero.transform.position;
        var visible = _heroRenderer == null || _heroRenderer.enabled && !_heroRenderer.forceRenderingOff;
        var drawn = visible ? _heroSprite : StandInSprite(position);
        var state = new PlayerSnapshot {
            Tick = _tick,
            SceneHash = _localSceneHash,
            X = position.x,
            Y = position.y,
            FacingRight = _hero.transform.localScale.x < 0f,
            Visible = drawn != null,
            BodyShown = drawn == null && ToolBodyShown(),
            Invulnerable = _hero.cState.invulnerable,
            AtBench = World.BenchSeat.LocalSitting(),
            Performing = HeroPerformanceRegion.IsPerforming,
            Collection = VisualAssets.HashOf((drawn ?? _heroSprite).Collection),
            SpriteId = (ushort) (drawn ?? _heroSprite).spriteId
        };

        var changed = !_hasLastSent || !state.SameLook(_lastSent);
        if (changed) {
            _settleLeft = SettleTicks;
        }

        if (changed || _settleLeft > 0 || _tick - _lastSentTick >= IdleResendTicks) {
            if (!changed && _settleLeft > 0) {
                _settleLeft--;
            }

            var writer = _session.Begin(MessageType.PlayerState);
            state.Write(writer);
            _session.End();
            _lastSent = state;
            _lastSentTick = _tick;
            _hasLastSent = true;
            Sent++;
        }

        var step = FrameCost.Now;
        Visuals.Send(_session, _hero, _tick, _localSceneHash);
        step = FrameCost.Step("Local.Visuals", step);
        Sounds.Collect(_session, _hero.transform, _tick, _localSceneHash);
        FrameCost.Probe("Local.Sounds", step);
    }

    /// <summary>Cada frame con partida: qué es de Hornet (lo que crea) y los parches pendientes.</summary>
    public void UpdateOwnership() {
        // Los tipos de Hornet se revisan en cuanto existe, aún cargando: así sus parches entran con la pantalla a negro
        if (_session != null && HeroController.instance != null) {
            HeroOwnership.Prepare(HeroController.instance.gameObject);
        }

        var hero = _session != null && _localScene.Length > 0 ? HeroController.instance : null;
        HeroOwnership.SetHero(hero != null ? hero.transform : null);
        HeroOwnership.Tick();
        if (_session != null) {
            // Recorrer lo cargado (prefabs, colecciones…) para el espejo, solo con la pantalla a negro
            VisualAssets.Tick();
        }
    }

    private bool RefreshHero() {
        var hero = HeroController.instance;
        if (hero == null) {
            _hero = null;
            return false;
        }

        if (hero != _hero) {
            _hero = hero;
            _heroSprite = hero.GetComponent<tk2dSprite>();
            _heroRenderer = hero.GetComponent<MeshRenderer>();
            _toolBodies.Clear();
            foreach (var path in ToolBodyPaths) {
                var body = hero.transform.Find(path);
                var renderer = body != null ? body.GetComponent<MeshRenderer>() : null;
                if (renderer != null) {
                    _toolBodies.Add(renderer);
                }
            }
        }

        return _heroSprite != null;
    }

    /// <summary>Hijos de Hornet que la dibujan entera al usar herramientas (la FSM «Tool Attacks» los enciende).</summary>
    private static readonly string[] ToolBodyPaths = { "Tool Effects/Tool Hornet", "Tool Effects/Tool Hornet Poison Screw Attack" };

    private bool ToolBodyShown() {
        foreach (var body in _toolBodies) {
            if (body != null && body.enabled && body.gameObject.activeInHierarchy) {
                return true;
            }
        }

        return false;
    }

    /// <summary>Nombre del dibujo que pone en su lugar quien esconde a Hornet (la baba de las moscas de la Losa).</summary>
    private const string StandInName = "Hero Sprite";

    /// <summary>Lo lejos de Hornet que puede estar ese dibujo (lo pegan a ella cada frame).</summary>
    private const float StandInRange = 1.5f;

    /// <summary>Cada cuánto se busca el dibujo de reemplazo mientras Hornet está escondida.</summary>
    private const float StandInSearchSeconds = 0.25f;

    private tk2dSprite _standIn;
    private float _nextStandInSearch;

    /// <summary>
    /// Con la Hornet de aquí escondida, el dibujo que la sustituye: la baba de la mosca mediana de la Losa apaga el
    /// MeshRenderer de Hornet y enciende su propio «Hero Sprite» (Hornet cubierta de baba, sacudiéndose). En los demás PC
    /// solo llegaba «invisible» y Hornet desaparecía. Null si no hay ninguno (escondida de verdad).
    /// </summary>
    private tk2dSprite StandInSprite(Vector3 heroPosition) {
        if (_standIn != null && IsStandIn(_standIn, heroPosition)) {
            return _standIn;
        }

        _standIn = null;
        var now = Time.unscaledTime;
        if (now < _nextStandInSearch) {
            return null;
        }

        _nextStandInSearch = now + StandInSearchSeconds;
        // Primero lo que no crea texto (la distancia), y el nombre solo de los que están junto a Hornet: la sala tiene miles
        foreach (var sprite in RoomIndex.All<tk2dSprite>()) {
            if (sprite != null && ((Vector2) sprite.transform.position - (Vector2) heroPosition).sqrMagnitude < StandInRange * StandInRange &&
                sprite.name == StandInName && IsStandIn(sprite, heroPosition)) {
                _standIn = sprite;
                return sprite;
            }
        }

        return null;
    }

    private static bool IsStandIn(tk2dSprite sprite, Vector3 heroPosition) {
        if (!sprite.gameObject.activeInHierarchy || sprite.Collection == null) {
            return false;
        }

        var renderer = sprite.GetComponent<MeshRenderer>();
        return renderer != null && renderer.enabled &&
               Vector2.Distance(sprite.transform.position, heroPosition) < StandInRange;
    }

    // =====================================================================================================
    // Red → jugadores remotos
    // =====================================================================================================

    private void OnState(SessionPlayer from, PacketReader reader) {
        // Un estado con la posición rota (NaN, infinito) sacaría a la marioneta de la sala: se descarta
        if (!_incoming.Read(reader)) {
            return;
        }

        Received++;
        if (!_remotes.TryGetValue(from.Id, out var remote)) {
            return;
        }

        // De otra sala (llegó justo al cambiar): no se dibuja aquí
        if (_incoming.SceneHash != _localSceneHash || _localSceneHash == 0) {
            return;
        }

        // Tras un parón de este PC los paquetes llegan juntos: no es variación de la red
        remote.Buffer.Add(_incoming, Time.unscaledTimeAsDouble, Time.unscaledDeltaTime < 0.1f);
    }

    private void OnVisuals(SessionPlayer from, PacketReader reader) {
        if (!_remotes.TryGetValue(from.Id, out var remote) || _localSceneHash == 0) {
            return;
        }

        remote.Mirror ??= new VisualMirror(remote.Player.Name, remote.Names);
        remote.Mirror.Receive(reader, _localSceneHash);
    }

    private void OnSounds(SessionPlayer from, PacketReader reader) {
        if (!_remotes.TryGetValue(from.Id, out var remote) || _localSceneHash == 0) {
            return;
        }

        remote.Sounds ??= new Sounds.RemoteSounds(remote.Player.Name);
        remote.Sounds.Receive(reader, _localSceneHash);
    }

    private void OnVisualNames(SessionPlayer from, PacketReader reader) {
        if (!_remotes.TryGetValue(from.Id, out var remote)) {
            return;
        }

        var count = reader.ReadByte();
        for (var i = 0; i < count; i++) {
            var hash = reader.ReadUInt();
            var text = reader.ReadString(LocalVisuals.MaxNameBytes);
            if (remote.Names.Count < MaxNamesPerPlayer || remote.Names.ContainsKey(hash)) {
                remote.Names[hash] = text;
            }
        }
    }

    /// <summary>Resumen del espejo (para el registro).</summary>
    /// <summary>Lo que suena de Hornet local y lo que se oye de cada compañero (para el diagnóstico).</summary>
    /// <summary>Lo que reacciona al paso de las marionetas (diagnóstico).</summary>
    public string DescribeSurroundings() =>
        $"pasto={_grass.GrassCount} empujes={_grass.Pushes} plataformas={_platforms.Count} polvo={_platforms.Dusts} azar={World.SceneryRandom.Seeded} oscuridad con agujeros={(_darkness.Active ? 1 : 0)}";

    public string DescribeSounds() {
        var text = Sounds.Describe();
        foreach (var remote in _remotes.Values) {
            text += $"\noídos de {remote.Player.Name}: {(remote.Sounds != null ? remote.Sounds.Describe() : "nada")}";
        }

        return text;
    }

    public string DescribeMirror() {
        var text = $"envío: {Visuals.LastNodeCount} nodos, {Visuals.LastBytes} B, [{Visuals.DescribeStats()}] {HeroOwnership.Owned.Count} raíces creadas, " +
                   $"{HeroOwnership.PatchedCount} métodos vigilados";
        // Las raíces creadas activas (las últimas), para ver qué cuenta como de Hornet
        var active = new List<string>();
        for (var i = HeroOwnership.Owned.Count - 1; i >= 0 && active.Count < 12; i--) {
            var root = HeroOwnership.Owned[i];
            if (root.GameObject != null && root.GameObject.activeInHierarchy) {
                active.Add(root.PrefabName);
            }
        }

        text += $" (activas: {string.Join(", ", active)})";
        foreach (var remote in _remotes.Values) {
            text += $"; {remote.Player.Name}: {(remote.Mirror != null ? remote.Mirror.VisibleNodes : 0)} nodos dibujados, " +
                    $"{remote.Names.Count} nombres";
        }

        return text;
    }

    /// <summary>Dibuja a los remotos de la sala. Llamar en LateUpdate, después de actualizar la red.</summary>
    public void UpdateAvatars() {
        var time = Time.unscaledTimeAsDouble;
        var visible = 0;
        var heroReady = RefreshHero();
        // Antes de que haya Hornet (al unirse, en el menú: ~50 ms una vez). Con la pantalla a negro, mientras carga la
        // sala, el mismo trabajo tardó 1,4 s: la textura de la letra espera a la carga
        if (!heroReady) {
            WarmNames();
        }

        var z = heroReady ? _hero.transform.position.z : 0f;
        _sampled.Clear();
        var scanStart = FrameCost.Now;
        SilksongCoop.Game.Players.Sounds.RemoteSounds.Tick();
        FrameCost.Probe("Avatars.SoundScan", scanStart);
        PartnerNeedolin.BeginFrame();
        SilksongCoop.Game.World.MinesLiftSync.BeginFrame();
        foreach (var remote in _remotes.Values) {
            var sameScene = heroReady && _localScene.Length > 0 && remote.Player.Scene == _localScene;
            if (!sameScene) {
                if (remote.Avatar != null) {
                    var destroyStart = FrameCost.Now;
                    _platforms.Forget(remote.Player.Id, AvatarTransform(remote.Player.Id));
                    DestroyAvatar(remote);
                    remote.Buffer.Clear();
                    FrameCost.Probe("Avatars.Destroy", destroyStart);
                }

                continue;
            }

            if (remote.Buffer.Sample(time, out var state)) {
                // De pie en un dirigible: pegada al barco de este PC, no a su posición con retraso
                var lag = remote.Buffer.RenderLagSeconds(time) + remote.Player.Ping / 2000.0;
                if (SilksongCoop.Game.World.AirshipSync.TryRide(remote.Player.Id, new Vector2(state.X, state.Y), lag,
                        Time.unscaledDeltaTime, out var ridden)) {
                    state.X = ridden.x;
                    state.Y = ridden.y;
                }

                _sampled.Add((remote, state));
            }
        }

        var benchStart = FrameCost.Now;
        ShareBench(_sampled, Time.unscaledDeltaTime);
        FrameCost.Probe("Avatars.Bench", benchStart);
        // Con la pausa abierta, los nombres (que se dibujan por encima de todo) se ocultan para no tapar el menú
        var gm = GameManager.instance;
        var paused = gm != null && gm.isPaused;
        _darknessPartners.Clear();
        foreach (var (remote, state) in _sampled) {
            // Los primeros cuadros de una marioneta se miden: es cuando más copia el espejo (para el registro, si tarda)
            var measuring = remote.Avatar == null || remote.MeasureFrames > 0;
            var start = measuring ? Stopwatch.GetTimestamp() : 0L;
            if (remote.Avatar == null) {
                var font = Font;
                remote.MeasureFontMs = (Stopwatch.GetTimestamp() - start) * MsPerTick;
                remote.Avatar = new RemoteAvatar(remote.Player.Name, _hero, font);
                remote.MeasureFrames = MeasuredFrames;
                remote.MeasureMs = 0;
                remote.MeasureMirrorMs = 0;
                remote.MeasureSoundsMs = 0;
                remote.MeasureCreateMs = (Stopwatch.GetTimestamp() - start) * MsPerTick;
            }

            var applyStart = FrameCost.Now;
            remote.Avatar.SetNameVisible((state.Visible || state.BodyShown) && !paused && Features.HostSettings.ShowNames);
            remote.Avatar.Apply(state, z);
            FrameCost.Probe("Avatars.Apply", applyStart);
            var mirrorStart = Stopwatch.GetTimestamp();
            if (remote.Mirror != null) {
                remote.Mirror.Apply(remote.Buffer.RenderTick, remote.Avatar, _hero.transform);
            }

            FrameCost.Probe("Avatars.Mirror", mirrorStart);
            var soundsStart = Stopwatch.GetTimestamp();
            remote.Sounds?.Update(remote.Buffer.RenderTick, remote.Avatar.Body.position, _hero.transform);
            FrameCost.Probe("Avatars.Sounds", soundsStart);
            if (measuring) {
                var end = Stopwatch.GetTimestamp();
                var frameMs = (end - start) * MsPerTick;
                remote.MeasureMs = System.Math.Max(remote.MeasureMs, frameMs);
                remote.MeasureMirrorMs = System.Math.Max(remote.MeasureMirrorMs, (soundsStart - mirrorStart) * MsPerTick);
                remote.MeasureSoundsMs = System.Math.Max(remote.MeasureSoundsMs, (end - soundsStart) * MsPerTick);
                if (--remote.MeasureFrames == 0 && remote.MeasureMs >= SlowAvatarMs) {
                    Util.Log.Info($"Marioneta de {remote.Player.Name} al aparecer en {_localScene}: peor cuadro {remote.MeasureMs:0.0} ms " +
                             $"(crearla {remote.MeasureCreateMs:0.0}: letra {remote.MeasureFontMs:0.0}, {RemoteAvatar.LastBuild}; espejo {remote.MeasureMirrorMs:0.0}, sonidos {remote.MeasureSoundsMs:0.0})");
                }
            }
            if (state.Visible && state.Performing) {
                PartnerNeedolin.AddSource(remote.Avatar.Position);
            }

            var touchStart = FrameCost.Now;
            if (state.Visible) {
                PartnerNeedolin.AddPresent(remote.Avatar.Position);
                SilksongCoop.Game.World.MinesLiftSync.AddPartner(remote.Avatar.Position, remote.Player.Id);
                _grass.Touch(remote.Player.Id, remote.Avatar.Position);
                _platforms.Touch(remote.Player.Id, remote.Avatar.Root != null ? remote.Avatar.Root.transform : null);
                _darknessPartners.Add(remote.Avatar.Position);
            }

            FrameCost.Probe("Avatars.Touch", touchStart);
            visible++;
        }

        VisibleCount = visible;
        var darknessStart = FrameCost.Now;
        _darkness.Update(heroReady ? _hero : null, _darknessPartners);
        var templatesStart = FrameCost.Step("Avatars.Darkness", darknessStart);
        if (heroReady) {
            // Las plantillas de las copias del espejo, antes de que haga falta ninguna
            SilksongCoop.Game.Players.Visuals.VisualMirror.WarmTemplates(_hero.transform);
            FrameCost.Probe("Avatars.Templates", templatesStart);
        }
    }

    /// <summary>Las letras que más salen en los nombres de los jugadores.</summary>
    internal const string CommonNameLetters =
        "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789 _-.'!?ÁÉÍÓÚÑÜáéíóúñüÀÂÇÈÊËÎÏÔÙÛàâçèêëîïôùûÄÖäößÃÕãõ";

    /// <summary>Los nombres cuyas letras ya se prepararon (ver <see cref="WarmNames"/>).</summary>
    private string _warmedNames = string.Empty;

    /// <summary>
    /// Mientras carga una sala, sin Hornet, prepara las letras de los nombres de los compañeros: así la primera marioneta
    /// de la partida no se come un cuadro de cientos de ms al aparecer (ver <see cref="RemoteAvatar.WarmLabel"/>).
    /// </summary>
    private void WarmNames() {
        try {
            // Con las letras de siempre: un compañero que llega con la partida en marcha (al anfitrión no le toca otra carga)
            // casi nunca trae una letra nueva, y cada letra nueva rehace la textura de la letra (~70 ms)
            var names = CommonNameLetters + string.Concat(System.Linq.Enumerable.Select(_remotes.Values, r => r.Player.Name));
            if (names == _warmedNames) {
                return;
            }

            var font = Font;
            if (font == null) {
                return;
            }

            _warmedNames = names;
            var ms = RemoteAvatar.WarmLabel(names, font);
            if (ms >= SlowAvatarMs) {
                Util.Log.Info($"Letras de los nombres preparadas durante la carga: {ms:0} ms");
            }
        } catch (System.Exception e) {
            Util.Log.Warn($"Al preparar las letras de los nombres: {e.Message}");
        }
    }

    private Font Font {
        get {
            if (_font == null) {
                // La letra de los títulos del juego, como en el HUD de compañeros
                _font = UI.CoopHudCanvas.TitleFont;
            }

            if (_font == null) {
                // Unity 6 renombró la fuente integrada; se prueban los dos nombres
                _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                if (_font == null) {
                    _font = Resources.GetBuiltinResource<Font>("Arial.ttf");
                }
            }

            return _font;
        }
    }

    private static void DestroyAvatar(Remote remote) {
        remote.Mirror?.Clear();
        remote.Sounds?.Clear();
        remote.Avatar?.Destroy();
        remote.Avatar = null;
    }

    private void OnPlayerJoined(SessionPlayer player) {
        if (!player.IsLocal && !_remotes.ContainsKey(player.Id)) {
            _remotes[player.Id] = new Remote { Player = player };
            Visuals.ResetAnnouncements();
        }
    }

    /// <summary>Raíz de la marioneta de un jugador, si está dibujada.</summary>
    private Transform AvatarTransform(ushort playerId) =>
        _remotes.TryGetValue(playerId, out var remote) && remote.Avatar?.Root != null ? remote.Avatar.Root.transform : null;

    private void OnPlayerLeft(SessionPlayer player) {
        _grass.Forget(player.Id);
        _platforms.Forget(player.Id, AvatarTransform(player.Id));
        if (_remotes.TryGetValue(player.Id, out var remote)) {
            DestroyAvatar(remote);
            remote.Sounds?.Destroy();
            _remotes.Remove(player.Id);
        }
    }

    private void OnPlayerSceneChanged(SessionPlayer player) {
        if (!player.IsLocal && _remotes.TryGetValue(player.Id, out var remote)) {
            _grass.Forget(player.Id);
            _platforms.Forget(player.Id, AvatarTransform(player.Id));
            remote.Buffer.Clear();
            DestroyAvatar(remote);
            // Entra en la sala de esta Hornet: puede no conocer los nombres ya anunciados
            if (player.Scene == _localScene) {
                Visuals.ResetAnnouncements();
            }
        }
    }
}
