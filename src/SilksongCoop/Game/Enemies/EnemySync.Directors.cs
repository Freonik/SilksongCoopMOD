using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Directores de jefe: FSM de la sala que llevan la pelea y les dicen a los jefes qué hacer. Los Bailarines de Engranaje
/// no deciden nada: «Dancer Control» (con su reloj, «Beat Control») elige al azar el patrón, las posiciones, el combo y
/// los peligros, y les manda AIM, GO, WINDUP… Como es de la sala, corría en cada PC con sus propios dados: un PC iba por
/// un patrón y el otro por otro, y sus efectos y peligros salían a destiempo.
/// <list type="bullet">
/// <item>Corre solo en el PC que mueve al jefe que guía: cada cambio de estado de sus FSM se avisa a la sala.</item>
/// <item>En los demás, una vez que la pelea arrancó (el primer aviso), sus FSM no avanzan solas (se descartan sus eventos)
/// y van al estado que les llega. Hasta ese aviso corren como siempre, así el disparador de la pelea vale en cualquier
/// PC.</item>
/// <item>Si el jefe cambia de PC, el nuevo vuelve a entrar en el estado de ahora y sigue desde ahí.</item>
/// <item>Al seguir un estado se repiten sus acciones, también las de azar. La que cuenta es la que elige un peligro
/// (<c>GetRandomChild</c> de «Dive Patterns», que recibe ATTACK): quien lo corre avisa de qué hijo salió (antes que del
/// estado) y quien lo sigue toma ese. Lo demás al azar solo cambia variables de las marionetas, que no corren.</item>
/// </list>
/// Se reconocen por el nombre del objeto que lleva sus FSM, padre de los jefes que guía.
/// <para>
/// <b>Directores de la sala:</b> jefes que son solo FSM, sin HealthManager (el Padre de la Llama y sus cuatro brazos).
/// No hay enemigo que los guíe: los corre el dueño de la sala. Lo que sale al azar en sus acciones (<c>RandomFloat</c>,
/// <c>RandomInt</c>…, dónde invoca y hacia dónde dispara) también llega a quien los sigue. Los golpes que reciben en los
/// demás PC (sus eventos de daño, que allí se descartan) se le pasan al que los corre.
/// </para>
/// </summary>
internal sealed partial class EnemySync {
    private static readonly string[] DirectorObjects = {
        // Bailarines de Engranaje (Cog_Dancers_boss): «Control» y «Beat Control»
        "Dancer Control"
    };

    /// <summary>Directores de la sala, sin enemigo: el nombre del objeto o su comienzo.</summary>
    private static readonly string[] RoomDirectorObjects = {
        // Padre de la Llama (Belltown_08): el jefe y sus cuatro brazos, solo FSM
        "Wisp Pyre Effigy", "Brazier Arm "
    };

    /// <summary>
    /// Directores de la sala que lleva el PC que mueve a un jefe: el comienzo del nombre del objeto y el nombre del jefe.
    /// Las dagas de la Primera Pecadora (Slab_10b): la jefa manda ATTACK a «Pin Projectiles», que coloca sus proyectiles
    /// («FW Pin Projectile») y les manda disparar; cada uno arrastra una aguja suelta («FW Loose Pin») hasta él y la clava
    /// donde choca. Son FSM de la sala que solo arrancaban en el PC de la jefa: en los demás las dagas no salían. Los
    /// patrones apuntan a la Hornet de ese PC, así que con cada estado va también dónde está el objeto y su giro.
    /// «Pin Projectiles» no se sigue: solo coloca los proyectiles, y eso ya llega con los suyos.
    /// También sus explosiones de la fase 2 («Blasts/First Weaver Blast»): la jefa les manda BLAST y cada una elige al
    /// azar dónde sale, su tamaño y su giro, y crea tres círculos («First Weaver Bomb Blast») desplazados al azar. Cada PC
    /// los ponía en otro sitio.
    /// Las campanas de la Viuda (Belltown_Shrine, «Boss Scene/HarpShots/Spinner BellShot N»): la jefa les manda FIRE L o
    /// FIRE R, cada una se coloca en la X de la Hornet de su PC más un poco al azar y lanza una bola («Spinner AtkBell»)
    /// que rebota con su física. Cada PC las ponía en otro sitio y las bolas iban por otro lado: ahora las lleva el PC de
    /// la jefa y lo que lanzan va donde va en ese PC.
    /// </summary>
    /// <para>
    /// Los demás (sala, comienzo del nombre; «*» es el jefe de la sala, el de más vida con estados de calma): todos
    /// reciben órdenes del jefe y deciden con azar o con la Hornet de su PC.
    /// <list type="bullet">
    /// <item>Bestia Campana (Bone_05): campanas que caen («BoneBeast DropBell», X al azar y rebote) y las que lanza
    /// («BoneBeast AtkBell»).</item>
    /// <item>Ciempiés de Bellway (Bellway_Centipede_Arena): las campanas que caen («DropBell N»).</item>
    /// <item>Rey Calavera (Bonetown_boss, Bone_15): «Boulders Battle» elige la roca cerca de la Hornet y cada
    /// «Bone_Boulder SK» espera al azar.</item>
    /// <item>Conductor (Ward_02): lanzas («Ward Boss Spear», X de la Hornet ± azar) y cadáveres lanzados («Ward Corpse
    /// Projectile», velocidad al azar).</item>
    /// <item>Cuarto Coro (Bone_East_08): rocas de lava («Rocks L/M/R» eligen punto y espera al azar; «SG Lava Rock»
    /// caída y giro al azar).</item>
    /// <item>Voltvyrm (Coral_29): rayos («Bolt N», posición, giro y espera al azar).</item>
    /// <item>Bailarines del Trébol (Clover_10): patrones de carga («Pattern», orden barajado) y hoces («Clover Dancer
    /// Sickle», van hacia la Hornet).</item>
    /// <item>Trampero (Bone_East_18b): pinchos («Trapper Boss Spike», lado y espera al azar).</item>
    /// <item>Capataces (Dock_09): cascadas de lava («Lava_Waterfall», espera al azar).</item>
    /// </list>
    /// La Gran Madre Seda (Cradle_03) no: sus hilos atrapan a la Hornet de cada PC con su propio disparador.
    /// </para>
    private static readonly (string Scene, string Prefix, string Boss)[] GuidedRoomDirectors = {
        (null, "FW Pin Projectile", "First Weaver"), (null, "FW Loose Pin", "First Weaver"),
        (null, "First Weaver Blast", "First Weaver"),
        ("Belltown_Shrine", "Spinner BellShot", "Spinner Boss"),
        ("Bone_05", "BoneBeast DropBell", "*"), ("Bone_05", "BoneBeast AtkBell", "*"),
        ("Bellway_Centipede_Arena", "DropBell", "*"),
        ("Bonetown_boss", "Boulders Battle", "*"), ("Bonetown_boss", "Bone_Boulder SK", "*"),
        ("Bone_15", "Boulders Battle", "*"), ("Bone_15", "Bone_Boulder SK", "*"),
        ("Ward_02", "Ward Boss Spear", "*"), ("Ward_02", "Ward Corpse Projectile", "*"),
        ("Bone_East_08", "Rocks ", "*"), ("Bone_East_08", "SG Lava Rock", "*"),
        ("Coral_29", "Bolt ", "*"),
        ("Clover_10", "Pattern", "Dancer A"), ("Clover_10", "Clover Dancer Sickle", "Dancer A"),
        ("Bone_East_18b", "Trapper Boss Spike", "*"),
        ("Dock_09", "Lava_Waterfall", "*")
    };

