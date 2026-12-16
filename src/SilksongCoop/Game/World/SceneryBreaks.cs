using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilksongCoop.Game.Players;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.World;

/// <summary>
/// Lo que se rompe, se corta o se mueve en el escenario, igual en todas las pantallas (como en HK): hierba, postes,
/// cadenas, plantas de seda, enredaderas, plataformas colgantes, rompibles de varios golpes, cosas que se balancean al
/// golpearlas. Nada de eso se guarda y casi todo sale de un golpe o de un contacto con el ataque de Hornet, que en los
/// demás PC no ocurre: sin esto, cada uno veía su escenario entero.
/// <list type="bullet">
/// <item><b>Enviar:</b> se vigila la entrada de cada tipo (<c>Hit</c>, el contacto <c>OnTriggerEnter2D</c> o
/// <c>GrassCut.DoCut</c>) y se mira su estado antes y después. Si cambió por algo de este PC (no por una marioneta ni por un
/// aviso que llegó), se manda la ruta del objeto en su sala, dónde estaba quien golpeó, la dirección y el tipo del golpe, y
/// la semilla del azar con la que se rompió (<see cref="LootSeeds"/>: los trozos salen igual).</item>
/// <item><b>Recibir:</b> se repite la misma entrada del juego con un golpe o un contacto hecho a medida desde un objeto
/// auxiliar puesto donde estaba quien golpeó, con la misma semilla. Así el juego hace su propio efecto (animación,
/// partículas, sonido, trozos). Si ya estaba roto aquí, no se repite.</item>
/// <item>Lo que da algo solo a quien golpea (la seda de las plantas) se repite sin dárselo a nadie más. Los rompibles con
/// botín (<c>Breakable</c>) siguen por <see cref="LootSync"/>; lo que se balancea y reenvía el golpe a uno de ellos se
/// balancea aquí sin reenviarlo.</item>
/// </list>
/// </summary>
internal sealed class SceneryBreaks {
    /// <summary>Un corte o rotura del escenario (jugador → su sala).</summary>
    public const MessageType Message = (MessageType) 105;

    private const int MaxPathBytes = 400;
    private const int MaxSceneBytes = 96;
    private const int MaxPending = 256;
    private const float PendingSeconds = 4f;
    private const float RebuildSeconds = 0.3f;

    /// <summary>Desde cuánto se avisa en el registro de lo que tarda el índice o la repetición de una rotura.</summary>
    private const long SlowIndexMilliseconds = 15;

    /// <summary>Líneas del registro por sala (cortar un campo de hierba son decenas de avisos); el resto, en los contadores.</summary>
    private const int LogPerScene = 24;

    private const string SharpTag = "Sharp Shadow";
    private const string SpellTag = "Hero Spell";

    /// <summary>Cómo entra el corte en el juego.</summary>
    private enum Entry : byte {
        Hit,
        Trigger,
        Cut,

        /// <summary>Un método propio del objeto que lo activa (pisar una placa, abrir una trampilla): se vigila ese método.</summary>
        Method
    }

    /// <summary>Un tipo de cosa del escenario: cómo se ve su estado y cómo se repite su corte.</summary>
    private sealed class Kind {
        public byte Id;
        public string Name;
        public Type Type;
        public Entry Entry;
        public MethodInfo Method;

        /// <summary>Estado como número (0 = entero, 1 = roto; los golpes que le quedan; o una huella que cambia con cada golpe).</summary>
        public Func<Component, int> State;

        /// <summary>Si del estado antes al de después hay algo que mandar.</summary>
        public Func<int, int, bool> Fired;

        /// <summary>Si aquí ya está como dice el aviso (no hay que repetirlo).</summary>
        public Func<Component, int, bool> Reached;

        /// <summary>Repite el corte aquí. True si ya no hay que reintentarlo.</summary>
        public Func<Component, Pending, bool> Apply;

        /// <summary>Se siembra el azar al romper (los trozos salen igual).</summary>
        public bool Seed;

        public string Short;

        /// <summary>Con <see cref="Entry.Method"/>: el método vigilado y sus parámetros.</summary>
        public string MethodName;

        public Type[] MethodArgs;

        /// <summary>El número que viaja sacado de los argumentos (p. ej. hacia dónde se abre); sin esto, el estado.</summary>
        public Func<object[], int> ArgTarget;

        /// <summary>Dónde está quien lo dispara, sacado de los argumentos; sin esto, el propio objeto.</summary>
        public Func<object[], Vector2> ArgSource;
    }

    private sealed class Pending {
        public Kind Kind;
        public FsmKind FsmKind;
        public string Scene;
        public string Path;
        public int Seed;
        public Vector2 Source;
        public float Direction;
        public byte AttackType;
        public short Damage;
        public bool NailTag;
        public bool HeroDamage;
        public float Magnitude;
        public int Target;
        public float Expires;
        public bool Tried;
    }

    /// <summary>Lo que el prefijo le pasa al finalizador.</summary>
    public struct Snap {
        public bool Active;
        public int Before;
        public string Path;
        public LootSeeds.Scope Scope;

        /// <summary>Con <see cref="Entry.Method"/>: lo que se manda de los argumentos (dirección, quién golpeó).</summary>
        public bool HasArg;

        public int Arg;
        public Vector2 ArgSource;
    }

    private static SceneryBreaks _active;
    private static bool _applying;
    private static readonly Dictionary<MethodBase, Kind> ByMethod = new();
    private static readonly List<Kind> Kinds = new();

    /// <summary>Tipos del escenario que se comparten aquí (hierba, plantas, postes…), para no mandar además su sonido.</summary>
    private static readonly HashSet<Type> SharedTypes = new();

    /// <summary>
    /// Si el objeto (o su padre) es del escenario que el mod ya repite en los demás PC con su propio sonido: sus sonidos
    /// sueltos no se mandan aparte (si no, en el compañero sonaban dos veces, p. ej. la hierba cortada).
    /// </summary>
    public static bool IsSharedScenery(GameObject go) {
        for (var t = go != null ? go.transform : null; t != null; t = t.parent) {
            foreach (var component in t.GetComponents<Component>()) {
                if (component != null && (component is Breakable || SharedTypes.Contains(component.GetType()))) {
                    return true;
                }
            }

            if (t.GetComponent<PlayMakerFSM>() is { } fsm && FsmKinds.Exists(kind => kind.Fsm == fsm.FsmName && (kind.Matches == null || kind.Matches(fsm.Fsm)))) {
                return true;
            }
        }

        return false;
    }

    private static GameObject _probe;
    private static BoxCollider2D _probeCollider;

    private readonly List<Pending> _pending = new();
    private readonly Dictionary<string, Component> _map = new();
    private readonly Dictionary<string, PlayMakerFSM> _fsmMap = new();
    private readonly int[] _sentFsm = new int[32];
    private readonly int[] _appliedFsm = new int[32];
    private readonly int[] _droppedFsm = new int[32];
    private readonly int[] _sent = new int[32];
    private readonly int[] _applied = new int[32];
    private readonly int[] _dropped = new int[32];
    private GameSession _session;
    private string _scene = string.Empty;
    private bool _mapStale = true;

    /// <summary>Siguiente parte del índice de la sala mientras se arma (ver <see cref="IndexStep"/>).</summary>
    private int _indexStep;
    private float _lastRebuild = float.NegativeInfinity;

    /// <summary>Nombres con puesto de cada nodo mientras se arma el índice (se vacía al acabar).</summary>
    private readonly Dictionary<Transform, string> _pathParts = new();
    private int _logged;

    static SceneryBreaks() {
        MessageRoutes.Register(Message, Route.SameScene, reliable: true);
    }

    // =====================================================================================================
    // Tipos
    // =====================================================================================================

    private static FieldInfo Field(Type type, string name) {
        try {
            return type != null ? AccessTools.Field(type, name) : null;
        } catch (Exception) {
            return null;
        }
    }

    private static bool Bool(FieldInfo field, Component c) {
        try {
            return field != null && c != null && field.GetValue(c) is true;
        } catch (Exception) {
            return false;
        }
    }

    private static int Flag(bool value) => value ? 1 : 0;

    private static bool BrokenFired(int before, int after) => before == 0 && after == 1;

    private static bool BrokenReached(Kind kind, Component c) => c == null || kind.State(c) == 1;

    /// <summary>
    /// Repite el golpe sin reenviarlo al rompible con botín que lleva detrás (un cartel que se balancea y se rompe al tercer
    /// golpe): el balanceo es de aquí, la rotura y el botín van por <see cref="LootSync"/>.
    /// </summary>
    private static bool WithoutForward(FieldInfo field, Component c, Func<bool> hit) {
        object saved = null;
        try {
            if (field != null) {
                saved = field.GetValue(c);
                field.SetValue(c, null);
            }

            hit();
        } finally {
            if (field != null && saved != null) {
                field.SetValue(c, saved);
            }
        }

        return true;
    }

    private static void Define(Harmony harmony) {
        Kinds.Clear();
        ByMethod.Clear();

        // Golpes (IHitResponder.Hit)
        AddBool(harmony, "Grass", Entry.Hit, "isCut", true, "hierba");
        AddBool(harmony, "BreakablePoleSimple", Entry.Hit, "activated", true, "poste");
        AddBool(harmony, "SuspendedPlatformCut", Entry.Hit, "activated", false, "plataforma colgante",
            apply: (c, _) => {
                AccessTools.Method(c.GetType(), "Cut", Type.EmptyTypes)?.Invoke(c, null);
                return true;
            });
        Add(harmony, new Kind {
            Name = "BreakablePole", Short = "poste", Entry = Entry.Hit, Seed = true,
            State = c => Flag(c is Behaviour { enabled: false }),
            Fired = BrokenFired
        });
        Add(harmony, new Kind {
            Name = "ChainInteraction", Short = "cadena", Entry = Entry.Hit, Seed = true,
            State = c => Flag(!c.gameObject.activeSelf),
            Fired = BrokenFired
        });
        Add(harmony, new Kind {
            Name = "SilkcatcherPlant", Short = "planta de seda", Entry = Entry.Hit, Seed = true,
            State = c => Flag(c.GetComponent<CircleCollider2D>() is { enabled: false }),
            Fired = BrokenFired,
            // Sin uñazo: la seda es de quien la rompió
            Apply = (c, p) => InvokeHit(c, p, forceGeneric: true)
        });

        var holderType = AccessTools.TypeByName("BreakableHolder");
        var hitsLeft = Field(holderType, "hitsLeft");
        var holderBroken = Field(holderType, "isBroken");
        Add(harmony, new Kind {
            Name = "BreakableHolder", Short = "rompible de varios golpes", Entry = Entry.Hit, Seed = true,
            State = c => Bool(holderBroken, c) ? 0 : hitsLeft?.GetValue(c) is int left ? Math.Max(0, left) : 0,
            Fired = (before, after) => after < before,
            Reached = (c, target) => Bool(holderBroken, c) || hitsLeft?.GetValue(c) is int left && left <= target,
            // Con la espera entre golpes del propio objeto se reintenta hasta llegar a los golpes que le quedan
            Apply = (c, p) => {
                InvokeHit(c, p, forceGeneric: false);
                return Bool(holderBroken, c) || hitsLeft?.GetValue(c) is int left && left <= p.Target;
            }
        });

        // Cosas que solo se mueven o responden al golpe (sin estado): se repite una vez
        var rigidType = AccessTools.TypeByName("HitRigidbody2D");
        var rigidForward = Field(rigidType, "passHitToBreakable");
        var rigidEffects = Field(rigidType, "hitEffects");
        // Su «WasHit» no dura hasta el final del golpe: se manda cada golpe (el otro PC aplica los mismos filtros)
        Add(harmony, new Kind {
            Name = "HitRigidbody2D", Short = "objeto que se balancea", Entry = Entry.Hit,
            State = _ => 1,
            Fired = (_, after) => after == 1,
            Reached = (_, _) => false,
            Apply = (c, p) => {
                // Sin sus efectos de golpe, su Awake no llegó a prepararlo (fuera del plano de Hornet o nunca encendido,
                // como la parte rota de las lámparas de Ant_04_mid): en el juego ese objeto no recibe golpes, y repetirlo
                // aquí lanzaba NullReferenceException dentro de Hit
                if (rigidEffects != null && rigidEffects.GetValue(c) == null) {
                    return true;
                }

                // El lado del empujón sale de hacia dónde mira Hornet local: mientras se repite, mira como el golpe
                var state = HeroController.instance != null ? HeroController.instance.cState : null;
                var facing = state != null && state.facingRight;
                try {
                    if (state != null) {
                        state.facingRight = Mathf.Cos(p.Direction * Mathf.Deg2Rad) >= 0f;
                    }

                    WithoutForward(rigidForward, c, () => InvokeHit(c, p, forceGeneric: false));
                } finally {
                    if (state != null) {
                        state.facingRight = facing;
                    }
                }

                return true;
            }
        });
        var responseType = AccessTools.TypeByName("HitResponse");
        var responseForward = Field(responseType, "passHitToBreakable");
        var lastHit = Field(responseType, "lastHitTime");
        Add(harmony, new Kind {
            Name = "HitResponse", Short = "respuesta a un golpe", Entry = Entry.Hit,
            // Las palancas se comparten por el mundo guardado: repetir su golpe las accionaría otra vez en el otro PC
            State = c => IsLever(c) ? 0 : lastHit?.GetValue(c)?.GetHashCode() ?? 0,
            Fired = (before, after) => after != before && after != 0,
            Reached = (_, _) => false,
            Apply = (c, p) => WithoutForward(responseForward, c, () => InvokeHit(c, p, forceGeneric: false))
        });

        // Hierba que se corta por contacto
        // Al cortarse se destruye a sí misma: si ya no está, aquí también se cortó (ver Find)
        AddBool(harmony, "GrassCut", Entry.Cut, "isCut", true, "hierba", apply: (c, _) => {
            AccessTools.Method(c.GetType(), "BreakSelf", Type.EmptyTypes)?.Invoke(c, null);
            return true;
        });
        var spriteType = AccessTools.TypeByName("GrassSpriteBehaviour");
        var visible = Field(spriteType, "visible");
        AddBool(harmony, "GrassSpriteBehaviour", Entry.Trigger, "isCut", false, "hierba", apply: (c, p) => {
            // Fuera de cámara no se corta: se marca visible mientras se repite el corte
            var was = Bool(visible, c);
            try {
                visible?.SetValue(c, true);
                InvokeTrigger(c, p, SharpTag);
            } finally {
                if (!was) {
                    visible?.SetValue(c, false);
                }
            }

            return true;
        });
        Add(harmony, new Kind {
            Name = "TownGrass", Short = "hierba", Entry = Entry.Trigger,
            State = c => Flag(!c.gameObject.activeSelf),
            Fired = BrokenFired,
            Apply = (c, p) => InvokeTrigger(c, p, SharpTag)
        });
        AddBool(harmony, "BreakableObject", Entry.Trigger, "activated", true, "rompible", apply: (c, p) => InvokeTrigger(c, p, SpellTag));
        AddBool(harmony, "BreakableInfectedVine", Entry.Trigger, "activated", false, "enredadera",
            apply: (c, p) => InvokeTrigger(c, p, SpellTag));

        DefineContact(harmony);
    }

