using System.Collections.Generic;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Objetos sueltos de un jefe: los maneja su FSM pero no van colgados de él. La aguja del Fantasma («Pin Projectile»)
/// nace dentro del jefe, su FSM la suelta al empezar (SetParent None) y luego la lanza con velocidad, la clava y la
/// recoge. En la marioneta, con la FSM apagada, se quedaba donde estuviera (clavada en el suelo mientras en el otro PC
/// volaba).
/// <list type="bullet">
/// <item>Se buscan entre los objetos de las variables de sus FSM: los suyos (dentro de su jerarquía al registrarlo) y
/// los que ya están sueltos en la raíz de la escena, siempre con cuerpo físico. Sin FSM propia (lo que tiene FSM se mueve solo en
/// cada PC), sin ser de otro enemigo ni de Hornet, y con algo que se vea.</item>
/// <item>El dueño manda de cada uno si está encendido, si está suelto, dónde, su giro, a qué lado mira y su clip tk2d; la
/// marioneta lo suelta igual, lo pone ahí con el cuerpo quieto y le pone el clip.</item>
/// </list>
/// </summary>
internal sealed partial class EnemySync {
    private int _propsApplied;

    private void RegisterProps(Enemy enemy) {
        var found = new List<Transform>();
        var seen = new HashSet<GameObject>();
        foreach (var fsm in FsmsOf(enemy)) {
            var variables = fsm.FsmVariables?.GameObjectVariables;
            if (variables == null) {
                continue;
            }

            foreach (var variable in variables) {
                var go = variable?.Value;
                if (go == null || !seen.Add(go) || found.Count >= EnemyFrame.MaxProps || !IsProp(enemy, go)) {
                    continue;
                }

                found.Add(go.transform);
            }
        }

        if (found.Count == 0) {
            return;
        }

        enemy.Props = found.ToArray();
        enemy.PropAnimators = new tk2dSpriteAnimator[found.Count];
        enemy.PropBodies = new Rigidbody2D[found.Count];
        enemy.PropBodyTypes = new RigidbodyType2D[found.Count];
        enemy.PropsSent = new EnemyFrame.PropState[found.Count];
        for (var i = 0; i < found.Count; i++) {
            enemy.PropAnimators[i] = found[i].GetComponent<tk2dSpriteAnimator>();
            enemy.PropBodies[i] = found[i].GetComponent<Rigidbody2D>();
            enemy.PropBodyTypes[i] = enemy.PropBodies[i] != null ? enemy.PropBodies[i].bodyType : RigidbodyType2D.Dynamic;
            enemy.PropsSent[i].Clip = EnemyFrame.NoClip;
        }

        Log.Info($"{enemy.Root.name} maneja {found.Count} objetos sueltos que van con él: {string.Join(", ", found.ConvertAll(t => t.name))}");
    }

    private static bool IsProp(Enemy enemy, GameObject go) {
        if (go == enemy.Root || !go.scene.IsValid() || go.GetComponent<PlayMakerFSM>() != null ||
            go.GetComponent<HealthManager>() != null || go.GetComponentInParent<HeroController>(true) != null ||
            (go.GetComponent<Renderer>() == null && go.GetComponent<tk2dSpriteAnimator>() == null) ||
            enemy.Animator != null && go == enemy.Animator.gameObject) {
            return false;
        }

        if (enemy.RigPieces != null) {
            foreach (var piece in enemy.RigPieces) {
                if (piece != null && piece.gameObject == go) {
                    return false;
                }
            }
        }

        // Con cuerpo físico, como un proyectil (los efectos y partículas del jefe van con sus partes)
        if (go.GetComponent<Rigidbody2D>() == null) {
            return false;
        }

        if (go.transform.IsChildOf(enemy.Transform)) {
            // Suyo: solo se manda cuando su FSM lo suelta (hasta entonces va con sus partes)
            return go.GetComponentInParent<HealthManager>(true) == enemy.Health;
        }

        // Ya suelto (la FSM corrió antes de registrarlo): en la raíz de la escena
        return go.transform.parent == null;
    }