    /// <summary>En <see cref="GuidedRoomDirectors"/>: el jefe de la sala, sea cual sea su nombre.</summary>
    private const string RoomBoss = "*";

    /// <summary>
    /// Acciones al azar sin resultado que guardar que quien sigue a un director guiado no hace: lo que deciden ya llega
    /// con la posición y el giro (<see cref="PoseMark"/>).
    /// </summary>
    private static readonly string[] GuidedSkippedActions = { "SetRandomRotation" };

    /// <summary>Marca de <see cref="EnemyFrame.RoomEvent.FromState"/> para la posición y el giro de un director guiado.</summary>
    private const string PoseMark = "#pose";

    /// <summary>Variable en la que <c>ReceivedDamage</c> guarda el daño del golpe: viaja con el golpe pasado.</summary>
    private const string DamageVariable = "Damage Dealt";

    /// <summary>Variable de las FSM de daño con quien golpeó (ReceivedDamage la llena con el golpe real).</summary>
    private const string DamagerVariable = "Damager";

    /// <summary>Marca de <see cref="EnemyFrame.RoomEvent.FromState"/> para un valor de variable (no de una acción).</summary>
    private const char VariableMark = '=';

    /// <summary>Acciones al azar cuyo resultado se pasa a quien sigue a un director (en su campo storeResult).</summary>
    private static readonly string[] DirectorRandomActions = { "RandomFloat", "RandomFloatEither", "RandomInt" };

    private sealed class Director {
        public GameObject Go;
        public PlayMakerFSM[] Fsms;

        /// <summary>
        /// El enemigo en cuyo contexto se entró en el último estado del director (puede ser alguno, si un evento de su FSM
        /// lo disparó). Lo que se crea o suena con ese mismo contexto es del director, no del enemigo: ver
        /// <see cref="InDirectorOwnState"/>.
        /// </summary>
        public Enemy EntryContext;

        /// <summary>El jefe que guía: lo mueve el mismo PC que corre el director. Nulo en uno de la sala.</summary>
        public Enemy Lead;

        /// <summary>
        /// En uno de la sala guiado (<see cref="GuidedRoomDirectors"/>): el jefe cuyo PC lo corre, y su nombre para
        /// buscarlo si aún no estaba. Sin él lo corre el dueño de la sala.
        /// </summary>
        public Enemy Guide;

        public string GuideName;

        /// <summary>Con qué se le nombra en la red: el jefe que guía o la ruta del objeto.</summary>
        public uint Id;

        /// <summary>El último estado avisado de cada FSM (en el PC que lo corre).</summary>
        public string[] Sent;

        /// <summary>Ya llegó un estado de otro PC: aquí solo se siguen.</summary>
        public bool Following;

        /// <summary>Si en el último frame este PC lo corría.</summary>
        public bool WasLeading;

        /// <summary>
        /// En uno de la sala, los estados por los que pasó cada FSM en este frame (en el PC que lo corre). Pasa por varios
        /// en un frame (el Padre de la Llama invoca en «Summon» y acaba en «Wait»): quien lo sigue los recorre todos.
        /// </summary>
        public List<string>[] Entered;

        /// <summary>
        /// En uno de la sala, sus hijos (sin los de otro director): quien lo sigue los enciende y apaga igual que el PC
        /// que lo corre. Allí sus estados se cortan antes de sus esperas, y lo que encienden después (el collider de un
        /// brazo tras el retroceso) se quedaba apagado.
        /// </summary>
        public Transform[] Children;

        /// <summary>Lo último avisado de <see cref="Children"/> (en el PC que lo corre).</summary>
        public string ActiveSent;

        public float NextActiveSend;

        /// <summary>Lo que creó al entrar en sus estados (en todos los PC, con el mismo orden).</summary>
        public List<DirectorSpawn> Spawns;

        public ushort SpawnSeq;

        /// <summary>Su cuerpo, si tiene (para saber si se mueve).</summary>
        public Rigidbody2D Body;

        /// <summary>Cuándo toca mandar otra vez su sitio mientras se mueve (en el PC que lo corre).</summary>
        public float NextPose;

        /// <summary>El último sitio que llegó del PC que lo corre, y en qué frame (en quien lo sigue).</summary>
        public string LastPose;

        public int LastPoseFrame = -1;
    }

    /// <summary>Hijos de un director de la sala que se siguen como mucho (4 bits por carácter en el aviso).</summary>
    private const int MaxDirectorChildren = 4 * EnemyFrame.MaxNameBytes - 4;

    /// <summary>Marca de <see cref="EnemyFrame.RoomEvent.FromState"/> para los hijos encendidos de un director.</summary>
    private const string ActiveMark = "#active";

    /// <summary>Cada cuánto se repite el aviso de los hijos encendidos aunque no cambie (por si se perdió uno).</summary>
    private const float ActiveRefresh = 2f;

    private readonly List<Director> _directors = new();

    /// <summary>Se está poniendo el estado que llegó de otro PC: ese cambio sí pasa.</summary>
    private static bool _applyingDirector;

    private int _directorStatesSent;
    private int _directorStatesApplied;

    /// <summary>Lo que eligió al azar quien corre el director: «FSM/estado» → número de hijo.</summary>
    private readonly Dictionary<string, int> _directorChoices = new();

    /// <summary>El nombre del hijo que eligió quien corre el director: «id/FSM/estado» → nombre.</summary>
    private readonly Dictionary<string, string> _directorChoiceNames = new();

    /// <summary>Marca de <see cref="EnemyFrame.RoomEvent.FromState"/> (delante del estado) para el nombre del hijo elegido.</summary>
    private const char ChildMark = '>';

    /// <summary>Valores al azar de quien corre el director: «id/FSM/estado/acción» → valor.</summary>
    private readonly Dictionary<string, float> _directorValues = new();

    private int _directorEventsForwarded;