    /// <summary>
    /// Placas, trampillas, puentes y plataformas que solo activa la Hornet de cada PC (pisarlas, chocar): se vigila el método
    /// que las activa y en el otro PC se llama al mismo, o a su versión sin espera.
    /// </summary>
    private static void DefineContact(Harmony harmony) {
        // Placas que se hunden y vuelven a subir (abren puertas o trampas un rato)
        var tempPlate = AccessTools.TypeByName("TempPressurePlate");
        var tempActivated = Field(tempPlate, "isActivated");
        Add(harmony, new Kind {
            Name = "TempPressurePlate", Short = "placa que se hunde", Entry = Entry.Method, MethodName = "Activate",
            State = c => Flag(Bool(tempActivated, c)),
            Fired = BrokenFired,
            Apply = (c, _) => Call(c, "ActivateSilent")
        });

        // Cilindros del puzle de engranajes (Cog_09): cada golpe a su palanca los gira un paso (HitMove). El puzle solo
        // guarda si está hecho; sin repetir los pasos, cada PC veía los cilindros en otra posición. El paso se nota al acabar
        // la animación (no al llamarlo): cada llamada se repite una vez en los demás, en el mismo orden.
        Add(harmony, new Kind {
            Name = "CogCylinderPuzzleCog", Short = "cilindro del puzle de engranajes", Entry = Entry.Method, MethodName = "HitMove",
            State = _ => 1,
            Fired = (_, after) => after == 1,
            Reached = (_, _) => false,
            Apply = (c, _) => Call(c, "HitMove")
        });

        // Placas que se quedan hundidas (se guardan y abren puertas)
        var persistentPlate = AccessTools.TypeByName("PersistentPressurePlate");
        var persistentActivated = Field(persistentPlate, "activated");
        Add(harmony, new Kind {
            Name = "PersistentPressurePlate", Short = "placa que abre una puerta", Entry = Entry.Method, MethodName = "Activate",
            State = c => Flag(Bool(persistentActivated, c)),
            Fired = BrokenFired,
            Apply = (c, _) => Call(c, "Activate")
        });

        // Placas de trampa (sueltan cuchillas, abren puentes): se hunden con algo encima y suben solas
        var trapPlate = AccessTools.TypeByName("TrapPressurePlate");
        var trapDrop = Field(trapPlate, "dropRoutine");
        Add(harmony, new Kind {
            Name = "TrapPressurePlate", Short = "placa de trampa", Entry = Entry.Method, MethodName = "OnInsideStateChanged",
            MethodArgs = new[] { typeof(bool) },
            State = c => Flag(trapDrop?.GetValue(c) != null),
            Fired = BrokenFired,
            // Pisar y soltar: se hunde, dispara y vuelve a subir como cuando Hornet sale
            Apply = (c, _) => Call(c, "OnInsideStateChanged", true) && Call(c, "OnInsideStateChanged", false)
        });

        // Puentes de trampa que se abren un rato; los que giran eligen el lado por dónde está Hornet: se usa el del que lo abrió
        var bridge = AccessTools.TypeByName("TrapBridge");
        var bridgeRoutine = Field(bridge, "openBehaviourRoutine");
        var flip = AccessTools.TypeByName("TrapBridgeFlip");
        var heroOnLeft = flip != null ? AccessTools.Method(flip, "IsHeroOnLeft") : null;
        if (heroOnLeft != null) {
            try {
                harmony.Patch(heroOnLeft, prefix: new HarmonyMethod(typeof(SceneryBreaks), nameof(BridgeSidePrefix)));
            } catch (Exception e) {
                Log.Warn($"Escenario: no se pudo vigilar el lado de los puentes que giran ({e.Message})");
            }
        }

        Add(harmony, new Kind {
            Name = "TrapBridge", Short = "puente de trampa", Entry = Entry.Method, MethodName = "Open",
            State = c => bridgeRoutine?.GetValue(c) == null ? 0 : 1 + Flag(heroOnLeft != null && flip.IsInstanceOfType(c) && heroOnLeft.Invoke(c, null) is true),
            Fired = (before, after) => before == 0 && after > 0,
            Reached = (c, _) => bridgeRoutine?.GetValue(c) != null,
            Apply = (c, p) => {
                if (flip != null && flip.IsInstanceOfType(c)) {
                    BridgeSides[c] = (p.Target == 2, Time.unscaledTime + BridgeSideSeconds);
                }

                return Call(c, "Open");
            }
        });

        // Trampillas y tapas que se abren hacia un lado (las abre una palanca, una placa o un contacto de la escena)
        var trapdoor = AccessTools.TypeByName("Trapdoor");
        var trapdoorOpen = Field(trapdoor, "isOpen");
        var trapdoorRoutine = Field(trapdoor, "openDoorRoutine");
        Add(harmony, new Kind {
            Name = "Trapdoor", Short = "trampilla", Entry = Entry.Method, MethodName = "OpenDoor", MethodArgs = new[] { typeof(int) },
            State = c => Flag(Bool(trapdoorOpen, c) || trapdoorRoutine?.GetValue(c) != null),
            Fired = BrokenFired,
            // La dirección viaja como 1..3 (−1, 0, 1)
            ArgTarget = args => args is { Length: > 0 } && args[0] is int direction ? Mathf.Clamp(direction, -1, 1) + 2 : 2,
            Reached = (c, _) => Bool(trapdoorOpen, c) || trapdoorRoutine?.GetValue(c) != null,
            Apply = (c, p) => Call(c, "OpenDoor", Mathf.Clamp(p.Target - 2, -1, 1))
        });

        // Plataformas colgantes que caen al aterrizar encima (cortarlas ya va con SuspendedPlatformCut). El aterrizaje arranca
        // BreakDrop con «activated» aún sin poner; en el otro PC, CutDown hace la misma caída sin la espera
        var sway = AccessTools.TypeByName("SuspendedSwayPlat");
        var swayActivated = Field(sway, "activated");
        Add(harmony, new Kind {
            Name = "SuspendedSwayPlat", Short = "plataforma colgante que cae", Entry = Entry.Method, MethodName = "BreakDrop",
            MethodArgs = new[] { typeof(float) },
            State = c => Flag(Bool(swayActivated, c)),
            Fired = (before, _) => before == 0,
            Reached = (c, _) => Bool(swayActivated, c),
            Apply = (c, _) => Call(c, "CutDown")
        });

        // Plataformas que se deslizan de nodo en nodo con cada golpe: viajan la dirección y dónde estaba quien golpeó
        var slide = AccessTools.TypeByName("HitSlidePlatform");
        var slideMove = Field(slide, "moveRoutine");
        Add(harmony, new Kind {
            Name = "HitSlidePlatform", Short = "plataforma que se desliza", Entry = Entry.Method, MethodName = "OnHit",
            MethodArgs = new[] { typeof(GameObject), typeof(HitInstance.HitDirection) },
            State = c => Flag(slideMove?.GetValue(c) != null),
            Fired = BrokenFired,
            ArgTarget = args => args is { Length: > 1 } && args[1] is HitInstance.HitDirection direction ? (int) direction : 0,
            ArgSource = args => args is { Length: > 0 } && args[0] is GameObject { } source && source != null
                ? (Vector2) source.transform.position
                : Vector2.zero,
            Reached = (_, _) => false,
            Apply = (c, p) => {
                // Aún moviéndose aquí: se espera a que termine (como el golpe real, que se ignora a medio camino)
                if (slideMove?.GetValue(c) != null) {
                    return false;
                }

                var probe = Probe(p.Source, c.transform.position.z, null);
                return Call(c, "OnHit", probe, (HitInstance.HitDirection) p.Target);
            }
        });

        // Plataformas que se rompen tras varios golpes
        var activator = AccessTools.TypeByName("ActivatorPlatform");
        var activatorHits = Field(activator, "hits");
        var activatorBroken = Field(activator, "isBroken");
        Add(harmony, new Kind {
            Name = "ActivatorPlatform", Short = "plataforma de varios golpes", Entry = Entry.Hit,
            State = c => Bool(activatorBroken, c) ? 1000 : activatorHits?.GetValue(c) is int hits ? hits : 0,
            Fired = (before, after) => after > before,
            Reached = (c, target) => Bool(activatorBroken, c) || activatorHits?.GetValue(c) is int hits && hits >= target,
            Apply = (c, p) => {
                InvokeHit(c, p, forceGeneric: false);
                return Bool(activatorBroken, c) || activatorHits?.GetValue(c) is int hits && hits >= p.Target;
            }
        });

        // Lo que enciende o apaga sus hijos al tocarlo una vez (p. ej. polvo o piedras que caen al pasar)
        Add(harmony, new Kind {
            Name = "ActivateChildrenOnContact", Short = "contacto que enciende algo", Entry = Entry.Trigger,
            State = c => Flag(c.GetComponent<Collider2D>() is { enabled: false }),
            Fired = BrokenFired,
            Apply = (c, p) => InvokeTrigger(c, p, "Player")
        });
    }

    /// <summary>Lado del que se abrió cada puente que gira en el PC que lo abrió (lo leen sus animaciones de abrir y cerrar).</summary>
    private static readonly Dictionary<Component, (bool Left, float Until)> BridgeSides = new();

    private const float BridgeSideSeconds = 20f;

    private static bool BridgeSidePrefix(Component __instance, ref bool __result) {
        if (BridgeSides.Count == 0 || !BridgeSides.TryGetValue(__instance, out var side)) {
            return true;
        }

        if (Time.unscaledTime > side.Until) {
            BridgeSides.Remove(__instance);
            return true;
        }

        __result = side.Left;
        return false;
    }

    /// <summary>Si el objeto es parte de una palanca (el nombre o el de un padre la nombra, o lleva <c>Lever</c>).</summary>
    private static bool IsLever(Component c) {
        for (var node = c.transform; node != null; node = node.parent) {
            if (node.name.IndexOf("lever", StringComparison.OrdinalIgnoreCase) >= 0 || node.GetComponent<Lever>() != null) {
                return true;
            }
        }

        return false;
    }

    private static void AddBool(Harmony harmony, string typeName, Entry entry, string fieldName, bool seed, string shortName,
        Func<Component, Pending, bool> apply = null) {
        var type = AccessTools.TypeByName(typeName);
        var field = Field(type, fieldName);
        if (type != null && field == null) {
            Log.Warn($"Escenario: no se encontró {typeName}.{fieldName}; ese tipo no se comparte");
            return;
        }

        Add(harmony, new Kind {
            Name = typeName, Short = shortName, Entry = entry, Seed = seed,
            State = c => Flag(Bool(field, c)),
            Fired = BrokenFired,
            Apply = apply
        });
    }

