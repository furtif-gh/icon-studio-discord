using System.Buffers.Binary;
using System.IO.Compression;

namespace IconStudio.Core.Imaging;

/// <summary>
/// Encodeur PNG minimal et sans dépendance (RGBA 8 bits, ou RGB si l'image est opaque).
/// Choisit pour chaque ligne le filtre PNG qui compresse le mieux, puis applique Deflate au niveau maximal.
/// </summary>
public static class PngEncoder
{
    private static readonly byte[] Signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly uint[] CrcTable = BuildCrcTable();

    public static byte[] Encode(RgbaImage image)
    {
        bool opaque = image.IsFullyOpaque();
        int channels = opaque ? 3 : 4;
        int w = image.Width, h = image.Height;
        int rowBytes = w * channels;

        // Données brutes (sans filtre) ligne par ligne.
        var raw = new byte[rowBytes * h];
        byte[] p = image.Pixels;
        for (int i = 0, j = 0, k = 0; i < w * h; i++, j += 4)
        {
            raw[k++] = p[j]; raw[k++] = p[j + 1]; raw[k++] = p[j + 2];
            if (!opaque) raw[k++] = p[j + 3];
        }

        // Filtrage adaptatif (heuristique « somme minimale des valeurs absolues »).
        var filtered = new byte[(rowBytes + 1) * h];
        var candidate = new byte[rowBytes];
        var best = new byte[rowBytes];
        for (int y = 0; y < h; y++)
        {
            long bestScore = long.MaxValue;
            byte bestType = 0;
            for (byte type = 0; type <= 4; type++)
            {
                long score = ApplyFilter(type, raw, y, rowBytes, channels, candidate);
                if (score < bestScore)
                {
                    bestScore = score; bestType = type;
                    Buffer.BlockCopy(candidate, 0, best, 0, rowBytes);
                }
            }
            int o = y * (rowBytes + 1);
            filtered[o] = bestType;
            Buffer.BlockCopy(best, 0, filtered, o + 1, rowBytes);
        }

        byte[] compressed;
        using (var ms = new MemoryStream())
        {
            using (var z = new ZLibStream(ms, CompressionLevel.SmallestSize, leaveOpen: true))
                z.Write(filtered, 0, filtered.Length);
            compressed = ms.ToArray();
        }

        using var output = new MemoryStream(compressed.Length + 64);
        output.Write(Signature);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0), w);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), h);
        ihdr[8] = 8;                       // 8 bits par canal
        ihdr[9] = (byte)(opaque ? 2 : 6);  // 2 = RGB, 6 = RGBA
        ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0; // compression, filtre, non entrelacé
        WriteChunk(output, "IHDR", ihdr);
        WriteChunk(output, "sRGB", [0]);   // espace colorimétrique standard (rendu perceptuel)
        WriteChunk(output, "IDAT", compressed);
        WriteChunk(output, "IEND", []);
        return output.ToArray();
    }

    private static long ApplyFilter(byte type, byte[] raw, int y, int rowBytes, int bpp, byte[] dst)
    {
        int row = y * rowBytes;
        int prev = row - rowBytes;
        bool hasPrev = y > 0;
        long score = 0;
        for (int i = 0; i < rowBytes; i++)
        {
            int x = raw[row + i];
            int a = i >= bpp ? raw[row + i - bpp] : 0;
            int b = hasPrev ? raw[prev + i] : 0;
            int c = hasPrev && i >= bpp ? raw[prev + i - bpp] : 0;
            int v = type switch
            {
                0 => x,
                1 => x - a,
                2 => x - b,
                3 => x - ((a + b) >> 1),
                _ => x - Paeth(a, b, c),
            };
            byte r = (byte)v;
            dst[i] = r;
            score += r < 128 ? r : 256 - r; // valeur absolue signée
        }
        return score;
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc) return a;
        return pb <= pc ? b : c;
    }

    private static void WriteChunk(Stream s, string type, byte[] data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        s.Write(len);
        byte[] typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes);
        s.Write(data);
        uint crc = UpdateCrc(0xFFFFFFFFu, typeBytes);
        crc = UpdateCrc(crc, data) ^ 0xFFFFFFFFu;
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        s.Write(crcBytes);
    }

    private static uint UpdateCrc(uint crc, byte[] data)
    {
        foreach (byte b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }
}
