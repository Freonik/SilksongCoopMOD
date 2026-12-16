using System;
using System.Collections.Generic;
using System.Net;
using SilksongCoop.Net.Transport;

namespace SilksongCoop.Session;

/// <summary>
/// Expulsados de la partida en curso (solo el host). Qué se bloquea depende de lo que se sabe de quién era:
/// <list type="bullet">
/// <item>Por Steam, su dirección inventada (una por SteamID): es una sola persona, así que no vuelve ni con otro nombre.</item>
/// <item>Por IP, la pareja dirección + nombre pedido. Ni la dirección sola (detrás de un mismo router salen todos con la
/// misma y se bloqueaba a la casa entera) ni el nombre solo (con el nombre por defecto, «Hornet», se bloqueaba a todos los
/// que no lo cambiaron). A cambio, el expulsado puede volver desde esa red con otro nombre.</item>
/// <item>Sin dirección (bucle local: varias copias del juego en un mismo PC comparten 127.0.0.1), el nombre pedido. Solo
/// se mira para las conexiones de bucle local.</item>
/// </list>
/// Los nombres se comparan sin distinguir mayúsculas. Nada de esto va al registro.
/// </summary>
internal sealed class KickList {
    private readonly object _lock = new();
    private readonly HashSet<string> _localNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _peers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _addressNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Dirección como texto (las IPv4 escritas como IPv6 pasan a IPv4), o null si es de bucle local o no se conoce.</summary>
    internal static string AddressKey(IPAddress address) {
        if (address == null) {
            return null;
        }

        if (address.IsIPv4MappedToIPv6) {
            address = address.MapToIPv4();
        }

        return IPAddress.IsLoopback(address) ? null : address.ToString();
    }

    /// <summary>Apunta al expulsado: su dirección (puede ser null) y el nombre que pidió al entrar.</summary>
    public void Add(IPAddress address, string requestedName) {
        var key = AddressKey(address);
        lock (_lock) {
            if (key == null) {
                _localNames.Add(requestedName ?? string.Empty);
            } else if (PeerTransport.IsPeerAddress(address)) {
                _peers.Add(key);
            } else {
                _addressNames.Add(Pair(key, requestedName));
            }
        }
    }

    /// <summary>Si quien entra desde esa dirección con ese nombre (ya limpio) es un expulsado.</summary>
    public bool IsKicked(IPAddress address, string requestedName) {
        var key = AddressKey(address);
        lock (_lock) {
            if (key == null) {
                return _localNames.Contains(requestedName ?? string.Empty);
            }

            return PeerTransport.IsPeerAddress(address)
                ? _peers.Contains(key)
                : _addressNames.Contains(Pair(key, requestedName));
        }
    }

    private static string Pair(string addressKey, string name) => addressKey + "\n" + (name ?? string.Empty);
}
