using System;
using System.Collections.Generic;
using System.Reflection;
using GlobalEnums;
using HarmonyLib;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Los compañeros en el mapa: cada jugador envía a todos, 4 veces por segundo, su sala y su posición en ella como
/// fracción del tamaño de la sala (el que recibe no conoce el tamaño de una sala que no tiene cargada). Con el mapa
/// abierto, el rápido o el del inventario, cada compañero sale como una copia del icono de la brújula, de su color, con
/// su nombre debajo y en rojo si está caído; solo en salas que ese mapa muestra. Como en HK, hace falta la brújula: el
/// que la lleva puesta sale en el mapa de los demás y ve a los que también la llevan. El anfitrión puede quitar esa
/// condición («Compañeros en el mapa sin brújula») o apagarlo todo («Ver a los compañeros en el mapa»).
/// </summary>
internal sealed class PartnerMap {
    /// <summary>Dónde está un jugador (jugador → todos, sin garantía: el siguiente lo reemplaza).</summary>
    public const MessageType Message = (MessageType) 77;

    private const float SendSeconds = 0.25f;

    /// <summary>Sin noticias en este tiempo, el icono se quita (se fue, o se perdieron los mensajes).</summary>
    private const float StaleSeconds = 3f;

    private const int MaxSceneBytes = 64;

    /// <summary>Distancia del nombre bajo el icono y tamaño de su letra, en unidades del mapa.</summary>
    private const float LabelOffset = 0.45f;

    private const float LabelScale = 0.85f;

    private static readonly Color[] Colors = {
        new(0.45f, 0.8f, 1f), new(0.5f, 1f, 0.55f), new(1f, 0.85f, 0.35f), new(0.85f, 0.6f, 1f)
    };

    private static readonly Color DownedColor = new(1f, 0.35f, 0.35f);

    private sealed class Entry {
        public byte State;
        public string Scene = string.Empty;
        public float X;
        public float Y;
        public float At;
        public GameObject Icon;
        public TextMesh Label;
        public GameMap Map;
        public string LastNote;
    }

    private readonly Dictionary<ushort, Entry> _entries = new();
    private GameSession _session;
    private float _nextSend;
    private bool _reflectionFailed;

    private static bool _compassLookedUp;
    private static Func<object> _compassTool;
    private static PropertyInfo _isEquipped;
    private static bool _compassFailed;
    private static FieldInfo _compassField;
    private static MethodInfo _zoneOf;
    private static MethodInfo _sceneInfo;
    private static MethodInfo _mapPosition;

    static PartnerMap() {
        MessageRoutes.Register(Message, Route.Everyone, reliable: false);
    }

    public void Attach(GameSession session) {
        _session = session;
        ClearAll();
        session.On(Message, OnPosition);
        session.PlayerLeft += OnPlayerLeft;
    }

    public void Detach() {
        if (_session != null) {
            _session.On(Message, null);
            _session.PlayerLeft -= OnPlayerLeft;
        }

        _session = null;
        ClearAll();
    }

    /// <summary>Llamar cada frame: envía la posición propia.</summary>
    public void Update() {
        if (_session == null || !_session.CanSend || Time.unscaledTime < _nextSend) {
            return;
        }

        _nextSend = Time.unscaledTime + SendSeconds;
        var state = ReadLocal(out var scene, out var x, out var y);
        var writer = _session.Begin(Message);
        PartnerMapCodec.Write(writer, state, scene, x, y);
        _session.End();
    }

    /// <summary>Llamar al final de cada frame: coloca los iconos (el mapa apaga lo que no conoce al abrirse).</summary>
    public void LateUpdate() {
        if (_entries.Count == 0) {
            return;
        }

        // Como en HK: sin la brújula puesta tampoco se ve a los demás (salvo que el anfitrión diga que no hace falta)
        var map = HostSettings.PartnersOnMapWithoutCompass || CompassEquipped() ? OpenMap() : null;
        var now = Time.unscaledTime;
        foreach (var entry in _entries.Values) {
            if (map == null || now - entry.At > StaleSeconds || entry.State == PartnerMapCodec.StateHidden || !HostSettings.PartnersOnMap ||
                !Place(map, entry)) {
                Hide(entry);
            }
        }
    }

