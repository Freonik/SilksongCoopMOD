using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.World;

/// <summary>
/// La sala actual ve al momento lo que otro jugador cambia en el mundo. Los datos del mundo ya llegan a este PC
/// (<see cref="SharedProgress"/>), pero el juego solo los mira al cargar la sala: un personaje que se fue, una puerta que
/// otro abrió o una misión que otro aceptó no cambiaban aquí hasta volver a entrar. Al llegar un cambio, lo que en esta
/// sala depende de ese dato se evalúa otra vez, como al cargarla (como <c>QuestNpcSync</c> en HK):
/// <list type="bullet">
/// <item>Los componentes que encienden o apagan según un dato (<c>DeactivateIfPlayerdataTrue/False</c>,
/// <c>ActivateIfPlayerdataTrue</c>, <c>DeactivatePlayerDataTest</c>, <c>TestGameObjectActivator</c>,
/// <c>PlayerDataTestResponse</c>): se apunta qué quería cada uno al cargar la sala y, si con el dato nuevo quiere otra
/// cosa, se hace. Lo que apagó él vuelve si ya no lo apagaría; lo que estaba apagado por otra cosa no se toca.</item>
/// <item>Las FSM que leen el dato al empezar y en ese camino solo enseñan o esconden cosas vuelven a su estado inicial.
/// Las que crean objetos, cambian datos, hablan o mueven la cámara no (repetirlas lo haría dos veces).</item>
/// <item>Un personaje no se apaga delante de este jugador si el compañero que cambió el dato está en esta sala: en su PC
/// el juego tampoco lo quita hasta volver a entrar (sigue ahí tras hablarle).</item>
/// <item>Nada se toca en una conversación o cinemática de este jugador (Hornet sin control o con la entrada bloqueada): se
/// espera a que acabe.</item>
/// <item>Las misiones (<c>QuestCompletionData</c>) también: el juego guarda una lista de las aceptadas que se renueva al
/// subir su versión (<c>QuestManager.IncrementVersion</c>).</item>
/// </list>
/// </summary>
internal sealed partial class RoomRecheck {
    /// <summary>Nombre con el que se apunta lo que lee de las misiones (un dato con clase de PlayerData).</summary>
    private const string QuestField = "QuestCompletionData";

    /// <summary>Estados como mucho que se recorren desde el inicio de una FSM buscando lo que lee.</summary>
    private const int MaxStartStates = 24;

    private sealed class Toggle {
        public MonoBehaviour Component;
        public string Kind;

        /// <summary>Lo que quería al mirar por última vez: encendido (true) o apagado.</summary>
        public bool Wanted;

        public Func<bool> Want;
        public Action<bool> Apply;

        /// <summary>Lo que enciende o apaga (para no apagar a un personaje delante de este jugador).</summary>
        public GameObject Target;
    }

    private SharedProgress _progress;
    private GameSession _session;
    private string _scene = string.Empty;
    private readonly Dictionary<string, List<Toggle>> _toggles = new();
    private readonly Dictionary<string, List<PlayMakerFSM>> _startReaders = new();
    private readonly List<string> _pending = new();
    private readonly List<string> _pendingItems = new();

    /// <summary>Enteros de esta sala que cambió un compañero (id → valor), a aplicar con Hornet libre.</summary>
    private readonly Dictionary<string, int> _pendingInts = new();
    private readonly HashSet<string> _changedHere = new();
    private int _rechecked;

    private static readonly Dictionary<(Type, string), FieldInfo> FieldCache = new();
    private static readonly Dictionary<Type, FieldInfo[]> ReadFields = new();
    private static readonly MethodInfo IncrementQuestVersion = AccessTools.Method(typeof(QuestManager), "IncrementVersion");
    private static readonly MethodInfo ResponseEvaluate = AccessTools.Method(typeof(PlayerDataTestResponse), "Evaluate");
    private static bool _warnedReflection;

    public void Attach(GameSession session, SharedProgress progress) {
        _session = session;
        _progress = progress;
        RoomIndex.Track<PlayMakerFSM>();
        RoomIndex.Track<Lever>();
        RoomIndex.Track<PersistentIntItem>();
        RoomIndex.Track<PersistentBoolItem>();
        RoomIndex.Track<DeactivateIfPlayerdataTrue>();
        RoomIndex.Track<DeactivateIfPlayerdataFalse>();
        RoomIndex.Track<DeactivateIfPlayerdataFalseDelayed>();
        RoomIndex.Track<ActivateIfPlayerdataTrue>();
        RoomIndex.Track<DeactivatePlayerDataTest>();
        RoomIndex.Track<TestGameObjectActivator>();
        RoomIndex.Track<PlayerDataTestResponse>();
        progress.RemoteChanged += OnRemoteChange;
        progress.RemoteSceneChanged += OnRemoteSceneChange;
        progress.RemoteSceneIntChanged += OnRemoteSceneIntChange;
        _active = this;
        ClearConversation();
        Clear();
        _scene = string.Empty;
    }

    public void Detach() {
        if (_progress != null) {
            _progress.RemoteChanged -= OnRemoteChange;
            _progress.RemoteSceneChanged -= OnRemoteSceneChange;
            _progress.RemoteSceneIntChanged -= OnRemoteSceneIntChange;
        }

        if (_active == this) {
            _active = null;
        }

        _progress = null;
        _session = null;
        ClearConversation();
        Clear();
        _scene = string.Empty;
    }

    private void Clear() {
        _toggles.Clear();
        _startReaders.Clear();
        _pending.Clear();
        _pendingItems.Clear();
        _pendingInts.Clear();
        _changedHere.Clear();
        _fsmReads.Clear();
    }

    private void OnRemoteChange(string field, int before, bool isBool, ushort origin) {
        NoteRemoteChange(field, before);
        if (field == QuestField) {
            // Las listas de misiones aceptadas y activas se guardan hasta que sube la versión
            try {
                IncrementQuestVersion?.Invoke(null, null);
            } catch (Exception e) {
                Log.Warn($"Misiones: no se pudo renovar la lista del juego ({e.GetType().Name})");
            }
        }

        // Mientras se recorre la sala las listas están a medias: el cambio espera en la cola igual
        // Las palancas con su estado en un dato del mundo no se apuntan en el recorrido: se miran aquí, o su golpe no se
        // repetía nunca en vivo (RecheckLevers solo se alcanza desde la cola)
        if (_scene.Length == 0 || _scanStage == 0 && !_toggles.ContainsKey(field) && !_startReaders.ContainsKey(field) &&
            !LeverUses(field)) {
            return;
        }

        // Las misiones también: quien termina una hablando con su personaje lo sigue viendo hasta volver a entrar (Pinstress
        // daba su recompensa en el PC de quien le hablaba y en el del compañero de la sala desaparecía de golpe)
        if ((isBool || field == QuestField) && InRoom(origin)) {
            _changedHere.Add(field);
        } else {
            _changedHere.Remove(field);
        }

        if (!_pending.Contains(field)) {
            _pending.Add(field);
        }
    }

