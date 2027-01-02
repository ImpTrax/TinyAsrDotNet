using ImpTrax.TinyAsr.Net;
using Xunit;

public sealed class IntegrationTests
{
    private static string PathFor(string name) => Path.Combine(Environment.GetEnvironmentVariable("TINYASR_MODELS")!, name);

    public sealed class ModelsAttribute : FactAttribute
    {
        public ModelsAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TINYASR_MODELS")))
                Skip = "Set TINYASR_MODELS to the model and WAV directory.";
        }
    }

    private static TinyAsrFactory Factory(string pack) =>
        TinyAsrFactory.FromPath(PathFor(pack + ".tzf.gz"), PathFor("silero_vad.onnx.gz"));

    [Models]
    public Task English() => Transcribe("en-ru-uk", "en");

    [Models]
    public async Task EnglishVariantsUseTheNewModel()
    {
        using var factory = Factory("en");
        Assert.Equal(ModelCatalog.Get("en").Languages, factory.Languages);
        Assert.Equal("en-US", TinyAsrBuilder.ValidateLanguage("en", factory.Languages));
        foreach (var language in factory.Languages)
            await Transcribe(factory, language, "en");
    }

    [Models]
    public Task Urdu() => Transcribe("hi-mr-ur", "ur");

    private static async Task Transcribe(string pack, string language)
    {
        using var factory = Factory(pack);
        await Transcribe(factory, language, language);
    }

    private static async Task Transcribe(TinyAsrFactory factory, string language, string fixture)
    {
        Assert.Contains(language, factory.Languages);
        using var processor = factory.CreateBuilder().WithLanguage(language).WithBeamSize(4).WithThreads(2).Build();
        using var wav = File.OpenRead(PathFor(fixture + ".wav"));
        var words = new List<Word>();
        await foreach (var segment in processor.ProcessAsync(wav))
        {
            Assert.False(string.IsNullOrWhiteSpace(segment.Text));
            Assert.Equal(segment.Words[0].Start, segment.Start);
            Assert.Equal(segment.Words[^1].End, segment.End);
            words.AddRange(segment.Words);
        }
        Assert.NotEmpty(words);
        var last = TimeSpan.Zero;
        foreach (var word in words)
        {
            Assert.True(word.Start >= last && word.End >= word.Start);
            last = word.End;
        }
    }

    [Models]
    public async Task StreamingProducesPartialBeforeFinalWords()
    {
        using var factory = Factory("hi-mr-ur");
        await using var session = factory.CreateStreamingSession("ur");
        using var audio = File.OpenRead(PathFor("ur.wav"));
        var events = new List<TranscriptEvent>();
        await foreach (var chunk in Audio.Wav(audio))
            await foreach (var item in session.PushAsync(chunk)) events.Add(item);
        await foreach (var item in session.FinishAsync()) events.Add(item);
        var partial = events.FindIndex(e => e is PartialTranscript p && (p.Open.Length + p.Tail.Length > 0));
        var commit = events.FindIndex(e => e is CommittedWords { Words.Count: > 0 });
        Assert.True(partial >= 0 && partial < commit);
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in session.PushAsync(new float[1])) { }
        });
    }

    [Models]
    public async Task SilenceAndUnsupportedLanguage()
    {
        using var factory = Factory("en-ru-uk");
        Assert.Throws<ArgumentException>(() => factory.CreateBuilder().WithLanguage("ur"));
        using var processor = factory.CreateBuilder().WithLanguage("en").Build();
        await foreach (var segment in processor.ProcessAsync(new float[48000]))
            Assert.Empty(segment.Text);
    }

    [Models]
    public async Task DetectionChoosesAmongCandidates()
    {
        using var detector = LanguageDetector.FromPath(PathFor("tinylid.bin.gz"));
        using var wav = File.OpenRead(PathFor("ur.wav"));
        var samples = new List<float>();
        await foreach (var chunk in Audio.Wav(wav)) samples.AddRange(chunk.ToArray());
        var result = await detector.DetectAsync(samples.ToArray(), ["en", "ur"]);
        Assert.NotNull(result);
        Assert.Equal("ur", result.Language);
        Assert.InRange(result.Probability, 0f, 1f);
    }

    [Models]
    public async Task ProcessorsKeepModelsAliveAndRunConcurrently()
    {
        using var factory = TinyAsrFactory.FromBytes(File.ReadAllBytes(PathFor("en-ru-uk.tzf.gz")),
            File.ReadAllBytes(PathFor("silero_vad.onnx.gz")));
        var builder = factory.CreateBuilder().WithLanguage("en").WithThreads(2);
        using var a = builder.Build();
        using var b = builder.Build();
        factory.Dispose();
        async Task<string> Run(TinyAsrProcessor processor)
        {
            using var wav = File.OpenRead(PathFor("en.wav"));
            var text = new List<string>();
            await foreach (var segment in processor.ProcessAsync(wav)) text.Add(segment.Text);
            return string.Join(" ", text);
        }
        var results = await Task.WhenAll(Task.Run(() => Run(a)), Task.Run(() => Run(b)));
        Assert.NotEmpty(results[0]);
        Assert.Equal(results[0], results[1]);
        a.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => Run(a));
    }

    [Models]
    public async Task ActiveTranscriptionSurvivesDisposal()
    {
        using var factory = Factory("en-ru-uk");
        using var processor = factory.CreateBuilder().WithLanguage("en").Build();
        using var wave = File.OpenRead(PathFor("en.wav"));
        async IAsyncEnumerable<ReadOnlyMemory<float>> Input()
        {
            await foreach (var chunk in WavReader.ReadAsync(wave))
            {
                processor.Dispose();
                factory.Dispose();
                yield return chunk;
            }
        }

        var words = new List<Word>();
        await foreach (var segment in processor.ProcessAsync(Input())) words.AddRange(segment.Words);
        Assert.NotEmpty(words);
    }

    [Models]
    public async Task CancellationStopsBetweenChunksAndAllowsReuse()
    {
        using var factory = Factory("en-ru-uk");
        using var processor = factory.CreateBuilder().WithLanguage("en").WithLowCpu().Build();
        using var cancel = new CancellationTokenSource();
        async IAsyncEnumerable<ReadOnlyMemory<float>> Input()
        {
            yield return new float[8000];
            await Task.Yield();
            cancel.Cancel();
            yield return new float[8000];
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in processor.ProcessAsync(Input(), cancel.Token)) { }
        });
        using var wav = File.OpenRead(PathFor("en.wav"));
        var segments = new List<Segment>();
        await foreach (var segment in processor.ProcessAsync(wav)) segments.Add(segment);
        Assert.NotEmpty(segments);
    }

    [Models]
    public void NativeVersionAndErrorMessage()
    {
        Assert.Equal(1u, TinyAsrVersion.Abi);
        Assert.Equal(11u, TinyAsrVersion.Engine);
        Assert.Equal("1aeee83863b9fd795a8b994965d379735dfdab67", TinyAsrVersion.UpstreamCommit);
        var error = Assert.Throws<TinyAsrException>(() => TinyAsrFactory.FromBytes("bad"u8, "bad"u8));
        Assert.Contains("model file", error.Message);
    }
}
