using GlobalEnums;
using SilksongCoop.Session;
using SilksongCoop.UI;
using UnityEngine;
using UnityEngine.UI;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Textos de «caer y revivir» en pantalla: arriba en el centro, lo que ve quien está caído, y sobre el cuerpo de cada caído de
/// la sala, lo que ve quien puede ayudarle («Haz bind para levantar a X», «Necesitas 9 de seda» o «X está levantando a Y»).
/// Se crea al necesitarlo; cada frame solo se mueve y se enciende o apaga, y cada texto se rehace solo al cambiar.
/// </summary>
internal sealed partial class Revive {
    private const int MaxBodies = 3;

    /// <summary>
    /// Altura respecto al cuerpo caído a la que se escribe el texto: debajo, en el suelo. Encima están su nombre (1,6), sus
    /// máscaras (2,6) y los avisos del juego (el «Descansar» de un banco), y se pisaban.
    /// </summary>
    private const float BodyTextOffset = -1.1f;

    private const int KindNone = 0;
    private const int KindPrompt = 1;
    private const int KindNeedSilk = 2;
    private const int KindReviving = 3;
    private const int KindDown = 4;
    private const int KindRevivedBy = 5;

    /// <summary>Un texto y lo último con lo que se escribió (para rehacerlo solo si cambia).</summary>
    private sealed class Label {
        public Text Text;
        public int Kind;
        public ushort A;
        public ushort B;

        /// <summary>Idioma con el que se escribió: al cambiarlo se vuelve a escribir.</summary>
        public TeamCherry.Localization.LanguageCode Language;
    }

    private RectTransform _hudRoot;
    private Label _top;
    private readonly Label[] _bodies = new Label[MaxBodies];

    private void DetachHud() {
        if (_hudRoot != null) {
            Object.Destroy(_hudRoot.gameObject);
            _hudRoot = null;
        }

        _top = null;
        for (var i = 0; i < MaxBodies; i++) {
            _bodies[i] = null;
        }
    }

    private void BuildHud() {
        _hudRoot = CoopHudCanvas.NewGroup("Revivir");
        _hudRoot.anchorMin = Vector2.zero;
        _hudRoot.anchorMax = Vector2.one;
        _hudRoot.offsetMin = _hudRoot.offsetMax = Vector2.zero;

        var top = CoopHudCanvas.NewText("Caída", _hudRoot, 38, TextAnchor.MiddleCenter);
        top.rectTransform.anchorMin = top.rectTransform.anchorMax = new Vector2(0.5f, 1f);
        top.rectTransform.sizeDelta = new Vector2(1600f, 60f);
        top.rectTransform.anchoredPosition = new Vector2(0f, -70f);
        top.gameObject.SetActive(false);
        _top = new Label { Text = top };

        for (var i = 0; i < MaxBodies; i++) {
            var text = CoopHudCanvas.NewText($"Cuerpo {i + 1}", _hudRoot, 34, TextAnchor.MiddleCenter);
            text.rectTransform.sizeDelta = new Vector2(800f, 48f);
            text.gameObject.SetActive(false);
            _bodies[i] = new Label { Text = text };
        }

        _hudRoot.gameObject.SetActive(false);
    }

