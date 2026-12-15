using System;

namespace SilksongCoop.Game.Players;

/// <summary>
/// Búfer de interpolación de un jugador remoto (sin Unity, se prueba fuera del juego). Guarda los últimos estados
/// ordenados por el tick del remitente y dibuja al jugador un poco en el pasado, entre dos estados reales, para que
/// el movimiento sea continuo aunque los paquetes lleguen a destiempo o se pierda alguno.
/// <para>
/// Reloj: cada llegada da una medida de "tick local − tick del remitente"; la menor es la de los paquetes que llegaron
/// sin retraso extra. El retraso de dibujo se adapta a la variación observada (más variación, más margen) y el reloj de
/// dibujo se acerca a su objetivo acelerando o frenando un poco, nunca a saltos, para no dar tirones.
/// </para>
/// </summary>
internal sealed class SnapshotBuffer {
    private const int Capacity = 64;

    /// <summary>Ticks por segundo del remitente.</summary>
    private const double TickRate = 60;

    /// <summary>Retraso mínimo y máximo de dibujo, en ticks.</summary>
    private const double MinDelay = 1.5;

    /// <summary>Retraso mínimo de este búfer: el de los jugadores o, si el remitente manda menos a menudo, más.</summary>
    private readonly double _minDelay;

    /// <param name="minDelay">
    /// Retraso mínimo de dibujo, en ticks. Tiene que pasar del intervalo entre estados: los enemigos llegan cada 2 ticks y
    /// con 1,5 el dibujo adelantaba al último, seguía su velocidad y luego corregía de golpe.
    /// </param>
    /// <param name="waitForLate">
    /// Si el siguiente estado tarda en pleno movimiento, el dibujo espera en el último (hasta <see cref="MaxWait"/> ticks)
    /// y luego recupera el retraso un 10 % más rápido, en vez de seguir su velocidad. Para los enemigos: un golpe que los
    /// frena o los hace volver de golpe no se adivina, y al seguir la velocidad la cabeza del Cuarto Coro se pasaba hasta
    /// 1,5 unidades del sitio donde paró y volvía (el tirón).
    /// </param>
    public SnapshotBuffer(double minDelay = MinDelay, bool waitForLate = false) {
        _minDelay = Math.Max(MinDelay, Math.Min(MaxDelay, minDelay));
        _delay = Math.Max(3, _minDelay);
        _waitForLate = waitForLate;
    }

    private readonly bool _waitForLate;

    /// <summary>Ticks que el dibujo espera en el último estado, en pleno movimiento, a que llegue el siguiente.</summary>
    private const double MaxWait = 6;

    /// <summary>Margen, en ticks, que se suma al retraso tras esperar a un estado tardío.</summary>
    private const double WaitMargin = 0.5;

    private const double MaxDelay = 12;

    /// <summary>Más allá de esta diferencia, el reloj de dibujo salta en vez de acercarse poco a poco.</summary>
    private const double SnapThreshold = 30;

    /// <summary>Distancia entre dos estados seguidos a partir de la cual puede ser un salto (no se interpola).</summary>
    private const float TeleportDistance = 4f;

    /// <summary>
    /// Velocidad (unidades por tick) que nada recorre andando: entre estados separados por un hueco (un parón del
    /// remitente), el salto se mide con ella y no solo con <see cref="TeleportDistance"/>.
    /// </summary>
    private const float TeleportSpeed = 1.5f;

    /// <summary>Ticks que se puede adelantar el dibujo al último estado conocido, siguiendo su velocidad.</summary>
    private const double MaxExtrapolation = 3;

    private readonly PlayerSnapshot[] _items = new PlayerSnapshot[Capacity];
    private int _count;

    private bool _hasClock;
    private double _offset;
    private double _jitterPeak;
    private double _delay = 3;
    private bool _startAtNewest;
    private double _renderTick;
    private double _lastTime;

    /// <summary>Retraso de dibujo actual, en ticks.</summary>
    public double Delay => _delay;

    /// <summary>Tick del remitente que se está dibujando (los efectos esperan a que llegue el suyo).</summary>
    public double RenderTick => _renderTick;

    /// <summary>
    /// Cuánto va por detrás lo que se dibuja del último estado que el remitente podría haber mandado ya, en segundos, sin
    /// contar la latencia mínima de la red (la mitad del ping, que suma quien lo usa).
    /// </summary>
    public double RenderLagSeconds(double time) => _hasClock ? Math.Max(0, time * TickRate - _offset - _renderTick) / TickRate : 0;

    /// <summary>Variación observada de las llegadas, en ticks.</summary>
    public double Jitter => _jitterPeak;

