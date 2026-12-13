using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilksongCoop.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.Players.Visuals;

/// <summary>
/// Qué objetos fuera del cuerpo de Hornet son suyos (proyectiles, herramientas, trampas, efectos sueltos), para que el
/// espejo los copie también. Se decide por contexto: mientras corre código de Hornet o de algo suyo, lo que sale de
/// <c>ObjectPool.Spawn</c> o de <c>Object.Instantiate</c> es suyo.
/// <para>
/// «Código de Hornet» son las FSM cuyo dueño cuelga de ella o de algo suyo, y los métodos (con sus corrutinas y lambdas)
/// de los componentes que tiene, que pueden crear algo según su IL (directamente o hasta tres llamadas más abajo). Así
/// entran también los que se llaman desde fuera (un golpe recibido) o desde eventos de animación. Al golpear a otro
/// (<c>IHitResponder.Hit</c>) manda el golpeado: los efectos del enemigo son suyos y van con su propia sincronía.
/// </para>
/// <para>
/// Lo que el mundo crea porque Hornet lo toca (salpicaduras y estelas en el agua, polvo de una plataforma, hierba que se
/// mueve al pasar) también es suyo: en el otro PC nadie toca ese objeto, así que sin esto no se vería. Se vigilan todos los
/// avisos de contacto 2D del juego (<c>OnTriggerEnter2D</c>…, también los de las FSM) y, si lo que toca es Hornet y el
/// objeto no es un enemigo, mientras dura el aviso el contexto es de ella, incluidas las FSM de ese objeto.
/// </para>
/// </summary>
internal static class HeroOwnership {
    private const BindingFlags AllDeclared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                                             BindingFlags.Static | BindingFlags.DeclaredOnly;

    /// <summary>Profundidad máxima al buscar en el IL si un método acaba creando algo.</summary>
    private const int MaxCallDepth = 3;

    /// <summary>
    /// Con la pantalla a negro (cambio de sala, carga): tiempo por cuadro instalando parches; es donde se instalan casi todos.
    /// Con 25 ms había cuadros de 40–60 ms, y el fundido de entrada y salida también cuenta como cambio de sala.
    /// </summary>
    private const double HiddenBudgetMs = 8.0;

    /// <summary>
    /// Mientras se carga la escena (pantalla negra del todo, sin fundido): tiempo por cuadro instalando parches. Un cuadro
    /// largo ahí no se ve, y la primera carga de la partida tiene pocos cuadros así: con 8 ms quedaban más de 150 parches
    /// esperando a la siguiente sala (o a 5 min), y hasta entonces el compañero no veía algunas herramientas.
    /// </summary>
    private const double LoadingBudgetMs = 40.0;

    /// <summary>
    /// Jugando: un parche por cuadro como mucho, y solo si los de su tamaño suelen tardar esto o menos (instalar uno cuesta
    /// según su tamaño: 1,6–2,6 ms fijos aunque el método sea minúsculo, y más de 7 desde unos 256 bytes). Los demás esperan
    /// a la próxima carga.
    /// </summary>
    private const double LiveTargetMs = 2.7;

    /// <summary>
    /// Pasado <see cref="MaxWaitSeconds"/> sin carga, jugando entran también los que suelen tardar hasta esto; los más grandes
    /// esperan hasta <see cref="MaxWaitBigSeconds"/>.
    /// </summary>
    private const double WaitedTargetMs = 4.0;

    /// <summary>
    /// Jugando, un parche entra solo si el cuadro anterior del mod tardó esto o menos: lo pesado del compañero (preparar su
    /// Hornet, la oscuridad) dura varios cuadros seguidos, y un parche en uno de ellos sumaba 6–8 ms. Lo que lleva más de
    /// <see cref="MaxWaitBigSeconds"/> esperando entra igual.
    /// </summary>
    private const double CalmFrameMs = 1.5;

    /// <summary>
    /// Lo que espera a una carga antes de entrar jugando (con <see cref="WaitedTargetMs"/>). Con 60 s entraban ~15 por
    /// partida, alguno de 5–6 ms: en el juego normal se cambia de sala antes.
    /// </summary>
    private const float MaxWaitSeconds = 120f;

    /// <summary>
    /// Lo que más espera uno muy grande a una pantalla a negro: pasado esto se instala jugando igualmente, para que lo que
    /// crea Hornet no deje de verse en los otros PC si no se cambia de sala.
    /// </summary>
    private const float MaxWaitBigSeconds = 300f;

    /// <summary>
    /// Coste estimado de instalar un parche por franja de tamaño del IL (potencias de dos), media de lo medido. Antes un
    /// tope que se partía por la mitad con un solo parche lento acabó en 23 bytes y casi todo esperaba (244 parches).
    /// </summary>
    private static readonly double[] CostByBucket = new double[16];

    private static readonly bool[] CostKnown = new bool[16];

    private static int BucketOf(int il) {
        var bucket = 0;
        for (var v = Math.Max(1, il); v > 1 && bucket < 15; v >>= 1) {
            bucket++;
        }

        return bucket;
    }