    /// <summary>En el dueño: sus objetos sueltos ahora. Devuelve si cambió algo que la marioneta tenga que saber ya.</summary>
    private bool ReadProps(Enemy enemy) {
        var changed = false;
        for (var i = 0; i < enemy.Props.Length; i++) {
            var t = enemy.Props[i];
            ref var sent = ref enemy.PropsSent[i];
            if (t == null) {
                continue;
            }

            byte flags = 0;
            if (t.gameObject.activeSelf) {
                flags |= EnemyFrame.PropActive;
            }

            if (t.localScale.x < 0f) {
                flags |= EnemyFrame.PropFlipped;
            }

            var free = !t.IsChildOf(enemy.Transform);
            if (free) {
                flags |= EnemyFrame.PropFree;
            }

            var clip = EnemyFrame.NoClip;
            var animator = enemy.PropAnimators[i];
            if (animator != null && animator.CurrentClip != null && animator.Library != null) {
                clip = ClipIndex(animator.Library, animator.CurrentClip);
            }

            var rotation = (ushort) Mathf.Min(35999, Mathf.RoundToInt(Mathf.Repeat(t.eulerAngles.z, 360f) * 100f));
            var position = t.position;
            if (flags != sent.Flags || clip != sent.Clip || rotation != sent.Rotation ||
                free && (Mathf.Abs(position.x - sent.X) > 0.01f || Mathf.Abs(position.y - sent.Y) > 0.01f)) {
                changed = true;
            }

            sent.Flags = flags;
            sent.Clip = clip;
            sent.Rotation = rotation;
            sent.X = position.x;
            sent.Y = position.y;
        }

        return changed;
    }

    /// <summary>En la marioneta: sus objetos sueltos como en el dueño.</summary>
    private void ApplyProps(Enemy enemy, EnemyFrame.PropState[] props) {
        if (enemy.Dead || enemy.Props == null || props == null) {
            return;
        }

        var count = Mathf.Min(props.Length, enemy.Props.Length);
        for (var i = 0; i < count; i++) {
            var t = enemy.Props[i];
            if (t == null) {
                continue;
            }

            var prop = props[i];
            var active = (prop.Flags & EnemyFrame.PropActive) != 0;
            if (t.gameObject.activeSelf != active) {
                t.gameObject.SetActive(active);
            }

            if (!active || (prop.Flags & EnemyFrame.PropFree) == 0) {
                continue;
            }

            if (t.IsChildOf(enemy.Transform)) {
                t.SetParent(null, true);
            }

            var body = enemy.PropBodies[i];
            if (body != null) {
                if (body.bodyType != RigidbodyType2D.Kinematic) {
                    body.bodyType = RigidbodyType2D.Kinematic;
                }

                body.linearVelocity = Vector2.zero;
                body.angularVelocity = 0f;
            }

            t.position = new Vector3(prop.X, prop.Y, t.position.z);
            var angles = t.eulerAngles;
            t.eulerAngles = new Vector3(angles.x, angles.y, prop.Rotation / 100f);
            var scale = t.localScale;
            var sx = Mathf.Abs(scale.x) * ((prop.Flags & EnemyFrame.PropFlipped) != 0 ? -1f : 1f);
            if (sx != scale.x) {
                t.localScale = new Vector3(sx, scale.y, scale.z);
            }

            var animator = enemy.PropAnimators[i];
            if (animator != null && prop.Clip != EnemyFrame.NoClip && animator.Library?.clips != null &&
                prop.Clip < animator.Library.clips.Length) {
                var clip = animator.Library.clips[prop.Clip];
                if (clip != null && animator.CurrentClip != clip) {
                    animator.Play(clip);
                }
            }

            _propsApplied++;
        }
    }

    /// <summary>Al tomar el control: los cuerpos de sus objetos sueltos vuelven a su física.</summary>
    private static void RestorePropBodies(Enemy enemy) {
        if (enemy.PropBodies == null) {
            return;
        }

        for (var i = 0; i < enemy.PropBodies.Length; i++) {
            var body = enemy.PropBodies[i];
            if (body != null && body.bodyType != enemy.PropBodyTypes[i]) {
                body.bodyType = enemy.PropBodyTypes[i];
            }
        }
    }
}
