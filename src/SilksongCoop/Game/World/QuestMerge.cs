using System;

namespace SilksongCoop.Game.World;

/// <summary>El estado de una misión del grupo en un PC: lo que se mezcla con el de otro PC (lógica pura, con pruebas).</summary>
internal readonly struct QuestState {
    public readonly bool HasBeenSeen;
    public readonly bool IsAccepted;
    public readonly bool IsCompleted;
    public readonly bool WasEverCompleted;
    public readonly int CompletedCount;

    public QuestState(bool hasBeenSeen, bool isAccepted, bool isCompleted, bool wasEverCompleted, int completedCount) {
        HasBeenSeen = hasBeenSeen;
        IsAccepted = isAccepted;
        IsCompleted = isCompleted;
        WasEverCompleted = wasEverCompleted;
        CompletedCount = completedCount;
    }
}

/// <summary>
/// Mezcla de las misiones del grupo: antes el último dato recibido reemplazaba al otro y, si dos avanzaban misiones distintas a
/// la vez, una se perdía. Ahora se unen: lo visto, aceptado y terminado de cualquiera cuenta, y los contadores toman el mayor.
/// La mezcla es idempotente y, salvo en un caso, conmutativa, así que todos los PC convergen al mismo estado sin repetirse.
/// El caso: una misión que los dos ya terminaron alguna vez puede haberse vuelto a empezar (las repetibles, como los
/// encargos: el juego la deja aceptada y sin terminar al empezarla otra vez). Ahí aceptada y terminada no solo suben: manda
/// la copia con el contador mayor y, con el mismo, la que llegó (el último cambio, como antes de la mezcla).
/// </summary>
internal static class QuestMerge {
    /// <summary>Tope de un contador de veces completada (el mismo que acepta <see cref="IndividualQuests.Clean"/>).</summary>
    public const int MaxCount = 1000;

    /// <summary>Mezcla la copia de este PC (<paramref name="a"/>) con la que llegó de otro (<paramref name="b"/>).</summary>
    public static QuestState Merge(QuestState a, QuestState b) {
        var count = Math.Max(Clamp(a.CompletedCount), Clamp(b.CompletedCount));
        if (a.WasEverCompleted && b.WasEverCompleted) {
            // Ya terminada en los dos: unir «terminada» impedía volver a empezarla (el otro PC la devolvía terminada a quien
            // la acababa de aceptar otra vez). Manda la copia más avanzada; con el mismo contador, la que llegó
            var from = Clamp(a.CompletedCount) > Clamp(b.CompletedCount) ? a : b;
            return new QuestState(a.HasBeenSeen || b.HasBeenSeen, from.IsAccepted, from.IsCompleted, true, count);
        }

        var completed = a.IsCompleted || b.IsCompleted;
        return new QuestState(
            a.HasBeenSeen || b.HasBeenSeen,
            // Una terminada también se aceptó: no queda «terminada y sin aceptar» por venir de dos PC distintos
            a.IsAccepted || b.IsAccepted || completed,
            completed,
            a.WasEverCompleted || b.WasEverCompleted || completed,
            count);
    }

    private static int Clamp(int count) => Math.Max(0, Math.Min(MaxCount, count));
}
