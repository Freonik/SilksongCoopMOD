using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SilksongCoop.Game.World;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Features;

/// <summary>
/// «Ponerme al nivel del host»: un invitado, sentado en un banco, puede igualar su Hornet a la del anfitrión en máscaras,
/// seda, aguja, habilidades, blasones y herramientas desbloqueados y sus mejoras (lo que mide el avance, ver
/// <see cref="CharacterData.MergeHostLevel"/>). Pensado para mundos que empiezan desde una partida avanzada del host, donde
/// un invitado nuevo empieza de cero. Nadie pierde nada: de cada número se queda el mayor y de cada habilidad,
/// herramienta o blasón, los que tenga cualquiera de los dos. Lo equipado no se toca, ni el blasón Maldito.
/// <para>
/// Primero se pide al host lo suyo y se enseña un resumen de lo que cambia, que hay que confirmar. Antes de aplicarlo se
/// guarda en este PC una copia de los campos que cambian, y «Deshacer» la devuelve. El host lo puede apagar con el ajuste
/// «Ponerse al nivel del host».
/// </para>
/// </summary>
internal sealed class MatchHostLevel {
    /// <summary>Un invitado pide el nivel del host (→ el host).</summary>
    public const MessageType LevelRequest = (MessageType) 111;

    /// <summary>
    /// El host responde con sus datos de nivel (→ quien los pidió): JSON comprimido, que no cabe en un mensaje normal
    /// (las herramientas y los blasones con sus huecos), así que va por la transferencia grande. Es el número de
    /// <c>LevelData</c> de esta función; los 1 a 4 los usan el mundo, el personaje, el progreso y las skins.
    /// </summary>
    private const byte LargeLevelData = 5;

    /// <summary>Tiempo para confirmar tras ver el resumen.</summary>
    private const float ConfirmSeconds = 20f;

    /// <summary>Lo más que se acepta de la respuesta del host (lo que llega de la red se comprueba).</summary>
    private const int MaxResponseChars = 256 * 1024;

    private GameSession _session;
    private JObject _pending;
    private float _pendingUntil;
    private bool _waiting;
    private string _status = string.Empty;

    static MatchHostLevel() {
        MessageRoutes.Register(LevelRequest, Route.Server, reliable: true);
    }

    /// <summary>Lo último que pasó, para el panel (resumen, «hecho», o por qué no se pudo).</summary>
    public string Status {
        get => _status;
        private set {
            // Cada paso queda en el registro (el panel solo lo enseña mientras está abierto)
            if (value != _status && !string.IsNullOrEmpty(value)) {
                Log.Info($"Ponerse al nivel del host: {value}");
            }

            _status = value ?? string.Empty;
        }
    }

    /// <summary>Cuántas veces cambió <see cref="Status"/> (para que el panel repinte aunque el texto sea el mismo).</summary>
    public int StatusVersion { get; private set; }

    /// <summary>Hay un resumen esperando confirmación.</summary>
    public bool WaitingConfirm => _pending != null && Time.unscaledTime < _pendingUntil;

    /// <summary>Hay una copia de antes del cambio en este mundo, que se puede devolver.</summary>
    public bool CanUndo => _session != null && File.Exists(BackupPath());

    public void Attach(GameSession session) {
        _session = session;
        session.On(LevelRequest, OnRequest);
        session.LargeMessage += OnLarge;
        _pending = null;
        _waiting = false;
        Status = string.Empty;
    }

    public void Detach() {
        if (_session != null) {
            _session.On(LevelRequest, null);
            _session.LargeMessage -= OnLarge;
        }

        _session = null;
        _pending = null;
        _waiting = false;
    }

    private static bool Sitting() {
        var pd = PlayerData.instance;
        var hero = HeroController.instance;
        return pd != null && hero != null && pd.atBench && hero.controlReqlinquished;
    }

    private void SetStatus(string text) {
        Status = text;
        StatusVersion++;
    }

    /// <summary>Primer paso: pide al host su nivel (solo un invitado sentado en un banco).</summary>
    public void Request() {
        if (_session == null || _session.IsHost) {
            SetStatus(Lang.T("Solo los invitados se ponen al nivel del host", "Only guests can match the host's level"));
            return;
        }

        if (!HostSettings.AllowMatchHost) {
            SetStatus(Lang.T("El host no lo permite en este mundo", "The host doesn't allow it in this world"));
            return;
        }

        if (!Sitting()) {
            SetStatus(Lang.T("Siéntate en un banco para cambiar tu personaje", "Sit on a bench to change your character"));
            Log.Info($"Ponerse al nivel del host: no está sentada (atBench={PlayerData.instance?.atBench}, " +
                     $"control cedido={HeroController.instance?.controlReqlinquished})");
            return;
        }

        _waiting = true;
        _pending = null;
        SetStatus(Lang.T("Pidiendo al host su nivel…", "Asking the host for their level…"));
        _session.Begin(LevelRequest);
        _session.End();
    }