    private static void Add(Harmony harmony, Kind kind) {
        kind.Type = AccessTools.TypeByName(kind.Name);
        if (kind.Type != null) {
            SharedTypes.Add(kind.Type);
            RoomIndex.Track(kind.Type);
        }

        if (kind.Type == null) {
            Log.Warn($"Escenario: no se encontró el tipo {kind.Name}; no se comparte");
            return;
        }

        kind.Method = kind.Entry switch {
            Entry.Hit => AccessTools.Method(kind.Type, "Hit", new[] { typeof(HitInstance) }),
            Entry.Trigger => AccessTools.Method(kind.Type, "OnTriggerEnter2D", new[] { typeof(Collider2D) }),
            Entry.Method => AccessTools.Method(kind.Type, kind.MethodName, kind.MethodArgs ?? Type.EmptyTypes),
            // DoCut es el que corta (también los hijos) y pone isCut; Cut solo cambia los sprites
            _ => AccessTools.Method(kind.Type, "DoCut", new[] { typeof(Collider2D) })
        };
        if (kind.Method == null || kind.Method.DeclaringType != kind.Type && kind.Entry != Entry.Method || ByMethod.ContainsKey(kind.Method)) {
            Log.Warn($"Escenario: {kind.Name} no tiene su propio {(kind.Entry switch { Entry.Hit => "Hit", Entry.Trigger => "OnTriggerEnter2D", Entry.Method => kind.MethodName, _ => "DoCut" })}; no se comparte");
            return;
        }

        kind.Reached ??= (c, _) => BrokenReached(kind, c);
        kind.Apply ??= (c, p) => kind.Entry == Entry.Hit ? InvokeHit(c, p, forceGeneric: false) : InvokeTrigger(c, p, SharpTag);
        kind.Id = (byte) (Kinds.Count + 1);
        try {
            if (kind.Entry == Entry.Hit) {
                harmony.Patch(kind.Method, prefix: new HarmonyMethod(typeof(SceneryBreaks), nameof(HitPrefix)),
                    finalizer: new HarmonyMethod(typeof(SceneryBreaks), nameof(HitFinalizer)));
            } else if (kind.Entry == Entry.Method) {
                harmony.Patch(kind.Method, prefix: new HarmonyMethod(typeof(SceneryBreaks), nameof(MethodPrefix)),
                    finalizer: new HarmonyMethod(typeof(SceneryBreaks), nameof(MethodFinalizer)));
            } else {
                harmony.Patch(kind.Method, prefix: new HarmonyMethod(typeof(SceneryBreaks), nameof(TouchPrefix)),
                    finalizer: new HarmonyMethod(typeof(SceneryBreaks), nameof(TouchFinalizer)));
            }
        } catch (Exception e) {
            Log.Warn($"Escenario: no se pudo vigilar {kind.Name} ({e.GetType().Name}: {e.Message}); no se comparte");
            return;
        }

        Kinds.Add(kind);
        ByMethod[kind.Method] = kind;
    }

    public static void Install(Harmony harmony) {
        RoomIndex.Track<PlayMakerFSM>();
        Define(harmony);
        DefineFsms();
        var names = new List<string>();
        foreach (var kind in Kinds) {
            names.Add(kind.Name);
        }

        foreach (var kind in FsmKinds) {
            names.Add("FSM " + (kind.Matches != null ? $"{kind.Fsm} ({kind.Short})" : kind.Fsm));
        }

        Log.Info($"Escenario compartido: {Kinds.Count + FsmKinds.Count} tipos ({string.Join(", ", names)})");
    }

    // =====================================================================================================
    // Enviar
    // =====================================================================================================

    private static bool Watching(Component instance, MethodBase method, out Kind kind) {
        kind = null;
        return _active != null && !_applying && instance != null && method != null && ByMethod.TryGetValue(method, out kind) &&
               !Coop.IsMirrorCopy(instance.transform);
    }

    private static void HitPrefix(Component __instance, MethodBase __originalMethod, HitInstance __0, out Snap __state) {
        __state = default;
        try {
            if (!Watching(__instance, __originalMethod, out var kind) || __0.Source == null || Coop.IsMirrorCopy(__0.Source.transform)) {
                return;
            }

            __state.Active = true;
            __state.Before = kind.State(__instance);
            if (kind.Seed && !kind.Reached(__instance, 0)) {
                __state.Path = LootSeeds.RoomPath(__instance.transform);
                __state.Scope = LootSeeds.Begin("scenery|" + kind.Name + "|" + __state.Path);
            }
        } catch (Exception e) {
            Warn("al mirar un golpe", e);
        }
    }

    private static Exception HitFinalizer(Exception __exception, Component __instance, MethodBase __originalMethod, HitInstance __0,
        Snap __state) {
        try {
            __state.Scope.Dispose();
            if (__exception == null && __state.Active && ByMethod.TryGetValue(__originalMethod, out var kind)) {
                var after = kind.State(__instance);
                if (kind.Fired(__state.Before, after)) {
                    var source = __0.Source != null ? (Vector2) __0.Source.transform.position : (Vector2) __instance.transform.position;
                    _active?.Send(kind, __instance, __state.Path, __state.Scope.Active ? __state.Scope.Seed : 0, source, __0.Direction,
                        (byte) __0.AttackType, __0.DamageDealt, __0.IsNailTag, __0.IsHeroDamage, __0.MagnitudeMultiplier, after);
                }
            }
        } catch (Exception e) {
            Warn("al avisar de un golpe", e);
        }

        return __exception;
    }

    private static void TouchPrefix(Component __instance, MethodBase __originalMethod, Collider2D __0, out Snap __state) {
        __state = default;
        try {
            if (!Watching(__instance, __originalMethod, out var kind)) {
                return;
            }

            // Sin quien toca (GrassCut.BreakSelf) o una marioneta: no es de aquí
            if (kind.Entry == Entry.Trigger && (__0 == null || Coop.IsMirrorCopy(__0.transform))) {
                return;
            }

            if (kind.Entry == Entry.Cut && __0 != null && Coop.IsMirrorCopy(__0.transform)) {
                return;
            }

            __state.Active = true;
            __state.Before = kind.State(__instance);
            // El contacto salta cada vez que algo entra en la hierba: solo se siembra el corte de verdad (o el rompible por
            // contacto que aún está entero: lo que suelta sale igual en todos los PC)
            if (kind.Seed && kind.Entry is Entry.Cut or Entry.Trigger && __state.Before == 0) {
                __state.Path = LootSeeds.RoomPath(__instance.transform);
                __state.Scope = LootSeeds.Begin("scenery|" + kind.Name + "|" + __state.Path);
            }
        } catch (Exception e) {
            Warn("al mirar un contacto", e);
        }
    }

    private static Exception TouchFinalizer(Exception __exception, Component __instance, MethodBase __originalMethod, Collider2D __0,
        Snap __state) {
        try {
            __state.Scope.Dispose();
            if (__exception == null && __state.Active && ByMethod.TryGetValue(__originalMethod, out var kind)) {
                var after = kind.State(__instance);
                if (kind.Fired(__state.Before, after)) {
                    var source = __0 != null ? (Vector2) __0.transform.position : (Vector2) __instance.transform.position;
                    _active?.Send(kind, __instance, __state.Path, __state.Scope.Active ? __state.Scope.Seed : 0, source, 0f, 0, 1, false,
                        true, 1f, after);
                }
            }
        } catch (Exception e) {
            Warn("al avisar de un contacto", e);
        }

        return __exception;
    }

    private static void MethodPrefix(Component __instance, MethodBase __originalMethod, object[] __args, out Snap __state) {
        __state = default;
        try {
            if (!Watching(__instance, __originalMethod, out var kind)) {
                return;
            }

            __state.Active = true;
            __state.Before = kind.State(__instance);
            if (kind.ArgTarget != null) {
                __state.HasArg = true;
                __state.Arg = kind.ArgTarget(__args);
            }

            __state.ArgSource = kind.ArgSource != null ? kind.ArgSource(__args) : (Vector2) __instance.transform.position;
        } catch (Exception e) {
            Warn("al mirar una activación", e);
        }
    }

    private static Exception MethodFinalizer(Exception __exception, Component __instance, MethodBase __originalMethod, Snap __state) {
        try {
            if (__exception == null && __state.Active && ByMethod.TryGetValue(__originalMethod, out var kind)) {
                var after = kind.State(__instance);
                if (kind.Fired(__state.Before, after)) {
                    _active?.Send(kind, __instance, null, 0, __state.ArgSource, 0f, 0, 0, false, false, 1f,
                        __state.HasArg ? __state.Arg : after);
                }
            }
        } catch (Exception e) {
            Warn("al avisar de una activación", e);
        }

        return __exception;
    }

    /// <summary>Llama a un método (también privado) del objeto; false si no existe.</summary>
    private static bool Call(Component c, string name, params object[] args) {
        var types = new Type[args.Length];
        for (var i = 0; i < args.Length; i++) {
            types[i] = args[i].GetType();
        }

        var method = AccessTools.Method(c.GetType(), name, types);
        if (method == null) {
            return false;
        }

        method.Invoke(c, args);
        return true;
    }

    private static bool _warned;

    private static void Warn(string what, Exception e) {
        if (_warned) {
            return;
        }

        _warned = true;
        Log.Warn($"Escenario: error {what} ({e.GetType().Name}: {e.Message}); se sigue sin compartir ese corte");
    }

    private void Send(Kind kind, Component instance, string path, int seed, Vector2 source, float direction, byte attackType, int damage,
        bool nailTag, bool heroDamage, float magnitude, int target) {
        if (_session == null || !_session.CanSend) {
            return;
        }

        var scene = LootSeeds.SceneName();
        path ??= LootSeeds.RoomPath(instance.transform);
        if (scene.Length == 0 || Encoding.UTF8.GetByteCount(path) > MaxPathBytes || Encoding.UTF8.GetByteCount(scene) > MaxSceneBytes) {
            return;
        }

        try {
            var writer = _session.Begin(Message);
            writer.WriteByte(kind.Id);
            writer.WriteString(scene);
            writer.WriteString(path);
            writer.WriteInt(seed);
            writer.WriteFloat(source.x);
            writer.WriteFloat(source.y);
            writer.WriteFloat(direction);
            writer.WriteByte(attackType);
            writer.WriteShort((short) Mathf.Clamp(damage, 0, 1000));
            writer.WriteByte((byte) ((nailTag ? 1 : 0) | (heroDamage ? 2 : 0)));
            writer.WriteFloat(magnitude);
            writer.WriteInt(target);
            _session.End();
        } catch (Exception e) {
            Log.Error($"Escenario: no se pudo enviar {kind.Short} en {scene}/{path}", e);
            return;
        }

        _sent[kind.Id]++;
        Note($"Escenario: envío {kind.Short} ({kind.Name}) en {scene}/{path}");
    }

    private void Note(string line) {
        if (_logged < LogPerScene) {
            _logged++;
            Log.Info(line);
        }
    }

    // =====================================================================================================
    // Recibir
    // =====================================================================================================

    public void Attach(GameSession session) {
        _session = session;
        _active = Kinds.Count + FsmKinds.Count > 0 ? this : null;
        Clear();
        session.On(Message, OnMessage);
    }

    public void Detach() {
        _session?.On(Message, null);
        if (_active == this) {
            _active = null;
        }

        _session = null;
        Clear();
        Array.Clear(_sent, 0, _sent.Length);
        Array.Clear(_applied, 0, _applied.Length);
        Array.Clear(_dropped, 0, _dropped.Length);
        Array.Clear(_sentFsm, 0, _sentFsm.Length);
        Array.Clear(_appliedFsm, 0, _appliedFsm.Length);
        Array.Clear(_droppedFsm, 0, _droppedFsm.Length);
    }

    private void Clear() {
        _pending.Clear();
        _map.Clear();
        _fsmMap.Clear();
        Expected.Clear();
        BridgeSides.Clear();
        PaidTollBenches.Clear();
        _mapStale = true;
        _indexStep = 0;
        _applying = false;
        _scene = string.Empty;
    }

    private static Kind KindById(byte id) => id >= 1 && id <= Kinds.Count ? Kinds[id - 1] : null;

    private static bool Valid(float value, float limit) => !float.IsNaN(value) && !float.IsInfinity(value) && Mathf.Abs(value) <= limit;

    private void OnMessage(SessionPlayer from, PacketReader reader) {
        var id = reader.ReadByte();
        var kind = KindById(id);
        var fsmKind = FsmKindById(id);
        var p = new Pending {
            Kind = kind,
            FsmKind = fsmKind,
            Scene = reader.ReadString(MaxSceneBytes),
            Path = reader.ReadString(MaxPathBytes),
            Seed = reader.ReadInt(),
            Source = new Vector2(reader.ReadFloat(), reader.ReadFloat()),
            Direction = reader.ReadFloat(),
            AttackType = reader.ReadByte(),
            Damage = reader.ReadShort()
        };
        var flags = reader.ReadByte();
        p.NailTag = (flags & 1) != 0;
        p.HeroDamage = (flags & 2) != 0;
        p.Magnitude = reader.ReadFloat();
        p.Target = reader.ReadInt();
        if (kind == null && fsmKind == null || from == null || from.IsLocal || p.Scene.Length == 0 || p.Path.Length == 0 || _pending.Count >= MaxPending ||
            !Valid(p.Source.x, 100000f) || !Valid(p.Source.y, 100000f) || !Valid(p.Direction, 1000f) || !Valid(p.Magnitude, 100f) ||
            p.Damage < 0 || p.Damage > 1000 || p.AttackType > 64 || fsmKind is not { WideTarget: true } && (p.Target < -1 || p.Target > 10000)) {
            return;
        }

        p.Expires = Time.unscaledTime + PendingSeconds;
        _pending.Add(p);
    }

