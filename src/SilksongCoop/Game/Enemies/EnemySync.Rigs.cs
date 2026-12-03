using System;
using System.Collections.Generic;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Jefes con armazón: la vida está en una pieza de un cuerpo que tiene su propio Animator y su FSM (la cabeza del Cuarto
/// Coro, <c>SG_head</c>, cuelga de <c>song_golem</c>, cuya FSM «Control» elige los ataques y cuyo Animator mueve el
/// esqueleto). Sin esto, en la marioneta solo se apagaba la cabeza y el cuerpo peleaba por su cuenta en cada PC.
/// <list type="bullet">
/// <item>Las FSM del armazón cuentan como del enemigo: se apagan en la marioneta, pasan en el traspaso y lo que hacen va
/// con el enemigo (sonidos, título, eventos a la sala).</item>
/// <item>El dueño manda dónde está el armazón, el estado de su Animator y el clip de cada pieza tk2d; la marioneta los
/// pone igual.</item>
/// <item>Al morir en la marioneta se encienden sus FSM: la muerte del cuerpo (hundirse, explotar) corre en cada PC.</item>
/// </list>
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Hasta cuántos padres arriba se busca el armazón.</summary>
    private const int MaxRigDepth = 8;

    /// <summary>Con el Animator en otro estado que el del dueño más de esto, se corrige aunque el dueño no haya cambiado.</summary>
    private const float RigFixSeconds = 0.5f;

    /// <summary>Armazón → su enemigo (para saber de quién es una FSM del cuerpo).</summary>
    private readonly Dictionary<Transform, Enemy> _rigs = new();

    private int _rigsApplied;

    /// <summary>El primer padre con Animator y FSM propios, sin otro enemigo por medio; null si no tiene.</summary>
    private static Transform FindRig(HealthManager health) {
        var depth = 0;
        for (var t = health.transform.parent; t != null && depth < MaxRigDepth; t = t.parent, depth++) {
            if (t.GetComponent<HealthManager>() != null) {
                return null;
            }

            if (t.GetComponent<Animator>() != null && t.GetComponent<PlayMakerFSM>() != null) {
                // Un contenedor de sala («Boss Scene», una arena) no es un cuerpo: su FSM dirige la pelea en cada PC
                var container = t.parent == null || t.name.IndexOf("Scene", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                t.GetComponent<BattleScene>() != null ||
                                t.GetComponentsInChildren<HealthManager>(true).Length != 1;
                return container ? null : t;
            }
        }

        return null;
    }

    private void RegisterRig(Enemy enemy) {
        var rig = FindRig(enemy.Health);
        if (rig == null || _rigs.ContainsKey(rig)) {
            return;
        }

        enemy.Rig = rig;
        enemy.RigAnimator = rig.GetComponent<Animator>();
        var pieces = new List<tk2dSpriteAnimator>();
        foreach (var piece in rig.GetComponentsInChildren<tk2dSpriteAnimator>(true)) {
            if (piece != enemy.Animator && pieces.Count < EnemyFrame.MaxRigPieces &&
                piece.GetComponentInParent<HealthManager>(true) is var owner && (owner == null || owner == enemy.Health)) {
                pieces.Add(piece);
            }
        }

        enemy.RigPieces = pieces.ToArray();
        enemy.RigSent.Clips = new ushort[enemy.RigPieces.Length];
        _rigs[rig] = enemy;
        Log.Info($"{enemy.Root.name} cuelga del armazón {rig.name}: su FSM, su Animator y {pieces.Count} piezas van con él");
    }

    /// <summary>Las FSM del enemigo: las suyas y las de su armazón (sin las de otro enemigo que cuelgue de él).</summary>
    private static IEnumerable<PlayMakerFSM> FsmsOf(Enemy enemy) {
        if (enemy.Root == null) {
            yield break;
        }

        if (enemy.Rig == null) {
            foreach (var fsm in enemy.Root.GetComponentsInChildren<PlayMakerFSM>(true)) {
                yield return fsm;
            }

            yield break;
        }

        foreach (var fsm in enemy.Rig.GetComponentsInChildren<PlayMakerFSM>(true)) {
            var owner = fsm.GetComponentInParent<HealthManager>(true);
            if (owner == null || owner == enemy.Health) {
                yield return fsm;
            }
        }
    }

    /// <summary>En el dueño: el armazón ahora. Devuelve si cambió algo que la marioneta tenga que saber ya.</summary>
    private bool ReadRig(Enemy enemy) {
        ref var rig = ref enemy.RigSent;
        var changed = false;
        var position = enemy.Rig.position;
        if (Mathf.Abs(position.x - rig.X) > 0.01f || Mathf.Abs(position.y - rig.Y) > 0.01f) {
            rig.X = position.x;
            rig.Y = position.y;
            changed = true;
        }

        var animator = enemy.RigAnimator;
        if (animator != null && animator.isActiveAndEnabled && animator.runtimeAnimatorController != null) {
            var info = animator.IsInTransition(0) ? animator.GetNextAnimatorStateInfo(0) : animator.GetCurrentAnimatorStateInfo(0);
            if (info.fullPathHash != rig.Hash) {
                rig.Hash = info.fullPathHash;
                changed = true;
            }

            rig.Time = (byte) Mathf.Clamp(Mathf.RoundToInt(Mathf.Repeat(info.normalizedTime, 1f) * 255f), 0, 255);
        }

        rig.Count = (byte) enemy.RigPieces.Length;
        for (var i = 0; i < enemy.RigPieces.Length; i++) {
            var piece = enemy.RigPieces[i];
            var clip = EnemyFrame.NoClip;
            if (piece != null && piece.CurrentClip != null && piece.Library != null) {
                clip = ClipIndex(piece.Library, piece.CurrentClip);
            }

            if (rig.Clips[i] != clip) {
                rig.Clips[i] = clip;
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>En la marioneta: el armazón como en el dueño.</summary>
    private void ApplyRig(Enemy enemy, in EnemyFrame.RigState rig) {
        if (enemy.Rig == null || enemy.Dead) {
            return;
        }

        var position = enemy.Rig.position;
        enemy.Rig.position = new Vector3(rig.X, rig.Y, position.z);
        var animator = enemy.RigAnimator;
        if (animator != null && animator.isActiveAndEnabled && animator.runtimeAnimatorController != null && rig.Hash != 0) {
            var now = Time.unscaledTime;
            var current = animator.GetCurrentAnimatorStateInfo(0).fullPathHash;
            var ownerChanged = rig.Hash != enemy.RigAppliedHash;
            if (current != rig.Hash && (ownerChanged || now - enemy.RigAppliedAt > RigFixSeconds) && animator.HasState(0, rig.Hash)) {
                animator.Play(rig.Hash, 0, rig.Time / 255f);
                enemy.RigAppliedAt = now;
                _rigsApplied++;
            }

            enemy.RigAppliedHash = rig.Hash;
        }

        var count = Math.Min(rig.Count, enemy.RigPieces.Length);
        for (var i = 0; i < count; i++) {
            var piece = enemy.RigPieces[i];
            var index = rig.Clips[i];
            if (piece == null || index == EnemyFrame.NoClip || piece.Library?.clips == null || index >= piece.Library.clips.Length) {
                continue;
            }

            var clip = piece.Library.clips[index];
            if (clip != null && piece.CurrentClip != clip && piece.gameObject.activeInHierarchy) {
                piece.Play(clip);
            }
        }
    }

    /// <summary>
    /// Enemigo sin dibujo propio (el núcleo de Voltvyrm: la vida en la raíz, el sprite en su hijo «Sprite», que su FSM
    /// esconde con SetMeshRenderer y anima con tk2d): el sprite, el renderizador y el animador del hijo hacen de los suyos.
    /// Sin esto la marioneta se quedaba con el hijo como lo dejó el estado inicial (apagado) y no se veía en toda la pelea.
    /// </summary>
    private static void AdoptChildSprite(Enemy enemy) {
        if (enemy.Animator != null || enemy.Renderer != null) {
            return;
        }

        // Primero los hijos directos; si no, el primero más abajo que no sea de otro enemigo
        tk2dSpriteAnimator found = null;
        foreach (Transform child in enemy.Transform) {
            if (child.GetComponent<tk2dSpriteAnimator>() is { } direct && child.GetComponent<Renderer>() != null) {
                found = direct;
                break;
            }
        }

        if (found == null) {
            foreach (var candidate in enemy.Transform.GetComponentsInChildren<tk2dSpriteAnimator>(true)) {
                if (candidate.GetComponent<Renderer>() != null && candidate.GetComponentInParent<HealthManager>(true) == enemy.Health) {
                    found = candidate;
                    break;
                }
            }
        }

        if (found == null) {
            return;
        }

        enemy.Animator = found;
        enemy.Renderer = found.GetComponent<Renderer>();
        enemy.Sprite = found.GetComponent<tk2dBaseSprite>();
        Log.Info($"{enemy.Root.name} se dibuja en su hijo {found.name}: su clip, su color y si se ve van con el enemigo");
    }

    /// <summary>Evento que la pieza con la vida recibe al quedarse sin ella y le pasa al cuerpo.</summary>
    private const string ZeroHpEvent = "ZERO HP";

    /// <summary>
    /// Después de morir la marioneta: <c>Die</c> no manda «ZERO HP» (en el dueño lo manda el golpe que la deja a 0), así
    /// que se les manda a las FSM del enemigo que lo esperan; la cabeza se lo pasa al cuerpo y este hace su muerte.
    /// </summary>
    private static void RigZeroHp(Enemy enemy) {
        if (enemy.Rig == null) {
            return;
        }

        foreach (var fsm in FsmsOf(enemy)) {
            try {
                if (fsm != null && fsm.enabled && fsm.Fsm != null && Moves(fsm.Fsm, ZeroHpEvent)) {
                    fsm.SendEvent(ZeroHpEvent);
                    Log.Info($"{enemy.Root.name}: {ZeroHpEvent} a {fsm.name}/{fsm.FsmName} para que su cuerpo muera aquí también");
                }
            } catch (Exception e) {
                Log.Warn($"{ZeroHpEvent} a {fsm.name}/{fsm.FsmName}: {e.Message}");
            }
        }
    }

    /// <summary>
    /// Muere la marioneta de un jefe con armazón: sus FSM se encienden para que la cabeza le avise al cuerpo y este haga
    /// su muerte aquí también.
    /// </summary>
    private static void WakeRigForDeath(Enemy enemy) {
        if (enemy.Rig == null) {
            return;
        }

        foreach (var paused in enemy.Paused) {
            var fsm = paused.Key;
            if (fsm != null && !fsm.enabled) {
                fsm.Fsm.RestartOnEnable = false;
                fsm.enabled = true;
            }
        }
    }
}
