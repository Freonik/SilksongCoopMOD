using System;
using System.Collections.Generic;
using System.Linq;

namespace SilksongCoop.Game.World;

/// <summary>
/// Qué copias de seguridad de un mundo se quedan (ver <see cref="WorldStore.Backup"/>): las <see cref="Recent"/> últimas
/// de cada sesión, la última de cada uno de los <see cref="Daily"/> días anteriores, y las <see cref="Special"/> últimas
/// de rescate y de antes de restaurar. Aparte de <c>WorldStore</c> para probarlo sin el juego.
/// </summary>
internal static class BackupRetention {
    public const int Recent = 10;
    public const int Daily = 10;
    public const int Special = 10;

    /// <summary>
    /// Los nombres de carpeta que se quedan. Los nombres empiezan por la fecha (<c>yyyy-MM-dd_HH-mm-ss</c>), así que el
    /// orden alfabético es el del tiempo; los de rescate y de antes de restaurar llevan su sufijo. Con
    /// <paramref name="protect"/> (la copia que se está restaurando) esa también se queda, sea cual sea.
    /// </summary>
    public static HashSet<string> Keep(IEnumerable<string> names, Func<string, bool> isSession, string protect = null) {
        var all = names.OrderByDescending(n => n, StringComparer.Ordinal).ToList();
        var keep = new HashSet<string>(StringComparer.Ordinal);
        var sessions = all.Where(isSession).ToList();
        foreach (var name in sessions.Take(Recent)) {
            keep.Add(name);
        }

        // Los días que ya tienen una reciente no gastan uno de los diarios
        var days = new HashSet<string>(sessions.Take(Recent).Where(n => n.Length >= 10).Select(n => n.Substring(0, 10)),
            StringComparer.Ordinal);
        var daily = 0;
        foreach (var name in sessions.Skip(Recent)) {
            // La primera de cada día en este orden es la última que se hizo ese día
            if (daily < Daily && name.Length >= 10 && days.Add(name.Substring(0, 10))) {
                keep.Add(name);
                daily++;
            }
        }

        foreach (var name in all.Where(n => !isSession(n)).Take(Special)) {
            keep.Add(name);
        }

        // La copia que se está restaurando nunca se poda, aunque sea la más vieja de las especiales
        if (protect != null) {
            keep.Add(protect);
        }

        return keep;
    }
}