    public int Count => _count;

    /// <summary>Diagnóstico: veces que se dibujó más allá del último estado (siguiendo su velocidad o parado).</summary>
    public int BeyondNewest { get; private set; }

    /// <summary>Diagnóstico: cuadros en los que el dibujo esperó a un estado que llegaba tarde.</summary>
    public int Waits { get; private set; }

    /// <summary>Diagnóstico: veces que el reloj de dibujo saltó.</summary>
    public int Snaps { get; private set; }

    /// <summary>El último estado recibido (el más reciente, sin el retraso de dibujo).</summary>
    /// <returns>false si aún no hay estados.</returns>
    public bool TryGetNewest(out PlayerSnapshot newest) {
        newest = _count > 0 ? _items[_count - 1] : default;
        return _count > 0;
    }

    /// <summary>Vacía el búfer (otro remitente, otra sala, otro dueño).</summary>
    /// <param name="startAtNewest">
    /// Empezar a dibujar en el primer estado que llegue, no un poco antes, y quedarse atrás poco a poco (un 10 % más lento
    /// durante medio segundo): un enemigo que este PC movía y pasa al otro no retrocede de golpe al pasado del otro PC.
    /// </param>
    public void Clear(bool startAtNewest = false) {
        _count = 0;
        _hasClock = false;
        _startAtNewest = startAtNewest;
        _jitterPeak = 0;
        _delay = Math.Max(3, _minDelay);
    }

    /// <summary>
    /// Añade un estado recibido en el instante local <paramref name="time"/> (segundos). Con
    /// <paramref name="timingReliable"/> en false (el frame local fue un parón, p. ej. al cargar una sala) la llegada no
    /// cuenta como variación de la red: el retraso lo causó este PC, no la conexión.
    /// </summary>
    public void Add(in PlayerSnapshot snapshot, double time, bool timingReliable = true, uint holdGapTicks = 0) {
        // El remitente volvió a empezar (reinició el juego): se descarta lo anterior
        if (_count > 0 && snapshot.Tick + 600 < _items[_count - 1].Tick) {
            Clear();
        }

        // Un remitente que no manda lo que no cambia (los enemigos): un hueco antes del nuevo es que estuvo quieto. Sin
        // un estado quieto justo antes, se interpolaba todo el hueco y, como se dibuja casi al final, recorría de golpe
        // casi todo el camino en un cuadro (la cabeza del Cuarto Coro al empezar un ataque tras estar quieta)
        // Solo si estaba quieto de verdad: los dos últimos en el mismo sitio (el remitente manda siempre el primer estado
        // quieto). Un hueco en pleno movimiento (un parón del remitente) no es quietud: meter ahí el último lo hacía volver
        // atrás
        if (holdGapTicks > 0 && _count > 1) {
            ref var last = ref _items[_count - 1];
            if (snapshot.Tick > last.Tick + holdGapTicks && Distance(_items[_count - 2], last) < 0.001f &&
                Distance(last, snapshot) > 0.001f) {
                var held = last;
                held.Tick = snapshot.Tick - holdGapTicks;
                AddOrdered(held);
            }
        }

        UpdateClock(snapshot.Tick, time, timingReliable);
        AddOrdered(snapshot);
    }

    /// <summary>Inserción ordenada (los no fiables pueden llegar desordenados); los repetidos se ignoran.</summary>
    private void AddOrdered(in PlayerSnapshot snapshot) {
        var index = _count;
        while (index > 0 && _items[index - 1].Tick > snapshot.Tick) {
            index--;
        }

        if (index > 0 && _items[index - 1].Tick == snapshot.Tick) {
            return;
        }

        if (_count == Capacity) {
            if (index == 0) {
                return;
            }

            Array.Copy(_items, 1, _items, 0, Capacity - 1);
            _count--;
            index--;
        }

        if (index < _count) {
            Array.Copy(_items, index, _items, index + 1, _count - index);
        }

        _items[index] = snapshot;
        _count++;
    }

    private void UpdateClock(uint tick, double time, bool timingReliable) {
        var sample = time * TickRate - tick;
        if (!_hasClock) {
            _hasClock = true;
            _offset = sample;
            _renderTick = _startAtNewest ? tick : tick - _delay;
            _startAtNewest = false;
            _lastTime = time;
            return;
        }

        if (sample < _offset) {
            // Llegó antes que nunca: esa es la latencia real
            _offset = sample;
        } else if (timingReliable) {
            // Deriva lenta hacia arriba (relojes que no van igual, la ruta se volvió más lenta)
            _offset += (sample - _offset) * 0.002;
        } else {
            return;
        }

        // Pico de variación con olvido lento
        var late = sample - _offset;
        _jitterPeak = late > _jitterPeak ? late : _jitterPeak * 0.995;
        var targetDelay = Math.Min(MaxDelay, Math.Max(_minDelay, 1 + _jitterPeak * 1.25));
        _delay += (targetDelay - _delay) * 0.05;
    }

