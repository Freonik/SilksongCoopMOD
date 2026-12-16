using System;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using SilksongCoop.Game.World;
using SilksongCoop.Util;

namespace SilksongCoop.Tests;

/// <summary>Lo de los mundos coop que no depende del juego: la clave de personaje y el texto comprimido que llega por red.</summary>
public static partial class Program {
    private static void RunWorldTests() {
        Run("Clave de personaje: nueva es de 32 hexadecimales y distinta cada vez", CharacterKeyIsValidAndRandom);
        Run("Clave de personaje: rechaza lo que no sea 32 hexadecimales en minúscula", CharacterKeyRejectsBadValues);
        Run("Texto comprimido: ida y vuelta con tildes", GzipRoundTrip);
        Run("Texto comprimido: una bomba de descompresión pasa del tope y se rechaza", GzipRejectsBomb);
        Run("Texto comprimido: datos que no son gzip se rechazan sin colgarse", GzipRejectsGarbage);
        Run("Misiones: un CompletedCount enorme o raro se acota sin lanzar", QuestCountClamped);
        Run("Misiones: cambios a la vez en dos PC se juntan, misión a misión", QuestMergeKeepsBoth);
        Run("Misiones: una terminada no vuelve a aceptada con una copia vieja", QuestMergeKeepsCompletion);
        Run("Misiones repetibles: la copia más adelantada manda y lo dudoso queda como llegó", QuestMergeRepeatable);
        Run("Misiones: juntar dos veces no cambia nada (no rebota entre los PC)", QuestMergeConverges);
    }

    private static JObject Quest(string name, bool seen, bool accepted, int count, bool completed, bool ever) => new() {
        ["Name"] = name,
        ["Data"] = new JObject {
            ["HasBeenSeen"] = seen, ["IsAccepted"] = accepted, ["CompletedCount"] = count, ["IsCompleted"] = completed,
            ["WasEverCompleted"] = ever
        }
    };

    // Sin JToken.ToString: en el mono de las pruebas falta System.Runtime.Serialization y JsonWriter no arranca
    private static string Show(JObject data) => string.Join(" ", data.Properties().Select(p => $"{p.Name}={((JValue) p.Value).Value}"));

    private static JObject Quests(params JObject[] entries) => new() { ["savedData"] = new JArray(entries) };

    private static JObject QuestData(JToken quests, string name) =>
        (JObject) ((JArray) quests["savedData"]).First(e => (string) e["Name"] == name)["Data"];

    private static void QuestMergeKeepsBoth() {
        // Este PC aceptó A; el otro, a la vez, B. Llega la copia del otro (sin A aceptada y con C, que aquí no está)
        var mine = Quests(Quest("A", true, true, 0, false, false), Quest("B", false, false, 0, false, false),
            Quest("Solo aquí", true, false, 0, false, false));
        var incoming = Quests(Quest("A", true, false, 0, false, false), Quest("B", true, true, 0, false, false),
            Quest("C", true, true, 0, false, false));
        Assert(QuestJson.Merge(incoming, mine), "no avisó de que este PC sabía más");
        Assert((bool) QuestData(incoming, "A")["IsAccepted"], "se perdió la aceptación de este PC");
        Assert((bool) QuestData(incoming, "B")["IsAccepted"], "se perdió la aceptación del otro PC");
        Assert((bool) QuestData(incoming, "C")["IsAccepted"], "se perdió la misión que solo tenía el otro");
        Assert((bool) QuestData(incoming, "Solo aquí")["HasBeenSeen"], "se perdió la misión que solo tenía este PC");
        Assert(((JArray) incoming["savedData"]).Count == 4, "entradas repetidas o perdidas");
    }

