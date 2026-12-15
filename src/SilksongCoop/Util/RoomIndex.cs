using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SilksongCoop.Util;

/// <summary>
/// Los componentes de la sala que buscan los sistemas del mod, apuntados en un solo recorrido de la sala que se reparte en
/// varios cuadros. Cada <c>FindObjectsByType</c> recorre todos los componentes cargados y cuesta de 7 a 10 ms aunque
/// busque un tipo raro; con unas 40 búsquedas al entrar en una sala y algunas cada minuto, el juego perdía cuadros. Aquí la
/// sala (sus escenas cargadas y la que no se descarga) se recorre una vez, como mucho <see cref="BudgetMs"/> por cuadro, y
/// cada sistema lee la lista de su tipo.
/// <para>
/// El recorrido va por el mismo calendario que <see cref="ScanSchedule"/>: pronto al cargar una escena y luego cada
/// minuto. Lo publicado no cambia hasta que termina el siguiente recorrido, que lo cambia entero de una vez al empezar un
/// cuadro (nunca mientras un sistema recorre una lista). Lo que se crea entre dos recorridos aparece en el siguiente; quien
/// necesita algo antes pide <see cref="Soon"/>. Lo destruido sigue en la lista hasta el siguiente recorrido: quien la lee
/// comprueba <c>null</c>, como con <c>FindObjectsByType</c>.
/// </para>
/// <para>
/// El orden es el de <c>GetComponentsInChildren</c> en cada raíz, raíz a raíz y escena a escena (en el orden de
/// <c>SceneManager</c>), y la escena que no se descarga al final: el mismo en todos los PC que tienen la misma sala.
/// </para>
/// </summary>
internal static class RoomIndex {
    /// <summary>Lo que puede tardar el recorrido en un cuadro.</summary>
    public const double BudgetMs = 1.5;

    /// <summary>Esperas tras cargar una escena: el primer recorrido y los siguientes (como <see cref="ScanSchedule"/>).</summary>
    private static readonly float[] Delays = { 0.5f, 1.5f, 3f, 5f };

    /// <summary>Después, un recorrido por minuto por lo que se crea más tarde.</summary>
    private const float SteadySeconds = 60f;

    /// <summary>Lo mínimo entre dos recorridos pedidos con <see cref="Soon"/>, para que nadie lo tenga recorriendo sin parar.</summary>
    private const float MinGapSeconds = 1f;

    /// <summary>Sin que nadie pregunte en este tiempo (fuera de partida), no se recorre nada.</summary>
    private const float IdleSeconds = 3f;

    private abstract class Bucket {
        public Type Type;

        /// <summary>Se apuntó con un recorrido a medias: ese recorrido no lo vio entero y no se publica hasta el siguiente.</summary>
        public bool Pending;

        /// <summary>Lo publicado viene de un recorrido entero de la sala actual.</summary>
        public bool Ready;

        /// <summary>Búsqueda directa para quien no puede esperar al índice (ver <see cref="AllNow"/>) y de qué carga es.</summary>
        public readonly List<Component> Fallback = new();

        public int FallbackLoad = -1;

        /// <summary>Lo vio en un objeto del recorrido en marcha.</summary>
        public abstract void Add(Component component);

        /// <summary>Tipos que no son de script (como <c>Animator</c>): se piden objeto a objeto.</summary>
        public abstract void CollectNative(GameObject go);

        public abstract void BeginBuild();

        public abstract void Publish();

        public abstract void ClearPublished();

        public abstract int PublishedCount { get; }

        public abstract IEnumerable<Component> PublishedItems { get; }

        /// <summary>Lo publicado visto como componentes (para los tipos que solo se conocen en ejecución).</summary>
        public abstract IReadOnlyList<Component> View { get; }
    }

    /// <summary>Lo que devuelve <c>GetComponents</c> de un tipo que no es de script, objeto a objeto (se reutiliza).</summary>
    private static readonly List<Component> NativeFound = new(4);

