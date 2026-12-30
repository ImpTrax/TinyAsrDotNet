# ImpTrax.TinyAsr.Net

An unofficial community .NET binding to [dkaraush’s tinyasr](https://github.com/dkaraush/tinyasr), using [Telegram Messenger’s models](https://huggingface.co/TelegramMessenger/TinyASR). This project is independent of Telegram and unaffiliated with it. The binding and pinned engine use [Apache 2.0](LICENSE). See [NOTICE](NOTICE).

## Install

Use .NET 8 or .NET 10. Once the preview is published on NuGet.org, run these commands in your application project.

```sh
dotnet add package ImpTrax.TinyAsr.Net --version 0.1.0-preview.1
dotnet add package ImpTrax.TinyAsr.Net.Runtime --version 0.1.0-preview.1
```

The core contains managed assemblies. The runtime contains the native engine. The CI matrix builds win-x64, linux-x64 and osx-arm64, with additional jobs for win-arm64, linux-arm64 and osx-x64. Local builds include the RIDs built into `artifacts/runtimes`. Check the runtime package for the available RIDs. Models are downloaded separately.

## Transcribe an Urdu WAV

```csharp
using ImpTrax.TinyAsr.Net;

var pack = await ModelDownloader.DownloadAsync("hi-mr-ur");
var vad = await ModelDownloader.DownloadAsync("silero_vad");
using var factory = TinyAsrFactory.FromPath(pack, vad);
await using var processor = factory.CreateBuilder()
    .WithLanguage("ur")
    .WithThreads(4)
    .WithBeamSize(4)
    .Build();

using var wav = File.OpenRead("ur.wav");
await foreach (var segment in processor.ProcessAsync(wav))
    Console.WriteLine($"{segment.Start} {segment.Text}");
```

For English, use `en-ru-uk` and `en`. Choose one code from `factory.Languages`. A segment is one decoded piece, with timed words in `segment.Words`. Times measure elapsed audio from the start. The native engine supplies no word confidence scores.

Use 16 kHz PCM16 or float32 WAV, mono or stereo. Stereo is averaged. For raw audio, pass mono float samples in [-1, 1] as a float array, read-only memory or an async sequence of memory blocks. Resample other rates before calling the library. Processing checks cancellation between blocks of at most 8,000 samples.

## Stream live audio

```csharp
using ImpTrax.TinyAsr.Net;

using var factory = TinyAsrFactory.FromPath("hi-mr-ur.tzf.gz", "silero_vad.onnx.gz");
await using var session = factory.CreateStreamingSession("ur");
using var wav = File.OpenRead("ur.wav");
await foreach (var chunk in WavReader.ReadAsync(wav))
    await foreach (var item in session.PushAsync(chunk))
        if (item is PartialTranscript partial)
            Console.WriteLine($"{partial.Open} {partial.Tail}");
        else if (item is CommittedWords commit)
            Console.WriteLine(commit.Text);

await foreach (var item in session.FinishAsync())
    if (item is CommittedWords final)
        Console.WriteLine(final.Text);
```

For a microphone, feed each captured block to `PushAsync` and consume the events before sending the next block. Replace the previous partial with the new open and tail text. Append committed words once. `EndOfTurn` gives the pause time and probability when the model has an end-of-turn head. Call `FinishAsync` once to flush the session.

```sh
dotnet run --project samples -- hi-mr-ur ur ur.wav --stream
dotnet run --project samples -- en-ru-uk en en.wav
```

## Detection and caching

```csharp
using var detector = LanguageDetector.FromPath(await ModelDownloader.DownloadAsync("tinylid"));
var result = await detector.DetectAsync(samples, ["en", "ur"]);
if (result is not null)
    Console.WriteLine($"{result.Language} {result.Probability:P0}");
```

TinyLid uses the first 30 seconds and returns null when it finds no speech or recognizes none of the candidates. The recognizer always requires an explicit language.

`FromPath` accepts compressed or plain files. `FromBytes` accepts the same formats in memory. The default cache is under the local application data directory in `ImpTrax/TinyAsr`. Downloads verify size and SHA-256 before atomic replacement. Gzip expansion uses a separate content-addressed file and atomic rename. Pass a directory to the downloader or a cache directory to the path loaders to override the default. The downloader accepts an `IProgress<DownloadProgress>` and cancellation token.

## Model packs

Sizes are compressed bytes. The [catalog](src/ModelCatalog.cs) records SHA-256 hashes from Hugging Face revision `0b8ad96c026b90e3d47e20fa2b3d7b0c87a68239`. Language codes come from each TZF header.

| File | Languages | Bytes |
| --- | --- | ---: |
| am.tzf.gz | am | 36730123 |
| ar.tzf.gz | ar, ar-EG, ar-Levantine, ar-Gulf, ar-IQ, ar-MA, ar-DZ, ar-TN, ar-LY, ar-SD, ar-YE, ar-MR | 31288180 |
| be.tzf.gz | be | 36771925 |
| bg-sr-hr-bs-sl-mk.tzf.gz | bg, sr, sr_latn, hr, bs, sl, mk | 36792910 |
| bn.tzf.gz | bn | 35834382 |
| el.tzf.gz | el | 35845004 |
| en-es-it-pt.tzf.gz | en, es, it, pt | 32201841 |
| en-fa.tzf.gz | en, fa | 30111631 |
| en-km.tzf.gz | en, km | 30127841 |
| en-ru-uk.tzf.gz | en, ru, uk | 33400935 |
| fa.tzf.gz | fa | 35815690 |
| fr-de.tzf.gz | fr, de | 32274593 |
| gu-bn-pa-si-or-as.tzf.gz | gu, bn, pa, si, or, as | 38290793 |
| he.tzf.gz | he | 37799563 |
| hi-mr-ur.tzf.gz | hi, hi-Deva, mr, mr-Deva, ur | 31845582 |
| hu-fi-et.tzf.gz | hu, fi, et | 37774766 |
| id-ms.tzf.gz | id, ms | 31307736 |
| ja.tzf.gz | ja, ja-Hira, ja-Kana | 38764152 |
| ka-hy.tzf.gz | ka, hy | 36813389 |
| kk-ky.tzf.gz | kk, ky | 37766858 |
| ko.tzf.gz | ko | 37771646 |
| ku.tzf.gz | ku-Kurmanji, ku-Sorani | 36787158 |
| lt-lv.tzf.gz | lt, lv | 36807639 |
| mn.tzf.gz | mn | 36715471 |
| my.tzf.gz | my | 35838550 |
| nl-sv-no-da-is-af.tzf.gz | nl, sv, no-Bokmål, no-Nynorsk, da, is, af | 38278216 |
| pl-cs-sk.tzf.gz | pl, cs, sk | 31813763 |
| ro-sq.tzf.gz | ro, sq | 36809390 |
| ta-te-kn-ml.tzf.gz | ta, te, kn, ml | 38749394 |
| tg.tzf.gz | tg | 36742394 |
| th-lo.tzf.gz | th, lo | 36804870 |
| tk.tzf.gz | tk | 36778359 |
| tr-az.tzf.gz | tr, az | 31313496 |
| tt-ba.tzf.gz | tt, ba | 37754681 |
| uz.tzf.gz | en, uz-Latn, uz-Latin-Russian, uz-Cyrl | 34192838 |
| vi.tzf.gz | vi | 36794068 |
| yue.tzf.gz | yue | 39728127 |
| zh.tzf.gz | zh-Hans, zh-Hant | 37248428 |

## Lifetimes and options

One factory can create many processors. Separate processors and sessions may run concurrently. The [Rust model](upstream/src/lib.rs) is read-only during recognition. Its [worker pool](upstream/src/par.rs) runs one parallel step at a time, falling back to the caller thread for competing steps. The factory shares a model per thread count and configures it before first use. Each processor and session serializes its own operations. Existing processors and sessions retain their models across factory disposal. Dispose them after use.

The default beam is four. A beam of one uses greedy decoding. Live partials are always greedy. `WithLowCpu()` uses a session for file transcription and emits committed words, because the file API has no low-CPU flag. Live low-CPU mode spaces out refreshes and reduces pause checks. The native desktop build uses a monotonic clock when the callback is null.

## Build and test

Install .NET 8 and 10 SDKs, PowerShell 7 and a stable Rust toolchain with the platform linker. On Windows use MSVC. Run from the repository root.

```sh
git submodule update --init
pwsh ./native/build.ps1
dotnet test tests
dotnet pack src -c Release -o artifacts/packages
dotnet pack runtime -c Release -o artifacts/packages
```

To test the locally built packages before publication, add both packages to your application with the commands above and append `--source <absolute-path-to-artifacts/packages>` to each command. For the included console sample, run the following from the repository root.

```sh
dotnet restore samples -p:UseLocalPackages=true --source ./artifacts/packages
dotnet build samples -p:UseLocalPackages=true --no-restore
```

For integration tests, set `TINYASR_MODELS` to a directory with `en-ru-uk.tzf.gz`, `hi-mr-ur.tzf.gz`, `silero_vad.onnx.gz`, `tinylid.bin.gz`, `en.wav` and `ur.wav`. The [fixture script](tests/fixtures.ps1) fetches these for CI. The unit tests run without models.

The submodule pins `c2e03f26442ab2e4b9e14c3919a85eede2f86d84`. The build copies its Rust source to an intermediate directory, changes the crate type to `cdylib` and adds two version exports before compiling with `c-api`. The DLL exposes the upstream commit, ABI 1 and engine version 10 through `TinyAsrVersion`. The resolver checks ABI and engine versions. Native UTF-8 results are copied before the next call on the same object. Error buffers receive NUL-terminated UTF-8.

To update, fetch and check out an exact commit in `upstream`. Verify its LICENSE, review both headers and the Rust FFI implementation, then update the Git submodule pointer, `native/upstream.sha`, this README, NOTICE, LICENSE and the version tests. Bump the ABI for incompatible changes and update the managed version checks. Rebuild and test each RID before packing. CI uploads artifacts only.
