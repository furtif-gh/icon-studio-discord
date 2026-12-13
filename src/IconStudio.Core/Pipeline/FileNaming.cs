using System.Globalization;
using System.Text;

namespace IconStudio.Core.Pipeline;

/// <summary>Noms de fichiers sûrs et uniques pour les icônes enregistrées.</summary>
public static class FileNaming
{
    private const int MaxBaseLength = 40;

    /// <summary>
    /// Base de nom propre à partir du nom d'origine : lettres (accents compris), chiffres,
    /// espaces, « - » et « _ » uniquement. Jamais vide.
    /// </summary>
    public static string SanitizeBaseName(string? originalName)
    {
        // On isole le nom quel que soit le séparateur (\\ ou /), même hors de Windows.
        string name = originalName ?? string.Empty;
        int slash = Math.Max(name.LastIndexOf('\\'), name.LastIndexOf('/'));
        if (slash >= 0) name = name[(slash + 1)..];
        name = Path.GetFileNameWithoutExtension(name);
        var sb = new StringBuilder(name.Length);
        foreach (char ch in name.Normalize(NormalizationForm.FormC))
        {
            if (char.IsLetterOrDigit(ch) || ch == '-' || ch == '_') sb.Append(ch);
            else if (char.IsWhiteSpace(ch) || ch == '.') sb.Append(' ');
        }
        string clean = string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (clean.Length > MaxBaseLength) clean = clean[..MaxBaseLength].TrimEnd();
        clean = clean.Trim(' ', '-', '_');
        if (clean.Length == 0) clean = "image";
        // Noms réservés par Windows (CON, PRN, AUX, NUL, COM1…).
        string upper = clean.ToUpperInvariant();
        if (upper is "CON" or "PRN" or "AUX" or "NUL" ||
            (upper.Length == 4 && (upper.StartsWith("COM", StringComparison.Ordinal) || upper.StartsWith("LPT", StringComparison.Ordinal)) && char.IsDigit(upper[3])))
            clean = "_" + clean;
        return clean;
    }

    /// <summary>Nom de fichier final : « base_suffixe.png ».</summary>
    public static string BuildFileName(string? originalName, IconPreset preset)
        => $"{SanitizeBaseName(originalName)}_{preset.FileSuffix}.png";

    /// <summary>Chemin libre dans le dossier : ajoute « (2) », « (3) »… si le fichier existe déjà.</summary>
    public static string GetUniquePath(string directory, string fileName, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        string candidate = Path.Combine(directory, fileName);
        if (!exists(candidate)) return candidate;
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        for (int i = 2; i < 10_000; i++)
        {
            candidate = Path.Combine(directory, string.Create(CultureInfo.InvariantCulture, $"{stem} ({i}){ext}"));
            if (!exists(candidate)) return candidate;
        }
        throw new IconStudioException("Impossible de trouver un nom de fichier libre dans le dossier Téléchargements.");
    }

    /// <summary>
    /// Écriture atomique : fichier temporaire dans le même dossier puis renommage.
    /// Un fichier existant n'est jamais écrasé. Renvoie le chemin réellement utilisé.
    /// </summary>
    public static string WriteNewFileAtomically(string directory, string fileName, byte[] content)
    {
        Directory.CreateDirectory(directory);
        string temp = Path.Combine(directory, $".{Guid.NewGuid():N}.tmp");
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                fs.Write(content);

            // Plusieurs essais au cas où un autre fichier du même nom apparaîtrait entre-temps.
            for (int attempt = 0; attempt < 5; attempt++)
            {
                string target = GetUniquePath(directory, fileName);
                try
                {
                    File.Move(temp, target, overwrite: false);
                    return target;
                }
                catch (IOException) when (File.Exists(target))
                {
                    // Nom pris entre-temps : on recommence.
                }
            }
            throw new IconStudioException("Impossible d'enregistrer le fichier : le nom est déjà utilisé.");
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
