using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using SilksongCoop.Session;
using SilksongCoop.Util;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Intros de jefe que se repiten al volver a entrar por la puerta, cuando la pelea ya va en otro PC. En Abyss_Cocoon, quien
/// entra después de morir cae por <c>door_entry</c> y el «Intro Control» de su sala hace la reaparición de Lace: la saca
/// de nuevo, le quita el mando a Hornet y mueve al jefe. Con la pelea en marcha en el PC del otro, eso salía mal:
/// <list type="bullet">
/// <item>en su pantalla salía la intro mientras el otro ya peleaba;</item>
/// <item>la intro reclamaba a Lace para su escena y se la quitaba al que peleaba;</item>
/// <item>y si se le saltaba la intro al cargar, la caída por la puerta le dejaba sin HUD ni mando, porque en la
/// reaparición es la intro quien se los devuelve.</item>
/// </list>
/// Ahora quien mueve la pelea le dice el estado de esa intro, y aquí se espera a que Hornet termine de caer (el evento de
/// la puerta, «HORNET ENTERED»). En vez de la reaparición se va al tramo corto del propio juego para volver a la pelea:
/// quita la oscuridad, título, la pose de Hornet y el mando de vuelta. No toca al jefe, así que no se lo quita a nadie.
/// </summary>
internal sealed partial class EnemySync {
    private sealed class KnownLateIntro {
        public string Scene;
        public string Object;
        public string FsmName;

        /// <summary>Estados en que la intro de quien llega aún no empezó (al cargar, hasta que acaba de caer).</summary>
        public string[] BeforeStates;

        /// <summary>Estado en que espera el evento de la puerta.</summary>
        public string WaitState;

        public string Event;

        /// <summary>A dónde va en vez de la intro.</summary>
        public string ToState;

        /// <summary>Estados de la pelea ya empezada en el PC de quien la mueve.</summary>
        public string[] FightStates;

        public string Label;
    }

    private static readonly KnownLateIntro[] KnownLateIntros = {
        new() {
            Scene = "Abyss_Cocoon", Object = "Intro Control", FsmName = "Control",
            BeforeStates = new[] { "Init", "Check Encountered", "Encountered" },
            WaitState = "Encountered", Event = "HORNET ENTERED", ToState = "Darkness Out",
            FightStates = new[] { "Begin Battle", "Begin Battle 2" },
            Label = "Lace perdida"
        }
    };

    /// <summary>Intros de esta sala que se saltan cuando Hornet acabe de entrar (la pelea ya va en otro PC).</summary>
    private readonly Dictionary<Fsm, KnownLateIntro> _lateIntros = new();

    /// <summary>Intro que se cambia en el próximo frame (no dentro del evento que la iba a empezar).</summary>
    private readonly List<KeyValuePair<Fsm, KnownLateIntro>> _lateIntrosDue = new();

    /// <summary>Alguien de la sala dijo que la pelea ya va en su PC (no se le reclaman jefes para una escena de aquí).</summary>
    private bool _fightElsewhere;

    private KnownLateIntro FindLateIntro(PlayMakerFSM fsm) {
        if (fsm == null) {
            return null;
        }

        foreach (var known in KnownLateIntros) {
            if (known.Scene == _scene && known.Object == fsm.name && known.FsmName == fsm.FsmName) {
                return known;
            }
        }

        return null;
    }

    /// <summary>En quien mueve la pelea: las intros conocidas que ya llegaron a la pelea, para quien entra tarde.</summary>
    private void AddLateIntroStates(List<KeyValuePair<uint, string>> fsms) {
        foreach (var pair in _roomFsms) {
            var fsm = pair.Value;
            var known = FindLateIntro(fsm);
            if (known == null || fsms.Count >= MaxFightEntries || Array.IndexOf(known.FightStates, fsm.ActiveStateName) < 0) {
                continue;
            }

            var already = false;
            foreach (var entry in fsms) {
                already |= entry.Key == pair.Key;
            }

            if (!already) {
                fsms.Add(new KeyValuePair<uint, string>(pair.Key, fsm.ActiveStateName));
            }
        }
    }

