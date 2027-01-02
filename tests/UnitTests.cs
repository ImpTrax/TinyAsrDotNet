using System.IO.Compression;
using System.Text;
using ImpTrax.TinyAsr.Net;
using Xunit;

public sealed class UnitTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 2)]
    [InlineData(3, 1)]
    [InlineData(3, 2)]
    public async Task WavReadsSamplesAndSkipsPaddedChunks(int format, int channels)
    {
        using var wave = Wav(format, channels);
        var result = new List<float>();
        await foreach (var chunk in Audio.Wav(wave)) result.AddRange(chunk.ToArray());
        Assert.Equal(new[] { channels == 1 ? -1f : -0.25f, 0.5f }, result);
    }

    [Fact]
    public async Task WavRejectsOtherRatesAndTruncatedInput()
    {
        using var wave = Wav(1, 1, 44100);
        var error = await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var _ in Audio.Wav(wave)) { }
        });
        Assert.Contains("16 kHz", error.Message);
        using var truncated = Wav(3, 2);
        truncated.SetLength(truncated.Length - 1);
        await Assert.ThrowsAsync<EndOfStreamException>(async () =>
        {
            await foreach (var _ in Audio.Wav(truncated)) { }
        });
    }

    private static MemoryStream Wav(int format, int channels, int rate = 16000)
    {
        var wave = new MemoryStream();
        using var writer = new BinaryWriter(wave, Encoding.UTF8, true);
        int width = format == 1 ? 2 : 4;
        int frame = width * channels;
        writer.Write("RIFF"u8);
        writer.Write(46 + 2 * frame);
        writer.Write("WAVEJUNK"u8);
        writer.Write(1);
        writer.Write((short)0);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)format);
        writer.Write((short)channels);
        writer.Write(rate);
        writer.Write(rate * frame);
        writer.Write((short)frame);
        writer.Write((short)(width * 8));
        writer.Write("data"u8);
        writer.Write(2 * frame);
        void Sample(float value)
        {
            if (format == 1) writer.Write((short)(value * 32768));
            else writer.Write(value);
        }
        Sample(-1);
        if (channels == 2) Sample(0.5f);
        Sample(0.5f);
        if (channels == 2) Sample(0.5f);
        wave.Position = 0;
        return wave;
    }

    [Fact]
    public void BuilderRequiresOneSupportedLanguageAndPositiveOptions()
    {
        var builder = new TinyAsrBuilder(null!);
        Assert.Throws<InvalidOperationException>(() => builder.Build());
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.WithThreads(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.WithBeamSize(-1));
        Assert.Equal("ur", TinyAsrBuilder.ValidateLanguage("UR", ["hi", "ur"]));
        Assert.Throws<ArgumentException>(() => TinyAsrBuilder.ValidateLanguage("ur,en", ["ur", "en"]));
        Assert.Throws<ArgumentException>(() => TinyAsrBuilder.ValidateLanguage("en", ["ur"]));
        Assert.Throws<ArgumentOutOfRangeException>(() => Audio.Validate([float.NaN]));
        Assert.Throws<ArgumentOutOfRangeException>(() => Audio.Validate([1.01f]));
    }

    [Fact]
    public void CatalogHasUniquePacksAndRealLanguageCodes()
    {
        Assert.Equal(39, ModelCatalog.Packs.Count);
        Assert.Equal(39, ModelCatalog.Packs.Select(p => p.FileName).Distinct().Count());
        Assert.All(ModelCatalog.Packs, pack =>
        {
            Assert.Equal(32, Convert.FromHexString(pack.Sha256).Length);
            Assert.True(pack.Size > 0);
            Assert.NotEmpty(pack.Languages);
        });
        Assert.Contains("ur", ModelCatalog.Get("hi-mr-ur").Languages);
        Assert.Equal(new[] { "en-US", "en-CA", "en-GB", "en-AU" }, ModelCatalog.Get("en").Languages);
        Assert.Contains("en", ModelCatalog.Get("en-ru-uk.tzf.gz").Languages);
        Assert.Contains("no-Bokmål", ModelCatalog.Get("nl-sv-no-da-is-af").Languages);
        Assert.Throws<ArgumentException>(() => ModelCatalog.Get("../invalid"));
    }

    [Fact]
    public async Task GzipCacheIsAtomicAndContentAddressed()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "pack.tzf.gz");
            using (var gzip = new GZipStream(File.Create(path), CompressionMode.Compress))
                gzip.Write("text"u8);
            var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
                Task.Run(() => ModelCache.Resolve(path, directory.FullName))));
            Assert.Single(results.Distinct());
            Assert.Equal("text", File.ReadAllText(results[0]));
            Assert.Equal("text", Encoding.UTF8.GetString(ModelCache.Unpack(File.ReadAllBytes(path))));
            File.WriteAllText(path, "broken");
            Assert.Throws<InvalidDataException>(() => ModelCache.Resolve(path, directory.FullName));
            Assert.Empty(directory.GetFiles("*.tmp"));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void MissingPathIsReportedBeforeLoadingNativeCode()
    {
        var path = Path.GetFullPath("missing.tzf.gz");
        var error = Assert.Throws<FileNotFoundException>(() => TinyAsrFactory.FromPath(path, "vad"));
        Assert.Contains(path, error.Message);
    }

    [Fact]
    public void UnicodeAndJoinedTokensArePreserved()
    {
        var words = Results.FileWords("""[{"text":"你","start":0,"end":0.1},{"text":"好","start":0.1,"end":0.2,"join":true}]""");
        Assert.Equal("你好", Results.Segment(words).Text);
    }
}
