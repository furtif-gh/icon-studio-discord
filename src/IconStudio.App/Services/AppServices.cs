using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace IconStudio.App.Services;

/// <summary>Emplacements des fichiers de l'application (réglages, journal) : %LOCALAPPDATA%\IconStudio.</summary>
public static class AppPaths
{
    public static string DataDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IconStudio");
}

/// <summary>Journal local, limité en taille (rotation à 512 Ko). Rien n'est envoyé sur Internet.</summary>
public static class Log
{
    private const long MaxBytes = 512 * 1024;
    private static readonly object Gate = new();

    public static string FilePath { get; } = Path.Combine(AppPaths.DataDirectory, "journal.log");

    public static void Info(string message) => Write("INFO", message, null);
    public static void Warn(string message, Exception? ex = null) => Write("ATTENTION", message, ex);
    public static void Error(string message, Exception? ex) => Write("ERREUR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.DataDirectory);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > MaxBytes)
                    File.Move(FilePath, Path.Combine(AppPaths.DataDirectory, "journal.ancien.log"), overwrite: true);
                var sb = new StringBuilder();
                sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append(" [").Append(level).Append("] ").AppendLine(message);
                if (ex is not null) sb.AppendLine(ex.ToString());
                File.AppendAllText(FilePath, sb.ToString(), Encoding.UTF8);
            }
        }
        catch (IOException) { /* le journal ne doit jamais faire planter l'application */ }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Dossier « Téléchargements » de l'utilisateur (même s'il a été déplacé sur un autre disque).</summary>
public static class KnownFolders
{
    private static readonly Guid DownloadsId = new("374DE290-123F-4565-9164-39C4925E467B");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

    public static string GetDownloadsPath()
    {
        Guid id = DownloadsId;
        if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out IntPtr ptr) == 0 && ptr != IntPtr.Zero)
        {
            try
            {
                string? path = Marshal.PtrToStringUni(ptr);
                if (!string.IsNullOrWhiteSpace(path)) return path;
            }
            finally
            {
                Marshal.FreeCoTaskMem(ptr);
            }
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }
}

/// <summary>Derniers réglages choisis, retrouvés au prochain lancement.</summary>
public sealed class AppSettings
{
    public string PresetId { get; set; } = "server";
    public string Background { get; set; } = "Auto";
    public bool RemoveEnclosed { get; set; }
    public bool Enhance { get; set; } = true;
    public bool PixelArt { get; set; }
    public int Margin { get; set; } = 8;
    public bool Transparent { get; set; } = true;
    public string FillColor { get; set; } = "#5865F2";

    private static string FilePath => Path.Combine(AppPaths.DataDirectory, "reglages.json");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new AppSettings();
            var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
            loaded.Margin = Math.Clamp(loaded.Margin, 0, 30);
            loaded.PresetId ??= "server";
            loaded.Background ??= "Auto";
            loaded.FillColor ??= "#5865F2";
            return loaded;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warn("Réglages illisibles : valeurs par défaut utilisées.", ex);
            return new AppSettings();
        }
    }

    /// <summary>Enregistrement atomique (fichier temporaire puis remplacement).</summary>
    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDirectory);
            string temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, JsonOptions), Encoding.UTF8);
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Impossible d'enregistrer les réglages.", ex);
        }
    }
}
