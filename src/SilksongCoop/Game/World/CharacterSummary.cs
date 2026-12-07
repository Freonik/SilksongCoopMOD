using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace SilksongCoop.Game.World;

/// <summary>
/// Lo principal del progreso de un personaje, leído de su JSON (el de un invitado en <c>players/</c> o el
/// <c>playerData</c> del mundo, que es el del anfitrión): para enseñarlo en las copias de seguridad, escribirlo en el
/// registro al guardar y cargar, y notar cuándo un personaje llega con menos de lo que tenía.
/// </summary>
internal sealed class CharacterSummary {
    /// <summary>Habilidades que cuentan (las mismas que lleva el personaje en <c>CharacterData</c>).</summary>
    private static readonly string[] AbilityFlags = {
        "hasSilkSpecial", "hasNeedleThrow", "hasThreadSphere", "hasParry", "hasHarpoonDash", "hasSilkCharge", "hasSilkBomb",
        "hasSilkBossNeedle", "hasNeedolin", "hasNeedolinMemoryPowerup", "hasDash", "hasBrolly", "hasWalljump",
        "hasDoubleJump", "hasChargeSlash", "hasSuperJump"
    };

    /// <summary>Segundos que el tiempo jugado puede bajar sin contar como pérdida (redondeos y guardados cruzados).</summary>
    private const float PlayTimeSlack = 120f;

    public float PlayTime { get; private set; }
    public int Masks { get; private set; }
    public int SilkMax { get; private set; }
    public int NeedleUpgrades { get; private set; }
    public int Abilities { get; private set; }
    public int Tools { get; private set; }

    /// <summary>Rosarios (el dinero del juego: el campo <c>geo</c>).</summary>
    public int Rosaries { get; private set; }

    public static CharacterSummary From(JObject data) {
        var summary = new CharacterSummary();
        if (data == null) {
            return summary;
        }

        summary.PlayTime = Number(data, "playTime");
        summary.Masks = (int) Number(data, "maxHealthBase");
        summary.SilkMax = (int) Number(data, "silkMax");
        summary.NeedleUpgrades = (int) Number(data, "nailUpgrades");
        summary.Abilities = AbilityFlags.Count(name => Flag(data, name));
        summary.Tools = UnlockedTools(data["Tools"]);
        summary.Rosaries = (int) Number(data, "geo");
        return summary;
    }

    /// <summary>Herramientas desbloqueadas: <c>Tools.savedData</c> es una lista de nombre y datos con <c>IsUnlocked</c>.</summary>
    private static int UnlockedTools(JToken tools) {
        if (tools?["savedData"] is not JArray list) {
            return 0;
        }

        return list.Count(entry => entry?["Data"]?["IsUnlocked"] is JValue { Type: JTokenType.Boolean } value && (bool) value);
    }

    /// <summary>
    /// Lo que <paramref name="after"/> tiene de menos frente a <paramref name="before"/>, en las cosas que en el juego no se
    /// pierden (vacío si nada). Los rosarios se gastan, así que no cuentan; una herramienta sí puede irse (un cambio de
    /// versión o de ajustes), por eso hace falta perder dos.
    /// </summary>
    public static List<string> Losses(CharacterSummary before, CharacterSummary after) {
        var losses = new List<string>();
        if (after.PlayTime < before.PlayTime - PlayTimeSlack) {
            losses.Add($"tiempo {FormatTime(before.PlayTime)} → {FormatTime(after.PlayTime)}");
        }

        Compare(losses, "máscaras", before.Masks, after.Masks, 1);
        Compare(losses, "seda", before.SilkMax, after.SilkMax, 1);
        Compare(losses, "aguja", before.NeedleUpgrades, after.NeedleUpgrades, 1);
        Compare(losses, "habilidades", before.Abilities, after.Abilities, 1);
        Compare(losses, "herramientas", before.Tools, after.Tools, 2);
        return losses;
    }

    private static void Compare(List<string> losses, string what, int before, int after, int threshold) {
        if (before - after >= threshold) {
            losses.Add($"{what} {before} → {after}");
        }
    }

    /// <summary>Para el registro (en español, como el resto del registro).</summary>
    public string ToLog() =>
        $"{FormatTime(PlayTime)}, {Masks} máscaras, {SilkMax} de seda, aguja +{NeedleUpgrades}, {Abilities} habilidades, " +
        $"{Tools} herramientas, {Rosaries} rosarios";

    public static string FormatTime(float seconds) {
        var minutes = (int) (Math.Max(0f, seconds) / 60);
        return minutes >= 60 ? $"{minutes / 60} h {minutes % 60:00} min" : $"{minutes} min";
    }

    private static float Number(JObject data, string name) {
        var token = data[name];
        if (token == null) {
            return 0f;
        }

        try {
            return token.Type is JTokenType.Integer or JTokenType.Float ? token.Value<float>() : 0f;
        } catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException) {
            return 0f;
        }
    }

    private static bool Flag(JObject data, string name) =>
        data[name] is JValue { Type: JTokenType.Boolean } value && (bool) value;
}