    private static void InstallDirectors(Harmony harmony) {
        var enter = AccessTools.Method(typeof(GetRandomChild), nameof(GetRandomChild.OnEnter));
        if (enter == null) {
            Log.Warn("No se encontró GetRandomChild.OnEnter: los peligros que eligen los directores de jefe pueden salir distintos");
            return;
        }

        harmony.Patch(enter, prefix: new HarmonyMethod(typeof(EnemySync), nameof(RandomChildPrefix)),
            postfix: new HarmonyMethod(typeof(EnemySync), nameof(RandomChildPostfix)));

        var enterState = AccessTools.Method(typeof(Fsm), "EnterState", new[] { typeof(FsmState) });
        if (enterState != null) {
            harmony.Patch(enterState, prefix: new HarmonyMethod(typeof(EnemySync), nameof(DirectorEnterPrefix)),
                postfix: new HarmonyMethod(typeof(EnemySync), nameof(DirectorEnterPostfix)));
        } else {
            Log.Warn("No se encontró Fsm.EnterState: los jefes de la sala que pasan por varios estados en un frame se saltarán alguno en los otros PC");
        }

        foreach (var name in DirectorRandomActions) {
            var type = AccessTools.TypeByName("HutongGames.PlayMaker.Actions." + name);
            var method = type != null ? AccessTools.DeclaredMethod(type, "OnEnter") : null;
            if (method == null || AccessTools.Field(type, "storeResult") == null) {
                Log.Warn($"No se encontró la acción {name}: lo que salga al azar en los directores de la sala puede ser distinto");
                continue;
            }

            harmony.Patch(method, prefix: new HarmonyMethod(typeof(EnemySync), nameof(RandomValuePrefix)),
                postfix: new HarmonyMethod(typeof(EnemySync), nameof(RandomValuePostfix)));
        }

        // Elegir al azar de una lista (el aspecto de las campanas de la Bestia Campana): viaja el índice que salió
        var arrayRandom = AccessTools.TypeByName("HutongGames.PlayMaker.Actions.ArrayGetRandom");
        var arrayEnter = arrayRandom != null ? AccessTools.DeclaredMethod(arrayRandom, "OnEnter") : null;
        if (arrayEnter != null && AccessTools.Field(arrayRandom, "index") != null && AccessTools.Field(arrayRandom, "array") != null) {
            harmony.Patch(arrayEnter, prefix: new HarmonyMethod(typeof(EnemySync), nameof(RandomValuePrefix)),
                postfix: new HarmonyMethod(typeof(EnemySync), nameof(RandomValuePostfix)));
        } else {
            Log.Warn("No se encontró ArrayGetRandom: lo que un director elige de una lista puede ser distinto en cada PC");
        }

        foreach (var name in GuidedSkippedActions) {
            var type = AccessTools.TypeByName("HutongGames.PlayMaker.Actions." + name);
            var method = type != null ? AccessTools.DeclaredMethod(type, "OnEnter") : null;
            if (method == null) {
                Log.Warn($"No se encontró la acción {name}: lo que salga al azar en los objetos que mueve un jefe puede ser distinto");
                continue;
            }

            harmony.Patch(method, prefix: new HarmonyMethod(typeof(EnemySync), nameof(GuidedSkipPrefix)));
        }
    }

    /// <summary>Quien sigue a un director guiado no hace la acción: el resultado del otro PC ya llegó con su posición.</summary>
    private static bool GuidedSkipPrefix(FsmStateAction __instance) {
        var sync = _current;
        if (sync == null || sync._directors.Count == 0) {
            return true;
        }

        try {
            var director = sync.DirectorOf(__instance.Fsm);
            if (director?.GuideName == null || !director.Following || sync.Leads(director)) {
                return true;
            }

            __instance.Finish();
            return false;
        } catch (Exception e) {
            Log.Warn($"Acción al azar de un objeto que mueve un jefe: {e.Message}");
            return true;
        }
    }

    /// <summary>Quien corre un director de la sala apunta cada estado en el que entra.</summary>
    private static void DirectorEnterPrefix(Fsm __instance, FsmState state) {
        if (SpawningStack.Count < 64) {
            SpawningStack.Push(_spawningDirector);
        }

        var sync = _current;
        if (sync == null || sync._directors.Count == 0 || state == null) {
            return;
        }

        try {
            var director = sync.DirectorOf(__instance);
            if (director?.Entered == null) {
                return;
            }

            // Lo que se cree al entrar es suyo (en todos los PC: quien lo sigue también lo crea)
            _spawningDirector = director;
            director.EntryContext = _context;
            _spawningState = state.Name;
            if (_applyingDirector || !sync.Leads(director)) {
                return;
            }

            for (var i = 0; i < director.Fsms.Length; i++) {
                if (director.Fsms[i] != null && director.Fsms[i].Fsm == __instance) {
                    var entered = director.Entered[i];
                    // Un bucle (reintentos) se queda en su última vuelta: se quita lo que hubo desde la vez anterior
                    var previous = entered.LastIndexOf(state.Name);
                    if (previous >= 0) {
                        entered.RemoveRange(previous, entered.Count - previous);
                    }

                    if (entered.Count < 32) {
                        entered.Add(state.Name);
                    }

                    return;
                }
            }
        } catch (Exception e) {
            Log.Warn($"Estado del director: {e.Message}");
        }
    }

    /// <summary>
    /// Postfijo y no finalizador: Fsm.EnterState ya tiene el de los sonidos, y juntos con estado no compilan.
    /// Si el estado lanzara una excepción, el siguiente frame lo deja limpio (<see cref="UpdateDirectors"/>).
    /// </summary>
    private static void DirectorEnterPostfix() =>
        _spawningDirector = SpawningStack.Count > 0 ? SpawningStack.Pop() : null;

    /// <summary>El director de fuera, para volver a él al salir de un estado anidado (sin __state: no compila junto al
    /// finalizador de los sonidos).</summary>
    private static readonly Stack<Director> SpawningStack = new();

    private static string ValueKey(uint id, string fsmName, string state, int action) =>
        id.ToString("x8") + "/" + fsmName + "/" + state + "/" + action;

    /// <summary>El valor al azar de una acción de un director de la sala, guardado en su campo storeResult.</summary>
    private static bool TryReadValue(FsmStateAction action, out float value) {
        value = 0f;
        if (action is HutongGames.PlayMaker.Actions.ArrayGetRandom pick) {
            if (pick.index == null) {
                return false;
            }

            value = pick.index.Value;
            return true;
        }

        switch (StoreResultField(action.GetType())?.GetValue(action)) {
            case FsmFloat f:
                value = f.Value;
                return true;
            case FsmInt i:
                value = i.Value;
                return true;
            default:
                return false;
        }
    }

    /// <summary>Campo «storeResult» de cada tipo de acción, buscado una vez (se lee con cada ataque de cada jefe).</summary>
    private static readonly System.Collections.Generic.Dictionary<Type, System.Reflection.FieldInfo> StoreResultFields = new();

    private static System.Reflection.FieldInfo StoreResultField(Type type) {
        if (!StoreResultFields.TryGetValue(type, out var field)) {
            field = AccessTools.Field(type, "storeResult");
            StoreResultFields[type] = field;
        }

        return field;
    }

