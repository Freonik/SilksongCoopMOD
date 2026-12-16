using System;
using System.Collections.Generic;
using System.Reflection;
using Newtonsoft.Json.Linq;

namespace SilksongCoop.Game.World;

/// <summary>
/// Misiones de cada jugador (decisión del usuario del 07/12): las que dan una habilidad. Las demás misiones son del grupo
/// (si uno la entrega, queda terminada para todos y cada uno recibe el objeto de recompensa, <see cref="QuestRewardSync"/>),
/// pero la habilidad la pone la FSM del NPC solo en el PC de quien entrega: la Costurera da la capa («Brolly Get» →
/// <c>hasBrolly</c>). Con la misión compartida, los demás la veían terminada, el NPC no se la ofrecía y se quedaban sin
/// capa. Ahora cada uno la acepta, la avanza (las piezas son de su inventario) y la entrega en su PC.
/// <list type="bullet">
/// <item>Su entrada de <c>QuestCompletionData</c> no viaja entre los PC: se quita del JSON que se compara y se envía, y al
/// recibir el de otro se conserva la de este PC.</item>
/// <item>Se guarda con el personaje (<c>_quests</c>) y se pone en el mundo al cargarlo, como los objetos individuales.
/// Un personaje guardado antes de este cambio la recibe terminada si ya tiene la habilidad, y si no, sin empezar.</item>
/// <item>Terminada sin la habilidad (la entregó un compañero con la versión anterior): vuelve a estar aceptada y cada uno
/// la entrega (<see cref="SharedProgress.DropQuestsWithoutAbility"/>).</item>
/// </list>
/// </summary>
internal static class IndividualQuests {
    /// <summary>El dato del mundo con el estado de las misiones.</summary>
    public const string Field = "QuestCompletionData";

    /// <summary>Misión → habilidad (campo de PlayerData) que da su NPC al entregarla.</summary>
    public static readonly IReadOnlyDictionary<string, string> Abilities = new Dictionary<string, string>(StringComparer.Ordinal) {
        ["Brolly Get"] = "hasBrolly",
        // El capitán pirata vencido en Bay_Treasure_Island hace de santuario: quien lo enlaza mejora su blasón del Marinero
        // (upgradedSeafarerCrest) y el santuario termina esta misión. Con la misión del grupo, la isla salía hundida
        // («Scene States/Sink») para todos y el capitán ya no estaba para el que no lo había enlazado: sin blasón
        ["Bay Final Treasure Final"] = "upgradedSeafarerCrest"
    };

    private static readonly string[] BoolData = { "HasBeenSeen", "IsAccepted", "IsCompleted", "WasEverCompleted" };

    /// <summary>El tipo del dato de misiones del juego (null si cambió de nombre).</summary>
    public static readonly Type DataType = typeof(PlayerData).GetField(Field, BindingFlags.Public | BindingFlags.Instance)?.FieldType;

    public static bool Is(string name) => name != null && Abilities.ContainsKey(name);

    private static string NameOf(JToken entry) => entry is JObject obj && obj["Name"]?.Type == JTokenType.String ? (string) obj["Name"] : null;

    /// <summary>Quita del JSON de misiones las de cada jugador.</summary>
    public static void Strip(JToken data) {
        if (data?["savedData"] is not JArray list) {
            return;
        }

        for (var i = list.Count - 1; i >= 0; i--) {
            if (Is(NameOf(list[i]))) {
                list.RemoveAt(i);
            }
        }
    }

    /// <summary>Las entradas de las misiones de cada jugador de un JSON de misiones (copias).</summary>
    public static JArray Extract(JToken data) {
        var entries = new JArray();
        if (data?["savedData"] is JArray list) {
            foreach (var entry in list) {
                if (Is(NameOf(entry))) {
                    entries.Add(entry.DeepClone());
                }
            }
        }

        return entries;
    }

    /// <summary>Pone en un JSON de misiones las entradas dadas en lugar de las que tuviera de las misiones de cada jugador.</summary>
    public static void Put(JToken data, JArray entries) {
        if (data is not JObject obj) {
            return;
        }

        if (obj["savedData"] is not JArray list) {
            list = new JArray();
            obj["savedData"] = list;
        }

        Strip(obj);
        foreach (var entry in Clean(entries)) {
            list.Add(entry);
        }
    }

    /// <summary>Solo entradas válidas de misiones de cada jugador (de otro PC o de un archivo): nombre conocido y datos con su tipo.</summary>
    public static JArray Clean(JToken token) {
        var clean = new JArray();
        if (token is not JArray list) {
            return clean;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in list) {
            var name = NameOf(entry);
            if (!Is(name) || !seen.Add(name) || entry["Data"] is not JObject data) {
                continue;
            }

            var cleanData = new JObject();
            foreach (var key in BoolData) {
                cleanData[key] = data[key]?.Type == JTokenType.Boolean && (bool) data[key];
            }

            cleanData["CompletedCount"] = ReadCount(data["CompletedCount"]);
            clean.Add(new JObject { ["Name"] = name, ["Data"] = cleanData });
        }

        return clean;
    }