    /// <summary>Llamar cada frame con la sala actual.</summary>
    public void Update(string scene) {
        if (_session == null) {
            return;
        }

        if (scene != _scene) {
            _scene = scene;
            _mapStale = true;
            _indexStep = 0;
            _logged = 0;
            Expected.Clear();
            _settling.Clear();
            Slides.Clear();
            // Los bancos de peaje de salas ya descargadas (no todo: al reaparecer sentado en uno, «On Bench» puede entrar
            // mientras carga, antes de que aquí cambie la sala)
            PaidTollBenches.RemoveWhere(fsm => fsm == null || fsm.GameObject == null);
        }

        if (_settling.Count > 0) {
            TickSettling();
        }

        if (Slides.Count > 0) {
            TickSlides();
        }

        if (_pending.Count == 0 && !_mapStale) {
            return;
        }

        var gm = GameManager.instance;
        if (HeroController.instance == null || gm == null || gm.IsInSceneTransition || scene.Length == 0) {
            return;
        }

        // Un trozo del índice por frame, y no en el mismo que otra búsqueda grande de la sala (RoomWork)
        if (_mapStale && RoomWork.TryClaim()) {
            IndexStep();
        }

        if (_pending.Count == 0) {
            return;
        }

        var now = Time.unscaledTime;
        for (var i = 0; i < _pending.Count; i++) {
            var p = _pending[i];
            if (p.Scene != scene || now > p.Expires) {
                if (p.Kind != null) {
                    _dropped[p.Kind.Id]++;
                } else {
                    _droppedFsm[p.FsmKind.Id - FsmIdBase]++;
                }

                if (p.Scene == scene) {
                    Note($"Escenario: se descarta {(p.Kind != null ? p.Kind.Short : p.FsmKind.Short)} en {p.Scene}/{p.Path}: no se pudo aplicar a tiempo");
                }

                _pending.RemoveAt(i--);
                continue;
            }

            bool done;
            try {
                done = p.Kind != null ? TryApply(p) : TryApplyFsm(p);
            } catch (Exception e) {
                Log.Error($"Escenario: repetir {(p.Kind != null ? p.Kind.Short : p.FsmKind.Short)} en {p.Scene}/{p.Path}", e);
                if (p.Kind != null) {
                    _dropped[p.Kind.Id]++;
                } else {
                    _droppedFsm[p.FsmKind.Id - FsmIdBase]++;
                }

                done = true;
            }

            if (done) {
                _pending.RemoveAt(i--);
            }
        }
    }

    private bool TryApply(Pending p) {
        var component = Find(p.Kind, p.Path, out var gone);
        if (gone) {
            // Estaba en la sala y ya no existe: se destruyó al romperse aquí (la hierba con GrassCut)
            _applied[p.Kind.Id]++;
            return true;
        }

        if (component == null) {
            return false;
        }

        if (p.Kind.Reached(component, p.Target)) {
            if (!p.Tried) {
                _applied[p.Kind.Id]++;
            }

            return true;
        }

        p.Tried = true;
        var done = false;
        _applying = true;
        var scope = p.Seed != 0 ? LootSeeds.Exact(p.Seed) : default;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try {
            // Lo que viene de otro PC no hace vibrar el mando de aquí
            PartnerVibration.Mute(() => done = p.Kind.Apply(component, p));
        } finally {
            scope.Dispose();
            _applying = false;
        }

        SlowApply(watch, p.Kind.Short, p.Scene, p.Path);

        if (done) {
            _applied[p.Kind.Id]++;
            Note($"Escenario: {p.Kind.Short} ({p.Kind.Name}) se repite aquí en {p.Scene}/{p.Path}");
        }

        return done;
    }

    // =====================================================================================================
    // FSM del escenario (paredes y suelos que se agrietan, bolsas flotantes, enredaderas)
    // =====================================================================================================

    /// <summary>
    /// Un tipo de FSM del escenario: en qué estados se avisa (un golpe que agrieta, una rotura que no se guarda), qué número
    /// viaja (golpes que le quedan, golpes dados) y cómo se lleva la FSM del otro PC hasta ahí. La rotura final de paredes y
    /// suelos es un dato guardado y ya llega por <see cref="RoomRecheck"/> (con su animación de rotura).
    /// </summary>
    private sealed class FsmKind {
        public byte Id;
        public string Fsm;
        public string Short;
        public Func<Fsm, FsmState, bool> Watch;
        public Func<Fsm, FsmState, int> Target;

        /// <summary>Quién golpeó (para colocar el efecto en el otro PC); sin esto, la posición del objeto.</summary>
        public Func<Fsm, GameObject> Source;

        public Func<Fsm, int, bool> Reached;
        public Func<Fsm, int, bool> Apply;

        /// <summary>Para nombres de FSM comunes («Control»): si esta FSM es de este tipo (por sus estados propios).</summary>
        public Func<Fsm, bool> Matches;

        /// <summary>
        /// Objetos que ruedan tras un golpe de aquí: cada cuadro, el objetivo que se manda cuando se paran (null: aún se mueven;
        /// con el segundo argumento a true, ya se acabó la espera y hay que dar uno).
        /// </summary>
        public Func<Fsm, bool, int?> Settled;

        /// <summary>El objetivo no es un contador pequeño sino un dato empaquetado: lo valida <see cref="Apply"/>.</summary>
        public bool WideTarget;

        public bool Is(Fsm fsm) => fsm.Name == Fsm && (Matches == null || Matches(fsm));
    }

    /// <summary>Los Id de las FSM van a partir de aquí (los de componentes, por debajo).</summary>
    private const byte FsmIdBase = 100;

    private const string ActivatedVariable = "Activated";
    private const string HitsVariable = "Hits";

    private static readonly List<FsmKind> FsmKinds = new();
    private static readonly HashSet<string> FsmNames = new();

    /// <summary>FSM a las que este PC les acaba de mandar el golpe de otro (su siguiente golpe no se vuelve a mandar).</summary>
    private static readonly Dictionary<Fsm, float> Expected = new();

    private const float ExpectSeconds = 1f;

    private static int IntVar(Fsm fsm, string name) => fsm.Variables.FindFsmInt(name)?.Value ?? 0;

    private static bool Activated(Fsm fsm) => fsm.Variables.FindFsmBool(ActivatedVariable) is { Value: true };

    private static string ActiveName(Fsm fsm) => fsm.ActiveState?.Name ?? string.Empty;

    private static bool Listens(Fsm fsm, string eventName) {
        var state = fsm.ActiveState;
        if (state == null) {
            return false;
        }

        foreach (var transition in state.Transitions) {
            if (transition.EventName == eventName) {
                return true;
            }
        }

        return false;
    }

    private static void DefineFsms() {
        FsmKinds.Clear();
        FsmNames.Clear();

        // Paredes rompibles: 4 golpes («Hits» baja); cada golpe que no rompe pasa por «Hit». Se repite con su evento de golpe
        // (NEEDLE), que no lee nada del atacante.
        AddFsm(new FsmKind {
            Fsm = "breakable_wall_v2", Short = "grieta en una pared",
            Watch = (_, state) => state.Name == "Hit",
            Target = (fsm, _) => IntVar(fsm, HitsVariable),
            Reached = (fsm, target) => Activated(fsm) || IntVar(fsm, HitsVariable) <= target,
            Apply = (fsm, target) => {
                if (Listens(fsm, "NEEDLE")) {
                    Expect(fsm);
                    fsm.Event("NEEDLE");
                }

                return Activated(fsm) || IntVar(fsm, HitsVariable) <= target;
            }
        });

        // Suelos de tablones: «Hits» sube de 0 a 3; «Hit 1» y «Hit 2» mueven los tablones. El golpe real se cancela si Hornet
        // local está lejos, así que se va directo al estado del golpe.
        AddFsm(new FsmKind {
            Fsm = "break_floor", Short = "tablones que ceden",
            Watch = (_, state) => state.Name is "Hit 1" or "Hit 2",
            Target = (_, state) => state.Name == "Hit 1" ? 1 : 2,
            Reached = (fsm, target) => Activated(fsm) || IntVar(fsm, HitsVariable) >= target,
            Apply = (fsm, target) => {
                if (ActiveName(fsm) == "Idle") {
                    var next = Math.Min(target, IntVar(fsm, HitsVariable) + 1);
                    Expect(fsm);
                    fsm.SetState("Hit " + next);
                }

                return Activated(fsm) || IntVar(fsm, HitsVariable) >= target;
            }
        });

        // Bolsas y cristales flotantes (FSM «Destroy» con «DAMAGED» en reposo): un golpe y se rompen (los cristales vuelven
        // a formarse solos). Las otras FSM «Destroy» (plataformas que rompe algo que cae, colmenas) no escuchan DAMAGED.
        AddFsm(new FsmKind {
            Fsm = "Destroy", Short = "bolsa flotante",
            Watch = (fsm, state) => state.Name == "Destroy" && fsm.GetState("Idle") is { } idle && HasTransition(idle, "DAMAGED"),
            Target = (_, _) => 1,
            Reached = (fsm, _) => ActiveName(fsm) != "Idle",
            Apply = (fsm, _) => {
                if (Listens(fsm, "DAMAGED")) {
                    Expect(fsm);
                    fsm.Event("DAMAGED");
                }

                return true;
            }
        });

        // Campanas colgantes de los santuarios (FSM «Break Threads»): cada golpe corta hilos («State» sube) y al cuarto, o con
        // un golpe fuerte, la campana cae y avanza la historia. Cuenta para todos: en el otro PC se salta «Hit» (que da seda
        // a la Hornet de ese PC) y se entra en «Choose State» con el mismo número, que corta los mismos hilos o suelta la
        // campana. El efecto se coloca con «Damage Source»: el objeto auxiliar puesto donde estaba quien golpeó.
        AddFsm(new FsmKind {
            Fsm = "Break Threads", Short = "golpe a una campana colgante",
            Watch = (_, state) => state.Name == "Hit",
            Target = (fsm, _) => fsm.Variables.FindFsmBool("Heavy Hit") is { Value: true }
                ? Math.Max(IntVar(fsm, "State"), IntVar(fsm, "Finish State"))
                : IntVar(fsm, "State"),
            Source = fsm => fsm.Variables.FindFsmGameObject("Damage Source")?.Value,
            Reached = (fsm, target) => IntVar(fsm, "State") >= target,
            Apply = (fsm, target) => {
                if (ActiveName(fsm) != "Inert" || fsm.GetState("Choose State") == null) {
                    return false;
                }

                var stateVar = fsm.Variables.FindFsmInt("State");
                if (stateVar == null) {
                    return true;
                }

                stateVar.Value = target;
                var source = fsm.Variables.FindFsmGameObject("Damage Source");
                if (source != null && _probe != null) {
                    source.Value = _probe;
                }

                Expect(fsm);
                fsm.SetState("Choose State");
                return true;
            }
        });

        // Bayas de musgo colgadas de una enredadera («moss_berry_fruit», FSM «Control»): un golpe de aguja («DAMAGED» en
        // «Idle») la suelta («Break») y sale volando al lado contrario de quien golpeó. En el otro PC no se veía caer y el
        // compañero no podía cogerla (reporte del 14/12): allí se entra en «Break» con el objeto auxiliar en el sitio de quien
        // golpeó («Damager»), y la baya sale igual. Cada jugador coge la suya.
        AddFsm(new FsmKind {
            Fsm = "Control", Short = "baya de una enredadera",
            Matches = fsm => HasStates(fsm, "Idle", "Break", "Activated") && fsm.Variables.FindFsmGameObject("Fruit") != null &&
                             fsm.Variables.FindFsmGameObject("Damager") != null,
            Watch = (_, state) => state.Name == "Break",
            Target = (_, _) => 1,
            Source = fsm => fsm.Variables.FindFsmGameObject("Damager")?.Value,
            Reached = (fsm, _) => ActiveName(fsm) != "Idle",
            Apply = (fsm, _) => {
                if (ActiveName(fsm) != "Idle") {
                    return true;
                }

                var damager = fsm.Variables.FindFsmGameObject("Damager");
                if (damager != null && _probe != null) {
                    damager.Value = _probe;
                }

                Expect(fsm);
                fsm.SetState("Break");
                return true;
            }
        });

        // Enredaderas que sostienen una plataforma: su «Hit» corta y le manda CUT al padre (la plataforma cae). El golpe real
        // mira la altura de Hornet local y el ataque: se va directo al corte.
        AddFsm(new FsmKind {
            Fsm = "Vine Cut", Short = "enredadera",
            Watch = (_, state) => state.Name == "Hit",
            Target = (_, _) => 1,
            Reached = (fsm, _) => ActiveName(fsm) != "Idle",
            Apply = (fsm, _) => {
                if (ActiveName(fsm) == "Idle") {
                    Expect(fsm);
                    fsm.SetState("Hit");
                }

                return true;
            }
        });

        DefineCutFsms();
        DefineContactFsms();
    }

