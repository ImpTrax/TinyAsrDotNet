using System.Text;
using ImpTrax.TinyAsr.Net;

Console.OutputEncoding = Encoding.UTF8;
if (args.Length is < 3 or > 4 || (args.Length == 4 && args[3] != "--stream"))
{
    Console.Error.WriteLine("Usage: ConsoleSample PACK LANGUAGE FILE.wav [--stream]");
    return 1;
}

using var wav = File.OpenRead(args[2]);
var pack = await ModelDownloader.DownloadAsync(args[0]);
var vad = await ModelDownloader.DownloadAsync("silero_vad");
using var factory = TinyAsrFactory.FromPath(pack, vad);
if (args.Length == 3)
{
    await using var processor = factory.CreateBuilder().WithLanguage(args[1]).WithThreads(4).WithBeamSize(4).Build();
    await foreach (var segment in processor.ProcessAsync(wav))
        Console.WriteLine($"{segment.Start} - {segment.End}  {segment.Text}");
}
else
{
    await using var session = factory.CreateStreamingSession(args[1], threads: 4);
    await foreach (var chunk in WavReader.ReadAsync(wav))
    {
        await foreach (var item in session.PushAsync(chunk)) Show(item);
        await Task.Delay(TimeSpan.FromSeconds(chunk.Length / 16000d));
    }
    await foreach (var item in session.FinishAsync()) Show(item);
}
return 0;

static void Show(TranscriptEvent item)
{
    switch (item)
    {
        case PartialTranscript partial:
            Console.WriteLine($"Partial  {partial.Open} {partial.Tail}");
            break;
        case CommittedWords committed:
            Console.WriteLine($"Final    {committed.Text}");
            break;
        case EndOfTurn turn:
            Console.WriteLine($"Turn     {turn.At}  {turn.Probability:P0}");
            break;
    }
}
