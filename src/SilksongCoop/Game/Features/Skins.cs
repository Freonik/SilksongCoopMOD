using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using BepInEx;
using HarmonyLib;
using SilksongCoop.Game.Players;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.UI;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Skins de Hornet con el formato de hojas de Patchwork: cada skin es una carpeta con hojas completas por colección de
/// sprites (tk2d), <c>&lt;skin&gt;/Spritesheets/&lt;colección&gt;/atlas&lt;N&gt;.png</c> (también vale sin el nivel
/// <c>Spritesheets</c>). <c>N</c> es el índice del material de la colección (de 0 a 15); lo que la skin no trae se ve normal.
/// Se buscan en <c>BepInEx/plugins/SilksongCoop/Skins</c> y, si existen, en las carpetas de Patchwork (cuentan como una skin
/// llamada «Patchwork»; solo se leen sus <c>Spritesheets</c>). Un pack copiado entero, con su <c>Spritesheets</c> unas
/// carpetas más abajo (<c>plugins/Patchwork/Spritesheets</c>), también vale. Cada PC elige la suya en Pausa › Multijugador ›
/// Compañeros y los demás la ven aunque no la tengan.
/// <para>
/// HUD: las colecciones <c>HUD*</c> de la skin propia se ven solo en este PC (el HUD no es de la marioneta): se cambia la
/// textura del material de la colección, que solo usa el HUD propio, y se vuelve a la original al quitar la skin o al salir
/// de la partida. Nunca se envían ni se aceptan de otro PC.
/// </para>
/// <para>
/// Red: la skin se envía entera, en partes de unos 32 MB (la primera, <c>Knight</c>, que es casi toda Hornet): cada parte es
/// un paquete con su huella, y cada jugador anuncia al host la lista de huellas de las suyas (<see cref="SkinInfo"/>); el
/// host la reparte. Las partes van por la red del propio mod (cifrada, sin abrir otro puerto) como transferencia grande de
/// baja prioridad, al ritmo que deja la conexión sin retrasar golpes ni eventos (<see cref="NetConnection.StartBytesPerSecond"/>),
/// y se ven según llegan. Quien no tiene una parte la busca en su caché (<c>SkinCache</c>, por huella) y si no está la pide
/// al host (<see cref="SkinRequest"/>); el host se la envía si la tiene (en memoria o en su caché) o se la pide a su dueño y
/// la reenvía al llegar. Lo que llega de otro PC se valida: como mucho 120 MB, 256 hojas y 160 millones de píxeles por
/// parte y 32 partes por skin, solo PNG de hasta 4096x4096, nombres de colección sin <c>..</c>, <c>/</c> ni <c>\</c>, índices
/// de 0 a 15, ni una hoja del HUD, y se comprueba la huella de cada parte, también al leerla de la caché. En disco solo se
/// escribe el paquete recibido con la huella calculada aquí como nombre; nunca se ejecuta ni se abre fuera del mod.
/// </para>
/// <para>
/// Dibujo: el tk2d de Silksong guarda palabras clave y valores propios por sprite y, al tenerlos, dibuja con copias propias
/// del material (si no, todos los de la colección comparten uno). Los sprites de Hornet y de cada marioneta se registran
/// (sprite → jugador) y se les fuerzan esas copias; un postfijo de <c>tk2dSprite.UpdateMaterial</c> les pone en la copia
/// la hoja de la skin de su dueño o la textura original. El material compartido de la colección no se toca nunca, así que
/// cada jugador puede llevar una skin distinta y el color de la capa (<see cref="CapeColor"/>) sigue funcionando.
/// Las hojas se decodifican y comprimen a BC7 (1 byte por píxel, como las del juego) en un hilo de fondo, de una en una; el hilo
/// principal solo sube cada una a la GPU, sin copia legible en RAM, así que no hay tirones ni cuesta 4 bytes por píxel de vídeo.
/// </para>
/// </summary>
internal sealed class Skins {
    /// <summary>Skin de un jugador: nombre y huellas de sus partes (jugador → host; host → todos, con el jugador delante).</summary>
    public const MessageType SkinInfo = (MessageType) 102;

    /// <summary>Pedir una parte de una skin por su huella (jugador → host; host → dueño, para que la suba).</summary>
    public const MessageType SkinRequest = (MessageType) 103;

    /// <summary>Tipo de transferencia grande con el paquete de una parte de skin (1 y 2: WorldSync; 3: SharedProgress).</summary>
    private const byte LargeSkin = 4;

    /// <summary>
    /// Tamaño máximo del paquete de una parte: cabe en una transferencia grande (<see cref="NetConnection.MaxLargeTransfer"/>)
    /// con sus cabeceras.
    /// </summary>
    private const int MaxPartBytes = 120 * 1024 * 1024;

    /// <summary>
    /// Tamaño al que se corta cada parte al empaquetar: la primera (<c>Knight</c>) llega antes y se ve antes, y el host
    /// reparte una mientras le llega la siguiente. Una hoja más grande va sola en su parte.
    /// </summary>
    private const int PartTargetBytes = 32 * 1024 * 1024;

    /// <summary>Ancho y alto máximos de cada imagen.</summary>
    private const int MaxImageSide = 4096;

    /// <summary>
    /// Píxeles máximos de las hojas de una parte (al prepararlas se decodifican a 4 bytes por píxel, de una en una). Las de
    /// «Knight» suman unos 70 millones.
    /// </summary>
    private const long MaxPartPixels = 160L * 1024 * 1024;

    /// <summary>
    /// Tamaño máximo de una skin entera, todas sus partes y el HUD. Hay packs de Patchwork de 180 a 270 MB: hasta la 0.62.0
    /// solo se enviaban 120 MB y el resto lo veía solo quien la llevaba (y antes, una skin así no se cargaba).
    /// </summary>
    private const int MaxSkinBytes = 512 * 1024 * 1024;

    /// <summary>
    /// Píxeles máximos de una skin entera. En BC7 es un byte por píxel de memoria de vídeo (unos 768 MB como mucho); sin
    /// BC7, cuatro.
    /// </summary>
    private const long MaxSkinPixels = 768L * 1024 * 1024;

    /// <summary>Partes de una skin como mucho (un anuncio con más se descarta).</summary>
    private const int MaxParts = 32;

    /// <summary>Bytes de cada huella en el anuncio (32 caracteres hexadecimales).</summary>
    private const int HashBytes = 16;

    /// <summary>
    /// Píxeles máximos entre todas las partes recibidas de los demás que hay a la vez en este PC con BC7 (un byte por
    /// píxel de vídeo): caben tres compañeros con packs de unos 270 MB. Una parte que ya no cabe se ve normal; como llegan
    /// en orden, lo primero que falta es lo último de la skin, nunca el cuerpo.
    /// </summary>
    private const long MaxSessionPixelsBc7 = 1536L * 1024 * 1024;

    /// <summary>El mismo tope sin BC7, donde cada píxel ocupa cuatro bytes de vídeo.</summary>
    private const long MaxSessionPixelsRgba = 400L * 1024 * 1024;

    /// <summary>Hojas máximas por skin.</summary>
    private const int MaxSheets = 256;

    /// <summary>Índice máximo de hoja (el material de la colección).</summary>
    private const int MaxAtlas = 15;

    private const int MaxNameLength = 64;

    /// <summary>Cada cuánto se vuelve a leer la lista de carpetas como mucho.</summary>
    private const float ListRefreshSeconds = 5f;

    /// <summary>Cada cuánto se recorren los sprites de Hornet y las marionetas para registrarlos.</summary>
    private const float RegistrySeconds = 1f;

    /// <summary>Transferencias recibidas que se comprueban a la vez como mucho (cada una calcula una huella).</summary>
    private const int MaxUnpacking = 4;

    private static readonly byte[] PackageMagic = Encoding.ASCII.GetBytes("SSSK");
    private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    /// <summary>Valor propio que obliga al tk2d a dibujar con copias del material (no cambia nada del dibujo).</summary>
    private static readonly int ForceCopyId = Shader.PropertyToID("_SilksongCoopSkin");

    // ---- Una skin cargada en memoria ----
    private readonly struct SheetKey : IEquatable<SheetKey> {
        public readonly string Collection;
        public readonly int Atlas;

        public SheetKey(string collection, int atlas) {
            Collection = collection;
            Atlas = atlas;
        }

        public bool Equals(SheetKey other) =>
            Atlas == other.Atlas && string.Equals(Collection, other.Collection, StringComparison.OrdinalIgnoreCase);

        public override bool Equals(object obj) => obj is SheetKey other && Equals(other);

        public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(Collection) * 31 + Atlas;
    }

    private sealed class Sheet {
        public string Collection;
        public int Atlas;

        /// <summary>
        /// Donde está el PNG de la hoja; se suelta al crear la textura. En las recibidas es el paquete entero (sin copiar
        /// cada hoja aparte, que eran otros 64 MB de basura por parte) y el PNG va de <see cref="PngOffset"/> a
        /// <see cref="PngOffset"/> + <see cref="PngLength"/>.
        /// </summary>
        public byte[] Png;

        public int PngOffset;
        public int PngLength;

        public Texture2D Texture;
        public bool Failed;

        /// <summary>Leída de las carpetas de este PC (las del HUD, aunque su skin sea la misma que una recibida).</summary>
        public bool FromDisk;

        /// <summary>Estado del trabajo de fondo (<see cref="PrepPending"/>, <see cref="PrepRaw"/>, <see cref="PrepLegacy"/>); lo escribe el hilo de fondo al final.</summary>
        public volatile int Prep;

        /// <summary>Píxeles ya decodificados (RGBA8 o BC7) listos para subir a la GPU; se sueltan al crear la textura.</summary>
        public byte[] Raw;

        public int RawWidth;
        public int RawHeight;
        public TextureFormat RawFormat;

        /// <summary>Lo que costó prepararla en el hilo de fondo, en ms (se anota en <c>Measure</c> desde el hilo principal).</summary>
        public double PrepMs;
    }

    /// <summary>Aún no preparada por el hilo de fondo.</summary>
    private const int PrepPending = 0;

    /// <summary>Lista: <see cref="Sheet.Raw"/> tiene los datos para la textura.</summary>
    private const int PrepRaw = 1;

    /// <summary>El PNG no se pudo decodificar aquí: se crea la textura con <c>ImageConversion</c> (camino viejo).</summary>
    private const int PrepLegacy = 2;

    private sealed class Skin {
        public string Name;
        public string Hash;
        public Dictionary<SheetKey, Sheet> Sheets;

        /// <summary>
        /// Solo en la skin propia: sus partes en orden, cada una una skin con su huella, sus hojas y su paquete (están también
        /// en <c>_skins</c>). La propia no tiene hojas sueltas en <see cref="Sheets"/>.
        /// </summary>
        public List<Skin> Parts = new();

        /// <summary>
        /// Hojas solo de este PC, de la skin propia: las del HUD (<c>HUD*</c>, los demás no ven el HUD de nadie). Nunca entran
        /// en un paquete ni en una huella.
        /// </summary>
        public Dictionary<SheetKey, Sheet> LocalSheets = new();

        /// <summary>Huella de <see cref="LocalSheets"/> (vacía sin ellas), para saber si cambiaron al volver a leer la carpeta.</summary>
        public string LocalHash = string.Empty;

        /// <summary>Si ya se pusieron en cola las texturas de <see cref="LocalSheets"/>.</summary>
        public bool LocalQueued;

        /// <summary>
        /// Paquete de una parte para enviarlo: en el dueño, siempre; en el host, hasta repartirlo a quien la esperaba (después
        /// se lee de su caché, para no tener en memoria las skins enteras de todos).
        /// </summary>
        public byte[] Package;

        /// <summary>Avisos al leerla en otro hilo (se registran en el principal).</summary>
        public readonly List<string> Warnings = new();

        /// <summary>Si ya se pusieron en cola sus texturas.</summary>
        public bool Queued;

        /// <summary>Si se olvidó (sus texturas ya no existen).</summary>
        public bool Dead;

        /// <summary>Píxeles de todas sus hojas (para los topes de la skin y de la sesión).</summary>
        public long Pixels;

        /// <summary>Bytes del paquete de una parte recibida (para el tope de cada jugador).</summary>
        public long Bytes;

        /// <summary>
        /// Si llegó de otro PC (por la red o de la caché). Sus hojas solo pasan por el decodificador propio, que valida
        /// todo; nunca por el de Unity en el hilo del juego.
        /// </summary>
        public bool Remote;
    }

    /// <summary>Un sprite registrado: de quién es y su renderer.</summary>
    private sealed class Entry {
        public ushort Owner;
        public MeshRenderer Renderer;

        /// <summary>Si ya se le forzaron copias propias del material.</summary>
        public bool Forced;

        public bool Seen;
    }

    /// <summary>Instancia en marcha (el postfijo es estático).</summary>
    private static Skins _active;

