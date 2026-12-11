using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Las marcas que cada jugador pone en su mapa se ven también en el mapa de los compañeros (audit §16, traído de HK). En
/// Silksong son cinco colores de nueve marcas como mucho (<c>PlayerData.placedMarkers</c>, una lista de puntos por
/// color, locales al mapa), y son de cada personaje.
/// <para>
/// Cada jugador envía a todos (fiable) sus cinco listas cuando cambian y cuando entra alguien. Cuando el juego coloca las
/// propias (<c>GameMap.SetupMapMarkers</c>, al abrir el mapa rápido o el del inventario y al poner o quitar una), se
/// añaden copias de las mismas marcas del juego en los sitios de los compañeros. Son solo para ver: no van a
/// <c>placedMarkers</c> (no se guardan en la partida propia ni gastan marcas), y se les quita lo que las hace
/// seleccionables para que el menú de marcas no pueda quitarlas (quitaría una propia con el mismo número).
/// </para>
/// <para>El anfitrión puede apagarlo («Ver las marcas de los compañeros»).</para>
/// </summary>
internal sealed class SharedMapMarkers {
    /// <summary>Las marcas del mapa de un jugador (jugador → todos, fiable): cinco listas de puntos.</summary>
    public const MessageType Message = (MessageType) 98;

    public const int Colors = 5;

    /// <summary>Como mucho las que caben en el juego por color: lo recibido no puede crear miles de objetos.</summary>
    public const int MaxPerColor = 9;

    private const float CheckInterval = 1f;
    private const float MaxCoordinate = 1000f;

    private static SharedMapMarkers _active;
    private static FieldInfo _templatesField;
    private static Func<bool> _hiddenMode;

    /// <summary>Las marcas de cada compañero, por color.</summary>
    private readonly Dictionary<ushort, List<Vector2>[]> _partners = new();

    private readonly List<GameObject> _copies = new();
    private readonly List<Vector2>[] _sent = NewLists();
    private GameSession _session;
    private GameMap _shownOn;
    private float _nextCheck;
    private bool _resend;

    static SharedMapMarkers() {
        MessageRoutes.Register(Message, Route.Everyone, reliable: true);
    }

    /// <summary>Marcas de compañeros puestas en el mapa ahora (diagnóstico).</summary>
    public int Shown => _copies.Count;

    /// <summary>Marcas de compañeros que se conocen (diagnóstico).</summary>
    public int Known {
        get {
            var count = 0;
            foreach (var lists in _partners.Values) {
                foreach (var list in lists) {
                    count += list.Count;
                }
            }

            return count;
        }
    }

    public static void Install(Harmony harmony) {
        var setup = AccessTools.Method(typeof(GameMap), "SetupMapMarkers");
        var disable = AccessTools.Method(typeof(GameMap), "DisableMarkers");
        _templatesField = AccessTools.Field(typeof(GameMap), "mapMarkerTemplates");
        if (setup == null || disable == null || _templatesField == null) {
            Log.Warn("Marcas del mapa: no se encontraron SetupMapMarkers, DisableMarkers o mapMarkerTemplates; " +
                     "las marcas de los compañeros no se verán");
            return;
        }

        var hidden = AccessTools.Method(AccessTools.TypeByName("CollectableItemManager"), "IsInHiddenMode", Type.EmptyTypes);
        if (hidden != null && hidden.IsStatic && hidden.ReturnType == typeof(bool)) {
            _hiddenMode = () => (bool) hidden.Invoke(null, null);
        }

        harmony.Patch(setup, postfix: new HarmonyMethod(typeof(SharedMapMarkers), nameof(SetupPostfix)));
        // El juego apaga sus marcas al cerrar el mapa rápido; las copias no son suyas y se quedarían en pantalla (issue #24
        // de HK)
        harmony.Patch(disable, postfix: new HarmonyMethod(typeof(SharedMapMarkers), nameof(DisablePostfix)));
    }

    private static void SetupPostfix(GameMap __instance) {
        try {
            // Los mapas aparte de las islas de Sea of Sorrow guardan sus marcas en otra lista, con otras coordenadas
            // (PlayerData.GetPlacedMarkers del grupo): las del mapa principal de un compañero saldrían en cualquier sitio
            if (__instance.IsOnIslandMap()) {
                return;
            }

            _active?.AddPartnerMarkers(__instance);
        } catch (Exception e) {
            Log.Error("Marcas del mapa: poniendo las de los compañeros", e);
        }
    }

    private static void DisablePostfix() => _active?.DestroyCopies();

    public void Attach(GameSession session) {
        _session = session;
        _active = this;
        _resend = true;
        session.On(Message, OnMarkers);
        session.PlayerJoined += OnJoined;
        session.PlayerLeft += OnLeft;
    }

    public void Detach() {
        if (_session != null) {
            _session.On(Message, null);
            _session.PlayerJoined -= OnJoined;
            _session.PlayerLeft -= OnLeft;
            _session = null;
        }

        if (_active == this) {
            _active = null;
        }

        DestroyCopies();
        _partners.Clear();
        foreach (var list in _sent) {
            list.Clear();
        }
    }

    private void OnJoined(SessionPlayer player) => _resend = true;

    private void OnLeft(SessionPlayer player) {
        if (_partners.Remove(player.Id)) {
            Refresh();
        }
    }