    /// <summary>
    /// Paredes y matas que se cortan a golpes (FSM «Control» con «Strike», «Hit 1»…«Hit 4» y «End»): las enredaderas de musgo
    /// que cierran el paso a otra zona («Moss Vine Cluster», Tut_01), las de la bruja («Witch_Cluster_Vine»), las paredes de
    /// enredadera de un solo sentido («One Way VineWall») y las de ramas de Shellwood («Shellwood Twig Wall»). Cada golpe
    /// sube «Hits» y hace su animación parcial; el cuarto (o un golpe fuerte) hace la rotura con sus partículas, sonido y
    /// temblor, y se guarda. Solo llegaba el dato guardado: en el otro PC la pared desaparecía de golpe, sin animación.
    /// En el otro PC se va directo al estado del golpe («Strike» comprueba la distancia de la Hornet local y puede cancelar):
    /// «Hit N» con el mismo «Hits», y para la rotura «PD Bool» (o «Hit 4»), que sigue sola hasta «End».
    /// </summary>
    private static void DefineCutFsms() {
        AddFsm(new FsmKind {
            Fsm = "Control", Short = "pared que se corta a golpes",
            Matches = fsm => HasStates(fsm, "Strike", "Hit 1", "Hit 4", "End") && fsm.Variables.FindFsmInt(HitsVariable) != null,
            Watch = (_, state) => state.Name is "Hit 1" or "Hit 2" or "Hit 3" or "Hit 4",
            Target = (fsm, state) => state.Name == "Hit 4" ? 4 : Math.Max(1, Math.Min(3, IntVar(fsm, HitsVariable))),
            Reached = (fsm, target) => Activated(fsm) || IntVar(fsm, HitsVariable) >= target,
            Apply = (fsm, target) => {
                var current = ActiveName(fsm);
                if (current is "Pause" or "Init") {
                    return false;
                }

                if (Activated(fsm) || current is "Hit 4" or "End" or "End Pt" or "Activated" or "PD Bool") {
                    return true;
                }

                var hits = fsm.Variables.FindFsmInt(HitsVariable);
                if (target >= 4) {
                    hits.Value = 4;
                    Expect(fsm);
                    fsm.SetState(fsm.GetState("PD Bool") != null ? "PD Bool" : "Hit 4");
                    return true;
                }

                if (hits.Value >= target) {
                    return true;
                }

                hits.Value = target;
                var hitState = fsm.GetState("Hit " + target) != null ? "Hit " + target : "Hit 1";
                Expect(fsm);
                fsm.SetState(hitState);
                return true;
            }
        });

        // Bancos de peaje del Almacén (FSM «Behaviour (special)»: Confirm → Flip to Bench → Fade Bench Up → Wait For Sit,
        // On Bench al sentarse, Timer al levantarse y Flip To Toll). Se paga cada vez y solo lo paga quien se sienta; en el
        // otro PC seguía la máquina de peaje y el compañero se sentaba en el aire. Lo manda solo el PC que pagó: 1 = se da
        // la vuelta, 2 = se sienta, 0 = vuelve a ser peaje. Mientras está abierto, otro jugador de la sala también puede
        // sentarse en él, como en un banco normal
        AddFsm(new FsmKind {
            Fsm = "Behaviour (special)", Short = "banco de peaje",
            Matches = fsm => HasStates(fsm, "Flip to Bench", "Fade Bench Up", "Wait For Sit", "On Bench", "Flip To Toll"),
            Watch = (fsm, state) => {
                switch (state.Name) {
                    case "Flip to Bench" when PreviousName(fsm) == "Confirm":
                        PaidTollBenches.Add(fsm);
                        return true;
                    case "On Bench":
                        // Sentarse en un banco que abrió otro también lo hace de este PC (manda él cuando se levante)
                        PaidTollBenches.Add(fsm);
                        return true;
                    case "Flip To Toll":
                        return PaidTollBenches.Remove(fsm);
                    default:
                        return false;
                }
            },
            Target = (_, state) => state.Name switch { "Flip to Bench" => 1, "On Bench" => 2, _ => 0 },
            Reached = (fsm, target) => target switch {
                1 => ActiveName(fsm) is not ("Inert" or "Init" or "Confirm" or "Inspect" or "End Interaction"),
                2 => ActiveName(fsm) is "On Bench" or "Start Sitting",
                _ => ActiveName(fsm) is "Flip To Toll" or "Inert"
            },
            Apply = (fsm, target) => {
                var current = ActiveName(fsm);
                if (current is "Init" || PaidTollBenches.Contains(fsm)) {
                    // Sin cargar todavía, o el jugador de aquí está sentado en él: manda este PC
                    return current is not "Init";
                }

                switch (target) {
                    case 1 when current is "Inert" or "Confirm" or "Inspect" or "End Interaction" or "Flip To Toll":
                        fsm.SetState("Flip to Bench");
                        break;
                    case 2 when current is "Flip to Bench" or "Fade Bench Up" or "Wait For Sit" or "Timer":
                        fsm.SetState("On Bench");
                        break;
                    case 2 when current is not ("On Bench" or "Start Sitting"):
                        // Ya se había dado la vuelta otra vez aquí: aparece con el compañero sentado, como al cargar la sala
                        fsm.SetState("Start Sitting");
                        break;
                    case 0 when current is "On Bench" or "Start Sitting" or "Timer" or "Wait For Sit" or "Fade Bench Up":
                        fsm.SetState("Flip To Toll");
                        break;
                }

                return true;
            }
        });

        // Rocas con rosarios (FSM «Geo Rock», componente GeoRock): cada golpe sacude y suelta rosarios; al último se rompe
        // («Destroy»). En el otro PC: el golpe se repite con su sacudida y la rotura va por «Heavy Break» (→ «Destroy»), que
        // no mira de qué lado está la Hornet local.
        AddFsm(new FsmKind {
            Fsm = "Geo Rock", Short = "roca con rosarios",
            Watch = (fsm, state) => state.Name == "Destroy" || state.Name == "Hit" && PreviousName(fsm) is "Idle" or "Gleam",
            Target = (_, state) => state.Name == "Destroy" ? 2 : 1,
            Reached = (fsm, target) => target == 1 ? ActiveName(fsm) is not ("Idle" or "Gleam") : ActiveName(fsm) is "Destroy" or "Broken",
            Apply = (fsm, target) => {
                var current = ActiveName(fsm);
                if (current is "Broken" or "Destroy" or "State 1") {
                    return true;
                }

                if (current is not ("Idle" or "Gleam")) {
                    return target == 1;
                }

                Expect(fsm);
                if (target == 2 && fsm.GetState("Heavy Break") != null) {
                    fsm.SetState("Heavy Break");
                } else if (fsm.GetState("Hit") != null) {
                    fsm.SetState("Hit");
                }

                return true;
            }
        });

        // Paredes de seda gruesa (FSM «Control» de «Thick Silk Vines»: Idle -DESTROY-> Destroy, con una habilidad de seda).
        AddFsm(new FsmKind {
            Fsm = "Control", Short = "pared de seda gruesa",
            Matches = fsm => HasStates(fsm, "Idle", "Destroy", "Activate") && fsm.GameObject != null &&
                             fsm.GameObject.name.IndexOf("Silk Vines", StringComparison.Ordinal) >= 0,
            Watch = (fsm, state) => state.Name == "Destroy" && PreviousName(fsm) == "Idle",
            Target = (_, _) => 1,
            Reached = (fsm, _) => ActiveName(fsm) is not ("Idle" or "Init"),
            Apply = (fsm, _) => {
                if (ActiveName(fsm) == "Init") {
                    return false;
                }

                if (Listens(fsm, "DESTROY")) {
                    Expect(fsm);
                    fsm.Event("DESTROY");
                }

                return true;
            }
        });
    }

    /// <summary>Si la FSM tiene todos estos estados (para reconocer una «Control» concreta entre las muchas del juego).</summary>
    private static bool HasStates(Fsm fsm, params string[] names) {
        foreach (var name in names) {
            if (fsm.GetState(name) == null) {
                return false;
            }
        }

        return true;
    }

    private static string PreviousName(Fsm fsm) => fsm.PreviousActiveState?.Name ?? string.Empty;

    /// <summary>Una plataforma que se desmorona (Crumble Antic → Break → se rehace sola), con el nombre de FSM dado.</summary>
    private static FsmKind CrumbleKind(string fsmName, string shortName, Func<Fsm, bool> matches) => new() {
        Fsm = fsmName, Short = shortName, Matches = matches,
        Watch = (fsm, state) => state.Name == "Crumble Antic" || state.Name == "Break" && PreviousName(fsm) == "Idle",
        Target = (_, state) => state.Name == "Break" ? 2 : 1,
        Reached = (fsm, _) => ActiveName(fsm) is not ("Idle" or "Init" or "Check Collision" or "Check Collision 2" or "Try H Crumble"),
        Apply = (fsm, target) => {
            var current = ActiveName(fsm);
            if (current == "Init") {
                return false;
            }

            if (current is "Idle" or "Check Collision" or "Check Collision 2" or "Try H Crumble") {
                Expect(fsm);
                fsm.SetState(target == 2 ? "Break" : "Crumble Antic");
            }

            return true;
        }
    };