    private sealed class Bucket<T> : Bucket where T : Component {
        public List<T> Building = new();
        public List<T> Published = new();
        public override void Add(Component component) => Building.Add((T) component);

        public override void CollectNative(GameObject go) {
            go.GetComponents(Type, NativeFound);
            foreach (var component in NativeFound) {
                Building.Add((T) component);
            }

            NativeFound.Clear();
        }

        public override void BeginBuild() => Building.Clear();

        public override void Publish() {
            (Published, Building) = (Building, Published);
            Building.Clear();
        }

        public override void ClearPublished() => Published.Clear();

        public override int PublishedCount => Published.Count;

        public override IEnumerable<Component> PublishedItems => Published;

        public override IReadOnlyList<Component> View => Published;
    }

    private static readonly Dictionary<Type, Bucket> ByType = new();
    private static readonly List<Bucket> Buckets = new();

    /// <summary>Los tipos que no son de script, salvo <c>Transform</c> (que se apunta al pasar por cada objeto).</summary>
    private static readonly List<Bucket> NativeBuckets = new();

    private static Bucket _transforms;

    /// <summary>Para cada tipo de script visto, en qué listas va (vacío si en ninguna).</summary>
    private static readonly Dictionary<Type, Bucket[]> Routes = new();

    private static readonly Bucket[] NoBuckets = Array.Empty<Bucket>();

    // Recorrido en marcha
    private static readonly List<Scene> Scenes = new();
    private static readonly List<GameObject> Roots = new(256);
    private static readonly List<Transform> Stack = new(1024);
    private static readonly List<MonoBehaviour> Behaviours = new(32);
    private static bool _crawling;
    private static int _sceneIndex;
    private static int _rootIndex;
    private static int _crawlObjects;
    private static int _crawlFrames;
    private static long _crawlTicks;
    private static double _crawlWorstMs;

    // Calendario
    private static int _step;
    private static float _next = float.MaxValue;
    private static float _lastFinish = -100f;
    private static float _lastAsked = -100f;
    private static bool _reportNext;

    /// <summary>La escena que no se descarga (la del mod): también se recorre.</summary>
    private static Scene _persistent;

    private static readonly double TicksPerMs = Stopwatch.Frequency / 1000.0;

    /// <summary>Recorridos terminados desde que arrancó el juego: cambia cada vez que lo publicado cambia.</summary>
    public static int Generation { get; private set; }

    /// <summary>Lo publicado es de la sala actual (ya terminó un recorrido desde la última carga de sala).</summary>
    public static bool Ready { get; private set; }

    static RoomIndex() {
        SceneManager.sceneLoaded += OnSceneLoaded;
        SceneManager.sceneUnloaded += _ => Soon();
    }

    /// <summary>La escena que no se descarga, de un objeto que vive en ella (el del mod).</summary>
    public static void SetPersistent(GameObject persistent) {
        _persistent = persistent != null ? persistent.scene : default;
    }

    /// <summary>
    /// Que se apunte ese tipo desde el próximo recorrido. Conviene llamarlo al arrancar: un tipo que se pide por primera
    /// vez en una sala no está hasta el recorrido siguiente.
    /// </summary>
    public static void Track<T>() where T : Component => BucketOf<T>();

    /// <summary>Lo mismo para un tipo que solo se conoce en ejecución (de otro ensamblado o buscado por nombre).</summary>
    public static void Track(Type type) {
        if (type != null && typeof(Component).IsAssignableFrom(type)) {
            BucketOf(type);
        }
    }

    /// <summary>
    /// Todos los componentes de ese tipo en la sala, también los apagados (como <c>FindObjectsByType</c> con
    /// <c>Include</c>). La lista es la publicada: no se cambia ni se guarda, y vale hasta el siguiente cuadro.
    /// </summary>
    public static IReadOnlyList<T> All<T>() where T : Component {
        _lastAsked = Time.unscaledTime;
        return BucketOf<T>().Published;
    }

