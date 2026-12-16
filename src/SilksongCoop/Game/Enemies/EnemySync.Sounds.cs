using System;
using System.Collections.Generic;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilksongCoop.Game.Players.Sounds;
using SilksongCoop.Game.Players.Visuals;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Sonidos de los enemigos. Los decide su IA, que solo corre en el PC que lo mueve: allí se apunta lo que empieza o deja
/// de sonar en sus fuentes, lo que suena suelto en ellas y lo que suena suelto mientras corre una de sus FSM (los
/// sonidos del juego que salen de una fuente del pool, en el sitio del enemigo). La marioneta lo repite en sus propias
/// fuentes (mismo mezclador y distancia) o, lo suelto, en una fuente propia del mod colocada igual respecto a ella.
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Sonidos de los enemigos que mueve un PC.</summary>
    public const MessageType Sounds = (MessageType) 68;

    /// <summary>Fuentes de un enemigo que se siguen (las primeras; los enemigos del juego tienen menos de 20).</summary>
    private const int MaxSources = 32;

    /// <summary>Índice de fuente para un sonido que no sale de una fuente del enemigo.</summary>
    private const byte LooseSource = byte.MaxValue;

    /// <summary>Sonidos como mucho por mensaje.</summary>
    private const int MaxSoundsPerMessage = 40;

    /// <summary>Lo que se guarda como mucho entre dos envíos (más, y se pierden: nunca pasa jugando).</summary>
    private const int MaxPendingSounds = 96;

    /// <summary>Tras un sonido suelto en una fuente, su isPlaying no cuenta como que empezó a sonar (como en Hornet).</summary>
    private const float ShotWindow = 0.15f;

    /// <summary>Fuentes propias para los sonidos sueltos de las marionetas.</summary>
    private const int LooseSources = 8;

    private enum SoundKind : byte {
        Shot = 0,
        Start = 1,
        Stop = 2
    }

    private struct SoundOut {
        public uint Enemy;
        public SoundKind Kind;
        public byte Source;
        public uint Clip;
        public float Volume;
        public float Pitch;
        public float Time;
        public bool Loop;
        public float OffsetX;
        public float OffsetY;
    }

    /// <summary>Estado de una fuente de un enemigo que mueve este PC.</summary>
    private sealed class SourceState {
        public bool Playing;
        public AudioClip Clip;
        public float LastShotAt = -100f;
    }

    private static readonly List<SoundOut> PendingSounds = new();

    /// <summary>
    /// Sonidos de marionetas cuyo clip aún se está buscando (a trozos, ver <see cref="RemoteSounds.Tick"/>): se reintentan
    /// cada cuadro, en orden, durante <see cref="SoundWaitSeconds"/> como mucho.
    /// </summary>
    private readonly List<(SoundOut Sound, float Since)> _waitingSounds = new();

    private const float SoundWaitSeconds = 0.5f;
    private const int MaxWaitingSounds = 64;

    /// <summary>Cada cuadro: los sonidos que esperaban su clip.</summary>
    private void RetryWaitingSounds(float now) {
        if (_waitingSounds.Count == 0) {
            return;
        }

        var done = 0;
        foreach (var (sound, since) in _waitingSounds) {
            if (now - since <= SoundWaitSeconds && _enemies.TryGetValue(sound.Enemy, out var enemy) && enemy.Puppet &&
                enemy.Root != null) {
                try {
                    if (!PlayRemote(enemy, sound)) {
                        break;
                    }
                } catch (Exception e) {
                    Log.Warn($"Sonido de {enemy.Path}: {e.Message}");
                }
            }

            done++;
        }

        _waitingSounds.RemoveRange(0, done);
    }

    /// <summary>FSM de un enemigo que mueve este PC corriendo ahora (lo que suene suelto es suyo).</summary>
    private static Enemy _context;

    /// <summary>Contextos de fuera, para volver a ellos al salir de una FSM anidada.</summary>
    private static readonly Stack<Enemy> ContextStack = new();

    /// <summary>Se están repitiendo aquí sonidos de otro PC: no se vuelven a apuntar.</summary>
    private static bool _playingRemoteSound;

    private readonly Dictionary<Fsm, Enemy> _fsmOwners = new();
    private readonly Dictionary<AudioSource, KeyValuePair<Enemy, byte>> _sourceOwners = new();
    private readonly AudioSource[] _loose = new AudioSource[LooseSources];
    private GameObject _looseRoot;
    private int _nextLoose;
    private int _soundsSent;
    private int _soundsPlayed;

    private static void InstallSounds(Harmony harmony) {
        var push = new HarmonyMethod(typeof(EnemySync), nameof(FsmContextPrefix));
        var pop = new HarmonyMethod(typeof(EnemySync), nameof(FsmContextFinalizer));
        var found = 0;
        foreach (var name in new[] { "EnterState", "UpdateState", "FixedUpdateState", "LateUpdateState", "ExitState" }) {
            var method = AccessTools.Method(typeof(Fsm), name, new[] { typeof(FsmState) });
            if (method != null) {
                harmony.Patch(method, prefix: push, finalizer: pop);
                found++;
            }
        }

        if (found == 0) {
            Log.Error("No se encontraron los estados de Fsm: los sonidos sueltos de los enemigos no se oirán en los otros PC");
        }

        var heroDamage = 0;
        foreach (var method in AccessTools.GetDeclaredMethods(typeof(HeroController))) {
            if (method.Name == "TakeDamage" && !method.IsAbstract) {
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(EnemySync), nameof(HeroDamagePrefix)), finalizer: pop);
                heroDamage++;
            }
        }

        if (heroDamage == 0) {
            Log.Warn("No se encontró HeroController.TakeDamage: lo que avise el daño de Hornet podría repetirse en otros PC");
        }

        var oneShot = AccessTools.Method(typeof(AudioSource), nameof(AudioSource.PlayOneShot),
            new[] { typeof(AudioClip), typeof(float) });
        if (oneShot != null) {
            harmony.Patch(oneShot, postfix: new HarmonyMethod(typeof(EnemySync), nameof(EnemyOneShotPostfix)));
        } else {
            Log.Error("No se encontró AudioSource.PlayOneShot: los sonidos sueltos de los enemigos no se oirán en los otros PC");
        }
    }

    private static void FsmContextPrefix(Fsm __instance, out bool __state) {
        __state = false;
        var sync = _current;
        if (sync == null || __instance == null) {
            return;
        }

        var enemy = sync.EnemyOfFsm(__instance);
        if (enemy != null && enemy.Puppet) {
            return;
        }

        if (enemy == null) {
            // Una FSM que no es de enemigo corriendo dentro de la de un enemigo de este PC (le pegó a Hornet y saltan
            // las de su daño, o la cámara): lo que hagan Hornet y lo global es de este PC, no del enemigo
            if (_context == null || !IsLocalFsm(__instance, sync)) {
                return;
            }
        }


        __state = true;
        ContextStack.Push(_context);
        _context = enemy;
    }

    private static Exception FsmContextFinalizer(Exception __exception, bool __state) {
        if (__state) {
            _context = ContextStack.Count > 0 ? ContextStack.Pop() : null;
        }

        return __exception;
    }

    /// <summary>Una FSM de Hornet o de fuera de la sala (cámara, música, HUD), que siempre es de cada PC.</summary>
    private static bool IsLocalFsm(Fsm fsm, EnemySync sync) {
        var owner = fsm.GameObject;
        return owner == null || !sync.InRoom(owner.scene) || HeroOwnership.IsOwned(owner.transform);
    }

    /// <summary>Mientras Hornet recibe un golpe no corre nada de un enemigo: lo que avise su daño es de este PC.</summary>
    private static void HeroDamagePrefix(out bool __state) {
        __state = _context != null;
        if (__state) {
            ContextStack.Push(_context);
            _context = null;
        }
    }

    private Enemy EnemyOfFsm(Fsm fsm) {
        if (_fsmOwners.TryGetValue(fsm, out var enemy)) {
            return enemy;
        }

        // Una vez por FSM: la suya, la de un hijo o ninguna (null también se guarda)
        var owner = fsm.Owner as Component;
        for (var t = owner != null ? owner.transform : null; t != null && enemy == null; t = t.parent) {
            if (_rigs.Count > 0 && _rigs.TryGetValue(t, out enemy)) {
                break;
            }

            var health = t.GetComponent<HealthManager>();
            if (health != null) {
                _byHealth.TryGetValue(health, out enemy);
                break;
            }
        }

        if (_fsmOwners.Count < 4096) {
            _fsmOwners[fsm] = enemy;
        }

        return enemy;
    }

    private static void EnemyOneShotPostfix(AudioSource __instance, AudioClip clip, float volumeScale) {
        var sync = _current;
        if (sync == null || _playingRemoteSound || SoundCapture.Suppressed || clip == null || __instance == null ||
            PendingSounds.Count >= MaxPendingSounds) {
            return;
        }

        try {
            Enemy enemy;
            byte index;
            if (sync._sourceOwners.TryGetValue(__instance, out var owner)) {
                enemy = owner.Key;
                index = owner.Value;
                if (index < enemy.Sources.Count) {
                    enemy.Sources[index].Value.LastShotAt = Time.unscaledTime;
                }
            } else if (_context != null && !HeroOwnership.IsOwned(__instance.transform) && !InDirectorOwnState()) {
                // Lo que suena en el estado propio de un director no es del jefe: cada PC corre ese estado y lo oye
                enemy = _context;
                index = LooseSource;
            } else {
                return;
            }

            if (enemy.Puppet || enemy.Root == null || enemy.Controller != sync._session?.LocalId) {
                return;
            }

            var offset = __instance.transform.position - enemy.Transform.position;
            PendingSounds.Add(new SoundOut {
                Enemy = enemy.Id,
                Kind = SoundKind.Shot,
                Source = index,
                Clip = VisualHash.Of(clip.name),
                Volume = volumeScale * (index == LooseSource ? __instance.volume : 1f),
                Pitch = __instance.pitch,
                OffsetX = offset.x,
                OffsetY = offset.y
            });
        } catch (Exception e) {
            Log.Warn($"Sonido de un enemigo: {e.Message}");
        }
    }

    /// <summary>Al registrar un enemigo: sus fuentes, para seguirlas y para repetir en ellas.</summary>
    private void RegisterSources(Enemy enemy) {
        foreach (var source in enemy.Root.GetComponentsInChildren<AudioSource>(true)) {
            if (enemy.Sources.Count >= MaxSources) {
                break;
            }

            if (_sourceOwners.ContainsKey(source)) {
                continue;
            }

            var index = (byte) enemy.Sources.Count;
            enemy.Sources.Add(new KeyValuePair<AudioSource, SourceState>(source, new SourceState {
                Playing = source.isPlaying && source.clip != null,
                Clip = source.isPlaying ? source.clip : null
            }));
            _sourceOwners[source] = new KeyValuePair<Enemy, byte>(enemy, index);
        }
    }

    /// <summary>Lo que empezó o dejó de sonar en las fuentes de un enemigo que mueve este PC.</summary>
    private void PollSources(Enemy enemy) {
        var now = Time.unscaledTime;
        for (var i = 0; i < enemy.Sources.Count && PendingSounds.Count < MaxPendingSounds; i++) {
            var source = enemy.Sources[i].Key;
            var state = enemy.Sources[i].Value;
            if (source == null) {
                continue;
            }

            var playing = source.isActiveAndEnabled && source.isPlaying && source.clip != null;
            if (playing && !state.Playing && now - state.LastShotAt < ShotWindow && source.time <= 0f) {
                playing = false;
            }

            if (playing && (!state.Playing || state.Clip != source.clip)) {
                PendingSounds.Add(new SoundOut {
                    Enemy = enemy.Id,
                    Kind = SoundKind.Start,
                    Source = (byte) i,
                    Clip = VisualHash.Of(source.clip.name),
                    Volume = source.volume,
                    Pitch = source.pitch,
                    Time = source.time,
                    Loop = source.loop
                });
            } else if (!playing && state.Playing) {
                PendingSounds.Add(new SoundOut { Enemy = enemy.Id, Kind = SoundKind.Stop, Source = (byte) i });
            }

            state.Playing = playing;
            state.Clip = playing ? source.clip : null;
        }
    }

    private void SendSounds() {
        if (PendingSounds.Count == 0) {
            return;
        }

        for (var start = 0; start < PendingSounds.Count; start += MaxSoundsPerMessage) {
            var count = Math.Min(MaxSoundsPerMessage, PendingSounds.Count - start);
            var writer = _session.Begin(Sounds);
            writer.WriteUShort(_sceneHash);
            writer.WriteByte((byte) count);
            for (var i = start; i < start + count; i++) {
                var sound = PendingSounds[i];
                writer.WriteUInt(sound.Enemy);
                writer.WriteByte((byte) ((byte) sound.Kind | (sound.Loop ? 0x80 : 0)));
                writer.WriteByte(sound.Source);
                if (sound.Kind == SoundKind.Stop) {
                    continue;
                }

                writer.WriteUInt(sound.Clip);
                writer.WriteByte((byte) Mathf.Clamp(Mathf.RoundToInt(sound.Volume * 100f), 0, 255));
                writer.WriteShort((short) Mathf.Clamp(Mathf.RoundToInt(sound.Pitch * 1000f), -32000, 32000));
                writer.WriteUShort((ushort) Mathf.Clamp(Mathf.RoundToInt(sound.Time * 100f), 0, 65535));
                writer.WriteShort((short) Mathf.Clamp(Mathf.RoundToInt(sound.OffsetX * 64f), -32000, 32000));
                writer.WriteShort((short) Mathf.Clamp(Mathf.RoundToInt(sound.OffsetY * 64f), -32000, 32000));
            }

            _session.End();
        }

        _soundsSent += PendingSounds.Count;
        PendingSounds.Clear();
    }

    private void OnSounds(SessionPlayer from, PacketReader reader) {
        var sceneHash = reader.ReadUShort();
        var count = reader.ReadByte();
        if (count > MaxSoundsPerMessage || !InMyScene(from, sceneHash)) {
            return;
        }

        for (var i = 0; i < count; i++) {
            var id = reader.ReadUInt();
            var kindByte = reader.ReadByte();
            var kind = (SoundKind) (kindByte & 0x7F);
            var loop = (kindByte & 0x80) != 0;
            var index = reader.ReadByte();
            if (kind > SoundKind.Stop) {
                return;
            }

            var sound = new SoundOut { Enemy = id, Kind = kind, Source = index, Loop = loop };
            if (kind != SoundKind.Stop) {
                sound.Clip = reader.ReadUInt();
                sound.Volume = reader.ReadByte() / 100f;
                sound.Pitch = reader.ReadShort() / 1000f;
                sound.Time = reader.ReadUShort() / 100f;
                sound.OffsetX = reader.ReadShort() / 64f;
                sound.OffsetY = reader.ReadShort() / 64f;
            }

            if (!_enemies.TryGetValue(id, out var enemy) || !enemy.Puppet || enemy.Controller != from.Id || enemy.Root == null) {
                continue;
            }

            try {
                // Detrás de los que ya esperan, para no desordenarlos
                if (_waitingSounds.Count > 0 || !PlayRemote(enemy, sound)) {
                    if (_waitingSounds.Count < MaxWaitingSounds) {
                        _waitingSounds.Add((sound, Time.unscaledTime));
                    }
                }
            } catch (Exception e) {
                Log.Warn($"Sonido de {enemy.Path}: {e.Message}");
            }
        }
    }

    /// <summary>Lo reproduce; false si su clip aún se está buscando (reintentar en el próximo cuadro).</summary>
    private bool PlayRemote(Enemy enemy, in SoundOut sound) {
        var source = sound.Source < enemy.Sources.Count ? enemy.Sources[sound.Source].Key : null;
        if (sound.Kind == SoundKind.Stop) {
            if (source != null) {
                source.Stop();
            }

            return true;
        }

        var wait = false;
        var clip = source != null && source.clip != null && VisualHash.Of(source.clip.name) == sound.Clip
            ? source.clip
            : RemoteSounds.FindClip(sound.Clip, "un enemigo", out wait);
        if (clip == null) {
            return !wait;
        }

        _playingRemoteSound = true;
        try {
            if (sound.Source == LooseSource || source == null) {
                PlayLoose(enemy, clip, sound);
            } else if (sound.Kind == SoundKind.Shot) {
                source.pitch = sound.Pitch;
                source.PlayOneShot(clip, sound.Volume);
            } else {
                source.clip = clip;
                source.volume = sound.Volume;
                source.pitch = sound.Pitch;
                source.loop = sound.Loop;
                source.time = Mathf.Clamp(sound.Time, 0f, Mathf.Max(0f, clip.length - 0.01f));
                source.Play();
            }

            _soundsPlayed++;
        } finally {
            _playingRemoteSound = false;
        }

        return true;
    }

    /// <summary>Un sonido suelto de la marioneta: en una fuente del mod, colocada igual respecto a ella.</summary>
    private void PlayLoose(Enemy enemy, AudioClip clip, in SoundOut sound) {
        if (_looseRoot == null) {
            _looseRoot = new GameObject("SilksongCoop sonidos de enemigos");
            Object.DontDestroyOnLoad(_looseRoot);
            for (var i = 0; i < _loose.Length; i++) {
                var child = new GameObject("Sonido " + i);
                child.transform.SetParent(_looseRoot.transform, false);
                _loose[i] = child.AddComponent<AudioSource>();
                _loose[i].playOnAwake = false;
            }
        }

        var target = _loose[_nextLoose];
        _nextLoose = (_nextLoose + 1) % _loose.Length;
        // Mezclador y distancia de una fuente del propio enemigo (los sueltos del juego suenan en el mismo grupo)
        var template = enemy.Sources.Count > 0 ? enemy.Sources[0].Key : null;
        if (template != null) {
            target.outputAudioMixerGroup = template.outputAudioMixerGroup;
            target.spatialBlend = template.spatialBlend;
            target.rolloffMode = template.rolloffMode;
            target.minDistance = template.minDistance;
            target.maxDistance = template.maxDistance;
            target.dopplerLevel = 0f;
        }

        target.transform.position = enemy.Transform.position + new Vector3(sound.OffsetX, sound.OffsetY, 0f);
        target.pitch = sound.Pitch;
        target.PlayOneShot(clip, sound.Volume);
    }
}