    /// <summary>
    /// Plataformas, derrumbes, rocas y paredes que reaccionan solo a la Hornet de cada PC (pisarlas, chocar, pasar cerca): lo
    /// que dispara un jugador se repite en los demás llevando la FSM al primer estado de la rotura; desde ahí sigue sola con
    /// sus esperas.
    /// </summary>
    private static void DefineContactFsms() {
        // Plataformas de hueso que se desmoronan al pisarlas (Crumble Antic → Break → se rehacen solas). Un golpe de cabeza
        // desde abajo (BONK) salta directo a «Break».
        AddFsm(CrumbleKind("bone_crumble_plat", "plataforma de hueso que se desmorona", null));

        // Las mismas plataformas con otro nombre de FSM (Abismo, Cima): «Control» con los estados del desmoronamiento
        AddFsm(CrumbleKind("Control", "plataforma que se desmorona (FSM Control)",
            fsm => HasStates(fsm, "Crumble Antic", "Break", "Core Antic", "Check Collision")));

        // Trampas del laberinto de polvo (Dust_Maze_*): la placa saca los pinchos al pisarla (STEP) y el que cae se suelta
        // cuando alguien pasa por debajo (FALL). Las dispara la Hornet de cada PC: se repiten con su animación en los demás.
        AddFsm(new FsmKind {
            Fsm = "Control", Short = "placa de pinchos del laberinto",
            Matches = fsm => HasStates(fsm, "Step", "Activate Spikes", "Damager On"),
            Watch = (fsm, state) => state.Name == "Step" && PreviousName(fsm) is "Idle" or "",
            Target = (_, _) => 1,
            Reached = (fsm, _) => ActiveName(fsm) is not ("Idle" or "Init"),
            Apply = (fsm, _) => {
                var current = ActiveName(fsm);
                if (current == "Init") {
                    return false;
                }

                if (current == "Idle") {
                    Expect(fsm);
                    fsm.SetState("Step");
                }

                return true;
            }
        });
        AddFsm(new FsmKind {
            Fsm = "Control", Short = "pinchos que caen del laberinto",
            Matches = fsm => HasStates(fsm, "Idle", "Fall Antic", "Fall", "Land") && fsm.GetState("Damager On") == null,
            Watch = (fsm, state) => state.Name == "Fall Antic" && PreviousName(fsm) is "Idle" or "",
            Target = (_, _) => 1,
            Reached = (fsm, _) => ActiveName(fsm) is not ("Idle" or "Init"),
            Apply = (fsm, _) => {
                var current = ActiveName(fsm);
                if (current == "Init") {
                    return false;
                }

                if (current == "Idle") {
                    Expect(fsm);
                    fsm.SetState("Fall Antic");
                }

                return true;
            }
        });

        // El puente roto de Bonetown y de la entrada de Moss Grotto (FSM «Control»: choques y golpes suman «Impacts» hasta
        // «Break», que lo hunde y marca «fixerBridgeBroken»). Cada Hornet lo golpea en su PC: la rotura se repite en los demás.
        AddFsm(new FsmKind {
            Fsm = "Control", Short = "puente que se rompe",
            Matches = fsm => HasStates(fsm, "Impact?", "Strike", "Break", "Broken", "End Breaking"),
            Watch = (_, state) => state.Name == "Break",
            Target = (_, _) => 1,
            Reached = (fsm, _) => ActiveName(fsm) is "Break" or "End Breaking" or "Broken",
            Apply = (fsm, _) => {
                var current = ActiveName(fsm);
                if (current is "Init" or "Check") {
                    return false;
                }

                if (current is not ("Break" or "End Breaking" or "Broken")) {
                    Expect(fsm);
                    fsm.SetState("Break");
                }

                return true;
            }
        });

        // Placas de las trampas de los cazadores (Ant_04, Ant_17, Ant_20, Ant_21, Bone_East_17b/18/18b; FSM «Control»: Idle
        // -STEP-> Cam Check → Step → Activate Device, que manda ACTIVATE a su hoz o su jaula). La pisa la Hornet local: sin
        // repetirla, en el otro PC la hoz no cortaba ni caía la jaula. Se repite desde «Step» (sin mirar la cámara de aquí);
        // la placa se rearma sola cuando no hay nadie encima, como en el juego.
        AddFsm(new FsmKind {
            Fsm = "Control", Short = "placa de trampa de cazador",
            Matches = fsm => HasStates(fsm, "Cam Check", "Step", "Activate Device", "Wait For Hero Clear"),
            Watch = (fsm, state) => state.Name == "Step" && PreviousName(fsm) is "Cam Check" or "Idle",
            Target = (_, _) => 1,
            Reached = (fsm, _) => ActiveName(fsm) is not ("Idle" or "Init" or "Pause" or "Cam Check"),
            Apply = (fsm, _) => {
                var current = ActiveName(fsm);
                if (current is "Init" or "Pause") {
                    return false;
                }

                if (current is "Idle" or "Cam Check") {
                    Expect(fsm);
                    fsm.SetState("Step");
                }

                return true;
            }
        });

        // Jaulas de los cazadores (FSM «Control»: ACTIVATE → Range Check → Capture o Miss; Idle -HIT-> Hit, que resta
        // «Hits»; al acabarlos, Break la rompe y suelta a quien estaba dentro). Atrapa a la Hornet de cada PC que está en su
        // rango; en los demás cae vacía y la atrapada se ve dentro por su posición. Los golpes los da la Hornet de fuera en
        // su PC: se repiten con lo que le queda («Hits») y la rotura, para que se rompa en todos y suelte a la de dentro.
        AddFsm(new FsmKind {
            Fsm = "Control", Short = "jaula de cazador",
            Matches = fsm => HasStates(fsm, "Range Check", "Capture", "Miss", "Break") && fsm.Variables.FindFsmInt(HitsVariable) != null,
            Watch = (_, state) => state.Name is "Hit" or "Break" or "Heavy Break",
            Target = (fsm, state) => state.Name == "Hit" ? 100 - Math.Max(0, Math.Min(99, IntVar(fsm, HitsVariable))) : 1000,
            Reached = (fsm, target) => ActiveName(fsm) is "Break" or "Heavy Break" or "Activated" ||
                                       target < 1000 && 100 - IntVar(fsm, HitsVariable) >= target,
            Apply = (fsm, target) => {
                var current = ActiveName(fsm);
                if (current is "Pause" or "Init") {
                    return false;
                }

                if (current is "Break" or "Heavy Break" or "Activated") {
                    return true;
                }

                // Con los eventos del juego, como un golpe de verdad: con SetState la rotura pasaba dentro de «Hit» y sus
                // acciones de después (la animación «Cage Hit») tapaban la de la jaula rota, que se veía entera.
                var hits = fsm.Variables.FindFsmInt(HitsVariable);
                var remaining = target >= 1000 ? 0 : 100 - target;
                if (hits.Value <= remaining && target < 1000) {
                    return true;
                }

                if (current != "Idle") {
                    // Aún con el golpe anterior: se reintenta
                    return false;
                }

                Expect(fsm);
                if (target >= 1000) {
                    // «Heavy Break» pone los golpes a 0 y pasa por «Hit», que la rompe
                    fsm.Event("BREAK");
                    return true;
                }

                // «Hit» resta uno al entrar
                hits.Value = remaining + 1;
                fsm.Event("HIT");
                return true;
            }
        });

        // Plataformas de musgo, lava, hueso o roca que se hunden al pisarlas (FSM «Control»: Drop Antic → Drop → Return).
        AddFsm(new FsmKind {
            Fsm = "Control", Short = "plataforma que se hunde",
            Matches = fsm => HasStates(fsm, "Drop Antic", "Return Antic", "Bubble Up"),
            Watch = (fsm, state) => state.Name == "Drop Antic" && PreviousName(fsm) == "Idle",
            Target = (_, _) => 1,
            Reached = (fsm, _) => ActiveName(fsm) is not ("Idle" or "Init"),
            Apply = (fsm, _) => {
                var current = ActiveName(fsm);
                if (current == "Init") {
                    return false;
                }

                if (current == "Idle") {
                    Expect(fsm);
                    fsm.SetState("Drop Antic");
                }

                return true;
            }
        });

        // Suelos que se derrumban al tocarlos (Collapser: se guarda roto). Se manda su evento BREAK, que respeta la variante
        // de metal y pone «Activated».
        AddFsm(new FsmKind {
            Fsm = "Control", Short = "suelo que se derrumba",
            Matches = fsm => HasStates(fsm, "Antic Type", "Break Sfx", "Activate"),
            Watch = (_, state) => state.Name == "Antic Type",
            Target = (_, _) => 1,
            Reached = (fsm, _) => Activated(fsm) || ActiveName(fsm) is not ("Idle" or "Pause"),
            Apply = (fsm, _) => {
                if (ActiveName(fsm) == "Pause") {
                    return false;
                }

                if (Listens(fsm, "BREAK")) {
                    Expect(fsm);
                    fsm.Event("BREAK");
                }

                return true;
            }
        });

        // Rocas y estalactitas que caen (Bone_Boulder): tiemblan al azar y caen cuando Hornet pasa por debajo. Solo viaja la
        // caída; el temblor de espera es adorno de cada PC.
        AddFsm(new FsmKind {
            Fsm = "Control", Short = "roca que cae",
            Matches = fsm => HasStates(fsm, "Drop Antic", "Drop Skip", "Idle Inert", "Lava Splash"),
            Watch = (fsm, state) => state.Name == "Drop Antic" && PreviousName(fsm) is "Idle" or "Shake" or "Drop Skip",
            Target = (_, _) => 1,
            Reached = (fsm, _) => ActiveName(fsm) is not ("Idle" or "Shake" or "Idle Inert" or "Init"),
            Apply = (fsm, _) => {
                var current = ActiveName(fsm);
                if (current == "Init") {
                    return false;
                }

                if (current is "Idle" or "Shake" or "Idle Inert") {
                    Expect(fsm);
                    fsm.SetState(current == "Idle Inert" ? "Drop Skip" : "Drop Antic");
                }

                return true;
            }
        });

        // Paredes de ramas que explotan (explode_wall, FSM «Control»: Strike → Rumble → Explode; se guarda). Se manda STRIKE.
        AddFsm(new FsmKind {
            Fsm = "Control", Short = "pared que explota",
            Matches = fsm => HasStates(fsm, "Strike", "Rumble", "Explode", "Seq Rumble"),
            Watch = (fsm, state) => state.Name == "Strike" && PreviousName(fsm) == "Idle",
            Target = (_, _) => 1,
            Reached = (fsm, _) => Activated(fsm) || ActiveName(fsm) is not ("Idle" or "Init" or "Pause"),
            Apply = (fsm, _) => {
                if (ActiveName(fsm) is "Init" or "Pause") {
                    return false;
                }

                if (Listens(fsm, "STRIKE")) {
                    Expect(fsm);
                    fsm.Event("STRIKE");
                }

                return true;
            }
        });

        // Lámparas con ruedas (Cog_09, FSM «Tink Response»): cada golpe les da un impulso a un lado («Tink Left/Right») y si
        // caen por un borde se rompen. El que golpea manda el lado, dónde estaba la lámpara y su velocidad (la del golpe se
        // suma a la que ya llevaba); cuando se para, dónde quedó, y si se rompe, que se rompió. El otro PC la pone en el mismo
        // sitio, le da el mismo impulso y al final la desliza hasta donde paró allí. Los rebotes contra la pared («Bounce»)
        // no se mandan: cada PC los hace con su física y la posición final los corrige.
        AddFsm(new FsmKind {
            Fsm = "Tink Response", Short = "lámpara con ruedas", WideTarget = true,
            Matches = fsm => HasStates(fsm, "Tink Left", "Tink Right", "Bounce Left", "Break"),
            Watch = (fsm, state) => state.Name is "Tink Left" or "Tink Right" && PreviousName(fsm) is "Idle" or "Tink From Hero Dir" ||
                                    state.Name == "Break" && PreviousName(fsm) == "Idle",
            Target = (fsm, state) => {
                var go = fsm.GameObject;
                var x = go != null ? go.transform.position.x : 0f;
                if (state.Name == "Break") {
                    return PackRoll(x, 0f, true, true);
                }

                var body = go != null ? go.GetComponent<Rigidbody2D>() : null;
                return PackRoll(x, body != null ? body.linearVelocity.x : 0f, state.Name == "Tink Right", false);
            },
            Settled = (fsm, force) => {
                var go = fsm.GameObject;
                var body = go.GetComponent<Rigidbody2D>();
                var moving = ActiveName(fsm) != "Idle" || body != null && body.linearVelocity.sqrMagnitude > 0.0025f;
                return moving && !force ? null : PackRoll(go.transform.position.x, 0f, false, true);
            },
            Reached = (fsm, _) => ActiveName(fsm) == "Break",
            Apply = (fsm, target) => {
                var go = fsm.GameObject;
                if (ActiveName(fsm) == "Init" || go == null) {
                    return false;
                }

                var rest = (target & 2) != 0;
                var x = RollX(target);
                var transform = go.transform;
                var body = go.GetComponent<Rigidbody2D>();
                // Más lejos que esto no es la misma lámpara en el mismo sitio (otra versión de la sala): solo el golpe
                var near = Mathf.Abs(transform.position.x - x) < 20f;
                if (rest) {
                    if ((target & 1) != 0) {
                        // Se rompió allí (cayó por el borde): aquí también
                        StopSlide(fsm);
                        fsm.Event("LAND");
                    } else if (near) {
                        StartSlide(fsm, body, transform, x);
                    }

                    return true;
                }

                StopSlide(fsm);
                if (near) {
                    // Desde el mismo sitio y con la misma velocidad que en el PC que golpeó
                    var position = transform.position;
                    transform.position = new Vector3(x, position.y, position.z);
                    if (body != null) {
                        body.position = new Vector2(x, body.position.y);
                        body.linearVelocity = new Vector2(RollSpeed(target), body.linearVelocity.y);
                    }
                }

                var eventName = (target & 1) != 0 ? "TINK RIGHT" : "TINK LEFT";
                if (Listens(fsm, eventName)) {
                    fsm.Event(eventName);
                    // Si el estado no cambió durante el evento, lo hará después: ese cambio no se vuelve a mandar
                    if (!_applyingEntered) {
                        Expect(fsm);
                    }
                }

                return true;
            }
        });
    }

    private static bool HasTransition(FsmState state, string eventName) {
        foreach (var transition in state.Transitions) {
            if (transition.EventName == eventName) {
                return true;
            }
        }

        return false;
    }

    private static void AddFsm(FsmKind kind) {
        kind.Id = (byte) (FsmIdBase + FsmKinds.Count);
        FsmKinds.Add(kind);
        FsmNames.Add(kind.Fsm);
    }

    private static FsmKind FsmKindById(byte id) => id >= FsmIdBase && id - FsmIdBase < FsmKinds.Count ? FsmKinds[id - FsmIdBase] : null;

    /// <summary>
    /// Cuándo se repitió aquí por última vez una FSM de escenario de otro PC (un puente que se rompe, una plataforma que cae).
    /// <see cref="RoomRecheck"/> no vuelve a mirar como al cargar la sala lo que guarda ese cambio mientras se anima.
    /// </summary>
    internal static float LastFsmRepeat { get; private set; } = float.NegativeInfinity;

    /// <summary>Bancos de peaje del Almacén que abrió (pagó) o en los que se sentó el jugador de este PC: los manda él.</summary>
    private static readonly HashSet<Fsm> PaidTollBenches = new();

    private static void Expect(Fsm fsm) => Expected[fsm] = Time.unscaledTime + ExpectSeconds;

    private static bool ConsumeExpected(Fsm fsm) {
        if (Expected.Count == 0 || !Expected.TryGetValue(fsm, out var until)) {
            return false;
        }

        Expected.Remove(fsm);
        return Time.unscaledTime <= until;
    }

    /// <summary>Si alguna FSM con este nombre es del escenario compartido (lo pregunta el parche de estados de LootHooks).</summary>
    public static bool WatchesFsm(string name) => _active != null && name != null && FsmNames.Contains(name);

    /// <summary>Una FSM del escenario de este PC entró en un estado: si es un golpe de aquí, se avisa.</summary>
    public static void OnStateEntered(Fsm fsm, FsmState state) {
        var sync = _active;
        if (_applying && fsm == _applyingFsm) {
            _applyingEntered = true;
            // El estado esperado llegó ya durante el evento o el SetState: la marca de eco ya no hace falta, y si se quedaba
            // se tragaba el siguiente golpe de verdad de este PC. Solo con marca puesta (Watch del banco de peaje apunta
            // cosas y no debe llamarse al repetir)
            if (sync != null && state != null && Expected.ContainsKey(fsm)) {
                foreach (var kind in FsmKinds) {
                    if (kind.Is(fsm) && kind.Watch(fsm, state)) {
                        Expected.Remove(fsm);
                        break;
                    }
                }
            }
        }

        if (sync == null || fsm == null || state == null || _applying) {
            return;
        }

        var go = fsm.GameObject;
        if (go == null || Coop.IsMirrorCopy(go.transform)) {
            return;
        }

        foreach (var kind in FsmKinds) {
            if (!kind.Is(fsm) || !kind.Watch(fsm, state)) {
                continue;
            }

            if (ConsumeExpected(fsm)) {
                return;
            }

            var target = kind.Target(fsm, state);
            var source = kind.Source?.Invoke(fsm);
            sync.SendFsm(kind, go, target, source != null ? source.transform.position : go.transform.position);
            if (kind.Settled != null) {
                sync.Track(fsm, kind);
            }

            return;
        }
    }

