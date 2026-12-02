using System.Collections.Generic;
using SilksongCoop.Game.Players.Visuals;
using SilksongCoop.Net;
using SilksongCoop.Session;
using UnityEngine;

namespace SilksongCoop.Game.Players.Sounds;

/// <summary>
/// Lado del que juega: cada tick junta los sonidos sueltos de Hornet (<see cref="SoundCapture"/>), lee sus fuentes y las
/// de lo suyo para ver qué empieza, cambia o para de sonar con <c>Play()</c>, y lo manda a los de su sala.
/// </summary>
internal sealed class LocalSounds {
    public const MessageType SoundsMessage = (MessageType) 52;

    /// <summary>Cambio de volumen o tono de una fuente que ya suena a partir del cual se avisa.</summary>
    private const float ChangeThreshold = 0.05f;

    /// <summary>Ticks tras un sonido suelto en una fuente en los que su <c>isPlaying</c> no dice que suene su clip.</summary>
    private const uint ShotWindowTicks = 120;

    /// <summary>Lo último capturado (para el diagnóstico).</summary>
    private const int RecentCount = 60;

    private sealed class SourceState {
        public ushort Id;
        public bool Playing;
        public AudioClip Clip;
        public float Volume;
        public float Pitch;
        public uint SeenTick;
        public uint LastShotTick;
        public bool HasShot;
    }

    private readonly Dictionary<AudioSource, SourceState> _sources = new();
    private readonly List<AudioSource> _scratch = new();
    private readonly List<AudioSource> _gone = new();
    private readonly List<SoundEvent> _events = new();
    private readonly Queue<string> _recent = new();
    private ushort _nextId = 1;

    /// <summary>Totales por camino: suelto de Hornet, suelto de lo suyo, suelto por contexto, fuente que empieza o para.</summary>
    public long ShotsHero, ShotsOwned, ShotsContext, Starts, Stops, Messages;

    public static void RegisterRoutes() => MessageRoutes.Register(SoundsMessage, Route.SameScene, ReliableChannel.Combat);

    public void Reset() {
        _sources.Clear();
        SoundCapture.Clear();
    }

    /// <summary>Llamar una vez por tick con Hornet local: junta lo que sonó y lo envía.</summary>
    public void Collect(GameSession session, Transform hero, uint tick, ushort sceneHash) {
        _events.Clear();
        var heroPosition = hero.position;
        foreach (var shot in SoundCapture.Pending) {
            if (shot.Source == null) {
                continue;
            }

            switch (shot.Way) {
                case SoundCapture.WayHero:
                    ShotsHero++;
                    break;
                case SoundCapture.WayOwned:
                    ShotsOwned++;
                    break;
                default:
                    ShotsContext++;
                    break;
            }

            var state = StateOf(shot.Source);
            state.LastShotTick = tick;
            state.HasShot = true;
            var e = new SoundEvent {
                Kind = SoundEventKind.Shot,
                Clip = VisualHash.Of(shot.Clip.name),
                Volume = shot.Source.volume * shot.VolumeScale,
                Pitch = shot.Source.pitch
            };
            Describe(ref e, shot.Source, hero, heroPosition);
            _events.Add(e);
            Remember($"{tick} suelto {WayName(shot.Way)} {shot.Clip.name} en {SourceName(shot.Source, hero)} " +
                     $"vol={e.Volume:0.00} tono={e.Pitch:0.00} 2d3d={shot.Source.spatialBlend:0.0}");
        }

        SoundCapture.Pending.Clear();

        Poll(hero, hero, heroPosition, tick);
        foreach (var owned in HeroOwnership.Owned) {
            if (owned.GameObject != null && owned.GameObject.activeInHierarchy && !HeroOwnership.IsDormant(owned)) {
                Poll(owned.Transform, hero, heroPosition, tick);
            }
        }

        // Fuentes que ya no están (se apagaron o se destruyeron): si sonaban, paran
        _gone.Clear();
        foreach (var pair in _sources) {
            if (pair.Value.SeenTick != tick) {
                _gone.Add(pair.Key);
            }
        }

        foreach (var source in _gone) {
            var state = _sources[source];
            if (state.Playing) {
                Stops++;
                _events.Add(new SoundEvent { Kind = SoundEventKind.Stop, Id = state.Id });
                Remember($"{tick} para (se fue) {(state.Clip != null ? state.Clip.name : "?")}");
            }

            _sources.Remove(source);
        }

        Send(session, tick, sceneHash);
    }

    private SourceState StateOf(AudioSource source) {
        if (!_sources.TryGetValue(source, out var state)) {
            state = new SourceState { Id = _nextId++ };
            if (_nextId == 0) {
                _nextId = 1;
            }

            _sources[source] = state;
        }

        return state;
    }