    /// <summary>El interior del submarino de Sea of Sorrow: en el mapa no es una sala propia.</summary>
    private const string SubmarineScene = "Bay_Submersible";

    private static byte ReadLocal(out string scene, out float x, out float y) {
        scene = CoopRunner.CurrentScene();
        x = y = 0f;
        var gm = GameManager.instance;
        var hero = HeroController.instance;
        if (!HostSettings.PartnersOnMap || scene.Length == 0 || gm == null || hero == null || gm.tilemap == null ||
            gm.tilemap.width <= 0 || gm.tilemap.height <= 0) {
            return PartnerMapCodec.StateHidden;
        }

        if (!HostSettings.PartnersOnMapWithoutCompass && !CompassEquipped()) {
            return PartnerMapCodec.StateHidden;
        }

        if (scene == SubmarineScene) {
            // Dentro del submarino de Sea of Sorrow el mapa del juego usa «<sala donde entró>_sub» (GameMap.GetSceneName);
            // solo este PC sabe por dónde entró
            var pd = gm.playerData;
            var entered = pd?.BaySubEnteredFromScene;
            if (string.IsNullOrEmpty(entered) && pd != null) {
                entered = FastTravelScenes.GetSceneName(pd.BaySubmersibleLocation);
            }

            if (!string.IsNullOrEmpty(entered)) {
                scene = entered + "_sub";
            }
        }

        var position = hero.transform.position;
        x = position.x / gm.tilemap.width;
        y = position.y / gm.tilemap.height;
        return Revive.LocalDowned || hero.cState.dead ? PartnerMapCodec.StateDowned : PartnerMapCodec.StateStanding;
    }

    private static bool CompassEquipped() {
        try {
            if (!_compassLookedUp) {
                _compassLookedUp = true;
                var type = typeof(GlobalSettings.Gameplay);
                var member = type == null ? null : (MemberInfo) AccessTools.Property(type, "CompassTool") ?? AccessTools.Field(type, "CompassTool");
                _compassTool = member switch {
                    PropertyInfo property => () => property.GetValue(null),
                    FieldInfo field => () => field.GetValue(null),
                    _ => null
                };
                if (_compassTool == null) {
                    Log.Warn("Mapa: no se encontró la brújula del juego; los compañeros salen en el mapa sin ella");
                }
            }

            if (_compassTool == null) {
                return true;
            }

            var tool = _compassTool();
            if (tool == null) {
                return false;
            }

            if (_isEquipped == null) {
                _isEquipped = AccessTools.Property(tool.GetType(), "IsEquipped");
                Log.Info(_isEquipped == null
                    ? "Mapa: la brújula del juego no dice si está puesta; los compañeros no salen sin el ajuste «sin brújula»"
                    : $"Mapa: brújula del juego encontrada (puesta: {_isEquipped.GetValue(tool)})");
            }

            return _isEquipped != null && (bool) _isEquipped.GetValue(tool);
        } catch (Exception e) {
            // Al salir al menú (créditos, salir de la partida) las herramientas ya no están: no es un fallo
            if (GameManager.instance is not { GameState: GlobalEnums.GameState.PLAYING }) {
                return false;
            }

            if (!_compassFailed) {
                _compassFailed = true;
                Log.Warn($"Mapa: no se pudo leer la brújula: {e.Message}");
            }

            return false;
        }
    }

    private void OnPosition(SessionPlayer from, PacketReader reader) {
        if (from == null || from.IsLocal) {
            return;
        }

        if (!PartnerMapCodec.TryRead(reader, MaxSceneBytes, out var state, out var scene, out var x, out var y)) {
            return;
        }

        if (!_entries.TryGetValue(from.Id, out var entry)) {
            entry = new Entry();
            _entries[from.Id] = entry;
        }

        entry.State = state;
        entry.Scene = scene;
        entry.X = x;
        entry.Y = y;
        entry.At = Time.unscaledTime;
    }

    private void OnPlayerLeft(SessionPlayer player) {
        if (_entries.TryGetValue(player.Id, out var entry)) {
            Destroy(entry);
            _entries.Remove(player.Id);
        }
    }

