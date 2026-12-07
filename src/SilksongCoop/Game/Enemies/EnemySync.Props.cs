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
/// <item>También las piezas suyas sin cuerpo que su FSM gira o mueve: la línea de apuntado de los Bailarines de Engranaje
/// («Eye Beam») la gira la FSM del bailarín hacia donde va a cargar; en la marioneta se quedaba con el giro de antes. De
/// esas va su posición y su giro respecto de su padre.</item>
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
                if (go == null || !seen.Add(go) || !IsProp(enemy, go)) {
                    continue;
                }

                found.Add(go.transform);
            }
        }

        if (found.Count == 0) {
            return;
        }

        // Si no caben todos, primero los que tienen cuerpo (lo que lanza: se ve volar en otro sitio si falta)
        if (found.Count > EnemyFrame.MaxProps) {
            found.Sort((a, b) => (b.GetComponent<Rigidbody2D>() != null ? 1 : 0) - (a.GetComponent<Rigidbody2D>() != null ? 1 : 0));
            Log.Warn($"{enemy.Root.name}: {found.Count} objetos que maneja su FSM; van los {EnemyFrame.MaxProps} primeros " +
                     $"(fuera: {string.Join(", ", found.GetRange(EnemyFrame.MaxProps, found.Count - EnemyFrame.MaxProps).ConvertAll(t => t.name))})");
            found.RemoveRange(EnemyFrame.MaxProps, found.Count - EnemyFrame.MaxProps);
        }

        enemy.Props = found.ToArray();
        enemy.PropAnimators = new tk2dSpriteAnimator[found.Count];
        enemy.PropBodies = new Rigidbody2D[found.Count];
        enemy.PropBodyTypes = new RigidbodyType2D[found.Count];
        enemy.PropsSent = new EnemyFrame.PropState[found.Count];
        enemy.PropParents = new Transform[found.Count];
        enemy.PropVelocities = new Vector2[found.Count];
        enemy.PropLastPositions = new Vector2[found.Count];
        enemy.PropLastTimes = new float[found.Count];
        for (var i = 0; i < found.Count; i++) {
            enemy.PropParents[i] = found[i].IsChildOf(enemy.Transform) ? found[i].parent : null;
            enemy.PropLastTimes[i] = -1f;
            enemy.PropAnimators[i] = found[i].GetComponent<tk2dSpriteAnimator>();
            enemy.PropBodies[i] = found[i].GetComponent<Rigidbody2D>();
            enemy.PropBodyTypes[i] = enemy.PropBodies[i] != null ? enemy.PropBodies[i].bodyType : RigidbodyType2D.Dynamic;
            enemy.PropsSent[i].Clip = EnemyFrame.NoClip;
        }

        Log.Info($"{enemy.Root.name} maneja {found.Count} objetos sueltos que van con él: {string.Join(", ", found.ConvertAll(t => t.name))}");
    }

    private static bool IsProp(Enemy enemy, GameObject go) {
        if (go == enemy.Root || !go.scene.IsValid() || go.GetComponent<PlayMakerFSM>() != null ||
            InLocalObject(go.transform, enemy.Transform) ||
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

        if (go.transform.IsChildOf(enemy.Transform)) {
            // Suyo: con cuerpo, se suelta cuando su FSM lo lanza; sin cuerpo, una pieza que su FSM gira o coloca. Las
            // partículas van con sus partes
            return go.GetComponentInParent<HealthManager>(true) == enemy.Health &&
                   (go.GetComponent<Rigidbody2D>() != null || go.GetComponent<ParticleSystem>() == null);
        }

        // Ya suelto (la FSM corrió antes de registrarlo): en la raíz de la escena, con cuerpo físico, como un proyectil
        return go.transform.parent == null && go.GetComponent<Rigidbody2D>() != null;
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

            // Suelto, en el mundo; colgado, respecto de su padre
            var rotation = (ushort) Mathf.Min(35999,
                Mathf.RoundToInt(Mathf.Repeat(free ? t.eulerAngles.z : t.localEulerAngles.z, 360f) * 100f));
            var position = free ? t.position : t.localPosition;
            if (flags != sent.Flags || clip != sent.Clip || rotation != sent.Rotation ||
                Mathf.Abs(position.x - sent.X) > 0.01f || Mathf.Abs(position.y - sent.Y) > 0.01f) {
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

            if (!active) {
                continue;
            }

            if ((prop.Flags & EnemyFrame.PropFree) == 0) {
                // En el dueño volvió a colgar (la FSM lo recogió): aquí también, del mismo padre
                if (!t.IsChildOf(enemy.Transform) && enemy.PropParents?[i] != null) {
                    t.SetParent(enemy.PropParents[i], false);
                    enemy.PropLastTimes[i] = -1f;
                    enemy.PropVelocities[i] = Vector2.zero;
                }

                // Colgado de su padre: su sitio y su giro respecto de él (si sigue colgado aquí)
                if (t.IsChildOf(enemy.Transform)) {
                    t.localPosition = new Vector3(prop.X, prop.Y, t.localPosition.z);
                    var local = t.localEulerAngles;
                    t.localEulerAngles = new Vector3(local.x, local.y, prop.Rotation / 100f);
                    var localScale = t.localScale;
                    var lx = Mathf.Abs(localScale.x) * ((prop.Flags & EnemyFrame.PropFlipped) != 0 ? -1f : 1f);
                    if (lx != localScale.x) {
                        t.localScale = new Vector3(lx, localScale.y, localScale.z);
                    }

                    _propsApplied++;
                }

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

            // Su velocidad por lo que se movió desde el anterior (para que siga volando si este PC lo toma)
            var now = Time.unscaledTime;
            if (enemy.PropLastTimes != null && i < enemy.PropLastTimes.Length) {
                var last = enemy.PropLastTimes[i];
                var position = new Vector2(prop.X, prop.Y);
                if (last >= 0f && now - last > 0.01f && now - last < 0.5f) {
                    var velocity = (position - enemy.PropLastPositions[i]) / (now - last);
                    enemy.PropVelocities[i] = velocity.magnitude < 200f ? Vector2.Lerp(enemy.PropVelocities[i], velocity, 0.5f) : Vector2.zero;
                } else if (last < 0f || now - last >= 0.5f) {
                    enemy.PropVelocities[i] = Vector2.zero;
                }

                enemy.PropLastPositions[i] = position;
                enemy.PropLastTimes[i] = now;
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
            if (body == null) {
                continue;
            }

            if (body.bodyType != enemy.PropBodyTypes[i]) {
                body.bodyType = enemy.PropBodyTypes[i];
            }

            // Suelto y moviéndose en el dueño: sigue con la velocidad que llevaba (antes se paraba en seco en el aire)
            var free = enemy.Props[i] != null && !enemy.Props[i].IsChildOf(enemy.Transform);
            if (free && body.bodyType != RigidbodyType2D.Static && enemy.PropVelocities != null && i < enemy.PropVelocities.Length) {
                body.linearVelocity = enemy.PropVelocities[i];
            }
        }
    }
}
