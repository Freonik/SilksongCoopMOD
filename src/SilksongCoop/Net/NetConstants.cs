namespace SilksongCoop.Net;

/// <summary>
/// Constantes del protocolo de red.
/// </summary>
public static class NetConstants {
    /// <summary>Firma al principio de cada datagrama ("SSCO"): descarta tráfico que no es del mod (tampoco el de HKMultiplayer).</summary>
    public const uint Magic = 0x4F435353;

    /// <summary>
    /// Versión del protocolo: si no coincide, no se puede conectar. 2 desde la 0.3.0 (espejo del compañero y sprite por
    /// colección con nombre); 3 desde la 0.4.0 (caer y revivir: mensajes 53 a 59 y tres ajustes nuevos del anfitrión); 4 desde la 0.5.0
    /// (capullos compartidos: mensajes 60 a 62); 5 desde la 0.6.0 (enemigos compartidos: mensajes 63 a 71); 6 desde la
    /// 0.7.0 (captura en grupo: mensaje 72, ajuste nuevo del anfitrión y bit de agarre en el estado de los enemigos); 7
    /// desde la 0.8.0 (peleas de jefe: mensaje 73 de eventos de sala y bit de jefe a mitad de un ataque); 8 desde la
    /// 0.10.0 (quien entra tarde en una pelea: mensaje 74); 9 desde la 0.11.0 (compañeros en el mapa: mensaje 77; número de
    /// asignación en el reparto y el traspaso de enemigos); 10 desde la 0.12.0 (mundo compartido en vivo, cerraduras, viajar
    /// juntos y finales: mensajes 83 a 91); 11 desde la 0.13.0 (marcador de las pulgas, corredor de las
    /// carreras, una sola lava y los dados: mensajes 92 a 96; bit del Needolin en el estado del jugador); 12 desde la 0.14.0
    /// (chat, marcas del mapa, duelo y entregas: mensajes 97 a 101); 13 desde la 0.15.0 (skins: mensajes 102 y 103); 14 desde la 0.16.0 (botín igual en todas las pantallas: mensaje 104); 15 desde la 0.17.0 (ajuste del anfitrión «Aturdir a los enemigos»); 16 desde la 0.18.0 (el escenario roto y los temblores del mundo en todas las pantallas: mensajes 105 y 106); 17 desde la 0.20.0 (transferencias grandes de hasta 128 MB, para las skins completas); 18 desde la 0.25.0 (escenas juntos y charlas de los compañeros en subtítulo: mensajes 107 y 108); 19 desde la 0.26.0 (tipo especial del golpe como entero y la maldición de la bruja compartida: mensaje 109); 20 desde la 0.27.0 (la identificación del invitado dice si su personaje nuevo empieza al nivel del host, y hasta 16 objetos sueltos por jefe); 21 desde la 0.29.0 (ajustes de la partida nuevos: daño, pantalla, mapa, revivir y viajar; la identificación del invitado ya no lleva el byte de nivel del host; «Ponerse al nivel del host»: mensaje 111 y la transferencia grande 5 de la respuesta; el mensaje del color de la capa lleva un byte más con el tono; ajustes del anfitrión con «Ponerse al nivel del host», formato 3). 22 desde la 0.30.0 (evento de sala Flag: marcas de alerta de los enemigos; ascensor manual: mensaje 112). 23 desde la 0.43.0 (sala de espera: mensajes 127 y 128; la petición de ir con un compañero lleva un byte que dice si es la llegada al mundo). 24 desde la 0.44.0 (el estado de cada enemigo lleva el daño de sus DamageHero). 25 desde la 0.46.0 (el estado de cada enemigo lleva la capa de física de su raíz); 26 desde la 0.47.0 (misiones de habilidad de cada jugador fuera del JSON de misiones del mundo, y las recompensas que dan los NPC y los trueques en el mensaje 117); 27 desde la 0.48.0 (el mensaje 131 de los ascensores de plataforma dice también que se abrió uno cerrado). 28 desde la 0.51.0 (el anfitrión manda la etiqueta de su mundo al invitado y le confirma cada personaje que guarda: mensajes 132 y 133). 29 desde la 0.52.0 (la bienvenida lleva al final el grupo de presencia de Steam, al azar y sin relación con el código de la partida). 30 desde la 0.56.0 (cambios del mundo con máscaras de 64 bits: los orbes de memoria de Clover_18 y Clover_19); 31 desde la 0.57.0 (posición de quien levanta en el pedido de revivir y marca de reentrada en el estado de los directores); 32 desde la 0.59.0 (juego 1.1.33339, Sea of Sorrow: el golpe a un enemigo lleva el bit IgnoreBlock y cambian los campos del mundo compartido); 33 desde la 0.60.0 (la pesca del insecto del bote en competencia: mensajes 138 a 140); 34 desde la 0.63.0 (skins enteras por partes: el anuncio de la skin lleva la lista de huellas de sus partes; acuses sin esperar al tick); 35 desde la 0.64.0 (skins de cualquier tamaño: hasta 255 partes, enviadas desde el disco); 36 desde la 0.66.0 (juego 1.1.33404: el daño de cada DamageHero de un enemigo lleva en el bit alto si está apagado); 37 desde la 0.67.0 (eventos de sala Removed, un enemigo que se borra solo sin morir, y Released, una pieza con FSM propia que suelta un enemigo); 38 desde la 0.69.0 (el armazón de un jefe lleva su escala y el
    /// traspaso va precedido de las variables de las FSM: mensaje 141); 39 desde la 0.70.0 (tipo de caída al final de «cayó»: caída, muerte de verdad o caída terminada).
    /// </summary>
    /// <para>
    /// Fork de Freonik: 1000 + el protocolo del autor (1039 sobre su 39). El fork cambia mensajes que el autor no cambia
    /// (p. ej. el motivo de rechazo DuplicateKey), así que con el mismo número un PC del fork y uno del autor se unirían y
    /// se entenderían mal; con este no se unen. Al pasar a una versión nueva del autor: 1000 + su número.
    /// Además, el combate del fork: cada golpe a un enemigo lleva quién pegó y su número, para no aplicarlo dos veces en
    /// un traspaso; el traspaso lleva la vida, si ya murió y los golpes que esa vida cuenta; la muerte lleva la asignación
    /// de quien lo mató. Todo va al final de cada mensaje y se lee solo si quedan bytes (Remaining).
    /// </para>
    public const ushort ProtocolVersion = 1039;

