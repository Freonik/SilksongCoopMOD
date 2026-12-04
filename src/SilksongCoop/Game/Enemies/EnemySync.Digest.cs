using System.Collections.Generic;
using SilksongCoop.Session;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Lo de los enemigos que debe ser igual en todos los PC de la sala, para el detector de desincronía
/// (<see cref="World.DesyncCheck"/>): los vivos por su número estable y quién mueve cada uno. Solo los que estaban al
/// mirar la sala y se ven: invocados y creados después vienen y van, y darían falsas alarmas. Un muerto y uno que no está dan lo
/// mismo, así que la diferencia es siempre «vivo aquí y no allí» o «lo mueve otro PC».
/// </summary>
internal sealed partial class EnemySync {
    public void CollectDigest(List<DigestEntry> into) {
        if (!_scanned) {
            return;
        }

        foreach (var enemy in _enemies.Values) {
            // Solo los que se ven: las copias apagadas que el juego tiene preparadas (Abyss_05) no están en la sala
            if (enemy.CameLater || !enemy.Alive || enemy.SpecialDying || !enemy.Root.activeInHierarchy) {
                continue;
            }

            var key = enemy.Id.ToString("x8");
            into.Add(new DigestEntry("en:" + key, 1));
            into.Add(new DigestEntry("ec:" + key, enemy.Controller));
        }
    }

    /// <summary>Si ya se miró la sala (antes no hay nada que comparar).</summary>
    public bool Scanned => _scanned;
}
