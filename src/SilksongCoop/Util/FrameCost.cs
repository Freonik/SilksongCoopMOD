using System;
using System.Diagnostics;
using System.Text;

namespace SilksongCoop.Util;

/// <summary>
/// Cuánto tarda el mod en cada frame, por partes. Sirve para saber si un tirón es del mod o del PC: si una parte del mod
/// pasa de <see cref="SlowFrameMs"/> en un frame, queda en el registro con el desglose (como mucho cada 10 s). Medir
/// cuesta unas decenas de nanosegundos por parte.
/// </summary>
internal static class FrameCost {
    public enum Part {
        /// <summary>Lo del Update del mod (mundo, progreso compartido, menús, reconexión).</summary>
        Update,
        Room,
        LocalState,
        Network,
        PlayersEnemies,
        Revive,
        Hud,
        Features,
        Count
    }

    private static readonly string[] Names = {
        "mundo y menús", "objetos de la sala", "estado propio", "red", "jugadores y enemigos", "revivir y sombras", "HUD",
        "funciones"
    };

    private const int Parts = (int) Part.Count;

    /// <summary>Frame del mod que ya cuenta como tirón.</summary>
    private const double SlowFrameMs = 15.0;

    private const float SlowWarnInterval = 10f;

    private static readonly double MsPerTick = 1000.0 / Stopwatch.Frequency;
    private static readonly long[] Frame = new long[Parts];
    private static readonly long[] Total = new long[Parts];
    private static readonly long[] Worst = new long[Parts];
    private static long _mark;
    private static long _worstFrame;

    /// <summary>
    /// El peor frame con el juego a la vista (sin la pantalla a negro) y de qué se compuso: los tirones que se notan. El
    /// texto se arma solo cuando hay un peor frame nuevo (pocas veces por tramo).
    /// </summary>
    private static long _worstVisible;

    private static string _worstVisibleWhat = string.Empty;
    private static int _frames;
    private static int _slowFrames;
    private static float _nextSlowWarn;

    /// <summary>Recolecciones de basura contadas al cerrar el frame anterior (para decir si un tirón fue una).</summary>
    private static int _lastCollections;

    /// <summary>Lo que tardó el mod en el último cuadro medido (para la línea de «Tirón» del registro).</summary>
    public static double LastFrameMs { get; private set; }

    /// <summary>La parte que más tardó en el último cuadro medido.</summary>
    public static string LastWorstPart { get; private set; } = string.Empty;

    /// <summary>
    /// Lo que lleva el mod en este cuadro hasta ahora (llamar desde su Update o LateUpdate). Lo que puede esperar sin
    /// perder nada (comparar un dato, empezar un guardado, un parche) lo mira antes de empezar: dos cosas de 2–3 ms en el
    /// mismo cuadro pasaban de 5.
    /// </summary>
    public static double SpentMs {
        get {
            var ticks = Stopwatch.GetTimestamp() - _mark;
            for (var i = 0; i < Parts; i++) {
                ticks += Frame[i];
            }

            return ticks * MsPerTick;
        }
    }

    /// <summary>Lo que puede esperar empieza solo si el mod lleva esto o menos en el cuadro.</summary>
    public const double DeferrableStartMs = 2.0;

    /// <summary>Empieza a contar (al principio del Update o del LateUpdate del mod).</summary>
    public static void Start() => _mark = Stopwatch.GetTimestamp();

    /// <summary>Lo que pasó desde la marca anterior es de esa parte.</summary>
    public static void Lap(Part part) {
        var now = Stopwatch.GetTimestamp();
        Frame[(int) part] += now - _mark;
        _mark = now;
    }

    /// <summary>Una llamada que ya cuenta como lenta para <see cref="Probe"/>.</summary>
    private const double SlowCallMs = 5.0;

    private const float SlowCallInterval = 120f;

    /// <summary>Una llamada que entra en el desglose del aviso de tirón de su frame.</summary>
    private const double FrameCallMs = 2.0;