    private void SendFsm(FsmKind kind, GameObject go, int target, Vector3 source) {
        if (_session == null || !_session.CanSend) {
            return;
        }

        var scene = LootSeeds.SceneName();
        var path = LootSeeds.RoomPath(go.transform);
        if (scene.Length == 0 || Encoding.UTF8.GetByteCount(path) > MaxPathBytes || Encoding.UTF8.GetByteCount(scene) > MaxSceneBytes) {
            return;
        }

        try {
            var writer = _session.Begin(Message);
            writer.WriteByte(kind.Id);
            writer.WriteString(scene);
            writer.WriteString(path);
            writer.WriteInt(0);
            writer.WriteFloat(source.x);
            writer.WriteFloat(source.y);
            writer.WriteFloat(0f);
            writer.WriteByte(0);
            writer.WriteShort(0);
            writer.WriteByte(0);
            writer.WriteFloat(1f);
            writer.WriteInt(target);
            _session.End();
        } catch (Exception e) {
            Log.Error($"Escenario: no se pudo enviar {kind.Short} en {scene}/{path}", e);
            return;
        }

        _sentFsm[kind.Id - FsmIdBase]++;
        Note($"Escenario: envío {kind.Short} ({kind.Fsm} → {target}) en {scene}/{path}");
    }

    private bool TryApplyFsm(Pending p) {
        var fsm = FindFsm(p.FsmKind, p.Path, out var gone);
        if (gone) {
            _appliedFsm[p.FsmKind.Id - FsmIdBase]++;
            return true;
        }

        if (fsm == null) {
            return false;
        }

        // Aún cargando (la pared espera en «Init»/«Pause» a que Hornet llegue): se reintenta
        if (p.FsmKind.Reached(fsm, p.Target)) {
            if (!p.Tried) {
                _appliedFsm[p.FsmKind.Id - FsmIdBase]++;
            }

            return true;
        }

        p.Tried = true;
        var done = false;
        _applying = true;
        _applyingFsm = fsm;
        _applyingEntered = false;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try {
            Probe(p.Source, fsm.GameObject != null ? fsm.GameObject.transform.position.z : 0f, null);
            PartnerVibration.Mute(() => done = p.FsmKind.Apply(fsm, p.Target));
        } finally {
            _applying = false;
            _applyingFsm = null;
        }

        if (done && p.FsmKind.Settled != null) {
            // Lo último que llegó del otro PC manda: lo que este seguía de un golpe propio ya no vale
            Untrack(fsm);
        }

        SlowApply(watch, p.FsmKind.Short, p.Scene, p.Path);

        if (done) {
            _appliedFsm[p.FsmKind.Id - FsmIdBase]++;
            LastFsmRepeat = Time.unscaledTime;
            Note($"Escenario: {p.FsmKind.Short} ({p.FsmKind.Fsm} → {p.Target}) se repite aquí en {p.Scene}/{p.Path}");
        }

        return done;
    }

    // ---------------------------------------------------------------------------------------------------------------------
    // Objetos que ruedan (lámparas con ruedas)
    // ---------------------------------------------------------------------------------------------------------------------

    /// <summary>La FSM que se está repitiendo ahora y si ya entró en un estado durante el evento (para no esperar su eco).</summary>
    private static Fsm _applyingFsm;

    private static bool _applyingEntered;

    /// <summary>Cuánto se espera como mucho a que pare lo que rueda tras un golpe de aquí, antes de mandar dónde está.</summary>
    private const float SettleSeconds = 6f;

    /// <summary>Lo que rueda puede tener aún la velocidad de antes del golpe en el cuadro en que se golpea: no se mira antes.</summary>
    private const float SettleMinSeconds = 0.3f;

    private readonly List<(Fsm Fsm, FsmKind Kind, float Since)> _settling = new();

    private void Track(Fsm fsm, FsmKind kind) {
        Untrack(fsm);
        _settling.Add((fsm, kind, Time.unscaledTime));
    }

    private void Untrack(Fsm fsm) {
        for (var i = _settling.Count - 1; i >= 0; i--) {
            if (_settling[i].Fsm == fsm) {
                _settling.RemoveAt(i);
            }
        }
    }

    private void TickSettling() {
        var now = Time.unscaledTime;
        for (var i = _settling.Count - 1; i >= 0; i--) {
            var (fsm, kind, since) = _settling[i];
            var go = fsm.GameObject;
            if (go == null || !go.activeInHierarchy || kind.Reached(fsm, 0)) {
                _settling.RemoveAt(i);
                continue;
            }

            var waited = now - since;
            if (waited < SettleMinSeconds) {
                continue;
            }

            var target = kind.Settled(fsm, waited >= SettleSeconds);
            if (target == null) {
                continue;
            }

            _settling.RemoveAt(i);
            SendFsm(kind, go, target.Value, go.transform.position);
        }
    }

    /// <summary>Lo que el otro PC dejó parado en otro sitio: se lleva hasta ahí poco a poco, sin salto.</summary>
    private struct Slide {
        public Fsm Fsm;
        public Rigidbody2D Body;
        public Transform Transform;
        public float X;
        public float Until;
    }

    private static readonly List<Slide> Slides = new();

    /// <summary>Velocidad del deslizamiento hasta donde quedó en el otro PC (unidades por segundo).</summary>
    private const float SlideSpeed = 5f;

    private static void StartSlide(Fsm fsm, Rigidbody2D body, Transform transform, float x) {
        StopSlide(fsm);
        Slides.Add(new Slide { Fsm = fsm, Body = body, Transform = transform, X = x, Until = Time.unscaledTime + 2f });
    }

    private static void StopSlide(Fsm fsm) {
        for (var i = Slides.Count - 1; i >= 0; i--) {
            if (Slides[i].Fsm == fsm) {
                Slides.RemoveAt(i);
            }
        }
    }

