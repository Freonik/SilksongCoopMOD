using System.Collections.Generic;
using SilksongCoop.Game.Players.Visuals;
using SilksongCoop.Net;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Players.Sounds;

/// <summary>
/// Lado del que escucha: los sonidos de un compañero suenan cuando su marioneta llega a ese tick (van con lo que se ve),
/// con el mismo clip, volumen y tono, y la mezcla y el 2D/3D de la misma fuente en este PC. Lejos, se oyen menos.
/// </summary>
internal sealed class RemoteSounds {
    /// <summary>Hasta aquí se oye entero; desde aquí baja hasta callar en <see cref="SilentDistance"/>.</summary>
    private const float FullDistance = 12f;

    /// <summary>Como en HKMultiplayer: más lejos de 30 unidades no se oye al compañero.</summary>
    private const float SilentDistance = 30f;

    /// <summary>Un sonido que llega con tanto retraso respecto a lo que se dibuja ya no se reproduce (solo las paradas).</summary>
    private const double LateTicks = 30;

    /// <summary>
    /// Lo que se le suma a <see cref="LateTicks"/> si el sonido esperó a que se buscara su clip o su fuente (a trozos, en
    /// varios cuadros): ese retraso es del mod, no de la red, y sin esto el primer sonido de un clip nuevo se perdía.
    /// </summary>
    private const double WaitedLateTicks = 45;

    /// <summary>Si lo primero de la cola tuvo que esperar a una búsqueda (y con ello todo lo de detrás).</summary>
    private bool _waited;

    private const int ShotSources = 12;
    private const int MaxPending = 256;
    private const float RebuildInterval = 3f;

    private readonly struct Pending {
        public readonly uint Tick;
        public readonly SoundEvent Event;

        public Pending(uint tick, SoundEvent e) {
            Tick = tick;
            Event = e;
        }
    }

    private sealed class Playing {
        public AudioSource Source;
        public bool FromHero;
        public float OffsetX;
        public float OffsetY;
        public float Volume;
    }

    private readonly string _owner;
    private readonly List<Pending> _pending = new();
    private readonly List<SoundEvent> _scratch = new();
    private readonly Dictionary<ushort, Playing> _playing = new();
    private readonly List<ushort> _finished = new();
    private readonly AudioSource[] _shots = new AudioSource[ShotSources];
    private readonly Stack<AudioSource> _free = new();
    private int _nextShot;
    private GameObject _root;

    // Lo que hay en este PC: clips por nombre, fuentes de Hornet por ruta y fuentes por nombre de objeto
    private static readonly Dictionary<uint, AudioClip> Clips = new();
    private static readonly Dictionary<uint, AudioSource> Templates = new();
    private static readonly Dictionary<uint, AudioSource> HeroSources = new();
    private static readonly HashSet<uint> Missing = new();
    private static float _clipsBuilt = -100f;
    private static float _templatesBuilt = -100f;
    private static Transform _heroSourcesFor;

    public RemoteSounds(string owner) {
        _owner = owner;
    }

    // Para el registro: qué pasó con los sonidos recibidos (se dice cada 30 s si alguno no sonó)
    private int _played;
    private int _late;
    private int _noClip;
    private int _otherScene;
    private int _overflow;
    private int _waitFrames;
    private float _nextReport;

    private void ReportCounts() {
        var now = Time.unscaledTime;
        if (now < _nextReport) {
            return;
        }

        _nextReport = now + 30f;
        if (_late + _noClip + _overflow + _waitFrames > 0) {
            Log.Info($"Sonidos de {_owner}, últimos 30 s: {_played} sonaron, {_late} llegaron tarde, {_noClip} sin clip, " +
                     $"{_otherScene} de otra sala, {_overflow} por cola llena, {_waitFrames} cuadros esperando una búsqueda");
        }

        _played = _late = _noClip = _otherScene = _overflow = _waitFrames = 0;
    }

    public int Heard { get; private set; }

