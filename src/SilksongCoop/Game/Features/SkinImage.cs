using System;
using System.IO;
using System.IO.Compression;

namespace SilksongCoop.Game.Features;

/// <summary>
/// Imágenes de las skins sin depender de Unity (para poder probarlas fuera del juego y correrlas en un hilo de fondo):
/// decodifica un PNG a RGBA8 con las filas de abajo arriba (el orden de las texturas de Unity) y lo comprime a BC7
/// (solo el modo 6), que ocupa 1 byte por píxel en vez de 4, como las hojas originales del juego. Todo lo que entra se
/// valida (llega de otro PC): ante cualquier incoherencia se devuelve null y nunca se lanza una excepción.
/// </summary>
internal static class SkinImage {
    /// <summary>Lado máximo aceptado, igual que el que acepta <c>Skins</c>.</summary>
    private const int MaxSide = 4096;

    private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    /// <summary>Pesos de interpolación de los índices de 4 bits de BC7.</summary>
    private static readonly int[] Weights4 = { 0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64 };

    // =====================================================================================================
    // PNG
    // =====================================================================================================

    /// <summary>
    /// Decodifica un PNG de 8 bits por canal sin entrelazado (RGBA, RGB o paleta, con tRNS si la hay) a RGBA8 con la fila 0 =
    /// la de abajo de la imagen. Devuelve null si no está soportado o es inválido (el llamador usa entonces otro camino).
    /// </summary>
    public static byte[] DecodePng(byte[] png, out int width, out int height) {
        width = 0;
        height = 0;
        try {
            return DecodePngCore(png, out width, out height);
        } catch (Exception) {
            width = 0;
            height = 0;
            return null;
        }
    }

    private static uint ReadU32(byte[] data, int at) =>
        ((uint) data[at] << 24) | ((uint) data[at + 1] << 16) | ((uint) data[at + 2] << 8) | data[at + 3];

