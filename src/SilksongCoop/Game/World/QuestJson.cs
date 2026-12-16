using System;
using Newtonsoft.Json.Linq;

namespace SilksongCoop.Game.World;

/// <summary>
/// Lo del JSON de misiones (<c>QuestCompletionData</c>) que no depende del juego: se compila también en las pruebas.
/// Forma: <c>{"savedData":[{"Name":"…","Data":{"HasBeenSeen":…,"IsAccepted":…,"CompletedCount":…,"IsCompleted":…,
/// "WasEverCompleted":…}}]}</c>.
/// </summary>
internal static class QuestJson {
    /// <summary>
    /// Un entero del JSON (de otro PC o de un archivo) acotado a [<paramref name="min"/>, <paramref name="max"/>], sin
    /// lanzar: un número que no cabe en un <c>int</c> (o en un <c>long</c>, que Newtonsoft guarda como BigInteger) daba
    /// OverflowException al convertirlo y cortaba la carga del personaje. Lo que no es un entero vale <paramref name="min"/>.
    /// </summary>
    public static int ReadInt(JToken token, int min, int max) {
        if (token == null || token.Type != JTokenType.Integer) {
            return min;
        }

        long value;
        try {
            value = (long) token;
        } catch (Exception e) when (e is OverflowException || e is InvalidCastException || e is FormatException) {
            // Más allá de un long: se queda en el extremo de su signo
            return token.ToString().StartsWith("-", StringComparison.Ordinal) ? min : max;
        }

        return value < min ? min : value > max ? max : (int) value;
    }

    /// <summary>
    /// Junta en <paramref name="incoming"/> (las misiones que llegan de otro PC) lo que <paramref name="local"/> (las de
    /// este PC) ya tiene y a la otra le falta, misión a misión por su nombre. Antes llegaba el dato entero y reemplazaba
    /// al de este PC: si dos jugadores cambiaban misiones a la vez, el que llegaba después borraba lo del otro (una misión
    /// terminada volvía a aceptada y su recompensa se perdía). Devuelve si el resultado es distinto de lo que llegó (este
    /// PC sabía algo más y debe mandarlo para que los demás también lo tengan).
    /// <list type="bullet">
    /// <item>Una misión que solo tiene este PC se añade (las entradas no se quitan nunca).</item>
    /// <item>Solo suben, nunca bajan: <c>HasBeenSeen</c> y <c>WasEverCompleted</c> se unen (O) y <c>CompletedCount</c>
    /// toma el mayor.</item>
    /// <item><c>IsAccepted</c> e <c>IsCompleted</c> pueden volver a false (las misiones repetibles, como los encargos, se
    /// reinician): no se unen sin más. Manda la copia que va más adelante: la de más <c>CompletedCount</c> o, con el mismo,
    /// la que ya la terminó alguna vez. Si ninguna la terminó nunca, solo avanzan y se unen. Si las dos la terminaron con
    /// la misma cuenta no se sabe cuál es la nueva (terminada o reiniciada): se queda la que llegó, como antes.</item>
    /// </list>
    /// Los demás datos de cada entrada y del objeto son los de la copia que manda (o los que llegaron).
    /// </summary>
    public static bool Merge(JToken incoming, JToken local) {
        if (incoming is not JObject incomingObject || incomingObject["savedData"] is not JArray incomingList ||
            local?["savedData"] is not JArray localList) {
            return false;
        }

        var byName = new System.Collections.Generic.Dictionary<string, JObject>(StringComparer.Ordinal);
        foreach (var entry in incomingList) {
            if (NameOf(entry) is { } name && !byName.ContainsKey(name)) {
                byName[name] = (JObject) entry;
            }
        }

        var changed = false;
        foreach (var entry in localList) {
            var name = NameOf(entry);
            if (name == null) {
                continue;
            }

            if (!byName.TryGetValue(name, out var target)) {
                var copy = (JObject) entry.DeepClone();
                incomingList.Add(copy);
                byName[name] = copy;
                changed = true;
                continue;
            }

            if (target["Data"] is JObject into && entry["Data"] is JObject mine) {
                changed |= MergeData(into, mine);
            }
        }

        return changed;
    }

    private static readonly string[] AlwaysUp = { "HasBeenSeen", "WasEverCompleted" };

    private static readonly string[] Progress = { "IsAccepted", "IsCompleted" };

    /// <summary>Junta en <paramref name="into"/> (lo que llegó) lo de <paramref name="mine"/> (este PC).</summary>
    private static bool MergeData(JObject into, JObject mine) {
        var countIn = ReadInt(into["CompletedCount"], 0, int.MaxValue);
        var countMine = ReadInt(mine["CompletedCount"], 0, int.MaxValue);
        var everIn = Flag(into, "WasEverCompleted");
        var everMine = Flag(mine, "WasEverCompleted");

        // Qué copia va más adelante (antes de cambiar nada): >0 la de este PC, <0 la que llegó, 0 no se sabe
        var ahead = countMine != countIn ? countMine.CompareTo(countIn) : everMine != everIn ? (everMine ? 1 : -1) : 0;
        var changed = false;
        foreach (var key in AlwaysUp) {
            if (Flag(mine, key) && !Flag(into, key)) {
                into[key] = true;
                changed = true;
            }
        }

        if (countMine > countIn) {
            into["CompletedCount"] = countMine;
            changed = true;
        }

        foreach (var key in Progress) {
            bool value;
            if (ahead > 0) {
                value = Flag(mine, key);
            } else if (ahead == 0 && !everIn && !everMine) {
                value = Flag(into, key) || Flag(mine, key);
            } else {
                continue;
            }

            if (into[key]?.Type != JTokenType.Boolean || Flag(into, key) != value) {
                if (into[key] == null && !value) {
                    continue;
                }

                into[key] = value;
                changed = true;
            }
        }

        return changed;
    }

    private static bool Flag(JObject data, string key) => data[key]?.Type == JTokenType.Boolean && (bool) data[key];

    private static string NameOf(JToken entry) =>
        entry is JObject obj && obj["Name"]?.Type == JTokenType.String ? (string) obj["Name"] : null;
}