    /// <summary>Para el registro: «2^n:ms» de las franjas medidas.</summary>
    private static string DescribeCosts() {
        var text = new System.Text.StringBuilder();
        for (var b = 0; b < CostByBucket.Length; b++) {
            if (CostKnown[b]) {
                text.Append(text.Length > 0 ? " " : string.Empty).Append($"{1 << b}:{CostByBucket[b]:0.0}");
            }
        }

        return text.ToString();
    }

    private static void NoteCost(int il, double ms) {
        var bucket = BucketOf(il);
        CostByBucket[bucket] = CostKnown[bucket] ? CostByBucket[bucket] * 0.7 + ms * 0.3 : ms;
        CostKnown[bucket] = true;
    }

    /// <summary>Lo que se espera que tarde; sin medidas de su franja, se toma la de la franja mayor medida más cercana (por prudencia), o 1 ms los de hasta 64 bytes.</summary>
    private static double EstimateCost(int il) {
        var bucket = BucketOf(il);
        if (CostKnown[bucket]) {
            return CostByBucket[bucket];
        }

        for (var b = bucket + 1; b < 16; b++) {
            if (CostKnown[b]) {
                return CostByBucket[b];
            }
        }

        return il <= 64 ? 1.0 : double.MaxValue;
    }

    /// <summary>Raíces creadas por Hornet que se siguen a la vez (más, y se ignoran las nuevas).</summary>
    public const int MaxOwnedRoots = 96;

    private static Harmony _harmony;
    private static bool _installed;

    // Contexto: pila de «¿el código que corre es de Hornet?»
    private static readonly bool[] Stack = new bool[512];
    private static int _depth;
    private static int _overflow;

    private static Transform _hero;
    private static readonly HashSet<Transform> OwnedSet = new();

    /// <summary>Raíces creadas por Hornet, en orden de creación.</summary>
    public static readonly List<OwnedRoot> Owned = new();

    private static ushort _nextId = 1;

    // Parches pendientes y hechos

    /// <summary>
    /// Tipos por revisar. Leer su IL (si sus métodos acaban creando algo) va en otro hilo: en el principal costaba varios ms
    /// por cuadro al empezar la partida. El hilo deja en <see cref="Analyzed"/> los métodos que hay que vigilar.
    /// </summary>
    private static readonly ConcurrentQueue<Type> PendingTypes = new();

    private static readonly ConcurrentQueue<PendingPatch> Analyzed = new();

    /// <summary>Si el hilo que revisa tipos está en marcha (0 o 1).</summary>
    private static int _analyzing;

    /// <summary>Tipos ya vistos; lo usan el hilo principal y el de revisar, siempre con <c>lock</c>.</summary>
    private static readonly HashSet<Type> SeenTypes = new();

    /// <summary>Parches por instalar (solo en el hilo principal), avisos de contacto y métodos que crean algo.</summary>
    private static readonly List<PendingPatch> PatchQueue = new();

    private static readonly HashSet<MethodBase> PatchedMethods = new();

    /// <summary>Solo lo usa el hilo de revisar.</summary>
    private static readonly Dictionary<MethodBase, bool> SpawnMemo = new();

    private readonly struct PendingPatch {
        public readonly MethodBase Method;
        public readonly int Il;
        public readonly bool Touch;
        public readonly float QueuedAt;

        public PendingPatch(MethodBase method, int il, bool touch, float queuedAt = -1f) {
            Method = method;
            Il = il;
            Touch = touch;
            QueuedAt = queuedAt;
        }

        public PendingPatch Queued(float at) => new(Method, Il, Touch, at);
    }

    // Lo que costó instalarlos, para el registro
    private static int _hiddenPatches;
    private static int _livePatches;
    private static double _worstHiddenMs;
    private static double _worstLiveMs;
    private static int _forcedPatches;
    private static double _worstForcedMs;

    /// <summary>El Hornet cuyos tipos ya se pusieron en cola (ver <see cref="Prepare"/>).</summary>
    private static GameObject _prepared;
    private static readonly Dictionary<Type, FieldInfo> ThisFields = new();
    private static int _patchedCount;
    private static bool _announcedDrain = true;

    private static readonly HashSet<MethodBase> SpawnPrimitives = new();

    // Avisos de contacto: pendientes de vigilar y objetos que Hornet está tocando ahora (para sus FSM)
    private static readonly string[] TouchMethods =
        { "OnTriggerEnter2D", "OnTriggerStay2D", "OnTriggerExit2D", "OnCollisionEnter2D", "OnCollisionStay2D", "OnCollisionExit2D" };

    private static int _pendingTouch;
    private static readonly GameObject[] TouchStack = new GameObject[64];
    private static int _touchDepth;
    private static int _touchPatched;
    private static bool _announcedTouch = true;

    internal sealed class OwnedRoot {
        public ushort Id;
        public GameObject GameObject;
        public Transform Transform;
        public string PrefabName;
        public uint PrefabHash;
    }

    /// <summary>Si el código que corre ahora es de Hornet.</summary>
    public static bool Active => _depth > 0 && _depth <= Stack.Length && Stack[_depth - 1];

    public static Transform Hero => _hero;

    public static int PatchedCount => _patchedCount;