    private bool InRoom(ushort playerId) =>
        _session != null && _session.TryGetPlayer(playerId, out var player) && !player.IsLocal && player.Scene == _scene;

    /// <summary>Llamar cada frame con la sala actual (vacía fuera de una sala de juego).</summary>
    public void Update(string scene) {
        TrackConversation();
        if (scene != _scene) {
            Clear();
            _scene = scene;
            _scanStage = scene.Length > 0 ? 1 : 0;
            _toggleStep = 0;
            _scanFsms = null;
            return;
        }

        // El recorrido de la sala va repartido en varios frames; lo que llegue mientras, espera en la cola
        if (_scanStage != 0) {
            ContinueScan();
            return;
        }

        if (_pending.Count + _pendingItems.Count == 0) {
            _closedPrompt = null;
        } else {
            CloseSoldPrompt();
        }

        if (_pending.Count + _pendingItems.Count + _pendingInts.Count == 0 || !CanRecheck()) {
            return;
        }

        foreach (var field in _pending) {
            Recheck(field);
        }

        // Un rompible con un aviso de botín en cola espera (ver LootSync.BreakPending): el aviso lo rompe con su botín
        var deferred = new List<string>();
        foreach (var id in _pendingItems) {
            if (ApplyLiveItem(id)) {
                deferred.Add(id);
            }
        }

        foreach (var entry in _pendingInts) {
            ApplyLiveInt(entry.Key, entry.Value);
        }

        _pending.Clear();
        _pendingItems.Clear();
        _pendingItems.AddRange(deferred);
        _pendingInts.Clear();
    }

    // =====================================================================================================
    // Objetos de esta sala que otro jugador cambió estando aquí
    // =====================================================================================================

    private void OnRemoteSceneIntChange(string scene, string id, int value) {
        if (scene == _scene && _scene.Length > 0) {
            _pendingInts[id] = value;
        }
    }

    private static System.Reflection.FieldInfo _intSaveStateField;
    private static bool _intSaveStateLooked;

    /// <summary>
    /// Un entero de esta sala que cambió un compañero estando aquí (la ración que soltó la máquina de Song_28, las fases
    /// de una puerta de cárcel o de las vainas que rebotan): el juego solo lo lee al cargar la sala. Se le pasa a quien lo
    /// escucha (<c>OnSetSaveState</c>), como al cargarla, y el objeto queda como en el otro PC.
    /// </summary>
    private void ApplyLiveInt(string id, int value) {
        foreach (var item in All<PersistentIntItem>()) {
            if (!InGameScene(item) || item.GetId() != id || item.GetSceneName() != _scene) {
                continue;
            }

            try {
                if (!_intSaveStateLooked) {
                    _intSaveStateLooked = true;
                    _intSaveStateField = HarmonyLib.AccessTools.Field(typeof(PersistentItem<int>), "OnSetSaveState");
                    if (_intSaveStateField == null) {
                        Log.Warn("Enteros de sala: no se encontró PersistentItem<int>.OnSetSaveState; se verán al volver a entrar");
                    }
                }

                if (_intSaveStateField?.GetValue(item) is not Delegate listeners) {
                    return;
                }

                // La campana colgada de un santuario: el hilo se rompe y la campana cae con su animación en vez de saltar al final
                var bell = PlayThreadedBell(item.gameObject, value);
                if (bell != null) {
                    _rechecked++;
                    Log.Info($"{_scene}/{id} ({item.gameObject.name}): un compañero lo dejó en {value}; {bell}");
                    return;
                }

                listeners.DynamicInvoke(value);
                _rechecked++;
                Log.Info($"{_scene}/{id} ({item.gameObject.name}): un compañero lo dejó en {value}; aquí también");
            } catch (Exception e) {
                Log.Warn($"{_scene}/{id} ({item.gameObject.name}): no se pudo poner el entero {value}: {e.GetType().Name}: {e.Message}");
            }

            return;
        }
    }

    /// <summary>
    /// El santuario de campana (<c>StateChangeSequence</c> con su entero guardado) lleva en un hijo la FSM «Break Threads» de
    /// la campana colgada. Si un compañero ya la soltó (valor 1 o más), esa FSM vuelve a «Choose State» con todos los golpes
    /// dados: «Snap Start» rompe los hilos, la campana cae y «Save State» pone el estado del santuario. Su <c>OnSetSaveState</c>
    /// la saltaba al final de golpe (<c>SET BELL RELEASED</c>), o dejaba los hilos puestos con el santuario ya activo.
    /// </summary>
    /// <returns>Lo que se hizo, o null si no hay una campana así (se aplica el entero como siempre).</returns>
    private static string PlayThreadedBell(GameObject go, int value) {
        if (value < 1) {
            return null;
        }

        foreach (var fsm in go.GetComponentsInChildren<PlayMakerFSM>(true)) {
            if (fsm == null || fsm.FsmName != "Break Threads" || fsm.Fsm == null || fsm.Fsm.GetState("Choose State") == null) {
                continue;
            }

            var active = fsm.ActiveStateName;
            if (active is "Release Bell" or "Set Bell Released") {
                return "su campana ya está suelta";
            }

            if (active != "Inert") {
                // Ya va rompiéndose por el golpe repetido en vivo (EnemySync / escenario): al acabar guarda su estado sola
                return "su campana ya se está soltando con su animación";
            }

            var state = fsm.FsmVariables.FindFsmInt("State");
            var finish = fsm.FsmVariables.FindFsmInt("Finish State");
            if (state == null || finish == null) {
                continue;
            }

            state.Value = finish.Value;
            var source = fsm.FsmVariables.FindFsmGameObject("Damage Source");
            var hero = HeroController.instance;
            if (source != null && hero != null) {
                source.Value = hero.gameObject;
            }

            fsm.SetState("Choose State");
            return "su campana rompe los hilos y cae con su animación";
        }

        return null;
    }

    /// <summary>La máquina de peaje cuyo cuadro de pago ya se cerró aquí (una vez por compra del compañero).</summary>
    private PlayMakerFSM _closedPrompt;

    /// <summary>
    /// Un compañero acaba de pagar una máquina de peaje (banco con campana, tubo de viaje) mientras el jugador de aquí tiene
    /// abierto el cuadro de pago de la misma: se cierra como un «No». El cobro lo hace el propio cuadro al decir «Sí», así
    /// que sin esto se pagaba dos veces lo mismo. La máquina va enseguida a «Retract Animation», que devuelve el mando y
    /// abre lo suyo con su animación: por el «No» volvía a «Inert», leía el dato ya puesto y se apagaba sin abrir el tubo.
    /// </summary>
    private void CloseSoldPrompt() {
        foreach (var fsm in All<PlayMakerFSM>()) {
            if (fsm == null || fsm == _closedPrompt || fsm.FsmName != "Unlock Behaviour" || fsm.ActiveStateName != "Prompt" || !InGameScene(fsm) ||
                fsm.Fsm.GetState("Retract Animation") == null) {
                continue;
            }

            var sold = fsm.FsmVariables.FindFsmString("Unlocked PD Bool")?.Value is { Length: > 0 } field && _pending.Contains(field);
            if (!sold && fsm.TryGetComponent<PersistentBoolItem>(out var item)) {
                sold = _pendingItems.Contains(item.GetId());
            }

            if (!sold) {
                continue;
            }

            _closedPrompt = fsm;
            YesNoPrompt.CloseAsNo(fsm.gameObject.name);
            try {
                fsm.SetState("Retract Animation");
                _rechecked++;
                Log.Info($"{fsm.gameObject.name}: se abre con su animación");
            } catch (Exception e) {
                Log.Warn($"{fsm.gameObject.name}: no se pudo abrir: {e.GetType().Name}: {e.Message}");
            }

            return;
        }
    }