    /// <summary>
    /// Lee un contador de un JSON de otro PC acotado a 0..<see cref="QuestMerge.MaxCount"/>. Un entero enorme (que no cabe ni en
    /// un <c>long</c>) lanzaba <see cref="OverflowException"/> al convertirlo a <c>int</c> y se perdía todo el dato.
    /// </summary>
    public static int ReadCount(JToken token) {
        if (token?.Type != JTokenType.Integer) {
            return 0;
        }

        try {
            return (int) Math.Max(0L, Math.Min(QuestMerge.MaxCount, token.Value<long>()));
        } catch (OverflowException) {
            // No cabe en un long: es enorme (positivo) o muy negativo
            return token.ToString().StartsWith("-", StringComparison.Ordinal) ? 0 : QuestMerge.MaxCount;
        }
    }

    /// <summary>
    /// Une dos JSON de misiones (<c>savedData</c>: lista de <c>Name</c> + <c>Data</c>) misión por misión con
    /// <see cref="QuestMerge"/>. El resultado parte de <paramref name="incoming"/> (conserva su orden y lo que no es de
    /// misiones) y suma las misiones que solo tiene <paramref name="current"/>. No modifica ninguno de los dos.
    /// </summary>
    public static JToken MergeGroup(JToken current, JToken incoming) {
        if (incoming is not JObject incomingObj || incomingObj["savedData"] is not JArray incomingList ||
            current?["savedData"] is not JArray currentList) {
            return incoming;
        }

        var result = (JObject) incomingObj.DeepClone();
        var list = (JArray) result["savedData"];
        var byName = new Dictionary<string, JObject>(StringComparer.Ordinal);
        foreach (var entry in list) {
            if (NameOf(entry) is { } name && entry["Data"] is JObject && entry is JObject obj) {
                byName[name] = obj;
            }
        }

        foreach (var entry in currentList) {
            if (NameOf(entry) is not { } name || entry["Data"] is not JObject mine) {
                continue;
            }

            if (!byName.TryGetValue(name, out var theirs)) {
                var added = (JObject) entry.DeepClone();
                list.Add(added);
                byName[name] = added;
                continue;
            }

            var data = (JObject) theirs["Data"];
            var merged = QuestMerge.Merge(ToState(mine), ToState(data));
            data["HasBeenSeen"] = merged.HasBeenSeen;
            data["IsAccepted"] = merged.IsAccepted;
            data["IsCompleted"] = merged.IsCompleted;
            data["WasEverCompleted"] = merged.WasEverCompleted;
            data["CompletedCount"] = merged.CompletedCount;
        }

        return result;
    }

    private static QuestState ToState(JObject data) => new(
        Flag(data, "HasBeenSeen"), Flag(data, "IsAccepted"), Flag(data, "IsCompleted"), Flag(data, "WasEverCompleted"),
        ReadCount(data["CompletedCount"]));

    private static bool Flag(JObject data, string key) => data[key]?.Type == JTokenType.Boolean && (bool) data[key];

    /// <summary>Para un personaje guardado sin <c>_quests</c>: terminadas las que ya le dieron su habilidad, las demás sin empezar.</summary>
    public static JArray FromAbilities(JObject playerJson) {
        var entries = new JArray();
        foreach (var pair in Abilities) {
            if (playerJson?[pair.Value]?.Type == JTokenType.Boolean && (bool) playerJson[pair.Value]) {
                entries.Add(Completed(pair.Key));
            }
        }

        return entries;
    }

    /// <summary>
    /// Un personaje guardado con su lista antes de que una misión pasara a ser de cada jugador (la del capitán pirata,
    /// 11/12) no la tiene en su lista: se toma la del mundo, terminada si el personaje ya recibió lo que da y, si no, como
    /// mucho aceptada (la terminó un compañero).
    /// </summary>
    public static JArray WithMissing(JArray own, JToken worldQuests, JObject playerJson) {
        var have = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in own) {
            if (NameOf(entry) is { } name) {
                have.Add(name);
            }
        }

        foreach (var pair in Abilities) {
            if (have.Contains(pair.Key)) {
                continue;
            }

            var gotIt = playerJson?[pair.Value]?.Type == JTokenType.Boolean && (bool) playerJson[pair.Value];
            JToken fromWorld = null;
            if (worldQuests?["savedData"] is JArray list) {
                foreach (var entry in list) {
                    if (NameOf(entry) == pair.Key) {
                        fromWorld = entry;
                    }
                }
            }

            if (Clean(fromWorld != null ? new JArray(fromWorld.DeepClone()) : null) is { Count: 1 } cleaned) {
                // Lo que dice el mundo es de quien lo guardó: manda lo que recibió este personaje
                var data = (JObject) cleaned[0]["Data"];
                if (gotIt) {
                    data["HasBeenSeen"] = true;
                    data["IsAccepted"] = true;
                    data["IsCompleted"] = true;
                    data["WasEverCompleted"] = true;
                } else if ((bool) data["IsCompleted"]) {
                    data["IsCompleted"] = false;
                    data["IsAccepted"] = true;
                }

                own.Add(cleaned[0]);
            } else if (gotIt) {
                own.Add(Completed(pair.Key));
            }
        }

        return own;
    }

    private static JObject Completed(string name) => new() {
        ["Name"] = name,
        ["Data"] = new JObject {
            ["HasBeenSeen"] = true, ["IsAccepted"] = true, ["CompletedCount"] = 0, ["IsCompleted"] = true, ["WasEverCompleted"] = true
        }
    };
}
