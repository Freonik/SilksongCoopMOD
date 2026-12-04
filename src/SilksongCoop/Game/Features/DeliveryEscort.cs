using System;
using System.Collections.Generic;
using HarmonyLib;
using SilksongCoop.Game.Players;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;
using UnityEngine.UI;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Escoltar las entregas del mensajero (audit §10 y §16). El paquete frágil es de quien lo lleva y solo sus golpes lo
/// rompen (decidido en la auditoría); lo que añade el coop es que los demás lo sepan y lo protejan: sobre la Hornet que
/// lleva un paquete sale cuánto aguanta («Paquete 3/5») y a todos les llega un aviso cuando lo recoge, cuando se le rompe
/// y cuando lo entrega.
/// <para>
/// Cada jugador mira sus entregas (<c>DeliveryQuestItem.GetActiveItems</c>, lo mismo que usa el HUD del juego) cuatro veces
/// por segundo y manda a todos (fiable) solo los cambios. Para saber si un paquete que desaparece se rompió o se entregó,
/// se apunta cuándo el juego rompe paquetes (<c>TakeHitForItem</c> con el último golpe y <c>BreakAllInternal</c>: morir,
/// lava, viajar en campana o tubo); si no se rompió, se entregó.
/// </para>
/// <para>
/// La misión del encargo es de todos (deseos compartidos), pero el paquete es un objeto del inventario de quien lo
/// recogió. Los demás tenían la misión activa con un paquete de 0: el juego lo daba por llevado, el primer golpe lo
/// «rompía» y eso cancelaba la misión para todos (y a quien sí lo llevaba se le iba como entregado). En coop, un paquete
/// de misión sin nada (0) no cuenta como llevado (<c>GetActiveItems</c>): ni se golpea, ni se rompe, ni sale en el HUD.
/// </para>
/// </summary>
internal sealed class DeliveryEscort {
    /// <summary>El paquete de un jugador (jugador → todos, fiable): qué pasó, cuánto aguanta y su máximo.</summary>
    public const MessageType Message = (MessageType) 101;

    private const byte KindState = 0;
    private const byte KindPicked = 1;
    private const byte KindHit = 2;
    private const byte KindBroke = 3;
    private const byte KindDelivered = 4;

    private const float CheckSeconds = 0.25f;
    private const float LabelOffset = 3.1f;

    private sealed class Carrier {
        public int Current;
        public int Max;
        public Text Label;
    }

    private static bool _brokeSinceCheck;

    /// <summary>Hay partida coop: los paquetes de misión que este jugador no recogió no cuentan.</summary>
    private static bool _coop;

    private readonly Dictionary<ushort, Carrier> _carriers = new();
    private GameSession _session;
    private PlayerSync _players;
    private RectTransform _root;
    private float _nextCheck;
    private int _current;
    private int _max;
    private bool _resend;

    static DeliveryEscort() {
        MessageRoutes.Register(Message, Route.Everyone, reliable: true);
    }

    public static void Install(Harmony harmony) {
        var type = typeof(DeliveryQuestItem);
        // Hay varias versiones de TakeHitForItem: se parchean todas las que reciben el paquete y lo que le quitan
        var hits = 0;
        foreach (var method in AccessTools.GetDeclaredMethods(type)) {
            if (method.Name != "TakeHitForItem" || !Array.Exists(method.GetParameters(), p => p.ParameterType == typeof(DeliveryQuestItem.ActiveItem))) {
                continue;
            }

            harmony.Patch(method, prefix: new HarmonyMethod(typeof(DeliveryEscort), nameof(TakeHitPrefix)));
            hits++;
        }

        var active = AccessTools.Method(type, nameof(DeliveryQuestItem.GetActiveItems));
        if (active != null) {
            harmony.Patch(active, postfix: new HarmonyMethod(typeof(DeliveryEscort), nameof(ActiveItemsPostfix)));
        } else {
            Log.Warn("Entregas: no está GetActiveItems; un compañero sin paquete podría romper el encargo de todos");
        }

        var breakAll = AccessTools.Method(type, "BreakAllInternal");
        if (breakAll != null) {
            harmony.Patch(breakAll, prefix: new HarmonyMethod(typeof(DeliveryEscort), nameof(BreakAllPrefix)));
        }

        if (hits == 0 || breakAll == null) {
            Log.Warn("Entregas: no se encontraron TakeHitForItem o BreakAllInternal; un paquete roto podría avisarse como entregado");
        }
    }