    private void OnRemoteSceneChange(string scene, string id) {
        if (scene == _scene && _scene.Length > 0 && !_pendingItems.Contains(id)) {
            _pendingItems.Add(id);
        }
    }

    /// <summary>
    /// Un compañero en esta sala accionó una palanca, rompió una pared o abrió una puerta: el dato ya llegó a
    /// <see cref="SceneData"/>, pero el juego solo lo aplica al cargar la sala (<c>PersistentItem.Start</c>). Se hace lo
    /// mismo que hizo él, con su animación si el objeto la tiene sin necesitar a Hornet (romperse, abrirse, las palancas
    /// unidas); si no, se pone en su estado final, como al cargar la sala. Las cerraduras las abre <see cref="KeyDoors"/>,
    /// y los enemigos, arenas y objetos que se recogen van por su propia sincronía.
    /// </summary>
    /// <returns>True si hay que esperar: el rompible tiene un aviso de botín en cola (<see cref="LootSync"/>).</returns>
    private bool ApplyLiveItem(string id) {
        foreach (var item in All<PersistentBoolItem>()) {
            if (!InGameScene(item) || item.GetId() != id || item.GetSceneName() != _scene) {
                continue;
            }

            var go = item.gameObject;
            try {
                // El aro que abre una reja baja con su animación (su objeto guardado puede estar en otro GameObject)
                if (RingSlideSync.ApplySaved(item, out var ringHow)) {
                    if (ringHow != null) {
                        _rechecked++;
                        Log.Info($"{_scene}/{id} ({go.name}): un compañero lo cambió en esta sala, aquí {ringHow}");
                    }

                    return false;
                }

                if (item.GetCurrentValue() || go.GetComponent<ItemReceptacle>() != null || go.GetComponent<HealthManager>() != null ||
                    go.GetComponent<BattleScene>() != null || go.GetComponent<CollectableItemPickup>() != null) {
                    return false;
                }

                // Su FSM ya recibió en vivo el evento del compañero (EnemySync, «eventos de sala») y va camino del final con su
                // animación: saltarla al estado guardado la dejaba de golpe, sin verse
                if (Enemies.EnemySync.RecentLiveItemEvent(go)) {
                    _rechecked++;
                    Log.Info($"{_scene}/{id} ({go.name}): un compañero lo cambió en esta sala; su animación ya va por el aviso en vivo");
                    return false;
                }

                string how;
                if (go.TryGetComponent<Breakable>(out var breakable)) {
                    // El aviso en vivo (con la semilla y los ángulos del golpe) llega antes por el mismo canal y ya lo rompió con su
                    // botín; si aún está en cola, el cambio guardado espera, y si no hubo aviso se rompe aquí sin botín compartido
                    if (LootSync.IsBroken(breakable)) {
                        return false;
                    }

                    if (LootSync.BreakPending(breakable)) {
                        return true;
                    }

                    LootSync.Quiet(breakable.BreakSelf);
                    how = "se rompe";
                } else if (LootSync.OpenChest(go)) {
                    // Por su estado «Open», que lleva a «Spawn Items»: este PC recibe su botín del cofre
                    how = "se abre por su estado Open, con su botín";
                } else if (go.TryGetComponent<Lever_tk2d>(out var tkLever) && PlayTk2dLever(tkLever)) {
                    how = "recibe el golpe con su animación y abre lo suyo con su retraso";
                } else if (go.TryGetComponent<JoinedLevers>(out var joined)) {
                    joined.ForceActivateLevers();
                    how = "se accionan sus palancas";
                } else if (go.TryGetComponent<Lever>(out var lever)) {
                    if (PlayLever(lever)) {
                        how = "recibe el golpe con su animación y abre lo suyo con su retraso";
                    } else {
                        lever.SetActivated(false);
                        how = "queda accionada";
                    }
                } else if (go.TryGetComponent<Gate>(out var gate)) {
                    gate.Open();
                    how = "se abre";
                } else if (SendIfListening(go, QuickBreak)) {
                    how = "se rompe";
                } else if (PlayBellBenchUnlock(go)) {
                    how = "el banco con campana se abre con su animación";
                } else {
                    // Su estado guardado (los componentes que lo escuchan se ponen en su estado final) y, si lo lleva una FSM
                    // (variable «Activated»), esta vuelve a empezar: lo lee y salta al final
                    item.PreSetup();
                    how = RestartSavedFsm(go) ? "su FSM vuelve a empezar con el valor guardado" : "pasa a su estado guardado";
                }

                _rechecked++;
                Log.Info($"{_scene}/{id} ({go.name}): un compañero lo cambió en esta sala, aquí {how}");
            } catch (Exception e) {
                Log.Warn($"{_scene}/{id} ({go.name}): no se pudo poner como en el otro PC: {e.GetType().Name}: {e.Message}");
            }

            return false;
        }

        return false;
    }

    private static readonly FieldInfo TkLeverActivated = AccessTools.Field(typeof(Lever_tk2d), "activated");
    private static readonly FieldInfo TkLeverCollider = AccessTools.Field(typeof(Lever_tk2d), "activeCollider");
    private static readonly FieldInfo TkLeverEffects = AccessTools.Field(typeof(Lever_tk2d), "effects");
    private static readonly MethodInfo TkLeverExecute = AccessTools.Method(typeof(Lever_tk2d), "Execute");

    /// <summary>
    /// Una palanca de las que se golpean y abren su reja o su puerta unos segundos después (<c>Lever_tk2d</c>, como la de
    /// Bone_01) recibe el golpe del compañero: se hace lo que hace su <c>Hit</c> sin pasar por Hornet (anima el golpe, suena,
    /// apaga su zona de golpe y lanza <c>Execute</c>, que abre lo conectado tras su retraso). Su <c>PreSetup</c> la dejaba
    /// ya accionada y la reja abierta de golpe.
    /// </summary>
    /// <returns>False si no se pudo (cambió el juego): se usa su estado guardado.</returns>
    private static bool PlayTk2dLever(Lever_tk2d lever) {
        if (TkLeverActivated == null || TkLeverExecute == null) {
            return false;
        }

        try {
            if (TkLeverActivated.GetValue(lever) is true) {
                return true;
            }

            TkLeverActivated.SetValue(lever, true);
            if (TkLeverCollider?.GetValue(lever) is Collider2D collider && collider != null) {
                collider.enabled = false;
            }

            if (TkLeverEffects?.GetValue(lever) is GameObject effects && effects != null) {
                effects.SetActive(true);
            }

            lever.PlaySound();
            lever.StartCoroutine((IEnumerator) TkLeverExecute.Invoke(lever, null));
            return true;
        } catch (Exception e) {
            Log.Warn($"Palanca {lever.name}: no se pudo repetir el golpe ({e.GetType().Name}: {e.Message}); se usa su estado guardado");
            return false;
        }
    }

