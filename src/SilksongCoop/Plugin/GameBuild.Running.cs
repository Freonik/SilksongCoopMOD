namespace SilksongCoop.Plugin;

// Aparte de GameBuild.cs porque necesita el juego, y las pruebas de red compilan GameBuild.cs sin él.
internal static partial class GameBuild {
    private static string _running;

    /// <summary>La versión del juego que está corriendo (ver <see cref="VersionOf"/>), o la de la compilación si no se lee.</summary>
    public static string Running => _running ??= VersionOf(typeof(GameManager).Assembly) ?? Constants.GAME_VERSION;
}
