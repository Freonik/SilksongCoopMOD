using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Que un enemigo se vea o no lo decide el PC que lo mueve. Las salas encienden grupos de enemigos según el PlayerData, y
/// el del personaje de cada jugador es suyo: los peregrinos de Bone_04 (<c>ActivateIfPlayerdataTrue hasDash</c>) y los
/// autómatas de Under_18 (<c>DeactivateIfPlayerdataFalse hasHarpoonDash</c>) salían para el host y no para un invitado
/// con menos habilidades, que no los veía ni podía pegarles mientras el host peleaba con ellos (o al revés: el host los
/// veía quietos si los movía el invitado). El estado lleva si en el dueño se ve (encendido en la jerarquía, no solo él):
/// si allí se ve y aquí una carpeta lo apaga, se encienden aquí las carpetas que lo contienen; si allí no se ve y aquí sí,
/// se esconde. Los dos, solo si dura un rato: al cargar la sala los estados de un instante no cuentan.
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Veces por enemigo, como mucho, para no pelear con algo de la sala que lo vuelva a apagar cada cuadro.</summary>
    private const int MaxAncestorActivations = 3;

    /// <summary>Tiempo seguido que debe durar la diferencia antes de corregirla.</summary>
    private const float PresenceSettleSeconds = 1f;

    private int _ancestorsActivated;
    private int _hiddenByOwner;

    /// <summary>El dueño lo tiene encendido (él mismo); <paramref name="shown"/>: allí además se ve.</summary>
    private void MatchOwnerPresence(Enemy enemy, bool shown) {
        var now = Time.unscaledTime;
        var parent = enemy.Transform.parent;
        var parentShown = parent == null || parent.gameObject.activeInHierarchy;
        if (shown) {
            enemy.HiddenSince = 0f;
            if (enemy.HiddenByOwner) {
                enemy.HiddenByOwner = false;
                Log.Info($"{enemy.Root.name}: el PC de {enemy.Controller} ya lo muestra; se vuelve a ver");
            }

            if (parentShown) {
                enemy.ShownSince = 0f;
            } else {
                ActivateAncestors(enemy, now);
            }

            return;
        }

        enemy.ShownSince = 0f;
        if (enemy.HiddenByOwner || !parentShown) {
            enemy.HiddenSince = 0f;
            return;
        }

        if (enemy.HiddenSince <= 0f) {
            enemy.HiddenSince = now;
        }

        if (now - enemy.HiddenSince < PresenceSettleSeconds) {
            return;
        }

        enemy.HiddenByOwner = true;
        _hiddenByOwner++;
        Log.Info($"{enemy.Root.name}: se esconde, porque en el PC de {enemy.Controller}, que lo mueve, no se ve");
    }

    private void ActivateAncestors(Enemy enemy, float now) {
        if (enemy.ShownSince <= 0f) {
            enemy.ShownSince = now;
        }

        if (now - enemy.ShownSince < PresenceSettleSeconds || enemy.AncestorActivations >= MaxAncestorActivations) {
            return;
        }

        enemy.AncestorActivations++;
        enemy.ShownSince = 0f;
        for (var node = enemy.Transform.parent; node != null; node = node.parent) {
            if (node.gameObject.activeSelf) {
                continue;
            }

            node.gameObject.SetActive(true);
            _ancestorsActivated++;
            Log.Info($"{enemy.Root.name}: se enciende {node.name}, que lo contiene, porque el PC de {enemy.Controller} lo tiene encendido");
        }
    }
}
