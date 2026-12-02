using System.IO;
using System.IO.Compression;
using System.Text;

namespace SilksongCoop.Util;

/// <summary>Texto comprimido con gzip para enviar el mundo y los personajes, con tope al descomprimir.</summary>
internal static class GzipText {
    public static byte[] Compress(string text) {
        var bytes = Encoding.UTF8.GetBytes(text);
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionMode.Compress)) {
            gzip.Write(bytes, 0, bytes.Length);
        }

        return output.ToArray();
    }

    /// <summary>
    /// Descomprime con un límite de caracteres: unos pocos KB comprimidos no pueden convertirse en gigas (lo que llega de
    /// otro PC puede venir manipulado). Lanza <see cref="InvalidDataException"/> si pasa del límite o no es gzip.
    /// </summary>
    public static string Decompress(byte[] data, int maxChars) {
        using var input = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
        using var reader = new StreamReader(input, Encoding.UTF8);
        var text = new StringBuilder();
        var buffer = new char[8192];
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0) {
            if (text.Length + read > maxChars) {
                throw new InvalidDataException("Datos demasiado grandes al descomprimir");
            }

            text.Append(buffer, 0, read);
        }

        return text.ToString();
    }
}