    /// <summary>Las llamadas de este frame que pasaron de <see cref="FrameCallMs"/> (el aviso de tirón dice cuáles).</summary>
    private static readonly StringBuilder FrameCalls = new();
    private static readonly System.Collections.Generic.Dictionary<string, float> NextSlowCall = new();

    /// <summary>Marca para <see cref="Probe"/>.</summary>
    public static long Now => Stopwatch.GetTimestamp();

    /// <summary>
    /// Si una sola llamada tardó más de <see cref="SlowCallMs"/> desde <paramref name="since"/>, lo dice con su nombre
    /// (como mucho cada 2 min por llamada): el desglose por partes dice dónde, esto dice qué.
    /// </summary>
    public static void Probe(string name, long since) {
        var ms = (Stopwatch.GetTimestamp() - since) * MsPerTick;
        if (ms >= FrameCallMs) {
            FrameCalls.Append(FrameCalls.Length > 0 ? ", " : string.Empty).Append($"{name} {ms:0.0}");
        }

        if (ms < SlowCallMs) {
            return;
        }

        CountSlow(name, ms);

        var now = UnityEngine.Time.unscaledTime;
        if (NextSlowCall.TryGetValue(name, out var next) && now < next) {
            return;
        }

        NextSlowCall[name] = now + SlowCallInterval;
        Log.Info($"Lento: {name} tardó {ms:0.0} ms en un cuadro");
    }

    /// <summary>
    /// Para el diagnóstico: cuántas veces pasó de <see cref="SlowCallMs"/> cada llamada y su peor vez, sin el límite del
    /// registro. Con la pantalla a negro (cargando, cambiando de sala) va aparte: ahí un cuadro largo no se ve.
    /// </summary>
    /// <summary>Los últimos desgloses de cuadros de red lentos (para «modperf»).</summary>
    private static readonly System.Collections.Generic.Queue<string> NetworkNotes = new();

    public static void NoteNetwork(string note) {
        if (Hidden()) {
            note += " (a negro)";
        }

        NetworkNotes.Enqueue(note);
        while (NetworkNotes.Count > 6) {
            NetworkNotes.Dequeue();
        }
    }

    public static void CountSlow(string name, double ms) {
        var key = Hidden() ? name + " (a negro)" : name;
        // Una recolección de basura en este cuadro: el tiempo puede ser de ella y no de esta llamada
        if (GC.CollectionCount(0) != _lastCollections) {
            key += " (con GC)";
        }

        SlowCounts.TryGetValue(key, out var seen);
        SlowCounts[key] = (seen.Count + 1, Math.Max(seen.WorstMs, ms));
    }

    private static int _hiddenFrame = -1;
    private static bool _hidden;

    /// <summary>Si la pantalla está a negro en este cuadro (carga o cambio de sala).</summary>
    private static bool Hidden() {
        var frame = UnityEngine.Time.frameCount;
        if (frame != _hiddenFrame) {
            _hiddenFrame = frame;
            var gm = GameManager.instance;
            _hidden = gm != null && (gm.IsInSceneTransition || gm.GameState == GlobalEnums.GameState.LOADING);
        }

        return _hidden;
    }

    /// <summary>Un paso de una cadena de llamadas: <see cref="Probe"/> desde <paramref name="since"/> y la marca del siguiente.</summary>
    public static long Step(string name, long since) {
        Probe(name, since);
        return Stopwatch.GetTimestamp();
    }

