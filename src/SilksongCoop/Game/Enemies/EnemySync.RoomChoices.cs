using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// FSM de la sala que eligen al azar entre hijos con enemigos. El «Wave Spawner» de Cog_05 enciende al cargar una de seis
/// oleadas con <c>GetRandomChild</c>; el «Acolyte Control» de Library_01 saca de «Return» 4 o 5 acólitos al azar, uno
/// tras otro (los enciende y los deja en la raíz de la sala). Cada PC tiraba sus dados: en uno salía un grupo y en otro
/// otro, y en el compañero los enemigos que movía el otro PC quedaban apagados mientras se veían otros quietos.
/// Manda las elecciones del dueño de la sala, por orden (la primera, la segunda…) y con cuántas hizo: las avisa (y las
/// repite cada tanto, para quien llega después) y los demás las toman al elegir si ya les llegaron, o cambian de sitio y
/// de encendido lo que eligieron ellos si les llegan después. Si aquí salieron más o menos, se quitan o se añaden.
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Delante del aviso de una elección, en un evento de registro: «#rc:clave:orden/total:hijo».</summary>
    private const string ChoiceMark = "#rc:";

    /// <summary>Cada cuánto repite el dueño de la sala sus elecciones mientras hay compañeros en ella.</summary>
    private const float ChoiceResendSeconds = 3f;

    /// <summary>
    /// Espera antes de avisar una elección: un bucle de la FSM elige varias seguidas, y así el total que se avisa es el
    /// final y los demás no quitan lo que aún iba a salir.
    /// </summary>
    private const float ChoiceSettleSeconds = 0.5f;

    /// <summary>Una elección del dueño que llegó antes de elegir aquí vale solo un rato (luego llega repetida).</summary>
    private const float PendingChoiceSeconds = 6f;

    /// <summary>Elecciones guardadas como mucho (las de salas ya descargadas se borran).</summary>
    private const int MaxRoomChoices = 64;

    /// <summary>Elecciones seguidas de un mismo estado, como mucho, en un aviso que llega.</summary>
    private const int MaxChoicesInGroup = 32;

    /// <summary>Una elección al azar de una FSM de la sala, en este PC.</summary>
    private sealed class RoomChoice {
        public string Scene;
        public uint Group;
        public int Index;
        public Fsm Fsm;
        public string State;
        public GetRandomChild Action;
        public GameObject Chosen;

        /// <summary>Si el elegido estaba encendido antes de elegirlo (para devolverlo si aquí salió de más).</summary>
        public bool WasActive;

        public float At;
        public bool Sent;
    }

    /// <summary>Las elecciones de un mismo estado de una FSM en esta carga de la sala.</summary>
    private sealed class ChoiceGroup {
        public GameObject Parent;
        public int Count;

        /// <summary>Los hijos del padre antes de la primera elección, en su orden (el que deja el dueño en lo que no sale).</summary>
        public List<GameObject> Original;

        /// <summary>Entre quiénes elige, si no son los hijos del padre (la lista de un <c>ActivateRandomChild</c>).</summary>
        public Transform[] Candidates;

        /// <summary>Solo enciende uno (y apaga los demás): al cambiar la elección no se mueve nada de sitio.</summary>
        public bool ActivationOnly;
    }

    private sealed class PendingChoice {
        public string Name;
        public float At;
    }

    private readonly Dictionary<uint, RoomChoice> _roomChoices = new();
    private readonly Dictionary<uint, ChoiceGroup> _choiceGroups = new();

    /// <summary>Elecciones del dueño que llegaron antes de que esta FSM eligiera aquí.</summary>
    private readonly Dictionary<uint, PendingChoice> _pendingChoices = new();

    private readonly HashSet<uint> _choiceWarned = new();
    private readonly List<uint> _staleChoices = new();
    private float _nextChoiceResend;
    private int _choicesSent;
    private int _choicesApplied;

    private static void InstallRoomChoices(Harmony harmony) {
        var enter = AccessTools.Method(typeof(GetRandomChild), nameof(GetRandomChild.OnEnter));
        if (enter == null) {
            Log.Warn("No se encontró GetRandomChild.OnEnter: lo que una sala elige al azar (oleadas) puede salir distinto en cada PC");
            return;
        }

        harmony.Patch(enter, prefix: new HarmonyMethod(typeof(EnemySync), nameof(RoomChoicePrefix)),
            postfix: new HarmonyMethod(typeof(EnemySync), nameof(RoomChoicePostfix)));
        InstallRandomChild(harmony);
    }

    /// <summary>La clave de la elección número <paramref name="index"/> de un grupo, igual en todos los PC.</summary>
    private static uint ChoiceKey(uint group, int index) => group ^ unchecked((uint)(index + 1) * 2654435761u);

    /// <summary>Si ya llegó la elección del dueño de la sala, se toma esa en vez de tirar los dados.</summary>
    private static bool RoomChoicePrefix(GetRandomChild __instance) {
        var sync = _current;
        if (sync == null || sync._pendingChoices.Count == 0) {
            return true;
        }

        try {
            if (!sync.IsRoomChoice(__instance, out var groupKey, out var parent)) {
                return true;
            }

            var group = sync.GroupOf(groupKey, parent);
            var key = ChoiceKey(groupKey, group.Count);
            if (!sync._pendingChoices.TryGetValue(key, out var pending)) {
                return true;
            }

            sync._pendingChoices.Remove(key);
            var chosen = Time.unscaledTime - pending.At <= PendingChoiceSeconds ? parent.transform.Find(pending.Name) : null;
            if (chosen == null) {
                return true;
            }

            sync._choicesApplied++;
            Log.Info($"{parent.name}: sale {pending.Name} (la {group.Count + 1}.ª), como en el PC del dueño de la sala");
            __instance.storeResult.Value = chosen.gameObject;
            __instance.Finish();
            return false;
        } catch (Exception e) {
            Log.Warn($"Elección de la sala: {e.Message}");
            return true;
        }
    }

    /// <summary>Apunta lo que salió (en el dueño, para avisarlo; en los demás, para cambiarlo si llega otra cosa).</summary>
    private static void RoomChoicePostfix(GetRandomChild __instance) {
        var sync = _current;
        if (sync == null) {
            return;
        }

        try {
            var chosen = __instance.storeResult?.Value;
            if (chosen == null || !sync.IsRoomChoice(__instance, out var groupKey, out var parent)) {
                return;
            }

            if (sync._roomChoices.Count >= MaxRoomChoices) {
                sync.PruneRoomChoices();
                if (sync._roomChoices.Count >= MaxRoomChoices) {
                    return;
                }
            }

            var group = sync.GroupOf(groupKey, parent);
            sync._roomChoices[ChoiceKey(groupKey, group.Count)] = new RoomChoice {
                Scene = parent.scene.name, Group = groupKey, Index = group.Count, Fsm = __instance.Fsm,
                State = __instance.Fsm.ActiveStateName, Action = __instance, Chosen = chosen, WasActive = chosen.activeSelf,
                At = Time.unscaledTime
            };
            group.Count++;
        } catch (Exception e) {
            Log.Warn($"Apuntar la elección de la sala: {e.Message}");
        }
    }

    /// <summary>
    /// Una elección de una FSM de la sala (no de un enemigo ni de un director) entre hijos que llevan enemigos. La clave
    /// del grupo sale de la ruta de la FSM y su estado, igual en todos los PC.
    /// </summary>
    private bool IsRoomChoice(GetRandomChild action, out uint key, out GameObject parent) {
        key = 0;
        parent = null;
        var fsm = action.Fsm;
        var owner = fsm?.GameObject;
        if (owner == null || owner.GetComponentInParent<HealthManager>(true) != null || DirectorOf(fsm) != null) {
            return false;
        }

        parent = fsm.GetOwnerDefaultTarget(action.gameObject);
        if (parent == null || parent.GetComponentInChildren<HealthManager>(true) == null) {
            return false;
        }

        key = EnemyFrame.Hash(PathOf(owner.transform) + "/" + fsm.Name + "/" + fsm.ActiveStateName);
        return true;
    }

    /// <summary>El grupo de elecciones de esta carga de la sala: si el padre es otro objeto (la sala se volvió a cargar), empieza de cero.</summary>
    private ChoiceGroup GroupOf(uint groupKey, GameObject parent, Transform[] candidates = null, bool activationOnly = false) {
        if (_choiceGroups.TryGetValue(groupKey, out var group) && group.Parent == parent) {
            if (candidates != null) {
                group.Candidates = candidates;
            }

            return group;
        }

        _staleChoices.Clear();
        foreach (var pair in _roomChoices) {
            if (pair.Value.Group == groupKey) {
                _staleChoices.Add(pair.Key);
            }
        }

        foreach (var key in _staleChoices) {
            _roomChoices.Remove(key);
        }

        group = new ChoiceGroup {
            Parent = parent, Original = new List<GameObject>(), Candidates = candidates, ActivationOnly = activationOnly
        };
        foreach (Transform child in parent.transform) {
            group.Original.Add(child.gameObject);
        }

        _choiceGroups[groupKey] = group;
        return group;
    }

    /// <summary>En el dueño de la sala: avisa de sus elecciones nuevas y las repite cada tanto si hay compañeros.</summary>
    private void SendRoomChoices(float now) {
        if (_roomChoices.Count == 0 || !_session.IsLocalSceneOwner) {
            return;
        }

        var resend = now >= _nextChoiceResend;
        if (resend) {
            _nextChoiceResend = now + ChoiceResendSeconds;
            if (!PartnersHere()) {
                return;
            }
        }

        foreach (var choice in _roomChoices.Values) {
            if (choice.Scene != _scene || choice.Chosen == null || choice.Sent && !resend || now - choice.At < ChoiceSettleSeconds ||
                !_choiceGroups.TryGetValue(choice.Group, out var group)) {
                continue;
            }

            var text = ChoiceMark + choice.Group.ToString("x8") + ":" +
                       choice.Index.ToString(CultureInfo.InvariantCulture) + "/" +
                       group.Count.ToString(CultureInfo.InvariantCulture) + ":" + choice.Chosen.name;
            if (!choice.Sent) {
                choice.Sent = true;
                _choicesSent++;
                SendRoomEvent(EnemyFrame.RoomEventKind.Register, 0, string.Empty, text);
                continue;
            }

            // La repetición, sin llenar el registro
            _writeRoomEvent.SceneHash = _sceneHash;
            _writeRoomEvent.Kind = EnemyFrame.RoomEventKind.Register;
            _writeRoomEvent.FsmId = 0;
            _writeRoomEvent.FromState = string.Empty;
            _writeRoomEvent.Event = text;
            _writeRoomEvent.ActionIndex = 0;
            _writeRoomEvent.Write(_session.Begin(RoomEventMessage));
            _session.End();
        }
    }

    private bool PartnersHere() {
        foreach (var player in _session.Players) {
            if (!player.IsLocal && player.Scene == _scene) {
                return true;
            }
        }

        return false;
    }

    /// <summary>En los demás: una elección del dueño de la sala. False si el evento no es una elección.</summary>
    private bool ApplyRoomChoice(int from, string text) {
        if (!text.StartsWith(ChoiceMark, StringComparison.Ordinal)) {
            return false;
        }

        if (_session.IsLocalSceneOwner || !ParseRoomChoice(text, out var groupKey, out var index, out var total, out var name)) {
            return true;
        }

        var key = ChoiceKey(groupKey, index);
        if (!_choiceGroups.TryGetValue(groupKey, out var group) || group.Parent == null || StillChoosing(groupKey)) {
            // Aquí aún no eligió (o sigue eligiendo): elegirá esta
            RememberPendingChoice(key, name);
            return true;
        }

        var applied = _choicesApplied;
        TrimExtraChoices(group, groupKey, total, from);

        if (_roomChoices.TryGetValue(key, out var choice)) {
            SwapRoomChoice(group, choice, name, from);
        } else if (index == group.Count) {
            AddMissingChoice(group, groupKey, index, name, from);
        } else {
            RememberPendingChoice(key, name);
        }

        if (_choicesApplied != applied) {
            FixChoiceLayout(group);
        }

        return true;
    }

    private static bool ParseRoomChoice(string text, out uint groupKey, out int index, out int total, out string name) {
        groupKey = 0;
        index = total = 0;
        name = null;
        var body = text.Substring(ChoiceMark.Length);
        var first = body.IndexOf(':');
        var second = first < 0 ? -1 : body.IndexOf(':', first + 1);
        if (first != 8 || second < 0 || second == body.Length - 1 ||
            !uint.TryParse(body.Substring(0, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out groupKey)) {
            return false;
        }

        var counts = body.Substring(first + 1, second - first - 1).Split('/');
        if (counts.Length != 2 ||
            !int.TryParse(counts[0], NumberStyles.None, CultureInfo.InvariantCulture, out index) ||
            !int.TryParse(counts[1], NumberStyles.None, CultureInfo.InvariantCulture, out total) ||
            index >= total || total > MaxChoicesInGroup) {
            return false;
        }

        // Un nombre de hijo, no una ruta: con «/» Find bajaría a otros objetos
        name = body.Substring(second + 1);
        return name.IndexOf('/') < 0;
    }

    private void RememberPendingChoice(uint key, string name) {
        if (_pendingChoices.Count >= MaxRoomChoices) {
            var now = Time.unscaledTime;
            _staleChoices.Clear();
            foreach (var pair in _pendingChoices) {
                if (now - pair.Value.At > PendingChoiceSeconds) {
                    _staleChoices.Add(pair.Key);
                }
            }

            foreach (var stale in _staleChoices) {
                _pendingChoices.Remove(stale);
            }

            if (_pendingChoices.Count >= MaxRoomChoices) {
                return;
            }
        }

        _pendingChoices[key] = new PendingChoice { Name = name, At = Time.unscaledTime };
    }

    /// <summary>Si la FSM acaba de elegir (un bucle a medias), aún no se toca lo que salió.</summary>
    private bool StillChoosing(uint groupKey) {
        // Por tiempo y no por estado: el «Wave Spawner» de Cog_05 se queda esperando en el estado donde eligió
        var now = Time.unscaledTime;
        foreach (var choice in _roomChoices.Values) {
            if (choice.Group == groupKey && now - choice.At < ChoiceSettleSeconds) {
                return true;
            }
        }

        return false;
    }

    /// <summary>Aquí salieron más que en el dueño: las de más vuelven a su sitio y a como estaban.</summary>
    private void TrimExtraChoices(ChoiceGroup group, uint groupKey, int total, int from) {
        while (group.Count > total) {
            var key = ChoiceKey(groupKey, group.Count - 1);
            if (_roomChoices.TryGetValue(key, out var extra)) {
                _roomChoices.Remove(key);
                if (extra.Chosen != null) {
                    if (!group.ActivationOnly) {
                        extra.Chosen.transform.SetParent(group.Parent.transform, true);
                    }

                    extra.Chosen.SetActive(extra.WasActive);
                    Log.Info($"{group.Parent.name}: {extra.Chosen.name} no sale; en el PC del dueño de la sala (PC de {from}) salen {total}");
                }
            }

            group.Count--;
            _choicesApplied++;
        }
    }

    /// <summary>
    /// La elección número n del dueño fue otra: el elegido aquí y el del dueño cambian de sitio (padre) y de encendido. Si el
    /// del dueño ya había salido aquí en otra elección, solo se cambian los apuntes.
    /// </summary>
    private void SwapRoomChoice(ChoiceGroup group, RoomChoice choice, string name, int from) {
        if (choice.Chosen != null && choice.Chosen.name == name) {
            return;
        }

        var target = FindChoiceTarget(group, choice.Group, name, out var other);
        if (target == null) {
            if (_choiceWarned.Count < MaxRoomChoices && _choiceWarned.Add(ChoiceKey(choice.Group, choice.Index))) {
                Log.Warn($"{group.Parent.name}: el dueño de la sala (PC de {from}) eligió {Clip(name)}, que aquí no existe");
            }

            return;
        }

        var local = choice.Chosen;
        if (local != null) {
            ExchangePlaces(group, local, target);
        }

        if (other != null) {
            other.Chosen = local;
        }

        choice.Chosen = target;
        if (choice.Action != null) {
            choice.Action.storeResult.Value = target;
        }

        _choicesApplied++;
        Log.Info($"{group.Parent.name}: sale {name} en vez de {(local != null ? local.name : "nada")} (la {choice.Index + 1}.ª), como en el PC del dueño de la sala");
    }

    /// <summary>Aquí salieron menos que en el dueño: la que falta sale igual que la anterior (mismo sitio y encendido).</summary>
    private void AddMissingChoice(ChoiceGroup group, uint groupKey, int index, string name, int from) {
        if (index == 0 || !_roomChoices.TryGetValue(ChoiceKey(groupKey, index - 1), out var previous) ||
            previous.Chosen == null) {
            RememberPendingChoice(ChoiceKey(groupKey, index), name);
            return;
        }

        var target = FindCandidate(group, name);
        if (target == null) {
            if (_choiceWarned.Count < MaxRoomChoices && _choiceWarned.Add(ChoiceKey(groupKey, index))) {
                Log.Warn($"{group.Parent.name}: el dueño de la sala (PC de {from}) eligió {Clip(name)}, que aquí no existe");
            }

            return;
        }

        var wasActive = target.gameObject.activeSelf;
        target.gameObject.SetActive(previous.Chosen.activeSelf);
        if (!group.ActivationOnly) {
            target.SetParent(previous.Chosen.transform.parent, true);
        }
        _roomChoices[ChoiceKey(groupKey, index)] = new RoomChoice {
            Scene = previous.Scene, Group = groupKey, Index = index, Fsm = previous.Fsm, State = previous.State,
            Action = previous.Action, Chosen = target.gameObject, WasActive = wasActive, At = Time.unscaledTime, Sent = true
        };
        group.Count++;
        _choicesApplied++;
        Log.Info($"{group.Parent.name}: sale también {name} (la {index + 1}.ª), como en el PC del dueño de la sala (PC de {from})");
    }

    /// <summary>
    /// El elegido aquí y el del dueño cambian de encendido y, si alguno ya salió del padre, también de sitio: padre y
    /// puesto entre sus hermanos, porque la identidad de un enemigo sale de esa ruta.
    /// </summary>
    private static void ExchangePlaces(ChoiceGroup group, GameObject a, GameObject b) {
        var aActive = a.activeSelf;
        var bActive = b.activeSelf;
        if (aActive != bActive) {
            a.SetActive(bActive);
            b.SetActive(aActive);
        }

        if (group.ActivationOnly) {
            return;
        }

        var at = a.transform;
        var bt = b.transform;
        var aParent = at.parent;
        var bParent = bt.parent;
        var groupParent = group.Parent.transform;

        // Dentro del padre (oleadas de Cog_05) no se mueven: en el dueño tampoco
        if (aParent == groupParent && bParent == groupParent) {
            return;
        }

        var aIndex = at.GetSiblingIndex();
        var bIndex = bt.GetSiblingIndex();
        if (aParent == bParent) {
            var low = aIndex < bIndex ? at : bt;
            var high = aIndex < bIndex ? bt : at;
            var lowIndex = Math.Min(aIndex, bIndex);
            var highIndex = Math.Max(aIndex, bIndex);
            high.SetSiblingIndex(lowIndex);
            low.SetSiblingIndex(highIndex);
            return;
        }

        at.SetParent(bParent, true);
        bt.SetParent(aParent, true);
        at.SetSiblingIndex(bIndex);
        bt.SetSiblingIndex(aIndex);
    }

    /// <summary>
    /// Tras cambiar lo que salió: lo que queda en el padre vuelve al orden de antes (el del dueño, que solo quitó hijos) y
    /// los enemigos que cambiaron de ruta toman la identidad de esa ruta nueva, la misma que tienen en el dueño. Sin esto,
    /// el acólito que salía aquí por el dueño se quedaba quieto: los movimientos del dueño llegaban con otra identidad.
    /// </summary>
    private void FixChoiceLayout(ChoiceGroup group) {
        if (group.ActivationOnly) {
            return;
        }

        var parent = group.Parent.transform;
        var index = 0;
        foreach (var child in group.Original) {
            if (child != null && child.transform.parent == parent) {
                child.transform.SetSiblingIndex(index++);
            }
        }

        var moved = new List<Enemy>();
        foreach (var child in group.Original) {
            if (child == null) {
                continue;
            }

            foreach (var health in child.GetComponentsInChildren<HealthManager>(true)) {
                if (health == null || !_byHealth.TryGetValue(health, out var enemy) || enemy.Health != health) {
                    continue;
                }

                var path = PathOf(health.transform);
                if (path == enemy.Path) {
                    continue;
                }

                _enemies.Remove(enemy.Id);
                enemy.Path = path;
                moved.Add(enemy);
            }
        }

        foreach (var enemy in moved) {
            // Igual que al registrar: dos con la misma ruta se distinguen por orden
            var id = EnemyFrame.Hash(enemy.Path);
            while (_enemies.ContainsKey(id)) {
                id = EnemyFrame.Hash(enemy.Path + "#" + id);
            }

            enemy.Id = id;
            _enemies[id] = enemy;
        }

        if (moved.Count > 0) {
            _fsmOwners.Clear();
            Log.Info($"{group.Parent.name}: {moved.Count} enemigos con ruta nueva tras tomar lo que eligió el dueño de la sala");
        }
    }

    /// <summary>El hijo con ese nombre: aún dentro del padre o ya sacado por otra elección de este grupo.</summary>
    private GameObject FindChoiceTarget(ChoiceGroup group, uint groupKey, string name, out RoomChoice other) {
        other = null;
        var child = FindCandidate(group, name);
        foreach (var choice in _roomChoices.Values) {
            if (choice.Group == groupKey && choice.Chosen != null &&
                (child != null ? choice.Chosen == child.gameObject : choice.Chosen.name == name)) {
                other = choice;
                return choice.Chosen;
            }
        }

        return child != null ? child.gameObject : null;
    }

    /// <summary>El candidato con ese nombre: en la lista del componente o entre los hijos del padre.</summary>
    private static Transform FindCandidate(ChoiceGroup group, string name) {
        if (group.Candidates == null) {
            return group.Parent.transform.Find(name);
        }

        foreach (var candidate in group.Candidates) {
            if (candidate != null && candidate.name == name) {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>Quita las elecciones de FSM que ya no existen (salas descargadas).</summary>
    private void PruneRoomChoices() {
        _staleChoices.Clear();
        foreach (var pair in _roomChoices) {
            if (pair.Value.Chosen == null || pair.Value.Fsm != null && pair.Value.Fsm.GameObject == null) {
                _staleChoices.Add(pair.Key);
            }
        }

        foreach (var key in _staleChoices) {
            _roomChoices.Remove(key);
        }

        _staleChoices.Clear();
        foreach (var pair in _choiceGroups) {
            if (pair.Value.Parent == null) {
                _staleChoices.Add(pair.Key);
            }
        }

        foreach (var key in _staleChoices) {
            _choiceGroups.Remove(key);
        }
    }
}
