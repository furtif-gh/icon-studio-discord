using System.Windows;
using System.Windows.Threading;
using IconStudio.App.Services;

namespace IconStudio.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // Thème Fluent qui suit automatiquement le mode clair/sombre de Windows.
        ThemeMode = ThemeMode.System;

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Error("Erreur fatale", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Tâche en arrière-plan", args.Exception);
            args.SetObserved();
        };

        base.OnStartup(e);
        var window = new MainWindow(e.Args.Length > 0 ? e.Args[0] : null);
        MainWindow = window;
        window.Show();
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Erreur inattendue", e.Exception);
        MessageBox.Show(
            "Une erreur inattendue s'est produite. L'application continue de fonctionner.\n\n" +
            $"Détail enregistré dans le journal :\n{Log.FilePath}",
            "Icon Studio", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
