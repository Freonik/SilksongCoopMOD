using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilksongCoop.Game.Players.Visuals;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Eventos de sala de las peleas de jefe. Cada PC corre su copia de la sala, pero el jefe solo lo mueve un PC, y en
/// los demás su FSM está apagada. Muchas peleas dependen de lo que esa FSM manda a la sala (puertas que se cierran y se
/// abren, el aviso de que el jefe murió al control de la sala, registros de eventos, cambios de fase), y su arranque
/// depende de que cada Hornet toque el disparador. Para que la pelea sea la misma en todos los PC:
/// <list type="bullet">
/// <item><b>Lo que manda un jefe a la sala</b>: si una FSM de un enemigo que mueve este PC manda un evento a una FSM que
/// no es de un enemigo, o a un registro, se repite en los demás PC;</item>
/// <item><b>Control de la sala</b>: las FSM que dirigen una pelea de jefe (las que muestran su título, cierran las
/// puertas o le mandan «BATTLE START» al jefe) repiten en los demás PC cada evento que las saca de un estado, como el
/// disparador de entrada o el fin de un diálogo.</item>
/// <item><b>Lo que se ve y se oye</b>: el título del jefe, su rugido (que aturde a cada Hornet de la sala) y su música
/// los lanza la FSM del jefe; se hacen también con su marioneta en los demás PC.</item>
/// </list>
/// Quien lo recibe lo aplica solo si su FSM está en el mismo estado, así un evento atrasado o repetido no la mueve
/// dos veces. No se repiten los eventos internos (<c>FINISHED</c>) ni los del héroe, que son de cada PC.
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Un evento de sala de una pelea de jefe (de quien lo recibió a los demás de la sala).</summary>
    public const MessageType RoomEventMessage = (MessageType) 73;

    /// <summary>Eventos que reconocen el control de una pelea de jefe cuando una FSM los manda.</summary>
    private static readonly HashSet<string> BossControlEvents = new(StringComparer.Ordinal) {
        "BATTLE START", "BG CLOSE", "BOSS GATES CLOSE"
    };

    /// <summary>Acciones que solo usan las peleas de jefe.</summary>
    private static readonly HashSet<string> BossControlActions = new(StringComparer.Ordinal) {
        "DisplayBossTitle", "StartRoarEmitter", "StartRoarEmitterV2"
    };

    /// <summary>Acciones de la FSM de un jefe que se repiten con su marioneta (por el nombre de su clase).</summary>
    /// <c>SetDarknessLevel</c>: la oscuridad que pone el jefe en la sala (la Reina Astilla en Shellwood_18, «Roar 4»); su
    /// FSM solo corre en el PC que lo mueve y el resto seguía con la sala clara.
    /// <c>ActivateGameObjectDelay</c> y <c>SetPositionToObject2D</c>: los efectos sueltos que el jefe coloca junto a él y
    /// enciende un instante después (la explosión de sal del Kelp de Sea of Sorrow, «Salt Bomb Blast», que su FSM suelta al
    /// empezar); en el PC que no lo mueve no salían.
    /// <c>StartRoarEmitterV2</c>: el rugido de los jefes de Sea of Sorrow (la gaviota gigante al llamar a las pequeñas,
    /// «Summon Roar»); con solo la primera versión, su onda no salía en el PC que no lo mueve.
    /// <c>SetPosition</c>, <c>SetPositionToObject</c>, <c>SetScale</c> y <c>SetMeshRenderer</c>: lo que el Cuarto Coro coloca
    /// fuera de su cabeza. El destello de la mano («Hand Burst», que el jefe pone sobre su mano o a su lado antes de
    /// encenderlo), las corrientes de la última fase («Updrafts», que sube a la sala con SetPosition y=0) y el puño de la
    /// mano derecha (esconde la mano, la estira y enciende el puño). Antes solo se repetía el encendido: el destello salía
    /// donde quedó la vez anterior y las corrientes no subían en el PC que no lo mueve.
    /// <c>SetParent</c>: en el barrido, el Cuarto Coro cuelga el destello de su cuerpo y luego lo coloca en coordenadas
    /// locales; sin colgarlo, en el otro PC esas coordenadas iban al mundo (11,5; 2,3) y el destello salía fuera de la sala.
    private static readonly string[] MirroredActions = {
        "DisplayBossTitle", "StartRoarEmitter", "StartRoarEmitterV2", "StopRoarEmitter", "ApplyMusicCue", "TransitionToAudioSnapshot",
        "ActivateGameObject", "ActivateAllChildren", "AnimatorPlay", "Tk2dPlayAnimationChildren", "SetDarknessLevel",
        "ActivateGameObjectDelay", "SetPositionToObject2D", "SetPositionToObject", "SetPosition", "SetScale", "SetMeshRenderer",
        "SetParent"
    };

    /// <summary>
    /// De esas, las que cambian un objeto: solo se repiten si es de la sala y no del jefe (el fondo que cambia de fase,
    /// las olas, la cámara fija de un momento, los tentáculos de Voltvyrm, que son de la sala y los anima su FSM). Lo de
    /// dentro del jefe ya llega con sus partes.
    /// </summary>
    /// <c>ActivateAllChildren</c>: las campanas del suelo de la Viuda («Ground Bells»), que la jefa enciende al correr por
    /// el suelo; sin repetirla no salían en el PC que no la mueve.
    private static readonly string[] SceneActions = {
        "ActivateGameObject", "ActivateAllChildren", "AnimatorPlay", "Tk2dPlayAnimationChildren", "ActivateGameObjectDelay",
        "SetPositionToObject2D", "SetPositionToObject", "SetPosition", "SetScale", "SetMeshRenderer", "SetParent"
    };

    /// <summary>
    /// De esas, las que mueven o escalan: no se repiten sobre el armazón del jefe, que ya llega con su posición y su escala
    /// en cada estado (y su FSM las saca de variables que en la marioneta están viejas, como «Slam Pos»).
    /// </summary>
    private static readonly string[] RigPlacingActions = {
        "SetPositionToObject2D", "SetPositionToObject", "SetPosition", "SetScale", "SetParent"
    };

    /// <summary>
    /// Si la acción coloca algo junto a una Hornet: eso es de cada PC (en el otro sería su Hornet), no se repite.
    /// </summary>
    private static bool PlacesAtHero(FsmStateAction action) {
        if (action is HutongGames.PlayMaker.Actions.SetParent parenting) {
            // Descolgarlo (sin padre) vale en todos los PC; colgarlo de una Hornet, no
            var parent = parenting.parent?.Value;
            return parent != null && (HeroOwnership.IsOwned(parent.transform) || parent.GetComponentInParent<HeroController>(true) != null);
        }

        var target = action switch {
            HutongGames.PlayMaker.Actions.SetPositionToObject2D place => place.targetObject,
            HutongGames.PlayMaker.Actions.SetPositionToObject place => place.targetObject,
            _ => null
        };
        if (target == null) {
            return action is HutongGames.PlayMaker.Actions.SetPositionToObject2D or HutongGames.PlayMaker.Actions.SetPositionToObject;
        }

        return target.Value == null || HeroOwnership.IsOwned(target.Value.transform) ||
               target.Value.GetComponentInParent<HeroController>(true) != null;
    }

    private static readonly Dictionary<Type, System.Reflection.FieldInfo> TargetFields = new();

    /// <summary>El objeto que coloca, escala o esconde la acción (para el registro).</summary>
    private static string PlacedName(Fsm fsm, FsmStateAction action) {
        var target = TargetOf(fsm, action);
        return target != null ? target.name : "?";
    }

    /// <summary>El objeto sobre el que actúa la acción (su campo «gameObject»), o null.</summary>
    private static GameObject TargetOf(Fsm fsm, FsmStateAction action) {
        try {
            var value = AccessTools.Field(action.GetType(), "gameObject")?.GetValue(action);
            return value switch {
                FsmOwnerDefault owner => fsm.GetOwnerDefaultTarget(owner),
                FsmGameObject variable => variable.Value,
                _ => null
            };
        } catch (Exception) {
            return null;
        }
    }

    /// <summary>
    /// Si la acción de colocar o escalar saca su valor de una variable de la FSM: en la marioneta esa variable está vieja
    /// (la FSM no corre), y repetirla dejaría el objeto en otro sitio que en el dueño. Solo se repiten las de valores fijos,
    /// como las corrientes del Cuarto Coro (y=0) o su destello junto a la mano.
    /// </summary>
    private static bool PlacesFromVariables(FsmStateAction action) {
        static bool Variable(NamedVariable value) => value != null && value.UseVariable && !value.IsNone;
        return action switch {
            HutongGames.PlayMaker.Actions.SetPosition set =>
                Variable(set.vector) || Variable(set.x) || Variable(set.y) || Variable(set.z),
            HutongGames.PlayMaker.Actions.SetScale scale =>
                Variable(scale.vector) || Variable(scale.x) || Variable(scale.y) || Variable(scale.z),
            HutongGames.PlayMaker.Actions.SetPositionToObject place =>
                Variable(place.xOffset) || Variable(place.yOffset) || Variable(place.zOffset),
            HutongGames.PlayMaker.Actions.SetMeshRenderer mesh => Variable(mesh.active),
            _ => false
        };
    }

    /// <summary>Dentro de una de esas acciones en el dueño: lo que mande a los registros ya lo hará la marioneta.</summary>
    private static int _inMirroredAction;

    /// <summary>Se está aplicando un evento que llegó de otro PC: no se vuelve a avisar.</summary>
    private static bool _applyingRoomEvent;

    /// <summary>Si se está repitiendo aquí un evento que pasó en otro PC de la sala.</summary>
    internal static bool ApplyingRoomEvent => _applyingRoomEvent;

    private readonly EnemyFrame.RoomEvent _readRoomEvent = new();
    private readonly EnemyFrame.RoomEvent _writeRoomEvent = new();

    /// <summary>FSM de la sala que no son de enemigos, por su huella (ruta y nombre), en los dos sentidos.</summary>
    private readonly Dictionary<uint, PlayMakerFSM> _roomFsms = new();

    private readonly Dictionary<Fsm, uint> _roomFsmIds = new();

    /// <summary>De esas, las que dirigen una pelea de jefe.</summary>
    private readonly HashSet<Fsm> _bossControls = new();

    /// <summary>
    /// FSM de sala que no son de un jefe pero cuyos eventos tienen que pasar en todos los PC (sala, objeto, FSM y
    /// eventos). El ascensor que se rompe de Under_01 avanza con los golpes a su palanca («HIT LEVER», «BREAK LEVER»): sin
    /// repetirlos, solo avanzaba en el PC de quien golpeaba y los demás se quedaban dentro, parados.
    /// </summary>
    private static readonly (string Scene, string Object, string Fsm, string[] Events)[] MirroredRoomEvents = {
        ("Under_01", "Understore_lift", "Control", new[] { "HIT LEVER", "BREAK LEVER" }),
        // Las campanas del suelo de la Viuda: cada soporte las saca cuando algo lo pisa en ese PC
        ("Belltown_Shrine", "Holder 1", "FSM", new[] { "ENTER" }), ("Belltown_Shrine", "Holder 2", "FSM", new[] { "ENTER" }),
        ("Belltown_Shrine", "Holder 3", "FSM", new[] { "ENTER" }), ("Belltown_Shrine", "Holder 4", "FSM", new[] { "ENTER" })
    };

    /// <summary>
    /// Como <see cref="MirroredRoomEvents"/> pero en cualquier sala, por el principio del nombre del objeto. Los cables
    /// trampa (Bone_01b, Mosstown_02, Chapel_Wanderer y los del pantano de Shadow_*) sueltan los pinchos o las estacas
    /// cuando los toca Hornet o un enemigo («TOUCH») o los cortan («CUT»): sin repetirlo, la trampa solo saltaba en el PC
    /// de quien la tocaba. En los demás pasa lo mismo, también su comprobación de cámara (fuera de la pantalla no salta).
    /// Las lianas de seda gruesas («Thick Silk Vines»: las que atan a la Bestia Campana en Bone_05_boss y las que cierran
    /// pasos en Mosstown_02) se rompen con un ataque de seda («DESTROY» de su «Special Detector»): sin repetirlo, en el otro
    /// PC seguían ahí aunque la pelea empezara (lo contó un jugador).
    /// </summary>
    private static readonly (string Prefix, string Fsm, string[] Events)[] MirroredByName = {
        ("Pilgrim Trap Wire", "Control", new[] { "TOUCH", "CUT" }),
        ("Swamp Trap Wire", "Control", new[] { "TOUCH", "CUT" }),
        ("Thick Silk Vines", "Control", new[] { "DESTROY" })
    };

    /// <summary>Las FSM de esta sala de <see cref="MirroredRoomEvents"/>, con sus eventos.</summary>
    private readonly Dictionary<Fsm, string[]> _mirroredFsms = new();

    /// <summary>
    /// FSM de objetos guardados de la sala (con <c>PersistentBoolItem</c> o <c>PersistentIntItem</c> en su objeto) que
    /// esperan un golpe o un aviso y luego se animan: plataformas colgadas de cadenas que caen, trampas, rejas. Cada evento
    /// que las saca de un estado se repite en los demás PC de la sala, así la animación pasa en todos a la vez en vez de
    /// saltar al estado guardado. No entran las que ya repite otro camino (enemigos, el escenario compartido, el botín,
    /// los bancos y lo que se habla o se recoge).
    /// </summary>
    private readonly HashSet<Fsm> _sceneItemFsms = new();

    /// <summary>Cuándo se repitió (o se avisó) por última vez un evento de una FSM de objeto guardado, por su objeto.</summary>
    private static readonly Dictionary<GameObject, float> LiveItemEvents = new();

    /// <summary>Segundos en que el cambio guardado de un objeto no lo salta al final si su FSM ya recibió el evento en vivo.</summary>
    private const float LiveItemEventSeconds = 30f;

    /// <summary>
    /// Si la FSM de este objeto guardado recibió hace poco el evento en vivo (aquí o en el PC del compañero): su animación ya
    /// va en camino y el cambio guardado que llega después no tiene que saltarla al final.
    /// </summary>
    internal static bool RecentLiveItemEvent(GameObject go) =>
        go != null && LiveItemEvents.TryGetValue(go, out var time) && Time.unscaledTime - time < LiveItemEventSeconds;

    private static void NoteLiveItemEvent(Fsm fsm) {
        var go = fsm?.GameObject;
        if (go != null) {
            LiveItemEvents[go] = Time.unscaledTime;
        }
    }

    /// <summary>
    /// Si una FSM es de un objeto guardado de los de <see cref="_sceneItemFsms"/>: su objeto guarda su estado y no es de
    /// otra sincronía (enemigo, rompible, cofre, banco, recogible, escenario compartido ni de Hornet) ni una escena que le
    /// quite el mando a Hornet.
    /// </summary>
    private static bool IsSceneItemFsm(PlayMakerFSM fsm) {
        var go = fsm.gameObject;
        if (go.GetComponent<PersistentBoolItem>() == null && go.GetComponent<PersistentIntItem>() == null) {
            return false;
        }

        if (fsm.FsmName is "Chest Control" or "Unlock Behaviour" || fsm.Fsm.GetState("Spawn Items") != null ||
            go.GetComponent<Breakable>() != null || go.GetComponent<HealthManager>() != null ||
            go.GetComponent<InteractableBase>() != null || go.GetComponent<ItemReceptacle>() != null ||
            go.GetComponent<CollectableItemPickup>() != null || go.GetComponent<BattleScene>() != null ||
            HeroOwnership.IsOwned(go.transform)) {
            return false;
        }

        // Una escena que le quita el mando a Hornet (el desmayo del prólogo guarda que ya pasó) es de quien la vive: repetir
        // sus eventos la empezaba en el compañero, lo que «Escenas juntos» ya evita a propósito. Con todas las FSM de su
        // objeto: la sacudida de cámara del desmayo («Shake») va aparte de la que quita el mando
        foreach (var other in go.GetComponents<PlayMakerFSM>()) {
            if (other != null && Features.SharedScenes.AnyStateTakesControl(other.Fsm)) {
                return false;
            }
        }

        return !World.SceneryBreaks.IsSharedScenery(go);
    }

    private int _roomEventsSent;
    private int _roomEventsApplied;

    private static void InstallRoomEvents(Harmony harmony) {
        var prefix = new HarmonyMethod(typeof(EnemySync), nameof(FsmEventPrefix));
        var process = AccessTools.Method(typeof(Fsm), "ProcessEvent");
        var single = AccessTools.Method(typeof(Fsm), nameof(Fsm.Event), new[] { typeof(FsmEvent) });
        var hooked = process ?? single;
        if (hooked != null) {
            harmony.Patch(hooked, prefix: prefix);
            Log.Info($"Gancho de eventos de FSM: Fsm.{hooked.Name} (peleas de jefe en todos los PC)");
        } else {
            Log.Error("No se encontró Fsm.ProcessEvent ni Fsm.Event: las peleas de jefe no se repetirán en los otros PC");
        }

        // El título de jefe que muestra cualquier FSM (la del jefe o la intro de la sala, como la de Lace perdida), para el
        // nombre de su barra
        var displayTitle = AccessTools.TypeByName("DisplayBossTitle");
        var titleEnter = displayTitle != null ? AccessTools.Method(displayTitle, "OnEnter") : null;
        if (titleEnter != null) {
            harmony.Patch(titleEnter, postfix: new HarmonyMethod(typeof(EnemySync), nameof(DisplayBossTitlePostfix)));
        } else {
            Log.Warn("No se encontró DisplayBossTitle.OnEnter: la barra del jefe usará el nombre del diario");
        }

        var registers = 0;
        foreach (var method in AccessTools.GetDeclaredMethods(typeof(EventRegister))) {
            var parameters = method.GetParameters();
            if (method.IsStatic && method.Name == nameof(EventRegister.SendEvent) && parameters.Length >= 1 &&
                parameters[0].ParameterType == typeof(string)) {
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(EnemySync), nameof(RegisterEventPrefix)));
                registers++;
            }
        }

        if (registers == 0) {
            Log.Error("No se encontró EventRegister.SendEvent: los registros de los jefes no llegarán a los otros PC");
        }

        PatchDelayedActivation(harmony);
        foreach (var name in MirroredActions) {
            var type = AccessTools.TypeByName("HutongGames.PlayMaker.Actions." + name);
            var enter = type != null ? AccessTools.DeclaredMethod(type, "OnEnter") : null;
            if (enter == null) {
                Log.Warn($"No se encontró la acción {name}: no se repetirá en los otros PC");
                continue;
            }

            harmony.Patch(enter, prefix: new HarmonyMethod(typeof(EnemySync), nameof(MirroredActionPrefix)),
                finalizer: new HarmonyMethod(typeof(EnemySync), nameof(MirroredActionFinalizer)));
            // Lo que hace al salir del estado (el rugido se apaga ahí), si la acción hace algo
            var exit = AccessTools.DeclaredMethod(type, "OnExit");
            if (exit != null) {
                harmony.Patch(exit, prefix: new HarmonyMethod(typeof(EnemySync), nameof(MirroredExitPrefix)),
                    finalizer: new HarmonyMethod(typeof(EnemySync), nameof(MirroredActionFinalizer)));
            }
        }
    }

    private static void PatchDelayedActivation(Harmony harmony) {
        var activate = AccessTools.DeclaredMethod(typeof(HutongGames.PlayMaker.Actions.ActivateGameObjectDelay), "DoActivateGameObject");
        if (activate != null) {
            harmony.Patch(activate, postfix: new HarmonyMethod(typeof(EnemySync), nameof(DelayedActivationPostfix)));
        } else {
            Log.Warn("No se encontró ActivateGameObjectDelay.DoActivateGameObject: lo que se enciende con retraso no se repetirá en los otros PC");
        }
    }

    private static void MirroredExitPrefix(FsmStateAction __instance, out bool __state) =>
        MirrorAction(__instance, EnemyFrame.RoomEventKind.ActionExit, out __state);

    private static void MirroredActionPrefix(FsmStateAction __instance, out bool __state) =>
        MirrorAction(__instance, EnemyFrame.RoomEventKind.Action, out __state);

    private static void MirrorAction(FsmStateAction __instance, EnemyFrame.RoomEventKind kind, out bool __state) {
        __state = false;
        var sync = _current;
        var enemy = _context;
        // Solo quien lo mueve: un PC que hace su propio final (FinalSequence, SharedFinal) no lo repite otra vez
        if (sync == null || _applyingRoomEvent || enemy == null || enemy.Puppet || enemy.Dead ||
            sync._session == null || enemy.Controller != sync._session.LocalId ||
            (enemy.CalmStates == null && !sync._bossRoom)) {
            return;
        }

        if (Array.IndexOf(SceneActions, __instance.GetType().Name) >= 0 && !sync.ChangesRoom(__instance, enemy, kind) ||
            PlacesAtHero(__instance) || PlacesFromVariables(__instance)) {
            return;
        }

        __state = true;
        _inMirroredAction++;
        try {
            var state = __instance.State;
            var fsm = __instance.Fsm;
            var index = state?.Actions != null ? Array.IndexOf(state.Actions, __instance) : -1;
            if (fsm == null || index < 0 || index >= EnemyFrame.MaxStateActions) {
                return;
            }

            if (kind == EnemyFrame.RoomEventKind.Action && !_sendingActivation &&
                __instance is HutongGames.PlayMaker.Actions.ActivateGameObjectDelay { delay: { Value: > 0f } }) {
                // Con retraso se avisa cuando de verdad se enciende (DelayedActivationPostfix), con dónde quedó
                return;
            }

            sync._writeRoomEvent.ActionIndex = (byte) index;
            sync._writeRoomEvent.Text = kind != EnemyFrame.RoomEventKind.Action ? string.Empty
                : _sendingActivation ? ActivationText(__instance)
                : TitleOf(__instance);
            if (sync._writeRoomEvent.Text.Length > 0 && IsTitleKey(sync._writeRoomEvent.Text)) {
                BossTitleKey = sync._writeRoomEvent.Text;
            }

            sync.SendRoomEvent(kind, enemy.Id, state.Name, fsm.Name);
            sync._writeRoomEvent.Text = string.Empty;
            sync.RememberAudio(__instance, kind, enemy.Id, state.Name, fsm.Name, (byte) index);
        } catch (Exception e) {
            Log.Warn($"Repetir la acción {__instance.GetType().Name}: {e.Message}");
        }
    }

    private static Exception MirroredActionFinalizer(FsmStateAction __instance, Exception __exception, bool __state) {
        if (__state && --_inMirroredAction < 0) {
            _inMirroredAction = 0;
        }

        return __exception;
    }

    /// <summary>
    /// Un <c>ActivateGameObjectDelay</c> con retraso se avisa cuando enciende el objeto, no al entrar en el estado: el
    /// destello del barrido del Cuarto Coro se pone junto al cuerpo, el cuerpo se da la vuelta en el mismo estado y a los
    /// 0,2 s el destello se enciende y se suelta del cuerpo (<c>DeactivateAfterDelay.deparent</c>), quedándose donde
    /// estaba. En el otro PC se encendía al momento, con el cuerpo aún sin girar, y salía al otro lado (93,4 en uno, 70,6
    /// en el otro). Si el objeto queda suelto en la sala, el aviso lleva dónde quedó.
    /// </summary>
    private static void DelayedActivationPostfix(HutongGames.PlayMaker.Actions.ActivateGameObjectDelay __instance) {
        if (__instance?.delay == null || __instance.delay.Value <= 0f || _sendingActivation) {
            // Sin retraso se enciende dentro de OnEnter, que ya se avisó
            return;
        }

        _sendingActivation = true;
        try {
            MirrorAction(__instance, EnemyFrame.RoomEventKind.Action, out var mirrored);
            MirroredActionFinalizer(__instance, null, mirrored);
        } finally {
            _sendingActivation = false;
        }
    }

    private static bool _sendingActivation;

    /// <summary>Marca del texto del aviso de un encendido con retraso («A:», y «A:x;y;z» si el objeto quedó suelto).</summary>
    private const string ActivationMark = "A:";

    private static string ActivationText(FsmStateAction action) {
        var target = action.Fsm != null ? TargetOf(action.Fsm, action) : null;
        if (target == null || target.transform.parent != null) {
            // Si sigue colgado de algo, va con su padre (que ya se coloca en cada PC)
            return ActivationMark;
        }

        var at = target.transform.position;
        return string.Format(CultureInfo.InvariantCulture, "{0}{1:F3};{2:F3};{3:F3}", ActivationMark, at.x, at.y, at.z);
    }

    /// <summary>En el otro PC: deja el objeto encendido donde quedó en el dueño (si el aviso lo trae).</summary>
    private static void ApplyActivationPlace(GameObject target, string text) {
        if (target == null || text == null || !text.StartsWith(ActivationMark, StringComparison.Ordinal) ||
            text.Length == ActivationMark.Length) {
            return;
        }

        var parts = text.Substring(ActivationMark.Length).Split(';');
        if (parts.Length != 3 ||
            !float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
            !float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) ||
            !float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var z) ||
            !IsSane(x) || !IsSane(y) || !IsSane(z)) {
            return;
        }

        if (target.transform.parent == null) {
            target.transform.position = new Vector3(x, y, z);
        }
    }

    /// <summary>La clave del título que va a mostrar una acción <c>DisplayBossTitle</c> (vacío en las demás).</summary>
    private static string TitleOf(FsmStateAction action) =>
        BossTitleField(action)?.GetValue(action) is FsmString title && title.Value != null
            ? title.Value
            : string.Empty;

    private static readonly Dictionary<Type, System.Reflection.FieldInfo> BossTitleFields = new();

    /// <summary>
    /// La clave del último título de jefe que mostró el juego en esta sala (la de <c>DisplayBossTitle</c>, en el PC dueño o
    /// repetida en la marioneta). La barra del jefe la convierte en el mismo nombre que el juego pone al empezar la pelea.
    /// Se borra al cambiar de sala.
    /// </summary>
    internal static string BossTitleKey;

    /// <summary>Si el objeto cuelga de una FSM que dirige la pelea de jefe de la sala (la región de charla de la Viuda).</summary>
    internal static bool InBossScene(Transform node) {
        var sync = _current;
        if (sync == null || sync._bossControls.Count == 0) {
            return false;
        }

        for (var t = node; t != null; t = t.parent) {
            foreach (var fsm in t.GetComponents<PlayMakerFSM>()) {
                if (fsm != null && fsm.Fsm != null && sync._bossControls.Contains(fsm.Fsm)) {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// La clave del título de jefe de alguna acción <c>DisplayBossTitle</c> de las FSM de la sala, aunque no se haya
    /// ejecutado: en la revancha de Lace perdida la intro corta no muestra el título, pero la acción está en su FSM.
    /// </summary>
    internal static string FindRoomBossTitle() {
        foreach (var fsm in RoomIndex.All<PlayMakerFSM>()) {
            var key = BossTitleOf(fsm);
            if (key != null) {
                return key;
            }
        }

        return null;
    }

    /// <summary>La clave de título de jefe de alguna acción <c>DisplayBossTitle</c> de esa FSM; null si no tiene.</summary>
    internal static string BossTitleOf(PlayMakerFSM fsm) {
        if (fsm == null || !fsm.gameObject.scene.IsValid() || fsm.FsmStates == null) {
            return null;
        }

        // En una FSM que aún no arrancó, pedir las acciones de un estado las lee todas en ese momento (~20 ms en las salas
        // con jefes NPC dormidos): primero se mira por sus nombres, que ya están, si ese estado tiene alguna con título
        var initialized = fsm.Fsm != null && fsm.Fsm.Initialized;
        foreach (var state in fsm.FsmStates) {
            if (state == null || !initialized && !HasTitleAction(state)) {
                continue;
            }

            if (state.Actions == null) {
                continue;
            }

            foreach (var action in state.Actions) {
                var key = action != null ? TitleOf(action) : string.Empty;
                if (!string.IsNullOrEmpty(key)) {
                    return key;
                }
            }
        }

        return null;
    }

    private static void DisplayBossTitlePostfix(FsmStateAction __instance) {
        try {
            var key = TitleOf(__instance);
            if (!string.IsNullOrEmpty(key) && key != BossTitleKey) {
                BossTitleKey = key;
                Log.Info($"Título de jefe en la sala: {key}");
            }
        } catch (Exception e) {
            Log.Warn($"Título del jefe: {e.Message}");
        }
    }

    /// <summary>
    /// El campo <c>bossTitle</c> de la acción, si lo tiene. Con reflexión directa y en caché: <c>AccessTools.Field</c>
    /// escribe un aviso por cada tipo de acción que no lo tiene, y eso llenaba el registro en cada pelea.
    /// </summary>
    /// <summary>Nombres (completo y corto) de los tipos de acción con campo <c>bossTitle</c>; ver <see cref="PrepareTitleActions"/>.</summary>
    private static HashSet<string> _titleActionNames;

    /// <summary>
    /// Busca una vez los tipos de acción que llevan título de jefe (recorre los tipos del juego: mejor durante una carga,
    /// ver <c>BossBar.Warm</c>).
    /// </summary>
    internal static void PrepareTitleActions() {
        if (_titleActionNames != null) {
            return;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies()) {
            var name = assembly.GetName().Name;
            if (name is not ("Assembly-CSharp" or "PlayMaker" or "Assembly-CSharp-firstpass")) {
                continue;
            }

            foreach (var type in HarmonyLib.AccessTools.GetTypesFromAssembly(assembly)) {
                if (type == null || !typeof(FsmStateAction).IsAssignableFrom(type) || type.GetField("bossTitle",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public |
                        System.Reflection.BindingFlags.NonPublic) == null) {
                    continue;
                }

                names.Add(type.FullName ?? type.Name);
                names.Add(type.Name);
            }
        }

        _titleActionNames = names;
    }

    private static bool HasTitleAction(FsmState state) {
        PrepareTitleActions();
        var names = state.ActionData?.ActionNames;
        if (names == null) {
            return false;
        }

        foreach (var name in names) {
            if (name != null && _titleActionNames.Contains(name)) {
                return true;
            }
        }

        return false;
    }

    private static System.Reflection.FieldInfo BossTitleField(FsmStateAction action) {
        var type = action.GetType();
        if (!BossTitleFields.TryGetValue(type, out var field)) {
            field = type.GetField("bossTitle",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            BossTitleFields[type] = field;
        }

        return field;
    }

    /// <summary>Una clave de texto del juego (letras, cifras, «_», «-», «.» y espacios), para no mostrar cualquier cosa.</summary>
    private static bool IsTitleKey(string text) {
        if (text.Length > 64) {
            return false;
        }

        foreach (var c in text) {
            if (!char.IsLetterOrDigit(c) && c != '_' && c != '-' && c != '.' && c != ' ') {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Si la acción cambia un objeto de la sala que no es de ningún enemigo ni de Hornet. Al salir del estado, solo si
    /// lo deshace (<c>resetOnExit</c>).
    /// </summary>
    private bool ChangesRoom(FsmStateAction action, Enemy enemy, EnemyFrame.RoomEventKind kind) {
        try {
            var type = action.GetType();
            if (kind == EnemyFrame.RoomEventKind.ActionExit &&
                !(AccessTools.Field(type, "resetOnExit")?.GetValue(action) is bool reset && reset)) {
                return false;
            }

            if (!TargetFields.TryGetValue(type, out var field)) {
                field = AccessTools.Field(type, "gameObject");
                TargetFields[type] = field;
            }

            var target = field?.GetValue(action) switch {
                FsmOwnerDefault owner when action.Fsm != null => action.Fsm.GetOwnerDefaultTarget(owner),
                // ActivateAllChildren lo lleva en una variable de objeto
                FsmGameObject variable => variable.Value,
                _ => null
            };
            // Sus objetos sueltos (la aguja del Fantasma) se encienden con su estado, junto con dónde están: repetir la
            // acción los encendía un instante en su sitio viejo
            if (target != null && enemy.Props != null && Array.IndexOf(enemy.Props, target.transform) >= 0) {
                return false;
            }

            if (target != null && enemy.Rig != null && target.transform == enemy.Rig &&
                Array.IndexOf(RigPlacingActions, type.Name) >= 0) {
                return false;
            }

            if (target == null || !InRoom(target.scene) || enemy.Root == null ||
                target.transform.IsChildOf(enemy.Root.transform) || HeroOwnership.IsOwned(target.transform)) {
                return false;
            }

            var health = target.GetComponentInParent<HealthManager>(true);
            return health == null || !_byHealth.ContainsKey(health);
        } catch (Exception e) {
            Log.Warn($"Mirar el destino de {action.GetType().Name}: {e.Message}");
            return false;
        }
    }

    /// <summary>Las FSM de la sala que no son de un enemigo, y cuáles dirigen una pelea de jefe.</summary>
    /// <summary>Las FSM de la sala se miran a trozos (en un cuadro eran 7–8 ms en salas con muchas): ver <see cref="VisitRoomFsm"/>.</summary>
    private RoomSweep<PlayMakerFSM> _roomFsmSweep;

    /// <summary>Las ya miradas en este recorrido: si el índice publica otro a mitad se vuelve a empezar, y repetir una la tomaría por otra con la misma ruta.</summary>
    private readonly HashSet<PlayMakerFSM> _roomFsmVisited = new();

    private int _trapWires;

    /// <summary>Empieza a mirar las FSM de la sala (sigue con <see cref="StepRoomFsms"/>).</summary>
    private void BeginRoomFsms() {
        _roomEventRate.Clear();
        _roomFsms.Clear();
        ClearRoomTargets();
        _roomPlacements.Clear();
        _pendingPlacements.Clear();
        _roomFsmIds.Clear();
        _bossControls.Clear();
        _mirroredFsms.Clear();
        _bellBeasts.Clear();
        _sceneItemFsms.Clear();
        LiveItemEvents.Clear();
        _ledScenes.Clear();
        _followedByFsm.Clear();
        _leadsToEnemy.Clear();
        _lastEntered.Clear();
        _bossRoom = false;
        BossTitleKey = null;
        _trapWires = 0;
        _roomFsmVisited.Clear();
        _roomFsmSweep ??= new RoomSweep<PlayMakerFSM>(VisitRoomFsm);
        _roomFsmSweep.Begin();
    }

    /// <summary>Un trozo; true cuando ya se miraron todas.</summary>
    private bool StepRoomFsms() {
        if (!_roomFsmSweep.Step()) {
            return false;
        }

        _roomFsmVisited.Clear();

        if (_trapWires > 0) {
            Log.Info($"{_trapWires} cables trampa o lianas de seda en {_scene}: lo que les pasa en un PC pasa en todos los de la sala");
        }

        if (_bossControls.Count > 0 || _bossRoom) {
            Log.Info($"Pelea de jefe en {_scene}: {_bossControls.Count} FSM de control de la sala");
        }

        return true;
    }

    private void VisitRoomFsm(PlayMakerFSM fsm) {
        if (!_roomFsmVisited.Add(fsm)) {
            return;
        }

        if (fsm == null || !InRoom(fsm.gameObject.scene) || fsm.Fsm == null) {
            return;
        }

        var bossControl = IsBossControl(fsm);
        // Una escena de cada uno que le quita el mando a Hornet o la mueve (el grito de Shakra al conocerla, «Ring Shout»,
        // y el santuario de la Tejedora rugen como un jefe) no es una pelea: repetir sus eventos dejaba al compañero sin
        // mando, a la espera de una charla que solo tiene quien habla, o lo llevaba delante del santuario. Las de esa
        // lista que no tocan a Hornet (el banco que aparece en los santuarios de campana, peleas sin título) siguen
        if (bossControl && Features.SharedScenes.SkippedByName(fsm) &&
            (Features.SharedScenes.AnyStateTakesControl(fsm.Fsm) || Features.SharedScenes.ActsOnHero(fsm.Fsm))) {
            Log.Info($"{fsm.name}/{fsm.FsmName}: escena de cada uno, no se repite como pelea de jefe");
            bossControl = false;
        }

        _bossRoom |= bossControl;
        if (EnemyOfFsm(fsm.Fsm) != null) {
            return;
        }

        var id = EnemyFrame.Hash("fsm:" + PathOf(fsm.transform) + "|" + fsm.FsmName);
        if (_roomFsms.ContainsKey(id)) {
            // Dos con la misma ruta y nombre: no se sabe cuál es cuál en el otro PC
            if (_roomFsms[id] != null) {
                _sceneItemFsms.Remove(_roomFsms[id].Fsm);
            }

            _roomFsms[id] = null;
            if (GuideNameOf(fsm.gameObject.name) != null) {
                Log.Warn($"{PathOf(fsm.transform)}/{fsm.FsmName}: hay dos con la misma ruta; no se sigue en los otros PC");
            }

            return;
        }

        _roomFsms[id] = fsm;
        _roomFsmIds[fsm.Fsm] = id;
        NoteBellBeast(fsm);
        if (bossControl) {
            _bossControls.Add(fsm.Fsm);
        }

        if (IsSceneItemFsm(fsm)) {
            _sceneItemFsms.Add(fsm.Fsm);
            Log.Info($"{fsm.name}/{fsm.FsmName}: objeto guardado de la sala, sus eventos pasan en todos los PC");
        }

        foreach (var mirrored in MirroredRoomEvents) {
            if (mirrored.Scene == _scene && mirrored.Object == fsm.name && mirrored.Fsm == fsm.FsmName) {
                _mirroredFsms[fsm.Fsm] = mirrored.Events;
                Log.Info($"{fsm.name}/{fsm.FsmName}: {string.Join(", ", mirrored.Events)} pasan en todos los PC de la sala");
            }
        }

        foreach (var mirrored in MirroredByName) {
            if (fsm.FsmName == mirrored.Fsm && fsm.name.StartsWith(mirrored.Prefix, StringComparison.Ordinal)) {
                _mirroredFsms[fsm.Fsm] = mirrored.Events;
                _trapWires++;
            }
        }
    }

    /// <summary>Si una FSM muestra un título de jefe, ruge como un jefe o le manda empezar la pelea.</summary>
    private static bool IsBossControl(PlayMakerFSM fsm) {
        try {
            foreach (var state in fsm.FsmStates) {
                foreach (var action in state.Actions) {
                    if (action == null) {
                        continue;
                    }

                    var type = action.GetType();
                    if (BossControlActions.Contains(type.Name)) {
                        return true;
                    }

                    if (type.Name.StartsWith("SendEventByName", StringComparison.Ordinal) &&
                        ActionField(type, "sendEvent")?.GetValue(action) is FsmString sent &&
                        sent.Value != null && BossControlEvents.Contains(sent.Value)) {
                        return true;
                    }
                }
            }
        } catch (Exception e) {
            Log.Warn($"Revisar la FSM {fsm.FsmName} de {fsm.name}: {e.Message}");
        }

        return false;
    }

    /// <summary>
    /// Eventos que no se repiten: los internos de cada FSM y los del héroe de cada PC. También el choque de agujas y sus
    /// avisos (el final del Fantasma manda «PARRY REMINDER» y «DID PARRY»): son de la Hornet que choca, y en los demás
    /// PC dejaban la ayuda del botón en pantalla para siempre.
    /// </summary>
    private static bool IsLocalOnly(string name) =>
        name.Length == 0 || name == "FINISHED" || name.Contains("HERO") || name.Contains("HORNET") ||
        name.Contains("PARRY") || name.Contains("REMINDER");

    /// <summary>
    /// El campo de una acción por su nombre, buscado también en sus bases, o null. Sin el aviso de HarmonyX cuando no lo
    /// tiene: <c>SendEventByNameUpwards</c> no tiene <c>sendEvent</c> y llenaba el registro de BepInEx en cada sala.
    /// </summary>
    private static System.Reflection.FieldInfo ActionField(Type type, string name) {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
                                                     System.Reflection.BindingFlags.Public |
                                                     System.Reflection.BindingFlags.NonPublic |
                                                     System.Reflection.BindingFlags.DeclaredOnly;
        for (var current = type; current != null && current != typeof(object); current = current.BaseType) {
            var field = current.GetField(name, flags);
            if (field != null) {
                return field;
            }
        }

        return null;
    }

    /// <summary>El arranque del rugido de <c>StartRoarEmitterV2</c> (privado; con retraso lo llama su OnUpdate).</summary>
    private static readonly System.Reflection.MethodInfo RoarV2Start =
        AccessTools.Method(typeof(HutongGames.PlayMaker.Actions.StartRoarEmitterV2), "StartRoar");

    /// <summary>Por tipo de acción: su campo con el objeto que chocó y el del evento que manda (o null si no tiene).</summary>
    private static readonly Dictionary<Type, (System.Reflection.FieldInfo Store, System.Reflection.FieldInfo Event)?> CatchFields =
        new();

    /// <summary>
    /// Si el evento lo manda un choque o una zona que guarda lo que chocó (<c>storeCollider</c>), como el agua que salpica
    /// cuando algo le cae: cada PC lo nota con su propia física, y en otro el estado leería un objeto que allí no chocó
    /// (o ninguno, y la FSM falla).
    /// </summary>
    private static bool FromCaughtObject(Fsm fsm, string name) {
        var actions = fsm.ActiveState?.Actions;
        if (actions == null) {
            return false;
        }

        foreach (var action in actions) {
            if (action == null || !action.Enabled) {
                continue;
            }

            var type = action.GetType();
            if (!CatchFields.TryGetValue(type, out var fields)) {
                var store = ActionField(type, "storeCollider");
                var sent = ActionField(type, "sendEvent");
                fields = store != null && store.FieldType == typeof(FsmGameObject) && sent != null &&
                         sent.FieldType == typeof(FsmEvent)
                    ? (store, sent)
                    : null;
                CatchFields[type] = fields;
            }

            if (fields is { } found && found.Event.GetValue(action) is FsmEvent sentEvent && sentEvent.Name == name &&
                found.Store.GetValue(action) is FsmGameObject { UsesVariable: true }) {
                return true;
            }
        }

        return false;
    }

    /// <summary>Si el evento saca a la FSM de su estado (una transición del estado actual o global).</summary>
    private static bool Moves(Fsm fsm, string name) {
        var state = fsm.ActiveState;
        if (state?.Transitions != null) {
            foreach (var transition in state.Transitions) {
                if (transition.EventName == name) {
                    return true;
                }
            }
        }

        if (fsm.GlobalTransitions != null) {
            foreach (var transition in fsm.GlobalTransitions) {
                if (transition.EventName == name) {
                    return true;
                }
            }
        }

        return false;
    }

    private static void FsmEventPrefix(Fsm __instance, object[] __args) {
        var sync = _current;
        if (sync == null || __instance == null || __args.Length == 0 || __args[0] is not FsmEvent fsmEvent ||
            sync._roomFsmIds.Count == 0) {
            return;
        }

        try {
            if (!sync._roomFsmIds.TryGetValue(__instance, out var id)) {
                // La FSM de un enemigo de este PC: se apunta lo que le llega (ToOwner no lo repite)
                if (sync.EnemyOfFsm(__instance) is { Puppet: false } && fsmEvent.Name != null) {
                    sync.NoteOwnEvent(__instance, fsmEvent.Name);
                }

                return;
            }

            // Un arranque que «Escenas juntos» retiene hasta que lleguen todos no ha pasado: avisarlo lo empezaría en los
            // demás PC (el TRY EXIT de la Reina Flor empezaba la pelea en el de quien aún no había llegado)
            if (_applyingRoomEvent || Features.SharedScenes.IsHolding(__instance)) {
                return;
            }

            // Lo manda un enemigo de este PC (su FSM corre aquí), o es el control de una pelea de jefe
            // (solo jefes o salas de jefe: los enemigos normales no mandan nada a la sala que haga falta repetir)
            // (ya muerto no: su cadáver corre en cada PC y hace lo suyo en cada uno)
            var fromMyEnemy = _context != null && !_context.Puppet && !_context.Dead &&
                              (_context.CalmStates != null || sync._bossRoom);
            if (fromMyEnemy && sync._followTargets.Count > 0) {
                sync.RestoreFollow(__instance);
            }

            var name = fsmEvent.Name ?? string.Empty;
            var mirrored = sync._mirroredFsms.TryGetValue(__instance, out var mirroredEvents) &&
                           Array.IndexOf(mirroredEvents, name) >= 0;
            // Un objeto guardado de la sala que se anima tras un golpe o un aviso: salvo en su arranque («Init», «Pause»,
            // donde lee su valor guardado), el evento que lo mueve pasa en todos los PC
            var sceneItem = !fromMyEnemy && sync._sceneItemFsms.Contains(__instance) &&
                            __instance.ActiveStateName is not ("Init" or "Pause");
            if (!fromMyEnemy && !sync._bossControls.Contains(__instance) && !mirrored && !sceneItem) {
                return;
            }

            if (IsLocalOnly(name) || !Moves(__instance, name) || FromCaughtObject(__instance, name)) {
                return;
            }

            // Un director lo lleva su propio aviso de estados: solo se avisa el disparador antes de que arranque
            var director = sync.DirectorOf(__instance);
            if (director != null && (sync.Leads(director) || director.Following)) {
                return;
            }

            if (sync.Flooding(id, name)) {
                return;
            }

            sync.SendRoomEvent(EnemyFrame.RoomEventKind.Fsm, id, __instance.ActiveStateName ?? string.Empty, name);
            if (sceneItem) {
                NoteLiveItemEvent(__instance);
            }

            if (!mirrored && !sceneItem) {
                sync.MarkFightMoved(__instance);
            }
        } catch (Exception e) {
            Log.Warn($"Evento de sala {__instance.Name}: {e.Message}");
        }
    }

    private static void RegisterEventPrefix(object[] __args) {
        var sync = _current;
        // Solo los que manda la FSM de un enemigo que mueve este PC
        if (sync == null || _applyingRoomEvent || _inMirroredAction > 0 || _context == null || _context.Puppet || __args.Length == 0 ||
            __args[0] is not string name || IsLocalOnly(name) || _context.Dead ||
            sync._session == null || _context.Controller != sync._session.LocalId ||
            (_context.CalmStates == null && !sync._bossRoom)) {
            return;
        }

        try {
            sync.SendRoomEvent(EnemyFrame.RoomEventKind.Register, 0, string.Empty, name);
        } catch (Exception e) {
            Log.Warn($"Registro {name}: {e.Message}");
        }
    }

    /// <summary>Avisos de un mismo evento de la misma FSM en el último segundo.</summary>
    private readonly Dictionary<string, KeyValuePair<float, int>> _roomEventRate = new();

    /// <summary>Más que esto por segundo es un bucle (una FSM que reintenta o dos PC que se rebotan el evento).</summary>
    private const int MaxSameRoomEventPerSecond = 6;

    /// <summary>
    /// Si un evento de una FSM de la sala se repite tanto que no puede ser de la pelea: el Padre de la Llama, que corría
    /// en los dos PC, se rebotaba «RETRY» al buscar dónde invocar y llenaba el registro y la red.
    /// </summary>
    private bool Flooding(uint id, string name) {
        var key = id.ToString("x8") + "|" + name;
        var now = Time.unscaledTime;
        if (!_roomEventRate.TryGetValue(key, out var rate) || now - rate.Key > 1f) {
            _roomEventRate[key] = new KeyValuePair<float, int>(now, 1);
            return false;
        }

        var count = rate.Value + 1;
        _roomEventRate[key] = new KeyValuePair<float, int>(rate.Key, count);
        if (count == MaxSameRoomEventPerSecond + 1) {
            Log.Warn($"Evento de sala {name} (FSM {id:x8}): más de {MaxSameRoomEventPerSecond} por segundo, no se avisa hasta que pare");
        }

        return count > MaxSameRoomEventPerSecond;
    }

    private void SendRoomEvent(EnemyFrame.RoomEventKind kind, uint fsmId, string fromState, string name) {
        _roomEventsSent++;
        var what = kind switch {
            EnemyFrame.RoomEventKind.Register => "registro",
            EnemyFrame.RoomEventKind.Action => $"acción {_writeRoomEvent.ActionIndex} de {fromState}",
            EnemyFrame.RoomEventKind.ActionExit => $"salida de la acción {_writeRoomEvent.ActionIndex} de {fromState}",
            EnemyFrame.RoomEventKind.ToOwner => $"al dueño de la marioneta, FSM {fromState}",
            EnemyFrame.RoomEventKind.FinalSequence => $"final propio del jefe desde {fromState}",
            EnemyFrame.RoomEventKind.SharedFinal => $"final compartido en {fromState}, fase {_writeRoomEvent.ActionIndex}",
            EnemyFrame.RoomEventKind.Director => $"el director pasa a {fromState}",
            EnemyFrame.RoomEventKind.DirectorValue => $"valor al azar del director en {fromState}",
            EnemyFrame.RoomEventKind.Claim => $"reclamo del enemigo {fsmId:x8} desde {fromState}",
            EnemyFrame.RoomEventKind.SceneState => $"escena que lleva este PC, estado {fromState}",
            EnemyFrame.RoomEventKind.Flag => $"marca {fromState} del enemigo {fsmId:x8}",
            EnemyFrame.RoomEventKind.Absent => $"el enemigo {fsmId:x8} está aquí y en la sala de {fromState}, que lo mueve, no",
            EnemyFrame.RoomEventKind.Removed => $"el enemigo {fsmId:x8} se borró solo en el PC de {fromState}",
            EnemyFrame.RoomEventKind.Released => $"el enemigo {fsmId:x8} suelta {fromState}",
            _ => $"FSM {fsmId:x8} en {fromState}"
        };
        Log.Info($"Evento de sala {name} ({what}): se avisa a la sala");
        if (_session == null || !_session.CanSend) {
            return;
        }

        _writeRoomEvent.SceneHash = _sceneHash;
        _writeRoomEvent.Kind = kind;
        _writeRoomEvent.FsmId = fsmId;
        _writeRoomEvent.FromState = fromState;
        _writeRoomEvent.Event = name;
        _writeRoomEvent.Write(_session.Begin(RoomEventMessage));
        _session.End();
    }

    /// <summary>Hace con la marioneta la acción que hizo el jefe en el PC que lo mueve (título, rugido, música).</summary>
    /// <summary>Lo que <c>ActivateGameObjectDelay</c> apunta al encender (lo lee su OnExit con «resetOnExit»).</summary>
    private static readonly System.Reflection.FieldInfo DelayActivated =
        AccessTools.Field(typeof(HutongGames.PlayMaker.Actions.ActivateGameObjectDelay), "activatedGameObject");

    private static readonly System.Reflection.FieldInfo DelayInitialActive =
        AccessTools.Field(typeof(HutongGames.PlayMaker.Actions.ActivateGameObjectDelay), "initialActiveState");

    private void ApplyAction(SessionPlayer from, EnemyFrame.RoomEvent received) {
        if (!_enemies.TryGetValue(received.FsmId, out var enemy) || !enemy.Puppet || enemy.Dead || enemy.Root == null) {
            return;
        }

        foreach (var fsm in FsmsOf(enemy)) {
            if (fsm.Fsm == null || fsm.FsmName != received.Event) {
                continue;
            }

            // El dueño la está corriendo, así que allí su objeto está encendido. Aquí el cuerpo del Cuarto Coro seguía
            // apagado al empezar la pelea (se enciende medio segundo después, al ver al jefe en pantalla del dueño): su
            // título y su rugido fallaban y no salían en este PC
            if (!fsm.gameObject.activeInHierarchy) {
                for (var node = fsm.transform; node != null; node = node.parent) {
                    if (!node.gameObject.activeSelf) {
                        node.gameObject.SetActive(true);
                        Log.Info($"{enemy.Root.name}: se enciende {node.name} para repetir {received.FromState} del PC de {from.Id}");
                    }
                }
            }

            var state = fsm.Fsm.GetState(received.FromState);
            var actions = state?.Actions;
            if (actions == null || received.ActionIndex >= actions.Length || actions[received.ActionIndex] == null) {
                return;
            }

            var action = actions[received.ActionIndex];
            if (Array.IndexOf(MirroredActions, action.GetType().Name) < 0) {
                Log.Warn($"La acción {received.ActionIndex} de {received.FromState} en {enemy.Root.name} no es de las que se repiten");
                return;
            }

            var exit = received.Kind == EnemyFrame.RoomEventKind.ActionExit;
            if (!exit && received.Text.Length > 0 && IsTitleKey(received.Text) &&
                BossTitleField(action)?.GetValue(action) is FsmString title) {
                // La FSM apagada de la marioneta no rellenó la variable del título: se usa la del dueño
                title.Value = received.Text;
                BossTitleKey = received.Text;
            }

            if (!exit && PlacesAtHero(action)) {
                return;
            }

            if (!exit && action is HutongGames.PlayMaker.Actions.ActivateGameObjectDelay delayed) {
                // Con retraso, el dueño avisa al encenderlo (DelayedActivationPostfix): se hace ya, y donde quedó allí
                var target = fsm.Fsm.GetOwnerDefaultTarget(delayed.gameObject);
                if (target != null) {
                    // Como su DoActivateGameObject: apunta el objeto y cómo estaba, para que su OnExit lo devuelva. Sin
                    // esto el destello del barrido del Cuarto Coro se quedaba encendido y el siguiente ya no salía
                    DelayInitialActive?.SetValue(delayed, target.activeSelf);
                    DelayActivated?.SetValue(delayed, target);
                    target.SetActive(delayed.activate.Value);
                    ApplyActivationPlace(target, received.Text);
                }
            } else if (exit) {
                action.OnExit();
            } else {
                action.OnEnter();
                if (action is HutongGames.PlayMaker.Actions.StartRoarEmitterV2 roar && roar.delay.Value >= 0.001f) {
                    // Con retraso arranca en OnUpdate, que la FSM apagada de la marioneta no corre: se arranca ya
                    RoarV2Start?.Invoke(roar, null);
                }
            }

            RememberAudio(action, received.Kind, enemy.Id, received.FromState, received.Event, received.ActionIndex);
            _roomEventsApplied++;
            var placed = Array.IndexOf(RigPlacingActions, action.GetType().Name) >= 0 || action is HutongGames.PlayMaker.Actions.SetMeshRenderer
                ? $" sobre {PlacedName(fsm.Fsm, action)}"
                : string.Empty;
            Log.Info($"{action.GetType().Name}{placed}{(exit ? " (salida)" : string.Empty)} de {enemy.Root.name} ({received.FromState}), del PC de {from.Id}: se hace aquí también");
            return;
        }
    }

    /// <summary>
    /// Una charla en otro PC empezó la pelea (la NPC le manda al control de la sala el evento, como el SPOKEN de la
    /// Hilandera al acabar su diálogo). Aquí la FSM de esa NPC seguía esperando, con su letrero de «Hablar» encendido en
    /// plena pelea: hablarle otra vez abría la charla con la jefa ya atacando. Se lleva al estado que manda ese evento (lo
    /// demás que hace ese estado, como apagar el desafío, pasa igual que en el PC de quien habló; el evento no se vuelve a
    /// avisar porque se está repitiendo) y se apaga su letrero.
    /// </summary>
    private readonly List<PlayMakerFSM> _npcTriggerFound = new();

    private void FollowNpcTrigger(string name) {
        if (string.IsNullOrEmpty(name) || name == "FINISHED") {
            return;
        }

        foreach (var npc in RoomIndex.Active(_npcTriggerFound)) {
            if (npc == null || npc.Fsm == null || _bossControls.Contains(npc.Fsm) ||
                npc.GetComponentInParent<HealthManager>(true) != null) {
                continue;
            }

            var interactable = npc.GetComponent<InteractableBase>();
            var sender = interactable != null ? StateSending(npc, name) : null;
            if (sender == null) {
                continue;
            }

            try {
                var was = npc.ActiveStateName;
                if (was != sender) {
                    npc.Fsm.SetState(sender);
                }

                interactable.Deactivate(false);
                Log.Info($"Charla {npc.name}/{npc.FsmName}: la pelea empezó por la charla de otro PC; pasa de {was} a {sender} y se apaga su letrero");
            } catch (Exception e) {
                Log.Warn($"Charla {npc.name}/{npc.FsmName}: no se pudo seguir la charla de otro PC ({e.GetType().Name}: {e.Message})");
            }
        }
    }

    /// <summary>El estado de la FSM que manda ese evento a otra (<c>SendEventByName</c>), o null.</summary>
    private static string StateSending(PlayMakerFSM fsm, string name) {
        foreach (var state in fsm.FsmStates) {
            foreach (var action in state.Actions) {
                var type = action?.GetType();
                if (type != null && type.Name.StartsWith("SendEventByName", StringComparison.Ordinal) &&
                    ActionField(type, "sendEvent")?.GetValue(action) is FsmString sent && sent.Value == name) {
                    return state.Name;
                }
            }
        }

        return null;
    }

    private void OnRoomEvent(SessionPlayer from, PacketReader reader) {
        if (from == null || !_readRoomEvent.Read(reader)) {
            return;
        }

        if (!InMyScene(from, _readRoomEvent.SceneHash) || IsLocalOnly(_readRoomEvent.Event)) {
            // El inicio de un final compartido que llega con la sala aún sin buscar se guarda para cuando esté
            KeepEarlySharedStart(from, _readRoomEvent);
            return;
        }

        var name = _readRoomEvent.Event;
        _applyingRoomEvent = true;
        try {
            if (_readRoomEvent.Kind == EnemyFrame.RoomEventKind.Register) {
                if (ApplyProgressFlag(from.Id, name) || ApplyRoomChoice(from.Id, name)) {
                    return;
                }

                EventRegister.SendEvent(name);
                _roomEventsApplied++;
                Log.Info($"Registro {name} del PC de {from.Id}: se repite aquí");
                return;
            }

            if (_readRoomEvent.Kind == EnemyFrame.RoomEventKind.FinalSequence) {
                ApplyFinalSequence(from, _readRoomEvent);
                return;
            }

            if (_readRoomEvent.Kind == EnemyFrame.RoomEventKind.SharedFinal) {
                ApplySharedFinal(from, _readRoomEvent);
                return;
            }

            if (_readRoomEvent.Kind is EnemyFrame.RoomEventKind.Director or EnemyFrame.RoomEventKind.DirectorValue) {
                ApplyDirector(from, _readRoomEvent);
                return;
            }

            if (_readRoomEvent.Kind == EnemyFrame.RoomEventKind.SceneState) {
                ApplySceneState(from, _readRoomEvent);
                return;
            }

            if (_readRoomEvent.Kind == EnemyFrame.RoomEventKind.Flag) {
                ApplyFlag(from, _readRoomEvent);
                return;
            }

            if (_readRoomEvent.Kind == EnemyFrame.RoomEventKind.Absent) {
                ApplyAbsent(from, _readRoomEvent);
                return;
            }

            if (_readRoomEvent.Kind == EnemyFrame.RoomEventKind.Removed) {
                ApplyRemoved(from, _readRoomEvent);
                return;
            }

            if (_readRoomEvent.Kind == EnemyFrame.RoomEventKind.Released) {
                ApplyReleased(from, _readRoomEvent);
                return;
            }

            if (_readRoomEvent.Kind == EnemyFrame.RoomEventKind.Claim) {
                ApplyClaim(from, _readRoomEvent);
                return;
            }

            if (_readRoomEvent.Kind == EnemyFrame.RoomEventKind.ToOwner) {
                ApplyToOwner(from, _readRoomEvent);
                return;
            }

            if (_readRoomEvent.Kind >= EnemyFrame.RoomEventKind.Action) {
                ApplyAction(from, _readRoomEvent);
                return;
            }

            if (!_roomFsms.TryGetValue(_readRoomEvent.FsmId, out var fsm) || fsm == null || fsm.Fsm == null) {
                return;
            }

            if (ApplyBellBeastCall(fsm, name, from.Id)) {
                return;
            }

            // Solo desde el mismo estado: si ya pasó (lo hizo aquí también) o va por otro lado, no se mueve
            if (fsm.ActiveStateName != _readRoomEvent.FromState || !Moves(fsm.Fsm, name) || FromCaughtObject(fsm.Fsm, name)) {
                return;
            }

            FollowSender(fsm.Fsm, from.Id);
            fsm.SendEvent(name);
            if (_sceneItemFsms.Contains(fsm.Fsm)) {
                NoteLiveItemEvent(fsm.Fsm);
            }

            MarkFightMoved(fsm.Fsm);
            _roomEventsApplied++;
            Log.Info($"Evento {name} de {fsm.name}/{fsm.FsmName} en {_readRoomEvent.FromState}, del PC de {from.Id}: se repite aquí");
            if (_bossControls.Contains(fsm.Fsm)) {
                FollowNpcTrigger(name);
            }
        } catch (Exception e) {
            Log.Error($"Repetir el evento de sala {name} (FSM {_readRoomEvent.FsmId:x8} en {_readRoomEvent.FromState})", e);
        } finally {
            _applyingRoomEvent = false;
        }
    }
}