    private static byte[] DecodePngCore(byte[] png, out int width, out int height) {
        width = 0;
        height = 0;
        if (png == null || png.Length < 8 + 25) {
            return null;
        }

        for (var i = 0; i < 8; i++) {
            if (png[i] != PngSignature[i]) {
                return null;
            }
        }

        var colorType = -1;
        var w = 0;
        var h = 0;
        byte[] palette = null;
        var paletteCount = 0;
        byte[] alphas = null;
        var alphaCount = 0;
        var seenHeader = false;
        var seenEnd = false;
        var idat = new MemoryStream();

        var pos = 8;
        while (pos + 12 <= png.Length && !seenEnd) {
            var length = ReadU32(png, pos);
            if (length > (uint) (png.Length - pos - 12)) {
                return null;
            }

            var len = (int) length;
            var type = (png[pos + 4] << 24) | (png[pos + 5] << 16) | (png[pos + 6] << 8) | png[pos + 7];
            var data = pos + 8;
            switch (type) {
                case 0x49484452: // IHDR
                    if (seenHeader || len != 13) {
                        return null;
                    }

                    var rw = ReadU32(png, data);
                    var rh = ReadU32(png, data + 4);
                    if (rw < 1 || rh < 1 || rw > MaxSide || rh > MaxSide) {
                        return null;
                    }

                    // Solo 8 bits, color 2/3/6, compresión y filtro 0, sin entrelazado
                    if (png[data + 8] != 8 || png[data + 10] != 0 || png[data + 11] != 0 || png[data + 12] != 0) {
                        return null;
                    }

                    colorType = png[data + 9];
                    if (colorType != 2 && colorType != 3 && colorType != 6) {
                        return null;
                    }

                    w = (int) rw;
                    h = (int) rh;
                    seenHeader = true;
                    break;
                case 0x504C5445: // PLTE
                    if (!seenHeader || len == 0 || len % 3 != 0 || len > 768) {
                        return null;
                    }

                    palette = new byte[len];
                    Buffer.BlockCopy(png, data, palette, 0, len);
                    paletteCount = len / 3;
                    break;
                case 0x74524E53: // tRNS
                    if (!seenHeader) {
                        return null;
                    }

                    if (colorType == 3) {
                        if (len > 256) {
                            return null;
                        }

                        alphas = new byte[len];
                        Buffer.BlockCopy(png, data, alphas, 0, len);
                        alphaCount = len;
                    }

                    // En RGB y RGBA el tRNS no se usa aquí: el color de transparencia de RGB no está soportado
                    else if (colorType == 2) {
                        return null;
                    }

                    break;
                case 0x49444154: // IDAT
                    if (!seenHeader) {
                        return null;
                    }

                    idat.Write(png, data, len);
                    break;
                case 0x49454E44: // IEND
                    seenEnd = true;
                    break;
            }

            pos += 12 + len;
        }

        if (!seenHeader || !seenEnd || idat.Length < 3 || (colorType == 3 && palette == null)) {
            return null;
        }

        var bpp = colorType == 6 ? 4 : colorType == 2 ? 3 : 1;
        var stride = w * bpp;
        var rowBytes = stride + 1;
        var expected = (long) rowBytes * h;
        if (expected > int.MaxValue) {
            return null;
        }

        var raw = new byte[(int) expected];
        var compressed = idat.GetBuffer();
        var compressedLength = (int) idat.Length;
        // Cabecera zlib: método 8 (deflate), sin diccionario; la suma de comprobación del final no se usa
        if ((compressed[0] & 0x0F) != 8 || (compressed[1] & 0x20) != 0 || ((compressed[0] << 8) | compressed[1]) % 31 != 0) {
            return null;
        }

        using (var input = new MemoryStream(compressed, 2, compressedLength - 2, false))
        using (var inflate = new DeflateStream(input, CompressionMode.Decompress)) {
            var filled = 0;
            while (filled < raw.Length) {
                var read = inflate.Read(raw, filled, raw.Length - filled);
                if (read <= 0) {
                    return null;
                }

                filled += read;
            }

            // Tiene que acabar justo ahí
            if (inflate.ReadByte() >= 0) {
                return null;
            }
        }

        // Quitar los filtros fila a fila, en el sitio (cada fila usa la anterior ya sin filtro)
        for (var y = 0; y < h; y++) {
            var row = y * rowBytes;
            var filter = raw[row];
            var cur = row + 1;
            var prev = y > 0 ? cur - rowBytes : -1;
            switch (filter) {
                case 0:
                    break;
                case 1:
                    for (var i = bpp; i < stride; i++) {
                        raw[cur + i] = (byte) (raw[cur + i] + raw[cur + i - bpp]);
                    }

                    break;
                case 2:
                    if (prev >= 0) {
                        for (var i = 0; i < stride; i++) {
                            raw[cur + i] = (byte) (raw[cur + i] + raw[prev + i]);
                        }
                    }

                    break;
                case 3:
                    for (var i = 0; i < stride; i++) {
                        var left = i >= bpp ? raw[cur + i - bpp] : 0;
                        var up = prev >= 0 ? raw[prev + i] : 0;
                        raw[cur + i] = (byte) (raw[cur + i] + ((left + up) >> 1));
                    }

                    break;
                case 4:
                    for (var i = 0; i < stride; i++) {
                        var left = i >= bpp ? raw[cur + i - bpp] : 0;
                        var up = prev >= 0 ? raw[prev + i] : 0;
                        var upLeft = prev >= 0 && i >= bpp ? raw[prev + i - bpp] : 0;
                        raw[cur + i] = (byte) (raw[cur + i] + Paeth(left, up, upLeft));
                    }

                    break;
                default:
                    return null;
            }
        }

        // A RGBA8 con la fila de abajo primero
        var rgba = new byte[w * h * 4];
        for (var y = 0; y < h; y++) {
            var src = y * rowBytes + 1;
            var dst = (h - 1 - y) * w * 4;
            if (colorType == 6) {
                Buffer.BlockCopy(raw, src, rgba, dst, w * 4);
            } else if (colorType == 2) {
                for (var x = 0; x < w; x++) {
                    rgba[dst] = raw[src];
                    rgba[dst + 1] = raw[src + 1];
                    rgba[dst + 2] = raw[src + 2];
                    rgba[dst + 3] = 255;
                    src += 3;
                    dst += 4;
                }
            } else {
                for (var x = 0; x < w; x++) {
                    int index = raw[src + x];
                    if (index >= paletteCount) {
                        return null;
                    }

                    rgba[dst] = palette[index * 3];
                    rgba[dst + 1] = palette[index * 3 + 1];
                    rgba[dst + 2] = palette[index * 3 + 2];
                    rgba[dst + 3] = index < alphaCount ? alphas[index] : (byte) 255;
                    dst += 4;
                }
            }
        }

        width = w;
        height = h;
        return rgba;
    }

