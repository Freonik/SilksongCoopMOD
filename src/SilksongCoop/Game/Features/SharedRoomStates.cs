using System;
using System.Collections.Generic;
using HarmonyLib;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Salas cuyo estado sale del personaje de cada uno. La isla del pirata (<c>Bay_Treasure_Island</c>) está hundida para quien
/// ya tiene el blasón de marinero mejorado y en tormenta, con el capitán, para quien no: los dos jugadores estaban en la
/// misma sala pero en islas distintas. Uno veía suelo donde el otro tenía mar (al caer, uno se hundía en el agua salada),
/// cada uno reaparecía en un sitio (uno en el submarino, el otro en la isla) y la pelea del otro no arrancaba bien.
/// <para>
/// Mientras estén juntos, la sala usa el estado de quien aún no lo tiene: todos en la tormenta, la pelea juntos y cada
/// uno enlaza su propio blasón. Cada PC avisa a todos de su valor (es del personaje); la sala se fuerza al cargar, o en
/// cuanto entra alguien que aún no lo tiene, y no vuelve atrás hasta la próxima carga (no cambia bajo los pies). Si este
/// PC llegó por una puerta que solo existe en el otro estado (el barco de la isla hundida), no se fuerza: sin esa puerta
/// la pantalla se queda a oscuras.
/// </para>
/// </summary>
internal sealed class SharedRoomStates {
    /// <summary>Valores propios de las salas de la tabla (→ todos).</summary>
    public const MessageType Message = (MessageType) 137;

    private const int MaxNameBytes = 64;
    private const float ResendSeconds = 5f;

    private sealed class Row {
        public string Scene;

        /// <summary>El objeto con el <c>TestGameObjectActivator</c> que elige el estado.</summary>
        public string ObjectName;

        /// <summary>El sí/no del personaje que mira (con él, el estado «activar»; sin él, el de «apagar»).</summary>
        public string PdBool;
    }

    private static readonly Row[] Rows = {
        new() { Scene = "Bay_Treasure_Island", ObjectName = "Scene States", PdBool = "upgradedSeafarerCrest" }
    };

    private static SharedRoomStates _current;

    private static readonly AccessTools.FieldRef<TestGameObjectActivator, GameObject> ActivateRef =
        AccessTools.FieldRefAccess<TestGameObjectActivator, GameObject>("activateGameObject");

    private static readonly AccessTools.FieldRef<TestGameObjectActivator, GameObject> DeactivateRef =
        AccessTools.FieldRefAccess<TestGameObjectActivator, GameObject>("deactivateGameObject");

    /// <summary>Lo último que dijo cada jugador de cada sí/no de la tabla.</summary>
    private readonly Dictionary<ushort, Dictionary<string, bool>> _remote = new();

    private GameSession _session;
    private string _scene = string.Empty;
    private bool _forced;
    private float _nextSend;
    private float _nextCheck;
    private string _lastSent = string.Empty;

    static SharedRoomStates() {
        MessageRoutes.Register(Message, Route.Everyone, reliable: true);
        RoomIndex.Track<TestGameObjectActivator>();
    }

    public static void Install(Harmony harmony) {
        var evaluate = AccessTools.Method(typeof(TestGameObjectActivator), "Evaluate");
        if (evaluate == null) {
            Log.Warn("Estado de sala compartido: no se encontró TestGameObjectActivator.Evaluate; cada PC verá la sala según su personaje");
            return;
        }

        harmony.Patch(evaluate, postfix: new HarmonyMethod(typeof(SharedRoomStates), nameof(EvaluatePostfix)));
    }

    public void Attach(GameSession session) {
        _session = session;
        _current = this;
        _remote.Clear();
        _scene = string.Empty;
        _forced = false;
        _nextSend = 0f;
        _lastSent = string.Empty;
        session.On(Message, OnMessage);
    }

    public void Detach() {
        _session?.On(Message, null);
        _session = null;
        if (_current == this) {
            _current = null;
        }

        _remote.Clear();
    }

    /// <summary>Llamar cada frame con la sala actual.</summary>
    private readonly List<TestGameObjectActivator> _activatorFound = new();