    public static void Install(Harmony harmony) {
        if (_installed) {
            return;
        }

        _installed = true;
        _harmony = harmony;

        var push = new HarmonyMethod(typeof(HeroOwnership), nameof(FsmPrefix));
        var pop = new HarmonyMethod(typeof(HeroOwnership), nameof(PopFinalizer));
        foreach (var name in new[] { "EnterState", "UpdateState", "FixedUpdateState", "LateUpdateState", "ExitState" }) {
            var method = AccessTools.Method(typeof(Fsm), name, new[] { typeof(FsmState) });
            if (method == null) {
                Log.Error($"No se encontró Fsm.{name}: lo que creen las FSM de Hornet no se verá en los otros PC");
                continue;
            }

            harmony.Patch(method, prefix: push, finalizer: pop);
        }

        // El embudo de todos los Spawn del juego
        var spawn = AccessTools.Method(typeof(ObjectPool), nameof(ObjectPool.Spawn),
            new[] { typeof(GameObject), typeof(Transform), typeof(Vector3), typeof(Quaternion), typeof(bool) });
        if (spawn != null) {
            harmony.Patch(spawn, postfix: new HarmonyMethod(typeof(HeroOwnership), nameof(SpawnPostfix)));
        } else {
            Log.Error("No se encontró ObjectPool.Spawn: lo que lance Hornet no se verá en los otros PC");
        }

        var instantiated = 0;
        foreach (var method in typeof(Object).GetMethods(BindingFlags.Public | BindingFlags.Static)) {
            if (method.Name != nameof(Object.Instantiate) || method.IsGenericMethodDefinition) {
                continue;
            }

            try {
                harmony.Patch(method, postfix: new HarmonyMethod(typeof(HeroOwnership), nameof(InstantiatePostfix)));
                instantiated++;
            } catch (Exception e) {
                Log.Warn($"No se pudo vigilar {method}: {e.Message}");
            }
        }

        // Golpes a otros: manda el golpeado
        var hitResponders = 0;
        var hitPrefix = new HarmonyMethod(typeof(HeroOwnership), nameof(InstancePrefix));
        foreach (var type in AccessTools.GetTypesFromAssembly(typeof(HeroController).Assembly)) {
            if (type.IsInterface || type.IsAbstract || !typeof(IHitResponder).IsAssignableFrom(type)) {
                continue;
            }

            try {
                var map = type.GetInterfaceMap(typeof(IHitResponder));
                for (var i = 0; i < map.InterfaceMethods.Length; i++) {
                    if (map.InterfaceMethods[i].Name != nameof(IHitResponder.Hit)) {
                        continue;
                    }

                    var target = map.TargetMethods[i];
                    if (target.DeclaringType == type && target.GetMethodBody() != null && PatchedMethods.Add(target)) {
                        harmony.Patch(target, prefix: hitPrefix, finalizer: pop);
                        hitResponders++;
                    }
                }
            } catch (Exception e) {
                Log.Warn($"No se pudo vigilar {type.Name}.Hit: {e.Message}");
            }
        }

        foreach (var method in typeof(ObjectPool).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)) {
            if (method.Name.StartsWith("Spawn", StringComparison.Ordinal)) {
                SpawnPrimitives.Add(method);
            }
        }

        foreach (var method in typeof(ObjectPoolExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static)) {
            if (method.Name.StartsWith("Spawn", StringComparison.Ordinal)) {
                SpawnPrimitives.Add(method);
            }
        }

        foreach (var method in typeof(Object).GetMethods(BindingFlags.Public | BindingFlags.Static)) {
            if (method.Name == nameof(Object.Instantiate)) {
                SpawnPrimitives.Add(method);
            }
        }

