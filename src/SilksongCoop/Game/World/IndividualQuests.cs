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
        ["Brolly Get"] = "hasBrolly"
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

            cleanData["CompletedCount"] = data["CompletedCount"]?.Type == JTokenType.Integer
                ? Math.Max(0, Math.Min(1000, (int) data["CompletedCount"]))
                : 0;
            clean.Add(new JObject { ["Name"] = name, ["Data"] = cleanData });
        }

        return clean;
    }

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

    private static JObject Completed(string name) => new() {
        ["Name"] = name,
        ["Data"] = new JObject {
            ["HasBeenSeen"] = true, ["IsAccepted"] = true, ["CompletedCount"] = 0, ["IsCompleted"] = true, ["WasEverCompleted"] = true
        }
    };
}
