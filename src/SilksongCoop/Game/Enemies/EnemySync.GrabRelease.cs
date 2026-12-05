using System;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Agarres sin nadie que suelte. Un enemigo que agarra a Hornet le manda «HERO GRAB» a su FSM «Roar and Wound States»
/// (invisible, aturdida y sin mando) y la suelta él mismo al acabar. Solo, Hornet no puede pegarle mientras la tiene, pero
/// en coop el compañero sí puede matarlo: Groal, muerto con ella en la boca, solo la escupe si ya había llegado a
/// «Capture», y Hornet se quedaba invisible y sin mando para siempre.
/// <para>
/// Si la Hornet de aquí sigue en el estado de agarre sin ningún enemigo vivo cerca durante <see cref="OrphanGrabSeconds"/>,
/// se le manda «HERO GRAB RELEASE FORCED», la transición global con la que el juego la suelta desde cualquier estado.
/// La espera deja que el jefe haga su propia salida (Groal tarda 3,5 s en escupirla al morir).
/// </para>
/// <para>
/// Un enemigo que aquí es marioneta tampoco la suelta: su FSM corre en el PC que lo mueve. Lo que crea sí agarra a la
/// Hornet de cada PC (el atrapador del tajo cruzado de Lace perdida la esconde y la sujeta), pero el remate que la suelta
/// («HERO GRAB END») solo lo hace el jefe con la Hornet de su PC. En los demás, Hornet se quedaba invisible y sin mando con
/// Lace viva al lado. Por eso solo cuenta como quien la tiene un enemigo que corre aquí, y si el único cerca es una
/// marioneta se suelta tras <see cref="PuppetGrabSeconds"/>, lo que dura el agarre antes del remate.
/// </para>
/// </summary>
internal sealed partial class EnemySync {
    private const string HeroWoundFsm = "Roar and Wound States";
    private const string ForcedRelease = "HERO GRAB RELEASE FORCED";
    private const float OrphanGrabSeconds = 6f;

    /// <summary>Agarrada con solo marionetas cerca: lo que tarda el agarre del atrapador de Lace antes del remate.</summary>
    private const float PuppetGrabSeconds = 1.5f;

    private PlayMakerFSM _heroWound;
    private GameObject _heroWoundOwner;

    /// <summary>Desde cuándo la Hornet de aquí está agarrada sin enemigo vivo cerca (negativo: no lo está).</summary>
    private float _orphanGrabSince = -1f;

    private int _grabsReleased;

    private static bool IsGrabState(string state) => state is "Hero Grab" or "Hero Grab Invuln";

    private void UpdateOrphanGrab(float now) {
        var hero = HeroController.instance;
        if (hero == null) {
            _orphanGrabSince = -1f;
            return;
        }

        HeroWound();
        var holder = _heroWound != null && _heroWound.enabled && IsGrabState(_heroWound.ActiveStateName)
            ? HolderNear(hero)
            : Holder.Local;
        if (holder == Holder.Local) {
            _orphanGrabSince = -1f;
            return;
        }

        if (_orphanGrabSince < 0f) {
            _orphanGrabSince = now;
            return;
        }

        if (now - _orphanGrabSince < (holder == Holder.Puppet ? PuppetGrabSeconds : OrphanGrabSeconds)) {
            return;
        }

        _orphanGrabSince = -1f;
        try {
            Log.Warn(holder == Holder.Puppet
                ? $"Hornet seguía agarrada ({_heroWound.ActiveStateName}) y quien la tiene lo mueve otro PC (allí no la suelta): se suelta"
                : $"Hornet seguía agarrada ({_heroWound.ActiveStateName}) sin ningún enemigo vivo cerca: se suelta");
            _heroWound.SendEvent(ForcedRelease);
            _grabsReleased++;
        } catch (Exception e) {
            Log.Error("Soltar a Hornet de un agarre sin enemigo", e);
        }
    }

    /// <summary>La FSM «Roar and Wound States» de la Hornet de aquí (agarres, rugidos).</summary>
    private PlayMakerFSM HeroWound() {
        var hero = HeroController.instance;
        if (hero == null) {
            return null;
        }

        if (_heroWound == null || _heroWoundOwner != hero.gameObject) {
            _heroWoundOwner = hero.gameObject;
            _heroWound = null;
            foreach (var fsm in hero.GetComponents<PlayMakerFSM>()) {
                if (fsm.FsmName == HeroWoundFsm) {
                    _heroWound = fsm;
                    break;
                }
            }
        }

        return _heroWound;
    }

    private enum Holder {
        /// <summary>Un enemigo vivo que corre aquí y puede soltarla (o no está agarrada).</summary>
        Local,

        /// <summary>Cerca solo hay marionetas: quien la tiene lo mueve otro PC.</summary>
        Puppet,

        /// <summary>Ningún enemigo vivo cerca.</summary>
        None
    }

    /// <summary>Quién puede tener a Hornet: un enemigo vivo cerca que corre aquí, solo marionetas o nadie.</summary>
    private Holder HolderNear(HeroController hero) {
        Vector2 position = hero.transform.position;
        var puppet = false;
        foreach (var health in HealthManager.EnumerateActiveEnemies()) {
            if (health == null || health.isDead || Vector2.Distance(health.transform.position, position) >= HoldRange) {
                continue;
            }

            if (_byHealth.TryGetValue(health, out var enemy) && enemy.Puppet) {
                puppet = true;
                continue;
            }

            return Holder.Local;
        }

        return puppet ? Holder.Puppet : Holder.None;
    }
}
