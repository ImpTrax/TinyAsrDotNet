namespace ImpTrax.TinyAsr.Net;

public sealed class TinyAsrFactory : IDisposable
{
    private readonly object sync = new();
    private readonly Dictionary<int, ModelHandle> models = [];
    private Func<ModelHandle>? load;
    private ModelHandle? initial;

    private TinyAsrFactory(Func<ModelHandle> load)
    {
        this.load = load;
        initial = load();
        try
        {
            var languages = new string[Native.Count(initial)];
            for (uint i = 0; i < languages.Length; i++)
                languages[i] = Native.Text(Native.Language(initial, i));
            Languages = Array.AsReadOnly(languages);
        }
        catch
        {
            initial.Dispose();
            throw;
        }
    }

    public IReadOnlyList<string> Languages { get; }

    public static TinyAsrFactory FromPath(string modelPath, string vadPath, string? cacheDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(vadPath);
        var model = ModelCache.Resolve(modelPath, cacheDirectory);
        var vad = ModelCache.Resolve(vadPath, cacheDirectory);
        return new(() => Native.Load(model, vad));
    }

    public static TinyAsrFactory FromBytes(ReadOnlySpan<byte> model, ReadOnlySpan<byte> vad)
    {
        var asr = ModelCache.Unpack(model);
        var silero = ModelCache.Unpack(vad);
        return new(() => Native.Load(asr, silero));
    }

    public TinyAsrBuilder CreateBuilder()
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(load is null, this);
            return new(this);
        }
    }

    public StreamingSession CreateStreamingSession(string language, int threads = 1, int beamSize = 4, bool lowCpu = false)
    {
        var code = TinyAsrBuilder.ValidateLanguage(language, Languages);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(threads);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(beamSize);
        using var lease = Acquire(threads);
        return new(new SessionHandle(lease, code, (uint)beamSize, lowCpu));
    }

    internal ModelLease Acquire(int threads)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(load is null, this);
            if (!models.TryGetValue(threads, out var model))
            {
                model = initial ?? load();
                initial = null;
                Native.SetThreads(model, (uint)threads);
                models.Add(threads, model);
            }
            return new(model);
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            load = null;
            initial?.Dispose();
            foreach (var model in models.Values) model.Dispose();
            models.Clear();
        }
    }
}

public sealed class TinyAsrBuilder
{
    private readonly TinyAsrFactory factory;
    private int threads = 1;
    private int beam = 4;
    private bool lowCpu;
    private string? Language { get; set; }

    internal TinyAsrBuilder(TinyAsrFactory factory) => this.factory = factory;

    public TinyAsrBuilder WithLanguage(string language)
    {
        Language = ValidateLanguage(language, factory.Languages);
        return this;
    }

    internal static string ValidateLanguage(string language, IReadOnlyList<string> languages)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(language);
        var code = language.Trim().Replace('_', '-');
        var match = languages.FirstOrDefault(l => l.Replace('_', '-').Equals(code, StringComparison.OrdinalIgnoreCase))
            ?? languages.FirstOrDefault(l => l.Split('-', '_')[0].Equals(code, StringComparison.OrdinalIgnoreCase));
        return match ?? throw new ArgumentException($"Select one language from {string.Join(", ", languages)}.", nameof(language));
    }

    public TinyAsrBuilder WithThreads(int threads)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(threads);
        this.threads = threads;
        return this;
    }

    public TinyAsrBuilder WithBeamSize(int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        beam = size;
        return this;
    }

    public TinyAsrBuilder WithLowCpu(bool enabled = true)
    {
        lowCpu = enabled;
        return this;
    }

    public TinyAsrProcessor Build()
    {
        if (Language is null) throw new InvalidOperationException("Select one language with WithLanguage before building.");
        return new(factory.Acquire(threads), Language, (uint)beam, lowCpu);
    }
}