    /// <summary>
    /// En quien entra tarde, antes de poner una FSM de la sala en el estado de otro PC: si es una intro conocida, no se
    /// salta al cargar (la caída por la puerta le quitaría el HUD y el mando), sino cuando Hornet acaba de entrar. Devuelve
    /// si la FSM era una intro conocida (ya resuelta aquí).
    /// </summary>
    private bool HandleLateIntro(SessionPlayer from, PlayMakerFSM fsm, string state) {
        var known = FindLateIntro(fsm);
        if (known == null) {
            return false;
        }

        var current = fsm.ActiveStateName;
        if (Array.IndexOf(known.FightStates, state) < 0) {
            // Allí aún va la intro: esa escena la siguen los demás PC como cualquier otra
            return true;
        }

        if (Array.IndexOf(known.BeforeStates, current) >= 0) {
            _lateIntros[fsm.Fsm] = known;
            Log.Info($"Entra tarde: la pelea de {known.Label} ya va en el PC de {from.Id}; aquí no se repite su intro " +
                     $"({fsm.name}/{fsm.FsmName} en {current}): al acabar de entrar va a {known.ToState}");
            return true;
        }

        if (Array.IndexOf(known.FightStates, current) >= 0 || current == known.ToState) {
            return true;
        }

        // La intro ya empezó aquí: se corta y se va al tramo corto
        _lateIntrosDue.Add(new KeyValuePair<Fsm, KnownLateIntro>(fsm.Fsm, known));
        Log.Info($"Entra tarde: la intro de {known.Label} iba por {current} aquí y la pelea ya va en el PC de {from.Id}: " +
                 $"se corta y va a {known.ToState}");
        return true;
    }

    /// <summary>En el gancho de eventos: el evento que empezaría la intro de quien entra tarde se cambia por el tramo corto.</summary>
    private bool RedirectLateIntro(Fsm fsm, object[] args) {
        if (fsm == null || !_lateIntros.TryGetValue(fsm, out var known) || args.Length == 0 || args[0] is not FsmEvent fsmEvent ||
            fsmEvent.Name != known.Event || fsm.ActiveStateName != known.WaitState) {
            return false;
        }

        _lateIntros.Remove(fsm);
        _lateIntrosDue.Add(new KeyValuePair<Fsm, KnownLateIntro>(fsm, known));
        return true;
    }

    /// <summary>Llamar cada frame: las intros que tocaba cambiar.</summary>
    private void ApplyLateIntros() {
        if (_lateIntrosDue.Count == 0) {
            return;
        }

        var due = _lateIntrosDue.ToArray();
        _lateIntrosDue.Clear();
        foreach (var pair in due) {
            var fsm = pair.Key;
            var known = pair.Value;
            if (fsm == null || fsm.GetState(known.ToState) == null) {
                continue;
            }

            _applyingRoomEvent = true;
            try {
                var from = fsm.ActiveStateName;
                fsm.SetState(known.ToState);
                MarkFightMoved(fsm);
                _lateJoins++;
                Log.Info($"Entra tarde: {known.Label} sin su intro ({from} → {known.ToState}); Hornet se une a la pelea en marcha");
            } catch (Exception e) {
                Log.Error($"Saltar la intro de {known.Label}", e);
            } finally {
                _applyingRoomEvent = false;
            }
        }
    }

    private void ClearLateIntros() {
        _lateIntros.Clear();
        _lateIntrosDue.Clear();
        _fightElsewhere = false;
    }
}

internal sealed partial class EnemySync {
    /// <summary>
    /// Hay una pelea en marcha en esta sala: una arena empezada y sin terminar, o un jefe vivo con la pelea ya movida
    /// (un evento de sala de la pelea pasó aquí). El guardado automático espera a que acabe, como el juego, que nunca
    /// guarda a mitad de una pelea: si no, el mundo podía quedar guardado con la arena a medias.
    /// </summary>
    internal static bool FightInProgress {
        get {
            var sync = _current;
            if (sync == null) {
                return false;
            }

            foreach (var battle in sync._battles.Values) {
                if (battle != null && BattleStarted(battle) && !BattleCompleted(battle)) {
                    return true;
                }
            }

            // En quien mueve al jefe la pelea suele empezar sola (la intro llega al final sin eventos de sala): cuenta también
            // un jefe vivo que ya recibió daño. No se mira solo su estado: muchos esperan en «Idle» antes de la pelea, y la
            // sala no se guardaría nunca
            var moved = sync._fightMoved.Count > 0 || sync._fightElsewhere;
            foreach (var enemy in sync._enemies.Values) {
                if (enemy.CalmStates == null || enemy.Dead) {
                    continue;
                }

                if (moved || (enemy.Health != null && enemy.Health.hp < enemy.InitialHp)) {
                    return true;
                }
            }

            return false;
        }
    }
}
