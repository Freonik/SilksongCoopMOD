using SilksongCoop.Game.World;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Lo que el botín compartido (<see cref="LootSeeds"/>) necesita de los enemigos: su ruta estable, la misma en todos los
/// PC, y si el <c>Die</c> de ahora va a correr de verdad en este PC (una marioneta no muere por su cuenta).
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Ruta estable del enemigo (sala + jerarquía con el índice entre hermanos), o null si no lo sigue la sincronía.</summary>
    internal static string LootOrigin(HealthManager health) =>
        _current != null && health != null && _current._byHealth.TryGetValue(health, out var enemy) ? enemy.Path : null;

    /// <summary>Si <c>HealthManager.Die</c> de este enemigo va a correr aquí (lo mismo que decide <see cref="DiePrefix"/>).</summary>
    internal static bool DieRuns(HealthManager health) =>
        _current == null || _allowDie || health == null || !_current._byHealth.TryGetValue(health, out var enemy) || !enemy.Puppet;

    /// <summary>Si este PC mueve al enemigo (su muerte de aquí es la de verdad; las marionetas la repiten).</summary>
    internal static bool OwnedHere(HealthManager health) =>
        _current != null && health != null && _current._byHealth.TryGetValue(health, out var enemy) && !enemy.Puppet;
}