    /// <summary>
    /// Si la lista de ese tipo ya viene de un recorrido entero de esta sala. Un tipo apuntado tarde (con la sala ya
    /// recorrida) está vacío hasta el siguiente: quien no pueda tomar «vacío» por «no hay ninguno» espera a esto.
    /// </summary>
    public static bool IsReady<T>() where T : Component {
        _lastAsked = Time.unscaledTime;
        return BucketOf<T>().Ready;
    }

    /// <summary>Como <see cref="IsReady{T}"/>, para un tipo que solo se conoce en ejecución.</summary>
    public static bool IsReady(Type type) {
        _lastAsked = Time.unscaledTime;
        return BucketOf(type).Ready;
    }

    /// <summary>Lo que espera a que la lista de su tipo esté lista (ver <see cref="WhenReady"/>).</summary>
    private static readonly List<(Type Type, Action Action)> Waiting = new();

    /// <summary>Lo más que espera a la vez: si no, una sala que nunca acaba de recorrerse lo haría crecer sin fin.</summary>
    private const int MaxWaiting = 64;

    /// <summary>
    /// Hace <paramref name="action"/> en cuanto la lista de ese tipo esté lista: ya, si lo está. Para lo que puede esperar
    /// unos cuadros (mandar al que entra el estado de los aparatos de la sala) en vez de buscar en toda la escena de golpe,
    /// que con tres partes a la vez eran 13 ms al entrar los dos juntos en una sala. Quien lo pide vuelve a comprobar sus
    /// condiciones al hacerlo.
    /// </summary>
    public static void WhenReady(Type type, Action action) {
        if (type == null || action == null) {
            return;
        }

        if (IsReady(type)) {
            action();
            return;
        }

        if (Waiting.Count >= MaxWaiting) {
            Log.Warn($"Índice de sala: demasiadas cosas esperando la sala; se descarta la de {type.Name}");
            return;
        }

        Waiting.Add((type, action));
        Touch();
    }

    private static void RunWaiting() {
        for (var i = 0; i < Waiting.Count; i++) {
            var (type, action) = Waiting[i];
            if (!BucketOf(type).Ready) {
                continue;
            }

            Waiting.RemoveAt(i--);
            try {
                action();
            } catch (Exception e) {
                Log.Warn($"Índice de sala: lo que esperaba a {type.Name} falló ({e.GetType().Name}: {e.Message})");
            }
        }
    }

    /// <summary>Los de ese tipo en objetos activos (como <c>FindObjectsByType</c> sin los apagados), en <paramref name="into"/>.</summary>
    public static List<T> Active<T>(List<T> into) where T : Component {
        into.Clear();
        foreach (var component in All<T>()) {
            if (component != null && component.gameObject.activeInHierarchy) {
                into.Add(component);
            }
        }

        return into;
    }

    /// <summary>Todos los de un tipo que solo se conoce en ejecución, también los apagados.</summary>
    public static IReadOnlyList<Component> All(Type type) {
        _lastAsked = Time.unscaledTime;
        return BucketOf(type).View;
    }

    /// <summary>Los de un tipo que solo se conoce en ejecución, en objetos activos, en <paramref name="into"/>.</summary>
    public static List<Component> Active(Type type, List<Component> into) {
        into.Clear();
        foreach (var component in All(type)) {
            if (component != null && component.gameObject.activeInHierarchy) {
                into.Add(component);
            }
        }

        return into;
    }

    /// <summary>Escenas cargadas desde el arranque: la búsqueda directa de <see cref="AllNow"/> vale hasta la siguiente.</summary>
    private static int _loadCount;