    /// <summary>El último golpe que aguanta rompe el paquete (como hace el juego: con lo que queda ≤ el golpe).</summary>
    private static void TakeHitPrefix(object[] __args) {
        try {
            DeliveryQuestItem.ActiveItem? item = null;
            var amount = 1;
            foreach (var arg in __args) {
                if (arg is DeliveryQuestItem.ActiveItem active) {
                    item = active;
                } else if (arg is int value) {
                    amount = value;
                }
            }

            if (item is { } hit && amount > 0 && hit.CurrentCount <= amount) {
                _brokeSinceCheck = true;
            }
        } catch {
            // Solo un aviso: si falla, el paquete roto saldrá como entregado
        }
    }

    private static void BreakAllPrefix() => _brokeSinceCheck = true;

    /// <summary>En coop, fuera los paquetes de misión que este jugador no lleva (la misión llegó de otro).</summary>
    private static void ActiveItemsPostfix(ref IEnumerable<DeliveryQuestItem.ActiveItem> __result) {
        if (!_coop || __result == null) {
            return;
        }

        try {
            // Se filtra cada vez: la lista del juego puede leer las cantidades al recorrerla
            __result = System.Linq.Enumerable.ToArray(
                System.Linq.Enumerable.Where(__result, item => item.Quest == null || item.CurrentCount > 0));
        } catch (Exception e) {
            Log.Warn($"Entregas: no se pudieron filtrar los paquetes ({e.GetType().Name})");
        }
    }

    public void Attach(GameSession session, PlayerSync players) {
        _session = session;
        _players = players;
        _coop = true;
        _current = _max = 0;
        _resend = true;
        _brokeSinceCheck = false;
        session.On(Message, OnMessage);
        session.PlayerJoined += OnJoined;
        session.PlayerLeft += OnLeft;
    }

    public void Detach() {
        if (_session != null) {
            _session.On(Message, null);
            _session.PlayerJoined -= OnJoined;
            _session.PlayerLeft -= OnLeft;
        }

        _session = null;
        _coop = false;
        foreach (var carrier in _carriers.Values) {
            DestroyLabel(carrier);
        }

        _carriers.Clear();
    }

    private void OnJoined(SessionPlayer player) => _resend = true;

    private void OnLeft(SessionPlayer player) {
        if (_carriers.TryGetValue(player.Id, out var carrier)) {
            DestroyLabel(carrier);
            _carriers.Remove(player.Id);
        }
    }

    /// <summary>Lo que lleva este jugador ahora: lo que queda y el máximo del primer paquete (el que enseña el HUD).</summary>
    private static void ReadLocal(out int current, out int max) {
        current = max = 0;
        if (PlayerData.instance == null || HeroController.instance == null) {
            return;
        }

        foreach (var item in DeliveryQuestItem.GetActiveItems()) {
            if (item.Item == null || item.MaxCount <= 0) {
                continue;
            }

            current = Mathf.Clamp(item.CurrentCount, 0, 255);
            max = Mathf.Clamp(item.MaxCount, 1, 255);
            return;
        }
    }

    /// <summary>Cada frame: mira el paquete propio y coloca las etiquetas de los compañeros que llevan uno.</summary>
    public void Update(string scene) {
        if (_session == null) {
            return;
        }

        var now = Time.unscaledTime;
        if (now >= _nextCheck) {
            _nextCheck = now + CheckSeconds;
            CheckLocal();
        }

        PlaceLabels(scene);
    }

    private void CheckLocal() {
        ReadLocal(out var current, out var max);
        byte kind;
        if (max > 0 && _max == 0) {
            kind = KindPicked;
        } else if (max == 0 && _max > 0) {
            kind = _brokeSinceCheck ? KindBroke : KindDelivered;
        } else if (max > 0 && current < _current) {
            kind = KindHit;
        } else if (current != _current || max != _max || _resend) {
            kind = KindState;
        } else {
            _brokeSinceCheck = false;
            return;
        }

        // Un paquete nuevo justo después de romper otro: se avisa del nuevo
        if (kind == KindPicked || kind == KindState) {
            _brokeSinceCheck = false;
        }

        if (kind != KindState) {
            Log.Info($"Entregas: {Describe(kind)} ({current}/{max}, antes {_current}/{_max})");
        }

        _current = current;
        _max = max;
        _brokeSinceCheck = false;
        if (!_session.CanSend) {
            return;
        }

        _resend = false;
        var writer = _session.Begin(Message);
        writer.WriteByte(kind);
        writer.WriteByte((byte) current);
        writer.WriteByte((byte) max);
        _session.End();
    }