    /// <summary>Últimos clips oídos (para el diagnóstico).</summary>
    private readonly Queue<string> _recent = new();

    public string Describe() =>
        $"{Heard} sonidos, {_playing.Count} sonando, {_pending.Count} en espera; últimos: {string.Join(", ", _recent)}";

    private void Remember(AudioClip clip, AudioSource source) {
        if (_recent.Count >= 16) {
            _recent.Dequeue();
        }

        _recent.Enqueue($"{clip.name}@{source.outputAudioMixerGroup?.name ?? "-"}");
    }

    public void Receive(PacketReader reader, ushort localSceneHash) {
        _scratch.Clear();
        SoundFrame.Read(reader, out var tick, out var scene, _scratch);
        if (scene != localSceneHash || localSceneHash == 0) {
            _otherScene += _scratch.Count;
            return;
        }

        foreach (var e in _scratch) {
            if (_pending.Count >= MaxPending) {
                _pending.RemoveAt(0);
                _overflow++;
            }

            _pending.Add(new Pending(tick, e));
        }
    }

    /// <summary>Reproduce lo que toca hasta <paramref name="renderTick"/> y sigue a la marioneta.</summary>
    public void Update(double renderTick, Vector3 avatarPosition, Transform localHero) {
        var listener = localHero != null ? localHero.position : avatarPosition;
        var consumed = 0;
        var blocked = false;
        for (var i = 0; i < _pending.Count; i++) {
            var pending = _pending[i];
            if (pending.Tick > renderTick) {
                // Los mensajes llegan en orden (fiables): lo siguiente aún no toca
                break;
            }

            var late = renderTick - pending.Tick > (_waited ? LateTicks + WaitedLateTicks : LateTicks);
            var done = true;
            try {
                done = Play(pending.Event, late, avatarPosition, listener, localHero);
            } catch (System.Exception e) {
                Log.Warn($"Sonido de {_owner}: {e.Message}");
            }

            if (!done) {
                // Su clip o su fuente se están buscando (a trozos): espera, y los siguientes detrás, para no desordenarlos
                _waited = true;
                blocked = true;
                _waitFrames++;
                break;
            }

            consumed = i + 1;
        }

        if (consumed > 0) {
            _pending.RemoveRange(0, consumed);
        }

        if (!blocked) {
            // Lo que esperó ya sonó: los siguientes vuelven al margen normal
            _waited = false;
        }

        Follow(avatarPosition, listener);
        ReportCounts();
    }

