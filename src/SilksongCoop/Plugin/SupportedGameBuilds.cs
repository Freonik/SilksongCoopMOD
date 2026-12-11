namespace SilksongCoop.Plugin;

/// <summary>
/// Versiones del juego comprobadas: huella SHA-256 de su <c>Assembly-CSharp.dll</c> y la versión que muestra el juego.
/// Es la única lista: la usan el mod (<see cref="GameBuild"/>) y el instalador, que compila este mismo archivo. Una
/// versión nueva del juego se añade solo aquí.
/// </summary>
internal static class SupportedGameBuilds {
    internal static readonly (string Sha256, string Label)[] All = {
        ("70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB", "1.0.30000"),
        // Sea of Sorrow (11/12/2026)
        ("A6C208D7ED092493D569D13FAA772E68FB2D7BAE11E5723E8A354F9AC5DEF937", "1.1.33339"),
    };
}
