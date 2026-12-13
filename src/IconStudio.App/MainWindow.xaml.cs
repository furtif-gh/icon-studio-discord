using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using IconStudio.Ai;
using IconStudio.App.Services;
using IconStudio.Core;
using IconStudio.Core.Imaging;
using IconStudio.Core.Pipeline;
using Microsoft.Win32;

namespace IconStudio.App;

public partial class MainWindow : Window
{
    private readonly OnnxSegmentationModel? _segmenter;
    private readonly OnnxUpscaleModel? _upscaler;
    private readonly IconEngine _engine;
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _debounce;
    private readonly bool _uiReady;

    private IconProject? _project;
    private CancellationTokenSource? _renderCts;
    private CancellationTokenSource? _saveCts;
    private int _renderVersion;
    private int _busyCount;
    private bool _saving;
    private string? _lastSavedPath;

    public MainWindow(string? startupFile)
    {
        InitializeComponent();

        // Les modèles ne sont chargés en mémoire qu'à leur première utilisation (démarrage instantané).
        (_segmenter, _upscaler) = ModelCatalog.Load(System.IO.Path.Combine(AppContext.BaseDirectory, "models"));
        _engine = new IconEngine(_segmenter, _upscaler);

        _debounce = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(150) };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop(); // minuterie à un seul coup : rien ne tourne au repos
            _ = RefreshAsync();
        };

        _settings = AppSettings.Load();
        PresetBox.ItemsSource = IconPresets.All;
        ApplySettingsToUi();
        _uiReady = true;
        UpdateControlStates();

        if (!_engine.CanSegment || !_engine.CanUpscale)
            NoteText.Text = "Modules d'IA absents : la suppression des fonds unis et le redimensionnement fonctionnent, " +
                            "mais pas le détourage IA ni l'amélioration IA. Réinstallez l'application pour les récupérer.";

        Closing += OnClosing;
        if (startupFile is not null)
            Loaded += async (_, _) => await LoadFileAsync(startupFile);
    }

    // ------------------------------------------------------------------ Réglages <-> interface

    private void ApplySettingsToUi()
    {
        PresetBox.SelectedItem = IconPresets.FromId(_settings.PresetId);
        BackgroundBox.SelectedItem = BackgroundBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => (string)i.Tag == _settings.Background) ?? BackgroundBox.Items[0];
        EnclosedBox.IsChecked = _settings.RemoveEnclosed;
        EnhanceBox.IsChecked = _settings.Enhance;
        PixelArtBox.IsChecked = _settings.PixelArt;
        MarginSlider.Value = _settings.Margin;
        MarginText.Text = $"{_settings.Margin} %";
        TransparentBox.IsChecked = _settings.Transparent;
        ColorBox.Text = Rgb.TryParseHex(_settings.FillColor, out var c) ? c.ToString() : "#5865F2";
        UpdateSwatch();
    }

    private void SaveSettingsFromUi()
    {
        IconSettings s = CurrentSettings();
        _settings.PresetId = s.Preset.Id;
        _settings.Background = s.Background.ToString();
        _settings.RemoveEnclosed = s.RemoveEnclosed;
        _settings.Enhance = s.Enhance;
        _settings.PixelArt = s.PixelArt;
        _settings.Margin = s.MarginPercent;
        _settings.Transparent = TransparentBox.IsChecked == true;
        _settings.FillColor = Rgb.TryParseHex(ColorBox.Text, out var c) ? c.ToString() : "#5865F2";
        _settings.Save();
    }

    private IconSettings CurrentSettings()
    {
        var preset = PresetBox.SelectedItem as IconPreset ?? IconPresets.ServerIcon;
        string tag = (BackgroundBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "Auto";
        Rgb? fill = null;
        if (TransparentBox.IsChecked != true)
            fill = Rgb.TryParseHex(ColorBox.Text, out var c) ? c : new Rgb(0x58, 0x65, 0xF2);
        return new IconSettings
        {
            Preset = preset,
            Background = Enum.TryParse(tag, out BackgroundMode mode) ? mode : BackgroundMode.Auto,
            RemoveEnclosed = EnclosedBox.IsChecked == true,
            Enhance = EnhanceBox.IsChecked == true,
            PixelArt = PixelArtBox.IsChecked == true,
            MarginPercent = (int)Math.Round(MarginSlider.Value),
            FillColor = fill,
        };
    }

    private void UpdateControlStates()
    {
        IconSettings s = CurrentSettings();
        EnclosedBox.IsEnabled = s.Background is BackgroundMode.Auto or BackgroundMode.SolidColor;
        EnhanceBox.IsEnabled = !s.PixelArt;
        ColorPanel.IsEnabled = TransparentBox.IsChecked != true;
        SaveAllButton.IsEnabled = _project is not null && !_saving;
        CommandManager.InvalidateRequerySuggested();
        ApplyPreviewShape(s.Preset);
    }

    private void UpdateSwatch()
    {
        if (Rgb.TryParseHex(ColorBox.Text, out var c))
        {
            var brush = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B));
            brush.Freeze();
            ColorSwatch.Background = brush;
            ColorBox.ClearValue(Control.BorderBrushProperty);
        }
        else
        {
            ColorBox.BorderBrush = Brushes.IndianRed;
        }
    }

    // ------------------------------------------------------------------ Événements des réglages

    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;
        UpdateControlStates();
        ScheduleRefresh();
    }

    private void Margin_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_uiReady) return;
        MarginText.Text = $"{(int)Math.Round(e.NewValue)} %";
        ScheduleRefresh();
    }

    private void Color_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_uiReady) return;
        UpdateSwatch();
        if (Rgb.TryParseHex(ColorBox.Text, out _)) ScheduleRefresh();
    }

    private void ScheduleRefresh()
    {
        if (_project is null) return;
        _debounce.Stop();
        _debounce.Start();
    }

    // ------------------------------------------------------------------ Ouverture d'images

    private async void Open_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choisir une image",
            Filter = "Images|" + string.Join(";", ImageLoader.Extensions.Select(x => "*" + x)) + "|Tous les fichiers|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) == true)
            await LoadFileAsync(dialog.FileName);
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
            await LoadFileAsync(files[0]);
    }

    private async void Paste_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        try
        {
            var (file, encoded, decoded) = ImageLoader.ReadClipboard();
            if (file is not null) { await LoadFileAsync(file); return; }
            if (encoded is not null) { await LoadAsync(() => ImageLoader.Decode(encoded), "image collée"); return; }
            if (decoded is not null)
            {
                RgbaImage image = decoded;
                await LoadAsync(() => image, "image collée");
                return;
            }
            ShowError("Le presse-papiers ne contient pas d'image.");
        }
        catch (IconStudioException ex)
        {
            ShowError(ex.Message);
        }
    }

    private Task LoadFileAsync(string path) => LoadAsync(() => ImageLoader.LoadFile(path), System.IO.Path.GetFileName(path));

    private async Task LoadAsync(Func<RgbaImage> loader, string name)
    {
        _renderCts?.Cancel();
        BeginBusy("Ouverture de l'image…");
        try
        {
            RgbaImage image = await Task.Run(loader);
            _project = new IconProject(image, name, _engine);
            Title = $"{name} – Icon Studio pour Discord";
            DropHint.Visibility = Visibility.Collapsed;
            SaveStatus.Text = "";
            ShowFolderButton.Visibility = Visibility.Collapsed;
            UpdateControlStates();
        }
        catch (IconStudioException ex)
        {
            ShowError(ex.Message);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OutOfMemoryException)
        {
            Log.Error("Ouverture d'image", ex);
            ShowError("Impossible d'ouvrir cette image. Elle est peut-être endommagée ou trop grande.");
            return;
        }
        finally
        {
            EndBusy();
        }
        await RefreshAsync();
    }

    // ------------------------------------------------------------------ Calcul de l'aperçu

    private async Task RefreshAsync()
    {
        if (_project is null) return;
        _renderCts?.Cancel();
        var cts = new CancellationTokenSource();
        _renderCts = cts;
        int version = ++_renderVersion;
        IconProject project = _project;
        IconSettings settings = CurrentSettings();
        var progress = new Progress<ProgressInfo>(p => { if (version == _renderVersion) UpdateBusy(p); });

        var watch = Stopwatch.StartNew();
        bool busyShown = false;
        // Le voile « Traitement… » n'apparaît que si le calcul dure : pas de clignotement pour les réglages rapides.
        _ = Task.Delay(250, cts.Token).ContinueWith(_ =>
        {
            if (version == _renderVersion && !cts.IsCancellationRequested) { busyShown = true; BeginBusy("Traitement…"); }
        }, CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.FromCurrentSynchronizationContext());

        try
        {
            IconResult result = await Task.Run(() => project.Build(settings, progress, cts.Token), cts.Token);
            if (version != _renderVersion) return;
            ShowResult(result);
        }
        catch (OperationCanceledException)
        {
            // Un nouveau calcul a remplacé celui-ci, ou l'utilisateur a annulé.
        }
        catch (IconStudioException ex)
        {
            if (version == _renderVersion) ShowError(ex.Message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Error("Calcul de l'icône", ex);
            if (version == _renderVersion)
                ShowError($"Une erreur inattendue s'est produite. Détail dans le journal : {Log.FilePath}");
        }
        catch (OutOfMemoryException ex)
        {
            Log.Error("Mémoire insuffisante", ex);
            if (version == _renderVersion) ShowError("Mémoire insuffisante. Fermez d'autres programmes ou utilisez une image plus petite.");
        }
        finally
        {
            cts.Cancel(); // arrête la minuterie d'affichage du voile si elle n'a pas encore agi
            if (busyShown) EndBusy();
            if (ReferenceEquals(_renderCts, cts)) _renderCts = null;
            cts.Dispose();
            // Après un calcul lourd, on rend la mémoire de travail au système.
            if (watch.ElapsedMilliseconds > 400) GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
        }
    }

    private void ShowResult(IconResult result)
    {
        BitmapSource bmp = ImageLoader.ToBitmapSource(result.Image);
        ResultImage.Source = bmp;
        foreach (var img in new[] { DarkLarge, DarkSmall, DarkTiny, LightLarge, LightSmall, LightTiny })
            img.Source = bmp;
        NoteText.Text = result.Note;
        NoteText.ClearValue(TextBlock.ForegroundProperty);
    }

    /// <summary>Discord affiche les icônes de serveur et les avatars dans un cercle ; emojis et stickers restent carrés.</summary>
    private void ApplyPreviewShape(IconPreset preset)
    {
        foreach (var img in new[] { DarkLarge, DarkSmall, DarkTiny, LightLarge, LightSmall, LightTiny })
        {
            if (preset.Round)
            {
                var clip = new EllipseGeometry(new Rect(0, 0, img.Width, img.Height));
                clip.Freeze();
                img.Clip = clip;
            }
            else
            {
                img.Clip = null;
            }
        }
    }

    // ------------------------------------------------------------------ Enregistrement

    private void Save_CanExecute(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = _project is not null && !_saving;

    private async void Save_Executed(object sender, ExecutedRoutedEventArgs e) => await SaveAsync([CurrentSettings().Preset]);

    private async void SaveAll_Click(object sender, RoutedEventArgs e) => await SaveAsync(IconPresets.All);

    private async Task SaveAsync(IReadOnlyList<IconPreset> presets)
    {
        if (_project is null || _saving) return;
        _saving = true;
        UpdateControlStates();
        var cts = new CancellationTokenSource();
        _saveCts = cts;
        IconProject project = _project;
        IconSettings baseSettings = CurrentSettings();
        var progress = new Progress<ProgressInfo>(UpdateBusy);
        BeginBusy("Enregistrement…");
        try
        {
            string downloads = KnownFolders.GetDownloadsPath();
            List<string> saved = await Task.Run(() =>
            {
                var paths = new List<string>();
                foreach (IconPreset preset in presets)
                {
                    IconResult r = project.Build(baseSettings with { Preset = preset }, progress, cts.Token);
                    byte[] png = PngEncoder.Encode(r.Image);
                    if (png.Length > preset.MaxBytes)
                        throw new IconStudioException(
                            $"L'icône « {preset.Label} » pèse {png.Length / 1024} Ko, au-delà de la limite Discord de {preset.MaxBytes / 1024} Ko.");
                    cts.Token.ThrowIfCancellationRequested();
                    paths.Add(FileNaming.WriteNewFileAtomically(downloads, FileNaming.BuildFileName(project.SourceName, preset), png));
                }
                return paths;
            }, cts.Token);

            _lastSavedPath = saved[^1];
            SaveStatus.ClearValue(TextBlock.ForegroundProperty);
            SaveStatus.Text = saved.Count == 1
                ? $"✔ Enregistré dans Téléchargements :\n{System.IO.Path.GetFileName(saved[0])}"
                : $"✔ {saved.Count} icônes enregistrées dans Téléchargements.";
            ShowFolderButton.Visibility = Visibility.Visible;
            Log.Info($"Icône(s) enregistrée(s) : {string.Join(", ", saved)}");
        }
        catch (OperationCanceledException)
        {
            SaveStatus.Text = "Enregistrement annulé.";
        }
        catch (IconStudioException ex)
        {
            ShowSaveError(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Enregistrement", ex);
            ShowSaveError("Impossible d'écrire dans le dossier Téléchargements (disque plein ou droits insuffisants).");
        }
        finally
        {
            EndBusy();
            _saving = false;
            if (ReferenceEquals(_saveCts, cts)) _saveCts = null;
            cts.Dispose();
            UpdateControlStates();
        }
    }

    private void ShowFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_lastSavedPath is not null && File.Exists(_lastSavedPath))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_lastSavedPath}\"") { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{KnownFolders.GetDownloadsPath()}\"") { UseShellExecute = true });
        }
        catch (Win32Exception ex)
        {
            Log.Warn("Ouverture de l'explorateur", ex);
        }
    }

    // ------------------------------------------------------------------ État « occupé » et messages

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _renderCts?.Cancel();
        _saveCts?.Cancel();
    }

    private void BeginBusy(string text)
    {
        _busyCount++;
        BusyText.Text = text;
        BusyProgress.IsIndeterminate = true;
        BusyOverlay.Visibility = Visibility.Visible;
    }

    private void UpdateBusy(ProgressInfo p)
    {
        if (_busyCount == 0) return;
        BusyText.Text = p.Message;
        if (p.Fraction is double f)
        {
            BusyProgress.IsIndeterminate = false;
            BusyProgress.Value = Math.Clamp(f, 0, 1) * 100;
        }
        else
        {
            BusyProgress.IsIndeterminate = true;
        }
    }

    private void EndBusy()
    {
        _busyCount = Math.Max(0, _busyCount - 1);
        if (_busyCount == 0)
        {
            BusyOverlay.Visibility = Visibility.Collapsed;
            BusyProgress.IsIndeterminate = false; // une animation masquée ne doit pas tourner
        }
    }

    private void ShowError(string message)
    {
        NoteText.Text = "⚠ " + message;
        NoteText.Foreground = Brushes.IndianRed;
    }

    private void ShowSaveError(string message)
    {
        SaveStatus.Text = "⚠ " + message;
        SaveStatus.Foreground = Brushes.IndianRed;
    }

    // ------------------------------------------------------------------ Fermeture

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        _debounce.Stop();
        _renderCts?.Cancel();
        _saveCts?.Cancel();
        SaveSettingsFromUi();
        _segmenter?.Dispose();
        _upscaler?.Dispose();
    }
}
