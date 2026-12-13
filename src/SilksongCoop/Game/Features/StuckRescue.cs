using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using SilksongCoop.Game.World;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Saca al jugador de una charla o una interacción que se quedó a medias: un cuadro de diálogo o de sí/no en pantalla, el
/// nombre del personaje arriba, Hornet sin mando o sin poder pausar. Lo usa «Desatascar» (antes de mover a Hornet) y
/// mantener pulsada la pausa cuando el juego no deja pausar (con una charla en marcha el juego no abre la pausa, así que el
/// panel no se alcanza justo cuando hace falta).
/// <para>
/// Se cierra como lo cierra el propio juego cuando golpean a Hornet en medio de una charla
/// (<c>InteractManager.OnHeroInterrupted</c>): <c>PlayMakerNPC.ForceEndDialogue</c> si quien bloquea es un personaje y si
/// no <c>DialogueBox.EndConversation</c>. El sí/no se cierra con <c>SelectNo</c>, nunca con <c>ForceClose</c>: este usa la
/// última respuesta y podría pagar. Al poco se barre lo que siga pegado (el bloqueo de interactuar, el mando, la animación
/// y la pausa), como hace el juego al cambiar de sala.
/// </para>
/// </summary>
internal static class StuckRescue {
    private static readonly FieldInfo TitleShowingField = AccessTools.Field(typeof(NpcDialogueTitle), "isShowing");

    /// <summary>Lo que tarda el juego en cerrar el cuadro y acabar la animación de la charla antes de barrer lo que quede.</summary>
    private const float SweepDelay = 1.5f;

    /// <summary>Cuánto hay que mantener la pausa (cuando el juego no deja pausar) para desatascar.</summary>
    private const float HoldSeconds = 3f;

    /// <summary>Desde cuándo se avisa de que mantenerla desatasca.</summary>
    private const float HintAfter = 0.75f;

    private static float _sweepAt = -1f;
    private static InteractableBase _sweepBlocking;
    private static float _holdSince = -1f;
    private static bool _holdUsed;
    private static readonly List<NpcDialogueTitle> TitleFound = new();

    static StuckRescue() {
        RoomIndex.Track<NpcDialogueTitle>();
    }

    /// <summary>
    /// Cierra lo que haya quedado abierto y, poco después, devuelve el mando. Devuelve si había algo que arreglar (si no,
    /// «Desatascar» mueve a Hornet al último suelo seguro).
    /// </summary>
    public static bool Release(string why) {
        var hero = HeroController.instance;
        var pd = PlayerData.instance;
        if (hero == null || pd == null) {
            return false;
        }

        var closed = new List<string>();
        try {
            if (YesNoPrompt.IsOpen() && YesNoPrompt.CloseAsNo(why)) {
                closed.Add("sí/no");
            }

            var blocking = InteractManager.BlockingInteractable;
            if (blocking != null) {
                if (blocking is PlayMakerNPC npc) {
                    npc.ForceEndDialogue();
                    closed.Add($"charla con {npc.name}");
                } else {
                    DialogueBox.EndConversation();
                    closed.Add($"interacción con {blocking.name}");
                }
            } else if (LocalDialogue.IsOpen) {
                DialogueBox.EndConversation();
                closed.Add("cuadro de diálogo");
            }

            var titles = 0;
            foreach (var title in RoomIndex.Active(TitleFound)) {
                if (TitleShowingField?.GetValue(title) is true) {
                    title.Hide();
                    titles++;
                }
            }

            if (titles > 0) {
                closed.Add($"{titles} títulos");
            }
        } catch (Exception e) {
            Log.Warn($"{why}: no se pudo cerrar la charla: {e.GetType().Name}: {e.Message}");
        }

        var stuck = hero.controlReqlinquished || pd.disablePause || InteractManager.IsDisabled || !hero.HasAnimationControl;
        if (closed.Count == 0 && !stuck) {
            return false;
        }

        Log.Info($"{why}: " + (closed.Count > 0 ? $"se cierra {string.Join(", ", closed)}" : "nada abierto") +
                 $"; sin mando={hero.controlReqlinquished}, sin animación={!hero.HasAnimationControl}, " +
                 $"sin pausa={pd.disablePause}, interactuar apagado={InteractManager.IsDisabled}");
        _sweepBlocking = InteractManager.BlockingInteractable;
        _sweepAt = Time.unscaledTime + (closed.Count > 0 ? SweepDelay : 0f);
        Notice.Show(Lang.T("Se cerró lo que seguía abierto y vuelves a tener el mando. Si sigues atascada, pulsa «Desatascar» otra vez.",
            "What was left open was closed and you have control again. If you're still stuck, press \"Unstuck\" again."), 5f);
        return true;
    }