    public void Update(string scene) {
        if (_session == null) {
            return;
        }

        try {
            var now = Time.unscaledTime;
            if (scene != _scene) {
                _scene = scene ?? string.Empty;
                _forced = false;
            }

            SendOwn(now);
            if (now < _nextCheck) {
                return;
            }

            _nextCheck = now + 0.5f;
            var row = RowOf(_scene);
            if (row == null || _forced || !ShouldForce(row, out var who)) {
                return;
            }

            // Entró alguien que aún no lo tiene: la sala pasa a su estado ya
            foreach (var activator in RoomIndex.Active(_activatorFound)) {
                if (activator != null && activator.name == row.ObjectName && activator.gameObject.scene.name == row.Scene) {
                    Log.Info($"Estado de sala compartido en {row.Scene}: {who} aún no tiene {row.PdBool}; la sala pasa a su estado");
                    activator.DoEvaluate();
                }
            }
        } catch (Exception e) {
            Log.Warn($"Estado de sala compartido: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>Avisa de los valores propios al cambiar y cada poco (para quien entra después en la sesión).</summary>
    private void SendOwn(float now) {
        var pd = PlayerData.instance;
        if (pd == null || !_session.CanSend || _session.Players.Count < 2) {
            return;
        }

        var text = string.Empty;
        foreach (var row in Rows) {
            text += pd.GetBool(row.PdBool) ? "1" : "0";
        }

        if (text == _lastSent && now < _nextSend) {
            return;
        }

        _lastSent = text;
        _nextSend = now + ResendSeconds;
        var writer = _session.Begin(Message);
        writer.WriteByte((byte) Rows.Length);
        foreach (var row in Rows) {
            writer.WriteString(row.PdBool);
            writer.WriteBool(pd.GetBool(row.PdBool));
        }

        _session.End();
    }

    private void OnMessage(SessionPlayer from, PacketReader reader) {
        if (from == null || from.IsLocal) {
            return;
        }

        var count = reader.ReadByte();
        if (count > 16) {
            return;
        }

        if (!_remote.TryGetValue(from.Id, out var values)) {
            values = new Dictionary<string, bool>();
            _remote[from.Id] = values;
        }

        for (var i = 0; i < count; i++) {
            var name = reader.ReadString(MaxNameBytes);
            var value = reader.ReadBool();
            // Solo los de la tabla
            foreach (var row in Rows) {
                if (row.PdBool == name) {
                    if (!values.TryGetValue(name, out var old) || old != value) {
                        Log.Info($"Estado de sala compartido: {from.Name} tiene {name} = {(value ? "sí" : "no")}");
                    }

                    values[name] = value;
                }
            }
        }
    }

    private static Row RowOf(string scene) {
        foreach (var row in Rows) {
            if (row.Scene == scene) {
                return row;
            }
        }

        return null;
    }

    /// <summary>Este PC lo tiene y un compañero que está en la sala no.</summary>
    private bool ShouldForce(Row row, out string who) {
        who = null;
        var pd = PlayerData.instance;
        if (pd == null || !pd.GetBool(row.PdBool)) {
            return false;
        }

        foreach (var player in _session.Players) {
            if (player.IsLocal || player.Scene != row.Scene || !_remote.TryGetValue(player.Id, out var values) ||
                !values.TryGetValue(row.PdBool, out var value) || value) {
                continue;
            }

            who = player.Name;
            return true;
        }

        return false;
    }

    private static void EvaluatePostfix(TestGameObjectActivator __instance) {
        var self = _current;
        if (self?._session == null || __instance == null) {
            return;
        }

        try {
            var row = RowOf(__instance.gameObject.scene.name);
            if (row == null || __instance.name != row.ObjectName || !self.ShouldForce(row, out var who)) {
                return;
            }

            // La sala se elige al cargar, antes de que Update vea el cambio: que no lo tome luego por otra visita
            if (self._scene != row.Scene) {
                self._scene = row.Scene;
                self._forced = false;
            }

            var activate = ActivateRef(__instance);
            var deactivate = DeactivateRef(__instance);
            if (activate == null || deactivate == null) {
                return;
            }

            // Llegó por una puerta que solo está en el estado propio: sin ella se queda a oscuras
            var gate = GameManager.instance != null ? GameManager.instance.GetEntryGateName() : null;
            if (!self._forced && !string.IsNullOrEmpty(gate) && HasNamed(activate.transform, gate) &&
                !HasNamed(deactivate.transform, gate)) {
                Log.Info($"Estado de sala compartido en {row.Scene}: se llegó por {gate}, que solo está en {activate.name}; " +
                         "se deja el estado propio");
                self._forced = true;
                return;
            }

            activate.SetActive(false);
            deactivate.SetActive(true);
            self._forced = true;
            Log.Info($"Estado de sala compartido en {row.Scene}: {deactivate.name} en vez de {activate.name}, " +
                     $"porque {who} aún no tiene {row.PdBool}");
        } catch (Exception e) {
            Log.Warn($"Estado de sala compartido al elegir el estado: {e.GetType().Name}: {e.Message}");
        }
    }

    private static bool HasNamed(Transform root, string name) {
        foreach (var child in root.GetComponentsInChildren<Transform>(true)) {
            if (child.name == name) {
                return true;
            }
        }

        return false;
    }
}
