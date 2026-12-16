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

    /// <summary>
    /// Al dejar de seguir a un enemigo: su esqueleto ya no es suyo. Si no, al reutilizarse el objeto el enemigo nuevo no
    /// registraba su esqueleto (ya estaba en la lista) y sus FSM se atribuían al viejo.
    /// </summary>
    private void ForgetRig(Enemy enemy) {
        // «is not null» y no «!= null»: aunque el objeto ya esté destruido, su entrada se quita
        if (enemy.Rig is not null && _rigs.TryGetValue(enemy.Rig, out var owner) && owner == enemy) {
            _rigs.Remove(enemy.Rig);
        }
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

        var scale = enemy.Rig.localScale;
        if (Mathf.Abs(scale.x - rig.ScaleX) > 0.001f || Mathf.Abs(scale.y - rig.ScaleY) > 0.001f) {
            rig.ScaleX = scale.x;
            rig.ScaleY = scale.y;
            changed = true;
        }

        var animator = enemy.RigAnimator;
        if (animator != null && animator.isActiveAndEnabled && animator.runtimeAnimatorController != null) {
            var fading = animator.IsInTransition(0);
            var info = fading ? animator.GetNextAnimatorStateInfo(0) : animator.GetCurrentAnimatorStateInfo(0);
            if (info.fullPathHash != rig.Hash) {
                rig.Hash = info.fullPathHash;
                changed = true;
            }

            rig.Time = (byte) Mathf.Clamp(Mathf.RoundToInt(Mathf.Repeat(info.normalizedTime, 1f) * 255f), 0, 255);
            // El fundido hacia ese estado, para que la marioneta lo haga igual (su avance no cuenta como cambio: va con el
            // estado nuevo, que sí lo es)
            rig.Fade = 0;
            rig.FadeLength = 0;
            if (fading) {
                var transition = animator.GetAnimatorTransitionInfo(0);
                var from = animator.GetCurrentAnimatorStateInfo(0);
                var length = transition.durationUnit == DurationUnit.Fixed
                    ? (from.length > 0.0001f ? transition.duration / from.length : 0f)
                    : transition.duration;
                if (length > 0f) {
                    rig.FadeLength = (ushort) Mathf.Clamp(Mathf.RoundToInt(length * 1000f), 1, ushort.MaxValue);
                    rig.Fade = (byte) Mathf.Clamp(Mathf.RoundToInt(Mathf.Clamp01(transition.normalizedTime) * 255f), 0, 255);
                }
            }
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

    /// <summary>Posiciones del armazón que se guardan para dibujarlo (a 30 estados por segundo, medio segundo).</summary>
    private const int RigHistory = 16;

    /// <summary>
    /// En la marioneta: el armazón como en el dueño. Ni su posición ni su pose se ponen al llegar: se guardan con su tick y
    /// <see cref="PlaceRig"/> la dibuja en el mismo instante que la pieza con la vida. Antes saltaba a la última recibida en
    /// cada mensaje, mientras la cabeza del Cuarto Coro iba interpolada un poco por detrás: el cuerpo avanzaba a tirones y la
    /// cabeza se despegaba de él en los golpes rápidos.
    /// </summary>
    private void ApplyRig(Enemy enemy, in EnemyFrame.RigState rig, uint tick) {
        if (enemy.Rig == null || enemy.Dead) {
            return;
        }

        PushRig(enemy, tick, in rig);
    }

    /// <summary>
    /// Pone la pose del armazón de la entrada <paramref name="index"/> del historial: el estado del Animator del dueño y el
    /// clip de cada pieza. Con el Animator en otro estado mucho rato (lo cambió algo de aquí), se corrige aunque el dueño
    /// no haya cambiado.
    /// </summary>
    private void ApplyRigPose(Enemy enemy, int index) {
        var fresh = enemy.RigTicks[index] != enemy.RigPoseTick;
        enemy.RigPoseTick = enemy.RigTicks[index];
        var hash = enemy.RigHashes[index];
        var animator = enemy.RigAnimator;
        if (animator != null && animator.isActiveAndEnabled && animator.runtimeAnimatorController != null && hash != 0) {
            var now = Time.unscaledTime;
            // Ya fundiéndose hacia ese estado cuenta como estar en él
            var current = animator.IsInTransition(0)
                ? animator.GetNextAnimatorStateInfo(0).fullPathHash
                : animator.GetCurrentAnimatorStateInfo(0).fullPathHash;
            var ownerChanged = hash != enemy.RigAppliedHash;
            if (current != hash && (ownerChanged || now - enemy.RigAppliedAt > RigFixSeconds) && animator.HasState(0, hash)) {
                var fade = enemy.RigFadeLengths[index];
                if (ownerChanged && fade > 0) {
                    // Con el mismo fundido que el dueño, desde donde lo lleva: sin él saltaba a la pose final de golpe
                    animator.CrossFade(hash, fade / 1000f, 0, enemy.RigTimes[index] / 255f, enemy.RigFades[index] / 255f);
                } else {
                    animator.Play(hash, 0, enemy.RigTimes[index] / 255f);
                }

                enemy.RigAppliedAt = now;
                _rigsApplied++;
            }

            enemy.RigAppliedHash = hash;
        }

        if (!fresh || enemy.RigPieces == null) {
            return;
        }

        var count = Math.Min(enemy.RigClipCounts[index], enemy.RigPieces.Length);
        var row = index * EnemyFrame.MaxRigPieces;
        for (var i = 0; i < count; i++) {
            var piece = enemy.RigPieces[i];
            var clipIndex = enemy.RigClips[row + i];
            if (piece == null || clipIndex == EnemyFrame.NoClip || piece.Library?.clips == null || clipIndex >= piece.Library.clips.Length) {
                continue;
            }

            var clip = piece.Library.clips[clipIndex];
            if (clip != null && piece.CurrentClip != clip && piece.gameObject.activeInHierarchy) {
                piece.Play(clip);
            }
        }
    }

    private static void PushRig(Enemy enemy, uint tick, in EnemyFrame.RigState rig) {
        var position = new Vector2(rig.X, rig.Y);
        var scale = new Vector2(rig.ScaleX, rig.ScaleY);
        // Sin escala (0): la que tenga
        if (Mathf.Abs(scale.x) < 0.0001f || Mathf.Abs(scale.y) < 0.0001f) {
            scale = enemy.Rig != null ? (Vector2) enemy.Rig.localScale : Vector2.one;
        }

        var count = enemy.RigCount;
        if (count > 0) {
            var last = enemy.RigTicks[count - 1];
            if (tick == last) {
                StoreRig(enemy, count - 1, position, scale, in rig);
                return;
            }

            // Uno atrasado (llegó desordenado) no vuelve atrás; un salto grande atrás es que el dueño volvió a empezar
            if (tick < last) {
                if (last - tick < 600) {
                    return;
                }

                count = 0;
            }
        }

        if (count == RigHistory) {
            Array.Copy(enemy.RigTicks, 1, enemy.RigTicks, 0, RigHistory - 1);
            Array.Copy(enemy.RigPositions, 1, enemy.RigPositions, 0, RigHistory - 1);
            Array.Copy(enemy.RigScales, 1, enemy.RigScales, 0, RigHistory - 1);
            Array.Copy(enemy.RigHashes, 1, enemy.RigHashes, 0, RigHistory - 1);
            Array.Copy(enemy.RigTimes, 1, enemy.RigTimes, 0, RigHistory - 1);
            Array.Copy(enemy.RigFades, 1, enemy.RigFades, 0, RigHistory - 1);
            Array.Copy(enemy.RigFadeLengths, 1, enemy.RigFadeLengths, 0, RigHistory - 1);
            Array.Copy(enemy.RigClipCounts, 1, enemy.RigClipCounts, 0, RigHistory - 1);
            Array.Copy(enemy.RigClips, EnemyFrame.MaxRigPieces, enemy.RigClips, 0, (RigHistory - 1) * EnemyFrame.MaxRigPieces);
            count--;
        }

        enemy.RigTicks[count] = tick;
        StoreRig(enemy, count, position, scale, in rig);
        enemy.RigCount = count + 1;
    }

    private static void StoreRig(Enemy enemy, int index, Vector2 position, Vector2 scale, in EnemyFrame.RigState rig) {
        enemy.RigPositions[index] = position;
        enemy.RigScales[index] = scale;
        enemy.RigHashes[index] = rig.Hash;
        enemy.RigTimes[index] = rig.Time;
        enemy.RigFades[index] = rig.Fade;
        enemy.RigFadeLengths[index] = rig.FadeLength;
        var clips = Math.Min(rig.Count, Math.Min(EnemyFrame.MaxRigPieces, rig.Clips?.Length ?? 0));
        enemy.RigClipCounts[index] = (byte) clips;
        if (clips > 0) {
            Array.Copy(rig.Clips, 0, enemy.RigClips, index * EnemyFrame.MaxRigPieces, clips);
        }
    }

    /// <summary>Dibuja el armazón en el instante del pasado en el que se dibuja la marioneta, entre dos estados del dueño.</summary>
    private void PlaceRig(Enemy enemy) {
        if (enemy.Rig == null || enemy.RigCount == 0) {
            return;
        }

        var render = enemy.Buffer.RenderTick;
        var count = enemy.RigCount;
        // La pose: la del último estado del dueño ya dibujado (como la cabeza), o la más vieja si aún no se llega a ninguno
        var shown = 0;
        while (shown < count - 1 && enemy.RigTicks[shown + 1] <= render) {
            shown++;
        }

        ApplyRigPose(enemy, shown);
        Vector2 target;
        Vector2 scale;
        if (count == 1 || render <= enemy.RigTicks[0]) {
            target = enemy.RigPositions[0];
            scale = enemy.RigScales[0];
        } else if (render >= enemy.RigTicks[count - 1]) {
            target = enemy.RigPositions[count - 1];
            scale = enemy.RigScales[count - 1];
        } else {
            var i = 1;
            while (i < count - 1 && enemy.RigTicks[i] < render) {
                i++;
            }

            var from = enemy.RigTicks[i - 1];
            var span = (double) (enemy.RigTicks[i] - from);
            var t = span > 0 ? (float) ((render - from) / span) : 1f;
            target = Vector2.Lerp(enemy.RigPositions[i - 1], enemy.RigPositions[i], Mathf.Clamp01(t));
            // La escala salta de golpe, como en el dueño (SetScale): la del último estado ya dibujado
            scale = t >= 1f ? enemy.RigScales[i] : enemy.RigScales[i - 1];
        }

        var localScale = enemy.Rig.localScale;
        if (Mathf.Abs(localScale.x - scale.x) > 0.0001f || Mathf.Abs(localScale.y - scale.y) > 0.0001f) {
            enemy.Rig.localScale = new Vector3(scale.x, scale.y, localScale.z);
        }

        var position = enemy.Rig.position;
        if (Mathf.Abs(position.x - target.x) > 0.0001f || Mathf.Abs(position.y - target.y) > 0.0001f) {
            enemy.Rig.position = new Vector3(target.x, target.y, position.z);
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
