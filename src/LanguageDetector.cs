namespace ImpTrax.TinyAsr.Net;

public sealed record LanguageDetection(string Language, float Probability);

public sealed class LanguageDetector : IDisposable, IAsyncDisposable
{
    private readonly LidHandle model;
    private LanguageDetector(LidHandle model) => this.model = model;

    public static LanguageDetector FromPath(string path, string? cacheDirectory = null) =>
        new(Native.LoadLid(File.ReadAllBytes(ModelCache.Resolve(path, cacheDirectory))));

    public static LanguageDetector FromBytes(ReadOnlySpan<byte> model) =>
        new(Native.LoadLid(ModelCache.Unpack(model)));

    public Task<LanguageDetection?> DetectAsync(ReadOnlyMemory<float> samples,
        IEnumerable<string>? candidateLanguages = null, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(model.IsClosed, this);
        cancellationToken.ThrowIfCancellationRequested();
        var codes = candidateLanguages?.ToArray();
        if (codes is not null && codes.Any(code => string.IsNullOrWhiteSpace(code) || code.Contains(',') || code.Contains('\0')))
            throw new ArgumentException("Supply one code per candidate.", nameof(candidateLanguages));
        var candidates = codes is null ? null : string.Join(',', codes);
        var audio = samples[..Math.Min(samples.Length, 30 * 16000)];
        Audio.Validate(audio.Span);
        return audio.IsEmpty ? Task.FromResult<LanguageDetection?>(null)
            : Task.Run(() => Native.Detect(model, audio.Span, candidates), cancellationToken);
    }

    public void Dispose() => model.Dispose();

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
