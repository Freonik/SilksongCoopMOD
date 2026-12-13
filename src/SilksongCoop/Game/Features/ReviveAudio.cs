using System;
using System.Collections.Generic;
using System.Linq;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Volumen de revivir, solo en este PC. Revivir es hacer bind junto al caído, así que el juego ya pone su sonido (el del
/// atar de Hornet) a quien revive, y el espejo del compañero se lo hace oír al caído. Al 100 % suena solo eso. Por encima
/// se suman copias de los mismos clips del juego (<c>hornet_bind_pt_1</c> al empezar el bind junto a un caído y
/// <c>hornet_bind_pt_2</c> al levantarse), para quien revive y para el caído: hasta 3 fuentes más (400 %). Si el bind se
/// corta, las copias se apagan con un desvanecimiento. Las fuentes son 2D y salen por el grupo de efectos del héroe, así
/// que el volumen de efectos del juego también cuenta.
/// </summary>
internal static class ReviveAudio {
    /// <summary>Pasos del ajuste de volumen (en %). 100 = el sonido del juego sin nada añadido.</summary>
    public static readonly int[] VolumeSteps = { 100, 150, 200, 300, 400 };

    private const string StartClipName = "hornet_bind_pt_1";
    private const string EndClipName = "hornet_bind_pt_2";
    private const int MaxSources = 3;

    /// <summary>Tiempo del desvanecimiento al cortarse.</summary>
    private const float FadeSeconds = 0.3f;

    /// <summary>La segunda parte solo suena si hace menos de esto que sonaba la carga (el banco también levanta, sin bind).</summary>
    private const float DoneWindow = 2f;

    private static AudioClip _start;
    private static AudioClip _end;
    private static bool _searched;
    private static GameObject _root;
    private static Driver _driver;
    private static readonly List<AudioSource> Sources = new();

    /// <summary>Si la carga debe sonar ahora (lo que se pidió en la última llamada a <see cref="Set"/>).</summary>
    private static bool _wanted;

    /// <summary>
    /// Hasta cuándo suena el final: mientras, no vuelve la carga. Quien levantó sigue un momento en el bind junto a un
    /// compañero que aquí aún figura caído, y la carga reemplazaba al final en las mismas fuentes en el mismo cuadro.
    /// </summary>
    private static float _endUntil = -1f;

    private static float _fade = 1f;
    private static float _lastActive = -100f;

    /// <summary>Si la carga suena ahora (con desvanecimiento incluido).</summary>
    public static bool Playing => Sources.Any(s => s != null && s.isPlaying);

    /// <summary>El paso de volumen más cercano al valor (para un archivo editado a mano).</summary>
    public static int SnapVolume(int value) {
        var best = VolumeSteps[0];
        foreach (var step in VolumeSteps) {
            if (Math.Abs(step - value) < Math.Abs(best - value)) {
                best = step;
            }
        }

        return best;
    }

    /// <summary>Pasa al siguiente paso de volumen y lo guarda.</summary>
    public static void NextVolume() {
        var index = Array.IndexOf(VolumeSteps, SnapVolume(Settings.Current.ReviveVolume));
        SetVolume(VolumeSteps[(index + 1) % VolumeSteps.Length]);
    }

    public static void SetVolume(int percent) {
        Settings.Current.ReviveVolume = SnapVolume(percent);
        Settings.Save();
        // Si suena ahora, el cambio se oye al momento
        if (_wanted) {
            Stop(true);
            Start();
        }
    }

    /// <summary>
    /// Pide que la carga suene (true) o se apague (false). Se llama cada frame mientras haya un revivir en marcha; solo
    /// actúa al cambiar.
    /// </summary>
    public static void Set(bool wanted) {
        if (wanted == _wanted || wanted && Time.unscaledTime < _endUntil) {
            return;
        }

        _wanted = wanted;
        if (wanted) {
            Start();
        } else {
            Stop(false);
        }
    }

    /// <summary>Empieza la carga (también para las pruebas).</summary>
    public static void Start() {
        try {
            _wanted = true;
            if (!Prepare(out var volume) || volume <= 0f) {
                return;
            }

            var count = Math.Min(MaxSources, Mathf.CeilToInt(volume));
            EnsureSources(count);
            _fade = 1f;
            for (var i = 0; i < Sources.Count; i++) {
                var source = Sources[i];
                if (i >= count) {
                    source.Stop();
                    continue;
                }

                source.clip = _start;
                source.loop = false;
                source.volume = volume / count;
                source.Play();
            }

            _lastActive = Time.unscaledTime;
            Log.Info($"Sonido de revivir: carga ({volume * 100f:0} %, {count} fuentes)");
        } catch (Exception e) {
            Log.Error("Al empezar el sonido de revivir", e);
        }
    }

    /// <summary>Apaga la carga con un desvanecimiento corto (o al momento).</summary>
    public static void Stop(bool immediately) {
        try {
            _wanted = false;
            if (!Playing) {
                return;
            }

            _lastActive = Time.unscaledTime;
            if (immediately) {
                foreach (var source in Sources) {
                    if (source != null) {
                        source.Stop();
                    }
                }

                return;
            }

            _driver?.BeginFade();
            Log.Info("Sonido de revivir: se corta");
        } catch (Exception e) {
            Log.Error("Al cortar el sonido de revivir", e);
        }
    }

    /// <summary>
    /// Se completó el revivir: suena la segunda parte, si hace un momento sonaba la carga (si no, fue el banco o una
    /// captura y no hubo bind).
    /// </summary>
    public static void Done() {
        try {
            var wasActive = _wanted || Time.unscaledTime - _lastActive < DoneWindow;
            Stop(true);
            if (wasActive) {
                PlayEnd();
                _endUntil = Time.unscaledTime + (_end != null ? _end.length : 1f);
            }
        } catch (Exception e) {
            Log.Error("Al terminar el sonido de revivir", e);
        }
    }

    /// <summary>Suena la segunda parte (también para las pruebas).</summary>
    public static void PlayEnd() {
        try {
            if (!Prepare(out var volume) || volume <= 0f) {
                return;
            }

            var count = Math.Min(MaxSources, Mathf.CeilToInt(volume));
            EnsureSources(count);
            for (var i = 0; i < count; i++) {
                var source = Sources[i];
                source.Stop();
                source.loop = false;
                source.clip = _end;
                source.volume = volume / count;
                source.Play();
            }

            Log.Info($"Sonido de revivir: final ({volume * 100f:0} %, {count} fuentes)");
        } catch (Exception e) {
            Log.Error("Al sonar el final de revivir", e);
        }
    }

    /// <summary>Resumen para el registro de pruebas.</summary>
    public static string Describe() {
        FindClips();
        return $"volumen={Settings.Current.ReviveVolume} % inicio={(_start != null ? _start.length.ToString("0.00") + " s" : "no")} " +
               $"final={(_end != null ? _end.length.ToString("0.00") + " s" : "no")} fuentes={Sources.Count(s => s != null)} " +
               $"sonando={Playing} pedido={_wanted} grupo={MixerGroupName()}";
    }

    /// <summary>Lo que se suma al sonido del juego (0 a 3: el 100 % no añade nada).</summary>
    private static float Extra => Mathf.Clamp(Settings.Current.ReviveVolume - 100, 0, MaxSources * 100) / 100f;

    /// <summary>Clips y volumen añadido listos (false: no hay clips; el volumen añadido sale en 0..3).</summary>
    private static bool Prepare(out float volume) {
        volume = Extra;
        FindClips();
        return _start != null && _end != null;
    }

    /// <summary>Con la pantalla a negro, al cargar una sala: así la búsqueda (~5 ms) no cae en el cuadro en que se revive.</summary>
    public static void WarmClips() => FindClips();

    /// <summary>Busca los clips una sola vez (cargan con el héroe: antes de tenerlo no se da la búsqueda por hecha).</summary>
    private static void FindClips() {
        if (_searched || HeroController.instance == null) {
            return;
        }

        _searched = true;
        foreach (var clip in Resources.FindObjectsOfTypeAll<AudioClip>()) {
            if (clip == null) {
                continue;
            }

            if (_start == null && string.Equals(clip.name, StartClipName, StringComparison.OrdinalIgnoreCase)) {
                _start = clip;
            } else if (_end == null && string.Equals(clip.name, EndClipName, StringComparison.OrdinalIgnoreCase)) {
                _end = clip;
            }
        }

        if (_start == null || _end == null) {
            Log.Warn($"Sonido de revivir: no están los clips del juego ({StartClipName}: {(_start != null ? "sí" : "no")}, " +
                     $"{EndClipName}: {(_end != null ? "sí" : "no")}); revivir seguirá sin sonido");
        } else {
            Log.Info($"Sonido de revivir: clips encontrados ({_start.length:0.00} s y {_end.length:0.00} s)");
        }
    }

    private static void EnsureSources(int count) {
        if (_root == null) {
            _root = new GameObject("SilksongCoop sonido de revivir");
            UnityEngine.Object.DontDestroyOnLoad(_root);
            _driver = _root.AddComponent<Driver>();
            Sources.Clear();
        }

        var group = MixerGroup();
        while (Sources.Count < count) {
            var source = _root.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.spatialBlend = 0f;
            source.dopplerLevel = 0f;
            Sources.Add(source);
        }

        foreach (var source in Sources) {
            source.outputAudioMixerGroup = group;
        }
    }

    /// <summary>El grupo de mezcla de efectos del héroe (null si no se encuentra: suena sin grupo).</summary>
    private static UnityEngine.Audio.AudioMixerGroup MixerGroup() {
        var hero = HeroController.instance;
        if (hero == null) {
            return null;
        }

        foreach (var source in hero.GetComponentsInChildren<AudioSource>(true)) {
            if (source.outputAudioMixerGroup != null) {
                return source.outputAudioMixerGroup;
            }
        }

        return null;
    }

    private static string MixerGroupName() => MixerGroup()?.name ?? "-";

    /// <summary>Hace el desvanecimiento (necesita un Update; vive en el mismo objeto que las fuentes).</summary>
    private sealed class Driver : MonoBehaviour {
        private bool _fading;

        public void BeginFade() {
            _fading = true;
            _fade = 1f;
        }

        private void Update() {
            if (!_fading) {
                return;
            }

            if (_wanted) {
                // Se volvió a pedir antes de acabar: Start ya puso el volumen de nuevo
                _fading = false;
                return;
            }

            _fade -= Time.unscaledDeltaTime / FadeSeconds;
            var volume = Extra;
            var count = Math.Max(1, Math.Min(MaxSources, Mathf.CeilToInt(volume)));
            foreach (var source in Sources) {
                if (source == null || !source.isPlaying) {
                    continue;
                }

                if (_fade <= 0f) {
                    source.Stop();
                } else {
                    source.volume = volume / count * _fade;
                }
            }

            if (_fade <= 0f) {
                _fading = false;
            }
        }
    }
}