    /// <summary>Reproduce el sonido; false si hay que esperar a que acabe de buscarse su clip o su fuente.</summary>
    private bool Play(in SoundEvent e, bool late, Vector3 avatar, Vector3 listener, Transform localHero) {
        switch (e.Kind) {
            case SoundEventKind.Stop:
                if (_playing.TryGetValue(e.Id, out var stopped)) {
                    Release(stopped);
                    _playing.Remove(e.Id);
                }

                return true;
            case SoundEventKind.Change:
                if (_playing.TryGetValue(e.Id, out var changed) && changed.Source != null) {
                    changed.Volume = e.Volume;
                    changed.Source.pitch = e.Pitch;
                }

                return true;
        }

        if (late) {
            _late++;
            return true;
        }

        var clip = FindClip(e.Clip, _owner, out var waitClip);
        if (clip == null) {
            if (!waitClip) {
                _noClip++;
            }

            return !waitClip;
        }

        _played++;

        var template = TemplateOf(e, localHero, out var waitTemplate);
        if (waitTemplate) {
            return false;
        }

        var fromHero = e.SourceKind == SoundSourceKind.HeroPath;
        var position = avatar + new Vector3(e.OffsetX, e.OffsetY, 0f);
        if (e.Kind == SoundEventKind.Shot) {
            var index = _nextShot;
            _nextShot = (_nextShot + 1) % ShotSources;
            var step = FrameCost.Now;
            var source = _shots[index] ??= NewSource("suelto");
            Configure(source, template);
            step = FrameCost.Step("Sounds.Prepare", step);
            source.transform.position = position;
            source.pitch = e.Pitch;
            source.volume = 1f;
            SoundCapture.Suppressed = true;
            try {
                source.PlayOneShot(clip, e.Volume * Falloff(position, listener, source));
            } finally {
                SoundCapture.Suppressed = false;
            }

            FrameCost.Probe("Sounds.PlayShot", step);

            Heard++;
            Remember(clip, source);
            return true;
        }

        // Empieza: una fuente propia para poder pararla o cambiarla
        if (_playing.TryGetValue(e.Id, out var previous)) {
            Release(previous);
        }

        var startStep = FrameCost.Now;
        var playing = new Playing {
            Source = _free.Count > 0 ? _free.Pop() : NewSource("fuente"),
            FromHero = fromHero,
            OffsetX = e.OffsetX,
            OffsetY = e.OffsetY,
            Volume = e.Volume
        };
        var s = playing.Source;
        s.gameObject.SetActive(true);
        Configure(s, template);
        s.transform.position = position;
        s.clip = clip;
        s.loop = e.Loop;
        s.pitch = e.Pitch;
        s.volume = e.Volume * Falloff(position, listener, s);
        s.time = Mathf.Clamp(e.Time, 0f, Mathf.Max(0f, clip.length - 0.01f));
        startStep = FrameCost.Step("Sounds.Prepare", startStep);
        s.Play();
        FrameCost.Probe("Sounds.Play", startStep);
        _playing[e.Id] = playing;
        Heard++;
        Remember(clip, s);
        return true;
    }

    /// <summary>Las fuentes que suenan siguen a la marioneta y bajan con la distancia; las que acabaron se liberan.</summary>
    private void Follow(Vector3 avatar, Vector3 listener) {
        _finished.Clear();
        foreach (var pair in _playing) {
            var playing = pair.Value;
            var s = playing.Source;
            if (s == null || !s.isPlaying) {
                _finished.Add(pair.Key);
                continue;
            }

            var position = avatar + new Vector3(playing.OffsetX, playing.OffsetY, 0f);
            if (playing.FromHero) {
                s.transform.position = position;
            }

            s.volume = playing.Volume * Falloff(s.transform.position, listener, s);
        }

        foreach (var id in _finished) {
            Release(_playing[id]);
            _playing.Remove(id);
        }
    }

    private void Release(Playing playing) {
        if (playing.Source == null) {
            return;
        }

        playing.Source.Stop();
        playing.Source.clip = null;
        playing.Source.gameObject.SetActive(false);
        _free.Push(playing.Source);
    }

    /// <summary>
    /// Cuánto se oye según la distancia a la Hornet de este PC. Las 2D (casi todas las de Hornet) no bajan solas con la
    /// distancia; las 3D ya las baja el juego, así que solo se cortan al pasar del límite.
    /// </summary>
    private static float Falloff(Vector3 position, Vector3 listener, AudioSource source) {
        var distance = Vector2.Distance(position, listener);
        if (distance >= SilentDistance) {
            return 0f;
        }

        if (source.spatialBlend >= 0.5f || distance <= FullDistance) {
            return 1f;
        }

        return 1f - (distance - FullDistance) / (SilentDistance - FullDistance);
    }

    private AudioSource NewSource(string kind) {
        if (_root == null) {
            _root = new GameObject($"SilksongCoop sonidos {_owner}");
            Object.DontDestroyOnLoad(_root);
        }

        var go = new GameObject(kind);
        go.transform.SetParent(_root.transform, false);
        var source = go.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.dopplerLevel = 0f;
        return source;
    }