    /// <summary>Cada frame: si cambiaron las marcas propias, se envían.</summary>
    public void Update() {
        var now = Time.unscaledTime;
        var pd = PlayerData.instance;
        if (_session == null || !_session.CanSend || pd == null || now < _nextCheck) {
            return;
        }

        _nextCheck = now + CheckInterval;
        var changed = _resend;
        var placed = pd.placedMarkers;
        for (var i = 0; i < Colors; i++) {
            var list = placed != null && i < placed.Length ? placed[i]?.List : null;
            if (Same(list, _sent[i])) {
                continue;
            }

            _sent[i].Clear();
            if (list != null) {
                _sent[i].AddRange(list);
            }

            changed = true;
        }

        if (!changed) {
            return;
        }

        _resend = false;
        var writer = _session.Begin(Message);
        foreach (var list in _sent) {
            var count = Mathf.Min(list.Count, MaxPerColor);
            writer.WriteByte((byte) count);
            for (var i = 0; i < count; i++) {
                writer.WriteFloat(list[i].x);
                writer.WriteFloat(list[i].y);
            }
        }

        _session.End();
        Log.Info($"Marcas del mapa enviadas: {Count(_sent)}");
    }

    private static List<Vector2>[] NewLists() {
        var lists = new List<Vector2>[Colors];
        for (var i = 0; i < Colors; i++) {
            lists[i] = new List<Vector2>();
        }

        return lists;
    }

    private static int Count(List<Vector2>[] lists) {
        var count = 0;
        foreach (var list in lists) {
            count += list.Count;
        }

        return count;
    }

    private static bool Same(List<Vector2> a, List<Vector2> b) {
        var count = a?.Count ?? 0;
        if (count != b.Count) {
            return false;
        }

        for (var i = 0; i < count; i++) {
            if (a[i] != b[i]) {
                return false;
            }
        }

        return true;
    }

    private void OnMarkers(SessionPlayer from, PacketReader reader) {
        if (from == null || from.IsLocal) {
            return;
        }

        var lists = NewLists();
        for (var c = 0; c < Colors; c++) {
            // Se leen todos los puntos enviados (para no descolocar la lectura) y se guardan como mucho los que caben
            int count = reader.ReadByte();
            for (var i = 0; i < count; i++) {
                var point = new Vector2(reader.ReadFloat(), reader.ReadFloat());
                if (lists[c].Count < MaxPerColor && Valid(point.x) && Valid(point.y)) {
                    lists[c].Add(point);
                }
            }
        }

        _partners[from.Id] = lists;
        Log.Info($"Marcas del mapa de {from.Name}: {Count(lists)}");
        Refresh();
    }

    private static bool Valid(float value) => !float.IsNaN(value) && !float.IsInfinity(value) && Mathf.Abs(value) <= MaxCoordinate;

    /// <summary>Con el mapa abierto, lo que cambió se ve ya (sin cerrarlo y abrirlo).</summary>
    private void Refresh() {
        if (_shownOn != null && _shownOn.isActiveAndEnabled) {
            AddPartnerMarkers(_shownOn);
        }
    }

    /// <summary>Después de colocar las propias: copias de las mismas marcas del juego en los sitios de los compañeros.</summary>
    private void AddPartnerMarkers(GameMap map) {
        DestroyCopies();
        if (map == null || !HostSettings.PartnerMarkers || _partners.Count == 0 || _hiddenMode != null && _hiddenMode()) {
            return;
        }

        if (_templatesField.GetValue(map) is not GameObject[] templates) {
            return;
        }

        _shownOn = map;
        foreach (var lists in _partners.Values) {
            for (var c = 0; c < Colors && c < templates.Length; c++) {
                var template = templates[c];
                if (template == null || lists[c].Count == 0) {
                    continue;
                }

                foreach (var point in lists[c]) {
                    var copy = Copy(template);
                    var z = template.transform.localPosition.z;
                    copy.transform.localPosition = new Vector3(point.x, point.y, z);
                    _copies.Add(copy);
                }
            }
        }
    }

    /// <summary>
    /// Copia de una marca del juego sin lo que la hace seleccionable en el menú de marcas (sus componentes
    /// <c>InvMarker…</c> y su collider) ni FSM. Se crea dentro de un objeto apagado para que esos componentes no lleguen a
    /// encenderse (al encenderse, <c>InvMarker</c> se apunta en la lista de marcas activas del juego).
    /// </summary>
    private static GameObject Copy(GameObject template) {
        var parent = template.transform.parent;
        var holder = new GameObject("SilksongCoop holder");
        holder.SetActive(false);
        holder.transform.SetParent(parent, false);
        var copy = Object.Instantiate(template, holder.transform, false);
        copy.name = "SilksongCoop marca del compañero";
        foreach (var behaviour in copy.GetComponentsInChildren<MonoBehaviour>(true)) {
            if (behaviour is PlayMakerFSM || behaviour.GetType().Name.StartsWith("InvMarker", StringComparison.Ordinal)) {
                Object.DestroyImmediate(behaviour);
            }
        }

        foreach (var collider in copy.GetComponentsInChildren<Collider2D>(true)) {
            Object.DestroyImmediate(collider);
        }

        copy.transform.SetParent(parent, false);
        Object.Destroy(holder);
        copy.SetActive(true);
        return copy;
    }

    private void DestroyCopies() {
        foreach (var copy in _copies) {
            if (copy != null) {
                Object.Destroy(copy);
            }
        }

        _copies.Clear();
        _shownOn = null;
    }

    public string Describe() => $"marcas[enviadas={Count(_sent)} conocidas={Known} puestas={Shown}]";
}