    /// <summary>
    /// Una palanca normal (<c>Lever</c>: la mayoría de atajos, puertas y rejas) recibe el golpe del compañero: se hace lo que
    /// hace su <c>Hit</c> sin Hornet (anima el golpe, suena, saca su efecto y lanza <c>Execute</c>, que abre las puertas y
    /// rejas conectadas con su animación tras su retraso). Con <c>SetActivated</c> la puerta aparecía ya abierta de golpe.
    /// La sacudida de cámara no: es del golpe de otro.
    /// </summary>
    /// <returns>False si no se pudo (cambió el juego o no se acciona): se usa su estado guardado.</returns>
    private static bool PlayLever(Lever lever) {
        if (LeverActivated == null || LeverExecute == null) {
            return false;
        }

        try {
            if (LeverActivated.GetValue(lever) is true) {
                return true;
            }

            if (LeverDoesNotActivate?.GetValue(lever) is true) {
                return false;
            }

            LeverActivated.SetValue(lever, true);
            lever.HitBlocked = true;
            // El lado del golpe (Sea of Sorrow lo guarda en la sala): si ya llegó el del compañero, se ve hacia su lado
            var direction = LeverHitDirection?.GetValue(lever) is int side && side != 0 ? side : 1;
            LeverHitDirection?.SetValue(lever, direction);
            if (LeverAnimator?.GetValue(lever) is Animator animator && animator != null) {
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                foreach (var parameter in animator.parameters) {
                    if (parameter.name == "Hit" && parameter.type == AnimatorControllerParameterType.Trigger) {
                        animator.SetTrigger("Hit");
                    } else if (parameter.name == "Hit Direction" && parameter.type == AnimatorControllerParameterType.Float) {
                        animator.SetFloat("Hit Direction", direction);
                    } else if (parameter.name == "Retracted" && parameter.type == AnimatorControllerParameterType.Bool &&
                               LeverRetract?.GetValue(lever) is true) {
                        animator.SetBool("Retracted", true);
                    }
                }
            }

            lever.StartCoroutine((IEnumerator) LeverExecute.Invoke(lever, null));
            if (LeverHitEffect?.GetValue(lever) is GameObject effect && effect != null) {
                var point = LeverHitPoint?.GetValue(lever) as Transform;
                effect.Spawn(point != null ? point.position : lever.transform.position);
            }

            if (LeverHitSound?.GetValue(lever) is AudioEvent sound) {
                sound.SpawnAndPlayOneShot(lever.transform.position);
            }

            return true;
        } catch (Exception e) {
            Log.Warn($"Palanca {lever.name}: no se pudo repetir el golpe ({e.GetType().Name}: {e.Message}); se usa su estado guardado");
            return false;
        }
    }

    /// <summary>
    /// Las palancas que guardan su estado en un dato del mundo (<c>playerDataBool</c>) y no en la sala: el juego solo lo mira
    /// al cargarla, así que la palanca que accionó el compañero seguía sin accionar aquí hasta volver a entrar. Con el dato
    /// ya puesto, reciben su golpe como en <see cref="PlayLever"/>.
    /// </summary>
    private readonly List<Lever> _levers = new();
    private int _leversFrame = -1;

    private void RecheckLevers(string field) {
        var pd = PlayerData.instance;
        if (pd == null || LeverPlayerDataBool == null) {
            return;
        }

        // Las palancas de la sala, buscadas una vez por cuadro: llegan varios campos cambiados juntos
        if (_leversFrame != Time.frameCount) {
            _leversFrame = Time.frameCount;
            RoomIndex.Active(_levers);
        }

        foreach (var lever in _levers) {
            try {
                if (lever == null || LeverPlayerDataBool.GetValue(lever) as string != field || !pd.GetBool(field)) {
                    continue;
                }

                if (LeverActivated?.GetValue(lever) is true) {
                    continue;
                }

                if (!PlayLever(lever)) {
                    lever.SetActivated();
                }

                Log.Info($"{_scene}/{lever.name}: un compañero accionó la palanca ({field}); aquí recibe el golpe con su animación");
            } catch (Exception e) {
                Log.Warn($"Palanca {lever.name} ({field}): {e.GetType().Name}: {e.Message}");
            }
        }
    }

    /// <summary>Si alguna palanca de la sala (también apagada: puede encenderse antes de mirar la cola) guarda su estado en
    /// <paramref name="field"/>.</summary>
    private static bool LeverUses(string field) {
        if (LeverPlayerDataBool == null || string.IsNullOrEmpty(field)) {
            return false;
        }

        try {
            foreach (var lever in RoomIndex.All<Lever>()) {
                if (lever != null && LeverPlayerDataBool.GetValue(lever) as string == field) {
                    return true;
                }
            }
        } catch (Exception e) {
            Log.Warn($"Palancas: no se pudo mirar si usan {field} ({e.GetType().Name}: {e.Message})");
        }

        return false;
    }

    private static readonly FieldInfo LeverPlayerDataBool = AccessTools.Field(typeof(Lever), "playerDataBool");
    private static readonly FieldInfo LeverActivated = AccessTools.Field(typeof(Lever), "activated");
    private static readonly FieldInfo LeverHitDirection = AccessTools.Field(typeof(Lever), "hitDirection");
    private static readonly FieldInfo LeverDoesNotActivate = AccessTools.Field(typeof(Lever), "doesNotActivate");
    private static readonly FieldInfo LeverRetract = AccessTools.Field(typeof(Lever), "retractAfterHit");
    private static readonly FieldInfo LeverAnimator = AccessTools.Field(typeof(Lever), "animator");
    private static readonly FieldInfo LeverHitEffect = AccessTools.Field(typeof(Lever), "hitEffect");
    private static readonly FieldInfo LeverHitPoint = AccessTools.Field(typeof(Lever), "hitEffectPoint");
    private static readonly FieldInfo LeverHitSound = AccessTools.Field(typeof(Lever), "hitSound");
    private static readonly MethodInfo LeverExecute = AccessTools.Method(typeof(Lever), "Execute");

    /// <summary>Solo con Hornet con control y sin la entrada bloqueada: en una conversación o cinemática de este jugador no se
    /// toca su sala.</summary>
    private static bool CanRecheck() {
        var hero = HeroController.instance;
        var gm = GameManager.instance;
        return hero != null && gm != null && !InConversation() && !gm.IsInSceneTransition;
    }

