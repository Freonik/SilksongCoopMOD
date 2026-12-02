using System;
using System.Globalization;
using GlobalEnums;

namespace SilksongCoop.UI;

/// <summary>Nombre de una zona del mapa como lo muestra el juego, en su idioma (como en el mapa).</summary>
internal static class Zones {
    public static string Name(ushort zone) =>
        Enum.IsDefined(typeof(MapZone), (int) zone) ? Name((MapZone) zone) : "-";

    /// <summary>Por su nombre interno («MOSS_GROTTO»), como lo guardan los mundos.</summary>
    public static string Name(string zone) =>
        !string.IsNullOrEmpty(zone) && Enum.TryParse(zone, out MapZone parsed) ? Name(parsed) : Pretty(zone);

    public static string Name(MapZone zone) {
        if (zone == MapZone.NONE) {
            return "-";
        }

        try {
            var name = GameManager.GetFormattedMapZoneStringV2(zone)?.Replace("<br>", " ").Trim();
            // Sin traducción, el juego devuelve la clave marcada
            if (!string.IsNullOrEmpty(name) && !name.Contains("#")) {
                return name;
            }
        } catch (Exception) {
            // Sin idioma cargado: el nombre interno
        }

        return Pretty(zone.ToString());
    }

    /// <summary>«MOSS_GROTTO» como «Moss Grotto».</summary>
    private static string Pretty(string zone) => string.IsNullOrEmpty(zone)
        ? "-"
        : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(zone.Replace('_', ' ').ToLowerInvariant());
}