    /// <summary>Mezclador, 2D/3D y distancias de la misma fuente en este PC.</summary>
    private static void Configure(AudioSource target, AudioSource template) {
        if (template == null) {
            target.outputAudioMixerGroup = null;
            target.spatialBlend = 0f;
            return;
        }

        target.outputAudioMixerGroup = template.outputAudioMixerGroup;
        target.spatialBlend = template.spatialBlend;
        target.rolloffMode = template.rolloffMode;
        target.minDistance = template.minDistance;
        target.maxDistance = template.maxDistance;
        target.spread = template.spread;
        target.priority = template.priority;
        target.bypassEffects = template.bypassEffects;
        target.bypassListenerEffects = template.bypassListenerEffects;
        target.bypassReverbZones = template.bypassReverbZones;
        target.reverbZoneMix = template.reverbZoneMix;
        if (template.rolloffMode == AudioRolloffMode.Custom) {
            target.SetCustomCurve(AudioSourceCurveType.CustomRolloff,
                template.GetCustomCurve(AudioSourceCurveType.CustomRolloff));
        }
    }

    /// <summary>Lo para y lo borra todo (cambio de sala, el compañero se va).</summary>
    public void Clear() {
        _pending.Clear();
        foreach (var playing in _playing.Values) {
            Release(playing);
        }

        _playing.Clear();
        foreach (var shot in _shots) {
            if (shot != null) {
                shot.Stop();
            }
        }
    }

    public void Destroy() {
        Clear();
        if (_root != null) {
            Object.Destroy(_root);
            _root = null;
        }

        _free.Clear();
        for (var i = 0; i < _shots.Length; i++) {
            _shots[i] = null;
        }
    }

    // =====================================================================================================
    // Lo que hay cargado en este PC
    // =====================================================================================================

    /// <summary>
    /// Clips y fuentes que no aparecieron ni recorriendo todo lo cargado: no se buscan otra vez hasta cargar otra sala.
    /// Antes se recorría todo cada 3 s mientras faltara uno (tirones de 10–100 ms).
    /// </summary>
    private static readonly HashSet<uint> MissedClips = new();

    private static readonly HashSet<uint> MissedTemplates = new();
    private static bool _missesHooked;

    private static void EnsureMissesHooked() {
        if (_missesHooked) {
            return;
        }

        _missesHooked = true;
        UnityEngine.SceneManagement.SceneManager.sceneLoaded += (_, _) => {
            MissedClips.Clear();
            MissedTemplates.Clear();
            // Con la sala nueva cargada (la pantalla aún a negro), se vuelve a recorrer lo cargado a trozos
            _scanSoon = true;
        };
    }

    // Recorrer todos los clips y fuentes cargados de golpe (con sus nombres) costaba ~6 ms en el cuadro en que faltaba uno.
    // Ahora se recorren a trozos (ScanBudgetMs por cuadro, desde Tick) y lo que espera un clip aún no encontrado espera
    private const double ScanBudgetMs = 1.0;

    private static AudioClip[] _clipScan;
    private static int _clipScanAt;
    private static AudioSource[] _sourceScan;
    private static int _sourceScanAt;
    private static readonly Dictionary<uint, AudioClip> ClipsNext = new();
    private static readonly Dictionary<uint, AudioSource> TemplatesNext = new();
    private static bool _scanSoon;

