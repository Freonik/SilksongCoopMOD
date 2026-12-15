using System;
using System.Collections.Generic;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Jefes: cambian de dueño solo en calma. El juego no marca a los jefes, así que se reconocen así:
/// <list type="bullet">
/// <item>tienen mucha vida (<see cref="BossMinHp"/>), o son el enemigo con más vida de una sala con pelea de jefe (una
/// FSM con <c>DisplayBossTitle</c> o que le manda «BATTLE START» a alguien). Así en la sala de la Reina Astilla cuenta
/// ella y no sus púas ni sus invocaciones;</item>
/// <item>y su FSM principal (la de más estados en el objeto con <c>HealthManager</c>) tiene algún estado de calma.</item>
/// </list>
/// Estados de calma: en reposo (<c>Idle</c>) o eligiendo el siguiente ataque (<c>Choice</c>, <c>Move Choice</c>,
/// <c>Range Check</c>...). Las elecciones dentro de un ataque (<c>Ptn Choice</c>, <c>L Choice</c>) no cuentan. El dueño
/// avisa en la guardia (bit 2) de que el jefe está a mitad de un ataque; mientras tanto no cambia de dueño, salvo que
/// el dueño se vaya o lleve demasiado tiempo así (<see cref="BossMaxWait"/>).
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Vida a partir de la cual un enemigo con estados de calma cuenta como jefe aunque su sala no tenga título.</summary>
    private const int BossMinHp = 200;

    /// <summary>
    /// Vida que el juego pone para que algo no se pueda matar: no es un jefe. El Bone Hunter Child que huye del campamento al
    /// empezar la arena de Ant_05b tiene 30 000 000 y su FSM se pone 9 999 999 en «Camp Leaver»; contado como jefe, al
    /// quedárselo otro PC sin traspaso se le hacía seguir desde «Idle» y peleaba sin poder morir (reporte del 14/12).
    /// </summary>
    private const int UnkillableHp = 1_000_000;

    /// <summary>Lo que tiene que estar otro más cerca para quitarle un jefe al dueño (más que un enemigo normal).</summary>
    private const float BossSwitchSeconds = 8f;

    /// <summary>Si en todo este tiempo no llega un momento de calma, cambia igual (un jefe que nunca para).</summary>
    private const float BossMaxWait = 15f;

    /// <summary>Hay alguna FSM que dirige una pelea de jefe en la sala (se mira al escanear, <see cref="ScanRoomFsms"/>).</summary>
    private bool _bossRoom;

    /// <summary>La mayor vida de los enemigos de la sala al escanearla.</summary>
    private int _roomMaxHp;

    /// <summary>En una sala de jefe, lo menos que tiene que tener el de más vida para ser el jefe.</summary>
    private const int BossRoomMinHp = 50;

    /// <summary>Si es jefe, cuál es su FSM principal y cuáles de sus estados son de calma.</summary>
    private void ClassifyBoss(Enemy enemy) {
        enemy.MainFsm = null;
        enemy.CalmStates = null;
        var strongest = _bossRoom && enemy.InitialHp >= _roomMaxHp && enemy.InitialHp >= BossRoomMinHp;
        if (enemy.InitialHp < BossMinHp && !strongest || enemy.InitialHp >= UnkillableHp) {
            return;
        }

        PlayMakerFSM main = null;
        var mostStates = 0;
        var candidates = enemy.Rig != null ? enemy.Rig.GetComponents<PlayMakerFSM>() : enemy.Root.GetComponents<PlayMakerFSM>();
        foreach (var fsm in candidates) {
            var count = fsm.FsmStates?.Length ?? 0;
            if (count > mostStates) {
                mostStates = count;
                main = fsm;
            }
        }

        if (main == null) {
            return;
        }

        HashSet<string> calm = null;
        foreach (var state in main.FsmStates) {
            if (IsCalmState(state.Name)) {
                (calm ??= new HashSet<string>()).Add(state.Name);
            }
        }

        if (calm == null) {
            return;
        }

        enemy.MainFsm = main;
        enemy.CalmStates = calm;
        Util.Log.Info($"Jefe {enemy.Root.name} (vida {enemy.InitialHp}): FSM {main.FsmName}, calma en {string.Join(", ", calm)}");
    }

    /// <summary>
    /// Si un estado de la FSM de un jefe es de calma por su nombre: reposo o elección del siguiente ataque. Sale de los
    /// jefes del juego: <c>Idle</c>, <c>Choice</c>, <c>Move Choice P1</c>, <c>Range Check</c>, <c>Distance Check</c>,
    /// <c>Close Range</c>, <c>Far Range</c>, <c>Near</c>/<c>Mid</c>/<c>Far</c>, <c>P1</c>, <c>Tele Or Idle</c>.
    /// </summary>
    internal static bool IsCalmState(string name) {
        if (string.IsNullOrEmpty(name)) {
            return false;
        }

        var lower = name.ToLowerInvariant();
        if (lower.Contains("idle")) {
            return !lower.Contains("stun");
        }

        if (lower == "choice" || lower.StartsWith("choice ", StringComparison.Ordinal) ||
            lower.StartsWith("move choice", StringComparison.Ordinal)) {
            return true;
        }

        if (lower.EndsWith("range check", StringComparison.Ordinal) || lower == "distance check" ||
            lower == "phase check" || lower == "range out") {
            return true;
        }

        if (lower is "near" or "mid" or "far") {
            return true;
        }

        if (lower.StartsWith("close range", StringComparison.Ordinal) || lower.StartsWith("far range", StringComparison.Ordinal)) {
            return lower.Length <= "close range f".Length;
        }

        return lower.Length == 2 && lower[0] == 'p' && char.IsDigit(lower[1]);
    }

    /// <summary>
    /// Este PC se queda con un jefe sin traspaso (quien lo movía se fue de la sala o se desconectó) a mitad de la pelea. En
    /// la marioneta su FSM principal estaba apagada y no avanzó: sigue en el estado en que se apagó, que suele ser el de
    /// antes de la pelea («Dormant» en Lace perdida, esperando el «START» de una intro que aquí ya pasó), y el jefe se
    /// quedaba quieto para siempre. Si la pelea ya empezó y no está en calma, va a su estado de calma, desde donde elige el
    /// siguiente ataque como en la pelea.
    /// </summary>
    private const float StaleBossMoved = 2f;

    private void ResumeStaleBoss(Enemy enemy) {
        var main = enemy.MainFsm;
        if (enemy.CalmStates == null || main == null || main.Fsm == null) {
            return;
        }

        var paused = main.ActiveStateName;
        if (string.IsNullOrEmpty(paused) || enemy.CalmStates.Contains(paused)) {
            return;
        }

        // La pelea ya empezó si en el PC de quien lo movía el jefe se movió de donde estaba al apagarse aquí (antes de la
        // pelea los jefes esperan quietos), recibió daño o pasó algo de la pelea en la sala
        var moved = enemy.Transform != null && enemy.PausedPosition.HasValue &&
                    Vector2.Distance(enemy.Transform.position, enemy.PausedPosition.Value) > StaleBossMoved;
        var started = moved || _fightMoved.Count > 0 || _fightElsewhere ||
                      (enemy.Health != null && enemy.Health.hp < enemy.InitialHp);
        if (!started) {
            Util.Log.Info($"{enemy.Root.name}: sin traspaso y sin pelea empezada, su FSM {main.FsmName} sigue en {paused}");
            return;
        }

        var calm = enemy.CalmStates.Contains("Idle") ? "Idle" : null;
        if (calm == null) {
            foreach (var state in enemy.CalmStates) {
                calm = state;
                break;
            }
        }

        if (calm == null || main.Fsm.GetState(calm) == null) {
            return;
        }

        try {
            main.Fsm.SetState(calm);
            Util.Log.Info($"{enemy.Root.name}: su FSM {main.FsmName} seguía en {paused}, donde se apagó al ser marioneta, con la pelea " +
                          $"en marcha: sigue desde {calm}");
        } catch (Exception e) {
            Util.Log.Warn($"{enemy.Root.name}: no pudo seguir la pelea desde {calm} ({e.Message})");
        }
    }

    /// <summary>Cada cuánto cambia de objetivo un jefe con varios jugadores cerca.</summary>
    private const float BossTurnSeconds = 12f;

    /// <summary>Hasta dónde cuenta un jugador para el turno (lejos, en otra punta de la sala, no se le persigue).</summary>
    private const float BossTurnRange = 20f;

    /// <summary>
    /// Turnos de ataque de un jefe (en el host, al repartir). El jefe ataca a la Hornet del PC que lo mueve, y el reparto
    /// solo lo pasaba al más cercano o al que le pegó; con los jugadores juntos se quedaba siempre con el mismo. Con dos o
    /// más jugadores cerca, tras <see cref="BossTurnSeconds"/> con uno pasa al siguiente que esté cerca, en un momento de
    /// calma (no a mitad de un ataque ni con alguien agarrado). Devuelve a quién pasa, o 0 si sigue el reparto normal.
    /// </summary>
    private ushort BossTurn(Enemy enemy, Vector2 at, float now) {
        if (enemy.CalmStates == null || _candidates.Count < 2) {
            return 0;
        }

        if (enemy.TurnOwner != enemy.Controller) {
            enemy.TurnOwner = enemy.Controller;
            enemy.TurnSince = now;
            return 0;
        }

        if (now - enemy.TurnSince < BossTurnSeconds || enemy.Busy) {
            return 0;
        }

        // El siguiente en el orden de los jugadores, entre los que están cerca: así van todos por turno
        ushort next = 0;
        ushort first = 0;
        foreach (var candidate in _candidates) {
            if (candidate.Key == enemy.Controller || Vector2.Distance(at, candidate.Value) > BossTurnRange ||
                AbsentFor(enemy, candidate.Key, now)) {
                continue;
            }

            if (first == 0 || candidate.Key < first) {
                first = candidate.Key;
            }

            if (candidate.Key > enemy.Controller && (next == 0 || candidate.Key < next)) {
                next = candidate.Key;
            }
        }

        next = next != 0 ? next : first;
        if (next == 0) {
            return 0;
        }

        enemy.TurnOwner = next;
        enemy.TurnSince = now;
        Util.Log.Info($"Turno de {enemy.Root.name}: ahora ataca a {next} (llevaba {BossTurnSeconds:0} s con {enemy.Controller})");
        return next;
    }

    /// <summary>En el dueño: jefe a mitad de un ataque (no se traspasa ahora).</summary>
    private static bool BossBusy(Enemy enemy) {
        if (enemy.CalmStates == null || enemy.MainFsm == null || !enemy.MainFsm.enabled) {
            return false;
        }

        // Una NPC con la que habla la Hornet de aquí tampoco (su charla corre en este PC)
        if (TalkingHere(enemy) || NpcInDialogue(enemy)) {
            return true;
        }

        // Ni con el armazón a mitad de un fundido de animaciones (del ataque al reposo): la marioneta no lo repite (pone la
        // animación de destino) y quien lo tomaba saltaba de golpe a la pose final (la cabeza del Cuarto Coro, 3 unidades)
        var rigAnimator = enemy.RigAnimator;
        if (rigAnimator != null && rigAnimator.isActiveAndEnabled && rigAnimator.runtimeAnimatorController != null &&
            rigAnimator.IsInTransition(0)) {
            return true;
        }

        var state = enemy.MainFsm.ActiveStateName;
        if (string.IsNullOrEmpty(state) || enemy.CalmStates.Contains(state)) {
            return false;
        }

        // Una NPC que ofrece pelea, dormida entre combates (antes de aceptar o tras anularse la pelea), está en calma: si
        // no, quien se le acerca para hablarle no podía reclamarla y la charla se quedaba en el PC del último dueño
        return !(state == NpcFighterDormantState && IsNpcFighter(enemy));
    }

    /// <summary>Estado de la FSM principal de Pinstress (y de las NPC de pelea así) mientras no hay combate.</summary>
    private const string NpcFighterDormantState = "Dormant";
}