    // =====================================================================================================
    // Lo que se vuelve a mirar
    // =====================================================================================================

    private void Recheck(string field) {
        RecheckLevers(field);

        // Lo rompió un compañero que está en esta sala y aquí ya se está animando (el puente roto marca
        // «fixerBridgeBroken» al empezar a caer): en su PC nada se vuelve a mirar hasta volver a entrar, y hacerlo aquí
        // apagaba el puente a los 50 ms de empezar a romperse y sacaba sus restos de golpe
        if (_changedHere.Contains(field) && Time.unscaledTime - SceneryBreaks.LastFsmRepeat < LiveSceneryWindow) {
            Log.Info($"{field}: lo cambió un compañero en esta sala mientras se rompía algo; se queda como en su PC hasta " +
                     "volver a entrar");
            return;
        }

        if (_toggles.TryGetValue(field, out var toggles)) {
            foreach (var toggle in toggles) {
                RecheckToggle(field, toggle);
            }
        }

        if (!_startReaders.TryGetValue(field, out var fsms)) {
            return;
        }

        foreach (var fsm in fsms) {
            if (fsm == null || !fsm.enabled || !fsm.gameObject.activeInHierarchy || fsm.Fsm == null) {
                continue;
            }

            // Una máquina de peaje que guarda en un dato del mundo (la de los tubos de la Ciudadela, la campana de una
            // estación de Bellway) y que pagó un compañero: se abre con su animación, como en su PC. Volver a empezarla
            // apagaba la de la Ciudadela y abría el tubo de golpe; la de Bellway es un NPC y se quedaba sin sonar
            var opening = TollMachineOpening(fsm);
            if (opening != null && fsm.ActiveStateName is "Inert" or "Prompt") {
                Log.Info($"{fsm.gameObject.name}: {field} lo pagó un compañero, aquí se abre con su animación ({opening})");
                fsm.SetState(opening);
                // Y sin su aviso, como al pagar («Return Control» lo apaga, y aquí se salta): la de Bellway seguía ofreciendo
                // «Inspeccionar» encima del poste, tapaba la llamada a la Bestia Campana y volvía a pedir el peaje
                // (reporte del 14/12)
                var prompt = fsm.GetComponent<InteractableBase>();
                if (prompt != null) {
                    prompt.Deactivate(false);
                }
                _rechecked++;
                continue;
            }

            if (_changedHere.Contains(field) && IsNpcObject(fsm.gameObject)) {
                Log.Info($"{fsm.gameObject.name}/{fsm.FsmName}: {field} lo cambió un compañero en esta sala; se queda como en " +
                         "su PC hasta volver a entrar");
                continue;
            }

            var inner = fsm.Fsm;
            var start = inner.StartState;
            Log.Info($"{fsm.gameObject.name}/{fsm.FsmName}: {field} cambió en otro PC, se comprueba otra vez como al cargar " +
                     $"la sala ({fsm.ActiveStateName} → {start})");
            FsmExecutionStack.PushFsm(inner);
            try {
                inner.SetState(start);
                inner.UpdateStateChanges();
                _rechecked++;
            } catch (Exception e) {
                Log.Warn($"{fsm.gameObject.name}/{fsm.FsmName}: no se pudo volver a comprobar: {e.GetType().Name}: {e.Message}");
            } finally {
                FsmExecutionStack.PopFsm();
            }
        }
    }

    /// <summary>Segundos tras repetir una FSM de escenario en que un cambio guardado del compañero de la sala no se vuelve a mirar.</summary>
    private const float LiveSceneryWindow = 3f;