    /// <summary>
    /// Para lo que llega por un mensaje o una acción y no se repite (el golpe a una plataforma, un capullo roto): todos los
    /// de ese tipo ya. Con el índice al día es <see cref="All(Type)"/>; justo tras cargar una escena, antes de que el índice
    /// la tenga, busca como antes con <c>FindObjectsByType</c> (7–10 ms), una sola vez por tipo y carga, para no perder
    /// lo que llegó en ese rato.
    /// </summary>
    public static IReadOnlyList<Component> AllNow(Type type) {
        var bucket = BucketOf(type);
        _lastAsked = Time.unscaledTime;
        if (bucket.Ready) {
            return bucket.View;
        }

        if (bucket.FallbackLoad != _loadCount) {
            bucket.FallbackLoad = _loadCount;
            bucket.Fallback.Clear();
            var watch = Stopwatch.StartNew();
            foreach (var found in Object.FindObjectsByType(type, FindObjectsInactive.Include, FindObjectsSortMode.None)) {
                if (found is Component component) {
                    bucket.Fallback.Add(component);
                }
            }

            Log.Info($"Índice de sala: {type.Name} pedido antes de tener la sala nueva; búsqueda directa ({bucket.Fallback.Count}, " +
                     $"{watch.Elapsed.TotalMilliseconds:0.0} ms)");
        }

        return bucket.Fallback;
    }

    /// <summary>Como <see cref="AllNow"/>, solo los de objetos activos, en <paramref name="into"/>.</summary>
    public static List<Component> ActiveNow(Type type, List<Component> into) {
        into.Clear();
        foreach (var component in AllNow(type)) {
            if (component != null && component.gameObject.activeInHierarchy) {
                into.Add(component);
            }
        }

        return into;
    }

    /// <summary>Como <see cref="AllNow"/>, de un tipo conocido, solo los de objetos activos, en <paramref name="into"/>.</summary>
    public static List<T> ActiveNow<T>(List<T> into) where T : Component {
        into.Clear();
        foreach (var component in AllNow(typeof(T))) {
            if (component != null && component.gameObject.activeInHierarchy) {
                into.Add((T) component);
            }
        }

        return into;
    }

    /// <summary>Que alguien sigue usando lo publicado (si nadie pregunta, no se recorre).</summary>
    public static void Touch() => _lastAsked = Time.unscaledTime;

    /// <summary>Que el próximo recorrido sea pronto (algo de lo encontrado desapareció o falta algo que se espera).</summary>
    public static void Soon() {
        var at = Mathf.Max(Time.unscaledTime, _lastFinish + MinGapSeconds);
        if (at < _next) {
            _next = at;
        }
    }

    private static void OnSceneLoaded(Scene scene, LoadSceneMode mode) {
        // Una escena nueva (el juego carga cada sala sumándola y luego quita la anterior): lo publicado no la tiene, así que
        // no está listo hasta el próximo recorrido. Lo viejo se queda para quien lo lea antes (comprueba null); con una
        // carga que lo reemplaza todo, se tira
        Ready = false;
        _loadCount++;
        foreach (var bucket in Buckets) {
            if (mode == LoadSceneMode.Single) {
                bucket.ClearPublished();
            }

            bucket.Ready = false;
        }

        _reportNext = true;

        // Lo que se esté recorriendo puede estar a medias de una escena que ya no es: se empieza de nuevo
        _crawling = false;
        _step = 0;
        _next = Time.unscaledTime + Delays[0];
    }

    /// <summary>Llamar una vez por cuadro, antes que los sistemas que leen el índice.</summary>
    public static void Update() {
        var now = Time.unscaledTime;
        if (!_crawling) {
            if (now < _next || now - _lastAsked > IdleSeconds || Buckets.Count == 0) {
                return;
            }

            BeginCrawl();
        }

        try {
            Crawl();
        } catch (Exception e) {
            // Un objeto que se destruyó a medias no debe dejar el índice parado: se vuelve a intentar pronto
            Log.Warn($"Índice de sala: {e.GetType().Name}: {e.Message}");
            _crawling = false;
            _next = now + MinGapSeconds;
        }
    }

