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
}