    private void RecheckToggle(string field, Toggle toggle) {
        if (toggle.Component == null) {
            return;
        }

        bool want;
        try {
            want = toggle.Want();
        } catch (Exception e) {
            Log.Warn($"{toggle.Component.name}/{toggle.Kind}: no se pudo evaluar con {field}: {e.GetType().Name}");
            return;
        }

        if (want == toggle.Wanted) {
            return;
        }

        // Un personaje no se va delante de este jugador si el que lo cambió está aquí (en su PC sigue hasta volver a entrar)
        if (!want && _changedHere.Contains(field) && toggle.Target != null && IsNpcObject(toggle.Target)) {
            Log.Info($"{toggle.Target.name}: {field} lo cambió un compañero en esta sala; se queda como en su PC");
            return;
        }

        toggle.Wanted = want;
        Log.Info($"{toggle.Component.name}/{toggle.Kind}: {field} cambió en otro PC, " +
                 $"{(want ? "se enciende" : "se apaga")} como al cargar la sala");
        try {
            toggle.Apply(want);
            _rechecked++;
        } catch (Exception e) {
            Log.Warn($"{toggle.Component.name}/{toggle.Kind}: no se pudo aplicar: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>
    /// Evento con el que las paredes que se rompen (FSM «breakable_wall_v2») se rompen desde su reposo sin golpes: lo mismo
    /// que el último golpe (animación, trozos, la sombra de la zona secreta que se quita con fundido). Reiniciarlas no
    /// valía: al empezar la FSM suelta su sombra («Masks») de la jerarquía y la segunda vez ya no la encuentra.
    /// </summary>
    private const string QuickBreak = "QUICK BREAK";

    /// <summary>Si una FSM del objeto atiende ese evento en su estado actual, se lo manda.</summary>
    /// <summary>
    /// La máquina de peaje de un banco con campana (FSM «Unlock Behaviour»): pagar la lleva a «Retract Animation», que sube
    /// el banco y lo abre al acabar. Reiniciarla con el valor guardado lo dejaba usable pero bajado: se repite la animación.
    /// </summary>
    private static bool PlayBellBenchUnlock(GameObject go) {
        foreach (var fsm in go.GetComponents<PlayMakerFSM>()) {
            if (fsm == null || fsm.FsmName != "Unlock Behaviour" || fsm.Fsm?.GetState("Retract Animation") == null) {
                continue;
            }

            if (fsm.ActiveStateName is not ("Inert" or "Prompt")) {
                return false;
            }

            fsm.SetState("Retract Animation");
            return true;
        }

        return false;
    }

    private static bool SendIfListening(GameObject go, string eventName) {
        foreach (var fsm in go.GetComponents<PlayMakerFSM>()) {
            var state = fsm.Fsm?.ActiveState;
            if (state == null) {
                continue;
            }

            foreach (var transition in state.Transitions) {
                if (transition.EventName == eventName) {
                    fsm.SendEvent(eventName);
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>La FSM del objeto que guarda su estado en «Activated» vuelve a su estado inicial, como al cargar la sala.</summary>
    private static bool RestartSavedFsm(GameObject go) {
        foreach (var fsm in go.GetComponents<PlayMakerFSM>()) {
            if (fsm.Fsm == null || fsm.FsmVariables.FindFsmBool("Activated") is not { Value: true }) {
                continue;
            }

            var inner = fsm.Fsm;
            FsmExecutionStack.PushFsm(inner);
            try {
                inner.SetState(inner.StartState);
                inner.UpdateStateChanges();
            } finally {
                FsmExecutionStack.PopFsm();
            }

            return true;
        }

        return false;
    }

    // =====================================================================================================
    // Al cargar la sala
    // =====================================================================================================

    /// <summary>
    /// En qué va el recorrido de la sala: 0 hecho, 1 los objetos que dependen del mundo, 2 las FSM. Hecho todo en el frame
    /// de entrar eran 25 ms de tirón en cada sala; repartido, son unos frames de pocos ms.
    /// </summary>
    private int _scanStage;

    private List<PlayMakerFSM> _scanFsms;

    /// <summary>Copia propia de las FSM de la sala para repartir su revisión en varios cuadros (la lista del índice cambia entera).</summary>
    private readonly List<PlayMakerFSM> _scanFsmsCopy = new();
    private int _scanIndex;
    private int _toggleStep;

    /// <summary>FSM revisadas por frame.</summary>
    private const int FsmsPerFrame = 40;

    private void ContinueScan() {
        // Buscar recorre la sala entera: una búsqueda grande por frame (RoomWork); las tandas de FSM son ligeras
        if ((_scanStage == 1 || _scanFsms == null) && !RoomWork.TryClaim()) {
            return;
        }

        if (_scanStage == 1) {
            var probeToggles = FrameCost.Now;
            try {
                if (ScanTogglesStep()) {
                    _scanStage = 2;
                }

                FrameCost.Probe("Rooms.ScanToggles", probeToggles);
            } catch (Exception e) {
                Log.Warn($"Sala {_scene}: no se pudieron buscar los objetos que dependen del mundo: {e.GetType().Name}: {e.Message}");
            }

            return;
        }

        try {
            if (_scanFsms == null) {
                var probeFind = FrameCost.Now;
                _scanFsmsCopy.Clear();
                _scanFsmsCopy.AddRange(All<PlayMakerFSM>());
                _scanFsms = _scanFsmsCopy;
                _scanIndex = 0;
                FrameCost.Probe("Rooms.FindFsms", probeFind);
                return;
            }

            var probeBatch = FrameCost.Now;
            var hero = HeroController.instance;
            var reads = new List<string>();
            var end = Math.Min(_scanFsms.Count, _scanIndex + FsmsPerFrame);
            for (; _scanIndex < end; _scanIndex++) {
                ScanFsm(_scanFsms[_scanIndex], hero, reads);
            }

            FrameCost.Probe("Rooms.ScanFsms", probeBatch);

            if (_scanIndex < _scanFsms.Count) {
                return;
            }
        } catch (Exception e) {
            Log.Warn($"Sala {_scene}: no se pudieron buscar las FSM que dependen del mundo: {e.GetType().Name}: {e.Message}");
        }

        _scanStage = 0;
        _scanFsms = null;
    }

    private static IReadOnlyList<T> All<T>() where T : Component => RoomIndex.All<T>();

    /// <summary>
    /// De la sala (no de lo que sigue entre salas ni de la copia que dibuja a un compañero). Las salas de Silksong se cargan
    /// de paquetes de recursos y no tienen número de compilación: se mira el nombre de su escena.
    /// </summary>
    private static bool InGameScene(Component component) {
        if (component == null) {
            return false;
        }

        var scene = component.gameObject.scene;
        return scene.IsValid() && scene.name != "DontDestroyOnLoad" && scene.name != "HideAndDontSave" &&
               !Coop.IsMirrorCopy(component.transform);
    }

    /// <summary>
    /// Un tipo de componente por frame: cada búsqueda recorre todos los objetos de la sala (también los apagados) y las
    /// ocho juntas eran 20 ms de tirón al entrar en una sala.
    /// </summary>
    /// <returns>true cuando ya se buscaron todos.</returns>
    private bool ScanTogglesStep() {
        var data = PlayerData.instance;
        if (data == null) {
            return true;
        }

        switch (_toggleStep++) {
            case 0: {
                foreach (var c in All<DeactivateIfPlayerdataTrue>()) {
                    if (c == null) {
                        continue;
                    }

                    var field = Get<string>(c, "boolName");
                    var target = Or(Get<GameObject>(c, "objectToDeactivate"), c.gameObject);
                    AddBoolToggle(c, field, target, value => !value);
                }
                return false;
            }
            case 1: {
                foreach (var c in All<DeactivateIfPlayerdataFalse>()) {
                    if (c == null) {
                        continue;
                    }

                    var field = Get<string>(c, "boolName");
                    var target = Or(Get<GameObject>(c, "objectToDeactivate"), c.gameObject);
                    AddBoolToggle(c, field, target, value => value);
                }
                return false;
            }
            case 2: {
                foreach (var c in All<DeactivateIfPlayerdataFalseDelayed>()) {
                    if (c == null) {
                        continue;
                    }

                    AddBoolToggle(c, Get<string>(c, "boolName"), c.gameObject, value => value);
                }
                return false;
            }
            case 3: {
                foreach (var c in All<ActivateIfPlayerdataTrue>()) {
                    if (c == null) {
                        continue;
                    }

                    var field = Get<string>(c, "boolName");
                    var other = Get<GameObject>(c, "objectToActivate");
                    var component = c;
                    if (!InGameScene(c) || !IsWorldField(field)) {
                        continue;
                    }

                    // Solo enciende: con el dato a no, no hace nada (como el juego)
                    Add(field, new Toggle {
                        Component = c, Kind = nameof(ActivateIfPlayerdataTrue), Target = c.gameObject,
                        Want = () => PlayerData.instance.GetBool(field),
                        Wanted = data.GetBool(field),
                        Apply = want => {
                            if (!want) {
                                return;
                            }

                            component.gameObject.SetActive(true);
                            if (other != null) {
                                other.SetActive(true);
                            }
                        }
                    });
                }
                return false;
            }
            case 4: {
                foreach (var c in All<DeactivatePlayerDataTest>()) {
                    if (c == null) {
                        continue;
                    }

                    var test = Get<PlayerDataTest>(c, "test");
                    var go = c.gameObject;
                    AddTestToggle(c, test, null, go, () => !test.IsFulfilled, want => go.SetActive(want));
                }
                return false;
            }
            case 5: {
                foreach (var c in All<TestGameObjectActivator>()) {
                    if (c == null) {
                        continue;
                    }

                    var test = Get<PlayerDataTest>(c, "playerDataTest");
                    var quests = Get<QuestTest[]>(c, "questTests");
                    var component = c;
                    AddTestToggle(c, test, quests, Or(Get<GameObject>(c, "activateGameObject"), Get<GameObject>(c, "deactivateGameObject")),
                        () => (test == null || test.IsFulfilled) && AllFulfilled(quests),
                        _ => {
                            // Su propia evaluación (mira también la puerta de entrada y lo equipado); necesita el objeto encendido
                            if (component.isActiveAndEnabled) {
                                component.DoEvaluate();
                            }
                        });
                }
                return false;
            }
            case 6: {
                foreach (var c in All<PlayerDataTestResponse>()) {
                    if (c == null) {
                        continue;
                    }

                    var test = Get<PlayerDataTest>(c, "test");
                    var component = c;
                    AddTestToggle(c, test, null, c.gameObject, () => test.IsFulfilled, _ => {
                        if (component.isActiveAndEnabled) {
                            ResponseEvaluate?.Invoke(component, null);
                        }
                    });
                }
                return true;
            }
            default:
                return true;
        }
    }

    private void AddBoolToggle(MonoBehaviour component, string field, GameObject target, Func<bool, bool> wantFor) {
        if (!InGameScene(component) || !IsWorldField(field) || target == null) {
            return;
        }

        Add(field, new Toggle {
            Component = component, Kind = component.GetType().Name, Target = target,
            Want = () => wantFor(PlayerData.instance.GetBool(field)),
            Wanted = wantFor(PlayerData.instance.GetBool(field)),
            Apply = want => {
                // Los enemigos solo se encienden: su muerte va por la sincronía de enemigos
                if (!want && target.GetComponentInParent<HealthManager>(true) != null) {
                    return;
                }

                target.SetActive(want);
            }
        });
    }

    private void AddTestToggle(MonoBehaviour component, PlayerDataTest test, QuestTest[] quests, GameObject target,
        Func<bool> want, Action<bool> apply) {
        if (!InGameScene(component)) {
            return;
        }

        var fields = new List<string>();
        TestFields(test, fields);
        if (quests is { Length: > 0 }) {
            fields.Add(QuestField);
        }

        fields.RemoveAll(f => !IsWorldField(f));
        if (fields.Count == 0) {
            return;
        }

        bool wanted;
        try {
            wanted = want();
        } catch (Exception) {
            return;
        }

        var toggle = new Toggle {
            Component = component, Kind = component.GetType().Name, Target = target, Want = want, Wanted = wanted, Apply = apply
        };
        foreach (var field in fields) {
            Add(field, toggle);
        }
    }

    private void Add(string field, Toggle toggle) {
        if (!_toggles.TryGetValue(field, out var list)) {
            _toggles[field] = list = new List<Toggle>();
        }

        if (!list.Contains(toggle)) {
            list.Add(toggle);
        }
    }

    private static bool AllFulfilled(QuestTest[] quests) {
        if (quests == null) {
            return true;
        }

        foreach (var quest in quests) {
            if (!quest.IsFulfilled) {
                return false;
            }
        }

        return true;
    }

    /// <summary>Los nombres de los datos que mira una prueba de PlayerData (sus grupos y sus pruebas).</summary>
    private static void TestFields(PlayerDataTest test, List<string> into) {
        if (test == null) {
            return;
        }

        if (Get<object>(test, "TestGroups") is not IEnumerable groups) {
            return;
        }

        foreach (var group in groups) {
            if (group == null || Get<object>(group, "Tests") is not IEnumerable tests) {
                continue;
            }

            foreach (var item in tests) {
                if (item != null && Get<string>(item, "FieldName") is { Length: > 0 } name && !into.Contains(name)) {
                    into.Add(name);
                }
            }
        }
    }

    /// <summary>Solo los datos del mundo: los del personaje no llegan de otro PC.</summary>
    private static bool IsWorldField(string field) =>
        !string.IsNullOrEmpty(field) && (field == QuestField || !CharacterData.IsCharacterField(field));

    // ---- FSM ----

    /// <summary>
    /// Acciones que no se repiten al volver a empezar una FSM: crean o sueltan objetos, cambian datos o misiones, avisan a
    /// otros objetos, hablan, suenan, mueven la cámara o a Hornet, guardan o cambian de sala.
    /// </summary>
    private static readonly string[] NotOnRecheck = {
        "Spawn", "Create", "Instantiate", "SetPlayerData", "IncrementPlayerData", "DecrementPlayerData", "PlayerDataIntAdd",
        "SendEvent", "SendMessage", "Broadcast", "CallMethod", "Audio", "Music", "Camera", "Hero", "Relinquish",
        "Scene", "Battle", "Save", "Fsm", "BeginQuest", "EndQuest", "IncrementQuest", "QuestConsume", "Collect", "Dialogue",
        "Talk", "Convo", "Prompt", "Achievement", "Award", "Give", "Take"
    };

    private void ScanFsm(PlayMakerFSM fsm, HeroController hero, List<string> reads) {
        // Entre frames la FSM puede haberse destruido
        if (fsm == null || fsm.Fsm == null || !InGameScene(fsm) || hero != null && fsm.transform.IsChildOf(hero.transform) ||
            fsm.GetComponentInParent<HealthManager>(true) != null) {
            // Los enemigos y lo suyo van por la sincronía de enemigos
            return;
        }

        reads.Clear();
        if (!ReadStart(fsm, reads) && !ReadTollMachine(fsm, reads)) {
            return;
        }

        foreach (var field in reads) {
            if (!IsWorldField(field)) {
                continue;
            }

            if (!_startReaders.TryGetValue(field, out var list)) {
                _startReaders[field] = list = new List<PlayMakerFSM>();
            }

            if (!list.Contains(fsm)) {
                list.Add(fsm);
            }
        }
    }

    /// <summary>
    /// Máquina de peaje que guarda en un dato del mundo (FSM «Unlock Behaviour» con «Unlocked PD Bool», la de los tubos de la
    /// Ciudadela). <see cref="ReadStart"/> no la toma porque abierta llama al método del tubo; sin esto, en el compañero
    /// seguía cerrada y se podía volver a pagar. Al cambiar el dato se abre con su animación (o como al cargar la sala).
    /// </summary>
    private static bool ReadTollMachine(PlayMakerFSM fsm, List<string> reads) {
        if (TollMachineOpening(fsm) == null) {
            return false;
        }

        var variable = fsm.FsmVariables.FindFsmString("Unlocked PD Bool") ?? fsm.FsmVariables.FindFsmString("Pickup PlayerData Bool");
        if (variable?.Value is not { Length: > 0 } field) {
            return false;
        }

        reads.Add(field);
        return true;
    }

    /// <summary>
    /// El estado con el que se abre una máquina de peaje («Unlock Behaviour»): «Retract Animation» en las de los tubos de la
    /// Ciudadela y «Sequence Animation» en las de las estaciones de Bellway («Pickup PlayerData Bool», como
    /// «UnlockedDocksStation»: sube el mapa, abre el suelo y deja llamar a la Bestia Campana). null si no es una.
    /// </summary>
    private static string TollMachineOpening(PlayMakerFSM fsm) {
        if (fsm.FsmName != "Unlock Behaviour") {
            return null;
        }

        if (fsm.Fsm.GetState("Retract Animation") != null) {
            return "Retract Animation";
        }

        return fsm.Fsm.GetState("Sequence Animation") != null && fsm.FsmVariables.FindFsmString("Pickup PlayerData Bool") != null
            ? "Sequence Animation"
            : null;
    }

    /// <summary>
    /// Datos que la FSM lee al empezar: en los estados a los que llega sola desde el inicial (con "FINISHED" o con lo que
    /// deciden sus propias acciones), hasta un estado que espera algo de fuera. Devuelve si en ese camino solo enseña,
    /// esconde o anima (nada de <see cref="NotOnRecheck"/>).
    /// </summary>
    private static bool ReadStart(PlayMakerFSM fsm, List<string> reads) {
        var start = fsm.Fsm.GetState(fsm.Fsm.StartState);
        if (start == null) {
            return false;
        }

        var visited = new HashSet<FsmState> { start };
        var queue = new Queue<FsmState>();
        queue.Enqueue(start);
        while (queue.Count > 0 && visited.Count <= MaxStartStates) {
            var state = queue.Dequeue();
            var waits = false;
            foreach (var action in state.Actions) {
                if (action == null) {
                    continue;
                }

                var type = action.GetType();
                var name = type.Name;
                waits |= name.StartsWith("Trigger", StringComparison.Ordinal) ||
                         name.StartsWith("ListenFor", StringComparison.Ordinal) ||
                         name.StartsWith("CheckCollision", StringComparison.Ordinal) ||
                         name.StartsWith("CheckAlertRange", StringComparison.Ordinal);
                if (IsQuestRead(type)) {
                    reads.Add(QuestField);
                    continue;
                }

                foreach (var part in NotOnRecheck) {
                    if (name.IndexOf(part, StringComparison.Ordinal) >= 0) {
                        return false;
                    }
                }

                foreach (var field in PlayerDataReads(action)) {
                    reads.Add(field);
                }
            }

            if (waits) {
                continue;
            }

            foreach (var transition in state.Transitions) {
                var next = fsm.Fsm.GetState(transition.ToState);
                if (next == null || visited.Contains(next) ||
                    transition.EventName != "FINISHED" && !FiresEvent(state, transition.EventName)) {
                    continue;
                }

                visited.Add(next);
                queue.Enqueue(next);
            }
        }

        return reads.Count > 0;
    }

    /// <summary>Acciones de misión que solo miran (comprobar, leer, ¿se puede empezar o acabar?).</summary>
    private static bool IsQuestRead(Type type) {
        var name = type.Name;
        if (!name.StartsWith("Check", StringComparison.Ordinal) && !name.StartsWith("Get", StringComparison.Ordinal) &&
            !name.StartsWith("Can", StringComparison.Ordinal) && !name.StartsWith("Evaluate", StringComparison.Ordinal)) {
            return false;
        }

        return name.IndexOf("Quest", StringComparison.Ordinal) >= 0;
    }

    private static bool FiresEvent(FsmState state, string eventName) {
        foreach (var action in state.Actions) {
            if (action == null) {
                continue;
            }

            foreach (var field in action.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance)) {
                if (field.FieldType == typeof(FsmEvent) && field.GetValue(action) is FsmEvent fsmEvent &&
                    fsmEvent.Name == eventName) {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Nombres de datos de la partida que lee una acción (las que comparan o leen, no las que cambian).</summary>
    private static IEnumerable<string> PlayerDataReads(FsmStateAction action) {
        foreach (var field in ReadFieldsOf(action.GetType())) {
            switch (field.GetValue(action)) {
                case FsmString { Value: { Length: > 0 } name }:
                    yield return name;
                    break;
                case string { Length: > 0 } plain:
                    yield return plain;
                    break;
                case FsmString[] names:
                    foreach (var item in names) {
                        if (item?.Value is { Length: > 0 } value) {
                            yield return value;
                        }
                    }

                    break;
            }
        }
    }

    private static FieldInfo[] ReadFieldsOf(Type type) {
        if (ReadFields.TryGetValue(type, out var fields)) {
            return fields;
        }

        var name = type.Name;
        var reads = name.Contains("PlayerData") && !name.StartsWith("Set", StringComparison.Ordinal) &&
                    !name.StartsWith("Increment", StringComparison.Ordinal) &&
                    !name.StartsWith("Decrement", StringComparison.Ordinal) && !name.EndsWith("Add", StringComparison.Ordinal);
        fields = reads
            ? Array.FindAll(type.GetFields(BindingFlags.Public | BindingFlags.Instance),
                f => f.FieldType == typeof(FsmString) || f.FieldType == typeof(string) || f.FieldType == typeof(FsmString[]))
            : Array.Empty<FieldInfo>();
        ReadFields[type] = fields;
        return fields;
    }

    // ---- Comunes ----

    /// <summary>Si el objeto es de un personaje con el que se habla (él, uno de sus padres o un hijo).</summary>
    private static bool IsNpcObject(GameObject go) =>
        go != null && (go.GetComponentInParent<NPCControlBase>(true) != null || go.GetComponentInChildren<NPCControlBase>(true) != null);

    private static GameObject Or(GameObject first, GameObject second) => first != null ? first : second;

    /// <summary>Lee un campo (público o privado) por su nombre; null si el juego lo cambió de nombre (se avisa una vez).</summary>
    private static T Get<T>(object owner, string name) where T : class {
        if (owner == null) {
            return null;
        }

        var key = (owner.GetType(), name);
        if (!FieldCache.TryGetValue(key, out var field)) {
            field = AccessTools.Field(key.Item1, name);
            FieldCache[key] = field;
            if (field == null && !_warnedReflection) {
                _warnedReflection = true;
                Log.Warn($"Sala: {key.Item1.Name} no tiene el campo {name}; lo que depende de él no se vuelve a mirar");
            }
        }

        return field?.GetValue(owner) as T;
    }

    /// <summary>Qué datos del mundo vigila la sala actual y qué depende de cada uno (diagnóstico).</summary>
    public string Describe() {
        var parts = new List<string>();
        foreach (var pair in _toggles) {
            var names = new List<string>();
            foreach (var toggle in pair.Value) {
                if (toggle.Component != null) {
                    names.Add($"{toggle.Component.name}/{toggle.Kind}={(toggle.Wanted ? "on" : "off")}");
                }
            }

            parts.Add($"{pair.Key}: {string.Join(", ", names)}");
        }

        foreach (var pair in _startReaders) {
            var names = new List<string>();
            foreach (var fsm in pair.Value) {
                if (fsm != null) {
                    names.Add($"{fsm.gameObject.name}/{fsm.FsmName}");
                }
            }

            parts.Add($"{pair.Key} (FSM): {string.Join(", ", names)}");
        }

        var talk = InConversation() ? "en conversación" : "con control";
        var since = _conversationStart >= 0f ? $" desde {_conversationStart:0.0} s" : string.Empty;
        return $"sala {_scene}, {_toggles.Count} datos con objetos, {_startReaders.Count} con FSM, {_rechecked} vueltas a mirar, " +
               $"{talk}{since}, {_beforeRemote.Count} leídos como antes\n" +
               string.Join("\n", parts);
    }
}
