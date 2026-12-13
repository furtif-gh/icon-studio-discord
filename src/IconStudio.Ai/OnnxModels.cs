using IconStudio.Core;
using IconStudio.Core.Ai;
using IconStudio.Core.Imaging;
using Microsoft.ML.OnnxRuntime;

namespace IconStudio.Ai;

/// <summary>
/// Charge un modèle ONNX à la première utilisation et le décharge après une période d'inactivité :
/// l'application ne garde pas en mémoire des dizaines de Mo inutilement.
/// </summary>
internal sealed class OnnxSessionHost : IDisposable
{
    private readonly string _path;
    private readonly TimeSpan _idleRelease;
    private readonly object _lock = new();
    private InferenceSession? _session;
    private SessionOptions? _options;
    private Timer? _releaseTimer;
    private int _users;
    private bool _disposed;

    public OnnxSessionHost(string path, TimeSpan idleRelease)
    {
        _path = path;
        _idleRelease = idleRelease;
    }

    public T Use<T>(Func<InferenceSession, T> action)
    {
        InferenceSession session;
        lock (_lock)
        {
            if (_disposed) throw new OperationCanceledException("Application en cours de fermeture.");
            _releaseTimer?.Dispose();
            _releaseTimer = null;
            session = _session ??= Create();
            _users++;
        }
        try
        {
            return action(session);
        }
        finally
        {
            lock (_lock)
            {
                _users--;
                if (_users == 0)
                {
                    if (_disposed) FreeSession(); // fermeture demandée pendant le calcul
                    else _releaseTimer = new Timer(_ => ReleaseIfIdle(), null, _idleRelease, Timeout.InfiniteTimeSpan);
                }
            }
        }
    }

    private InferenceSession Create()
    {
        var options = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            IntraOpNumThreads = Parallelism.Workers, // un cœur reste libre pour le système
            InterOpNumThreads = 1,
        };
        // Sans cela, les fils d'ONNX Runtime « tournent à vide » après chaque calcul et consomment du processeur.
        options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        options.AddSessionConfigEntry("session.inter_op.allow_spinning", "0");
        try
        {
            var session = new InferenceSession(_path, options);
            _options = options;
            return session;
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or IOException or UnauthorizedAccessException)
        {
            options.Dispose();
            throw new IconStudioException(
                $"Le modèle d'IA « {Path.GetFileName(_path)} » est illisible ou endommagé. Réinstallez l'application.", ex);
        }
    }

    private void ReleaseIfIdle()
    {
        lock (_lock)
        {
            if (_users != 0) return;
            FreeSession();
        }
    }

    private void FreeSession()
    {
        _releaseTimer?.Dispose();
        _releaseTimer = null;
        _session?.Dispose();
        _session = null;
        _options?.Dispose();
        _options = null;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            // Si un calcul est en cours, la session sera libérée à la fin de celui-ci (voir Use).
            if (_users == 0) FreeSession();
        }
    }

    /// <summary>Exécute le modèle sur un tenseur float unique ; l'annulation interrompt le calcul en cours.</summary>
    public static float[] Run(InferenceSession session, float[] input, long[] shape, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string inputName = session.InputNames[0];
        string outputName = session.OutputNames[0];
        using var runOptions = new RunOptions();
        using var inputValue = OrtValue.CreateTensorValueFromMemory(input, shape);
        using var registration = ct.Register(() => runOptions.Terminate = true);
        try
        {
            using var outputs = session.Run(runOptions, new[] { inputName }, new[] { inputValue }, new[] { outputName });
            return outputs.First().GetTensorDataAsSpan<float>().ToArray();
        }
        catch (OnnxRuntimeException) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
        catch (OnnxRuntimeException ex)
        {
            throw new IconStudioException("Le calcul de l'IA a échoué. Essayez une image plus petite ou un autre mode.", ex);
        }
    }
}

/// <summary>Modèle de détourage U²-Net / Silueta (entrée 320 × 320).</summary>
public sealed class OnnxSegmentationModel : ISegmentationModel, IDisposable
{
    private readonly OnnxSessionHost _host;
    private int _inputSize;

    public OnnxSegmentationModel(string path, TimeSpan idleRelease) => _host = new OnnxSessionHost(path, idleRelease);

    public int InputSize
    {
        get
        {
            if (_inputSize == 0)
            {
                _inputSize = _host.Use(s =>
                {
                    int[] dims = s.InputMetadata[s.InputNames[0]].Dimensions;
                    return dims.Length == 4 && dims[3] > 0 ? dims[3] : 320;
                });
            }
            return _inputSize;
        }
    }

    public float[] Predict(float[] input, CancellationToken ct)
    {
        int size = InputSize;
        return _host.Use(s => OnnxSessionHost.Run(s, input, [1, 3, size, size], ct));
    }

    public void Dispose() => _host.Dispose();
}

/// <summary>Modèle de super-résolution ×4 (Real-ESRGAN « general x4v3 », architecture compacte).</summary>
public sealed class OnnxUpscaleModel(string path, TimeSpan idleRelease) : IUpscaleModel, IDisposable
{
    private readonly OnnxSessionHost _host = new(path, idleRelease);

    public int Scale => 4;

    public float[] Upscale(float[] input, int width, int height, CancellationToken ct)
        => _host.Use(s => OnnxSessionHost.Run(s, input, [1, 3, height, width], ct));

    public void Dispose() => _host.Dispose();
}

/// <summary>Repère les modèles livrés avec l'application (dossier « models »).</summary>
public static class ModelCatalog
{
    public const string SegmentationFile = "segmentation.onnx";
    public const string UpscaleFile = "upscale-x4.onnx";

    /// <summary>Durée d'inactivité avant de libérer la mémoire d'un modèle.</summary>
    public static TimeSpan IdleRelease { get; } = TimeSpan.FromMinutes(2);

    public static (OnnxSegmentationModel? segmenter, OnnxUpscaleModel? upscaler) Load(string modelsDirectory)
    {
        string seg = Path.Combine(modelsDirectory, SegmentationFile);
        string up = Path.Combine(modelsDirectory, UpscaleFile);
        return (File.Exists(seg) ? new OnnxSegmentationModel(seg, IdleRelease) : null,
                File.Exists(up) ? new OnnxUpscaleModel(up, IdleRelease) : null);
    }
}
