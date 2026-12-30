using System.Runtime.CompilerServices;

namespace ImpTrax.TinyAsr.Net;

public sealed class TinyAsrProcessor : IDisposable, IAsyncDisposable
{
    private readonly ModelLease model;
    private readonly string language;
    private readonly uint beam;
    private readonly bool lowCpu;
    private readonly SemaphoreSlim gate = new(1, 1);

    internal TinyAsrProcessor(ModelLease model, string language, uint beam, bool lowCpu)
    {
        this.model = model;
        this.language = language;
        this.beam = beam;
        this.lowCpu = lowCpu;
    }

    public IAsyncEnumerable<Segment> ProcessAsync(float[] samples, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(samples);
        return ProcessAsync(samples.AsMemory(), cancellationToken);
    }

    public IAsyncEnumerable<Segment> ProcessAsync(ReadOnlyMemory<float> samples, CancellationToken cancellationToken = default) =>
        ProcessAsync(Audio.Chunks(samples), cancellationToken);

    public IAsyncEnumerable<Segment> ProcessAsync(Stream wav, CancellationToken cancellationToken = default) =>
        ProcessAsync(Audio.Wav(wav), cancellationToken);

    public async IAsyncEnumerable<Segment> ProcessAsync(IAsyncEnumerable<ReadOnlyMemory<float>> samples,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(samples);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(model.IsClosed, this);
            if (lowCpu)
            {
                // Only the session API has a low-CPU option.
                await using var session = new StreamingSession(new SessionHandle(model, language, beam, true));
                await foreach (var chunk in samples.WithCancellation(cancellationToken).ConfigureAwait(false))
                    await foreach (var item in session.PushAsync(chunk, cancellationToken).ConfigureAwait(false))
                        if (item is CommittedWords { Words.Count: > 0 } commit) yield return Results.Segment(commit.Words);
                await foreach (var item in session.FinishAsync(cancellationToken).ConfigureAwait(false))
                    if (item is CommittedWords { Words.Count: > 0 } commit) yield return Results.Segment(commit.Words);
                yield break;
            }

            using var file = new FileHandle(model, language, beam);
            await foreach (var chunk in samples.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                for (int offset = 0; offset < chunk.Length; offset += Audio.ChunkSize)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var part = chunk.Slice(offset, Math.Min(Audio.ChunkSize, chunk.Length - offset));
                    Audio.Validate(part.Span);
                    Native.Push(file, part.Span);
                    foreach (var segment in Drain(file, cancellationToken)) yield return segment;
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            Native.FileFinish(file);
            foreach (var segment in Drain(file, cancellationToken)) yield return segment;
        }
        finally
        {
            gate.Release();
        }
    }

    private static IEnumerable<Segment> Drain(FileHandle file, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pointer = Native.FileNext(file);
            if (pointer == 0) yield break;
            var words = Results.FileWords(Native.Text(pointer));
            if (words.Count > 0) yield return Results.Segment(words);
        }
    }

    public void Dispose() => model.Dispose();
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}

public sealed class StreamingSession : IDisposable, IAsyncDisposable
{
    private readonly SessionHandle handle;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object sync = new();
    private bool finished;

    internal StreamingSession(SessionHandle handle) => this.handle = handle;

    public IAsyncEnumerable<TranscriptEvent> PushAsync(ReadOnlyMemory<float> samples, CancellationToken cancellationToken = default) =>
        Run(samples, false, cancellationToken);

    public IAsyncEnumerable<TranscriptEvent> FinishAsync(CancellationToken cancellationToken = default) =>
        Run(default, true, cancellationToken);

    private async IAsyncEnumerable<TranscriptEvent> Run(ReadOnlyMemory<float> samples, bool finish,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = Math.Min(samples.Length, Audio.ChunkSize);
                string json;
                lock (sync)
                {
                    ObjectDisposedException.ThrowIf(handle.IsClosed, this);
                    if (finished) throw new InvalidOperationException("The session has finished.");
                    if (finish)
                    {
                        finished = true;
                        json = Native.Text(Native.SessionFinish(handle));
                    }
                    else
                    {
                        Audio.Validate(samples.Span[..count]);
                        json = Native.Push(handle, samples.Span[..count]);
                    }
                }
                foreach (var item in Results.Events(json)) yield return item;
                samples = samples[count..];
                if (!samples.IsEmpty) await Task.Yield();
            } while (!samples.IsEmpty);
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose()
    {
        lock (sync) handle.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