    private static int Paeth(int a, int b, int c) {
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    // =====================================================================================================
    // BC7 (modo 6)
    // =====================================================================================================

    /// <summary>
    /// Comprime RGBA8 (filas de abajo arriba) a BC7 usando solo el modo 6. Los bloques de 4x4 van en filas de bloques
    /// empezando por la de abajo. Devuelve null si el ancho o el alto no son múltiplos de 4.
    /// </summary>
    public static byte[] EncodeBc7(byte[] rgba, int width, int height) {
        if (rgba == null || width < 4 || height < 4 || width % 4 != 0 || height % 4 != 0 || width > MaxSide ||
            height > MaxSide || rgba.Length != width * height * 4) {
            return null;
        }

        try {
            var blocksX = width / 4;
            var blocksY = height / 4;
            var output = new byte[blocksX * blocksY * 16];
            var pixels = new int[64];
            var work = new float[64];
            var index = new int[16];
            var at = 0;
            for (var by = 0; by < blocksY; by++) {
                for (var bx = 0; bx < blocksX; bx++) {
                    for (var i = 0; i < 16; i++) {
                        var src = ((by * 4 + (i >> 2)) * width + bx * 4 + (i & 3)) * 4;
                        pixels[i * 4] = rgba[src];
                        pixels[i * 4 + 1] = rgba[src + 1];
                        pixels[i * 4 + 2] = rgba[src + 2];
                        pixels[i * 4 + 3] = rgba[src + 3];
                    }

                    EncodeBlock(pixels, work, index, output, at);
                    at += 16;
                }
            }

            return output;
        } catch (Exception) {
            return null;
        }
    }

    private static void EncodeBlock(int[] px, float[] work, int[] idx, byte[] output, int at) {
        // Los píxeles totalmente transparentes no aportan color: toman el color medio de los visibles para no torcer el ajuste
        double sumR = 0, sumG = 0, sumB = 0;
        var visible = 0;
        var flat = true;
        for (var i = 0; i < 16; i++) {
            if (px[i * 4 + 3] != 0) {
                sumR += px[i * 4];
                sumG += px[i * 4 + 1];
                sumB += px[i * 4 + 2];
                visible++;
            }

            if (px[i * 4] != px[0] || px[i * 4 + 1] != px[1] || px[i * 4 + 2] != px[2] || px[i * 4 + 3] != px[3]) {
                flat = false;
            }
        }

        if (visible == 0) {
            // Todo transparente: alpha 0 en todo (el color no se ve)
            WriteBlock(output, at, new[] { 0, 0, 0, 0 }, new[] { 0, 0, 0, 0 }, idx, true);
            return;
        }

        var fillR = (float) (sumR / visible);
        var fillG = (float) (sumG / visible);
        var fillB = (float) (sumB / visible);
        for (var i = 0; i < 16; i++) {
            if (px[i * 4 + 3] == 0 && visible < 16) {
                px[i * 4] = (int) (fillR + 0.5f);
                px[i * 4 + 1] = (int) (fillG + 0.5f);
                px[i * 4 + 2] = (int) (fillB + 0.5f);
            }
        }

        for (var i = 0; i < 64; i++) {
            work[i] = px[i];
        }

        int[] e0, e1;
        if (flat) {
            e0 = new[] { px[0], px[1], px[2], px[3] };
            e1 = e0;
        } else {
            FitEndpoints(work, out e0, out e1);
        }

        // Cuantizar a 7 bits más el p-bit de cada extremo
        var q0 = new int[4];
        var q1 = new int[4];
        QuantizeEndpoint(e0, q0, out var p0);
        QuantizeEndpoint(e1, q1, out var p1);
        var d0 = new int[4];
        var d1 = new int[4];
        for (var c = 0; c < 4; c++) {
            d0[c] = (q0[c] << 1) | p0;
            d1[c] = (q1[c] << 1) | p1;
        }

        // El mejor índice de cada píxel
        var dir0 = d1[0] - d0[0];
        var dir1 = d1[1] - d0[1];
        var dir2 = d1[2] - d0[2];
        var dir3 = d1[3] - d0[3];
        var dd = dir0 * dir0 + dir1 * dir1 + dir2 * dir2 + dir3 * dir3;
        for (var i = 0; i < 16; i++) {
            var r = px[i * 4];
            var g = px[i * 4 + 1];
            var b = px[i * 4 + 2];
            var a = px[i * 4 + 3];
            var guess = 0;
            if (dd > 0) {
                var t = ((r - d0[0]) * dir0 + (g - d0[1]) * dir1 + (b - d0[2]) * dir2 + (a - d0[3]) * dir3) * 15f / dd;
                guess = t <= 0 ? 0 : t >= 15 ? 15 : (int) (t + 0.5f);
            }

            var best = guess;
            var bestError = int.MaxValue;
            var from = Math.Max(0, guess - 1);
            var to = Math.Min(15, guess + 1);
            for (var k = from; k <= to; k++) {
                var wgt = Weights4[k];
                var er = Interpolate(d0[0], d1[0], wgt) - r;
                var eg = Interpolate(d0[1], d1[1], wgt) - g;
                var eb = Interpolate(d0[2], d1[2], wgt) - b;
                var ea = Interpolate(d0[3], d1[3], wgt) - a;
                var error = er * er + eg * eg + eb * eb + ea * ea;
                if (error < bestError) {
                    bestError = error;
                    best = k;
                }
            }

            idx[i] = best;
        }

        // El píxel 0 es ancla (3 bits): si su índice es >= 8 se intercambian los extremos y se invierten los índices
        if (idx[0] >= 8) {
            (q0, q1) = (q1, q0);
            (p0, p1) = (p1, p0);
            for (var i = 0; i < 16; i++) {
                idx[i] = 15 - idx[i];
            }
        }

        WriteBlock(output, at, q0, q1, idx, false, p0, p1);
    }

    private static int Interpolate(int e0, int e1, int weight) => ((64 - weight) * e0 + weight * e1 + 32) >> 6;

    /// <summary>Ajusta los dos extremos a la recta principal de los colores (media y eje principal por potencias).</summary>
    private static void FitEndpoints(float[] p, out int[] e0, out int[] e1) {
        var mean = new float[4];
        var min = new float[] { 255, 255, 255, 255 };
        var max = new float[4];
        for (var i = 0; i < 16; i++) {
            for (var c = 0; c < 4; c++) {
                var v = p[i * 4 + c];
                mean[c] += v;
                if (v < min[c]) {
                    min[c] = v;
                }

                if (v > max[c]) {
                    max[c] = v;
                }
            }
        }

        for (var c = 0; c < 4; c++) {
            mean[c] /= 16f;
        }

        // Covarianza 4x4 (simétrica)
        var cov = new float[16];
        for (var i = 0; i < 16; i++) {
            for (var a = 0; a < 4; a++) {
                var da = p[i * 4 + a] - mean[a];
                for (var b = a; b < 4; b++) {
                    cov[a * 4 + b] += da * (p[i * 4 + b] - mean[b]);
                }
            }
        }

        for (var a = 0; a < 4; a++) {
            for (var b = 0; b < a; b++) {
                cov[a * 4 + b] = cov[b * 4 + a];
            }
        }

        // Eje inicial: la caja de colores; luego unas vueltas de potencias
        var axis = new float[4];
        for (var c = 0; c < 4; c++) {
            axis[c] = max[c] - min[c];
        }

        for (var iteration = 0; iteration < 4; iteration++) {
            var next = new float[4];
            var norm = 0f;
            for (var a = 0; a < 4; a++) {
                for (var b = 0; b < 4; b++) {
                    next[a] += cov[a * 4 + b] * axis[b];
                }

                norm += next[a] * next[a];
            }

            if (norm < 1e-12f) {
                break;
            }

            norm = (float) Math.Sqrt(norm);
            for (var a = 0; a < 4; a++) {
                axis[a] = next[a] / norm;
            }
        }

        var length = (float) Math.Sqrt(axis[0] * axis[0] + axis[1] * axis[1] + axis[2] * axis[2] + axis[3] * axis[3]);
        if (length < 1e-6f) {
            for (var c = 0; c < 4; c++) {
                axis[c] = 1f;
            }

            length = 2f;
        }

        for (var c = 0; c < 4; c++) {
            axis[c] /= length;
        }

        var tMin = float.MaxValue;
        var tMax = float.MinValue;
        for (var i = 0; i < 16; i++) {
            var t = 0f;
            for (var c = 0; c < 4; c++) {
                t += (p[i * 4 + c] - mean[c]) * axis[c];
            }

            if (t < tMin) {
                tMin = t;
            }

            if (t > tMax) {
                tMax = t;
            }
        }

        e0 = new int[4];
        e1 = new int[4];
        for (var c = 0; c < 4; c++) {
            e0[c] = ClampByte(mean[c] + axis[c] * tMin);
            e1[c] = ClampByte(mean[c] + axis[c] * tMax);
        }
    }

    private static int ClampByte(float v) => v <= 0 ? 0 : v >= 255 ? 255 : (int) (v + 0.5f);

    /// <summary>Cuantiza un extremo de 8 bits a 7 bits más un p-bit común, el que deje menos error.</summary>
    private static void QuantizeEndpoint(int[] value, int[] q, out int pbit) {
        var bestError = int.MaxValue;
        pbit = 0;
        var candidate = new int[4];
        for (var p = 0; p < 2; p++) {
            var error = 0;
            for (var c = 0; c < 4; c++) {
                var v = (value[c] - p + 1) >> 1;
                v = v < 0 ? 0 : v > 127 ? 127 : v;
                candidate[c] = v;
                var diff = ((v << 1) | p) - value[c];
                error += diff * diff;
            }

            if (error < bestError) {
                bestError = error;
                pbit = p;
                Array.Copy(candidate, q, 4);
            }
        }
    }

    private static void WriteBlock(byte[] output, int at, int[] q0, int[] q1, int[] idx, bool zero, int p0 = 0, int p1 = 0) {
        ulong lo = 0, hi = 0;
        var bit = 0;

        void Put(ulong value, int count) {
            if (bit < 64) {
                lo |= value << bit;
                if (bit + count > 64) {
                    hi |= value >> (64 - bit);
                }
            } else {
                hi |= value << (bit - 64);
            }

            bit += count;
        }

        Put(0x40, 7); // modo 6: seis ceros y un uno
        for (var c = 0; c < 4; c++) {
            Put((ulong) q0[c], 7);
            Put((ulong) q1[c], 7);
        }

        Put((ulong) p0, 1);
        Put((ulong) p1, 1);
        for (var i = 0; i < 16; i++) {
            Put(zero ? 0UL : (ulong) idx[i], i == 0 ? 3 : 4);
        }

        for (var i = 0; i < 8; i++) {
            output[at + i] = (byte) (lo >> (8 * i));
            output[at + 8 + i] = (byte) (hi >> (8 * i));
        }
    }

    /// <summary>
    /// Decodifica un bloque BC7 de modo 6 (solo para las pruebas) a 16 píxeles RGBA (64 bytes, el primero en memoria primero).
    /// Devuelve false si el bloque no es de modo 6. <paramref name="anchor"/> es el índice del píxel 0.
    /// </summary>
    internal static bool DecodeBc7Mode6Block(byte[] data, int at, byte[] rgba16, out int anchor) {
        anchor = 0;
        ulong lo = 0, hi = 0;
        for (var i = 0; i < 8; i++) {
            lo |= (ulong) data[at + i] << (8 * i);
            hi |= (ulong) data[at + 8 + i] << (8 * i);
        }

        var bit = 0;

        int Take(int count) {
            ulong value;
            if (bit < 64) {
                value = lo >> bit;
                if (bit + count > 64) {
                    value |= hi << (64 - bit);
                }
            } else {
                value = hi >> (bit - 64);
            }

            bit += count;
            return (int) (value & ((1UL << count) - 1));
        }

        if (Take(7) != 0x40) {
            return false;
        }

        var e = new int[8];
        for (var c = 0; c < 4; c++) {
            e[c] = Take(7);
            e[4 + c] = Take(7);
        }

        var p0 = Take(1);
        var p1 = Take(1);
        for (var c = 0; c < 4; c++) {
            e[c] = (e[c] << 1) | p0;
            e[4 + c] = (e[4 + c] << 1) | p1;
        }

        for (var i = 0; i < 16; i++) {
            var index = Take(i == 0 ? 3 : 4);
            if (i == 0) {
                anchor = index;
            }

            for (var c = 0; c < 4; c++) {
                rgba16[i * 4 + c] = (byte) Interpolate(e[c], e[4 + c], Weights4[index]);
            }
        }

        return true;
    }
}