    /// <summary>Al final del frame del mod: suma lo de este frame y avisa si fue un tirón.</summary>
    public static void EndFrame() {
        long sum = 0;
        for (var i = 0; i < Parts; i++) {
            sum += Frame[i];
        }

        LastFrameMs = sum * MsPerTick;
        var worstPart = 0;
        for (var i = 1; i < Parts; i++) {
            if (Frame[i] > Frame[worstPart]) {
                worstPart = i;
            }
        }

        LastWorstPart = Names[worstPart];
        // Una recolección de basura para el juego entero y cae en la parte del mod que estaba corriendo: se dice, porque
        // entonces el tirón no es de esa parte sino de lo que reserva memoria
        var collections = GC.CollectionCount(0);
        var collected = collections != _lastCollections;
        _lastCollections = collections;
        if (sum * MsPerTick > SlowFrameMs) {
            _slowFrames++;
            if (UnityEngine.Time.unscaledTime >= _nextSlowWarn) {
                _nextSlowWarn = UnityEngine.Time.unscaledTime + SlowWarnInterval;
                Log.Warn($"El mod tardó {sum * MsPerTick:0} ms en un frame: {Breakdown(Frame, 1)}" +
                         (FrameCalls.Length > 0 ? $" ({FrameCalls})" : string.Empty) +
                         (collected ? " (con una recolección de basura en este frame)" : string.Empty));
            }
        }

        if (sum > _worstVisible && !Hidden()) {
            _worstVisible = sum;
            _worstVisibleWhat = Breakdown(Frame, 1) + (FrameCalls.Length > 0 ? $"; {FrameCalls}" : string.Empty) +
                                (collected ? "; con GC" : string.Empty);
        }

        FrameCalls.Clear();

        _worstFrame = Math.Max(_worstFrame, sum);
        for (var i = 0; i < Parts; i++) {
            Total[i] += Frame[i];
            Worst[i] = Math.Max(Worst[i], Frame[i]);
            Frame[i] = 0;
        }

        _frames++;
    }

    private static string Breakdown(long[] ticks, int frames) {
        var text = new StringBuilder();
        for (var i = 0; i < Parts; i++) {
            var ms = ticks[i] * MsPerTick / Math.Max(1, frames);
            if (ms >= 0.05) {
                text.Append(text.Length > 0 ? ", " : string.Empty).Append($"{Names[i]} {ms:0.0}");
            }
        }

        return text.Length > 0 ? text.ToString() : "nada que destaque";
    }

    private static readonly System.Collections.Generic.Dictionary<string, (int Count, double WorstMs)> SlowCounts = new();

    /// <summary>Media y peor frame de cada parte desde la última vez, y vuelve a empezar (para el diagnóstico).</summary>
    public static string DescribeAndReset() {
        long total = 0;
        foreach (var ticks in Total) {
            total += ticks;
        }

        var text = new StringBuilder();
        text.Append($"frames={_frames} medio={total * MsPerTick / Math.Max(1, _frames):0.00} ms peor={_worstFrame * MsPerTick:0.0} ms " +
                    $"tirones del mod(>{SlowFrameMs:0} ms)={_slowFrames} peor a la vista={_worstVisible * MsPerTick:0.0} ms " +
                    $"({_worstVisibleWhat}) |");
        for (var i = 0; i < Parts; i++) {
            text.Append($" {Names[i]}={Total[i] * MsPerTick / Math.Max(1, _frames):0.00}/{Worst[i] * MsPerTick:0.0}");
        }

        if (SlowCounts.Count > 0) {
            text.Append(" | llamadas lentas:");
            var slow = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, (int Count, double WorstMs)>>(SlowCounts);
            slow.Sort((a, b) => b.Value.WorstMs.CompareTo(a.Value.WorstMs));
            foreach (var pair in slow) {
                text.Append($" {pair.Key} x{pair.Value.Count} máx {pair.Value.WorstMs:0.0};");
            }

            SlowCounts.Clear();
        }

        if (NetworkNotes.Count > 0) {
            text.Append(" | red lenta: ").Append(string.Join("; ", NetworkNotes));
            NetworkNotes.Clear();
        }

        Array.Clear(Total, 0, Parts);
        Array.Clear(Worst, 0, Parts);
        _worstFrame = 0;
        _worstVisible = 0;
        _worstVisibleWhat = string.Empty;
        _frames = 0;
        _slowFrames = 0;
        return text.ToString();
    }
}