    /// <summary>Sprites de Hornet y de las marionetas (sprite → dueño). Solo el hilo principal.</summary>
    private static readonly Dictionary<tk2dSprite, Entry> Registry = new();

    /// <summary>Texturas originales del juego por hoja (para copiar sus filtros y para volver a ellas).</summary>
    private static readonly Dictionary<SheetKey, Texture> Originals = new();

    /// <summary>Hojas que ya avisaron de tener otro tamaño que la original.</summary>
    private static readonly HashSet<SheetKey> SizeWarned = new();

    private readonly MessageHandler _onInfo;
    private readonly MessageHandler _onRequest;
    private readonly Action<SessionPlayer, byte, byte[]> _onLarge;
    private readonly Action<SessionPlayer> _onJoined;
    private readonly Action<SessionPlayer> _onLeft;
    private GameSession _session;

    /// <summary>Partes de skin conocidas por huella (las de la propia, las recibidas y, en el host, las de todos).</summary>
    private readonly Dictionary<string, Skin> _skins = new();

    /// <summary>Skin que lleva cada jugador (nombre y huellas de sus partes en orden; sin partes = normal).</summary>
    private readonly Dictionary<ushort, (string Name, string[] Parts)> _worn = new();

    private static readonly string[] NoParts = new string[0];

    /// <summary>Huellas de partes ya pedidas (para no pedirlas otra vez).</summary>
    private readonly HashSet<string> _requested = new();

    /// <summary>Host: quién espera cada parte que aún no tiene.</summary>
    private readonly Dictionary<string, List<ushort>> _waiting = new();

    /// <summary>
    /// Segundos que se guarda la skin de quien se fue por si vuelve (tras un corte de red el invitado reconecta en unos
    /// segundos: así no se vuelve a leer ni a crear sus texturas).
    /// </summary>
    private const float ForgetDelay = 120f;

    private readonly Dictionary<string, float> _forgetAt = new();
    private readonly List<string> _forgetDue = new();

    /// <summary>Skins que se guardan en la caché por compañero: la que lleva y la anterior.</summary>
    private const int CachedPerPlayer = 2;

    /// <summary>
    /// Las últimas skins de cada compañero en esta partida (las huellas de sus partes), la más reciente primero. Si vuelve a
    /// una de estas no se envía otra vez (sale de la caché); si se pone una tercera, las partes de la más vieja se borran de
    /// la caché (las que no use nadie más).
    /// </summary>
    private readonly Dictionary<ushort, List<string[]>> _recent = new();

    // ---- Skin propia ----
    private string _localFor;
    private Skin _local;
    private Task<Skin> _loading;
    private string _loadingFor;
    private string _announced;

    // ---- Dibujo ----
    private readonly List<tk2dSprite> _scratch = new();
    private readonly List<tk2dSprite> _dead = new();
    private readonly Queue<(Skin Skin, Sheet Sheet)> _pending = new();

    /// <summary>Hojas por preparar en el hilo de fondo (en el mismo orden que <see cref="_pending"/>).</summary>
    private readonly System.Collections.Concurrent.ConcurrentQueue<(Skin Skin, Sheet Sheet)> _work = new();

    private int _workerRunning;

    /// <summary>Si la GPU admite BC7 (se consulta una vez, en el hilo principal).</summary>
    private bool? _bc7;
    private float _nextRegistry;
    private bool _reapply;
    private float _nextOriginalScan;
    private Dictionary<SheetKey, Texture> _scanned;

    private static List<string> _available = new();
    private static Dictionary<string, (string Folder, bool Patchwork)> _folders = new(StringComparer.OrdinalIgnoreCase);
    private static float _listReadAt = -999f;

    static Skins() {
        MessageRoutes.Register(SkinInfo, Route.Server, ReliableChannel.Social);
        MessageRoutes.Register(SkinRequest, Route.Server, ReliableChannel.Social);
    }

    public Skins() {
        _onInfo = OnInfo;
        _onRequest = OnRequest;
        _onLarge = OnLarge;
        _onJoined = OnPlayerJoined;
        _onLeft = OnPlayerLeft;
    }

    /// <summary>Las skins del PC actual (null sin partida).</summary>
    public static Skins Current => _active;

    // =====================================================================================================
    // Parche
    // =====================================================================================================

    /// <summary>
    /// Pone el postfijo en <c>tk2dSprite.UpdateMaterial</c> (privado o público según la versión del juego). Corre para todos
    /// los sprites del juego: sale enseguida si el sprite no está registrado.
    /// </summary>
    public static void Install(Harmony harmony) {
        var method = AccessTools.Method(typeof(tk2dSprite), "UpdateMaterial");
        if (method == null) {
            Log.Error("No se encontró tk2dSprite.UpdateMaterial: las skins no se verán");
            return;
        }

        harmony.Patch(method, postfix: new HarmonyMethod(typeof(Skins), nameof(UpdateMaterialPostfix)));
        Camera.onPreCull -= PreCull;
        Camera.onPreCull += PreCull;
    }

    private static int _preCullFrame = -1;
    private static readonly List<tk2dSprite> PreCullScratch = new();

    /// <summary>
    /// Justo antes de dibujar cada frame: los sprites encendidos de Hornet y de las marionetas con skin que aún no están
    /// registrados (los que se crean al cambiar de sala o al hacer una acción, como los del tajo) se registran y reciben su
    /// copia del material y su hoja en ese mismo frame. Con solo el registro de cada segundo, se veían con la hoja normal
    /// hasta un segundo: el parpadeo a la skin normal. Sin nadie con skin no hace nada.
    /// </summary>
    private static void PreCull(Camera camera) {
        var skins = _active;
        if (skins == null || skins._session == null || Time.frameCount == _preCullFrame) {
            return;
        }

        _preCullFrame = Time.frameCount;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try {
            var hero = HeroController.instance;
            if (hero != null) {
                skins.EnsureSkinned(hero.gameObject, skins._session.LocalId);
            }

            var players = CoopRunner.Instance?.Players;
            if (players != null) {
                foreach (var player in skins._session.Players) {
                    if (!player.IsLocal) {
                        skins.EnsureSkinned(players.AvatarRoot(player.Id), player.Id);
                    }
                }
            }
        } catch (Exception e) {
            // Un fallo aquí se repetiría cada frame: se avisa una vez y las skins se apagan
            Log.Error("Poner la skin en los sprites nuevos (las skins se apagan hasta la próxima partida)", e);
            _active = null;
        }

        Measure.Pass(watch.Elapsed.TotalMilliseconds);
    }

    /// <summary>Medidas para la orden de pruebas: lo que cuesta crear cada textura y la revisión de cada frame.</summary>
    private static class Measure {
        public static readonly HashSet<SheetKey> FormatLogged = new();
        private static int _loads;
        private static double _loadTotal;
        private static double _loadMax;
        private static int _backgrounds;
        private static double _backgroundTotal;
        private static double _backgroundMax;
        private static int _passes;
        private static double _passTotal;
        private static double _passMax;

        public static void Load(double ms) {
            _loads++;
            _loadTotal += ms;
            _loadMax = Math.Max(_loadMax, ms);
        }

        /// <summary>Lo que costó preparar una hoja en el hilo de fondo (decodificar y comprimir).</summary>
        public static void Background(double ms) {
            _backgrounds++;
            _backgroundTotal += ms;
            _backgroundMax = Math.Max(_backgroundMax, ms);
        }

        public static void Pass(double ms) {
            _passes++;
            _passTotal += ms;
            _passMax = Math.Max(_passMax, ms);
        }

        public static string Describe() =>
            $"texturas={_loads} media={(_loads > 0 ? _loadTotal / _loads : 0):0.0} ms máx={_loadMax:0.0} ms; " +
            $"fondo={_backgrounds} media={(_backgrounds > 0 ? _backgroundTotal / _backgrounds : 0):0} ms máx={_backgroundMax:0} ms; " +
            $"revisión por frame={_passes} media={(_passes > 0 ? _passTotal / _passes * 1000 : 0):0} µs máx={_passMax * 1000:0} µs";

        public static void Reset() {
            _loads = _passes = _backgrounds = 0;
            _backgroundTotal = _backgroundMax = 0;
            _loadTotal = _loadMax = _passTotal = _passMax = 0;
        }
    }

    /// <summary>Las medidas de las skins (y las vuelve a cero con «reset»).</summary>
    public static string Measures(bool reset) {
        var text = Measure.Describe();
        if (reset) {
            Measure.Reset();
        }

        return text;
    }

    private void EnsureSkinned(GameObject root, ushort owner) {
        if (root == null || !HasSkin(owner)) {
            return;
        }

        root.GetComponentsInChildren(false, PreCullScratch);
        foreach (var sprite in PreCullScratch) {
            if (sprite == null) {
                continue;
            }

            // Los registrados apagados (efectos que se encienden al hacer algo) se fuerzan aquí al encenderse
            if (Registry.TryGetValue(sprite, out var entry)) {
                if (entry.Forced) {
                    continue;
                }

                entry.Owner = owner;
            } else {
                entry = new Entry { Owner = owner, Seen = true };
                Registry[sprite] = entry;
            }

            entry.Forced = true;
            try {
                // Encendido: ya pasó por su Awake. SetFloat llama a UpdateMaterial y el postfijo pone la hoja
                sprite.SetFloat(ForceCopyId, 1f);
            } catch (Exception e) {
                Log.Warn($"Skins: no se pudo dar una copia propia del material a {sprite.name}: {e.Message}");
            }
        }
    }

    private static void UpdateMaterialPostfix(tk2dSprite __instance) {
        var skins = _active;
        if (skins == null || Registry.Count == 0 || __instance == null) {
            return;
        }

        if (Registry.TryGetValue(__instance, out var entry) && entry.Forced) {
            try {
                skins.ApplySheet(__instance, entry);
            } catch (Exception e) {
                // Un fallo aquí correría por cada sprite del juego: se avisa una vez y las skins se apagan
                Log.Error("La hoja de la skin en un sprite (las skins se apagan hasta la próxima partida)", e);
                _active = null;
            }
        }
    }

    // =====================================================================================================
    // Enlace con la partida
    // =====================================================================================================

    public void Attach(GameSession session) {
        _session = session;
        _active = this;
        _worn.Clear();
        _recent.Clear();
        _requested.Clear();
        _waiting.Clear();
        _announced = null;
        _nextRegistry = 0f;
        session.On(SkinInfo, _onInfo);
        session.On(SkinRequest, _onRequest);
        session.LargeMessage += _onLarge;
        session.PlayerJoined += _onJoined;
        session.PlayerLeft += _onLeft;
    }

    public void Detach() {
        if (_session != null) {
            _session.On(SkinInfo, null);
            _session.On(SkinRequest, null);
            _session.LargeMessage -= _onLarge;
            _session.PlayerJoined -= _onJoined;
            _session.PlayerLeft -= _onLeft;
            _session = null;
        }

        // Sin partida nadie lleva skin: lo que la tenía vuelve a lo normal antes de soltar las texturas
        Reapply();
        RestoreHud();
        Registry.Clear();
        _worn.Clear();
        _recent.Clear();
        _requested.Clear();
        _waiting.Clear();
        _unpacking.Clear();
        _unpackQueue.Clear();
        _cacheSends.Clear();
        _forgetAt.Clear();
        _pending.Clear();
        while (_work.TryDequeue(out _)) {
        }

        _announced = null;
        // Las de los demás se olvidan; la propia sigue
        foreach (var hash in _skins.Keys.ToList()) {
            if (!IsOwnPart(hash)) {
                Forget(hash);
            }
        }

        if (_active == this) {
            _active = null;
        }
    }

    // =====================================================================================================
    // Lista de skins y la propia
    // =====================================================================================================

    /// <summary>Carpeta de skins del mod (junto a su DLL).</summary>
    public static string SkinsFolder =>
        Path.Combine(Path.GetDirectoryName(typeof(Skins).Assembly.Location) ?? ".", "Skins");

    /// <summary>Nombres de las skins instaladas (se relee la carpeta como mucho cada pocos segundos).</summary>
    public static IReadOnlyList<string> Available {
        get {
            if (Time.unscaledTime - _listReadAt >= ListRefreshSeconds) {
                RefreshList();
            }

            return _available;
        }
    }

