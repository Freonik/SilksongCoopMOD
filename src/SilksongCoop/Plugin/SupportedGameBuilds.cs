namespace SilksongCoop.Plugin;

/// <summary>
/// Versiones del juego comprobadas: huella SHA-256 de su <c>Assembly-CSharp.dll</c> y la versión que muestra el juego.
/// Es la única lista: la usan el mod (<see cref="GameBuild"/>) y el instalador, que compila este mismo archivo. Una
/// versión nueva del juego se añade solo aquí.
/// </summary>
internal static class SupportedGameBuilds {
    internal static readonly (string Sha256, string Label)[] All = {
        // Sea of Sorrow (11/12/2026). La 1.0.30000 ya no: el mod se compila contra esta versión, que cambia firmas
        // (HeroController.TakeDamage) y constantes que el compilador copia dentro (Constants.GAME_VERSION, la revisión
        // del guardado)
        ("A6C208D7ED092493D569D13FAA772E68FB2D7BAE11E5723E8A354F9AC5DEF937", "1.1.33339"),
    };
}