    private static void QuestMergeKeepsCompletion() {
        // Este PC entregó A (terminada, cuenta 1); llega una copia vieja del otro con A aceptada
        var mine = Quests(Quest("A", true, true, 1, true, true));
        var incoming = Quests(Quest("A", true, true, 0, false, false));
        Assert(QuestJson.Merge(incoming, mine), "no avisó de que este PC sabía más");
        var a = QuestData(incoming, "A");
        Assert((bool) a["IsCompleted"] && (bool) a["WasEverCompleted"] && (int) a["CompletedCount"] == 1, $"se perdió la entrega: {Show(a)}");

        // Igual si el juego no sube la cuenta al terminar: basta con WasEverCompleted
        mine = Quests(Quest("A", true, true, 0, true, true));
        incoming = Quests(Quest("A", true, true, 0, false, false));
        QuestJson.Merge(incoming, mine);
        Assert((bool) QuestData(incoming, "A")["IsCompleted"], "se perdió la entrega sin cuenta");

        // Al revés: la que llega va más adelante y la de este PC es la vieja: queda la que llega
        mine = Quests(Quest("A", true, true, 0, false, false));
        incoming = Quests(Quest("A", true, true, 1, true, true));
        Assert(!QuestJson.Merge(incoming, mine), "avisó de algo más sin tenerlo");
        Assert((bool) QuestData(incoming, "A")["IsCompleted"], "se deshizo la entrega que llegó");
    }

    private static void QuestMergeRepeatable() {
        // Un encargo: el otro lo volvió a aceptar tras la 2.ª entrega (cuenta 2, no terminado); aquí sigue la 1.ª
        var mine = Quests(Quest("Encargo", true, false, 1, true, true));
        var incoming = Quests(Quest("Encargo", true, true, 2, false, true));
        Assert(!QuestJson.Merge(incoming, mine), "una copia más atrasada avisó de algo más");
        var e = QuestData(incoming, "Encargo");
        Assert(!(bool) e["IsCompleted"] && (bool) e["IsAccepted"] && (int) e["CompletedCount"] == 2, $"no mandó la más adelantada: {Show(e)}");

        // Aquí va más adelante (cuenta 3): manda esta aunque la otra diga aceptada
        mine = Quests(Quest("Encargo", true, false, 3, true, true));
        incoming = Quests(Quest("Encargo", true, true, 2, false, true));
        Assert(QuestJson.Merge(incoming, mine), "no avisó de la entrega de este PC");
        e = QuestData(incoming, "Encargo");
        Assert((bool) e["IsCompleted"] && !(bool) e["IsAccepted"] && (int) e["CompletedCount"] == 3, $"no mandó la de este PC: {Show(e)}");

        // Las dos terminadas alguna vez con la misma cuenta: no se sabe si es nueva la reiniciada o la terminada
        mine = Quests(Quest("Encargo", true, true, 2, false, true));
        incoming = Quests(Quest("Encargo", true, true, 2, true, true));
        Assert(!QuestJson.Merge(incoming, mine), "lo dudoso no se quedó como llegó");
        Assert((bool) QuestData(incoming, "Encargo")["IsCompleted"], "lo dudoso cambió");
    }

    private static void QuestMergeConverges() {
        var a = Quests(Quest("A", true, true, 1, true, true), Quest("B", false, false, 0, false, false),
            Quest("R", true, true, 2, false, true));
        var b = Quests(Quest("A", true, true, 0, false, false), Quest("B", true, true, 0, false, false),
            Quest("R", true, false, 2, true, true), Quest("C", true, false, 0, false, false));

        // A recibe lo de B, lo junta y, como sabía más, se lo manda; B lo junta con lo suyo
        var atA = (JObject) b.DeepClone();
        Assert(QuestJson.Merge(atA, a), "A no avisó de lo que sabía");
        var atB = (JObject) atA.DeepClone();
        Assert(!QuestJson.Merge(atB, b), "B volvió a avisar (rebotaría)");
        Assert(JToken.DeepEquals(atA, atB), "A y B no acabaron con lo mismo");
        var again = (JObject) atA.DeepClone();
        Assert(!QuestJson.Merge(again, atA), "juntar con lo mismo avisó de un cambio");
    }