    /// <summary>Una vez por cuadro, con la partida en marcha: avanza los recorridos de clips y fuentes.</summary>
    public static void Tick() {
        EnsureMissesHooked();
        if (_scanSoon) {
            _scanSoon = false;
            StartClipScan();
            StartSourceScan();
            SilksongCoop.Game.Features.ReviveAudio.WarmClips();
        }

        if (_clipScan == null && _sourceScan == null) {
            return;
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (_clipScan != null && watch.Elapsed.TotalMilliseconds < ScanBudgetMs) {
            if (_clipScanAt >= _clipScan.Length) {
                Clips.Clear();
                foreach (var pair in ClipsNext) {
                    Clips[pair.Key] = pair.Value;
                }

                ClipsNext.Clear();
                _clipScan = null;
                _clipsBuilt = Time.unscaledTime;
                break;
            }

            var loaded = _clipScan[_clipScanAt++];
            if (loaded != null) {
                ClipsNext[VisualHash.Of(loaded.name)] = loaded;
            }
        }

        while (_sourceScan != null && watch.Elapsed.TotalMilliseconds < ScanBudgetMs) {
            if (_sourceScanAt >= _sourceScan.Length) {
                Templates.Clear();
                foreach (var pair in TemplatesNext) {
                    Templates[pair.Key] = pair.Value;
                }

                TemplatesNext.Clear();
                _sourceScan = null;
                _templatesBuilt = Time.unscaledTime;
                break;
            }

            var source = _sourceScan[_sourceScanAt++];
            if (source != null) {
                TemplatesNext[VisualHash.Of(HeroOwnership.StripClone(source.name))] = source;
            }
        }
    }

    private static void StartClipScan() {
        if (_clipScan == null) {
            _clipScan = Resources.FindObjectsOfTypeAll<AudioClip>();
            _clipScanAt = 0;
            ClipsNext.Clear();
        }
    }

    private static void StartSourceScan() {
        if (_sourceScan == null) {
            _sourceScan = Resources.FindObjectsOfTypeAll<AudioSource>();
            _sourceScanAt = 0;
            TemplatesNext.Clear();
        }
    }

    /// <summary>El clip cargado en este PC con esa huella de nombre (también para los sonidos de los enemigos).</summary>
    public static AudioClip FindClip(uint hash, string who) => FindClip(hash, who, out _);

    /// <summary>
    /// Como <see cref="FindClip(uint, string)"/>; <paramref name="wait"/>: no está todavía, pero se está recorriendo lo
    /// cargado (volver a preguntar en el próximo cuadro).
    /// </summary>
    public static AudioClip FindClip(uint hash, string who, out bool wait) {
        wait = false;
        if (Clips.TryGetValue(hash, out var clip) && clip != null) {
            return clip;
        }

        EnsureMissesHooked();
        if (!MissedClips.Contains(hash)) {
            if (_clipScan != null || _scanSoon) {
                wait = true;
                return null;
            }

            if (Time.unscaledTime - _clipsBuilt >= RebuildInterval) {
                StartClipScan();
                wait = true;
                return null;
            }

            // Recién recorrido todo y no estaba
            MissedClips.Add(hash);
        }

        if (Missing.Add(hash)) {
            Log.Warn($"Sonido de {who}: el clip {hash:X8} no está cargado en este PC");
        }

        return null;
    }

    private static AudioSource TemplateOf(in SoundEvent e, Transform localHero, out bool wait) {
        wait = false;
        if (e.SourceKind == SoundSourceKind.HeroPath) {
            if (localHero != null && _heroSourcesFor != localHero) {
                _heroSourcesFor = localHero;
                HeroSources.Clear();
                foreach (var source in localHero.GetComponentsInChildren<AudioSource>(true)) {
                    HeroSources[VisualHash.Of(VisualAssets.PathOf(source.transform, localHero))] = source;
                }
            }

            if (HeroSources.TryGetValue(e.Source, out var heroSource) && heroSource != null) {
                return heroSource;
            }
        } else {
            if (Templates.TryGetValue(e.Source, out var template) && template != null) {
                return template;
            }

            EnsureMissesHooked();
            if (!MissedTemplates.Contains(e.Source)) {
                if (_sourceScan != null || _scanSoon) {
                    wait = true;
                    return null;
                }

                if (Time.unscaledTime - _templatesBuilt >= RebuildInterval) {
                    StartSourceScan();
                    wait = true;
                    return null;
                }

                // Recién recorrido todo y no estaba
                MissedTemplates.Add(e.Source);
            }
        }

        // Sin la misma fuente aquí: la de los sonidos del juego por defecto
        return GlobalSettings.Audio.DefaultAudioSourcePrefab;
    }
}
