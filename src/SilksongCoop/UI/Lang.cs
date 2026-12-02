using System;
using TeamCherry.Localization;

namespace SilksongCoop.UI;

/// <summary>
/// Idioma de los textos del mod: el del juego. Cada texto se escribe en español y en inglés en el código; con el juego
/// en español sale el español y con cualquier otro idioma, el inglés.
/// </summary>
internal static class Lang {
    /// <summary>Idioma del juego ahora (inglés si no se puede leer).</summary>
    public static LanguageCode Current {
        get {
            try {
                return Language.CurrentLanguage();
            } catch (Exception) {
                return LanguageCode.EN;
            }
        }
    }

    public static bool Spanish => Current == LanguageCode.ES;

    /// <summary>El texto en el idioma del juego.</summary>
    public static string T(string spanish, string english) => Spanish ? spanish : english;

    /// <summary>Como <see cref="T"/>, para un texto con datos (<c>{0}</c>, <c>{1}</c>...).</summary>
    public static string F(string spanish, string english, params object[] values) =>
        string.Format(T(spanish, english), values);
}