    /// <summary>Llamar en LateUpdate, después de dibujar a los remotos (usa la posición de sus marionetas).</summary>
    public void UpdateHud(string scene) {
        var gm = GameManager.instance;
        var hero = HeroController.instance;
        var playing = _session != null && scene.Length > 0 && gm != null && !gm.isPaused && gm.GameState == GameState.PLAYING &&
                      hero != null && !CoopHudCanvas.GameHudHidden();
        if (!playing) {
            SetHudVisible(false);
            return;
        }

        var camera = GameCameras.instance != null ? GameCameras.instance.mainCamera : null;
        var silkOk = PlayerData.instance != null && PlayerData.instance.silk >= ReviveSilkCost();
        var now = Time.unscaledTime;

        // Solo se crea al haber algo que mostrar: estar caído o tener un caído en la sala
        var anyNeeded = LocalDowned;
        foreach (var player in _session.Players) {
            if (!anyNeeded && !player.IsLocal && player.Scene == scene && _vitals?.Get(player.Id) is { Dead: true }) {
                anyNeeded = true;
            }
        }

        if (!anyNeeded && _hudRoot == null) {
            return;
        }

        if (_hudRoot == null) {
            BuildHud();
        }

        CoopHudCanvas.Sync();
        SetHudVisible(true);

        // Arriba: lo que ve quien está caído
        var topKind = KindNone;
        ushort topBy = 0;
        if (LocalDowned) {
            topKind = KindDown;
            foreach (var pair in _revivers) {
                if (pair.Key == _session.LocalId && now - pair.Value.At < RevivingFresh) {
                    topKind = KindRevivedBy;
                    topBy = pair.Value.By;
                    break;
                }
            }
        }

        SetLabel(_top, topKind, topBy, 0);

        // Sobre cada cuerpo
        var index = 0;
        foreach (var player in _session.Players) {
            if (index >= MaxBodies) {
                break;
            }

            // Con revivir apagado, quien está en el suelo muere de verdad: nada que hacer junto a su cuerpo
            if (player.IsLocal || player.Scene != scene || !HostSettings.ReviveEnabled ||
                _vitals?.Get(player.Id) is not { Dead: true }) {
                continue;
            }

            var label = _bodies[index++];
            var kind = KindNone;
            ushort by = 0;
            var point = Vector2.zero;
            if (camera != null && _players.TryGetAvatarPosition(player.Id, out var position) &&
                CoopHudCanvas.WorldToCanvas(camera, position + new Vector3(0f, BodyTextOffset, 0f), out point)) {
                if (_revivers.TryGetValue(player.Id, out var reviver) && now - reviver.At < RevivingFresh) {
                    kind = KindReviving;
                    by = reviver.By;
                } else if (!LocalDowned && Vector2.Distance(hero.transform.position, position) <= PromptReach) {
                    kind = silkOk ? KindPrompt : KindNeedSilk;
                }
            }

            SetLabel(label, kind, player.Id, by);
            if (kind != KindNone) {
                label.Text.rectTransform.anchoredPosition = point;
            }
        }

        for (var i = index; i < MaxBodies; i++) {
            SetLabel(_bodies[i], KindNone, 0, 0);
        }
    }

    private void SetHudVisible(bool visible) {
        if (_hudRoot != null && _hudRoot.gameObject.activeSelf != visible) {
            _hudRoot.gameObject.SetActive(visible);
        }
    }

    /// <summary>Enciende, apaga y rehace el texto solo si cambió lo que dice o el idioma.</summary>
    private void SetLabel(Label label, int kind, ushort a, ushort b) {
        if (kind == KindNone) {
            if (label.Text.gameObject.activeSelf) {
                label.Text.gameObject.SetActive(false);
            }

            label.Kind = KindNone;
            return;
        }

        if (!label.Text.gameObject.activeSelf) {
            label.Text.gameObject.SetActive(true);
        }

        var language = Lang.Current;
        if (label.Kind == kind && label.A == a && label.B == b && label.Language == language) {
            return;
        }

        label.Kind = kind;
        label.A = a;
        label.B = b;
        label.Language = language;
        var nameA = NameOf(a);
        var nameB = NameOf(b);
        label.Text.text = kind switch {
            KindPrompt => Lang.F("Usa Enlazar para levantar a {0}", "Bind to revive {0}", nameA),
            KindNeedSilk => Lang.F("Necesitas {0} de seda", "You need {0} silk", ReviveSilkCost()),
            // Los de arriba: a = el que levanta; los del cuerpo: a = el caído, b = el que levanta
            KindReviving => Lang.F("{1} está levantando a {0}", "{1} is reviving {0}", nameA, nameB),
            KindDown => Lang.T("Caída. Un compañero puede levantarte usando Enlazar a tu lado",
                "You're down. A partner can revive you by binding next to you"),
            KindRevivedBy => Lang.F("{0} te está levantando", "{0} is reviving you", nameA),
            _ => string.Empty
        };
    }

    private string NameOf(ushort id) => _session != null && _session.TryGetPlayer(id, out var player) ? player.Name : "?";
}