    private static void QuestCountClamped() {
        var data = JObject.Parse("{\"a\":5,\"b\":4294967296,\"c\":-4294967296,\"d\":123456789012345678901234567890," +
                                 "\"e\":-123456789012345678901234567890,\"f\":\"7\",\"g\":2.5,\"h\":null}");
        Assert(QuestJson.ReadInt(data["a"], 0, 1000) == 5, "un valor normal cambió");
        Assert(QuestJson.ReadInt(data["b"], 0, 1000) == 1000, "más que un int no se acotó al máximo");
        Assert(QuestJson.ReadInt(data["c"], 0, 1000) == 0, "menos que un int no se acotó al mínimo");
        Assert(QuestJson.ReadInt(data["d"], 0, 1000) == 1000, "más que un long no se acotó al máximo");
        Assert(QuestJson.ReadInt(data["e"], 0, 1000) == 0, "menos que un long no se acotó al mínimo");
        Assert(QuestJson.ReadInt(data["f"], 0, 1000) == 0, "un texto no valió el mínimo");
        Assert(QuestJson.ReadInt(data["g"], 0, 1000) == 0, "un decimal no valió el mínimo");
        Assert(QuestJson.ReadInt(data["h"], 0, 1000) == 0, "null no valió el mínimo");
        Assert(QuestJson.ReadInt(data["falta"], 0, 1000) == 0, "lo que falta no valió el mínimo");
        Assert(QuestJson.ReadInt(data["b"], 0, int.MaxValue) == int.MaxValue, "sin tope propio no se quedó en int.MaxValue");
    }

    private static void CharacterKeyIsValidAndRandom() {
        var keys = Enumerable.Range(0, 50).Select(_ => CharacterKey.New()).ToList();
        Assert(keys.All(CharacterKey.IsValid), "una clave nueva no pasó la validación");
        Assert(keys.Distinct().Count() == keys.Count, "se repitió una clave al azar");
    }

    private static void CharacterKeyRejectsBadValues() {
        // Todo lo que podría salirse de la carpeta del mundo o no ser una clave
        var bad = new[] {
            null, string.Empty, "abc", new string('a', 31), new string('a', 33), new string('A', 32), new string('g', 32),
            new string('a', 31) + "/", new string('a', 31) + "\\", new string('a', 31) + "\0", new string('a', 31) + " ",
            new string('a', 30) + ".."
        };
        foreach (var key in bad) {
            Assert(!CharacterKey.IsValid(key), $"se aceptó una clave no válida: '{key}'");
        }

        Assert(CharacterKey.IsValid("0123456789abcdef0123456789abcdef"), "se rechazó una clave válida");
    }

    private static void GzipRoundTrip() {
        const string text = "{\"playerData\":{\"respawnScene\":\"Bone_01\",\"nota\":\"cámara, canción, ñandú\"}}";
        var back = GzipText.Decompress(GzipText.Compress(text), 1024);
        Assert(back == text, "el texto no volvió igual");
    }

    private static void GzipRejectsBomb() {
        // 8 MB de la misma letra caben en unos KB comprimidos: con un tope de 1 MB tiene que rechazarse
        var bomb = GzipText.Compress(new string('a', 8 * 1024 * 1024));
        Assert(bomb.Length < 64 * 1024, $"la bomba no comprime tanto como se esperaba ({bomb.Length} bytes)");
        var rejected = false;
        try {
            GzipText.Decompress(bomb, 1024 * 1024);
        } catch (InvalidDataException) {
            rejected = true;
        }

        Assert(rejected, "se descomprimió algo que pasa del tope");
        Assert(GzipText.Decompress(bomb, 16 * 1024 * 1024).Length == 8 * 1024 * 1024, "con tope suficiente no se descomprimió entero");
    }

    private static void GzipRejectsGarbage() {
        var rejected = false;
        try {
            GzipText.Decompress(Encoding.UTF8.GetBytes("esto no es gzip"), 1024);
        } catch (InvalidDataException) {
            rejected = true;
        }

        Assert(rejected, "datos que no son gzip no lanzaron InvalidDataException");
    }
}
