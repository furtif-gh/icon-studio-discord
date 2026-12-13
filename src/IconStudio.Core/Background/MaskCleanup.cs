namespace IconStudio.Core.Background;

/// <summary>Nettoyage des masques : retire les petites îles parasites (bruit, poussières).</summary>
public static class MaskCleanup
{
    /// <summary>
    /// Met à zéro l'alpha des composantes connexes (alpha &gt; 0,5) plus petites que <paramref name="minArea"/>
    /// pixels, ainsi que leur halo semi-transparent immédiat.
    /// </summary>
    public static void RemoveSmallIslands(float[] alpha, int w, int h, int minArea, CancellationToken ct = default)
    {
        if (minArea <= 1) return;
        int n = w * h;
        var label = new int[n]; // 0 = non visité
        var stack = new int[n];
        var members = new List<int>();
        int current = 0;

        for (int s = 0; s < n; s++)
        {
            if (label[s] != 0 || alpha[s] <= 0.5f) continue;
            if ((++current & 0x3FF) == 0) ct.ThrowIfCancellationRequested();
            members.Clear();
            int top = 0;
            stack[top++] = s;
            label[s] = current;
            bool small = true;
            while (top > 0)
            {
                int i = stack[--top];
                if (small) members.Add(i);
                if (small && members.Count >= minArea) { small = false; members.Clear(); }
                int x = i % w, y = i / w;
                for (int dy = -1; dy <= 1; dy++)
                {
                    int ny = y + dy;
                    if (ny < 0 || ny >= h) continue;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx;
                        if (nx < 0 || nx >= w) continue;
                        int k = ny * w + nx;
                        if (label[k] != 0 || alpha[k] <= 0.5f) continue;
                        label[k] = current;
                        stack[top++] = k;
                    }
                }
            }
            if (!small) continue;
            foreach (int i in members)
            {
                alpha[i] = 0f;
                // Efface aussi le halo semi-transparent voisin.
                int x = i % w, y = i / w;
                for (int ny = Math.Max(0, y - 1); ny <= Math.Min(h - 1, y + 1); ny++)
                    for (int nx = Math.Max(0, x - 1); nx <= Math.Min(w - 1, x + 1); nx++)
                    {
                        int k = ny * w + nx;
                        if (alpha[k] <= 0.5f) alpha[k] = 0f;
                    }
            }
        }
    }
}
