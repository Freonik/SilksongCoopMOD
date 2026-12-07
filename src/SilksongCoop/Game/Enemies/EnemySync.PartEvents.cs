using System;
using HarmonyLib;
using HutongGames.PlayMaker;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Piezas que un enemigo crea colgadas de sí mismo y que manejan su propia FSM: las púas del flotador de púas
/// («Spine Floater Spine»). En la marioneta su FSM sigue encendida (<see cref="LocalOnPuppetObjects"/>): aparecen, vuelan,
/// hieren a la Hornet de cada PC y se rompen con su aguja (y sueltan la pieza de la misión de la capa). Lo único que les
/// falta es el aviso de su enemigo: la FSM del flotador manda «ANTIC» a su hijo «Spines» antes de disparar, y en la
/// marioneta esa FSM está apagada. Aquí el dueño pasa ese aviso, y la marioneta se lo da a las púas que cuelgan de la
/// misma pieza.
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Un evento que la FSM del dueño mandó a una pieza suya con FSM propias en la marioneta.</summary>
    public const MessageType PartEventMessage = (MessageType) 129;

    /// <summary>Una de esas piezas se rompió de un golpe en un PC (la púa que rompe la aguja): en los demás se rompe también.</summary>
    public const MessageType LocalBreakMessage = (MessageType) 130;

    /// <summary>Distancia más lejos a la que se busca la misma pieza en otro PC (cada copia vuela con su física).</summary>
    private const float LocalBreakRadius = 3f;

    /// <summary>Estados de la púa en los que se puede romper (volando, clavada o temblando antes de caer).</summary>
    private static readonly string[] BreakableStates = { "Fire", "Thunk", "Break Antic" };

    private const int MaxPartEventBytes = 64;

    /// <summary>
    /// Objetos (por el comienzo de su nombre) que cuelgan de un enemigo con su propia FSM y la siguen corriendo en la
    /// marioneta. No cuentan como partes, daño ni objetos sueltos del enemigo: cada PC tiene los suyos y su número cambia.
    /// </summary>
    private static readonly string[] LocalOnPuppetObjects = { "Spine Floater Spine" };

    /// <summary>Se está repitiendo aquí un evento de pieza de otro PC: no se vuelve a avisar.</summary>
    private static bool _applyingPartEvent;

    private int _partEventsSent;
    private int _partEventsApplied;

    private static bool IsLocalObjectName(string name) {
        foreach (var prefix in LocalOnPuppetObjects) {
            if (name.StartsWith(prefix, StringComparison.Ordinal)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>Si <paramref name="t"/> es (o cuelga de) uno de <see cref="LocalOnPuppetObjects"/>, sin pasar de <paramref name="root"/>.</summary>
    private static bool InLocalObject(Transform t, Transform root = null) {
        for (var node = t; node != null && node != root; node = node.parent) {
            if (IsLocalObjectName(node.name)) {
                return true;
            }
        }

        return false;
    }

    private static bool HasLocalFsms(GameObject go, bool children) {
        var fsms = children ? go.GetComponentsInChildren<PlayMakerFSM>(true) : go.GetComponents<PlayMakerFSM>();
        foreach (var fsm in fsms) {
            if (fsm != null && IsLocalOnPuppet(fsm)) {
                return true;
            }
        }

        return false;
    }

    private static void InstallPartEvents(Harmony harmony) {
        var send = AccessTools.Method(typeof(Fsm), nameof(Fsm.Event), new[] { typeof(FsmEventTarget), typeof(FsmEvent) });
        Patch(harmony, send, nameof(PartEventPrefix), null, "Fsm.Event (avisos a las púas de los enemigos)");
    }

    private static void PartEventPrefix(Fsm __instance, FsmEventTarget eventTarget, FsmEvent fsmEvent) {
        // La aguja rompe una púa (su FSM se manda «SMASH» a sí misma): se avisa para romperla también en los demás PC
        if (fsmEvent != null && fsmEvent.Name == "SMASH" && !_applyingPartEvent &&
            (eventTarget == null || eventTarget.target == FsmEventTarget.EventTarget.Self)) {
            var current = _current;
            if (current != null && current._session != null && current._scanned) {
                try {
                    current.NoteLocalBreak(__instance);
                } catch (Exception e) {
                    Log.Warn($"Púa rota: {e.Message}");
                }
            }

            return;
        }

        if (eventTarget == null || eventTarget.target != FsmEventTarget.EventTarget.GameObject || fsmEvent == null ||
            _applyingPartEvent) {
            return;
        }

        var sync = _current;
        if (sync == null || sync._session == null || !sync._scanned) {
            return;
        }

        try {
            sync.NotePartEvent(__instance, eventTarget, fsmEvent);
        } catch (Exception e) {
            Log.Warn($"Aviso a una pieza de un enemigo: {e.Message}");
        }
    }

    private void NotePartEvent(Fsm fsm, FsmEventTarget eventTarget, FsmEvent fsmEvent) {
        var enemy = EnemyOfFsm(fsm);
        if (enemy == null || enemy.Puppet || enemy.Root == null || enemy.Controller != _session.LocalId) {
            return;
        }

        var sender = fsm.Owner as Component;
        if (sender != null && InLocalObject(sender.transform, enemy.Transform)) {
            return;
        }

        var target = fsm.GetOwnerDefaultTarget(eventTarget.gameObject);
        if (target == null || target == enemy.Root) {
            return;
        }

        var children = eventTarget.sendToChildren != null && eventTarget.sendToChildren.Value;
        var index = enemy.Parts.IndexOf(target.transform);
        var name = fsmEvent.Name;
        if (index < 0 || index >= byte.MaxValue || string.IsNullOrEmpty(name) || name.Length > MaxPartEventBytes ||
            !HasLocalFsms(target, children)) {
            return;
        }

        var writer = _session.Begin(PartEventMessage);
        writer.WriteUShort(_sceneHash);
        writer.WriteUInt(enemy.Id);
        writer.WriteByte((byte) index);
        writer.WriteString(target.name.Length > MaxPartEventBytes ? target.name.Substring(0, MaxPartEventBytes) : target.name);
        writer.WriteString(name);
        writer.WriteByte((byte) (children ? 1 : 0));
        _session.End();
        _partEventsSent++;
    }

    private void OnPartEvent(SessionPlayer from, PacketReader reader) {
        var sceneHash = reader.ReadUShort();
        var id = reader.ReadUInt();
        var index = reader.ReadByte();
        var partName = reader.ReadString(MaxPartEventBytes * 4);
        var eventName = reader.ReadString(MaxPartEventBytes * 4);
        var children = (reader.ReadByte() & 1) != 0;
        if (!InMyScene(from, sceneHash) || eventName.Length == 0 || eventName.Length > MaxPartEventBytes ||
            !_enemies.TryGetValue(id, out var enemy) || !enemy.Puppet || enemy.Controller != from.Id || enemy.Root == null) {
            return;
        }

        // La pieza por su número; si no coincide el nombre (otro orden en este PC), por su nombre
        Transform part = index < enemy.Parts.Count ? enemy.Parts[index] : null;
        if (part == null || !NameMatches(part.name, partName)) {
            part = enemy.Parts.Find(p => p != null && NameMatches(p.name, partName));
        }

        if (part == null) {
            return;
        }

        var fsms = children ? part.GetComponentsInChildren<PlayMakerFSM>(false) : part.GetComponents<PlayMakerFSM>();
        _applyingPartEvent = true;
        try {
            foreach (var fsm in fsms) {
                if (fsm != null && fsm.enabled && IsLocalOnPuppet(fsm)) {
                    fsm.SendEvent(eventName);
                    _partEventsApplied++;
                }
            }
        } finally {
            _applyingPartEvent = false;
        }
    }

    private void NoteLocalBreak(Fsm fsm) {
        var owner = fsm.GameObject;
        if (owner == null || !IsLocalObjectName(owner.name) || Array.IndexOf(BreakableStates, fsm.ActiveStateName) < 0) {
            return;
        }

        var at = owner.transform.position;
        var writer = _session.Begin(LocalBreakMessage);
        writer.WriteUShort(_sceneHash);
        writer.WriteFloat(at.x);
        writer.WriteFloat(at.y);
        _session.End();
        _localBreaksSent++;
    }

    private void OnLocalBreak(SessionPlayer from, PacketReader reader) {
        var sceneHash = reader.ReadUShort();
        var x = reader.ReadFloat();
        var y = reader.ReadFloat();
        if (!InMyScene(from, sceneHash) || float.IsNaN(x) || float.IsNaN(y) || Math.Abs(x) > 100000f || Math.Abs(y) > 100000f) {
            return;
        }

        // Las púas sueltas cuelgan de la raíz de la sala (su FSM las suelta al disparar): la más cerca de ese punto
        var at = new Vector2(x, y);
        PlayMakerFSM best = null;
        var bestDistance = LocalBreakRadius;
        for (var i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++) {
            var scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
            if (!scene.isLoaded) {
                continue;
            }

            foreach (var root in scene.GetRootGameObjects()) {
                if (root == null || !root.activeInHierarchy || !IsLocalObjectName(root.name)) {
                    continue;
                }

                foreach (var fsm in root.GetComponents<PlayMakerFSM>()) {
                    if (fsm == null || !fsm.enabled || Array.IndexOf(BreakableStates, fsm.ActiveStateName) < 0) {
                        continue;
                    }

                    var distance = Vector2.Distance(at, root.transform.position);
                    if (distance < bestDistance) {
                        best = fsm;
                        bestDistance = distance;
                    }
                }
            }
        }

        if (best == null) {
            return;
        }

        // «Break» y no «SMASH»: se rompe sin soltar otra pieza de la misión (la suelta solo quien la rompió)
        _applyingPartEvent = true;
        try {
            best.SetState("Break");
            _localBreaksApplied++;
        } finally {
            _applyingPartEvent = false;
        }
    }

    private int _localBreaksSent;
    private int _localBreaksApplied;

    private static bool NameMatches(string name, string sent) =>
        name == sent || sent.Length == MaxPartEventBytes && name.StartsWith(sent, StringComparison.Ordinal);

    /// <summary>Estado de la FSM del flotador que repone las púas tras una tanda.</summary>
    private const string RestockState = "Restock Antic";

    /// <summary>Estado de la FSM del flotador que avisa a sus púas y dispara.</summary>
    private const string VolleyState = "Antic";

    /// <summary>Estado de una púa lista para disparar (colgada del flotador).</summary>
    private const string ReadySpineState = "Idle";

    /// <summary>
    /// Al tomar un enemigo sin traspaso (quien lo movía se fue a mitad de una tanda), el flotador de púas seguía aquí en
    /// «Idle», porque su FSM estaba apagada en la marioneta. Según sus púas, se sigue como haría su FSM:
    /// <list type="bullet">
    /// <item>con alguna lista, nada;</item>
    /// <item>con púas colgando pero ya avisadas (la tanda iba a salir), se repite el aviso y la tanda sale;</item>
    /// <item>sin ninguna (las disparó la marioneta), las repone.</item>
    /// </list>
    /// Reponer con púas ya avisadas daba púas de más.
    /// </summary>
    private static void ContinueSpineVolley(Enemy enemy) {
        if (enemy.Root == null) {
            return;
        }

        PlayMakerFSM control = null;
        var ready = 0;
        var warned = 0;
        var states = new System.Text.StringBuilder();
        foreach (var fsm in enemy.Root.GetComponentsInChildren<PlayMakerFSM>(false)) {
            if (fsm == null) {
                continue;
            }

            if (InLocalObject(fsm.transform, enemy.Root.transform)) {
                var state = fsm.ActiveStateName;
                states.Append(states.Length > 0 ? "," : string.Empty).Append(state);
                if (state == ReadySpineState) {
                    ready++;
                } else if (Array.IndexOf(BreakableStates, state) < 0 && state != "Break") {
                    warned++;
                }

                continue;
            }

            if (control == null && fsm.gameObject == enemy.Root && fsm.Fsm.GetState(RestockState) != null &&
                fsm.ActiveStateName is "Idle" or "Peaceful") {
                control = fsm;
            }
        }

        if (control == null || ready > 0) {
            return;
        }

        var target = warned > 0 ? VolleyState : RestockState;
        try {
            control.SetState(target);
            Log.Info($"{enemy.Path}: tomado a mitad de una tanda (púas: {(states.Length > 0 ? states.ToString() : "ninguna")}); sigue en {target}");
        } catch (Exception e) {
            Log.Warn($"{enemy.Path}: no se pudo seguir su tanda en {target} ({e.Message})");
        }
    }
}