    private static void TickSlides() {
        var now = Time.unscaledTime;
        for (var i = Slides.Count - 1; i >= 0; i--) {
            var slide = Slides[i];
            if (slide.Transform == null || now > slide.Until || ActiveName(slide.Fsm) != "Idle") {
                Slides.RemoveAt(i);
                continue;
            }

            var position = slide.Transform.position;
            var x = Mathf.MoveTowards(position.x, slide.X, SlideSpeed * Time.unscaledDeltaTime);
            slide.Transform.position = new Vector3(x, position.y, position.z);
            if (slide.Body != null) {
                slide.Body.position = new Vector2(x, slide.Body.position.y);
                slide.Body.linearVelocity = new Vector2(0f, slide.Body.linearVelocity.y);
            }

            if (Mathf.Abs(x - slide.X) < 0.005f) {
                Slides.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// Golpe a algo que rueda, en un entero: el lado (o «se rompió» si es la posición final) en el bit 0, «posición final» en el
    /// bit 1, la x en centésimas en los 22 siguientes (con signo) y la velocidad x en décimas en el byte alto (con signo).
    /// </summary>
    private static int PackRoll(float x, float speed, bool bit0, bool rest) {
        var cx = Mathf.Clamp(Mathf.RoundToInt(x * 100f), -(1 << 21), (1 << 21) - 1);
        var cv = Mathf.Clamp(Mathf.RoundToInt(speed * 10f), -128, 127);
        return (cv << 24) | ((cx & 0x3FFFFF) << 2) | (rest ? 2 : 0) | (bit0 ? 1 : 0);
    }

    private static float RollX(int target) => ((target << 8) >> 10) / 100f;

    private static float RollSpeed(int target) => (target >> 24) / 10f;

    private static void SlowApply(System.Diagnostics.Stopwatch watch, string what, string scene, string path) {
        var ms = watch.ElapsedMilliseconds;
        if (ms >= SlowIndexMilliseconds) {
            Log.Warn($"Escenario: repetir {what} tardó {ms} ms en {scene}/{path}");
        }
    }

    private Fsm FindFsm(FsmKind kind, string path, out bool gone) {
        gone = false;
        var key = "F" + kind.Id + "|" + path;
        if (_fsmMap.TryGetValue(key, out var found)) {
            if (found != null && found.Fsm != null) {
                return found.Fsm;
            }

            gone = true;
            return null;
        }

        // Mientras se arma el índice de la sala (un tipo por frame) se espera; después, una falta solo vuelve a mirar las FSM
        var now = Time.unscaledTime;
        if (_mapStale || now - _lastRebuild < RebuildSeconds) {
            return null;
        }

        Reindex(0);
        _lastRebuild = now;
        return _fsmMap.TryGetValue(key, out found) && found != null ? found.Fsm : null;
    }

    /// <summary>Objeto auxiliar que hace de «quien golpea» (sin colisión activa; su nombre lo marca como del mod).</summary>
    private static GameObject Probe(Vector2 at, float z, string tag) {
        if (_probe == null) {
            _probe = new GameObject("SilksongCoop SceneryProbe");
            Object.DontDestroyOnLoad(_probe);
            _probeCollider = _probe.AddComponent<BoxCollider2D>();
            _probeCollider.size = new Vector2(0.5f, 0.5f);
            _probeCollider.enabled = false;
        }

        _probe.transform.position = new Vector3(at.x, at.y, z);
        try {
            _probe.tag = tag ?? "Untagged";
        } catch (Exception) {
            _probe.tag = "Untagged";
        }

        return _probe;
    }

    private static bool InvokeHit(Component c, Pending p, bool forceGeneric) {
        var hit = new HitInstance {
            Source = Probe(p.Source, c.transform.position.z, null),
            AttackType = forceGeneric ? AttackTypes.Generic : (AttackTypes) p.AttackType,
            Direction = p.Direction,
            DamageDealt = Math.Max(1, (int) p.Damage),
            Multiplier = 1f,
            MagnitudeMultiplier = p.Magnitude > 0f ? p.Magnitude : 1f,
            IsNailTag = !forceGeneric && p.NailTag,
            IsHeroDamage = p.HeroDamage,
            IsFirstHit = true
        };
        p.Kind.Method.Invoke(c, new object[] { hit });
        return true;
    }

    private static bool InvokeTrigger(Component c, Pending p, string tag) {
        var probe = Probe(p.Source, c.transform.position.z, tag);
        try {
            p.Kind.Method.Invoke(c, new object[] { _probeCollider });
        } finally {
            probe.tag = "Untagged";
        }

        return true;
    }

    private Component Find(Kind kind, string path, out bool gone) {
        gone = false;
        var key = kind.Id + "|" + path;
        if (_map.TryGetValue(key, out var found)) {
            if (found != null) {
                return found;
            }

            gone = true;
            return null;
        }

        // Mientras se arma el índice de la sala se espera; después, una falta solo vuelve a mirar los de este tipo
        var now = Time.unscaledTime;
        if (_mapStale || now - _lastRebuild < RebuildSeconds) {
            return null;
        }

        Reindex(kind.Id);
        _lastRebuild = now;
        return _map.TryGetValue(key, out found) && found != null ? found : null;
    }

    /// <summary>El índice de todo lo compartido del escenario en la sala, de una vez (para las órdenes de prueba).</summary>
    private void Rebuild() {
        _map.Clear();
        _fsmMap.Clear();
        _mapStale = false;
        _indexStep = 0;
        for (var part = 0; part <= Kinds.Count; part++) {
            Reindex(part);
        }
    }

    /// <summary>
    /// Un paso del índice de la sala nueva: las FSM y luego un tipo por frame. Cada tipo es una búsqueda en toda la escena
    /// de unos 3 ms, y eran unas 25 seguidas en el frame del primer corte que llegaba del compañero (tirones de 80 ms, y de
    /// hasta 180 ms en el PC del amigo). Repartido, no se nota; lo que llegue mientras tanto espera unos frames.
    /// </summary>
    private void IndexStep() {
        if (_indexStep == 0) {
            _map.Clear();
            _fsmMap.Clear();
        }

        Reindex(_indexStep);
        _indexStep++;
        if (_indexStep > Kinds.Count) {
            _indexStep = 0;
            _mapStale = false;
            _lastRebuild = Time.unscaledTime;
        }
    }

    /// <summary>
    /// Añade al índice una parte de lo de la sala: 0, las FSM del escenario; n, el tipo n de <see cref="Kinds"/>. Las rutas
    /// se arman con los nombres de cada padre contados una sola vez.
    /// </summary>
    private void Reindex(int part) {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var count = 0;
        string what;
        _pathParts.Clear();
        if (part == 0) {
            what = "FSM";
            if (FsmKinds.Count > 0) {
                foreach (var fsm in RoomIndex.All<PlayMakerFSM>()) {
                    if (fsm == null || !FsmNames.Contains(fsm.FsmName) || fsm.Fsm == null || !fsm.gameObject.scene.IsValid() ||
                        Coop.IsMirrorCopy(fsm.transform)) {
                        continue;
                    }

                    string path = null;
                    foreach (var kind in FsmKinds) {
                        if (!kind.Is(fsm.Fsm)) {
                            continue;
                        }

                        path ??= LootSeeds.RoomPath(fsm.transform, _pathParts);
                        var key = "F" + kind.Id + "|" + path;
                        if (!_fsmMap.ContainsKey(key)) {
                            _fsmMap[key] = fsm;
                            count++;
                        }
                    }
                }
            }
        } else if (part >= 1 && part <= Kinds.Count) {
            var kind = Kinds[part - 1];
            what = kind.Name;
            foreach (var obj in RoomIndex.All(kind.Type)) {
                if (obj is not Component c || c == null || !c.gameObject.scene.IsValid() || Coop.IsMirrorCopy(c.transform)) {
                    continue;
                }

                var key = kind.Id + "|" + LootSeeds.RoomPath(c.transform, _pathParts);
                if (!_map.ContainsKey(key)) {
                    _map[key] = c;
                    count++;
                }
            }
        } else {
            return;
        }

        _pathParts.Clear();
        var ms = watch.ElapsedMilliseconds;
        if (ms >= SlowIndexMilliseconds) {
            Log.Warn($"Escenario: índice de {what} en {ms} ms ({count} nuevos, {_scene})");
        }
    }

    // =====================================================================================================
    // Orden de pruebas
    // =====================================================================================================

    /// <summary>
    /// <c>hit fsm &lt;nombre&gt;</c>: el golpe de Hornet local a la FSM más cercana con ese nombre («_» = espacio), con el evento
    /// o el estado de un golpe real: así pasa por el aviso normal.
    /// </summary>
    private string TestFsmHit(string fsmName, HeroController hero) {
        // «reset» al final: solo la deja en reposo con el contador a cero (para probar lo que en la partida ya está roto)
        var reset = fsmName.EndsWith(" reset", StringComparison.Ordinal);
        if (reset) {
            fsmName = fsmName.Substring(0, fsmName.Length - 6).Trim();
        }

        // «_» vale por espacio (las FSM con espacios), salvo que el nombre ya lo lleve así
        var spaced = fsmName.Replace('_', ' ');
        Rebuild();
        PlayMakerFSM best = null;
        var bestDistance = float.MaxValue;
        foreach (var pair in _fsmMap) {
            var fsm = pair.Value;
            if (fsm == null || !fsm.gameObject.activeInHierarchy && !reset || !fsm.FsmName.Equals(fsmName, StringComparison.OrdinalIgnoreCase) &&
                !fsm.FsmName.Equals(spaced, StringComparison.OrdinalIgnoreCase)) {
                continue;
            }

            var d = Vector2.Distance(fsm.transform.position, hero.transform.position);
            if (d < bestDistance) {
                best = fsm;
                bestDistance = d;
            }
        }

        if (best == null) {
            return "hit fsm: ninguna con ese nombre en la sala";
        }

        var before = best.ActiveStateName;
        if (reset) {
            var idle = best.Fsm.GetState("Idle") != null ? "Idle" : "Inert";
            var hits = best.FsmVariables.FindFsmInt(HitsVariable);
            if (hits != null) {
                hits.Value = best.FsmName == "breakable_wall_v2" ? 4 : 0;
            }

            var bellState = best.FsmName == "Break Threads" ? best.FsmVariables.FindFsmInt("State") : null;
            if (bellState != null) {
                bellState.Value = 0;
                // Campana ya soltada: vuelven la campana colgada y sus hilos, se quitan las de física, y «Init» la deja
                // como al entrar en la sala (solo con «Inert» se quedaba sin la campana colgada en una copia)
                foreach (var (child, on) in new[] { ("silk_threads", true), ("Threaded Bell", true), ("Physics Bell", false),
                             ("Physics Bell Return", false) }) {
                    var found = best.transform.Find(child);
                    if (found != null) {
                        found.gameObject.SetActive(on);
                    }
                }

                if (best.Fsm.GetState("Init") != null) {
                    idle = "Init";
                }
            }

            var activated = best.FsmVariables.FindFsmBool(ActivatedVariable);
            if (activated != null) {
                activated.Value = false;
            }

            // Derrumbes y paredes ya rotos se apagan enteros: vuelven a estar (solo en memoria; la sala nueva los quita)
            if (!best.gameObject.activeSelf) {
                best.gameObject.SetActive(true);
            }

            best.Fsm.SetState(idle);
            return $"hit fsm {best.FsmName}: {before} → {best.ActiveStateName} (reposo) {LootSeeds.RoomPath(best.transform)}";
        }

        var how = best.FsmName switch {
            "breakable_wall_v2" => "NEEDLE",
            "break_floor" => "Hit " + Math.Min(2, IntVar(best.Fsm, HitsVariable) + 1),
            "Break Threads" => "HIT",
            "Destroy" => "DAMAGED",
            "bone_crumble_plat" => "CRUMBLE",
            // Las «Control» de contacto: el evento que escuche en reposo (hundirse, derrumbarse, caer, explotar)
            "Control" => Array.Find(new[] { "COLLIDE", "BREAK", "DROP", "STRIKE" }, e => Listens(best.Fsm, e)) ?? "Hit",
            _ => "Hit"
        };
        if (best.FsmName is "break_floor" or "Vine Cut") {
            best.Fsm.SetState(how);
        } else {
            best.SendEvent(how);
        }

        return $"hit fsm {best.FsmName} a {bestDistance:0.0} ({best.transform.position.x:0.0} {best.transform.position.y:0.0}): {before} → " +
               $"{how} → {best.ActiveStateName} {LootSeeds.RoomPath(best.transform)}";
    }

    private static GameObject _testSlash;
    private static BoxCollider2D _testSlashCollider;

    /// <summary>
    /// <c>hit [tipo]</c>: golpea o toca desde Hornet local lo más cercano de ese tipo (o de cualquiera), por la misma entrada
    /// del juego que un ataque (así también se manda). Para los contactos usa una caja apagada con la etiqueta que corta.
    /// </summary>
    private string TestHit(string typeName) {
        var hero = HeroController.instance;
        if (hero == null) {
            return "sin Hornet";
        }

        if (typeName.StartsWith("fsm ", StringComparison.Ordinal)) {
            return TestFsmHit(typeName.Substring(4).Trim(), hero);
        }

        if (typeName == "breakableholder reset") {
            // Rompibles de varios golpes ya rotos en la partida: vuelven a sus golpes (solo en memoria)
            Rebuild();
            var reset = 0;
            foreach (var pair in _map) {
                if (pair.Value != null && pair.Value.GetType().Name == "BreakableHolder" &&
                    Vector2.Distance(pair.Value.transform.position, hero.transform.position) < 15f) {
                    AccessTools.Method(pair.Value.GetType(), "ResetHits")?.Invoke(pair.Value, null);
                    reset++;
                }
            }

            return $"hit: {reset} rompibles de varios golpes vuelven a sus golpes";
        }

        Rebuild();
        Component best = null;
        Kind bestKind = null;
        var bestDistance = float.MaxValue;
        foreach (var pair in _map) {
            var kind = KindById(byte.Parse(pair.Key.Substring(0, pair.Key.IndexOf('|'))));
            var c = pair.Value;
            if (kind == null || c == null || !c.gameObject.activeInHierarchy || kind.Reached(c, 0) ||
                typeName.Length > 0 && !kind.Name.Equals(typeName, StringComparison.OrdinalIgnoreCase)) {
                continue;
            }

            var d = Vector2.Distance(c.transform.position, hero.transform.position);
            if (d < bestDistance) {
                best = c;
                bestKind = kind;
                bestDistance = d;
            }
        }

        if (best == null) {
            return "hit: nada de ese tipo en la sala";
        }

        var right = best.transform.position.x >= hero.transform.position.x;
        var before = bestKind.State(best);
        if (bestKind.Entry == Entry.Method) {
            // Como la entrada del juego desde Hornet local (pisar, aterrizar, la palanca de la escena)
            switch (bestKind.Name) {
                case "TempPressurePlate":
                    Call(best, "StartDrop", true);
                    break;
                case "TrapPressurePlate":
                    Call(best, "OnInsideStateChanged", true);
                    Call(best, "OnInsideStateChanged", false);
                    break;
                case "Trapdoor":
                    Call(best, "OpenDoor", right ? 1 : -1);
                    break;
                case "SuspendedSwayPlat":
                    if (AccessTools.Method(best.GetType(), "BreakDrop", new[] { typeof(float) })?.Invoke(best, new object[] { 0.5f }) is
                        System.Collections.IEnumerator drop) {
                        ((MonoBehaviour) best).StartCoroutine(drop);
                    }

                    break;
                case "HitSlidePlatform":
                    // Desde justo al lado (el juego mira dónde está quien golpea respecto a la plataforma); según sus nodos
                    // solo valen algunas direcciones: se prueba cada una hasta que se mueva
                    foreach (var (direction, from) in new[] {
                                 (HitInstance.HitDirection.Right, new Vector2(-1.5f, 0f)), (HitInstance.HitDirection.Left, new Vector2(1.5f, 0f)),
                                 (HitInstance.HitDirection.Up, new Vector2(0f, -1.5f)), (HitInstance.HitDirection.Down, new Vector2(0f, 1.5f))
                             }) {
                        try {
                            Call(best, "OnHit", Probe((Vector2) best.transform.position + from, best.transform.position.z, null), direction);
                        } catch (TargetInvocationException) {
                            continue;
                        }

                        if (bestKind.State(best) != before) {
                            break;
                        }
                    }
                    break;
                default:
                    Call(best, bestKind.MethodName);
                    break;
            }
        } else if (bestKind.Entry == Entry.Hit) {
            bestKind.Method.Invoke(best, new object[] {
                new HitInstance {
                    Source = hero.gameObject, AttackType = AttackTypes.Nail, Direction = right ? 0f : 180f, DamageDealt = 5,
                    Multiplier = 1f, MagnitudeMultiplier = 1f, IsHeroDamage = true, IsFirstHit = true
                }
            });
        } else {
            if (_testSlash == null) {
                _testSlash = new GameObject("TestSlash");
                Object.DontDestroyOnLoad(_testSlash);
                _testSlashCollider = _testSlash.AddComponent<BoxCollider2D>();
                _testSlashCollider.enabled = false;
            }

            _testSlash.transform.position = hero.transform.position;
            _testSlash.tag = bestKind.Name is "BreakableObject" or "BreakableInfectedVine" ? SpellTag : SharpTag;
            bestKind.Method.Invoke(best, new object[] { _testSlashCollider });
            _testSlash.tag = "Untagged";
        }

        return $"hit {bestKind.Name} a {bestDistance:0.0} ({best.transform.position.x:0.0} {best.transform.position.y:0.0}): estado {before} → " +
               $"{(best != null ? bestKind.State(best).ToString() : "destruido")} {LootSeeds.RoomPath(best.transform)}";
    }

    /// <summary>Contadores por tipo: <c>enviados/repetidos/descartados</c>; <c>near [radio]</c>, lo de la sala cerca de Hornet; <c>count</c>, cuántos hay de cada tipo.</summary>
    public string Command(string arg) {
        arg = (arg ?? string.Empty).Trim().ToLowerInvariant();
        var text = new StringBuilder();
        var radius = 12f;
        if (arg.StartsWith("near ", StringComparison.Ordinal) &&
            float.TryParse(arg.Substring(5), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var r)) {
            radius = r;
            arg = "near";
        }

        if (arg == "hit" || arg.StartsWith("hit ", StringComparison.Ordinal)) {
            return TestHit(arg.Length > 4 ? arg.Substring(4).Trim() : string.Empty);
        }

        if (arg == "rumble") {
            // El temblor del grupo de la cámara, como lo pide una FSM (TriggerWorldRumble)
            var manager = GameCameras.instance != null ? AccessTools.Field(typeof(GameCameras), "worldRumbleManager")?.GetValue(GameCameras.instance) : null;
            var force = manager != null ? AccessTools.Method(manager.GetType(), "ForceRumble", Type.EmptyTypes) : null;
            if (force == null) {
                return "rumble: sin el temblor de la cámara";
            }

            force.Invoke(manager, null);
            return "rumble: pedido; " + RumbleSync.Describe();
        }

        if (arg == "count") {
            Rebuild();
            var perKind = new Dictionary<string, int>();
            foreach (var pair in _map) {
                var name = KindById(byte.Parse(pair.Key.Substring(0, pair.Key.IndexOf('|'))))?.Name ?? "?";
                perKind.TryGetValue(name, out var n);
                perKind[name] = n + 1;
            }

            foreach (var pair in _fsmMap) {
                var name = "FSM " + (FsmKindById(byte.Parse(pair.Key.Substring(1, pair.Key.IndexOf('|') - 1)))?.Fsm ?? "?");
                perKind.TryGetValue(name, out var n);
                perKind[name] = n + 1;
            }

            foreach (var pair in perKind) {
                text.Append($" {pair.Key}={pair.Value}");
            }

            return $"en la sala:{text}";
        }

        if (arg == "near") {
            var hero = HeroController.instance;
            if (hero == null) {
                return "sin Hornet";
            }

            Rebuild();
            var count = 0;
            foreach (var pair in _map) {
                var c = pair.Value;
                var d = Vector2.Distance(c.transform.position, hero.transform.position);
                if (d > radius || count >= 40) {
                    continue;
                }

                var kind = KindById(byte.Parse(pair.Key.Substring(0, pair.Key.IndexOf('|'))));
                text.Append($"\n  {kind?.Name} estado={kind?.State(c)} en {c.transform.position.x:0.0} {c.transform.position.y:0.0}: {pair.Key.Substring(pair.Key.IndexOf('|') + 1)}");
                count++;
            }

            return $"cerca: {count}" + text;
        }

        text.Append($"activo={_active == this} pendientes={_pending.Count} {RumbleSync.Describe()}");
        foreach (var kind in Kinds) {
            text.Append($"\n  {kind.Name}: {_sent[kind.Id]}/{_applied[kind.Id]}/{_dropped[kind.Id]}");
        }

        foreach (var kind in FsmKinds) {
            var i = kind.Id - FsmIdBase;
            text.Append($"\n  FSM {kind.Fsm}: {_sentFsm[i]}/{_appliedFsm[i]}/{_droppedFsm[i]}");
        }

        return text.ToString();
    }
}