    private void OnRequest(SessionPlayer from, PacketReader reader) {
        var pd = PlayerData.instance;
        if (_session == null || !_session.IsHost || pd == null || from == null || from.IsLocal) {
            return;
        }

        // Apagado por el host: no se responde (el invitado ya no ve el botón; esto es por si llega igual)
        if (!HostSettings.AllowMatchHost) {
            Log.Info($"El jugador {from.Id} pide el nivel del host, pero el host no lo permite");
            return;
        }

        Log.Info($"El jugador {from.Id} pide el nivel del host para ponerse al día");
        var json = CharacterData.ExtractHostLevel(pd).ToString(Formatting.None);
        _session.SendLargeTo(from, LargeLevelData, GzipText.Compress(json));
    }

    private void OnLarge(SessionPlayer from, byte kind, byte[] data) {
        // En el invitado, lo grande que llega sin remitente es del host
        if (kind != LargeLevelData || _session == null || _session.IsHost || !_waiting) {
            return;
        }

        _waiting = false;
        JObject host;
        try {
            host = JObject.Parse(GzipText.Decompress(data, MaxResponseChars));
        } catch (Exception e) when (e is JsonException or InvalidDataException or IOException) {
            Log.Warn($"El nivel del host no se pudo leer: {e.Message}");
            SetStatus(Lang.T("El nivel del host no llegó bien", "The host's level didn't arrive correctly"));
            return;
        }

        var pd = PlayerData.instance;
        if (pd == null) {
            return;
        }

        var change = CharacterData.MergeHostLevel(host, pd);
        if (!change.Any) {
            SetStatus(Lang.T("Ya tienes todo lo que tiene el host", "You already have everything the host has"));
            return;
        }

        _pending = host;
        _pendingUntil = Time.unscaledTime + ConfirmSeconds;
        SetStatus(Lang.F("Ganarás: {0}. Pulsa «Confirmar» para aplicarlo.", "You'll get: {0}. Press «Confirm» to apply it.",
            Summarize(change)));
    }

    /// <summary>Lo que ganaría el personaje local, en palabras (nunca vacío si hay algo que cambiar).</summary>
    private static string Summarize(CharacterData.HostLevelChange change) {
        var text = new StringBuilder();
        void Add(int count, string one, string many) {
            if (count <= 0) {
                return;
            }

            if (text.Length > 0) {
                text.Append(", ");
            }

            text.Append(count == 1 ? $"1 {one}" : $"{count} {many}");
        }

        Add(change.Masks, Lang.T("máscara", "mask"), Lang.T("máscaras", "masks"));
        Add(change.SilkSpools, Lang.T("carrete de seda", "silk spool"), Lang.T("carretes de seda", "silk spools"));
        Add(change.NeedleUpgrades, Lang.T("mejora de la aguja", "needle upgrade"), Lang.T("mejoras de la aguja", "needle upgrades"));
        Add(change.Abilities, Lang.T("habilidad", "ability"), Lang.T("habilidades", "abilities"));
        Add(change.Crests, Lang.T("blasón", "crest"), Lang.T("blasones", "crests"));
        Add(change.Tools, Lang.T("herramienta", "tool"), Lang.T("herramientas", "tools"));
        Add(change.Other, Lang.T("otra mejora", "other upgrade"), Lang.T("otras mejoras", "other upgrades"));
        // Lo que no entra en ninguna cuenta (p. ej. solo máscaras a medias o avisos de ayuda)
        return text.Length > 0 ? text.ToString() : Lang.T("avances menores", "minor progress");
    }

    /// <summary>Segundo paso: aplica lo del resumen (guardando antes una copia para deshacerlo).</summary>
    public void Confirm() {
        var pd = PlayerData.instance;
        var hero = HeroController.instance;
        if (!HostSettings.AllowMatchHost) {
            _pending = null;
            SetStatus(Lang.T("El host no lo permite en este mundo", "The host doesn't allow it in this world"));
            return;
        }

        if (!WaitingConfirm || pd == null || hero == null) {
            _pending = null;
            SetStatus(Lang.T("Vuelve a pedirlo: el resumen caducó", "Ask again: the summary expired"));
            return;
        }

        if (!Sitting()) {
            SetStatus(Lang.T("Siéntate en un banco para cambiar tu personaje", "Sit on a bench to change your character"));
            return;
        }

        // Se calcula otra vez con lo que tiene ahora (pudo cambiar desde el resumen)
        var change = CharacterData.MergeHostLevel(_pending, pd);
        _pending = null;
        if (!change.Any) {
            SetStatus(Lang.T("Ya tienes todo lo que tiene el host", "You already have everything the host has"));
            return;
        }

        if (!SaveBackup(pd, change)) {
            SetStatus(Lang.T("No se pudo guardar la copia de seguridad: no se cambia nada", "Couldn't save the backup: nothing was changed"));
            return;
        }

        var applied = CharacterData.ApplyHostLevel(change.Fields, pd);
        Refresh(hero);
        Log.Info($"Personaje puesto al nivel del host ({applied} campos)");
        SetStatus(Lang.T("Hecho: tu personaje está al nivel del host. «Deshacer» lo devuelve como estaba.",
            "Done: your character matches the host's level. «Undo» puts it back as it was."));
    }

