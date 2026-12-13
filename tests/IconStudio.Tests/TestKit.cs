using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using IconStudio.Core.Imaging;

namespace IconStudio.Tests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class TestAttribute : Attribute;

public sealed class AssertException(string message) : Exception(message);

/// <summary>Mini-cadre de test : découvre les méthodes [Test] et les exécute.</summary>
public static class TestRunner
{
    public static int RunAll()
    {
        var tests = Assembly.GetExecutingAssembly().GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(m => m.GetCustomAttribute<TestAttribute>() is not null)
            .OrderBy(m => m.DeclaringType!.Name).ThenBy(m => m.Name)
            .ToList();
        int failed = 0;
        var total = Stopwatch.StartNew();
        foreach (var m in tests)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                m.Invoke(null, null);
                Console.WriteLine($"  OK    {m.DeclaringType!.Name}.{m.Name} ({sw.ElapsedMilliseconds} ms)");
            }
            catch (TargetInvocationException ex)
            {
                failed++;
                Console.WriteLine($"  ÉCHEC {m.DeclaringType!.Name}.{m.Name} : {ex.InnerException?.GetType().Name} : {ex.InnerException?.Message}");
            }
        }
        Console.WriteLine();
        Console.WriteLine($"{tests.Count - failed}/{tests.Count} tests réussis en {total.ElapsedMilliseconds} ms.");
        return failed == 0 ? 0 : 1;
    }
}

public static class Assert
{
    public static void True(bool condition, string message)
    {
        if (!condition) throw new AssertException(message);
    }

    public static void Equal<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new AssertException($"{what} : attendu {expected}, obtenu {actual}");
    }

    public static void Near(double expected, double actual, double tolerance, string what)
    {
        if (Math.Abs(expected - actual) > tolerance)
            throw new AssertException($"{what} : attendu {expected} ± {tolerance}, obtenu {actual}");
    }

    public static TException Throws<TException>(Action action, string what) where TException : Exception
    {
        try { action(); }
        catch (TException ex) { return ex; }
        catch (Exception ex) { throw new AssertException($"{what} : exception {typeof(TException).Name} attendue, obtenu {ex.GetType().Name}"); }
        throw new AssertException($"{what} : exception {typeof(TException).Name} attendue, aucune levée");
    }
}

/// <summary>Fabrique d'images synthétiques et décodeur PNG de contrôle.</summary>
public static class Img
{
    public static RgbaImage Solid(int w, int h, byte r, byte g, byte b, byte a = 255)
    {
        var img = new RgbaImage(w, h);
        for (int i = 0; i < w * h; i++)
        {
            img.Pixels[i * 4] = r; img.Pixels[i * 4 + 1] = g; img.Pixels[i * 4 + 2] = b; img.Pixels[i * 4 + 3] = a;
        }
        return img;
    }

    /// <summary>Disque (ou anneau si innerRadius &gt; 0) anticrénelé de couleur fg sur fond bg.</summary>
    public static RgbaImage Disc(int size, (byte r, byte g, byte b) fg, (byte r, byte g, byte b) bg,
        double radius, double innerRadius = 0, double cx = double.NaN, double cy = double.NaN)
    {
        if (double.IsNaN(cx)) cx = size / 2.0;
        if (double.IsNaN(cy)) cy = size / 2.0;
        var img = new RgbaImage(size, size);
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            // Couverture par suréchantillonnage 4×4.
            int inside = 0;
            for (int sy = 0; sy < 4; sy++)
            for (int sx = 0; sx < 4; sx++)
            {
                double px = x + (sx + 0.5) / 4 - cx, py = y + (sy + 0.5) / 4 - cy;
                double d = Math.Sqrt(px * px + py * py);
                if (d <= radius && d >= innerRadius) inside++;
            }
            double c = inside / 16.0;
            int j = (y * size + x) * 4;
            img.Pixels[j] = (byte)Math.Round(fg.r * c + bg.r * (1 - c));
            img.Pixels[j + 1] = (byte)Math.Round(fg.g * c + bg.g * (1 - c));
            img.Pixels[j + 2] = (byte)Math.Round(fg.b * c + bg.b * (1 - c));
            img.Pixels[j + 3] = 255;
        }
        return img;
    }

    public static byte A(RgbaImage img, int x, int y) => img.Pixels[(y * img.Width + x) * 4 + 3];
    public static (byte r, byte g, byte b, byte a) Px(RgbaImage img, int x, int y)
    {
        int j = (y * img.Width + x) * 4;
        return (img.Pixels[j], img.Pixels[j + 1], img.Pixels[j + 2], img.Pixels[j + 3]);
    }

    /// <summary>Décodeur PNG minimal (8 bits RGB/RGBA non entrelacé) avec vérification des CRC.</summary>
    public static RgbaImage DecodePng(byte[] png)
    {
        byte[] sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        Assert.True(png.AsSpan(0, 8).SequenceEqual(sig), "signature PNG");
        int pos = 8, w = 0, h = 0, colorType = 0;
        var idat = new MemoryStream();
        bool end = false;
        while (!end)
        {
            int len = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(pos));
            string type = System.Text.Encoding.ASCII.GetString(png, pos + 4, 4);
            byte[] data = png.AsSpan(pos + 8, len).ToArray();
            uint crc = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(pos + 8 + len));
            Assert.Equal(Crc(png.AsSpan(pos + 4, 4 + len)), crc, $"CRC du bloc {type}");
            switch (type)
            {
                case "IHDR":
                    w = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data);
                    h = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(4));
                    Assert.Equal((byte)8, data[8], "profondeur");
                    colorType = data[9];
                    break;
                case "IDAT": idat.Write(data); break;
                case "IEND": end = true; break;
            }
            pos += 12 + len;
        }
        int ch = colorType == 6 ? 4 : 3;
        idat.Position = 0;
        using var z = new ZLibStream(idat, CompressionMode.Decompress);
        var raw = new MemoryStream();
        z.CopyTo(raw);
        byte[] f = raw.ToArray();
        int rb = w * ch;
        Assert.Equal((rb + 1) * h, f.Length, "taille décompressée");
        var cur = new byte[rb]; var prev = new byte[rb];
        var img = new RgbaImage(w, h);
        for (int y = 0; y < h; y++)
        {
            int type = f[y * (rb + 1)];
            for (int i = 0; i < rb; i++)
            {
                int x = f[y * (rb + 1) + 1 + i];
                int a = i >= ch ? cur[i - ch] : 0, b = prev[i], c = i >= ch ? prev[i - ch] : 0;
                int pred = type switch
                {
                    0 => 0, 1 => a, 2 => b, 3 => (a + b) >> 1,
                    4 => Paeth(a, b, c),
                    _ => throw new AssertException("filtre inconnu"),
                };
                cur[i] = (byte)(x + pred);
            }
            for (int xx = 0; xx < w; xx++)
            {
                int j = (y * w + xx) * 4;
                img.Pixels[j] = cur[xx * ch]; img.Pixels[j + 1] = cur[xx * ch + 1]; img.Pixels[j + 2] = cur[xx * ch + 2];
                img.Pixels[j + 3] = ch == 4 ? cur[xx * ch + 3] : (byte)255;
            }
            (prev, cur) = (cur, prev);
        }
        return img;

        static int Paeth(int a, int b, int c)
        {
            int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }
    }

    private static uint Crc(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
        }
        return crc ^ 0xFFFFFFFF;
    }
}