        QueueTouchMethods();
        Log.Info($"Propiedad de Hornet: FSM, Spawn, {instantiated} Instantiate y {hitResponders} receptores de golpes vigilados; " +
                 $"{_pendingTouch} avisos de contacto por vigilar");
    }

    /// <summary>Todos los avisos de contacto 2D del juego, para vigilarlos poco a poco (ver <see cref="ProcessPending"/>).</summary>
    private static void QueueTouchMethods() {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies()) {
            if (!IsGameAssembly(assembly)) {
                continue;
            }

            foreach (var type in AccessTools.GetTypesFromAssembly(assembly)) {
                if (type == null || type.ContainsGenericParameters || type != typeof(Fsm) && !typeof(MonoBehaviour).IsAssignableFrom(type)) {
                    continue;
                }

                foreach (var method in type.GetMethods(AllDeclared)) {
                    if (method.IsStatic || method.IsAbstract || Array.IndexOf(TouchMethods, method.Name) < 0) {
                        continue;
                    }

                    var parameters = method.GetParameters();
                    if (parameters.Length == 1 &&
                        (parameters[0].ParameterType == typeof(Collider2D) || parameters[0].ParameterType == typeof(Collision2D)) &&
                        method.GetMethodBody() is { } body) {
                        PatchQueue.Add(new PendingPatch(method, body.GetILAsByteArray()?.Length ?? 0, true, Time.unscaledTime));
                        _pendingTouch++;
                    }
                }
            }
        }

        _announcedTouch = _pendingTouch == 0;
    }

    // =====================================================================================================
    // Hornet y sus raíces
    // =====================================================================================================

    /// <summary>
    /// Pone en cola los tipos de Hornet en cuanto existe, aunque la sala aún cargue: su revisión (en otro hilo) y sus
    /// parches caen así con la pantalla a negro, y no jugando. En cada cambio de sala se vuelve a mirar una vez, también a
    /// negro, por lo que se le haya colgado desde entonces: recorrer todos sus componentes cuesta ~2–3 ms, y antes se hacía
    /// en el primer cuadro ya visible de cada sala.
    /// </summary>
    public static void Prepare(GameObject hero) {
        var gm = GameManager.instance;
        var hidden = gm != null && (gm.IsInSceneTransition || gm.GameState == GlobalEnums.GameState.LOADING);
        if (hero == _prepared) {
            if (!hidden) {
                _rescanned = false;
            } else if (!_rescanned) {
                _rescanned = true;
                EnqueueTypesOf(hero);
            }

            return;
        }

        _prepared = hero;
        _rescanned = hidden;
        EnqueueTypesOf(hero);
    }

    /// <summary>Si ya se volvió a mirar a Hornet en este cambio de sala (ver <see cref="Prepare"/>).</summary>
    private static bool _rescanned;

    /// <summary>Lo que lanza cada herramienta (sus prefabs): el espejo prepara sus plantillas con la pantalla a negro.</summary>
    internal static readonly List<GameObject> ToolPrefabs = new();

    /// <summary>
    /// Desde el menú principal, una vez por arranque: pone en cola los tipos de la Hornet del juego (su prefab, el mismo que
    /// el juego instancia al entrar) y los de lo que lanza cada herramienta. Se revisan en otro hilo mientras se está en el
    /// menú, y así sus parches grandes entran en la primera carga. Antes se revisaban solo al existir Hornet, al final de la
    /// carga: más de 100 parches grandes quedaban esperando la siguiente sala (o 5 min), y hasta entonces el compañero no
    /// veía algunas herramientas (la bomba de Pimpilo, los alfileres, el arpón).
    /// </summary>
    public static void PrepareAhead() {
        if (_preparedAhead) {
            return;
        }

        _preparedAhead = true;
        try {
            var gm = GameManager.instance;
            if (gm == null) {
                return;
            }

            // El juego guarda este handle y lo suelta al volver al menú (QuitToMenu): pedirlo antes no cambia esa cuenta
            var handle = gm.LoadHeroPrefab();
            handle.Completed += loaded => {
                try {
                    var watch = Stopwatch.StartNew();
                    int before;
                    lock (SeenTypes) {
                        before = SeenTypes.Count;
                    }

                    if (loaded.Status == UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationStatus.Succeeded &&
                        loaded.Result != null) {
                        EnqueueTypesOf(loaded.Result);
                    }

                    var tools = 0;
                    foreach (var tool in ToolItemManager.GetAllTools()) {
                        var prefab = tool != null ? tool.Usage.ThrowPrefab : null;
                        if (prefab != null) {
                            EnqueueTypesOf(prefab);
                            if (!ToolPrefabs.Contains(prefab)) {
                                ToolPrefabs.Add(prefab);
                            }

                            tools++;
                        }
                    }

                    int after;
                    lock (SeenTypes) {
                        after = SeenTypes.Count;
                    }

                    Log.Info($"Propiedad de Hornet: {after - before} tipos de Hornet y de {tools} herramientas en revisión " +
                             $"desde el menú ({watch.Elapsed.TotalMilliseconds:0.0} ms)");
                } catch (Exception e) {
                    Log.Warn($"Propiedad de Hornet: no se pudo revisar desde el menú: {e.Message}");
                }
            };
        } catch (Exception e) {
            Log.Warn($"Propiedad de Hornet: no se pudo pedir la Hornet del juego en el menú: {e.Message}");
        }
    }

    private static bool _preparedAhead;

    /// <summary>Para el registro: cuadros a negro en que se instalaron parches, y de ellos cuántos cargando la escena.</summary>
    private static int _hiddenFrames;

    private static int _loadingFrames;

    /// <summary>
    /// Hornet local (o null si no hay o no hay partida). Al cambiar, se olvidan las raíces; sus tipos los pone en cola
    /// <see cref="Prepare"/>, que la ve antes (aún cargando).
    /// </summary>
    public static void SetHero(Transform hero) {
        if (hero == _hero) {
            return;
        }

        _hero = hero;
        ForgetOwnedCache();
        Clear();
        if (hero != null && hero.gameObject != _prepared) {
            EnqueueTypesOf(hero.gameObject);
        }
    }

    public static void Clear() {
        OwnedSet.Clear();
        ForgetOwnedCache();
        Owned.Clear();
        _depth = 0;
    }

    /// <summary>
    /// Cada frame: quita las raíces destruidas o recicladas e instala parches pendientes. Una raíz que cuelga de Hornet
    /// (efectos que el juego crea y le pone de hijos) se queda, dormida: se dibuja con ella y, si se suelta (el polvo de
    /// la carrera), vuelve a ir aparte.
    /// </summary>
    public static void Tick() {
        for (var i = Owned.Count - 1; i >= 0; i--) {
            var root = Owned[i];
            if (root.GameObject == null || !root.GameObject.activeInHierarchy && !IsUnderHero(root.Transform)) {
                if (root.Transform != null) {
                    OwnedSet.Remove(root.Transform);
                    ForgetOwnedCache();
                }

                Owned.RemoveAt(i);
            }
        }

        if (_hero == null) {
            // Vuelta al menú con un salto raro: la pila no puede quedarse a medias
            _depth = 0;
            _touchDepth = 0;
        }

        ProcessPending();
    }

    /// <summary>Si un transform cuelga de Hornet.</summary>
    public static bool IsUnderHero(Transform t) {
        for (var x = t; x != null; x = x.parent) {
            if (x == _hero) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Respuestas de <see cref="IsOwned"/> en este cuadro, por objeto. Cada FSM activa lo pregunta hasta cinco veces por
    /// cuadro (entrar, Update, FixedUpdate, LateUpdate, salir) y subir por sus padres cada vez costaba milisegundos en las
    /// salas con muchos enemigos y escenario. Se vacía en cada cuadro y cuando cambia lo que es de Hornet.
    /// </summary>
    private static readonly Dictionary<int, bool> OwnedCache = new();

    private static int _ownedCacheFrame = -1;
    private static bool _heroAlive;

    private static void ForgetOwnedCache() {
        OwnedCache.Clear();
        _ownedCacheFrame = -1;
    }

    /// <summary>Si un transform cuelga de Hornet o de algo que ella creó.</summary>
    public static bool IsOwned(Transform t) {
        var frame = Time.frameCount;
        if (frame != _ownedCacheFrame) {
            OwnedCache.Clear();
            _ownedCacheFrame = frame;
            _heroAlive = _hero != null;
        }

        if (!_heroAlive || t is null) {
            return false;
        }

        var id = t.GetInstanceID();
        if (OwnedCache.TryGetValue(id, out var cached)) {
            return cached;
        }

        var owned = false;
        for (var x = t; x is not null; x = x.parent) {
            if (ReferenceEquals(x, _hero) || OwnedSet.Contains(x)) {
                owned = true;
                break;
            }
        }

        OwnedCache[id] = owned;
        return owned;
    }

    /// <summary>Raíz (Hornet o creada) de la que cuelga un transform, o null.</summary>
    public static Transform RootOf(Transform t) {
        if (_hero == null) {
            return null;
        }

        for (var x = t; x != null; x = x.parent) {
            if (x == _hero || OwnedSet.Contains(x)) {
                return x;
            }
        }

        return null;
    }

    /// <summary>Un hijo de Hornet que se soltó y sigue visible: desde ahora va aparte, como lo que ella crea.</summary>
    public static void RegisterDetached(Transform t) {
        if (t != null) {
            Register(t.gameObject, t.name);
        }
    }

    /// <summary>Si la raíz creada cuelga ahora de Hornet (se dibuja con ella, no aparte).</summary>
    public static bool IsDormant(OwnedRoot root) => root.Transform != null && IsUnderHero(root.Transform.parent);

    private static void Register(GameObject go, string prefabName, bool fromScene = false) {
        if (go == null || _hero == null || Owned.Count >= MaxOwnedRoots) {
            return;
        }

        var t = go.transform;
        // Ya cuenta: cuelga de Hornet o de otra raíz suya
        if (IsOwned(t)) {
            return;
        }

        // Lo de la pantalla del jugador local (interfaz, cámara) no es de Hornet
        if (go.layer == 5 || IsUnderCamera(t)) {
            return;
        }

        var name = StripClone(prefabName ?? go.name);
        var root = new OwnedRoot {
            Id = _nextId,
            GameObject = go,
            Transform = t,
            PrefabName = name,
            PrefabHash = fromScene ? 0u : VisualHash.Of(name)
        };
        _nextId = (ushort) (_nextId == ushort.MaxValue ? 1 : _nextId + 1);
        Owned.Add(root);
        OwnedSet.Add(t);
        ForgetOwnedCache();
        EnqueueTypesOf(go);
    }

    private static bool IsUnderCamera(Transform t) {
        var cameras = GameCameras.instance;
        if (cameras == null) {
            return false;
        }

        var cameraRoot = cameras.transform;
        for (var x = t; x != null; x = x.parent) {
            if (x == cameraRoot) {
                return true;
            }
        }

        return false;
    }

    public static string StripClone(string name) {
        if (string.IsNullOrEmpty(name)) {
            return string.Empty;
        }

        while (name.EndsWith("(Clone)", StringComparison.Ordinal)) {
            name = name.Substring(0, name.Length - "(Clone)".Length).TrimEnd();
        }

        return name;
    }

    // =====================================================================================================
    // Parches de contexto
    // =====================================================================================================

    private static void Push(bool owned) {
        if (_depth < Stack.Length) {
            Stack[_depth] = owned;
        } else {
            _overflow++;
        }

        _depth++;
    }

    private static void PopFinalizer() {
        if (_depth > 0) {
            _depth--;
        }
    }

    private static void FsmPrefix(Fsm __instance) {
        var go = __instance?.GameObject;
        Push(go != null && (IsOwned(go.transform) || IsTouched(go)));
    }

    /// <summary>Si Hornet está tocando ese objeto en este momento (dentro de su aviso de contacto).</summary>
    private static bool IsTouched(GameObject go) {
        for (var i = Mathf.Min(_touchDepth, TouchStack.Length) - 1; i >= 0; i--) {
            if (TouchStack[i] == go) {
                return true;
            }
        }

        return false;
    }

    private static void TouchColliderPrefix(object __instance, Collider2D __0) =>
        PushTouch(__instance, __0 != null ? __0.transform : null);

    private static void TouchCollisionPrefix(object __instance, Collision2D __0) =>
        PushTouch(__instance, __0 != null && __0.collider != null ? __0.collider.transform : null);

    /// <summary>
    /// Contexto de un aviso de contacto: de Hornet si el objeto es suyo, o si lo que lo toca es Hornet y no es un enemigo
    /// (lo de los enemigos va con su propia sincronía).
    /// </summary>
    private static void PushTouch(object instance, Transform other) {
        var self = instance switch {
            Component component => component != null ? component.gameObject : null,
            Fsm fsm => fsm.GameObject,
            _ => null
        };

        GameObject touched = null;
        var owned = false;
        if (_hero != null && self != null) {
            owned = IsOwned(self.transform);
            if (!owned && other != null && IsUnderHero(other) && self.GetComponentInParent<HealthManager>() == null) {
                touched = self;
            }
        }

        Push(owned || touched != null);
        if (_touchDepth < TouchStack.Length) {
            TouchStack[_touchDepth] = touched;
        }

        _touchDepth++;
    }

    private static void TouchFinalizer() {
        if (_touchDepth > 0) {
            _touchDepth--;
            if (_touchDepth < TouchStack.Length) {
                TouchStack[_touchDepth] = null;
            }
        }

        PopFinalizer();
    }

    private static void InstancePrefix(object __instance) => Push(OwnerOf(__instance, 0));

    /// <summary>Métodos estáticos: siguen el contexto de quien los llama.</summary>
    private static void StaticPrefix() => Push(Active);

    private static bool OwnerOf(object instance, int depth) {
        if (_hero == null) {
            return false;
        }

        switch (instance) {
            case Component component:
                return component != null && IsOwned(component.transform);
            case GameObject go:
                return go != null && IsOwned(go.transform);
            case null:
                return Active;
        }

        // Corrutinas y lambdas: el componente que las creó
        var type = instance.GetType();
        if (!ThisFields.TryGetValue(type, out var field)) {
            field = type.GetField("<>4__this", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            ThisFields[type] = field;
        }

        if (field == null || depth > 2) {
            return Active;
        }

        return OwnerOf(field.GetValue(instance), depth + 1);
    }

    private static void SpawnPostfix(GameObject prefab, GameObject __result) {
        if (Active && __result != null) {
            Register(__result, prefab != null ? prefab.name : null);
        }
    }

    private static void InstantiatePostfix(object[] __args, object __result) {
        if (!Active || __result == null) {
            return;
        }

        var go = __result switch {
            GameObject g => g,
            Component c => c != null ? c.gameObject : null,
            _ => null
        };
        if (go == null) {
            return;
        }

        var original = __args is { Length: > 0 } ? __args[0] as Object : null;
        // Copia de algo de la sala (el polvo de una lámpara al golpearla), no de un prefab: en el otro PC no hay prefab que
        // buscar, y buscarlo recorría todo lo cargado de golpe (11–19 ms) para acabar copiándolo desde cero igual
        var fromScene = original switch {
            GameObject g => g != null && g.scene.IsValid(),
            Component c => c != null && c.gameObject.scene.IsValid(),
            _ => false
        };
        Register(go, original != null ? original.name : go.name, fromScene);
    }

    // =====================================================================================================
    // Tipos vigilados
    // =====================================================================================================

    private static void EnqueueTypesOf(GameObject go) {
        foreach (var behaviour in go.GetComponentsInChildren<MonoBehaviour>(true)) {
            if (behaviour == null) {
                continue;
            }

            var type = behaviour.GetType();
            if (type == typeof(PlayMakerFSM) || !IsGameAssembly(type.Assembly)) {
                continue;
            }

            lock (SeenTypes) {
                if (!SeenTypes.Add(type)) {
                    continue;
                }
            }

            PendingTypes.Enqueue(type);
            _announcedDrain = false;
        }

        StartAnalysis();
    }

    /// <summary>Pone en marcha el hilo que revisa tipos, si hay alguno y no está ya.</summary>
    private static void StartAnalysis() {
        if (PendingTypes.IsEmpty || Interlocked.CompareExchange(ref _analyzing, 1, 0) != 0) {
            return;
        }

        var thread = new Thread(Analyze) { IsBackground = true, Priority = System.Threading.ThreadPriority.BelowNormal, Name = "SilksongCoop.HeroOwnership" };
        thread.Start();
    }

    /// <summary>Hilo aparte: revisa los tipos en cola y deja los métodos que crean algo para vigilarlos en el principal.</summary>
    private static void Analyze() {
        var methods = new List<MethodInfo>();
        while (true) {
            while (PendingTypes.TryDequeue(out var type)) {
                methods.Clear();
                try {
                    QueueType(type, methods);
                } catch (Exception e) {
                    var name = type.FullName;
                    MainThread.Post(() => Log.Warn($"Propiedad de Hornet: no se pudo revisar {name}: {e.Message}"));
                }

                foreach (var method in methods) {
                    try {
                        if (method.IsAbstract || method.IsGenericMethodDefinition || method.ContainsGenericParameters ||
                            method.GetMethodBody() is not { } body || !CanSpawn(method, 0)) {
                            continue;
                        }

                        Analyzed.Enqueue(new PendingPatch(method, body.GetILAsByteArray()?.Length ?? 0, false));
                    } catch (Exception e) {
                        var name = $"{method.DeclaringType?.Name}.{method.Name}";
                        MainThread.Post(() => Log.Warn($"Propiedad de Hornet: no se pudo revisar {name}: {e.Message}"));
                    }
                }
            }

            // Antes de salir, otra mirada: un tipo puede haber llegado justo después de vaciar la cola
            Volatile.Write(ref _analyzing, 0);
            if (PendingTypes.IsEmpty || Interlocked.CompareExchange(ref _analyzing, 1, 0) != 0) {
                return;
            }
        }
    }

    private static bool IsGameAssembly(Assembly assembly) {
        var name = assembly.GetName().Name;
        return name is "Assembly-CSharp" or "Assembly-CSharp-firstpass" or "PlayMaker" ||
               name.StartsWith("TeamCherry.", StringComparison.Ordinal);
    }

    private static void ProcessPending() {
        var now = Time.unscaledTime;
        while (Analyzed.TryDequeue(out var analyzed)) {
            if (!PatchedMethods.Contains(analyzed.Method)) {
                PatchQueue.Add(analyzed.Queued(now));
            }
        }

        var analysisDone = PendingTypes.IsEmpty && Volatile.Read(ref _analyzing) == 0;
        var smallLeft = false;
        foreach (var queued in PatchQueue) {
            if (EstimateCost(queued.Il) <= LiveTargetMs) {
                smallLeft = true;
                break;
            }
        }

        if (!smallLeft && analysisDone && !_announcedDrain) {
            // Revisado todo: lo que queda (grande) espera a la próxima pantalla a negro
            _announcedDrain = true;
            int seen;
            lock (SeenTypes) {
                seen = SeenTypes.Count;
            }

            Log.Info($"Propiedad de Hornet: {seen} tipos revisados, {_patchedCount} métodos que crean algo vigilados " +
                     $"(parches: {_hiddenPatches} en pantallas de carga, máx. {_worstHiddenMs:0.0} ms; {_livePatches} jugando, " +
                     $"máx. {_worstLiveMs:0.0} ms; {_forcedPatches} grandes jugando tras esperar, máx. {_worstForcedMs:0.0} ms; " +
                     $"{PatchQueue.Count} esperan a una carga; {_hiddenFrames} cuadros a negro con parches, {_loadingFrames} cargando; " +
                     $"coste por franja: {DescribeCosts()})");
        }

        if (PatchQueue.Count == 0) {
            if (!_announcedTouch && _pendingTouch == 0) {
                _announcedTouch = true;
                Log.Info($"Propiedad de Hornet: {_touchPatched} avisos de contacto vigilados");
            }

            return;
        }

        var gm = GameManager.instance;
        var hidden = gm != null && (gm.IsInSceneTransition || gm.GameState == GlobalEnums.GameState.LOADING);
        var watch = Stopwatch.StartNew();
        if (hidden) {
            // A negro: de los primeros a los últimos, mientras quede tiempo en el cuadro. Los que suelen pasar del presupuesto
            // solo mientras se carga la escena (pantalla ya negra del todo); en los fundidos todavía se ve el juego.
            var loading = gm.GameState == GlobalEnums.GameState.LOADING || gm.IsLoadingSceneTransition;
            var budget = loading ? LoadingBudgetMs : HiddenBudgetMs;
            _hiddenFrames++;
            if (loading) {
                _loadingFrames++;
            }

            var index = 0;
            while (index < PatchQueue.Count && watch.Elapsed.TotalMilliseconds < budget) {
                var patch = PatchQueue[index];
                if (!loading && EstimateCost(patch.Il) > HiddenBudgetMs) {
                    index++;
                    continue;
                }

                PatchQueue.RemoveAt(index);
                var before = watch.Elapsed.TotalMilliseconds;
                Install(patch);
                var ms = watch.Elapsed.TotalMilliseconds - before;
                NoteCost(patch.Il, ms);
                _hiddenPatches++;
                _worstHiddenMs = Math.Max(_worstHiddenMs, ms);
            }

            return;
        }

        // Jugando, solo uno por cuadro: el primero que suela tardar poco; si llevan mucho esperando, también algo mayores
        var calm = FrameCost.LastFrameMs <= CalmFrameMs && FrameCost.SpentMs <= FrameCost.DeferrableStartMs;
        for (var i = 0; i < PatchQueue.Count; i++) {
            var patch = PatchQueue[i];
            var waited = patch.QueuedAt >= 0f ? now - patch.QueuedAt : 0f;
            if (!calm && waited < MaxWaitBigSeconds) {
                continue;
            }

            var limit = waited >= MaxWaitBigSeconds ? double.MaxValue : waited >= MaxWaitSeconds ? WaitedTargetMs : LiveTargetMs;
            if (EstimateCost(patch.Il) > limit) {
                continue;
            }

            PatchQueue.RemoveAt(i);
            Install(patch);
            var ms = watch.Elapsed.TotalMilliseconds;
            NoteCost(patch.Il, ms);
            if (limit <= LiveTargetMs) {
                _livePatches++;
                _worstLiveMs = Math.Max(_worstLiveMs, ms);
            } else {
                _forcedPatches++;
                _worstForcedMs = Math.Max(_worstForcedMs, ms);
            }

            if (PatchQueue.Count == 0 && _forcedPatches > 0) {
                Log.Info($"Propiedad de Hornet: los {_forcedPatches} parches grandes que esperaban una carga se instalaron jugando " +
                         $"(máx. {_worstForcedMs:0.0} ms)");
            }

            return;
        }
    }

    /// <summary>Instala un parche de la cola (aviso de contacto o método que crea algo).</summary>
    private static void Install(PendingPatch patch) {
        var method = patch.Method;
        if (patch.Touch) {
            _pendingTouch--;
        }

        if (!PatchedMethods.Add(method)) {
            return;
        }

        try {
            if (patch.Touch) {
                var collider = method.GetParameters()[0].ParameterType == typeof(Collider2D);
                _harmony.Patch(method,
                    prefix: new HarmonyMethod(typeof(HeroOwnership), collider ? nameof(TouchColliderPrefix) : nameof(TouchCollisionPrefix)),
                    finalizer: new HarmonyMethod(typeof(HeroOwnership), nameof(TouchFinalizer)));
                _touchPatched++;
            } else {
                var prefix = method.IsStatic
                    ? new HarmonyMethod(typeof(HeroOwnership), nameof(StaticPrefix))
                    : new HarmonyMethod(typeof(HeroOwnership), nameof(InstancePrefix));
                _harmony.Patch(method, prefix: prefix, finalizer: new HarmonyMethod(typeof(HeroOwnership), nameof(PopFinalizer)));
                _patchedCount++;
            }
        } catch (Exception e) {
            Log.Warn($"Propiedad de Hornet: no se pudo vigilar {method.DeclaringType?.Name}.{method.Name}: {e.Message}");
        }
    }

    /// <summary>Pone en la lista los métodos de un tipo (y de sus clases anidadas: corrutinas, lambdas) y de sus bases.</summary>
    private static void QueueType(Type type, List<MethodInfo> methods) {
        for (var t = type; t != null && t != typeof(MonoBehaviour) && IsGameAssembly(t.Assembly); t = t.BaseType) {
            if (t != type) {
                lock (SeenTypes) {
                    if (!SeenTypes.Add(t)) {
                        break;
                    }
                }
            }

            QueueDeclared(t, methods);
        }
    }

    private static void QueueDeclared(Type type, List<MethodInfo> methods) {
        methods.AddRange(type.GetMethods(AllDeclared));
        foreach (var nested in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)) {
            if (nested.ContainsGenericParameters) {
                continue;
            }

            bool added;
            lock (SeenTypes) {
                added = SeenTypes.Add(nested);
            }

            if (added) {
                QueueDeclared(nested, methods);
            }
        }
    }

    /// <summary>Si el IL de un método llama a algo que crea objetos (hasta <see cref="MaxCallDepth"/> llamadas abajo).</summary>
    private static bool CanSpawn(MethodBase method, int depth) {
        if (SpawnPrimitives.Contains(method)) {
            return true;
        }

        if (method is MethodInfo { IsGenericMethod: true } generic && !generic.IsGenericMethodDefinition &&
            SpawnPrimitives.Contains(generic.GetGenericMethodDefinition())) {
            return true;
        }

        if (SpawnMemo.TryGetValue(method, out var known)) {
            return known;
        }

        if (depth > MaxCallDepth || method.DeclaringType == null || !IsGameAssembly(method.DeclaringType.Assembly)) {
            return false;
        }

        // Mientras se mira, cuenta como «no» (recursión)
        SpawnMemo[method] = false;
        var result = false;
        try {
            if (method.GetMethodBody() != null) {
                foreach (var instruction in PatchProcessor.ReadMethodBody(method)) {
                    if (instruction.Value is not MethodBase callee) {
                        continue;
                    }

                    var op = instruction.Key;
                    if (op != OpCodes.Call && op != OpCodes.Callvirt && op != OpCodes.Ldftn && op != OpCodes.Newobj) {
                        continue;
                    }

                    if (IsSpawnPrimitive(callee) || CanSpawn(callee, depth + 1)) {
                        result = true;
                        break;
                    }
                }
            }
        } catch (Exception) {
            result = false;
        }

        SpawnMemo[method] = result;
        return result;
    }

    private static bool IsSpawnPrimitive(MethodBase callee) {
        if (SpawnPrimitives.Contains(callee)) {
            return true;
        }

        if (callee is MethodInfo { IsGenericMethod: true } generic) {
            var definition = generic.GetGenericMethodDefinition();
            if (SpawnPrimitives.Contains(definition)) {
                return true;
            }

            // Instantiate<T> no está en la lista de no genéricos: se reconoce por tipo y nombre
            return definition.DeclaringType == typeof(Object) && definition.Name == nameof(Object.Instantiate);
        }

        return false;
    }
}