    /// <summary>Devuelve el personaje a como estaba antes del último cambio (la copia guardada en este PC).</summary>
    public void Undo() {
        var pd = PlayerData.instance;
        var hero = HeroController.instance;
        if (_session == null || pd == null || hero == null || !File.Exists(BackupPath())) {
            return;
        }

        if (!Sitting()) {
            SetStatus(Lang.T("Siéntate en un banco para cambiar tu personaje", "Sit on a bench to change your character"));
            return;
        }

        var path = BackupPath();
        try {
            var backup = JObject.Parse(File.ReadAllText(path));
            if (backup["fields"] is not JObject fields) {
                throw new JsonException("la copia no tiene campos");
            }

            CharacterData.ApplyHostLevel(fields, pd);
            File.Delete(path);
            Refresh(hero, shrank: true);
            Log.Info("Personaje devuelto a como estaba antes de ponerse al nivel del host");
            SetStatus(Lang.T("Tu personaje vuelve a estar como antes", "Your character is back as it was"));
        } catch (Exception e) when (e is IOException or JsonException) {
            Log.Warn($"No se pudo deshacer el cambio de personaje: {e.Message}");
            SetStatus(Lang.T("No se pudo deshacer", "Couldn't undo"));
        }
    }

    /// <summary>
    /// Deja el personaje al día tras el cambio: vida y seda llenas con lo nuevo (está sentada en un banco, que ya las llena
    /// al descansar) y guardado, que lo envía también al host.
    /// </summary>
    private static void Refresh(HeroController hero, bool shrank = false) {
        try {
            hero.MaxHealth();
            hero.RefillSilkToMax();
            // El HUD no cuenta solo las máscaras nuevas: cada máscara de más espera en «Inactive» el «MAX HP UP» que manda el
            // juego al ganar una. Y se avisa del cambio de vida a lo que lo escucha (seda, herramientas)
            if (shrank) {
                // Con menos máscaras (al deshacer), las de más se quitan al volver a montar el HUD como al aparecer: si no,
                // se quedaban vacías
                EventRegister.SendEvent(EventRegister.GetEventHashCode("HUD APPEAR RESET"));
            } else {
                // Por EventRegister, como el juego: las máscaras del HUD lo reciben con sus EventResponder, no por PlayMaker
                EventRegister.SendEvent(EventRegister.GetEventHashCode("MAX HP UP"));
            }
            EventRegister.SendEvent(EventRegisterEvents.HealthUpdate);
            GameManager.instance.SaveGame(null);
        } catch (Exception e) {
            Log.Warn($"El personaje cambió, pero no se pudo refrescar: {e.Message}");
        }
    }

    private string HostName() {
        foreach (var player in _session.Players) {
            if (player.Id == GameSession.HostPlayerId) {
                return player.Name;
            }
        }

        return string.Empty;
    }

    /// <summary>Guarda los valores de antes de los campos que van a cambiar. False si no se pudo escribir.</summary>
    private bool SaveBackup(PlayerData pd, CharacterData.HostLevelChange change) {
        try {
            var now = CharacterData.ExtractHostLevel(pd);
            var fields = new JObject();
            foreach (var property in change.Fields.Properties()) {
                if (now[property.Name] != null) {
                    fields[property.Name] = now[property.Name];
                }
            }

            var path = BackupPath();
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            SafeFile.Write(path, new JObject { ["fields"] = fields }.ToString(Formatting.None));
            return true;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            Log.Warn($"No se pudo guardar la copia del personaje: {e.Message}");
            return false;
        }
    }

    /// <summary>
    /// La copia de antes del cambio, por mundo: el invitado no sabe el identificador del mundo del host, así que se usa el
    /// nombre del host y una huella del código de la partida (que es fijo para cada mundo y no se escribe en claro).
    /// </summary>
    private string BackupPath() {
        var name = $"{HostName()}_{Fingerprint(_session?.RoomCode)}";
        foreach (var c in Path.GetInvalidFileNameChars()) {
            name = name.Replace(c, '-');
        }

        if (name.Trim('_', '-').Length == 0) {
            name = "mundo";
        }

        return Path.Combine(Application.persistentDataPath, "SilksongCoop", "Characters", $"{name}.json");
    }

    private static string Fingerprint(string code) {
        if (string.IsNullOrEmpty(code)) {
            return string.Empty;
        }

        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(Encoding.UTF8.GetBytes("level|" + code));
        return BitConverter.ToString(hash, 0, 4).Replace("-", string.Empty);
    }
}
