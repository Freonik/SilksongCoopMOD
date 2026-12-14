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
        // Parche del 14/12/2026: comprobaciones de null, carga de escenas más robusta y la versión. Ninguna firma ni campo
        // del guardado cambia, así que el mismo mod sirve para las dos (la versión del guardado se lee del juego que
        // corre). La última de la lista es la de la compilación
        ("FA5ED2CDBA017D457C745A4181EAF6573165EAF6A2B1D4BA2C80F6F9318A13D4", "1.1.33404"),
    };
}