    private void ClearAll() {
        foreach (var entry in _entries.Values) {
            Destroy(entry);
        }

        _entries.Clear();
    }

    /// <summary>El mapa que se ve ahora (el rápido o el del inventario), o null.</summary>
    private static GameMap OpenMap() {
        var gm = GameManager.instance;
        if (gm == null || gm.gameMap == null) {
            return null;
        }

        var map = gm.gameMap.GetComponent<GameMap>();
        return map != null && map.isActiveAndEnabled ? map : null;
    }

    private bool Place(GameMap map, Entry entry) {
        if (!Reflect()) {
            return false;
        }

        var zone = _zoneOf.Invoke(map, new object[] { entry.Scene });
        var args = new object[] { entry.Scene, zone, null, null, null };
        _sceneInfo.Invoke(map, args);
        var mapScene = args[2];
        var sceneObject = args[3] as GameObject;
        var why = mapScene == null || sceneObject == null ? "el mapa no tiene esa sala"
            : !sceneObject.activeInHierarchy ? "su sala no sale en este mapa"
            : !Drawn(sceneObject) ? "su sala no está dibujada" : null;
        if (why != null) {
            NoteHidden(entry, why);
            return false;
        }

        var scenePos = (Vector2) args[4];
        // Con tamaño 1×1 la fracción que envía el compañero hace de posición en la sala
        var position = (Vector2) _mapPosition.Invoke(map,
            new[] { new Vector2(entry.X, entry.Y), mapScene, sceneObject, scenePos, (object) Vector2.one });
        if (position.x <= -999f) {
            return false;
        }

        if (!EnsureIcon(map, entry)) {
            return false;
        }

        var z = entry.Icon.transform.localPosition.z;
        entry.Icon.transform.localPosition = new Vector3(position.x, position.y, z);
        var color = entry.State == PartnerMapCodec.StateDowned ? DownedColor : ColorOf(entry);
        Tint(entry.Icon, color);

        if (!entry.Icon.activeSelf) {
            entry.Icon.SetActive(true);
        }

        NoteHidden(entry, null);

        return true;
    }

    /// <summary>El icono de la brújula puede ser un sprite de Unity o uno de tk2d: se tiñen los dos (no el nombre).</summary>
    private static void Tint(GameObject icon, Color color) {
        foreach (var sprite in icon.GetComponentsInChildren<SpriteRenderer>(true)) {
            sprite.color = color;
        }

        foreach (var sprite in icon.GetComponentsInChildren<tk2dBaseSprite>(true)) {
            sprite.color = color;
        }
    }

    /// <summary>Al registro, solo cuando cambia: por qué no se ve un compañero en el mapa (o que ya se ve).</summary>
    private static void NoteHidden(Entry entry, string why) {
        var note = why ?? "visible";
        if (entry.LastNote == note + entry.Scene) {
            return;
        }

        entry.LastNote = note + entry.Scene;
        Log.Info(why == null ? $"Mapa: se muestra a un compañero en {entry.Scene}"
            : $"Mapa: no se muestra a un compañero en {entry.Scene}: {why}");
    }

    /// <summary>Si la sala ya está dibujada en el mapa (las que no se han visitado no tienen dibujo).</summary>
    private static bool Drawn(GameObject sceneObject) {
        var sprite = sceneObject.GetComponent<SpriteRenderer>();
        return sprite == null || (sprite.enabled && sprite.sprite != null);
    }

    private Color ColorOf(Entry entry) {
        foreach (var pair in _entries) {
            if (pair.Value == entry) {
                return ColorOf(pair.Key);
            }
        }

        return Colors[0];
    }

    /// <summary>El color de un jugador (el de su brújula en el mapa y sus marcas), el mismo en todos los PC.</summary>
    public static Color ColorOf(ushort playerId) => Colors[playerId % Colors.Length];

