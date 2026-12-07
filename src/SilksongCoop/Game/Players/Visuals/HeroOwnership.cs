using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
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

    /// <summary>Tiempo máximo por frame instalando parches (se reparten para no dar tirones).</summary>
    private const double PatchBudgetMs = 3.0;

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
    private static readonly Queue<Type> PendingTypes = new();

    /// <summary>
    /// Métodos de los tipos ya abiertos, por mirar y vigilar de uno en uno: el tiempo se comprueba tras cada método y no
    /// tras cada tipo, porque uno grande (el de Hornet) vigilaba decenas de una vez y daba un parón de más de 1 s al entrar.
    /// </summary>
    private static readonly Queue<MethodInfo> PendingMethods = new();
    private static readonly HashSet<Type> SeenTypes = new();
    private static readonly HashSet<MethodBase> PatchedMethods = new();
    private static readonly Dictionary<MethodBase, bool> SpawnMemo = new();
    private static readonly Dictionary<Type, FieldInfo> ThisFields = new();
    private static int _patchedCount;
    private static bool _announcedDrain = true;

    private static readonly HashSet<MethodBase> SpawnPrimitives = new();

    // Avisos de contacto: pendientes de vigilar y objetos que Hornet está tocando ahora (para sus FSM)
    private static readonly string[] TouchMethods =
        { "OnTriggerEnter2D", "OnTriggerStay2D", "OnTriggerExit2D", "OnCollisionEnter2D", "OnCollisionStay2D", "OnCollisionExit2D" };

    private static readonly Queue<MethodBase> PendingTouch = new();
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
                 $"{PendingTouch.Count} avisos de contacto por vigilar");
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
                        method.GetMethodBody() != null) {
                        PendingTouch.Enqueue(method);
                    }
                }
            }
        }

        _announcedTouch = PendingTouch.Count == 0;
    }

    // =====================================================================================================
    // Hornet y sus raíces
    // =====================================================================================================

    /// <summary>
    /// Hornet local (o null si no hay o no hay partida). Al cambiar, se olvidan las raíces y se buscan los tipos de sus
    /// componentes para vigilarlos.
    /// </summary>
    public static void SetHero(Transform hero) {
        if (hero == _hero) {
            return;
        }

        _hero = hero;
        ForgetOwnedCache();
        Clear();
        if (hero != null) {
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

    private static void Register(GameObject go, string prefabName) {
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
            PrefabHash = VisualHash.Of(name)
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
        Register(go, original != null ? original.name : go.name);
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
            if (type == typeof(PlayMakerFSM) || !IsGameAssembly(type.Assembly) || !SeenTypes.Add(type)) {
                continue;
            }

            PendingTypes.Enqueue(type);
            _announcedDrain = false;
        }
    }

    private static bool IsGameAssembly(Assembly assembly) {
        var name = assembly.GetName().Name;
        return name is "Assembly-CSharp" or "Assembly-CSharp-firstpass" or "PlayMaker" ||
               name.StartsWith("TeamCherry.", StringComparison.Ordinal);
    }

    private static void ProcessPending() {
        var watch = Stopwatch.StartNew();
        while (PendingTouch.Count > 0 && watch.Elapsed.TotalMilliseconds < PatchBudgetMs) {
            var method = PendingTouch.Dequeue();
            if (!PatchedMethods.Add(method)) {
                continue;
            }

            try {
                var collider = method.GetParameters()[0].ParameterType == typeof(Collider2D);
                _harmony.Patch(method,
                    prefix: new HarmonyMethod(typeof(HeroOwnership), collider ? nameof(TouchColliderPrefix) : nameof(TouchCollisionPrefix)),
                    finalizer: new HarmonyMethod(typeof(HeroOwnership), nameof(TouchFinalizer)));
                _touchPatched++;
            } catch (Exception e) {
                Log.Warn($"Propiedad de Hornet: no se pudo vigilar {method.DeclaringType?.Name}.{method.Name}: {e.Message}");
            }
        }

        if (PendingTouch.Count == 0 && !_announcedTouch) {
            _announcedTouch = true;
            Log.Info($"Propiedad de Hornet: {_touchPatched} avisos de contacto vigilados");
        }

        if (PendingTypes.Count == 0 && PendingMethods.Count == 0) {
            if (!_announcedDrain) {
                _announcedDrain = true;
                Log.Info($"Propiedad de Hornet: {SeenTypes.Count} tipos revisados, {_patchedCount} métodos que crean algo vigilados");
            }

            return;
        }

        while (watch.Elapsed.TotalMilliseconds < PatchBudgetMs) {
            if (PendingMethods.Count > 0) {
                PatchIfSpawns(PendingMethods.Dequeue());
            } else if (PendingTypes.Count > 0) {
                var type = PendingTypes.Dequeue();
                try {
                    QueueType(type);
                } catch (Exception e) {
                    Log.Warn($"Propiedad de Hornet: no se pudo revisar {type.FullName}: {e.Message}");
                }
            } else {
                break;
            }
        }
    }

    /// <summary>Pone en cola los métodos de un tipo (y de sus clases anidadas: corrutinas, lambdas) y de sus bases.</summary>
    private static void QueueType(Type type) {
        for (var t = type; t != null && t != typeof(MonoBehaviour) && IsGameAssembly(t.Assembly); t = t.BaseType) {
            if (t != type && !SeenTypes.Add(t)) {
                break;
            }

            QueueDeclared(t);
        }
    }

    private static void QueueDeclared(Type type) {
        foreach (var method in type.GetMethods(AllDeclared)) {
            PendingMethods.Enqueue(method);
        }

        foreach (var nested in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)) {
            if (!nested.ContainsGenericParameters && SeenTypes.Add(nested)) {
                QueueDeclared(nested);
            }
        }
    }

    /// <summary>Vigila un método si puede crear algo.</summary>
    private static void PatchIfSpawns(MethodInfo method) {
        try {
            if (method.IsAbstract || method.IsGenericMethodDefinition || method.ContainsGenericParameters ||
                PatchedMethods.Contains(method) || method.GetMethodBody() == null || !CanSpawn(method, 0)) {
                return;
            }
        } catch (Exception e) {
            PatchedMethods.Add(method);
            Log.Warn($"Propiedad de Hornet: no se pudo revisar {method.DeclaringType?.Name}.{method.Name}: {e.Message}");
            return;
        }

        try {
            var prefix = method.IsStatic
                ? new HarmonyMethod(typeof(HeroOwnership), nameof(StaticPrefix))
                : new HarmonyMethod(typeof(HeroOwnership), nameof(InstancePrefix));
            _harmony.Patch(method, prefix: prefix, finalizer: new HarmonyMethod(typeof(HeroOwnership), nameof(PopFinalizer)));
            PatchedMethods.Add(method);
            _patchedCount++;
        } catch (Exception e) {
            PatchedMethods.Add(method);
            Log.Warn($"Propiedad de Hornet: no se pudo vigilar {method.DeclaringType?.Name}.{method.Name}: {e.Message}");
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