    /// <summary>Llamar cada frame: el barrido pendiente y la pausa mantenida.</summary>
    public static void Update() {
        if (_sweepAt >= 0f && Time.unscaledTime >= _sweepAt) {
            _sweepAt = -1f;
            Sweep();
        }

        UpdateHold();
    }

    /// <summary>Lo que siga pegado cuando el juego ya tuvo tiempo de cerrar la charla.</summary>
    private static void Sweep() {
        var hero = HeroController.instance;
        var gm = GameManager.instance;
        var pd = PlayerData.instance;
        if (hero == null || gm == null || pd == null || Revive.LocalDowned || gm.GameState != GlobalEnums.GameState.PLAYING ||
            hero.cState.transitioning || hero.cState.dead || hero.cState.hazardDeath || hero.cState.hazardRespawning) {
            _sweepBlocking = null;
            return;
        }

        var fixes = new List<string>();
        try {
            var blocking = InteractManager.BlockingInteractable;
            if (blocking != null && (_sweepBlocking == null || blocking == _sweepBlocking)) {
                InteractManager.BlockingInteractable = null;
                fixes.Add($"bloqueo de {blocking.name}");
            }

            if (InteractManager.IsDisabled) {
                InteractManager.IsDisabled = false;
                fixes.Add("interactuar");
            }

            // Colgada de algo (una jaula, un agarre) el mando lo devuelve eso, no esto
            if (hero.controlReqlinquished && hero.transform.parent == null) {
                hero.RegainControl();
                fixes.Add("mando");
            }

            if (!hero.HasAnimationControl) {
                hero.StartAnimationControl();
                fixes.Add("animación");
            }

            if (pd.disablePause) {
                pd.disablePause = false;
                fixes.Add("pausa");
            }
        } catch (Exception e) {
            Log.Warn($"Desatascar: no se pudo devolver el mando: {e.GetType().Name}: {e.Message}");
        }

        _sweepBlocking = null;
        Log.Info(fixes.Count > 0
            ? $"Desatascar: devuelto {string.Join(", ", fixes)}; ahora sin mando={hero.controlReqlinquished}"
            : "Desatascar: el juego ya lo había devuelto todo");
    }

    /// <summary>
    /// Pausa mantenida cuando el juego no deja pausar (una charla pegada bloquea la pausa): a los 3 s, lo mismo que
    /// «Desatascar», sin mover a Hornet.
    /// </summary>
    private static void UpdateHold() {
        var gm = GameManager.instance;
        var input = InputHandler.Instance;
        var pd = PlayerData.instance;
        var held = input != null && input.inputActions.Pause.IsPressed;
        var refused = gm != null && pd != null && !gm.isPaused && gm.GameState == GlobalEnums.GameState.PLAYING &&
                      ((bool) InteractManager.BlockingInteractable && !pd.atBench || pd.disablePause);
        if (!held || !refused) {
            _holdSince = -1f;
            if (!held) {
                _holdUsed = false;
            }

            return;
        }

        if (_holdUsed) {
            return;
        }

        var now = Time.unscaledTime;
        if (_holdSince < 0f) {
            _holdSince = now;
            return;
        }

        if (PartnerTravel.LocalBusy(false) is { } busy) {
            if (now - _holdSince >= HintAfter) {
                Notice.Keep(busy);
            }

            return;
        }

        if (now - _holdSince >= HoldSeconds) {
            _holdUsed = true;
            _holdSince = -1f;
            if (!Release("Desatascar (pausa mantenida)")) {
                Notice.Show(Lang.T("No había nada atascado", "Nothing was stuck"), 3f);
            }
        } else if (now - _holdSince >= HintAfter) {
            Notice.Keep(Lang.T("Mantén la pausa para desatascar...", "Keep holding pause to get unstuck..."), 0.5f);
        }
    }
}