    private bool EnsureIcon(GameMap map, Entry entry) {
        if (entry.Icon != null && entry.Map == map) {
            return true;
        }

        Destroy(entry);
        var compass = _compassField.GetValue(map) as GameObject;
        if (compass == null) {
            return false;
        }

        entry.Map = map;
        entry.Icon = UnityEngine.Object.Instantiate(compass, map.transform, false);
        entry.Icon.name = "Coop Partner Icon";
        // La copia no debe seguir al jugador local ni apagarse sola: fuera sus FSM
        foreach (var fsm in entry.Icon.GetComponentsInChildren<PlayMakerFSM>(true)) {
            UnityEngine.Object.Destroy(fsm);
        }

        var name = NameOf(entry);
        var font = CoopHudCanvas.BodyFont;
        var renderer = entry.Icon.GetComponentInChildren<Renderer>(true);
        if (font != null && name.Length > 0) {
            var label = new GameObject("Nombre");
            label.transform.SetParent(entry.Icon.transform, false);
            // En la capa del icono: la cámara del mapa solo dibuja la suya
            label.layer = entry.Icon.layer;
            // Tamaño y distancia en unidades del mapa, sea cual sea la escala del icono
            var iconScale = Mathf.Abs(entry.Icon.transform.lossyScale.x);
            var ratio = iconScale > 0.0001f ? Mathf.Abs(map.transform.lossyScale.x) / iconScale : 1f;
            label.transform.localPosition = new Vector3(0f, -LabelOffset * ratio, 0f);
            label.transform.localScale = Vector3.one * (LabelScale * ratio);
            var text = label.AddComponent<TextMesh>();
            text.font = font;
            text.text = name;
            text.fontSize = 48;
            text.characterSize = 0.1f;
            text.anchor = TextAnchor.UpperCenter;
            text.alignment = TextAlignment.Center;
            text.color = Color.white;
            var labelRenderer = label.GetComponent<MeshRenderer>();
            labelRenderer.sharedMaterial = font.material;
            if (renderer != null) {
                labelRenderer.sortingLayerID = renderer.sortingLayerID;
                labelRenderer.sortingOrder = renderer.sortingOrder + 1;
            }

            entry.Label = text;
        }

        return true;
    }

    private string NameOf(Entry entry) {
        foreach (var pair in _entries) {
            if (pair.Value == entry && _session != null && _session.TryGetPlayer(pair.Key, out var player)) {
                return player.Name ?? string.Empty;
            }
        }

        return string.Empty;
    }

    private static void Hide(Entry entry) {
        if (entry.Icon != null && entry.Icon.activeSelf) {
            entry.Icon.SetActive(false);
        }
    }

    private static void Destroy(Entry entry) {
        if (entry.Icon != null) {
            UnityEngine.Object.Destroy(entry.Icon);
        }

        entry.Icon = null;
        entry.Label = null;
        entry.Map = null;
    }

    private bool Reflect() {
        if (_mapPosition != null) {
            return true;
        }

        if (_reflectionFailed) {
            return false;
        }

        try {
            var type = typeof(GameMap);
            var sceneType = typeof(GameMapScene);
            _compassField = AccessTools.Field(type, "compassIcon");
            _zoneOf = AccessTools.Method(type, "GetMapZoneFromSceneName", new[] { typeof(string) });
            if (sceneType != null) {
                _sceneInfo = AccessTools.Method(type, "GetSceneInfo", new[] {
                    typeof(string), typeof(MapZone), sceneType.MakeByRefType(), typeof(GameObject).MakeByRefType(),
                    typeof(Vector2).MakeByRefType()
                });
                _mapPosition = AccessTools.Method(type, "GetMapPosition", new[] {
                    typeof(Vector2), sceneType, typeof(GameObject), typeof(Vector2), typeof(Vector2)
                });
            }
        } catch (Exception e) {
            Log.Error("Mapa: buscando las piezas del mapa del juego", e);
        }

        if (_compassField == null || _zoneOf == null || _sceneInfo == null || _mapPosition == null) {
            _reflectionFailed = true;
            _mapPosition = null;
            Log.Warn("Mapa: esta versión del juego no tiene las piezas esperadas del mapa; los compañeros no se verán en él");
            return false;
        }

        Log.Info("Mapa: piezas del mapa del juego encontradas");
        return true;
    }
}