    private static void BeginCrawl() {
        Scenes.Clear();
        for (var i = 0; i < SceneManager.sceneCount; i++) {
            var scene = SceneManager.GetSceneAt(i);
            if (scene.IsValid() && scene.isLoaded) {
                Scenes.Add(scene);
            }
        }

        if (_persistent.IsValid() && _persistent.isLoaded) {
            Scenes.Add(_persistent);
        }

        foreach (var bucket in Buckets) {
            bucket.BeginBuild();
        }

        _sceneIndex = -1;
        Roots.Clear();
        _rootIndex = 0;
        Stack.Clear();
        _crawlObjects = 0;
        _crawlFrames = 0;
        _crawlTicks = 0;
        _crawlWorstMs = 0;
        _crawling = true;
    }

    private static void Crawl() {
        var start = Stopwatch.GetTimestamp();
        var limit = start + (long) (BudgetMs * TicksPerMs);
        var visited = 0;
        while (true) {
            if (Stack.Count == 0) {
                if (!NextRoot()) {
                    Account(start);
                    Finish();
                    return;
                }

                // La raíz pudo destruirse entre cuadros (al cargar una sala): NextRoot no puso nada y se pasa a la
                // siguiente. Antes se leía Stack[-1] y el recorrido entero se descartaba
                continue;
            }

            var last = Stack.Count - 1;
            var t = Stack[last];
            Stack.RemoveAt(last);
            if (t == null) {
                continue;
            }

            Visit(t);
            visited++;
            // Hijos al revés: así salen en orden, como en GetComponentsInChildren
            for (var i = t.childCount - 1; i >= 0; i--) {
                Stack.Add(t.GetChild(i));
            }

            if ((visited & 15) == 0 && Stopwatch.GetTimestamp() > limit) {
                _crawlObjects += visited;
                Account(start);
                return;
            }
        }
    }

    private static void Account(long start) {
        var ticks = Stopwatch.GetTimestamp() - start;
        _crawlTicks += ticks;
        _crawlFrames++;
        _crawlWorstMs = Math.Max(_crawlWorstMs, ticks / TicksPerMs);
    }

    private static bool NextRoot() {
        while (_rootIndex >= Roots.Count) {
            _sceneIndex++;
            Roots.Clear();
            _rootIndex = 0;
            if (_sceneIndex >= Scenes.Count) {
                return false;
            }

            var scene = Scenes[_sceneIndex];
            if (scene.IsValid() && scene.isLoaded) {
                scene.GetRootGameObjects(Roots);
            }
        }

        var root = Roots[_rootIndex++];
        if (root != null) {
            Stack.Add(root.transform);
        }

        return true;
    }

    private static void Visit(Transform t) {
        var go = t.gameObject;
        _transforms?.Add(t);
        go.GetComponents(Behaviours);
        foreach (var behaviour in Behaviours) {
            // Un script que falta sale como null
            if (behaviour is null) {
                continue;
            }

            foreach (var bucket in RoutesOf(behaviour.GetType())) {
                bucket.Add(behaviour);
            }
        }

        Behaviours.Clear();
        foreach (var bucket in NativeBuckets) {
            bucket.CollectNative(go);
        }
    }

    private static Bucket[] RoutesOf(Type type) {
        if (Routes.TryGetValue(type, out var routes)) {
            return routes;
        }

        List<Bucket> found = null;
        foreach (var bucket in Buckets) {
            if (bucket.Type.IsAssignableFrom(type) && bucket != _transforms && !NativeBuckets.Contains(bucket)) {
                (found ??= new List<Bucket>()).Add(bucket);
            }
        }

        routes = found != null ? found.ToArray() : NoBuckets;
        Routes[type] = routes;
        return routes;
    }