    private void Poll(Transform root, Transform hero, Vector3 heroPosition, uint tick) {
        root.GetComponentsInChildren(false, _scratch);
        foreach (var source in _scratch) {
            if (source == null || !source.enabled) {
                continue;
            }

            var state = StateOf(source);
            state.SeenTick = tick;
            var playing = source.isPlaying && source.clip != null;
            // Un sonido suelto pone isPlaying aunque su clip no suene: entonces solo cuenta si el clip avanza
            if (playing && !state.Playing && state.HasShot && tick - state.LastShotTick < ShotWindowTicks && source.time <= 0f) {
                playing = false;
            }

            if (playing && (!state.Playing || state.Clip != source.clip)) {
                Starts++;
                var e = new SoundEvent {
                    Kind = SoundEventKind.Start,
                    Id = state.Id,
                    Clip = VisualHash.Of(source.clip.name),
                    Volume = source.volume,
                    Pitch = source.pitch,
                    Time = source.time,
                    Loop = source.loop
                };
                Describe(ref e, source, hero, heroPosition);
                _events.Add(e);
                Remember($"{tick} empieza {source.clip.name} en {SourceName(source, hero)} bucle={source.loop} " +
                         $"t={source.time:0.00} vol={source.volume:0.00} tono={source.pitch:0.00} 2d3d={source.spatialBlend:0.0}");
            } else if (!playing && state.Playing) {
                Stops++;
                _events.Add(new SoundEvent { Kind = SoundEventKind.Stop, Id = state.Id });
                Remember($"{tick} para {(state.Clip != null ? state.Clip.name : "?")} en {SourceName(source, hero)}");
            } else if (playing && (Mathf.Abs(source.volume - state.Volume) > ChangeThreshold ||
                                   Mathf.Abs(source.pitch - state.Pitch) > ChangeThreshold)) {
                _events.Add(new SoundEvent {
                    Kind = SoundEventKind.Change, Id = state.Id, Volume = source.volume, Pitch = source.pitch
                });
                Remember($"{tick} cambia {source.clip.name} vol={source.volume:0.00} tono={source.pitch:0.00}");
            }

            state.Playing = playing;
            state.Clip = playing ? source.clip : null;
            if (playing) {
                state.Volume = source.volume;
                state.Pitch = source.pitch;
            }
        }
    }

    /// <summary>De qué fuente sale (ruta en Hornet o nombre del objeto) y dónde suena respecto a ella.</summary>
    private static void Describe(ref SoundEvent e, AudioSource source, Transform hero, Vector3 heroPosition) {
        var t = source.transform;
        if (HeroOwnership.IsUnderHero(t)) {
            e.SourceKind = SoundSourceKind.HeroPath;
            e.Source = VisualHash.Of(VisualAssets.PathOf(t, hero));
            return;
        }

        e.SourceKind = SoundSourceKind.Prefab;
        e.Source = VisualHash.Of(HeroOwnership.StripClone(t.name));
        var offset = t.position - heroPosition;
        e.OffsetX = offset.x;
        e.OffsetY = offset.y;
    }

    private void Send(GameSession session, uint tick, ushort sceneHash) {
        if (_events.Count == 0 || session == null || !session.CanSend) {
            return;
        }

        var maxPerMessage = (NetConstants.MaxMessageSize - 16) / SoundFrame.MaxEventSize;
        for (var start = 0; start < _events.Count; start += maxPerMessage) {
            var count = Mathf.Min(maxPerMessage, Mathf.Min(SoundFrame.MaxEvents, _events.Count - start));
            var writer = session.Begin(SoundsMessage);
            SoundFrame.Write(writer, tick, sceneHash, _events, start, count);
            session.End();
            Messages++;
        }
    }

    private static string WayName(byte way) => way switch {
        SoundCapture.WayHero => "hornet",
        SoundCapture.WayOwned => "suyo",
        _ => "contexto"
    };

    private static string SourceName(AudioSource source, Transform hero) {
        var t = source.transform;
        if (HeroOwnership.IsUnderHero(t)) {
            return "hornet/" + VisualAssets.PathOf(t, hero);
        }

        var root = HeroOwnership.RootOf(t);
        return root != null ? "creado:" + HeroOwnership.StripClone(root.name) : "pool:" + HeroOwnership.StripClone(t.name);
    }

    private void Remember(string line) {
        _recent.Enqueue(line);
        while (_recent.Count > RecentCount) {
            _recent.Dequeue();
        }
    }

    public string Describe() =>
        $"sueltos hornet={ShotsHero} suyos={ShotsOwned} contexto={ShotsContext} empiezan={Starts} paran={Stops} " +
        $"mensajes={Messages}\n" + string.Join("\n", _recent);
}
