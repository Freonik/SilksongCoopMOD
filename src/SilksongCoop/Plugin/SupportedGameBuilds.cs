namespace SilksongCoop.Plugin;

/// <summary>
/// Versiones del juego comprobadas: huella SHA-256 de su <c>Assembly-CSharp.dll</c> y la versión que muestra el juego.
/// Es la única lista: la usan el mod (<see cref="GameBuild"/>) y el instalador, que compila este mismo archivo. Una
/// versión nueva del juego se añade solo aquí.
/// </summary>
internal static class SupportedGameBuilds {
    internal static readonly (string Sha256, string Label)[] All = {
        ("70713BB2B1F1B0C4C6B7007FA6A8446CF79818CB5E308C48C094C4D1DE7114BB", "1.0.30000"),
    };
}