    private static string Describe(byte kind) => kind switch {
        KindPicked => "paquete recogido",
        KindHit => "golpe al paquete",
        KindBroke => "paquete roto",
        KindDelivered => "paquete entregado",
        _ => "estado"
    };

    private void OnMessage(SessionPlayer from, PacketReader reader) {
        var kind = reader.ReadByte();
        int current = reader.ReadByte();
        int max = reader.ReadByte();
        if (from == null || from.IsLocal || kind > KindDelivered) {
            return;
        }

        current = Mathf.Min(current, max);
        if (max == 0) {
            if (_carriers.TryGetValue(from.Id, out var gone)) {
                DestroyLabel(gone);
                _carriers.Remove(from.Id);
            }
        } else {
            if (!_carriers.TryGetValue(from.Id, out var carrier)) {
                carrier = new Carrier();
                _carriers[from.Id] = carrier;
            }

            carrier.Current = current;
            carrier.Max = max;
        }

        var name = from.Name.Length > 0 ? from.Name : Lang.F("jugador {0}", "player {0}", from.Id);
        var text = kind switch {
            KindPicked => Lang.F("{0} lleva un paquete frágil ({1} golpes): ¡escóltalo!",
                "{0} is carrying a fragile package ({1} hits): escort them!", name, current),
            KindBroke => Lang.F("Se rompió el paquete de {0}", "{0}'s package broke", name),
            KindDelivered => Lang.F("{0} entregó el paquete", "{0} delivered the package", name),
            _ => null
        };
        if (kind != KindState) {
            Log.Info($"Entregas de {name}: {Describe(kind)} ({current}/{max})");
        }

        if (text != null) {
            Notice.Show(text, 4f);
        }
    }

    // =====================================================================================================
    // Etiqueta sobre quien lleva el paquete
    // =====================================================================================================

    private void PlaceLabels(string scene) {
        if (_carriers.Count == 0) {
            return;
        }

        var camera = GameCameras.instance != null ? GameCameras.instance.mainCamera : null;
        var hidden = CoopHudCanvas.GameHudHidden();
        foreach (var pair in _carriers) {
            var carrier = pair.Value;
            var show = !hidden && camera != null && _session.TryGetPlayer(pair.Key, out var player) && player.Scene == scene &&
                       _players != null && _players.TryGetAvatarPosition(pair.Key, out var position) &&
                       CoopHudCanvas.WorldToCanvas(camera, position + new Vector3(0f, LabelOffset, 0f), out var point) &&
                       SetPoint(EnsureLabel(carrier), point);
            if (carrier.Label != null && carrier.Label.gameObject.activeSelf != show) {
                carrier.Label.gameObject.SetActive(show);
            }

            if (show) {
                var text = Lang.F("Paquete {0}/{1}", "Package {0}/{1}", carrier.Current, carrier.Max);
                if (carrier.Label.text != text) {
                    carrier.Label.text = text;
                }

                // Rojo con el último golpe que aguanta
                carrier.Label.color = carrier.Current <= 1 ? new Color(1f, 0.45f, 0.4f) : new Color(1f, 0.92f, 0.7f);
            }
        }
    }

    private static bool SetPoint(Text label, Vector2 point) {
        label.rectTransform.anchoredPosition = point;
        return true;
    }

    private Text EnsureLabel(Carrier carrier) {
        if (carrier.Label != null) {
            return carrier.Label;
        }

        if (_root == null) {
            _root = CoopHudCanvas.NewGroup("SilksongCoopDeliveries");
        }

        var label = CoopHudCanvas.NewText("Paquete", _root, 26, TextAnchor.MiddleCenter);
        var rect = label.rectTransform;
        rect.anchorMin = rect.anchorMax = Vector2.zero;
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.sizeDelta = new Vector2(320f, 40f);
        carrier.Label = label;
        return label;
    }

    private static void DestroyLabel(Carrier carrier) {
        if (carrier.Label != null) {
            UnityEngine.Object.Destroy(carrier.Label.gameObject);
        }

        carrier.Label = null;
    }

    public string Describe() {
        var others = new List<string>();
        foreach (var pair in _carriers) {
            others.Add($"{pair.Key}:{pair.Value.Current}/{pair.Value.Max}");
        }

        return $"entregas[propio={_current}/{_max} compañeros={string.Join(",", others)}]";
    }
}