    private static bool TryWriteValue(FsmStateAction action, float value) {
        if (action is HutongGames.PlayMaker.Actions.ArrayGetRandom pick) {
            var i = Mathf.RoundToInt(value);
            if (pick.array == null || pick.index == null || pick.storeValue == null || i < 0 || i >= pick.array.Length) {
                return false;
            }

            pick.index.Value = i;
            if (!pick.storeValue.IsNone) {
                pick.storeValue.SetValue(pick.array.Get(i));
            }

            return true;
        }

        switch (StoreResultField(action.GetType())?.GetValue(action)) {
            case FsmFloat f:
                f.Value = value;
                return true;
            case FsmInt i:
                i.Value = Mathf.RoundToInt(value);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Quien sigue a un director de la sala: el valor que salió en el PC que lo corre.</summary>
    private static bool RandomValuePrefix(FsmStateAction __instance) {
        var sync = _current;
        if (sync == null || sync._directors.Count == 0 || sync._directorValues.Count == 0) {
            return true;
        }

        try {
            var fsm = __instance.Fsm;
            var director = sync.DirectorOf(fsm);
            if (director == null || director.Lead != null || !director.Following || sync.Leads(director)) {
                return true;
            }

            var state = __instance.State;
            var index = state?.Actions != null ? Array.IndexOf(state.Actions, __instance) : -1;
            if (index < 0 || !sync._directorValues.TryGetValue(ValueKey(director.Id, fsm.Name, state.Name, index), out var value) ||
                !TryWriteValue(__instance, value)) {
                return true;
            }

            __instance.Finish();
            return false;
        } catch (Exception e) {
            Log.Warn($"Valor del director: {e.Message}");
            return true;
        }
    }

    /// <summary>Quien corre un director de la sala: avisa del valor que salió.</summary>
    private static void RandomValuePostfix(FsmStateAction __instance) {
        var sync = _current;
        if (sync == null || sync._directors.Count == 0 || sync._session == null) {
            return;
        }

        try {
            var fsm = __instance.Fsm;
            var director = sync.DirectorOf(fsm);
            var state = __instance.State;
            var index = state?.Actions != null ? Array.IndexOf(state.Actions, __instance) : -1;
            if (director == null || director.Lead != null || !sync.Leads(director) || !sync._session.CanSend || index < 0 ||
                index >= EnemyFrame.MaxStateActions || !TryReadValue(__instance, out var value)) {
                return;
            }

            sync._writeRoomEvent.SceneHash = sync._sceneHash;
            sync._writeRoomEvent.Kind = EnemyFrame.RoomEventKind.DirectorValue;
            sync._writeRoomEvent.FsmId = director.Id;
            sync._writeRoomEvent.FromState = state.Name;
            sync._writeRoomEvent.Event = fsm.Name;
            sync._writeRoomEvent.ActionIndex = (byte) index;
            sync._writeRoomEvent.Text = value.ToString("R", CultureInfo.InvariantCulture);
            sync._writeRoomEvent.Write(sync._session.Begin(RoomEventMessage));
            sync._session.End();
            sync._writeRoomEvent.Text = string.Empty;
        } catch (Exception e) {
            Log.Warn($"Avisar del valor del director: {e.Message}");
        }
    }

    private Director DirectorOf(Fsm fsm) {
        if (fsm == null || _directors.Count == 0) {
            return null;
        }

        foreach (var director in _directors) {
            if (director.Go != null && fsm.GameObject == director.Go) {
                return director;
            }
        }

        return null;
    }

    /// <summary>Con el director: los proyectiles de la Primera Pecadora tienen todos «Control/Move Pin».</summary>
    private static string ChoiceKey(uint id, string fsmName, string state) => id.ToString("x8") + "/" + fsmName + "/" + state;

    /// <summary>Quien sigue al director: el hijo que salió en el PC que lo corre.</summary>
    private static bool RandomChildPrefix(GetRandomChild __instance) {
        var sync = _current;
        if (sync == null || sync._directors.Count == 0) {
            return true;
        }

        try {
            var fsm = __instance.Fsm;
            var director = sync.DirectorOf(fsm);
            if (director == null || !director.Following || sync.Leads(director) ||
                !sync._directorChoices.TryGetValue(ChoiceKey(director.Id, fsm.Name, fsm.ActiveStateName), out var index)) {
                return true;
            }

            var parent = fsm.GetOwnerDefaultTarget(__instance.gameObject);
            if (parent == null) {
                return true;
            }

            // Primero por el nombre: el orden de los hijos cambia al soltarlos y volver a colgarlos (las agujas de la
            // Primera Pecadora), y no lo hace igual en cada PC
            Transform chosen = null;
            if (sync._directorChoiceNames.TryGetValue(ChoiceKey(director.Id, fsm.Name, fsm.ActiveStateName), out var name)) {
                chosen = parent.transform.Find(name);
                if (chosen == null) {
                    // Aquí aún suelto (va por detrás del otro PC): es uno de los directores de la sala
                    foreach (var other in sync._directors) {
                        if (other.Go != null && other.Go.name == name) {
                            chosen = other.Go.transform;
                            break;
                        }
                    }
                }
            }

            if (chosen == null && index < parent.transform.childCount) {
                chosen = parent.transform.GetChild(index);
            }

            if (chosen == null) {
                return true;
            }

            __instance.storeResult.Value = chosen.gameObject;
            __instance.Finish();
            return false;
        } catch (Exception e) {
            Log.Warn($"Elección del director: {e.Message}");
            return true;
        }
    }

    /// <summary>Quien corre el director: avisa del hijo que salió.</summary>
    private static void RandomChildPostfix(GetRandomChild __instance) {
        var sync = _current;
        if (sync == null || sync._directors.Count == 0 || sync._session == null) {
            return;
        }

        try {
            var fsm = __instance.Fsm;
            var director = sync.DirectorOf(fsm);
            var chosen = __instance.storeResult.Value;
            if (director == null || !sync.Leads(director) || chosen == null || !sync._session.CanSend) {
                return;
            }

            var index = chosen.transform.GetSiblingIndex();
            if (index + 1 >= EnemyFrame.MaxStateActions) {
                return;
            }

            sync._writeRoomEvent.SceneHash = sync._sceneHash;
            sync._writeRoomEvent.Kind = EnemyFrame.RoomEventKind.Director;
            sync._writeRoomEvent.FsmId = director.Id;
            sync._writeRoomEvent.FromState = fsm.ActiveStateName;
            sync._writeRoomEvent.Event = fsm.Name;
            sync._writeRoomEvent.ActionIndex = (byte) (index + 1);
            sync._writeRoomEvent.Reentry = false;
            sync._writeRoomEvent.Write(sync._session.Begin(RoomEventMessage));
            sync._session.End();

            // Y su nombre, que no cambia (antes que el estado: quien lo sigue lo usa al entrar)
            if (chosen.name.Length <= EnemyFrame.MaxNameBytes / 2) {
                sync._writeRoomEvent.Kind = EnemyFrame.RoomEventKind.DirectorValue;
                sync._writeRoomEvent.FromState = ChildMark + fsm.ActiveStateName;
                sync._writeRoomEvent.ActionIndex = 0;
                sync._writeRoomEvent.Text = chosen.name;
                sync._writeRoomEvent.Write(sync._session.Begin(RoomEventMessage));
                sync._session.End();
                sync._writeRoomEvent.Text = string.Empty;
            }
        } catch (Exception e) {
            Log.Warn($"Avisar de la elección del director: {e.Message}");
        }
    }

    private void ScanDirectors() {
        _directors.Clear();
        foreach (var enemy in _enemies.Values) {
            if (enemy.Root == null) {
                continue;
            }

            for (var t = enemy.Root.transform.parent; t != null; t = t.parent) {
                if (Array.IndexOf(DirectorObjects, t.name) < 0 || HasDirector(t.gameObject)) {
                    continue;
                }

                var fsms = t.GetComponents<PlayMakerFSM>();
                if (fsms.Length == 0) {
                    continue;
                }

                // El estado de ahora no se avisa: el primer aviso es cuando arranca (hasta ahí corren en todos)
                var sent = new string[fsms.Length];
                for (var i = 0; i < fsms.Length; i++) {
                    sent[i] = fsms[i].ActiveStateName;
                }

                _directors.Add(new Director {
                    Go = t.gameObject, Fsms = fsms, Lead = enemy, Id = enemy.Id, Sent = sent,
                    WasLeading = enemy.Controller == _session?.LocalId
                });
                Log.Info($"{t.name} dirige a {enemy.Root.name}: sus {fsms.Length} FSM corren solo en el PC que lo mueve");
            }
        }

        var guided = 0;
        foreach (var roomFsm in _roomFsms.Values) {
            if (roomFsm == null || HasDirector(roomFsm.gameObject)) {
                continue;
            }

            var guideName = GuideNameOf(roomFsm.gameObject.name);
            if (guideName == null && !IsRoomDirector(roomFsm.gameObject.name)) {
                continue;
            }

            var go = roomFsm.gameObject;
            var fsms = go.GetComponents<PlayMakerFSM>();
            var sent = new string[fsms.Length];
            for (var i = 0; i < fsms.Length; i++) {
                sent[i] = fsms[i].ActiveStateName;
            }

            var entered = new List<string>[fsms.Length];
            for (var i = 0; i < fsms.Length; i++) {
                entered[i] = new List<string>();
            }

            var director = new Director {
                Go = go, Fsms = fsms, Lead = null, Id = EnemyFrame.Hash("director:" + PathOf(go.transform)), Sent = sent,
                Entered = entered, GuideName = guideName
            };
            if (guideName != null) {
                director.Guide = FindGuide(guideName);
                // Nada más los arranca: hasta que llegue un estado, sus FSM esperan aquí sin avanzar solas
                director.Following = true;
                guided++;
            } else {
                Log.Info($"{go.name}: jefe de la sala sin enemigo; sus {fsms.Length} FSM corren solo en el PC del dueño de la sala");
            }

            director.WasLeading = Leads(director);
            _directors.Add(director);
        }

        if (guided > 0) {
            Log.Info($"{guided} objetos de la sala que mueve la FSM de un jefe: corren solo en el PC que lo mueve");
        }

        // Los hijos de cada uno de la sala, sin los que son de otro director (los brazos van dentro del Padre de la Llama)
        foreach (var director in _directors) {
            if (director.Lead != null || director.Go == null) {
                continue;
            }

            var children = new List<Transform>();
            foreach (var child in director.Go.GetComponentsInChildren<Transform>(true)) {
                if (child == director.Go.transform || UnderOtherDirector(child, director)) {
                    continue;
                }

                if (children.Count >= MaxDirectorChildren) {
                    Log.Warn($"{director.Go.name}: más de {MaxDirectorChildren} hijos; los demás no se encienden igual en los otros PC");
                    break;
                }

                children.Add(child);
            }

            director.Children = children.ToArray();
        }
    }

    private bool UnderOtherDirector(Transform child, Director owner) {
        foreach (var other in _directors) {
            if (other != owner && other.Go != null && other.Go.transform.IsChildOf(owner.Go.transform) &&
                child.IsChildOf(other.Go.transform)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>Los hijos encendidos, en hexadecimal (4 por carácter).</summary>
    private static string ActiveMask(Transform[] children) {
        var text = new char[(children.Length + 3) / 4];
        for (var i = 0; i < text.Length; i++) {
            text[i] = MaskChar(children, i);
        }

        return new string(text);
    }

    /// <summary>El carácter <paramref name="i"/> de <see cref="ActiveMask"/>.</summary>
    private static char MaskChar(Transform[] children, int i) {
        var nibble = 0;
        for (var bit = 0; bit < 4; bit++) {
            var index = i * 4 + bit;
            if (index < children.Length && children[index] != null && children[index].gameObject.activeSelf) {
                nibble |= 1 << bit;
            }
        }

        return "0123456789abcdef"[nibble];
    }

    /// <summary>Si <see cref="ActiveMask"/> daría ahora ese texto, sin crearlo (se mira cada frame).</summary>
    private static bool MaskIs(Transform[] children, string mask) {
        if (mask == null || mask.Length != (children.Length + 3) / 4) {
            return false;
        }

        for (var i = 0; i < mask.Length; i++) {
            if (mask[i] != MaskChar(children, i)) {
                return false;
            }
        }

        return true;
    }

    /// <summary>Un dígito hexadecimal, como Convert.ToInt32(c.ToString(), 16) pero sin crear un texto.</summary>
    private static int HexDigit(char c) => c switch {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => Convert.ToInt32(c.ToString(), 16)
    };

    private void SendActiveChildren(Director director, float now) {
        if (director.Children == null || director.Children.Length == 0 || !_session.CanSend) {
            return;
        }

        // Sin cambios no se crea el texto: esto corre cada frame
        var same = MaskIs(director.Children, director.ActiveSent);
        if (same && now < director.NextActiveSend) {
            return;
        }

        var mask = same ? director.ActiveSent : ActiveMask(director.Children);

        director.ActiveSent = mask;
        director.NextActiveSend = now + ActiveRefresh;
        _writeRoomEvent.SceneHash = _sceneHash;
        _writeRoomEvent.Kind = EnemyFrame.RoomEventKind.DirectorValue;
        _writeRoomEvent.FsmId = director.Id;
        _writeRoomEvent.FromState = ActiveMark;
        _writeRoomEvent.Event = "active";
        _writeRoomEvent.ActionIndex = 0;
        _writeRoomEvent.Text = mask;
        _writeRoomEvent.Write(_session.Begin(RoomEventMessage));
        _session.End();
        _writeRoomEvent.Text = string.Empty;
    }

    private static void ApplyActiveChildren(Director director, string mask) {
        if (director.Children == null) {
            return;
        }

        for (var i = 0; i < director.Children.Length && i / 4 < mask.Length; i++) {
            var nibble = HexDigit(mask[i / 4]);
            var on = (nibble & (1 << (i % 4))) != 0;
            var child = director.Children[i];
            if (child != null && child.gameObject.activeSelf != on) {
                child.gameObject.SetActive(on);
            }
        }
    }

    private static bool IsRoomDirector(string name) {
        foreach (var prefix in RoomDirectorObjects) {
            if (name.StartsWith(prefix, StringComparison.Ordinal)) {
                return true;
            }
        }

        return false;
    }

    private bool HasDirector(GameObject go) {
        foreach (var director in _directors) {
            if (director.Go == go) {
                return true;
            }
        }

        return false;
    }

    /// <summary>El jefe que guía a un objeto de la sala de <see cref="GuidedRoomDirectors"/>, o nulo si no lo es.</summary>
    private string GuideNameOf(string name) {
        foreach (var (scene, prefix, boss) in GuidedRoomDirectors) {
            if (name.StartsWith(prefix, StringComparison.Ordinal) &&
                (scene == null || _scene.StartsWith(scene, StringComparison.Ordinal))) {
                return boss;
            }
        }

        return null;
    }

    private static int HpOf(Enemy enemy) => enemy.Health != null ? enemy.Health.hp : 0;

    private Enemy FindGuide(string name) {
        if (name == RoomBoss) {
            // El jefe que guía al director de la pelea, si lo hay (en los Bailarines del Trébol un «NPC» de 1000 de vida
            // pasaba por jefe); si no, el de más vida con estados de calma (vivo)
            foreach (var director in _directors) {
                if (director.Lead?.Root != null && !director.Lead.Dead) {
                    return director.Lead;
                }
            }

            Enemy best = null;
            foreach (var enemy in _enemies.Values) {
                if (enemy.Root != null && !enemy.Dead && enemy.CalmStates != null &&
                    (best == null || HpOf(enemy) > HpOf(best))) {
                    best = enemy;
                }
            }

            return best;
        }

        foreach (var enemy in _enemies.Values) {
            if (enemy.Root != null && enemy.Root.name == name) {
                return enemy;
            }
        }

        return null;
    }

    private bool Leads(Director director) {
        if (_session == null) {
            return false;
        }

        if (director.Lead != null) {
            return director.Lead.Root != null && !director.Lead.Puppet && director.Lead.Controller == _session.LocalId;
        }

        if (director.GuideName != null && director.Guide == null) {
            director.Guide = FindGuide(director.GuideName);
        }

        // Guiado: el PC que mueve a su jefe (sin el jefe, el dueño de la sala)
        var guide = director.Guide;
        return guide?.Root != null
            ? !guide.Puppet && guide.Controller == _session.LocalId
            : OwnerOfScene() == _session.LocalId;
    }

    /// <summary>Cada frame: quien lo corre avisa de sus cambios de estado; quien pasa a correrlo sigue desde ahí.</summary>
    private void UpdateDirectors() {
        _spawningDirector = null;
        SpawningStack.Clear();
        if (_session == null || _directors.Count == 0) {
            return;
        }

        foreach (var director in _directors) {
            if (director.Go == null) {
                continue;
            }

            // Lo que ya creó cada PC sigue con quien lo creó hasta que termina (ver DirectorSpawn.Own)
            var leading = Leads(director);
            if (leading && !director.WasLeading && director.Following) {
                // Ahora lo mueve este PC: sus FSM estaban paradas siguiendo al otro; vuelven a entrar donde están
                foreach (var fsm in director.Fsms) {
                    RestartState(fsm);
                }

                Log.Info($"{director.Go.name}: ahora lo corre este PC, desde donde iba");
            }

            if (leading != director.WasLeading && director.Lead == null) {
                // Cambió quien lo corre: hasta el próximo estado del otro PC no se le sigue
                director.Following = false;
            }

            director.WasLeading = leading;
            if (!leading) {
                if (director.Entered != null) {
                    foreach (var entered in director.Entered) {
                        entered.Clear();
                    }
                }

                continue;
            }

            if (director.Lead == null) {
                SendActiveChildren(director, Time.unscaledTime);
            }

            var poseSent = director.GuideName == null;
            for (var i = 0; i < director.Fsms.Length; i++) {
                var fsm = director.Fsms[i];
                if (fsm == null || !fsm.enabled) {
                    continue;
                }

                var changed = director.Entered != null && director.Entered[i].Count > 0 ||
                              !string.IsNullOrEmpty(fsm.ActiveStateName) && fsm.ActiveStateName != director.Sent[i];
                if (changed && !poseSent) {
                    // Antes que el estado: quien lo sigue lo pone ahí y luego entra (dispara con ese giro)
                    poseSent = true;
                    SendDirectorPose(director);
                }

                if (director.Entered != null && director.Entered[i].Count > 0) {
                    // Todos los estados del frame, en orden
                    var entered = director.Entered[i];
                    // Si el primero es el estado que ya se había mandado, es una reentrada: quien lo sigue ya está ahí
                    var previous = director.Sent[i];
                    foreach (var passed in entered) {
                        _directorStatesSent++;
                        SendDirectorState(director, fsm, passed, passed == previous);
                        previous = passed;
                    }

                    director.Sent[i] = entered[entered.Count - 1];
                    entered.Clear();
                    continue;
                }

                var state = fsm.ActiveStateName;
                if (string.IsNullOrEmpty(state) || state == director.Sent[i]) {
                    continue;
                }

                director.Sent[i] = state;
                _directorStatesSent++;
                SendDirectorState(director, fsm, state, false);
            }

            if (poseSent && director.GuideName != null) {
                director.NextPose = Time.unscaledTime + PoseInterval;
            } else if (director.GuideName != null && Time.unscaledTime >= director.NextPose && Moving(director)) {
                // Mientras vuela, su sitio va seguido: si no, quien lo sigue lo veía solo al cambiar de estado (las campanas
                // de la Bestia Campana aparecían a mitad del recorrido)
                director.NextPose = Time.unscaledTime + PoseInterval;
                SendDirectorPose(director);
            }
        }
    }

    /// <summary>Cada cuánto se manda el sitio de un director guiado que se mueve (unas 15 veces por segundo).</summary>
    private const float PoseInterval = 1f / 15f;

    /// <summary>Si un director guiado se mueve por su física (lanzado, cayendo, rebotando).</summary>
    private static bool Moving(Director director) {
        var body = director.Body;
        if (body == null) {
            body = director.Body = director.Go.GetComponent<Rigidbody2D>();
            if (body == null) {
                return false;
            }
        }

        return body.simulated && (body.linearVelocity.sqrMagnitude > 0.01f || Mathf.Abs(body.angularVelocity) > 1f);
    }

    private void SendDirectorState(Director director, PlayMakerFSM fsm, string state, bool reentry) {
        if (!_session.CanSend) {
            return;
        }

        // Sin registro por estado: van varios por segundo
        _writeRoomEvent.SceneHash = _sceneHash;
        _writeRoomEvent.Kind = EnemyFrame.RoomEventKind.Director;
        _writeRoomEvent.FsmId = director.Id;
        _writeRoomEvent.FromState = state;
        _writeRoomEvent.Event = fsm.FsmName;
        _writeRoomEvent.ActionIndex = 0;
        _writeRoomEvent.Reentry = reentry;
        _writeRoomEvent.Write(_session.Begin(RoomEventMessage));
        _session.End();
    }

    /// <summary>Dónde está un director guiado y su giro (en el PC que lo corre).</summary>
    private void SendDirectorPose(Director director) {
        if (!_session.CanSend || director.Go == null) {
            return;
        }

        var t = director.Go.transform;
        var position = t.position;
        _writeRoomEvent.SceneHash = _sceneHash;
        _writeRoomEvent.Kind = EnemyFrame.RoomEventKind.DirectorValue;
        _writeRoomEvent.FsmId = director.Id;
        _writeRoomEvent.FromState = PoseMark;
        _writeRoomEvent.Event = "pose";
        _writeRoomEvent.ActionIndex = 0;
        // Con su velocidad: quien lo sigue lo deja moverse igual hasta el siguiente aviso
        var body = director.Body != null ? director.Body : director.Body = director.Go.GetComponent<Rigidbody2D>();
        var velocity = body != null ? body.linearVelocity : Vector2.zero;
        _writeRoomEvent.Text = string.Format(CultureInfo.InvariantCulture, "{0:F3};{1:F3};{2:F2};{3:F2};{4:F2}", position.x,
            position.y, t.eulerAngles.z, velocity.x, velocity.y);
        _writeRoomEvent.Write(_session.Begin(RoomEventMessage));
        _session.End();
        _writeRoomEvent.Text = string.Empty;
    }

    /// <summary>Quien sigue a un director guiado: lo pone donde está en el PC que lo corre.</summary>
    private static void ApplyDirectorPose(Director director, string text) {
        var parts = text.Split(';');
        var velocity = Vector2.zero;
        if (parts.Length == 5 &&
            (!float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out velocity.x) ||
             !float.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out velocity.y) ||
             !IsSane(velocity.x) || !IsSane(velocity.y) || velocity.sqrMagnitude > 1000000f)) {
            return;
        }

        if (parts.Length is not (3 or 5) ||
            !float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
            !float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) ||
            !float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var angle) ||
            !IsSane(x) || !IsSane(y) || !IsSane(angle)) {
            return;
        }

        var t = director.Go.transform;
        t.position = new Vector3(x, y, t.position.z);
        var euler = t.eulerAngles;
        t.eulerAngles = new Vector3(euler.x, euler.y, angle);
        var body = director.Go.GetComponent<Rigidbody2D>();
        if (body != null) {
            body.position = new Vector2(x, y);
            body.rotation = angle;
            if (parts.Length == 5 && body.bodyType != RigidbodyType2D.Static) {
                body.linearVelocity = velocity;
            }
        }
    }

    /// <summary>Un número de otro PC que se puede usar como posición o giro.</summary>
    private static bool IsSane(float value) => !float.IsNaN(value) && !float.IsInfinity(value) && Mathf.Abs(value) < 100000f;

    /// <summary>Si el estado crea algo al entrar (del pool o nuevo).</summary>
    private static bool CreatesObjects(FsmState state) {
        if (state?.Actions == null) {
            return false;
        }

        foreach (var action in state.Actions) {
            var name = action?.GetType().Name ?? string.Empty;
            if (name.StartsWith("SpawnObject", StringComparison.Ordinal) || name.StartsWith("FlingObjects", StringComparison.Ordinal) ||
                name.StartsWith("CreateObject", StringComparison.Ordinal)) {
                return true;
            }
        }

        return false;
    }

    private static bool HasTransition(FsmState state, string name) {
        foreach (var transition in state.Transitions) {
            if (transition.EventName == name) {
                return true;
            }
        }

        return false;
    }

    private static void RestartState(PlayMakerFSM fsm) {
        if (fsm == null || !fsm.enabled || string.IsNullOrEmpty(fsm.ActiveStateName)) {
            return;
        }

        try {
            var state = fsm.ActiveStateName;
            _applyingDirector = true;
            var current = fsm.Fsm.GetState(state);
            if (CreatesObjects(current) && HasTransition(current, "FINISHED")) {
                // Lo que crea ese estado ya se creó aquí al seguirlo (la bola de la campana de la Viuda): volver a entrar
                // lo crearía otra vez. Se sigue adelante, como al acabar ese estado.
                fsm.Fsm.Event("FINISHED");
                return;
            }

            fsm.Fsm.SwitchState(current);
        } catch (Exception e) {
            Log.Warn($"Volver a entrar en {fsm.FsmName}: {e.Message}");
        } finally {
            _applyingDirector = false;
        }
    }

    /// <summary>Un estado de un director que corre otro PC.</summary>
    private void ApplyDirector(SessionPlayer from, EnemyFrame.RoomEvent received) {
        foreach (var director in _directors) {
            if (director.Id != received.FsmId || director.Go == null) {
                continue;
            }

            if (received.Kind == EnemyFrame.RoomEventKind.DirectorValue && received.FromState == ActiveMark) {
                if (!Leads(director) && director.Following && IsHex(received.Text)) {
                    ApplyActiveChildren(director, received.Text);
                }

                return;
            }

            if (received.Kind == EnemyFrame.RoomEventKind.DirectorValue && received.FromState.Length > 1 &&
                received.FromState[0] == ChildMark) {
                if (!Leads(director) && received.Text.Length > 0) {
                    _directorChoiceNames[ChoiceKey(director.Id, received.Event, received.FromState.Substring(1))] = received.Text;
                }

                return;
            }

            if (received.Kind == EnemyFrame.RoomEventKind.DirectorValue && received.FromState == PoseMark) {
                // También antes del primer estado: el sitio llega justo antes de él
                if (!Leads(director) && director.GuideName != null) {
                    director.LastPose = received.Text;
                    director.LastPoseFrame = Time.frameCount;
                    ApplyDirectorPose(director, received.Text);
                }

                return;
            }

            if (received.Kind == EnemyFrame.RoomEventKind.DirectorValue && received.FromState.Length > 1 &&
                received.FromState[0] == VariableMark) {
                // El daño de un golpe que llega detrás: lo usa quien lo corre
                if (Leads(director)) {
                    SetDirectorInt(director, received.Event, received.FromState.Substring(1), received.Text);
                    SetDirectorDamager(director, received.Event, _players?.AvatarBody(from.Id));
                }

                return;
            }

            if (Leads(director)) {
                return;
            }

            if (received.Kind == EnemyFrame.RoomEventKind.DirectorValue) {
                if (float.TryParse(received.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
                    !float.IsNaN(value) && !float.IsInfinity(value)) {
                    _directorValues[ValueKey(director.Id, received.Event, received.FromState, received.ActionIndex)] = value;
                }

                return;
            }

            if (received.ActionIndex > 0) {
                // Lo que salió al azar en ese estado: se usa al entrar en él
                _directorChoices[ChoiceKey(director.Id, received.Event, received.FromState)] = received.ActionIndex - 1;
                return;
            }

            foreach (var fsm in director.Fsms) {
                if (fsm == null || fsm.FsmName != received.Event) {
                    continue;
                }

                if (!director.Following) {
                    director.Following = true;
                    Log.Info($"{director.Go.name}: lo corre el PC de {from.Id}; aquí sigue sus estados");
                }

                // Con la marca de reentrada se entra aunque ya esté en ese estado
                if (!received.Reentry && fsm.ActiveStateName == received.FromState || fsm.Fsm.GetState(received.FromState) == null) {
                    return;
                }

                _applyingDirector = true;
                try {
                    if (!fsm.enabled) {
                        fsm.enabled = true;
                    }

                    var leftRoar = HasRoar(fsm.Fsm.ActiveState);
                    if (_directorStatesApplied < 80) {
                        Log.Info($"{director.Go.name}/{fsm.FsmName}: de {fsm.ActiveStateName} a {received.FromState}, como en el otro PC");
                    }

                    fsm.SetState(received.FromState);
                    _directorStatesApplied++;
                    if (director.GuideName != null && director.LastPoseFrame == Time.frameCount && director.LastPose != null) {
                        // El sitio llegó con estos estados y es el de después de ellos: lo que el estado movió aquí (el
                        // «Translate» al azar de la campana que cae, que ya venía sumado) se deshace, y el aviso de polvo
                        // sale donde cae
                        ApplyDirectorPose(director, director.LastPose);
                    }
                    if (leftRoar) {
                        StopRoarHere(director.Go.name, received.FromState);
                    }
                } catch (Exception e) {
                    Log.Warn($"{director.Go.name}/{fsm.FsmName} a {received.FromState}: {e.Message}");
                } finally {
                    _applyingDirector = false;
                }

                return;
            }
        }
    }

    /// <summary>Si el estado arranca o para el rugido de un jefe (que aturde a Hornet).</summary>
    private static bool HasRoar(FsmState state) {
        if (state?.Actions == null) {
            return false;
        }

        foreach (var action in state.Actions) {
            if (action != null && action.GetType().Name is "StartRoarEmitter" or "StartRoarEmitterV2" or "StopRoarEmitter") {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Quien sigue a un director sale de un estado con rugido antes de llegar a pararlo: allí sus esperas no avanzan
    /// (sus eventos se descartan) y el PC que lo corre ya pasó al siguiente. El «Intro» del Padre de la Llama arranca el
    /// rugido y lo para tras 6 s de esperas: la Hornet de aquí se quedaba aturdida para siempre, sin poder atacar. Se hace
    /// lo de <c>StopRoarEmitter</c>: apagar los emisores y soltar a Hornet si sigue bloqueada.
    /// </summary>
    private void StopRoarHere(string director, string state) {
        try {
            foreach (var name in new[] { "Roar Wave Emitter", "Roar Wave Emitter Small" }) {
                var emitter = GameObject.Find("_GameCameras/" + name);
                if (emitter != null) {
                    foreach (var fsm in emitter.GetComponents<PlayMakerFSM>()) {
                        fsm.SendEvent("END");
                    }
                }
            }

            var wound = HeroWound();
            if (wound != null && IsRoarLock(wound.ActiveStateName)) {
                wound.SendEvent("ROAR EXIT");
                Log.Info($"{director} pasó a {state} sin parar su rugido aquí: se para y Hornet se suelta");
            }
        } catch (Exception e) {
            Log.Warn($"Parar el rugido de {director}: {e.Message}");
        }
    }

    private static bool IsRoarLock(string state) =>
        state is "Roar Lock Start" or "Lock Grounded" or "Lock Air" or "Burst Lock" or "Set Push Direction" ||
        state != null && state.StartsWith("Check ", StringComparison.Ordinal);

    /// <summary>
    /// En los PC que siguen a un director: sus FSM no avanzan con sus propios eventos. Los de daño de uno de la sala (un
    /// golpe de la Hornet de aquí) se le pasan al PC que lo corre.
    /// </summary>
    private bool BlocksDirectorEvent(Fsm fsm, string name) {
        if (BlocksSpawnEvent(fsm)) {
            return true;
        }

        foreach (var director in _directors) {
            if (!director.Following || director.Go == null || fsm.GameObject != director.Go || Leads(director)) {
                continue;
            }

            if (_applyingDirector) {
                // Al poner un director de la sala en el estado del otro PC, no sigue solo a los siguientes: «Get Summon
                // Pos» pasaba aquí a «Summon» y creaba una llama de más (el otro PC manda cada estado por el que pasa).
                return director.Lead == null;
            }

            // Un evento de sala que aplica el mod (llegó de otro PC) no se devuelve: con 3 o más jugadores rebotaba
            if (director.Lead == null && !_applyingRoomEvent && IsDamageEvent(name)) {
                ForwardDirectorEvent(director, fsm, name);
            }

            return true;
        }

        return false;
    }

    /// <summary>
    /// Alguien entró en la sala: los directores que corre este PC vuelven a mandar su estado, su sitio y sus hijos
    /// encendidos aunque no hayan cambiado (quien llega tarde no vio los anteriores).
    /// </summary>
    private void ResendDirectorStates() {
        var count = 0;
        foreach (var director in _directors) {
            if (!director.WasLeading || director.Go == null) {
                continue;
            }

            Array.Clear(director.Sent, 0, director.Sent.Length);
            director.ActiveSent = null;
            director.NextActiveSend = 0f;
            director.NextPose = 0f;
            count++;
        }

        if (count > 0) {
            Log.Info($"Entró alguien: {count} directores vuelven a mandar su estado");
        }
    }

    private static bool IsDamageEvent(string name) =>
        name != null && (name.Contains("DAMAGE") || name.Contains("HIT")) && !IsLocalOnly(name);

    /// <summary>Un golpe a un director de la sala en un PC que lo sigue: al que lo corre, como evento de sala.</summary>
    private void ForwardDirectorEvent(Director director, Fsm fsm, string name) {
        if (_session == null || !_session.CanSend || !_roomFsmIds.TryGetValue(fsm, out var id) || Flooding(id, name)) {
            return;
        }

        // Primero el daño que apuntó ReceivedDamage aquí: allí su variable tiene el del último golpe de allí
        var damage = fsm.Variables?.FindFsmInt(DamageVariable);
        if (damage != null) {
            _writeRoomEvent.SceneHash = _sceneHash;
            _writeRoomEvent.Kind = EnemyFrame.RoomEventKind.DirectorValue;
            _writeRoomEvent.FsmId = director.Id;
            _writeRoomEvent.FromState = VariableMark + DamageVariable;
            _writeRoomEvent.Event = fsm.Name;
            _writeRoomEvent.ActionIndex = 0;
            _writeRoomEvent.Text = damage.Value.ToString(CultureInfo.InvariantCulture);
            _writeRoomEvent.Write(_session.Begin(RoomEventMessage));
            _session.End();
            _writeRoomEvent.Text = string.Empty;
        }

        _directorEventsForwarded++;
        SendRoomEvent(EnemyFrame.RoomEventKind.Fsm, id, fsm.ActiveStateName ?? string.Empty, name);
    }

    private static bool IsHex(string text) {
        foreach (var c in text) {
            if (!(c is >= '0' and <= '9' or >= 'a' and <= 'f')) {
                return false;
            }
        }

        return text.Length > 0;
    }

    /// <summary>
    /// Quién golpeó, para el golpe que llega de otro PC: la marioneta de ese jugador. Sin él, el núcleo del Padre de la
    /// Llama se quedaba en «Wobble Dir» (elige hacia dónde tambalearse según quién pegó) y no contaba más golpes.
    /// </summary>
    private static void SetDirectorDamager(Director director, string fsmName, GameObject damager) {
        if (damager == null) {
            return;
        }

        foreach (var fsm in director.Fsms) {
            if (fsm != null && fsm.Fsm != null && fsm.Fsm.Name == fsmName) {
                var target = fsm.FsmVariables.FindFsmGameObject(DamagerVariable);
                if (target != null) {
                    target.Value = damager;
                }

                return;
            }
        }
    }

    private static void SetDirectorInt(Director director, string fsmName, string variable, string text) {
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) || value < 0 ||
            value > EnemyFrame.MaxDamage) {
            return;
        }

        foreach (var fsm in director.Fsms) {
            if (fsm != null && fsm.Fsm != null && fsm.Fsm.Name == fsmName) {
                var target = fsm.FsmVariables.FindFsmInt(variable);
                if (target != null) {
                    target.Value = value;
                }

                return;
            }
        }
    }
}
