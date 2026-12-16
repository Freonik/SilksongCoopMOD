using SilksongCoop.Session;

namespace SilksongCoop.Tests;

/// <summary>Ventana de golpes aplicados: un golpe que llega dos veces en un traspaso se cuenta una sola.</summary>
public static partial class Program {
    private static void RunHitWindowTests() {
        Run("Golpes: el mismo golpe dos veces se aplica una", HitWindowDuplicate);
        Run("Golpes: desordenados se aplican todos, una vez cada uno", HitWindowOutOfOrder);
        Run("Golpes: uno demasiado viejo se da por aplicado y una cuenta nueva empieza de cero", HitWindowTooOld);
        Run("Golpes: la ventana del traspaso se suma a la de aquí", HitWindowMerge);
        Run("Golpes: cada jugador lleva su cuenta", HitWindowMultipleHitters);
        Run("Golpes: sin número no se comprueba", HitWindowSeqZero);
        Run("Golpes: la ventana de ida y vuelta, y la cortada se descarta", HitWindowRoundTrip);
        Run("Golpes: los de la Hornet de aquí ya contados en la vida", HitWindowMarkThrough);
        Run("Golpes: el desbordamiento del número sigue contando", HitWindowWraps);
    }

    private static void HitWindowDuplicate() {
        var window = new HitWindow();
        Assert(window.Mark(2, 10), "el primer golpe no se aplicó");
        Assert(!window.Mark(2, 10), "el mismo golpe se aplicó dos veces");
        Assert(window.Contains(2, 10), "no recuerda el golpe aplicado");
        Assert(!window.Contains(2, 11), "recuerda un golpe que no llegó");
    }

    private static void HitWindowOutOfOrder() {
        var window = new HitWindow();
        foreach (var seq in new uint[] { 5, 3, 8, 4, 7, 6 }) {
            Assert(window.Mark(2, seq), $"el golpe {seq} desordenado no se aplicó");
        }

        foreach (var seq in new uint[] { 3, 4, 5, 6, 7, 8 }) {
            Assert(!window.Mark(2, seq), $"el golpe {seq} se aplicó dos veces");
        }

        // El 1 y el 2 no llegaron: aún valen
        Assert(window.Mark(2, 2) && window.Mark(2, 1), "un golpe atrasado que no se había aplicado se descartó");
    }

    private static void HitWindowTooOld() {
        var window = new HitWindow();
        Assert(window.Mark(2, 1000), "el primer golpe no se aplicó");
        Assert(window.Mark(2, 1000 - HitWindow.Span + 1), "el último que cabe en la ventana se descartó");
        Assert(!window.Mark(2, 1000 - HitWindow.Span), "uno más viejo que la ventana se aplicó");
        Assert(window.Contains(2, 1000 - HitWindow.Span), "uno más viejo que la ventana no cuenta como aplicado");

        // Un salto grande hacia delante olvida lo anterior
        Assert(window.Mark(2, 1000 + HitWindow.Span + 5), "el salto adelante no se aplicó");
        Assert(!window.Mark(2, 1000), "el viejo tras el salto se aplicó");

        // Muy atrás es otra cuenta (volvió a conectarse, o el número de jugador lo tiene otro): empieza de nuevo
        Assert(!window.Mark(2, 3), "uno viejo pero no tanto como para ser otra cuenta se aplicó");
        Assert(window.Mark(2, 3 + HitWindow.RestartGap * 2), "el salto adelante no se aplicó");
        Assert(window.Mark(2, 3), "una cuenta nueva quedó bloqueada por la vieja");
        Assert(!window.Mark(2, 3), "la cuenta nueva no se recuerda");
        Assert(window.Mark(2, 4), "la cuenta nueva no sigue");
    }

    private static void HitWindowMerge() {
        // El dueño anterior aplicó 10, 11 y 13; el nuevo había aplicado el 12 (reenviado) y el 40 de otro jugador
        var old = new HitWindow();
        old.Mark(2, 10);
        old.Mark(2, 11);
        old.Mark(2, 13);
        var mine = new HitWindow();
        mine.Mark(2, 12);
        mine.Mark(3, 40);
        mine.Merge(old);
        foreach (var seq in new uint[] { 10, 11, 12, 13 }) {
            Assert(!mine.Mark(2, seq), $"el golpe {seq} se aplicaría otra vez tras sumar la ventana");
        }

        Assert(!mine.Mark(3, 40), "la suma borró lo del otro jugador");
        Assert(mine.Mark(2, 9) && mine.Mark(2, 14), "la suma dio por aplicados golpes que nadie aplicó");

        // Al revés: la de aquí va por delante de la que llega
        var ahead = new HitWindow();
        ahead.Mark(2, 100);
        var behind = new HitWindow();
        behind.Mark(2, 90);
        behind.Mark(2, 95);
        ahead.Merge(behind);
        Assert(!ahead.Mark(2, 90) && !ahead.Mark(2, 95) && !ahead.Mark(2, 100), "la suma perdió golpes de la más vieja");
        Assert(ahead.Mark(2, 99), "la suma marcó uno que nadie aplicó");

        // Muy lejos (más que la ventana): queda la más nueva
        var far = new HitWindow();
        far.Mark(2, 10);
        var near = new HitWindow();
        near.Mark(2, 10 + HitWindow.Span * 2);
        far.Merge(near);
        Assert(!far.Mark(2, 10 + HitWindow.Span * 2), "la suma no tomó la ventana más nueva");

        // Sumarse consigo misma o con nada no cambia nada
        far.Merge(far);
        far.Merge(null);
        Assert(far.Count == 1, "sumarse consigo misma añadió jugadores");
    }

