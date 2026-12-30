using System.Text;
using System.Text.Json;

namespace ImpTrax.TinyAsr.Net;

public sealed record Word(string Text, TimeSpan Start, TimeSpan End, bool Join = false);
public sealed record Segment(string Text, TimeSpan Start, TimeSpan End, IReadOnlyList<Word> Words);
public abstract record TranscriptEvent;
public sealed record PartialTranscript(string Open, string Tail) : TranscriptEvent;
public sealed record CommittedWords(IReadOnlyList<Word> Words) : TranscriptEvent
{
    public string Text => Results.Text(Words);
}
public sealed record EndOfTurn(TimeSpan At, float Probability) : TranscriptEvent;

internal static class Results
{
    internal static string Text(IReadOnlyList<Word> words)
    {
        var text = new StringBuilder();
        foreach (var word in words)
        {
            if (text.Length > 0 && !word.Join) text.Append(' ');
            text.Append(word.Text);
        }
        return text.ToString();
    }

    internal static Segment Segment(IReadOnlyList<Word> words) =>
        new(Text(words), words[0].Start, words[^1].End, words);

    private static TimeSpan Time(JsonElement value, string name) =>
        TimeSpan.FromSeconds(value.GetProperty(name).GetDouble());

    private static IReadOnlyList<Word> Words(JsonElement array)
    {
        var words = new Word[array.GetArrayLength()];
        int index = 0;
        foreach (var word in array.EnumerateArray())
        {
            words[index++] = new(word.GetProperty("text").GetString()!,
                Time(word, "start"), Time(word, "end"),
                word.TryGetProperty("join", out var join) && join.GetBoolean());
        }
        return Array.AsReadOnly(words);
    }

    internal static IReadOnlyList<Word> FileWords(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return Words(doc.RootElement);
    }

    internal static List<TranscriptEvent> Events(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var events = new List<TranscriptEvent>();
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            events.Add(item.GetProperty("type").GetString() switch
            {
                "partial" => new PartialTranscript(Text(Words(item.GetProperty("open"))), Text(Words(item.GetProperty("tail")))),
                "commit" => new CommittedWords(Words(item.GetProperty("words"))),
                "eou" => new EndOfTurn(Time(item, "at"), item.GetProperty("p").GetSingle()),
                _ => throw new TinyAsrException("Unexpected tinyASR event.")
            });
        }
        return events;
    }
}
