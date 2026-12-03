using System;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Enemigos que maneja otro y enemigos que vuelven a la vida.
/// <para>
/// Hay enemigos que crean a sus hijos al empezar y luego los reciclan: el Gloom Beast deja sus Gloomfly muertos en una
/// carpeta, los cura y los suelta otra vez; el Maestro llama a sus moscas muertas. Para eso la FSM del creador cuenta y
/// elige hijos en esa carpeta y les manda eventos (<c>HATCH</c>, <c>SUMMON</c>), y eso solo funciona si la FSM de cada hijo
/// corre en el mismo PC que la del creador. Por eso un seguidor (<see cref="Enemy.Leader"/>) lo mueve siempre el PC que
/// mueve a su creador, en el reparto y al volver a la vida. Se reconocen al escanear: el creador tiene en una variable de su
/// FSM al hijo o a la carpeta donde están (y que no es un enemigo). Las invocaciones siguen a quien las creó.
/// </para>
/// <para>
/// Volver a la vida: el juego no avisa. La FSM del enemigo le devuelve la vida (<c>AddHP</c>, <c>SetHP</c>,
/// <c>SetIsDead false</c>) sin apagar el objeto. En el PC donde corre su FSM, uno muerto para el mod con
/// <c>isDead</c> en falso y vida otra vez ha vuelto: se avisa a la sala (<see cref="EnemyFrame.HealthKind.Revived"/>) y se
/// sigue mandando su estado. Si ahora le toca a otro PC, se le traspasa con el estado de cada FSM.
/// </para>
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Hijos que se miran como mucho en una carpeta que nombra la FSM de un enemigo (más es una carpeta de la sala).</summary>
    private const int MaxFolderChildren = 24;

    private int _revivesSent;
    private int _revivesReceived;

    /// <summary>Busca en las variables de las FSM de cada enemigo a quién maneja (ver la clase).</summary>
    private void LinkFollowers() {
        var linked = 0;
        foreach (var leader in _enemies.Values) {
            if (leader.Root == null) {
                continue;
            }

            foreach (var fsm in leader.Root.GetComponentsInChildren<PlayMakerFSM>(true)) {
                var variables = fsm.FsmVariables?.GameObjectVariables;
                if (variables == null) {
                    continue;
                }

                foreach (var variable in variables) {
                    var target = variable?.Value;
                    if (target == null || target.transform.IsChildOf(leader.Root.transform)) {
                        continue;
                    }

                    var health = target.GetComponent<HealthManager>();
                    if (health != null) {
                        linked += LinkFollower(leader, health) ? 1 : 0;
                        continue;
                    }

                    var folder = target.transform;
                    if (folder.childCount > MaxFolderChildren) {
                        continue;
                    }

                    for (var i = 0; i < folder.childCount; i++) {
                        var child = folder.GetChild(i).GetComponent<HealthManager>();
                        if (child != null) {
                            linked += LinkFollower(leader, child) ? 1 : 0;
                        }
                    }
                }
            }
        }

        if (linked > 0) {
            Util.Log.Info($"Enemigos que maneja otro en {_scene}: {linked}");
        }
    }

    private bool LinkFollower(Enemy leader, HealthManager health) {
        if (!_byHealth.TryGetValue(health, out var follower) || follower == leader || follower.Leader != null ||
            LeaderOf(leader) == follower) {
            return false;
        }

        Follow(follower, leader);
        return true;
    }

    private void Follow(Enemy follower, Enemy leader) {
        if (follower == null || leader == null || follower == leader || LeaderOf(leader) == follower) {
            return;
        }

        follower.Leader = leader;
        Util.Log.Info($"{follower.Root.name} va con {leader.Root.name}: lo mueve el mismo PC");
    }

    /// <summary>El primero de la cadena de creadores que sigue en la sala (null si no tiene).</summary>
    private Enemy LeaderOf(Enemy enemy) {
        Enemy found = null;
        var leader = enemy.Leader;
        for (var depth = 0; leader != null && depth < 8; depth++) {
            if (leader.Root == null || !_enemies.TryGetValue(leader.Id, out var same) || same != leader) {
                break;
            }

            found = leader;
            leader = leader.Leader;
        }

        return found;
    }

    /// <summary>Reparto: el PC de su creador, o 0 si va por su cuenta (sin creador vivo, o con Hornet agarrada).</summary>
    private ushort FollowTarget(Enemy enemy) {
        var leader = LeaderOf(enemy);
        if (leader == null || leader.Dead || enemy.Holding && enemy.Alive) {
            return 0;
        }

        return leader.Planned;
    }

    /// <summary>En el PC donde corre su FSM: los muertos que la FSM devolvió a la vida.</summary>
    private void CheckRevived() {
        _batch.Clear();
        foreach (var enemy in _enemies.Values) {
            var health = enemy.Health;
            if (!enemy.Dead || enemy.Released || enemy.Puppet || enemy.Root == null || health == null || health.isDead || health.hp <= 0 ||
                !enemy.Root.activeInHierarchy) {
                continue;
            }

            _batch.Add(enemy);
        }

        if (_batch.Count == 0) {
            return;
        }

        var writer = _session.Begin(Health);
        var count = Math.Min(_batch.Count, EnemyFrame.MaxEntriesPerMessage);
        EnemyFrame.WriteHealthHeader(writer, _sceneHash, EnemyFrame.HealthKind.Revived, count);
        for (var i = 0; i < count; i++) {
            EnemyFrame.WriteHealth(writer, EnemyFrame.HealthKind.Revived,
                new EnemyFrame.Health { Id = _batch[i].Id, Hp = _batch[i].Health.hp });
        }

        _session.End();
        var me = _session.LocalId;
        for (var i = 0; i < count; i++) {
            var enemy = _batch[i];
            enemy.Dead = false;
            enemy.HasSent = false;
            enemy.LastSentHp = int.MinValue;
            _revivesSent++;
            var controller = enemy.Controller;
            var controllerHere = controller != me && _session.TryGetPlayer(controller, out var player) && player.Scene == _scene;
            if (controllerHere) {
                // Le toca a otro (su creador lo mueve él): sigue allí desde el mismo estado
                SendHandoverTo(enemy, controller);
                MakePuppet(enemy);
            } else {
                enemy.Controller = me;
            }

            Util.Log.Info($"{enemy.Root.name} vuelve a la vida (vida {enemy.Health.hp})" +
                          (controllerHere ? $"; lo sigue moviendo {controller}" : string.Empty));
        }
    }

    /// <summary>
    /// En el dueño: los que están en la muerte de su FSM. Si vuelven (vida y sin isDead), siguen sin más; si su objeto se
    /// apaga o se destruye aún muertos, ahí sí murieron: se avisa para que los demás los escondan.
    /// </summary>
    private void CheckSpecialDeaths() {
        _batch.Clear();
        foreach (var enemy in _enemies.Values) {
            if (!enemy.SpecialDying) {
                continue;
            }

            if (enemy.Puppet || enemy.Dead) {
                enemy.SpecialDying = false;
                continue;
            }

            var health = enemy.Health;
            if (enemy.Root != null && health != null && !health.isDead && health.hp > 0) {
                enemy.SpecialDying = false;
                continue;
            }

            if (enemy.Root == null || health == null || !enemy.Root.activeInHierarchy) {
                _batch.Add(enemy);
            }
        }

        if (_batch.Count == 0) {
            return;
        }

        var writer = _session.Begin(Health);
        var count = Math.Min(_batch.Count, EnemyFrame.MaxEntriesPerMessage);
        EnemyFrame.WriteHealthHeader(writer, _sceneHash, EnemyFrame.HealthKind.AlreadyDead, count);
        for (var i = 0; i < count; i++) {
            EnemyFrame.WriteHealth(writer, EnemyFrame.HealthKind.AlreadyDead, new EnemyFrame.Health { Id = _batch[i].Id });
        }

        _session.End();
        for (var i = 0; i < count; i++) {
            var enemy = _batch[i];
            enemy.SpecialDying = false;
            enemy.Dead = true;
            Util.Log.Info($"{(enemy.Root != null ? enemy.Root.name : enemy.Path)} terminó su muerte de FSM sin volver: se esconde en los demás");
        }
    }

    /// <summary>Volvió a la vida en el PC donde corre su FSM: aquí deja de estar muerto y vuelve a seguir su estado.</summary>
    private void ReviveHere(Session.SessionPlayer from, Enemy enemy, int hp) {
        if (!enemy.Dead || enemy.Root == null || enemy.Health == null) {
            return;
        }

        enemy.Dead = false;
        enemy.Health.isDead = false;
        enemy.Health.hp = Math.Max(1, hp);
        enemy.KnownHp = hp;
        enemy.Buffer.Clear();
        enemy.HasState = false;
        enemy.HasParts = false;
        _revivesReceived++;
        var me = _session.LocalId;
        if (enemy.Controller == me && enemy.Puppet) {
            // Viene con su traspaso, con el estado de cada FSM
            enemy.TakeDeadline = Time.unscaledTime + HandoverWait;
        } else if (enemy.Controller != me && !enemy.Puppet) {
            MakePuppet(enemy);
        }

        Util.Log.Info($"{enemy.Root.name} vuelve a la vida en el PC de {from.Id} (vida {hp})");
    }
}
