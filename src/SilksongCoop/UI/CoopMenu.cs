namespace SilksongCoop.UI;

/// <summary>
/// Entrada pública mínima al menú «Multijugador» para quien lo maneja desde fuera del mod: abrirlo,
/// pulsar un botón, escribir en un campo y ver qué muestra. Todo pasa por <see cref="MultiplayerMenu"/>.
/// </summary>
public static class CoopMenu {
    /// <summary>Abre la pantalla desde el menú principal (false si el menú aún no está instalado).</summary>
    public static bool Open() {
        if (MultiplayerMenu.Instance == null) {
            return false;
        }

        MultiplayerMenu.Instance.TestOpen();
        return true;
    }

    /// <summary>Pulsa el botón visible cuyo texto empieza así.</summary>
    public static bool Click(string text) => MultiplayerMenu.Instance != null && MultiplayerMenu.Instance.TestClick(text);

    /// <summary>Escribe en el campo visible con esa etiqueta.</summary>
    public static bool Type(string label, string value) =>
        MultiplayerMenu.Instance != null && MultiplayerMenu.Instance.TestType(label, value);

    /// <summary>Lo mismo que «Volver» o Escape.</summary>
    public static void Back() => MultiplayerMenu.Instance?.TestBack();

    /// <summary>Estado del menú: si está abierto, la página y sus textos.</summary>
    public static string Describe() => MultiplayerMenu.Instance != null ? MultiplayerMenu.Instance.TestState() : "menú no instalado";
}