    /// <summary>
    /// Tamaño máximo de un datagrama. 1200 bytes caben sin fragmentarse en casi cualquier red (también por VPN).
    /// </summary>
    public const int MaxDatagramSize = 1200;

    /// <summary>Tamaño máximo de un mensaje normal; los mayores van por la transferencia de datos grandes.</summary>
    public const int MaxMessageSize = 1000;

    /// <summary>Bytes de la etiqueta de autenticación de ChaCha20-Poly1305.</summary>
    public const int TagSize = 16;

    /// <summary>Cabecera en claro de un paquete de datos: firma (4) + tipo (1) + secuencia (4).</summary>
    public const int DataHeaderSize = 9;

    /// <summary>Paquetes que se envían por segundo a cada conexión.</summary>
    public const int TickRate = 60;

    /// <summary>
    /// Sin recibir nada durante este tiempo, la conexión se da por perdida. Con 10 s, un microcorte de la red (wifi, Steam
    /// cambiando de relé) echaba al invitado y tenía que volver a entrar en el mundo entero (visto en HKMultiplayer): ahora aguanta como
    /// los juegos en línea, con el aviso en pantalla (<c>ConnectionHud</c>), y al volver la red los mensajes fiables que
    /// quedaron pendientes llegan en orden (no se pierde nada). Con 20 s, un corte de unos 25 s de Steam echaba al
    /// invitado justo antes de volver la red: con 30, un jugador con cortes de unos 32 s (reporte del 14/12) se quedaba
    /// fuera cada vez. Ahora son 60; la reconexión automática sigue para los cortes más largos.
    /// </summary>
    public const float TimeoutSeconds = 60f;

    /// <summary>Mensajes fiables que pueden estar enviados sin confirmar a la vez.</summary>
    public const int ReliableWindow = 1024;

    /// <summary>
    /// Paquetes por tick como mucho cuando hay mensajes fiables pendientes (transferencias grandes). No pasa de los 64
    /// que cubre el campo de acuses, para que la respuesta del otro lado confirme la ráfaga entera.
    /// </summary>
    public const int MaxPacketsPerTick = 56;

    /// <summary>
    /// Paquetes por tick como mucho cuando lo que queda son trozos de transferencias grandes, que llevan su propio ritmo
    /// (<see cref="NetConnection.MaxBulkBytesPerSecond"/>). Pasan de los 64 del campo de acuses porque el receptor acusa
    /// cada 32 paquetes sin esperar a su tick.
    /// </summary>
    public const int MaxBulkPacketsPerTick = 144;

    /// <summary>Conexiones a medio abrir (sin completar el saludo) que se aceptan a la vez.</summary>
    public const int MaxPendingConnections = 8;
}

/// <summary>Tipo de datagrama (byte después de la firma).</summary>
public enum DatagramType : byte {
    /// <summary>Cliente → servidor: quiere conectarse (claves públicas efímeras).</summary>
    Hello = 1,

    /// <summary>Servidor → cliente: su clave pública y una prueba cifrada de que conoce el código.</summary>
    Challenge = 2,

    /// <summary>Paquete de datos cifrado.</summary>
    Data = 3
}

/// <summary>Por qué terminó una conexión.</summary>
public enum DisconnectReason : byte {
    /// <summary>Uno de los dos la cerró.</summary>
    Closed = 0,

    /// <summary>Dejaron de llegar paquetes.</summary>
    Timeout = 1,

    /// <summary>El código de la partida no es el correcto.</summary>
    WrongCode = 2,

    /// <summary>Versión del mod distinta.</summary>
    VersionMismatch = 3,

    /// <summary>La partida está llena.</summary>
    Full = 4,

    /// <summary>El host rechazó la conexión por otro motivo.</summary>
    Rejected = 5,

    /// <summary>El host expulsó a este jugador de la partida.</summary>
    Kicked = 6,

    /// <summary>
    /// La clave de personaje de este jugador es la del anfitrión o la de otro jugador conectado (ajustes del mod copiados de
    /// otro PC): los dos guardarían el mismo personaje.
    /// </summary>
    DuplicateKey = 7
}
