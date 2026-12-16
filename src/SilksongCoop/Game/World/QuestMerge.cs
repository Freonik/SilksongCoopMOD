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
/// La mezcla es conmutativa, asociativa e idempotente, así que todos los PC convergen al mismo estado sin repetirse.
/// </summary>
internal static class QuestMerge {
    /// <summary>Tope de un contador de veces completada (el mismo que acepta <see cref="IndividualQuests.Clean"/>).</summary>
    public const int MaxCount = 1000;

    public static QuestState Merge(QuestState a, QuestState b) {
        var completed = a.IsCompleted || b.IsCompleted;
        return new QuestState(
            a.HasBeenSeen || b.HasBeenSeen,
            // Una terminada también se aceptó: no queda «terminada y sin aceptar» por venir de dos PC distintos
            a.IsAccepted || b.IsAccepted || completed,
            completed,
            a.WasEverCompleted || b.WasEverCompleted || completed,
            Math.Max(Clamp(a.CompletedCount), Clamp(b.CompletedCount)));
    }

    private static int Clamp(int count) => Math.Max(0, Math.Min(MaxCount, count));
}
