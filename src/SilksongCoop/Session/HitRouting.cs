namespace SilksongCoop.Session;

/// <summary>Qué hace un PC con un golpe a un enemigo que le llega de otro (no los avisos de efectos).</summary>
public enum HitRoute {
    /// <summary>No es para este PC.</summary>
    Ignore,

    /// <summary>Lo mueve este PC: se aplica (si la ventana de golpes no dice que ya se aplicó).</summary>
    Apply,

    /// <summary>Es o va a ser de este PC, pero aún no lo mueve: se guarda y se aplica al tomarlo.</summary>
    Queue,

    /// <summary>Iba para este PC, que ya lo soltó: se reenvía a quien lo mueve ahora.</summary>
    Forward
}

/// <summary>
/// La decisión de <c>EnemySync.OnHit</c>, sin Unity, para probar con un simulador todos los órdenes en que pueden llegar
/// el reparto, el golpe, el traspaso y el reenvío. Que un golpe no se cuente dos veces lo asegura la ventana
/// (<see cref="HitWindow"/>) al aplicarlo; esto solo decide el camino, sin perder ninguno.
/// </summary>
public static class HitRouting {
    /// <param name="me">Este PC.</param>
    /// <param name="addressee">A quién iba el golpe (quien lo movía según el que pegó o reenvió).</param>
    /// <param name="controller">Quién lo mueve según este PC.</param>
    /// <param name="puppet">Aquí es marioneta (también mientras se espera el traspaso).</param>
    /// <param name="releasedHere">Este PC lo movía y lo soltó, y no lo ha vuelto a tomar.</param>
    public static HitRoute Decide(ushort me, ushort addressee, ushort controller, bool puppet, bool releasedHere) {
        if (!puppet) {
            // Si el que pegó tenía al dueño anterior pero ahora lo muevo yo, el golpe vale igual
            return addressee == me || controller == me ? HitRoute.Apply : HitRoute.Ignore;
        }

        if (controller == me) {
            // Espero el traspaso: se aplica al tomarlo, después de la vida y la ventana del traspaso
            return HitRoute.Queue;
        }

        if (addressee != me) {
            return HitRoute.Ignore;
        }

        // Para mí, que ya no lo muevo: si lo solté, a quien lo mueve ahora (también si es el mismo que pegó: antes se
        // descartaba y ese golpe se perdía; la ventana del nuevo dueño evita contarlo dos veces). Si no lo solté, es que
        // el que pegó vio el reparto antes que yo: se guarda hasta que llegue
        return releasedHere ? HitRoute.Forward : HitRoute.Queue;
    }
}
