using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.Players.Visuals;

/// <summary>
/// Copias solo visuales para el espejo: se instancia el nodo de origen bajo un padre inactivo (así no corre ningún
/// <c>Awake</c>), se le quita todo lo que no dibuja y se activa donde toca. Sin colisionadores, daño, FSM, audio ni
/// lógica: no puede tocar nada de la sala.
/// </summary>
internal static class VisualCopy {
    private static GameObject _holder;
    private static readonly List<Component> Components = new();
    private static readonly Dictionary<Type, Type[]> Requirements = new();

    private static Transform Holder {
        get {
            if (_holder == null) {
                _holder = new GameObject("SilksongCoop espejo (inactivo)");
                _holder.SetActive(false);
                Object.DontDestroyOnLoad(_holder);
            }

            return _holder.transform;
        }
    }

    /// <summary>Copia de <paramref name="source"/> (solo lo que dibuja) colgada de <paramref name="parent"/>.</summary>
    public static GameObject FromSource(Transform source, Transform parent) {
        var copy = Object.Instantiate(TemplateOf(source), Holder, false);
        copy.name = source.name;
        copy.transform.SetParent(parent, false);
        copy.SetActive(true);
        return copy;
    }

    /// <summary>
    /// Plantillas ya podadas, una por nodo de origen, en el padre inactivo. Instanciar el original entero (con sus hijos,
    /// FSM y colisionadores) y podarlo costaba hasta ~7 ms por pieza (el tajo cargado, la luz de Hornet), y se repetía
    /// en cada sala: el espejo se vacía al cambiar de sala y vuelve a preparar todas sus copias. Desde la plantilla, la
    /// copia es pequeña. Lo que cambia jugando (sprite, color, material, posición, visibilidad, emisión) lo pone el espejo
    /// en cada cuadro, igual que antes.
    /// </summary>
    private static readonly Dictionary<Transform, GameObject> Templates = new();

    /// <summary>Más plantillas que esto (prefabs de muchas salas): se tiran todas y se rehacen las que hagan falta.</summary>
    private const int MaxTemplates = 1024;

    /// <summary>Prepara la plantilla de <paramref name="source"/> si aún no está. true si la hizo ahora.</summary>
    public static bool Warm(Transform source) {
        if (Templates.TryGetValue(source, out var template) && template != null) {
            return false;
        }

        TemplateOf(source);
        return true;
    }

    private static GameObject TemplateOf(Transform source) {
        if (Templates.TryGetValue(source, out var template) && template != null) {
            return template;
        }

        if (Templates.Count >= MaxTemplates) {
            ForgetTemplates();
        }

        template = Object.Instantiate(source.gameObject, Holder, false);
        template.name = source.name;
        Strip(template);
        Untag(template.transform);
        Templates[source] = template;
        return template;
    }

    /// <summary>Tira las plantillas (todas, o solo las de nodos que ya no existen).</summary>
    public static void ForgetTemplates(bool onlyGone = false) {
        if (Templates.Count == 0) {
            return;
        }

        var gone = new List<Transform>();
        foreach (var pair in Templates) {
            if (!onlyGone || pair.Key == null) {
                gone.Add(pair.Key);
                if (pair.Value != null) {
                    Object.Destroy(pair.Value);
                }
            }
        }

        foreach (var key in gone) {
            Templates.Remove(key);
        }
    }

    /// <summary>Copia hecha desde cero cuando el nodo no existe en este PC (solo sprites).</summary>
    public static GameObject FromScratch(VisualKind kind, Transform parent, Renderer sortingLike) {
        var go = new GameObject("Copia");
        go.transform.SetParent(Holder, false);
        Renderer renderer;
        switch (kind) {
            case VisualKind.Sprite:
                renderer = go.AddComponent<SpriteRenderer>();
                break;
            case VisualKind.Tk2d:
                go.AddComponent<tk2dSprite>();
                renderer = go.GetComponent<MeshRenderer>();
                break;
            default:
                Object.Destroy(go);
                return null;
        }

        if (sortingLike != null && renderer != null) {
            renderer.sortingLayerID = sortingLike.sortingLayerID;
            renderer.sortingOrder = sortingLike.sortingOrder;
        }

        go.transform.SetParent(parent, false);
        go.SetActive(true);
        return go;
    }

    /// <summary>Quita hijos y componentes que no dibujan (deja las sub-emisoras de partículas, ya limpias).</summary>
    private static void Strip(GameObject go) {
        var keep = new HashSet<Transform>();
        var system = go.GetComponent<ParticleSystem>();
        if (system != null) {
            var subs = system.subEmitters;
            for (var i = 0; i < subs.subEmittersCount; i++) {
                var sub = subs.GetSubEmitterSystem(i);
                if (sub != null) {
                    keep.Add(sub.transform);
                }
            }
        }

        for (var i = go.transform.childCount - 1; i >= 0; i--) {
            var child = go.transform.GetChild(i);
            if (keep.Contains(child)) {
                Strip(child.gameObject);
            } else {
                Object.DestroyImmediate(child.gameObject);
            }
        }

        // Se quitan primero los que ningún otro pide (RequireComponent), hasta que no quede nada que quitar
        for (var pass = 0; pass < 8; pass++) {
            Components.Clear();
            go.GetComponents(Components);
            var required = new HashSet<Type>();
            foreach (var c in Components) {
                if (c != null && !Keeps(c)) {
                    foreach (var r in RequiredBy(c.GetType())) {
                        required.Add(r);
                    }
                }
            }

            var removed = false;
            foreach (var c in Components) {
                if (c == null || Keeps(c) || IsRequired(c.GetType(), required)) {
                    continue;
                }

                Object.DestroyImmediate(c);
                removed = true;
            }

            if (!removed) {
                break;
            }
        }
    }

    /// <summary>Quita la etiqueta (p. ej. «Player») a la copia y a sus hijos: el juego busca por etiqueta en sus FSM.</summary>
    private static void Untag(Transform t) {
        t.gameObject.tag = "Untagged";
        for (var i = 0; i < t.childCount; i++) {
            Untag(t.GetChild(i));
        }
    }

    private static bool Keeps(Component c) =>
        c is Transform or Renderer or MeshFilter or tk2dBaseSprite or ParticleSystem;

    private static bool IsRequired(Type type, HashSet<Type> required) {
        foreach (var r in required) {
            if (r.IsAssignableFrom(type)) {
                return true;
            }
        }

        return false;
    }

    private static Type[] RequiredBy(Type type) {
        if (Requirements.TryGetValue(type, out var list)) {
            return list;
        }

        var result = new List<Type>();
        foreach (RequireComponent attribute in type.GetCustomAttributes(typeof(RequireComponent), true)) {
            if (attribute.m_Type0 != null) {
                result.Add(attribute.m_Type0);
            }

            if (attribute.m_Type1 != null) {
                result.Add(attribute.m_Type1);
            }

            if (attribute.m_Type2 != null) {
                result.Add(attribute.m_Type2);
            }
        }

        list = result.ToArray();
        Requirements[type] = list;
        return list;
    }
}
