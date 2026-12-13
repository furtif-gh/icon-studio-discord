using IconStudio.Core.Imaging;

namespace IconStudio.Core.Ai;

/// <summary>
/// Applique un modèle de super-résolution par tuiles qui se chevauchent : la mémoire
/// utilisée reste faible et constante, quelle que soit la taille de l'image.
/// </summary>
public sealed class TiledUpscaler
{
    private readonly IUpscaleModel _model;
    private readonly int _tile;
    private readonly int _overlap;

    public TiledUpscaler(IUpscaleModel model, int tileSize = 192, int overlap = 16)
    {
        if (tileSize < 16) throw new ArgumentOutOfRangeException(nameof(tileSize));
        if (overlap < 0) throw new ArgumentOutOfRangeException(nameof(overlap));
        _model = model;
        _tile = tileSize;
        _overlap = overlap;
    }

    public int Scale => _model.Scale;

    /// <summary>Agrandit trois plans (couleurs droites 0..1). Renvoie trois plans ×Scale.</summary>
    public float[][] Upscale(float[][] rgb, int w, int h, IProgress<double>? progress, CancellationToken ct)
    {
        if (rgb.Length != 3) throw new ArgumentException("Trois plans attendus.", nameof(rgb));
        int s = _model.Scale;
        int ow = w * s, oh = h * s;
        float[][] output = [new float[ow * oh], new float[ow * oh], new float[ow * oh]];

        int tilesX = (w + _tile - 1) / _tile, tilesY = (h + _tile - 1) / _tile;
        int total = tilesX * tilesY, done = 0;

        for (int ty = 0; ty < tilesY; ty++)
        {
            for (int tx = 0; tx < tilesX; tx++)
            {
                ct.ThrowIfCancellationRequested();
                int x0 = tx * _tile, y0 = ty * _tile;
                int x1 = Math.Min(w, x0 + _tile), y1 = Math.Min(h, y0 + _tile);
                int px0 = Math.Max(0, x0 - _overlap), py0 = Math.Max(0, y0 - _overlap);
                int px1 = Math.Min(w, x1 + _overlap), py1 = Math.Min(h, y1 + _overlap);
                int pw = px1 - px0, ph = py1 - py0;

                // Extraction de la tuile (avec marge) au format NCHW.
                var input = new float[3 * pw * ph];
                for (int c = 0; c < 3; c++)
                    for (int y = 0; y < ph; y++)
                        Array.Copy(rgb[c], (py0 + y) * w + px0, input, c * pw * ph + y * pw, pw);

                float[] result = _model.Upscale(input, pw, ph, ct);
                int rw = pw * s, rh = ph * s;
                if (result.Length < 3 * rw * rh)
                    throw new IconStudioException("Le modèle d'amélioration a renvoyé un résultat inattendu.");

                // On ne garde que le centre de la tuile (la marge sert de contexte au modèle).
                int ix = (x0 - px0) * s, iy = (y0 - py0) * s;
                int cw = (x1 - x0) * s, ch = (y1 - y0) * s;
                for (int c = 0; c < 3; c++)
                {
                    float[] dst = output[c];
                    int plane = c * rw * rh;
                    for (int y = 0; y < ch; y++)
                    {
                        int srcIdx = plane + (iy + y) * rw + ix;
                        int dstIdx = (y0 * s + y) * ow + x0 * s;
                        for (int x = 0; x < cw; x++)
                            dst[dstIdx + x] = Math.Clamp(result[srcIdx + x], 0f, 1f);
                    }
                }
                progress?.Report(++done / (double)total);
            }
        }
        return output;
    }
}
