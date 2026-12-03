using System.Collections.Generic;
using SilksongCoop.Util;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Las FSM de una marioneta están apagadas: la mueve otro PC y aquí solo se dibuja lo que llega. Algunas acciones del
/// juego las vuelven a encender (una FSM de la sala que activa la del jefe al terminar su entrada) y entonces el jefe
/// corre aquí por su cuenta: ataques de más y estados distintos en cada PC. Cada tanto se miran y, si se encendió alguna
/// que el mod apagó, se vuelve a apagar (salvo las que el mod deja encendidas a propósito).
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Cada cuánto se miran las FSM de las marionetas.</summary>
    private const float PuppetGuardInterval = 0.25f;

    /// <summary>Avisos en el registro como mucho (una FSM que el juego enciende sin parar no lo llena).</summary>
    private const int MaxPuppetGuardLogs = 40;

    private readonly HashSet<PlayMakerFSM> _directorFsms = new();
    private float _nextPuppetGuard;
    private int _puppetFsmsStopped;

    private void GuardPuppetFsms(float now) {
        if (now < _nextPuppetGuard) {
            return;
        }

        _nextPuppetGuard = now + PuppetGuardInterval;
        var collected = false;
        foreach (var enemy in _enemies.Values) {
            if (!enemy.Puppet || enemy.Dead || enemy.Root == null || !enemy.Root.activeInHierarchy) {
                continue;
            }

            foreach (var paused in enemy.Paused) {
                var fsm = paused.Key;
                if (fsm == null || !fsm.enabled || IsLocalOnPuppet(fsm)) {
                    continue;
                }

                // Las de un director o una escena que este PC sigue se encienden a propósito
                if (!collected) {
                    CollectDirectorFsms();
                    collected = true;
                }

                if (_directorFsms.Contains(fsm) || _followedByFsm.ContainsKey(fsm.Fsm)) {
                    continue;
                }

                fsm.Fsm.RestartOnEnable = false;
                fsm.enabled = false;
                _puppetFsmsStopped++;
                if (_puppetFsmsStopped <= MaxPuppetGuardLogs) {
                    Log.Warn($"La FSM {fsm.FsmName} de {enemy.Root.name} se encendió en la marioneta (en {fsm.ActiveStateName}); " +
                             $"la mueve el PC de {enemy.Controller}: se vuelve a apagar");
                }
            }
        }
    }

    private void CollectDirectorFsms() {
        _directorFsms.Clear();
        foreach (var director in _directors) {
            if (director.Fsms == null) {
                continue;
            }

            foreach (var fsm in director.Fsms) {
                if (fsm != null) {
                    _directorFsms.Add(fsm);
                }
            }
        }
    }
}
