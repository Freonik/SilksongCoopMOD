using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using SilksongCoop.Util;
using TeamCherry.Localization;

namespace SilksongCoop.UI;

/// <summary>
/// Idioma de los textos del mod: el del juego. Cada texto se escribe en español y en inglés en el código. Con el juego en
/// español sale el español; en inglés, el inglés; en cualquier otro idioma del juego (francés, alemán, italiano,
/// portugués, ruso, japonés, coreano, chino simplificado y tradicional) sale su traducción, que va dentro del mod en
/// <c>UI/Lang/&lt;código&gt;.json</c> con el texto inglés como clave. Lo que no esté traducido sale en inglés.
/// </summary>
internal static class Lang {
    private const string ResourcePrefix = "SilksongCoop.Lang.";

    private static readonly Dictionary<LanguageCode, Dictionary<string, string>> Tables = new();
    private static readonly HashSet<string> BadFormats = new();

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
    public static string T(string spanish, string english) {
        var code = Current;
        if (code == LanguageCode.ES) {
            return spanish;
        }

        if (code == LanguageCode.EN || english == null) {
            return english;
        }

        var table = TableFor(code);
        return table != null && table.TryGetValue(english, out var translated) && !string.IsNullOrEmpty(translated)
            ? translated
            : english;
    }

    /// <summary>Como <see cref="T"/>, para un texto con datos (<c>{0}</c>, <c>{1}</c>...).</summary>
    public static string F(string spanish, string english, params object[] values) {
        var text = T(spanish, english);
        try {
            return string.Format(text, values);
        } catch (FormatException) {
            // Una traducción con los marcadores mal puestos: sale en inglés y se avisa una vez
            if (BadFormats.Add(english)) {
                Log.Warn($"Traducción con marcadores mal puestos ({Current}): «{english}»; sale en inglés");
            }

            return string.Format(english, values);
        }
    }

    /// <summary>La tabla de un idioma (se carga la primera vez); null si el mod no trae ese idioma.</summary>
    private static Dictionary<string, string> TableFor(LanguageCode code) {
        if (Tables.TryGetValue(code, out var table)) {
            return table;
        }

        table = null;
        try {
            using var stream = typeof(Lang).Assembly.GetManifestResourceStream(ResourcePrefix + code + ".json");
            if (stream != null) {
                using var reader = new StreamReader(stream);
                table = JsonConvert.DeserializeObject<Dictionary<string, string>>(reader.ReadToEnd());
                Log.Info($"Textos del mod en {code}: {table?.Count ?? 0} traducidos");
            } else {
                Log.Info($"Textos del mod: no hay traducción a {code}; salen en inglés");
            }
        } catch (Exception e) {
            Log.Warn($"Textos del mod: no se pudo leer la traducción a {code} ({e.GetType().Name}: {e.Message}); salen en inglés");
        }

        Tables[code] = table;
        return table;
    }
}