    private static void HitWindowMultipleHitters() {
        var window = new HitWindow();
        // Cada PC lleva su propio número: el mismo número de dos jugadores son golpes distintos
        Assert(window.Mark(2, 7) && window.Mark(3, 7) && window.Mark(4, 7), "el mismo número de otro jugador se descartó");
        Assert(!window.Mark(3, 7), "el golpe repetido de un jugador se aplicó");
        Assert(window.Count == 3, "no lleva una cuenta por jugador");

        // Llena: se va el que lleva más tiempo sin pegar
        for (ushort origin = 10; origin < 10 + HitWindow.MaxHitters; origin++) {
            window.Mark(origin, 1);
        }

        Assert(window.Count == HitWindow.MaxHitters, "pasó del máximo de jugadores");
        Assert(!window.Contains(2, 7), "no se fue el que llevaba más tiempo sin pegar");
        Assert(window.Contains(10 + HitWindow.MaxHitters - 1, 1), "se fue el último que pegó");
    }

    private static void HitWindowSeqZero() {
        var window = new HitWindow();
        Assert(window.Mark(2, 0) && window.Mark(2, 0), "un golpe sin número se descartó");
        Assert(window.Count == 0 && !window.Contains(2, 0), "un golpe sin número se apuntó");
        window.MarkThrough(2, 0);
        Assert(window.Count == 0, "dar por aplicados hasta el 0 apuntó algo");
    }

    private static void HitWindowRoundTrip() {
        var window = new HitWindow();
        window.Mark(2, 10);
        window.Mark(2, 12);
        window.Mark(3, 99);
        var buffer = new byte[256];
        var writer = NewReviveWriter(buffer);
        window.Write(writer);
        Assert(writer.Length == 1 + 2 * HitWindow.LaneBytes, "la ventana ocupa lo que no debe");
        var read = new HitWindow();
        Assert(read.Read(NewReviveReader(buffer, writer.Length)), "la ventana se rechazó");
        Assert(read.Count == 2 && !read.Mark(2, 10) && !read.Mark(2, 12) && read.Mark(2, 11) && !read.Mark(3, 99),
            "la ventana no llegó igual");

        // Con menos sitio van los que pegaron hace menos
        writer = NewReviveWriter(buffer);
        window.Write(writer, 1);
        Assert(read.Read(NewReviveReader(buffer, writer.Length)) && read.Count == 1 && read.Contains(3, 99),
            "con sitio para uno no fue el último que pegó");

        // Cortada o con demasiados: se descarta entera
        writer = NewReviveWriter(buffer);
        window.Write(writer);
        Assert(!read.Read(NewReviveReader(buffer, writer.Length - 1)) && read.Count == 0, "aceptó una ventana cortada");
        writer = NewReviveWriter(buffer);
        writer.WriteByte(HitWindow.MaxHitters + 1);
        Assert(!read.Read(NewReviveReader(buffer, writer.Length)), "aceptó demasiados jugadores");

        var copy = window.Clone();
        Assert(copy.Count == 2 && copy.Contains(2, 12) && !copy.Contains(2, 11), "la copia no es igual");
    }

    private static void HitWindowMarkThrough() {
        var window = new HitWindow();
        window.Mark(2, 50);
        window.MarkThrough(2, 40);
        for (uint seq = 40; seq > 40 - 10; seq--) {
            Assert(!window.Mark(2, seq), $"el golpe {seq} ya contado se aplicaría");
        }

        Assert(window.Mark(2, 45), "dio por aplicado uno posterior");
        window.MarkThrough(3, 7);
        Assert(!window.Mark(3, 7) && !window.Mark(3, 1) && window.Mark(3, 8), "hasta el 7 de otro jugador no quedó contado");
        window.MarkThrough(2, 60);
        Assert(!window.Mark(2, 49) && !window.Mark(2, 60) && window.Mark(2, 61), "hasta el 60 no quedó contado");
    }

    private static void HitWindowWraps() {
        var window = new HitWindow();
        Assert(window.Mark(2, uint.MaxValue - 1) && window.Mark(2, uint.MaxValue), "antes del desbordamiento");
        Assert(window.Mark(2, 1) && window.Mark(2, 2), "tras el desbordamiento no siguió");
        Assert(!window.Mark(2, uint.MaxValue) && !window.Mark(2, uint.MaxValue - 1), "tras el desbordamiento olvidó los de antes");
    }
}