    private static void Finish() {
        _crawling = false;
        foreach (var bucket in Buckets) {
            if (bucket.Pending) {
                // Entró a mitad del recorrido: lo que tiene está incompleto; el siguiente lo trae entero
                bucket.Pending = false;
                bucket.BeginBuild();
                continue;
            }

            bucket.Publish();
            bucket.Ready = true;
        }

        Generation++;
        Ready = true;
        var now = Time.unscaledTime;
        _lastFinish = now;
        _step++;
        _next = now + (_step < Delays.Length ? Delays[_step] : SteadySeconds);
        if (_reportNext) {
            _reportNext = false;
            Log.Info($"Índice de sala: {_crawlObjects} objetos en {Scenes.Count} escenas, {_crawlTicks / TicksPerMs:0.0} ms en " +
                     $"{_crawlFrames} cuadros (máx. {_crawlWorstMs:0.00} ms por cuadro); {Describe()}");
        }

        RunWaiting();
    }

    private static Bucket<T> BucketOf<T>() where T : Component {
        if (ByType.TryGetValue(typeof(T), out var bucket)) {
            return (Bucket<T>) bucket;
        }

        var created = new Bucket<T> { Type = typeof(T) };
        Register(created);
        return created;
    }

    /// <summary>
    /// Un tipo que solo se conoce en ejecución tiene su lista de ese mismo tipo: así vale igual para quien lo pide con
    /// <see cref="All{T}"/> que para quien lo pide con <see cref="All(Type)"/>.
    /// </summary>
    private static Bucket BucketOf(Type type) {
        if (ByType.TryGetValue(type, out var bucket)) {
            return bucket;
        }

        var created = (Bucket) Activator.CreateInstance(typeof(Bucket<>).MakeGenericType(type));
        created.Type = type;
        Register(created);
        return created;
    }

    private static void Register(Bucket bucket) {
        bucket.Pending = _crawling;
        ByType[bucket.Type] = bucket;
        Buckets.Add(bucket);
        if (bucket.Type == typeof(Transform)) {
            _transforms = bucket;
        } else if (!typeof(MonoBehaviour).IsAssignableFrom(bucket.Type)) {
            NativeBuckets.Add(bucket);
        }

        Routes.Clear();
        if (Generation > 0) {
            Log.Info($"Índice de sala: {bucket.Type.Name} se pidió por primera vez con la partida en marcha; estará en el próximo recorrido");
        }

        // Un recorrido a medias no lo lleva: se termina y el siguiente sí
        Soon();
    }

    /// <summary>Cuántos hay de cada tipo (para el registro).</summary>
    public static string Describe() {
        var text = new System.Text.StringBuilder();
        foreach (var bucket in Buckets) {
            text.Append(text.Length > 0 ? ", " : string.Empty).Append(bucket.Type.Name).Append(' ').Append(bucket.PublishedCount);
        }

        return text.ToString();
    }

    /// <summary>
    /// Para las pruebas: compara cada tipo con <c>FindObjectsByType</c> (lento, solo a mano) y dice lo que falta o sobra.
    /// Lo creado o destruido desde el último recorrido sale como diferencia.
    /// </summary>
    public static string Verify() {
        var text = new System.Text.StringBuilder();
        text.Append($"generación {Generation}, lista={Ready}");
        var indexed = new HashSet<Object>();
        foreach (var bucket in Buckets) {
            indexed.Clear();
            foreach (var component in bucket.PublishedItems) {
                if (component != null) {
                    indexed.Add(component);
                }
            }

            var found = Object.FindObjectsByType(bucket.Type, FindObjectsInactive.Include, FindObjectsSortMode.None);
            var missing = 0;
            string firstMissing = null;
            foreach (var obj in found) {
                if (!indexed.Contains(obj)) {
                    missing++;
                    firstMissing ??= obj.name;
                }
            }

            var alive = indexed.Count;
            var extra = alive - (found.Length - missing);
            text.Append($"; {bucket.Type.Name}: buscados {found.Length}, índice {alive}");
            if (missing > 0 || extra != 0) {
                text.Append($" (faltan {missing}{(firstMissing != null ? $", p. ej. {firstMissing}" : string.Empty)}, sobran {extra})");
            }
        }

        return text.ToString();
    }
}