    /// <summary>
    /// Avanza el reloj de dibujo hasta el instante <paramref name="time"/> y calcula cómo dibujar al jugador.
    /// </summary>
    /// <returns>false si aún no hay estados.</returns>
    public bool Sample(double time, out PlayerSnapshot result) {
        result = default;
        if (_count == 0) {
            return false;
        }

        var dt = Math.Max(0, time - _lastTime);
        _lastTime = time;
        var target = time * TickRate - _offset - _delay;
        var error = target - _renderTick;
        if (Math.Abs(error) > SnapThreshold) {
            _renderTick = target;
            Snaps++;
        } else {
            // Acercarse acelerando o frenando como mucho un 10%
            var rate = 1 + Math.Max(-0.1, Math.Min(0.1, error * 0.05));
            _renderTick += dt * TickRate * rate;
        }

        if (_waitForLate && _count > 1 && _renderTick > _items[_count - 1].Tick) {
            ref var newest = ref _items[_count - 1];
            // Solo en pleno movimiento (quieto, los dos últimos son el mismo sitio y no hay nada que esperar) y no para
            // siempre: un remitente parado mucho rato sigue sin estados
            if (Distance(_items[_count - 2], newest) > 0.001f && target - newest.Tick < MaxWait) {
                _renderTick = newest.Tick;
                Waits++;
                // El retraso no bastaba: más margen ya (como un estado tardío), para esperar una vez y no a cada estado
                var needed = _delay + (target - newest.Tick) + WaitMargin;
                if (needed > _delay) {
                    _delay = Math.Min(MaxDelay, needed);
                    _jitterPeak = Math.Max(_jitterPeak, (_delay - 1) / 1.25);
                }
            }
        }

        var render = _renderTick;

        // Se descartan los estados que ya no hacen falta: queda uno anterior al de dibujo, y siempre dos para poder
        // seguir la velocidad del último si no llegan más
        var drop = 0;
        while (drop + 2 < _count && _items[drop + 1].Tick <= render) {
            drop++;
        }

        if (drop > 0) {
            Array.Copy(_items, drop, _items, 0, _count - drop);
            _count -= drop;
        }

        if (_count == 1 || render <= _items[0].Tick) {
            result = _items[0];
            return true;
        }

        ref var a = ref _items[0];
        ref var b = ref _items[1];
        result = a;
        var span = (double) (b.Tick - a.Tick);
        // Un salto es mucha distancia en poco tiempo. Con un umbral fijo, un parón del remitente en pleno movimiento (la
        // cabeza del Cuarto Coro recorre 6 en 12 ticks) se tomaba por salto: se quedaba en el de antes y luego avanzaba
        // de golpe, volviendo atrás si iba adelantado
        var gap = Distance(a, b);
        if (gap > TeleportDistance && gap > span * TeleportSpeed) {
            // Pasado el salto, el estado nuevo aunque no lleguen más (se quedan dos para seguir la velocidad y no se
            // descarta el anterior). Antes se quedaba en el de antes del salto hasta que llegara otro: un Mantis Lord
            // que se va y se esconde no cambia y no envía nada, y en el otro PC su último cuadro (la raya al irse) se
            // quedaba visible y quieto hasta que volvía a aparecer
            if (render >= b.Tick) {
                result = b;
            }

            return true;
        }

        var t = (render - a.Tick) / span;
        if (t > 1) {
            // Sin estados más nuevos: seguir un poco su velocidad si venían seguidos, y luego quedarse ahí (volver
            // atrás al último estado real sería un tirón)
            result = b;
            BeyondNewest++;
            if (span <= 3 && !_waitForLate) {
                var ahead = Math.Min(t - 1, MaxExtrapolation / span);
                result.X = (float) (b.X + (b.X - a.X) * ahead);
                result.Y = (float) (b.Y + (b.Y - a.Y) * ahead);
            }

            return true;
        }

        result.X = (float) (a.X + (b.X - a.X) * t);
        result.Y = (float) (a.Y + (b.Y - a.Y) * t);
        return true;
    }

    private static float Distance(in PlayerSnapshot a, in PlayerSnapshot b) {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        return (float) Math.Sqrt(dx * dx + dy * dy);
    }
}