    public static void RefreshList() {
        _listReadAt = Time.unscaledTime;
        var folders = new Dictionary<string, (string Folder, bool Patchwork)>(StringComparer.OrdinalIgnoreCase);
        try {
            // La carpeta del mod primero: si un nombre se repite gana ella
            AddSkinsIn(folders, SkinsFolder);
            foreach (var name in new[] { "Patchwork", "Ashiepaws-Patchwork" }) {
                var folder = Path.Combine(Paths.PluginPath, name);
                if (!folders.ContainsKey("Patchwork") && Directory.Exists(folder) && FindSheets(folder, true).Any()) {
                    folders["Patchwork"] = (folder, true);
                }
            }
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            // Carpeta sin permisos o que desapareció: se ignora
        }

        _folders = folders;
        _available = folders.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void AddSkinsIn(Dictionary<string, (string Folder, bool Patchwork)> folders, string root) {
        if (!Directory.Exists(root)) {
            return;
        }

        foreach (var dir in Directory.GetDirectories(root)) {
            var name = Path.GetFileName(dir);
            // Una skin tiene al menos una hoja válida
            if (!folders.ContainsKey(name) && IsValidName(name) && FindSheets(dir, false).Any()) {
                folders[name] = (dir, false);
            }
        }
    }

    /// <summary>Skin propia elegida (vacía = normal).</summary>
    public static string LocalSkinName => Settings.Current.SkinName ?? string.Empty;

    /// <summary>Elige la skin propia (vacía = normal) y la guarda; los demás la reciben solos.</summary>
    public static void SelectLocalSkin(string name) {
        Settings.Current.SkinName = name ?? string.Empty;
        Settings.Save();
        Log.Info($"Skin propia: {(string.IsNullOrEmpty(name) ? "normal" : name)}");
    }

    /// <summary>Pasa a la siguiente skin de la lista (la primera opción es «ninguna») y la guarda.</summary>
    public static void NextLocalSkin() {
        var names = Available;
        var index = -1;
        for (var i = 0; i < names.Count; i++) {
            if (string.Equals(names[i], LocalSkinName, StringComparison.OrdinalIgnoreCase)) {
                index = i;
                break;
            }
        }

        // Sin skin (o con una que ya no está) se pasa a la primera; tras la última, a «ninguna»
        SelectLocalSkin(index + 1 < names.Count ? names[index + 1] : string.Empty);
    }

    /// <summary>Texto del nombre de la skin propia para el botón.</summary>
    public static string LocalSkinLabel => LocalSkinName.Length == 0 ? Lang.T("Ninguna", "None") : LocalSkinName;

    /// <summary>Ver o no las skins de los demás en este PC (se guarda).</summary>
    public static void SetShowOthers(bool show) {
        Settings.Current.ShowOthersSkins = show;
        Settings.Save();
        Log.Info($"Skins de los demás: {(show ? "se ven" : "no se ven")}");
        if (_active != null) {
            _active._reapply = true;
            // Las que llevan los demás y se saltaron mientras estaba apagado
            if (show) {
                _active.RequestMissing();
            }
        }
    }

    public static bool ShowOthers => Settings.Current.ShowOthersSkins;

    private void RequestMissing() {
        if (_session == null || _session.IsHost) {
            return;
        }

        foreach (var pair in _worn) {
            if (pair.Key != _session.LocalId) {
                FetchParts(pair.Value.Parts);
            }
        }
    }

    /// <summary>
    /// Busca en la caché cada parte que falta y, si no está, la pide (al host, o el host a su dueño), en orden: la primera,
    /// el cuerpo, llega antes.
    /// </summary>
    private void FetchParts(string[] parts) {
        foreach (var hash in parts) {
            if (_skins.ContainsKey(hash) || _requested.Contains(hash)) {
                continue;
            }

            if (TryLoadCached(hash)) {
                _requested.Add(hash);
            } else {
                Request(hash);
            }
        }
    }

    /// <summary>Carga la skin propia cuando cambia la elegida (leer y comprobar los archivos va en otro hilo).</summary>
    private void UpdateLocal() {
        var name = LocalSkinName;
        if (_loading != null) {
            if (!_loading.IsCompleted) {
                return;
            }

            var loaded = _loading.IsFaulted ? null : _loading.Result;
            if (_loading.IsFaulted) {
                Log.Warn($"No se pudo leer la skin {_loadingFor}: {_loading.Exception?.GetBaseException().Message}");
            }

            // El botón de la skin lo dice: si no, quien la eligió solo ve que no cambia nada
            LoadFailed = loaded == null && _loadingFor == name;

            _loading = null;
            if (_loadingFor == name) {
                SetLocal(loaded);
                return;
            }
        }

        if (name == _localFor) {
            return;
        }

        _localFor = name;
        LoadFailed = false;
        if (name.Length == 0) {
            SetLocal(null);
            return;
        }

        RefreshList();
        if (!_folders.TryGetValue(name, out var found)) {
            Log.Warn($"La skin elegida ({name}) no está en las carpetas de skins: se usa la normal");
            LoadFailed = true;
            SetLocal(null);
            return;
        }

        _loadingFor = name;
        _loading = Task.Run(() => ReadFolder(name, found.Folder, found.Patchwork));
    }

    private void SetLocal(Skin skin) {
        var previous = _local;
        if (skin != null) {
            foreach (var warning in skin.Warnings) {
                Log.Warn(warning);
            }

            skin.Warnings.Clear();
            // Una parte que ya está (de la skin anterior, o recibida de un compañero que lleva la misma) se reutiliza: sus
            // texturas ya existen. Se queda con el paquete, por si hay que enviarla
            for (var i = 0; i < skin.Parts.Count; i++) {
                var part = skin.Parts[i];
                if (_skins.TryGetValue(part.Hash, out var known) && known != part && !known.Dead) {
                    known.Name = part.Name;
                    known.Package ??= part.Package;
                    known.Remote = false;
                    skin.Parts[i] = known;
                }
            }

            // El HUD de la misma carpeta, igual: no se vuelve a crear
            if (previous != null && previous.LocalHash.Length > 0 && previous.LocalHash == skin.LocalHash) {
                skin.LocalSheets = previous.LocalSheets;
                skin.LocalQueued = previous.LocalQueued;
                previous.LocalSheets = new Dictionary<SheetKey, Sheet>();
                previous.LocalHash = string.Empty;
            }
        }

        _local = skin;
        _reapply = true;
        _hudDirty = true;
        _nextRegistry = 0f;
        if (skin != null) {
            long bytes = 0;
            var sheets = 0;
            foreach (var part in skin.Parts) {
                _skins[part.Hash] = part;
                bytes += part.Package?.Length ?? 0;
                sheets += part.Sheets.Count;
            }

            Log.Info($"Skin propia lista: {skin.Name} ({skin.Parts.Count} partes, {sheets} hojas, {bytes / 1048576f:0.0} MB para " +
                     $"todos; {skin.LocalSheets.Count} del HUD solo aquí)");
        }

        if (previous != null && previous != skin) {
            // Lo de solo este PC (el HUD) se suelta; cada parte que ya no lleva nadie se olvida
            DropLocal(previous);
            foreach (var part in previous.Parts) {
                if (!InUse(part.Hash)) {
                    Forget(part.Hash);
                }
            }
        }
    }

    /// <summary>
    /// Lee una carpeta de skin, la comprueba y la empaqueta en partes (en otro hilo). Nunca se rechaza entera por grande: las
    /// hojas van en orden (<c>Knight</c>, que es casi toda Hornet, primero) y se cortan en partes de unos
    /// <see cref="PartTargetBytes"/>, todas para los demás, hasta <see cref="MaxSkinBytes"/> entre todo; el HUD queda solo
    /// para este PC. Lo que pasa del tope se ve normal, con un aviso en el registro.
    /// </summary>
    private static Skin ReadFolder(string name, string folder, bool patchwork) {
        var parts = new List<Skin>();
        var current = new Dictionary<SheetKey, Sheet>();
        var seen = new HashSet<SheetKey>();
        var local = new Dictionary<SheetKey, Sheet>();
        var warnings = new List<string>();
        long totalBytes = 0;
        long totalPixels = 0;
        long partBytes = 0;
        long partPixels = 0;
        var skipped = new List<string>();

        void ClosePart() {
            if (current.Count == 0) {
                return;
            }

            parts.Add(MakePart(name, current, partPixels));
            current = new Dictionary<SheetKey, Sheet>();
            partBytes = 0;
            partPixels = 0;
        }

        foreach (var (collection, atlas, path) in FindSheets(folder, patchwork)) {
            var label = $"{collection}/atlas{atlas}.png";
            var key = new SheetKey(collection, atlas);
            var isHud = IsHudCollection(collection);
            if (seen.Count >= MaxSheets) {
                warnings.Add($"La skin {name} trae más de {MaxSheets} hojas: se ignoran las demás");
                break;
            }

            if (!seen.Add(key)) {
                warnings.Add($"{label} está repetida (distinto uso de mayúsculas): se ignora");
                continue;
            }

            // Sin leerla si ya no cabe: no se carga en memoria lo que se va a descartar
            var length = new FileInfo(path).Length;
            if (totalBytes + length > MaxSkinBytes) {
                skipped.Add(label);
                continue;
            }

            var bytes = File.ReadAllBytes(path);
            if (!IsAcceptablePng(bytes, out var pixels)) {
                warnings.Add($"{label} no es un PNG válido o es demasiado grande (máximo {MaxImageSide}x{MaxImageSide}): se ignora");
                continue;
            }

            if (totalBytes + bytes.Length > MaxSkinBytes || totalPixels + pixels > MaxSkinPixels) {
                skipped.Add(label);
                continue;
            }

            totalBytes += bytes.Length;
            totalPixels += pixels;
            var sheet = new Sheet { Collection = collection, Atlas = atlas, Png = bytes, PngLength = bytes.Length, FromDisk = true };
            if (isHud) {
                local[key] = sheet;
                continue;
            }

            if (!IsPortablePng(bytes)) {
                // Aquí se ve (por el camino de Unity), pero en los demás PCs se queda la hoja del juego
                warnings.Add($"{label} no es un PNG de 8 bits sin entrelazado (RGB, RGBA o paleta): tus compañeros " +
                             "verán la hoja del juego. Guárdala en ese formato");
            }

            if (current.Count > 0 && (partBytes + bytes.Length > PartTargetBytes || partPixels + pixels > MaxPartPixels)) {
                ClosePart();
            }

            current[key] = sheet;
            partBytes += bytes.Length;
            partPixels += pixels;
        }

        ClosePart();
        if (parts.Count > MaxParts) {
            // Con hojas de más de 16 MB cada una va sola: no debería pasar dentro del tope, pero el anuncio no lleva más
            foreach (var extra in parts.Skip(MaxParts)) {
                skipped.AddRange(extra.Sheets.Values.Select(sh => $"{sh.Collection}/atlas{sh.Atlas}.png"));
            }

            parts.RemoveRange(MaxParts, parts.Count - MaxParts);
        }

        if (skipped.Count > 0) {
            warnings.Add($"La skin {name} pasa de {MaxSkinBytes / 1048576} MB o de {MaxSkinPixels / 1000000} millones de " +
                         $"píxeles: se ven sin skin {string.Join(", ", skipped)}");
        }

        if (parts.Count == 0 && local.Count == 0) {
            // Los avisos van en el error: sin skin no se registran en otro sitio
            throw new IOException("sin hojas válidas" + (warnings.Count > 0 ? $" ({string.Join("; ", warnings.Take(3))})" : string.Empty));
        }

        var skin = new Skin {
            Name = name,
            Hash = parts.Count > 0 ? HashOfParts(parts.Select(p => p.Hash)) : string.Empty,
            Sheets = new Dictionary<SheetKey, Sheet>(),
            Parts = parts,
            LocalSheets = local,
            LocalHash = local.Count > 0 ? HashOf(local) : string.Empty,
            Pixels = totalPixels
        };
        skin.Warnings.AddRange(warnings);
        return skin;
    }

    /// <summary>Una parte de la skin propia: sus hojas, su huella y su paquete.</summary>
    private static Skin MakePart(string name, Dictionary<SheetKey, Sheet> sheets, long pixels) => new() {
        Name = name,
        Hash = HashOf(sheets),
        Sheets = sheets,
        Package = Pack(name, sheets),
        Pixels = pixels
    };

    /// <summary>Huella de una skin entera a partir de las de sus partes (para saber si cambió y para el registro).</summary>
    private static string HashOfParts(IEnumerable<string> hashes) {
        using var sha = SHA256.Create();
        var bytes = Encoding.ASCII.GetBytes(string.Join(",", hashes));
        return BitConverter.ToString(sha.ComputeHash(bytes), 0, 16).Replace("-", string.Empty).ToLowerInvariant();
    }

    private static bool IsHudCollection(string collection) =>
        collection.StartsWith("HUD", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Hojas de una carpeta de skin: <c>Spritesheets/&lt;colección&gt;/atlas&lt;N&gt;.png</c>, o sin el nivel
    /// <c>Spritesheets</c> (salvo con <paramref name="needsSpritesheets"/>, que es lo de Patchwork), o un pack copiado
    /// entero con esas carpetas unos niveles más abajo. Primero las de <c>Knight</c>, después las demás por nombre y el HUD al
    /// final. Se saltan los nombres no válidos y los índices fuera de 0 a 15.
    /// </summary>
    private static IEnumerable<(string Collection, int Atlas, string Path)> FindSheets(string folder, bool needsSpritesheets) {
        var root = FindSheetsRoot(folder, needsSpritesheets);
        if (root == null) {
            yield break;
        }

        var dirs = Directory.GetDirectories(root)
            .Select(dir => (Dir: dir, Collection: Path.GetFileName(dir)))
            .Where(d => IsValidName(d.Collection))
            .OrderBy(d => string.Equals(d.Collection, "Knight", StringComparison.OrdinalIgnoreCase) ? 0 : IsHudCollection(d.Collection) ? 2 : 1)
            .ThenBy(d => d.Collection, StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (var (dir, collection) in dirs) {
            foreach (var (file, atlas) in AtlasFiles(dir).OrderBy(a => a.Atlas)) {
                yield return (collection, atlas, file);
            }
        }
    }

    /// <summary>Los <c>atlas&lt;N&gt;.png</c> de una carpeta de colección, con N de 0 a 15.</summary>
    private static IEnumerable<(string File, int Atlas)> AtlasFiles(string dir) {
        foreach (var file in Directory.GetFiles(dir, "atlas*.png")) {
            var fileName = Path.GetFileNameWithoutExtension(file);
            if (fileName.Length > 5 && int.TryParse(fileName.Substring(5), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var atlas) && atlas <= MaxAtlas) {
                yield return (file, atlas);
            }
        }
    }

    /// <summary>Niveles de carpetas que se bajan buscando las hojas de un pack copiado entero.</summary>
    private const int MaxSheetsDepth = 3;

    /// <summary>
    /// Carpeta con las colecciones de una skin. Un pack de Thunderstore copiado tal cual trae las hojas en
    /// <c>plugins/Patchwork/Spritesheets</c> (o en la carpeta del pack): antes no se encontraban y la skin no salía en la lista.
    /// Se baja como mucho <see cref="MaxSheetsDepth"/> niveles y se mira poco en cada uno, porque se hace al leer la lista.
    /// </summary>
    private static string FindSheetsRoot(string folder, bool needsSpritesheets) {
        var direct = Path.Combine(folder, "Spritesheets");
        if (Directory.Exists(direct)) {
            return direct;
        }

        if (needsSpritesheets) {
            return null;
        }

        if (HasAtlasFolders(folder)) {
            return folder;
        }

        var level = new List<string> { folder };
        for (var depth = 0; depth < MaxSheetsDepth && level.Count > 0; depth++) {
            var next = new List<string>();
            foreach (var dir in level) {
                foreach (var child in Directory.GetDirectories(dir)) {
                    if (string.Equals(Path.GetFileName(child), "Spritesheets", StringComparison.OrdinalIgnoreCase) ||
                        HasAtlasFolders(child)) {
                        return child;
                    }

                    if (next.Count < 32) {
                        next.Add(child);
                    }
                }
            }

            level = next;
        }

        return null;
    }

    /// <summary>Si alguna subcarpeta tiene un <c>atlas&lt;N&gt;.png</c>.</summary>
    private static bool HasAtlasFolders(string folder) =>
        Directory.GetDirectories(folder).Any(dir => IsValidName(Path.GetFileName(dir)) && AtlasFiles(dir).Any());

    // =====================================================================================================
    // Paquete, huella y comprobaciones
    // =====================================================================================================

    /// <summary>Hojas en un orden fijo (el mismo en todos los PCs).</summary>
    private static List<Sheet> Ordered(Dictionary<SheetKey, Sheet> sheets) =>
        sheets.Values.OrderBy(s => s.Collection, StringComparer.Ordinal).ThenBy(s => s.Atlas).ToList();

    /// <summary>
    /// Huella de las hojas (nombre, índice y contenido). Se calcula por trozos, sin juntar las hojas en un búfer: juntarlas
    /// en un MemoryStream que crecía doblando eran unos 256 MB de basura por parte de 64 MB.
    /// </summary>
    private static string HashOf(Dictionary<SheetKey, Sheet> sheets) {
        using var sha = SHA256.Create();
        using var header = new MemoryStream(128);
        using var writer = new BinaryWriter(header, Encoding.UTF8, true);
        foreach (var sheet in Ordered(sheets)) {
            header.SetLength(0);
            writer.Write(sheet.Collection);
            writer.Write(sheet.Atlas);
            writer.Write(sheet.PngLength);
            writer.Flush();
            sha.TransformBlock(header.GetBuffer(), 0, (int) header.Length, null, 0);
            sha.TransformBlock(sheet.Png, sheet.PngOffset, sheet.PngLength, null, 0);
        }

        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return BitConverter.ToString(sha.Hash, 0, 16).Replace("-", string.Empty).ToLowerInvariant();
    }

    private static void WriteShortString(BinaryWriter writer, string text) {
        var bytes = Encoding.UTF8.GetBytes(text);
        writer.Write((byte) bytes.Length);
        writer.Write(bytes);
    }

    private static string ReadShortString(BinaryReader reader) {
        var length = reader.ReadByte();
        var bytes = reader.ReadBytes(length);
        if (bytes.Length != length) {
            throw new IOException("paquete cortado");
        }

        return Encoding.UTF8.GetString(bytes);
    }

    /// <summary>Paquete con el nombre y las hojas: [SSSK][nombre][nº de hojas][por hoja: colección, índice, longitud, PNG].</summary>
    /// <remarks>Se reserva el tamaño justo de una vez, sin un MemoryStream que crezca doblando y una copia al final.</remarks>
    private static byte[] Pack(string name, Dictionary<SheetKey, Sheet> sheets) {
        var shortName = name.Length > MaxNameLength ? name.Substring(0, MaxNameLength) : name;
        var ordered = Ordered(sheets);
        long size = PackageMagic.Length + 1 + Encoding.UTF8.GetByteCount(shortName) + 2;
        foreach (var sheet in ordered) {
            size += 1 + Encoding.UTF8.GetByteCount(sheet.Collection) + 1 + 4 + sheet.PngLength;
        }

        var package = new byte[size];
        // De tamaño fijo: si la cuenta de arriba no cuadrara, escribir de más lanza en vez de cortar el paquete
        using var stream = new MemoryStream(package, true);
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, true)) {
            writer.Write(PackageMagic);
            WriteShortString(writer, shortName);
            writer.Write((ushort) sheets.Count);
            foreach (var sheet in ordered) {
                WriteShortString(writer, sheet.Collection);
                writer.Write((byte) sheet.Atlas);
                writer.Write(sheet.PngLength);
                writer.Write(sheet.Png, sheet.PngOffset, sheet.PngLength);
            }
        }

        if (stream.Position != package.Length) {
            throw new IOException("el paquete no tiene el tamaño calculado");
        }

        return package;
    }

    /// <summary>
    /// Si la cabecera del PNG es de las que admite el decodificador propio (8 bits por canal, RGB, RGBA o paleta, sin
    /// entrelazado): solo esas se ven en los demás PCs.
    /// </summary>
    private static bool IsPortablePng(byte[] png) {
        if (png == null || png.Length < 29) {
            return false;
        }

        // Firma (8) + longitud (4) + «IHDR» (4) + ancho (4) + alto (4): profundidad en 24, tipo de color en 25, entrelazado en 28
        var depth = png[24];
        var color = png[25];
        return depth == 8 && (color == 2 || color == 3 || color == 6) && png[28] == 0;
    }

    /// <summary>Lee un paquete recibido; null si no es válido.</summary>
    private static Skin Unpack(byte[] package) {
        if (package.Length > MaxPartBytes + 64 * 1024) {
            return null;
        }

        try {
            using var reader = new BinaryReader(new MemoryStream(package), Encoding.UTF8);
            var magic = reader.ReadBytes(PackageMagic.Length);
            if (!magic.SequenceEqual(PackageMagic)) {
                return null;
            }

            var name = GameSession.CleanName(ReadShortString(reader), MaxNameLength);
            var count = reader.ReadUInt16();
            if (count == 0 || count > MaxSheets) {
                return null;
            }

            var sheets = new Dictionary<SheetKey, Sheet>();
            long totalBytes = 0;
            long totalPixels = 0;
            for (var i = 0; i < count; i++) {
                var collection = ReadShortString(reader);
                var atlas = reader.ReadByte();
                var length = reader.ReadInt32();
                if (!IsValidName(collection) || collection.StartsWith("HUD", StringComparison.OrdinalIgnoreCase) ||
                    atlas > MaxAtlas || length <= 0 || length > MaxPartBytes - totalBytes ||
                    length > reader.BaseStream.Length - reader.BaseStream.Position) {
                    // Se mira lo que queda antes de leer: un paquete pequeño que declara un trozo enorme no reserva nada
                    return null;
                }

                // La hoja se queda dentro del paquete, sin copiarla
                var offset = (int) reader.BaseStream.Position;
                if (!IsAcceptablePng(package, offset, length, out var pixels)) {
                    return null;
                }

                reader.BaseStream.Position = offset + length;

                totalBytes += length;
                totalPixels += pixels;
                var key = new SheetKey(collection, atlas);
                if (totalPixels > MaxPartPixels || sheets.ContainsKey(key)) {
                    return null;
                }

                sheets[key] = new Sheet { Collection = collection, Atlas = atlas, Png = package, PngOffset = offset, PngLength = length };
            }

            return new Skin {
                Name = name.Length > MaxNameLength ? name.Substring(0, MaxNameLength) : name,
                Hash = HashOf(sheets),
                Sheets = sheets,
                Pixels = totalPixels,
                Bytes = package.Length
            };
        } catch (Exception e) when (e is IOException or ArgumentException or DecoderFallbackException) {
            return null;
        }
    }

    /// <summary>
    /// Nombre de colección o de skin válido: de 1 a 64 caracteres, sin caracteres de control, sin <c>..</c>, <c>/</c> ni
    /// <c>\</c>. Nunca se usa para escribir en disco; esto es solo para no aceptar basura de otro PC.
    /// </summary>
    private static bool IsValidName(string name) {
        if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength || name.Contains("..") || name.IndexOf('/') >= 0 ||
            name.IndexOf('\\') >= 0) {
            return false;
        }

        foreach (var c in name) {
            if (c < 0x20 || c == 0x7F) {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// PNG con cabecera válida y de tamaño razonable. Se mira antes de que el juego la decodifique, para que una imagen
    /// que diga medir 50000x50000 no pueda agotar la memoria.
    /// </summary>
    private static bool IsAcceptablePng(byte[] data, out long pixels) => IsAcceptablePng(data, 0, data.Length, out pixels);

    /// <summary>Lo mismo con el PNG en <paramref name="offset"/> de <paramref name="data"/>.</summary>
    private static bool IsAcceptablePng(byte[] data, int offset, int length, out long pixels) {
        pixels = 0;
        var d = offset;
        if (length < 24 || offset < 0 || offset > data.Length - length || data[d + 12] != 'I' || data[d + 13] != 'H' ||
            data[d + 14] != 'D' || data[d + 15] != 'R') {
            return false;
        }

        for (var i = 0; i < PngSignature.Length; i++) {
            if (data[d + i] != PngSignature[i]) {
                return false;
            }
        }

        var width = (data[d + 16] << 24) | (data[d + 17] << 16) | (data[d + 18] << 8) | data[d + 19];
        var height = (data[d + 20] << 24) | (data[d + 21] << 16) | (data[d + 22] << 8) | data[d + 23];
        if (width is > 0 and <= MaxImageSide && height is > 0 and <= MaxImageSide) {
            pixels = (long) width * height;
            return true;
        }

        return false;
    }

    private static bool IsValidHash(string hash) {
        if (hash == null || hash.Length != 32) {
            return false;
        }

        foreach (var c in hash) {
            if (c is not (>= '0' and <= '9' or >= 'a' and <= 'f')) {
                return false;
            }
        }

        return true;
    }

    // =====================================================================================================
    // Red
    // =====================================================================================================

    /// <summary>Cada frame: la skin propia, su anuncio, las transferencias, las texturas y el registro de sprites.</summary>
    public void Update() {
        UpdateLocal();
        FinishUnpacking();
        ForgetDue();
        UpdateDrawing();
        if (_session == null || !_session.CanSend) {
            return;
        }

        // Una skin solo de HUD no se anuncia: para los demás es la Hornet normal
        var parts = _local != null && _local.Parts.Count > 0 ? _local.Parts : null;
        var announce = parts != null ? _local.Hash : string.Empty;
        if (_loading == null && _announced != announce) {
            _announced = announce;
            var writer = _session.Begin(SkinInfo);
            writer.WriteString(parts != null ? _local.Name : string.Empty);
            WriteParts(writer, parts != null ? parts.Select(p => p.Hash).ToArray() : NoParts);
            _session.End();
        }
    }

    /// <summary>Lista de huellas de las partes: cuántas (un byte) y 16 bytes por huella.</summary>
    private static void WriteParts(PacketWriter writer, string[] parts) {
        writer.WriteByte((byte) parts.Length);
        foreach (var hash in parts) {
            for (var i = 0; i < HashBytes; i++) {
                writer.WriteByte(Convert.ToByte(hash.Substring(i * 2, 2), 16));
            }
        }
    }

    /// <summary>Lee la lista de huellas de las partes; null si no es válida (más de <see cref="MaxParts"/> o repetidas).</summary>
    private static string[] ReadParts(PacketReader reader) {
        var count = reader.ReadByte();
        if (count > MaxParts) {
            return null;
        }

        var parts = new string[count];
        var text = new StringBuilder(HashBytes * 2);
        for (var p = 0; p < count; p++) {
            text.Clear();
            for (var i = 0; i < HashBytes; i++) {
                text.Append(reader.ReadByte().ToString("x2"));
            }

            parts[p] = text.ToString();
            for (var q = 0; q < p; q++) {
                if (parts[q] == parts[p]) {
                    return null;
                }
            }
        }

        return parts;
    }

    private void OnInfo(SessionPlayer from, PacketReader reader) {
        if (_session == null) {
            return;
        }

        if (_session.IsHost) {
            // De un jugador: se apunta y se reparte a los demás
            var name = GameSession.CleanName(reader.ReadString(MaxNameLength * 4), MaxNameLength);
            var parts = ReadParts(reader);
            if (parts == null) {
                return;
            }

            SetWorn(from, name, parts);
            foreach (var player in _session.Players) {
                if (player.Id != from.Id && player.Connection != null) {
                    SendInfoTo(player, from.Id, name, parts);
                }
            }

            // Lo que el host aún no tiene lo busca en la caché o se lo pide a su dueño (para verla y dársela a los demás)
            FetchParts(parts);
            return;
        }

        // Del host: la skin de un jugador
        var id = reader.ReadUShort();
        var playerName = GameSession.CleanName(reader.ReadString(MaxNameLength * 4), MaxNameLength);
        var playerParts = ReadParts(reader);
        if (from.Id != GameSession.HostPlayerId || playerParts == null) {
            return;
        }

        foreach (var player in _session.Players) {
            if (player.Id == id && !player.IsLocal) {
                SetWorn(player, playerName, playerParts);
            }
        }
    }

    private static bool SameParts(string[] a, string[] b) => a != null && b != null && a.SequenceEqual(b);

    private void SetWorn(SessionPlayer player, string name, string[] parts) {
        _worn.TryGetValue(player.Id, out var previous);
        _worn[player.Id] = (name, parts);
        if (player.IsLocal || SameParts(previous.Parts, parts)) {
            return;
        }

        _reapply = true;
        _nextRegistry = 0f;
        Log.Info($"Skin de {player.Name}: {(parts.Length > 0 ? $"{name} ({parts.Length} partes)" : "normal")}");
        if (previous.Parts != null) {
            foreach (var old in previous.Parts) {
                if (Array.IndexOf(parts, old) < 0 && !InUse(old)) {
                    Forget(old);
                }
            }
        }

        if (parts.Length > 0) {
            Remember(player, parts);
        }

        if (parts.Length > 0 && !_session.IsHost && ShowOthers) {
            // De la caché lo que ya llegó en otra partida; lo demás se pide al host (llega en segundo plano, en orden)
            if (parts.Any(hash => !_skins.ContainsKey(hash) && !_requested.Contains(hash) && !File.Exists(CachePath(hash)))) {
                Log.Info($"Recibiendo la skin {name} de {player.Name}");
            }

            FetchParts(parts);
        }
    }

    /// <summary>
    /// Apunta la skin nueva de un compañero y, si ya tenía <see cref="CachedPerPlayer"/>, borra de la caché las partes de la
    /// más vieja (salvo las que lleve otro o estén entre las últimas de otro): así cada compañero ocupa como mucho dos skins
    /// en disco.
    /// </summary>
    private void Remember(SessionPlayer player, string[] parts) {
        if (!_recent.TryGetValue(player.Id, out var list)) {
            list = new List<string[]>();
            _recent[player.Id] = list;
        }

        list.RemoveAll(other => SameParts(other, parts));
        list.Insert(0, parts);
        while (list.Count > CachedPerPlayer) {
            var dropped = list[list.Count - 1];
            list.RemoveAt(list.Count - 1);
            foreach (var hash in dropped) {
                if (InUse(hash) || _recent.Values.Any(other => other.Any(set => Array.IndexOf(set, hash) >= 0))) {
                    continue;
                }

                DeleteCached(hash);
                Log.Info($"Parte {hash} borrada de la caché: {player.Name} ya usó otras dos skins después");
            }
        }
    }

    private void SendInfoTo(SessionPlayer target, ushort id, string name, string[] parts) {
        var writer = _session.BeginTo(target, SkinInfo);
        writer.WriteUShort(id);
        writer.WriteString(name);
        WriteParts(writer, parts);
        _session.EndTo();
    }

    private void OnPlayerJoined(SessionPlayer player) {
        // Quien entra recibe la skin de cada uno
        if (_session == null || !_session.IsHost || player.Connection == null) {
            return;
        }

        foreach (var other in _session.Players) {
            if (other.Id != player.Id && _worn.TryGetValue(other.Id, out var worn)) {
                SendInfoTo(player, other.Id, worn.Name, worn.Parts);
            }
        }
    }

    private void OnPlayerLeft(SessionPlayer player) {
        if (_worn.TryGetValue(player.Id, out var worn)) {
            _worn.Remove(player.Id);
            _reapply = true;
            foreach (var hash in worn.Parts) {
                // Una parte pedida que nunca llegó (se fue a mitad del envío) se puede volver a pedir
                if (!_skins.ContainsKey(hash)) {
                    _requested.Remove(hash);
                    _waiting.Remove(hash);
                }

                // Se guarda un rato por si vuelve (reconectar tras un corte); si no, se olvida en ForgetDue
                if (!InUse(hash) && _skins.ContainsKey(hash)) {
                    _forgetAt[hash] = Time.unscaledTime + ForgetDelay;
                }
            }
        }
    }

    /// <summary>Olvida las skins de los que se fueron cuando pasa su plazo y nadie las lleva.</summary>
    private void ForgetDue() {
        if (_forgetAt.Count == 0) {
            return;
        }

        var now = Time.unscaledTime;
        _forgetDue.Clear();
        foreach (var pair in _forgetAt) {
            if (InUse(pair.Key) || now >= pair.Value) {
                _forgetDue.Add(pair.Key);
            }
        }

        foreach (var hash in _forgetDue) {
            _forgetAt.Remove(hash);
            if (!InUse(hash)) {
                Forget(hash);
            }
        }
    }

    private void OnRequest(SessionPlayer from, PacketReader reader) {
        var hash = reader.ReadString(64);
        if (_session == null || !IsValidHash(hash)) {
            return;
        }

        if (!_session.IsHost) {
            // El host pide una parte de la skin propia para repartirla
            var own = OwnPart(hash);
            if (from.Id == GameSession.HostPlayerId && own?.Package != null) {
                Log.Info($"Enviando al host la parte {hash} de la skin propia ({own.Package.Length / 1048576f:0.0} MB, en segundo plano)");
                _session.SendLargeToHost(LargeSkin, own.Package, lowPriority: true, shared: true);
            }

            return;
        }

        if (from.Connection == null) {
            return;
        }

        if (_skins.TryGetValue(hash, out var skin) && !skin.Dead) {
            if (skin.Package != null) {
                _session.SendLargeTo(from, LargeSkin, skin.Package, lowPriority: true, shared: true);
                return;
            }

            // Ya repartida: el paquete está en la caché (se lee y se comprueba en otro hilo antes de enviarlo)
            if (SendFromCache(hash, from.Id)) {
                return;
            }
        }

        if (!_waiting.TryGetValue(hash, out var waiting)) {
            waiting = new List<ushort>();
            _waiting[hash] = waiting;
        }

        if (!waiting.Contains(from.Id)) {
            waiting.Add(from.Id);
        }

        // La tenía pero ya no está en la caché: se le vuelve a pedir a su dueño
        if (skin != null) {
            RequestFromWearer(hash);
        }
    }

    /// <summary>
    /// Partes recibidas o de la caché que se están comprobando en otro hilo (la huella de 30 MB cuesta). Las de la caché
    /// llevan la huella esperada y leen sus datos en ese hilo.
    /// </summary>
    private readonly List<(Task<Skin> Task, byte[] Data, string Cached)> _unpacking = new();

    /// <summary>
    /// Las que esperan a que haya sitio para comprobarse (como mucho <see cref="MaxUnpacking"/> a la vez): una skin llega en
    /// varias partes seguidas, y antes la quinta se descartaba (o se pedía por la red aunque estuviera en la caché).
    /// </summary>
    private readonly Queue<(byte[] Data, string Cached)> _unpackQueue = new();

    /// <summary>Lo más que espera en <see cref="_unpackQueue"/> (cada una es una parte entera en memoria).</summary>
    private const int MaxUnpackQueue = MaxParts * 2;

    private void OnLarge(SessionPlayer from, byte kind, byte[] data) {
        if (kind != LargeSkin || _session == null) {
            return;
        }

        if (_unpackQueue.Count >= MaxUnpackQueue) {
            Log.Warn("Demasiadas partes de skin por comprobar a la vez: se ignora una");
            return;
        }

        _unpackQueue.Enqueue((data, null));
        StartUnpacking();
    }

    /// <summary>Empieza a comprobar en otro hilo las que esperan, mientras haya sitio.</summary>
    private void StartUnpacking() {
        while (_unpacking.Count < MaxUnpacking && _unpackQueue.Count > 0) {
            var (data, cached) = _unpackQueue.Dequeue();
            if (cached == null) {
                _unpacking.Add((Task.Run(() => Unpack(data)), data, null));
                continue;
            }

            var path = CachePath(cached);
            _unpacking.Add((Task.Run(() => {
                // Se marca como usada ahora (para que sea la última en borrarse)
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
                var bytes = File.ReadAllBytes(path);
                var skin = Unpack(bytes);
                if (skin != null) {
                    skin.Package = bytes;
                }

                return skin;
            }), null, cached));
        }
    }

    /// <summary>Termina las partes recibidas (o leídas de la caché) ya comprobadas.</summary>
    private void FinishUnpacking() {
        for (var i = _unpacking.Count - 1; i >= 0; i--) {
            var (task, data, cached) = _unpacking[i];
            if (!task.IsCompleted) {
                continue;
            }

            _unpacking.RemoveAt(i);
            if (_session == null) {
                continue;
            }

            var skin = task.IsFaulted ? null : task.Result;
            if (cached == null) {
                Received(skin, data, true);
            } else if (skin != null && skin.Hash == cached) {
                Log.Info($"Parte {cached} de la skin {skin.Name} leída de la caché");
                Received(skin, skin.Package, false);
            } else {
                // Archivo de la caché roto o cambiado: se borra y se pide por la red
                Log.Warn($"La parte {cached} de la caché no es válida: se pide por la red");
                DeleteCached(cached);
                _requested.Remove(cached);
                Request(cached);
            }
        }

        StartUnpacking();
        FinishCacheSends();
    }

    // =====================================================================================================
    // Caché en disco de las skins recibidas
    // =====================================================================================================

    /// <summary>
    /// Carpeta donde se guardan las skins recibidas de los demás, por su huella: la siguiente partida con esa skin no
    /// tiene que esperar a recibirla. Al leerlas se comprueban igual que las que llegan por la red.
    /// </summary>
    private static string CacheFolder =>
        Path.Combine(Path.GetDirectoryName(typeof(Skins).Assembly.Location) ?? ".", "SkinCache");

    /// <summary>
    /// Espacio máximo de la caché; al pasarlo se borran las partes usadas hace más tiempo. Caben las skins enteras de tres
    /// compañeros y las anteriores de cada uno.
    /// </summary>
    private const long MaxCacheBytes = 2048L * 1024 * 1024;

    /// <summary>Archivo de la caché de una huella (ya comprobada: 32 caracteres hexadecimales).</summary>
    private static string CachePath(string hash) => Path.Combine(CacheFolder, hash + ".sssk");

    /// <summary>Si la parte está en la caché, la pone a leer y comprobar en otro hilo (en cuanto haya sitio).</summary>
    private bool TryLoadCached(string hash) {
        if (!IsValidHash(hash) || !File.Exists(CachePath(hash)) || _unpackQueue.Count >= MaxUnpackQueue) {
            return false;
        }

        _unpackQueue.Enqueue((null, hash));
        StartUnpacking();
        return true;
    }

    /// <summary>Pide una parte que falta: el host a quien la lleva, los demás al host.</summary>
    private void Request(string hash) {
        if (_session == null || !_requested.Add(hash)) {
            return;
        }

        if (!_session.IsHost) {
            var request = _session.Begin(SkinRequest);
            request.WriteString(hash);
            _session.End();
            return;
        }

        RequestFromWearer(hash);
    }

    /// <summary>Host: pide una parte a quien la lleva (también una que ya tuvo y ya no está en su caché).</summary>
    private void RequestFromWearer(string hash) {
        foreach (var player in _session.Players) {
            if (player.Connection != null && _worn.TryGetValue(player.Id, out var worn) && Array.IndexOf(worn.Parts, hash) >= 0) {
                var writer = _session.BeginTo(player, SkinRequest);
                writer.WriteString(hash);
                _session.EndTo();
                return;
            }
        }
    }

    /// <summary>Host: partes que se leen de su caché para enviárselas a quien las pidió.</summary>
    private readonly List<(Task<byte[]> Read, string Hash, ushort To)> _cacheSends = new();

    /// <summary>Host: lee de la caché (y comprueba) una parte ya repartida para enviarla a un jugador.</summary>
    private bool SendFromCache(string hash, ushort to) {
        var path = CachePath(hash);
        if (!File.Exists(path)) {
            return false;
        }

        _cacheSends.Add((Task.Run(() => {
            var bytes = File.ReadAllBytes(path);
            return Unpack(bytes)?.Hash == hash ? bytes : null;
        }), hash, to));
        return true;
    }

    /// <summary>
    /// Envía las lecturas terminadas en el orden en que se pidieron: las partes se piden con <c>Knight</c> primero, y la
    /// pequeña del final no debe adelantarse por leerse antes.
    /// </summary>
    private void FinishCacheSends() {
        while (_cacheSends.Count > 0) {
            var (read, hash, to) = _cacheSends[0];
            if (!read.IsCompleted) {
                break;
            }

            _cacheSends.RemoveAt(0);
            var bytes = read.IsFaulted ? null : read.Result;
            var player = _session?.Players.FirstOrDefault(p => p.Id == to);
            if (player?.Connection == null) {
                continue;
            }

            if (bytes != null) {
                _session.SendLargeTo(player, LargeSkin, bytes, lowPriority: true, shared: true);
                continue;
            }

            // No se pudo leer: se le pide otra vez a su dueño y se le envía al llegar
            Log.Warn($"La parte {hash} no se pudo leer de la caché: se le pide otra vez a quien la lleva");
            DeleteCached(hash);
            if (!_waiting.TryGetValue(hash, out var waiting)) {
                waiting = new List<ushort>();
                _waiting[hash] = waiting;
            }

            if (!waiting.Contains(to)) {
                waiting.Add(to);
            }

            RequestFromWearer(hash);
        }
    }

    /// <summary>
    /// Guarda en la caché una skin recibida y comprobada (en otro hilo) y deja la caché en su tamaño. El nombre del archivo
    /// es la huella calculada aquí, nunca algo que venga de la red.
    /// </summary>
    private static void SaveCached(string hash, byte[] data) {
        Task.Run(() => {
            try {
                Directory.CreateDirectory(CacheFolder);
                var path = CachePath(hash);
                var temporary = path + ".tmp";
                File.WriteAllBytes(temporary, data);
                if (File.Exists(path)) {
                    File.Delete(path);
                }

                File.Move(temporary, path);
                var files = new DirectoryInfo(CacheFolder).GetFiles("*.sssk")
                    .OrderByDescending(f => f.LastWriteTimeUtc).ToList();
                long total = 0;
                foreach (var file in files) {
                    total += file.Length;
                    if (total > MaxCacheBytes && file.FullName != Path.GetFullPath(path)) {
                        file.Delete();
                    }
                }

                // Los temporales de guardados que no acabaron (el juego se cerró a mitad)
                foreach (var stale in new DirectoryInfo(CacheFolder).GetFiles("*.sssk.tmp")) {
                    if (DateTime.UtcNow - stale.LastWriteTimeUtc > TimeSpan.FromHours(1)) {
                        stale.Delete();
                    }
                }
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                Log.Warn($"No se pudo guardar la skin {hash} en la caché: {e.Message}");
            }
        });
    }

    private static void DeleteCached(string hash) {
        try {
            File.Delete(CachePath(hash));
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            // Se intentará otra vez la próxima
        }
    }

    private void Received(Skin skin, byte[] data, bool fromNetwork) {
        if (skin == null) {
            Log.Warn("Llegó una parte de skin que no es válida: se ignora");
            return;
        }

        // Solo se acepta una parte que alguien lleva (no cualquier dato)
        string wearer = null;
        foreach (var worn in _worn.Values) {
            if (Array.IndexOf(worn.Parts, skin.Hash) >= 0) {
                wearer = worn.Name;
            }
        }

        if (wearer == null && !IsOwnPart(skin.Hash)) {
            Log.Warn($"Llegó la parte {skin.Hash}, que no lleva nadie: se ignora");
            return;
        }

        if (!_skins.TryGetValue(skin.Hash, out var known) || known.Dead) {
            if (!IsOwnPart(skin.Hash) && !FitsWearer(skin)) {
                // Una skin de verdad nunca pasa de ahí: no se guarda ni se reenvía (si no, un jugador podía anunciar 32
                // partes de 120 MB y el host las repartía a todos)
                Log.Warn($"La parte {skin.Hash} de la skin {skin.Name} pasa el tope de una skin ({MaxSkinBytes / 1048576} MB, " +
                         $"{MaxSkinPixels / 1000000} millones de píxeles) con las demás partes de quien la lleva: se ignora");
                _waiting.Remove(skin.Hash);
                return;
            }

            long inMemory = 0;
            foreach (var other in _skins.Values) {
                if (other.Remote && !other.Dead) {
                    inMemory += other.Pixels;
                }
            }

            _bc7 ??= SystemInfo.SupportsTextureFormat(TextureFormat.BC7);
            var budget = _bc7 == true ? MaxSessionPixelsBc7 : MaxSessionPixelsRgba;
            if (inMemory + skin.Pixels > budget) {
                Log.Warn($"La parte {skin.Hash} de la skin {skin.Name} no cabe con las demás de la partida " +
                         $"({(inMemory + skin.Pixels) / 1000000} millones de píxeles): lo que trae se ve normal aquí");
                // Aquí no se ve, pero quien la espera la recibe igual
                ForwardToWaiting(skin.Hash, data);
                return;
            }

            skin.Remote = true;
            skin.Package = data;
            _skins[skin.Hash] = skin;
            known = skin;
            _reapply = true;
            _nextRegistry = 0f;
            if (fromNetwork) {
                Log.Info($"Parte de skin recibida: {skin.Name} ({skin.Hash}, {skin.Sheets.Count} hojas, {data.Length / 1048576f:0.0} MB)");
                SaveCached(skin.Hash, data);
            }
        }

        ForwardToWaiting(skin.Hash, data);

        // Solo el dueño la guarda en memoria: el host, una vez repartida, la lee de su caché si alguien más la pide
        if (known.Remote) {
            known.Package = null;
        }
    }

    /// <summary>
    /// Si la parte cabe, junto con las demás ya recibidas de alguien que la lleva, en el tope de una skin entera
    /// (<see cref="MaxSkinBytes"/> y <see cref="MaxSkinPixels"/>, lo mismo que se permite al leer la propia).
    /// </summary>
    private bool FitsWearer(Skin part) {
        foreach (var worn in _worn.Values) {
            if (Array.IndexOf(worn.Parts, part.Hash) < 0) {
                continue;
            }

            var bytes = part.Bytes;
            var pixels = part.Pixels;
            foreach (var hash in worn.Parts) {
                if (hash != part.Hash && _skins.TryGetValue(hash, out var other) && other.Remote && !other.Dead) {
                    bytes += other.Bytes;
                    pixels += other.Pixels;
                }
            }

            if (bytes <= MaxSkinBytes && pixels <= MaxSkinPixels) {
                return true;
            }
        }

        return false;
    }

    /// <summary>Host: envía una parte que acaba de llegar a quien la esperaba.</summary>
    private void ForwardToWaiting(string hash, byte[] data) {
        if (!_session.IsHost || !_waiting.TryGetValue(hash, out var waiting)) {
            return;
        }

        _waiting.Remove(hash);
        foreach (var player in _session.Players) {
            if (waiting.Contains(player.Id) && player.Connection != null) {
                _session.SendLargeTo(player, LargeSkin, data, lowPriority: true, shared: true);
            }
        }
    }

    /// <summary>
    /// Si alguien (o este PC) lleva todavía esa parte. Lo apuntado del jugador local no cuenta (en el host es lo último que
    /// anunció y cambia un frame después): la skin propia se mira en <see cref="_local"/>. Antes, al quitarse la skin en el
    /// host, sus partes seguían «en uso» y se quedaban en memoria con sus texturas.
    /// </summary>
    private bool InUse(string hash) {
        if (IsOwnPart(hash) || _loading != null) {
            return true;
        }

        foreach (var pair in _worn) {
            if (pair.Key != _session?.LocalId && Array.IndexOf(pair.Value.Parts, hash) >= 0) {
                return true;
            }
        }

        return false;
    }

    /// <summary>La parte de la skin propia con esa huella (null si no es suya).</summary>
    private Skin OwnPart(string hash) {
        if (_local == null) {
            return null;
        }

        foreach (var part in _local.Parts) {
            if (part.Hash == hash) {
                return part;
            }
        }

        return null;
    }

    private bool IsOwnPart(string hash) => OwnPart(hash) != null;

    /// <summary>Olvida una skin y libera sus texturas (antes, lo que la llevaba vuelve a lo normal).</summary>
    private void Forget(string hash) {
        if (!_skins.TryGetValue(hash, out var skin)) {
            return;
        }

        _skins.Remove(hash);
        _requested.Remove(hash);
        skin.Dead = true;
        // Primero los sprites vuelven a la textura original; después se destruyen las de la skin
        Reapply();
        DropLocal(skin);
        foreach (var sheet in skin.Sheets.Values) {
            if (sheet.Texture != null) {
                UnityEngine.Object.Destroy(sheet.Texture);
                sheet.Texture = null;
            }
        }

        Log.Info($"Skin {skin.Name} ({hash}) olvidada: ya no la lleva nadie");
    }

    // =====================================================================================================
    // Dibujo
    // =====================================================================================================

    /// <summary>Si un jugador lleva una skin que se ve ahora (con alguna parte ya aquí).</summary>
    private bool HasSkin(ushort owner) {
        if (_session == null) {
            return false;
        }

        if (owner == _session.LocalId) {
            return _local != null && _local.Parts.Count > 0;
        }

        if (!ShowOthers || !_worn.TryGetValue(owner, out var worn)) {
            return false;
        }

        foreach (var hash in worn.Parts) {
            if (_skins.TryGetValue(hash, out var part) && !part.Dead) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// La hoja de la skin de un jugador para un sprite de Hornet o de una marioneta: la de la primera de sus partes que la
    /// trae (null si no lleva skin, aún no llegó esa parte o no se ven las de los demás). Nunca las del HUD (van por
    /// <see cref="UpdateHud"/>).
    /// </summary>
    private Sheet SheetFor(ushort owner, SheetKey key) {
        if (_session == null || IsHudCollection(key.Collection)) {
            return null;
        }

        if (owner == _session.LocalId) {
            if (_local == null) {
                return null;
            }

            foreach (var part in _local.Parts) {
                if (part.Sheets.TryGetValue(key, out var sheet)) {
                    return sheet;
                }
            }

            return null;
        }

        if (!ShowOthers || !_worn.TryGetValue(owner, out var worn)) {
            return null;
        }

        foreach (var hash in worn.Parts) {
            if (_skins.TryGetValue(hash, out var part) && !part.Dead && part.Sheets.TryGetValue(key, out var sheet)) {
                return sheet;
            }
        }

        return null;
    }

    private static string NameOf(tk2dSpriteCollectionData collection) =>
        string.IsNullOrEmpty(collection.spriteCollectionName) ? collection.name : collection.spriteCollectionName;

    /// <summary>
    /// Pone en la copia del material del sprite la hoja de la skin de su dueño o la textura original. Solo toca una copia
    /// propia del sprite: el material compartido de la colección no se modifica nunca.
    /// </summary>
    private void ApplySheet(tk2dSprite sprite, Entry entry) {
        var renderer = entry.Renderer;
        if (renderer == null) {
            renderer = sprite.GetComponent<MeshRenderer>();
            entry.Renderer = renderer;
            if (renderer == null) {
                return;
            }
        }

        var collection = sprite.Collection;
        var definitions = collection != null ? collection.spriteDefinitions : null;
        var id = sprite.spriteId;
        if (definitions == null || id < 0 || id >= definitions.Length) {
            return;
        }

        var definition = definitions[id];
        var shared = renderer.sharedMaterial;
        if (definition == null || definition.materialInst == null || shared == null || shared == definition.materialInst) {
            return;
        }

        var original = definition.materialInst.mainTexture;
        var key = new SheetKey(NameOf(collection), definition.materialId);
        if (original != null && !Originals.ContainsKey(key)) {
            Originals[key] = original;
        }

        Texture target = null;
        var sheet = SheetFor(entry.Owner, key);
        if (sheet != null) {
            target = sheet.Texture;
        }

        target ??= original;
        if (target != null && shared.mainTexture != target) {
            shared.mainTexture = target;
        }
    }

    /// <summary>Vuelve a poner la hoja que toca en todos los sprites registrados (tras cambiar una skin o el ajuste).</summary>
    private void Reapply() {
        _reapply = false;
        foreach (var pair in Registry) {
            if (pair.Key != null && pair.Value.Forced) {
                try {
                    ApplySheet(pair.Key, pair.Value);
                } catch (Exception e) {
                    Log.Error("Volver a poner la hoja de la skin en un sprite", e);
                }
            }
        }
    }

    /// <summary>Cada frame: crea una textura pendiente, repone lo que cambió y, cada segundo, registra los sprites.</summary>
    private void UpdateDrawing() {
        if (_session == null) {
            return;
        }

        if (_pending.Count > 0) {
            CreatePending();
        }

        var now = Time.unscaledTime;
        if (now >= _nextRegistry) {
            _nextRegistry = now + RegistrySeconds;
            RefreshRegistry();
        }

        if (_reapply) {
            Reapply();
        }

        UpdateHud();
    }

    /// <summary>
    /// Pone en cola las hojas de las skins que se ven (la propia y las de los demás si se ven) para crear sus texturas de
    /// una en una: crearlas cuesta y todas a la vez darían un tirón.
    /// </summary>
    private void QueueVisibleSkins() {
        // El HUD de la skin propia (con su Hornet o sin ella)
        if (_local != null && !_local.Dead && !_local.LocalQueued && _local.LocalSheets.Count > 0) {
            _local.LocalQueued = true;
            _bc7 ??= SystemInfo.SupportsTextureFormat(TextureFormat.BC7);
            foreach (var sheet in Ordered(_local.LocalSheets)) {
                _pending.Enqueue((_local, sheet));
                _work.Enqueue((_local, sheet));
            }

            StartWorker();
        }

        foreach (var skin in _skins.Values) {
            if (skin.Queued || skin.Dead) {
                continue;
            }

            var visible = IsOwnPart(skin.Hash);
            if (!visible && ShowOthers) {
                foreach (var worn in _worn.Values) {
                    visible |= Array.IndexOf(worn.Parts, skin.Hash) >= 0;
                }
            }

            if (!visible) {
                continue;
            }

            skin.Queued = true;
            _bc7 ??= SystemInfo.SupportsTextureFormat(TextureFormat.BC7);
            foreach (var sheet in Ordered(skin.Sheets)) {
                var entry = (skin, skin.Sheets[new SheetKey(sheet.Collection, sheet.Atlas)]);
                _pending.Enqueue(entry);
                _work.Enqueue(entry);
            }

            StartWorker();
        }
    }

    /// <summary>Arranca el hilo de fondo si no está corriendo (una sola tarea a la vez, para acotar la memoria).</summary>
    private void StartWorker() {
        if (System.Threading.Interlocked.CompareExchange(ref _workerRunning, 1, 0) != 0) {
            return;
        }

        var bc7 = _bc7 == true;
        Task.Run(() => {
            try {
                while (_work.TryDequeue(out var item)) {
                    PrepareSheet(item.Skin, item.Sheet, bc7);
                }
            } finally {
                System.Threading.Volatile.Write(ref _workerRunning, 0);
                // Si llegó trabajo justo al acabar, se vuelve a arrancar
                if (!_work.IsEmpty) {
                    StartWorker();
                }
            }
        });
    }

    /// <summary>
    /// En el hilo de fondo: decodifica el PNG y, si la GPU admite BC7, lo comprime (1 byte por píxel en vez de 4). Nada de
    /// Unity aquí. Si el PNG no se puede decodificar o algo falla, la hoja pasa al camino viejo en el hilo principal.
    /// </summary>
    private static void PrepareSheet(Skin skin, Sheet sheet, bool bc7) {
        var png = sheet.Png;
        if (skin.Dead || sheet.Prep != PrepPending || png == null) {
            return;
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        try {
            // Directo a BC7 fila a fila cuando se puede: solo se reserva el resultado, sin la imagen RGBA entera
            var raw = SkinImage.DecodeForTexture(png, sheet.PngOffset, sheet.PngLength, bc7, out var width, out var height,
                out var isBc7);
            if (raw == null) {
                sheet.PrepMs = watch.Elapsed.TotalMilliseconds;
                sheet.Prep = PrepLegacy;
                return;
            }

            sheet.Raw = raw;
            sheet.RawWidth = width;
            sheet.RawHeight = height;
            sheet.RawFormat = isBc7 ? TextureFormat.BC7 : TextureFormat.RGBA32;
            sheet.PrepMs = watch.Elapsed.TotalMilliseconds;
            sheet.Prep = PrepRaw;
        } catch (Exception e) {
            Log.Warn($"No se pudo preparar {sheet.Collection}/atlas{sheet.Atlas}.png de la skin {skin.Name} en segundo plano " +
                     $"(se usa el camino normal): {e.GetType().Name}: {e.Message}");
            sheet.Raw = null;
            sheet.PrepMs = watch.Elapsed.TotalMilliseconds;
            sheet.Prep = PrepLegacy;
        }
    }

    /// <summary>
    /// Crea, una por frame, la textura de la siguiente hoja que el hilo de fondo ya dejó lista (si todavía no, espera: el
    /// orden es el mismo). Aquí solo se sube lo ya decodificado a la GPU, sin copia legible en RAM.
    /// </summary>
    private void CreatePending() {
        while (_pending.Count > 0) {
            var (skin, sheet) = _pending.Peek();
            if (skin.Dead || sheet.Texture != null || sheet.Failed || (sheet.Prep == PrepPending && sheet.Png == null)) {
                _pending.Dequeue();
                continue;
            }

            if (sheet.Prep == PrepPending) {
                // El hilo de fondo aún no la terminó
                break;
            }

            _pending.Dequeue();
            Measure.Background(sheet.PrepMs);
            var key = new SheetKey(sheet.Collection, sheet.Atlas);
            Texture original = null;
            if (!Originals.TryGetValue(key, out original) || original == null) {
                original = FindOriginal(key);
            }

            var watch = System.Diagnostics.Stopwatch.StartNew();
            Texture2D texture = null;
            var loaded = false;
            try {
                if (sheet.Prep == PrepRaw && sheet.Raw != null) {
                    texture = new Texture2D(sheet.RawWidth, sheet.RawHeight, sheet.RawFormat, false);
                    texture.LoadRawTextureData(sheet.Raw);
                    // Sin copia legible: libera la RAM
                    texture.Apply(false, true);
                    loaded = true;
                } else if (sheet.Png != null && skin.Remote && !sheet.FromDisk) {
                    // De otro PC: lo que el decodificador propio no admite no se le da al de Unity
                    Log.Warn($"La hoja {sheet.Collection}/atlas{sheet.Atlas}.png de la skin {skin.Name} no es un PNG de 8 bits " +
                             "sin entrelazado: se queda la del juego");
                } else if (sheet.Png != null) {
                    // Camino viejo: un PNG propio que el decodificador propio no soporta
                    texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                    var png = sheet.Png;
                    if (sheet.PngOffset != 0 || sheet.PngLength != png.Length) {
                        png = new byte[sheet.PngLength];
                        Buffer.BlockCopy(sheet.Png, sheet.PngOffset, png, 0, sheet.PngLength);
                    }

                    loaded = ImageConversion.LoadImage(texture, png, true);
                }
            } catch (Exception e) {
                Log.Warn($"Fallo al crear la textura de {sheet.Collection}/atlas{sheet.Atlas}.png de la skin {skin.Name}: " +
                         $"{e.GetType().Name}: {e.Message}");
            }

            Measure.Load(watch.Elapsed.TotalMilliseconds);
            sheet.Raw = null;
            sheet.Png = null;
            if (original != null && Measure.FormatLogged.Add(key)) {
                Log.Info($"Hoja original {key.Collection}/atlas{key.Atlas}: {original.width}x{original.height} " +
                         $"{(original is Texture2D t2 ? t2.format.ToString() : original.GetType().Name)}");
            }

            if (!loaded) {
                if (texture != null) {
                    UnityEngine.Object.Destroy(texture);
                }

                sheet.Failed = true;
                Log.Warn($"No se pudo crear la textura de {sheet.Collection}/atlas{sheet.Atlas}.png de la skin {skin.Name}");
                break;
            }

            texture.name = $"SilksongCoop skin {sheet.Collection} atlas{sheet.Atlas}";
            texture.hideFlags = HideFlags.HideAndDontSave;
            if (original != null) {
                texture.filterMode = original.filterMode;
                texture.wrapMode = original.wrapMode;
                if ((original.width != texture.width || original.height != texture.height) && SizeWarned.Add(key)) {
                    Log.Warn($"La hoja {sheet.Collection}/atlas{sheet.Atlas}.png mide {texture.width}x{texture.height} y la del " +
                             $"juego {original.width}x{original.height}: se usa igual");
                }
            } else {
                texture.filterMode = FilterMode.Bilinear;
                texture.wrapMode = TextureWrapMode.Clamp;
            }

            sheet.Texture = texture;
            _reapply = true;
            _hudDirty = true;
            // Una textura por frame
            break;
        }
    }

    /// <summary>
    /// La textura original de una hoja que aún no se vio dibujada: se busca en las colecciones cargadas (cada pocos
    /// segundos como mucho, porque buscar crea memoria).
    /// </summary>
    private Texture FindOriginal(SheetKey key) {
        if (_scanned == null || Time.unscaledTime >= _nextOriginalScan) {
            _nextOriginalScan = Time.unscaledTime + 3f;
            _scanned = new Dictionary<SheetKey, Texture>();
            foreach (var collection in Resources.FindObjectsOfTypeAll<tk2dSpriteCollectionData>()) {
                if (collection == null || collection.materials == null) {
                    continue;
                }

                var name = NameOf(collection);
                for (var i = 0; i < collection.materials.Length && i <= MaxAtlas; i++) {
                    if (collection.materials[i] != null && collection.materials[i].mainTexture != null) {
                        _scanned[new SheetKey(name, i)] = collection.materials[i].mainTexture;
                    }
                }
            }
        }

        _scanned.TryGetValue(key, out var texture);
        return texture;
    }

    /// <summary>
    /// Registra los sprites de Hornet y de cada marioneta (sprite → dueño) y fuerza copias propias del material a los de
    /// quien lleva skin. Tras forzarlas, el propio <c>SetFloat</c> llama a <c>UpdateMaterial</c> y el postfijo pone la hoja.
    /// </summary>
    private void RefreshRegistry() {
        var players = CoopRunner.Instance?.Players;
        foreach (var entry in Registry.Values) {
            entry.Seen = false;
        }

        var hero = HeroController.instance;
        if (hero != null) {
            Register(hero.gameObject, _session.LocalId);
        }

        if (players != null) {
            foreach (var player in _session.Players) {
                if (!player.IsLocal) {
                    Register(players.AvatarRoot(player.Id), player.Id);
                }
            }
        }

        // Los que ya no se ven o se destruyeron
        _dead.Clear();
        foreach (var pair in Registry) {
            if (pair.Key == null || !pair.Value.Seen) {
                _dead.Add(pair.Key);
            }
        }

        foreach (var sprite in _dead) {
            Registry.Remove(sprite);
        }

        QueueVisibleSkins();
        foreach (var pair in Registry) {
            var sprite = pair.Key;
            var entry = pair.Value;
            // Un sprite apagado aún no pasó por su Awake (sin sus listas de palabras clave y valores): se fuerza al encenderse
            if (!entry.Forced && sprite.gameObject.activeInHierarchy && HasSkin(entry.Owner)) {
                entry.Forced = true;
                try {
                    sprite.SetFloat(ForceCopyId, 1f);
                } catch (Exception e) {
                    Log.Warn($"Skins: no se pudo dar una copia propia del material a {sprite.name}: {e.Message}");
                }
            }
        }
    }

    private void Register(GameObject root, ushort owner) {
        if (root == null) {
            return;
        }

        root.GetComponentsInChildren(true, _scratch);
        foreach (var sprite in _scratch) {
            if (sprite == null) {
                continue;
            }

            if (!Registry.TryGetValue(sprite, out var entry)) {
                entry = new Entry();
                Registry[sprite] = entry;
            }

            entry.Owner = owner;
            entry.Seen = true;
        }
    }

    // =====================================================================================================
    // HUD propio
    // =====================================================================================================

    /// <summary>Texturas originales de los materiales del HUD que llevan ahora la hoja de la skin propia.</summary>
    private readonly Dictionary<Material, Texture> _hudOriginals = new();

    /// <summary>
    /// La textura del juego de un material del HUD, aunque ahora lleve la hoja de la skin propia. El panel de compañeros
    /// saca de aquí sus máscaras: si las sacaba de la hoja de la skin, al quitarla (sus texturas se destruyen) se quedaba
    /// sin máscaras.
    /// </summary>
    public static Texture GameHudTexture(Material material) {
        if (material == null) {
            return null;
        }

        return _active != null && _active._hudOriginals.TryGetValue(material, out var original) && original != null
            ? original
            : material.mainTexture;
    }

    /// <summary>Colecciones del HUD ya iniciadas (las que el juego está usando).</summary>
    private readonly List<tk2dSpriteCollectionData> _hudCollections = new();

    private bool _hudDirty;
    private float _nextHudScan;

    /// <summary>
    /// Pone en los materiales de las colecciones del HUD las hojas del HUD de la skin propia (o las originales sin ella).
    /// Solo hace algo al cambiar la skin o al crearse una textura; sin HUD en la skin no recorre nada.
    /// </summary>
    private void UpdateHud() {
        var skin = _local != null && !_local.Dead && _local.LocalSheets.Count > 0 ? _local : null;
        if (skin == null) {
            if (_hudOriginals.Count > 0) {
                RestoreHud();
            }

            return;
        }

        if (!HudCollectionsAlive()) {
            if (Time.unscaledTime < _nextHudScan) {
                return;
            }

            // Buscar crea memoria: como mucho cada pocos segundos, y solo hasta encontrarlas
            _nextHudScan = Time.unscaledTime + 5f;
            FindHudCollections();
            if (_hudCollections.Count == 0) {
                return;
            }

            _hudDirty = true;
        }

        if (!_hudDirty) {
            return;
        }

        _hudDirty = false;
        var changed = false;
        foreach (var collection in _hudCollections) {
            var materials = collection.materialInsts;
            var name = NameOf(collection);
            for (var i = 0; i < materials.Length && i <= MaxAtlas; i++) {
                var material = materials[i];
                if (material == null) {
                    continue;
                }

                Texture target = null;
                if (skin.LocalSheets.TryGetValue(new SheetKey(name, i), out var sheet) && sheet.Texture != null) {
                    target = sheet.Texture;
                    if (!_hudOriginals.ContainsKey(material)) {
                        _hudOriginals[material] = material.mainTexture;
                    }
                } else if (_hudOriginals.TryGetValue(material, out var original)) {
                    target = original;
                    _hudOriginals.Remove(material);
                } else {
                    continue;
                }

                if (target != null && material.mainTexture != target) {
                    material.mainTexture = target;
                    changed = true;
                }
            }
        }

        if (changed) {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            SyncHudCopies();
            Log.Info($"HUD de la skin {skin.Name}: {_hudOriginals.Count} hojas puestas (copias en {watch.Elapsed.TotalMilliseconds:0.0} ms)");
        }
    }

    /// <summary>Si las colecciones del HUD ya encontradas siguen existiendo.</summary>
    private bool HudCollectionsAlive() {
        if (_hudCollections.Count == 0) {
            return false;
        }

        foreach (var collection in _hudCollections) {
            if (collection == null || collection.materialInsts == null) {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Las colecciones <c>HUD*</c> cargadas y ya iniciadas. Se cambia <c>materialInsts</c>, que es lo que dibujan sus sprites:
    /// <c>materials</c> no se toca, porque si el juego la iniciara después copiaría la hoja de la skin y no se podría deshacer.
    /// </summary>
    private void FindHudCollections() {
        _hudCollections.Clear();
        foreach (var collection in Resources.FindObjectsOfTypeAll<tk2dSpriteCollectionData>()) {
            if (collection != null && collection.materialInsts != null && collection.materialInsts.Length > 0 &&
                IsHudCollection(NameOf(collection))) {
                _hudCollections.Add(collection);
            }
        }

        if (_hudCollections.Count > 0) {
            Log.Info($"Colecciones del HUD: {string.Join(", ", _hudCollections.Select(NameOf))}");
        }
    }

    /// <summary>Vuelve a poner las texturas originales del HUD.</summary>
    private void RestoreHud() {
        var changed = false;
        foreach (var pair in _hudOriginals) {
            if (pair.Key != null && pair.Value != null && pair.Key.mainTexture != pair.Value) {
                pair.Key.mainTexture = pair.Value;
                changed = true;
            }
        }

        _hudOriginals.Clear();
        _hudDirty = true;
        if (changed) {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            SyncHudCopies();
            Log.Info($"HUD: vuelve el del juego (copias en {watch.Elapsed.TotalMilliseconds:0.0} ms)");
        }
    }

    /// <summary>
    /// Los sprites del HUD con copia propia del material (los que tienen palabras clave o valores propios) copiaron la
    /// textura al crearla: se les pone la que tiene ahora el material de su colección. Solo al cambiar el HUD.
    /// </summary>
    private void SyncHudCopies() {
        if (_hudCollections.Count == 0) {
            return;
        }

        foreach (var sprite in UnityEngine.Object.FindObjectsByType<tk2dBaseSprite>(FindObjectsInactive.Include,
                     FindObjectsSortMode.None)) {
            var collection = sprite != null ? sprite.Collection : null;
            if (collection == null || !_hudCollections.Contains(collection)) {
                continue;
            }

            var definitions = collection.spriteDefinitions;
            var id = sprite.spriteId;
            var renderer = sprite.GetComponent<MeshRenderer>();
            if (definitions == null || id < 0 || id >= definitions.Length || renderer == null) {
                continue;
            }

            var source = definitions[id]?.materialInst;
            var shared = renderer.sharedMaterial;
            if (source != null && shared != null && shared != source && shared.mainTexture != source.mainTexture) {
                shared.mainTexture = source.mainTexture;
            }
        }
    }

    /// <summary>Suelta lo de solo este PC de la skin propia (el HUD): vuelve lo del juego y se destruyen sus texturas.</summary>
    private void DropLocal(Skin skin) {
        if (skin.LocalSheets.Count == 0) {
            return;
        }

        RestoreHud();
        foreach (var sheet in skin.LocalSheets.Values) {
            // Las que siguen en cola ya no se crean
            sheet.Failed = true;
            sheet.Png = null;
            sheet.Raw = null;
            if (sheet.Texture != null) {
                UnityEngine.Object.Destroy(sheet.Texture);
                sheet.Texture = null;
            }
        }

        skin.LocalSheets = new Dictionary<SheetKey, Sheet>();
        skin.LocalHash = string.Empty;
        skin.LocalQueued = false;
        _reapply = true;
    }

    /// <summary>Si la skin propia elegida no se pudo leer (lo dice el botón del menú).</summary>
    public static bool LoadFailed { get; private set; }

    // =====================================================================================================
    // Diagnóstico
    // =====================================================================================================

    // ---- Vigilancia: sprites que se dibujan con la hoja original teniendo la de la skin ----

    private static bool _watching;
    private static int _watchFrame = -1;
    private static int _watchLines;
    private static readonly List<tk2dSprite> WatchScratch = new();
    private static readonly HashSet<SheetKey> WatchMissing = new();

    /// <summary>
    /// Enciende o apaga la vigilancia: justo antes de dibujar cada frame, mira todos los sprites de Hornet y de las
    /// marionetas y apunta (hasta 60 líneas) cuál se va a dibujar con la textura original aunque su dueño lleve una skin
    /// con esa hoja, y por qué (sin registrar, sin copia propia, con el material compartido).
    /// </summary>
    public static string Watch(bool on) {
        if (on && !_watching) {
            Camera.onPreRender += WatchPreRender;
        } else if (!on && _watching) {
            Camera.onPreRender -= WatchPreRender;
        }

        _watching = on;
        _watchLines = 0;
        WatchMissing.Clear();
        return $"vigilancia de skins: {(on ? "on" : "off")}";
    }

    private static void WatchPreRender(Camera camera) {
        var skins = _active;
        if (skins == null || skins._session == null || Time.frameCount == _watchFrame || _watchLines >= 60) {
            return;
        }

        _watchFrame = Time.frameCount;
        try {
            var hero = HeroController.instance;
            if (hero != null) {
                skins.WatchRoot(hero.gameObject, skins._session.LocalId);
            }

            var players = CoopRunner.Instance?.Players;
            if (players != null) {
                foreach (var player in skins._session.Players) {
                    if (!player.IsLocal) {
                        skins.WatchRoot(players.AvatarRoot(player.Id), player.Id);
                    }
                }
            }
        } catch (Exception e) {
            _watchLines = 60;
            Log.Warn($"Vigilancia de skins: {e.GetType().Name}: {e.Message}");
        }
    }

    private void WatchRoot(GameObject root, ushort owner) {
        if (root == null || !HasSkin(owner)) {
            return;
        }

        var skinName = owner == _session.LocalId ? _local?.Name : _worn.TryGetValue(owner, out var worn) ? worn.Name : "?";

        root.GetComponentsInChildren(false, WatchScratch);
        foreach (var sprite in WatchScratch) {
            var renderer = sprite != null ? sprite.GetComponent<MeshRenderer>() : null;
            if (renderer == null || !renderer.enabled || !renderer.isVisible) {
                continue;
            }

            var collection = sprite.Collection;
            var definitions = collection != null ? collection.spriteDefinitions : null;
            var id = sprite.spriteId;
            if (definitions == null || id < 0 || id >= definitions.Length || definitions[id] == null) {
                continue;
            }

            var definition = definitions[id];
            var key = new SheetKey(NameOf(collection), definition.materialId);
            var sheet = SheetFor(owner, key);
            if (sheet == null || sheet.Texture == null) {
                // Lo que la skin no trae se ve normal: se apunta una vez por hoja
                if (sheet == null && WatchMissing.Add(key)) {
                    _watchLines++;
                    Log.Info($"Vigilancia de skins: {sprite.name} usa {key.Collection}/atlas{key.Atlas}, que la skin {skinName} no trae (o aún no llegó)");
                }

                continue;
            }

            var shared = renderer.sharedMaterial;
            if (shared != null && shared.mainTexture == sheet.Texture) {
                continue;
            }

            Registry.TryGetValue(sprite, out var entry);
            var why = entry == null ? "sin registrar"
                : !entry.Forced ? "sin copia propia"
                : shared == definition.materialInst ? "con el material compartido"
                : "copia con otra textura";
            var animator = sprite.GetComponent<tk2dSpriteAnimator>();
            var clip = animator != null && animator.CurrentClip != null ? animator.CurrentClip.name : "-";
            _watchLines++;
            Log.Info($"Vigilancia de skins: frame {Time.frameCount} {sprite.name} ({key.Collection}/atlas{key.Atlas}, " +
                     $"clip {clip}) se dibuja con {(shared != null && shared.mainTexture != null ? shared.mainTexture.name : "?")}: {why}");
        }
    }

    public string Describe() {
        var forced = 0;
        foreach (var entry in Registry.Values) {
            forced += entry.Forced ? 1 : 0;
        }

        return $"skins[propia={(LocalSkinName.Length == 0 ? "-" : LocalSkinName)} otros={(ShowOthers ? "si" : "no")} " +
               $"partes={_skins.Count} hud_propio={_local?.LocalSheets.Count ?? 0} hud={_hudOriginals.Count} " +
               $"sprites={Registry.Count}/{forced} texturas_pendientes={_pending.Count}]";
    }

    /// <summary>La skin de cada jugador, su huella y cómo va su transferencia (para las órdenes de diagnóstico).</summary>
    public string Info() {
        if (_session == null) {
            return "sin coop";
        }

        var text = new StringBuilder(Describe());
        foreach (var player in _session.Players) {
            string name;
            string[] parts;
            if (player.IsLocal) {
                name = _local?.Name ?? string.Empty;
                parts = _local?.Parts.Select(p => p.Hash).ToArray() ?? NoParts;
            } else if (_worn.TryGetValue(player.Id, out var worn)) {
                name = worn.Name;
                parts = worn.Parts;
            } else {
                text.Append($" [{player.Id} sin dato]");
                continue;
            }

            if (parts.Length == 0) {
                text.Append($" [{player.Id} normal]");
                continue;
            }

            var ready = 0;
            var asked = 0;
            var sheets = 0;
            var textures = 0;
            foreach (var hash in parts) {
                if (_skins.TryGetValue(hash, out var part) && !part.Dead) {
                    ready++;
                    sheets += part.Sheets.Count;
                    textures += part.Sheets.Values.Count(s => s.Texture != null);
                } else if (_requested.Contains(hash)) {
                    asked++;
                }
            }

            text.Append($" [{player.Id} {name} partes={ready}/{parts.Length} pedidas={asked} hojas={sheets} texturas={textures}]");
        }

        text.Append($" comprobando={_unpacking.Count} en_cola={_unpackQueue.Count} esperando={_waiting.Count}");
        return text.ToString();
    }

    /// <summary>Lista las skins encontradas (diagnóstico).</summary>
    public static string ListSkins() {
        RefreshList();
        return _available.Count == 0 ? "ninguna" : string.Join(", ", _available);
    }
}
