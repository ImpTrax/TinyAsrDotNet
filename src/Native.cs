using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ImpTrax.TinyAsr.Net;

public sealed class TinyAsrException(string message, Exception? inner = null) : Exception(message, inner);

public static class TinyAsrVersion
{
    public static uint Abi => Native.Abi();
    public static uint Engine => Native.Version();
    public static string UpstreamCommit => Native.Text(Native.Commit());
}

internal static partial class Native
{
    private const string Library = "tinyasr";
    private const uint ExpectedAbi = 1;
    private const uint ExpectedVersion = 10;
    internal const int ErrorSize = 2048;

    static Native()
    {
        NativeLibrary.SetDllImportResolver(typeof(Native).Assembly, Resolve);
    }

    private static nint Resolve(string name, System.Reflection.Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (name != Library) return 0;
        var platform = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsLinux() ? "linux" :
            OperatingSystem.IsMacOS() ? "osx" : "";
        var arch = RuntimeInformation.ProcessArchitecture;
        if (platform == "" || arch is not (Architecture.X64 or Architecture.Arm64))
            throw new PlatformNotSupportedException($"Unsupported tinyASR RID {RuntimeInformation.RuntimeIdentifier}.");

        var rid = $"{platform}-{arch.ToString().ToLowerInvariant()}";
        var file = platform switch
        {
            "win" => "tinyasr.dll",
            "linux" => "libtinyasr.so",
            _ => "libtinyasr.dylib"
        };
        var packaged = Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", file);
        if (!NativeLibrary.TryLoad(file, assembly, searchPath, out var library) &&
            !NativeLibrary.TryLoad(packaged, out library))
            throw new DllNotFoundException($"Cannot load {file} for {rid}. Install the matching ImpTrax.TinyAsr.Net.Runtime package and check that it supports this RID.");

        try
        {
            var abi = ReadVersion(library, "tasrnet_abi_version");
            var engine = ReadVersion(library, "tinyasr_version");
            if (abi != ExpectedAbi || engine != ExpectedVersion)
                throw new TinyAsrException($"Native version mismatch. Expected ABI {ExpectedAbi}, tinyASR {ExpectedVersion}, got ABI {abi}, tinyASR {engine}.");
            return library;
        }
        catch
        {
            NativeLibrary.Free(library);
            throw;
        }
    }

    private static unsafe uint ReadVersion(nint library, string symbol)
    {
        if (!NativeLibrary.TryGetExport(library, symbol, out var address))
            throw new TinyAsrException($"Native version mismatch. Missing {symbol} in {Library}.");
        return ((delegate* unmanaged[Cdecl]<uint>)address)();
    }

    internal static string Text(nint address) =>
        Marshal.PtrToStringUTF8(address) ?? throw new TinyAsrException("tinyASR returned a null string.");

    internal static TinyAsrException Error(byte[] error, string operation)
    {
        var length = Array.IndexOf(error, (byte)0);
        return new TinyAsrException(length == 0 ? operation : $"{operation} — {Encoding.UTF8.GetString(error, 0, length)}");
    }

    internal static unsafe ModelHandle Load(ReadOnlySpan<byte> asr, ReadOnlySpan<byte> vad)
    {
        var error = new byte[ErrorSize];
        fixed (byte* a = asr, v = vad)
        {
            var result = LoadBytes(a, (nuint)asr.Length, v, (nuint)vad.Length, error, ErrorSize);
            return result == 0 ? throw Error(error, "Model load failed") : new ModelHandle(result);
        }
    }

    internal static ModelHandle Load(string asr, string vad)
    {
        var error = new byte[ErrorSize];
        var result = LoadFile(asr, vad, error, ErrorSize);
        return result == 0 ? throw Error(error, $"Model load failed for {asr} and {vad}") : new ModelHandle(result);
    }

    internal static unsafe void Push(FileHandle file, ReadOnlySpan<float> samples)
    {
        fixed (float* pcm = samples) FilePush(file, pcm, (nuint)samples.Length);
    }

    internal static unsafe string Push(SessionHandle session, ReadOnlySpan<float> samples)
    {
        fixed (float* pcm = samples) return Text(SessionPush(session, pcm, (nuint)samples.Length));
    }

    internal static unsafe LidHandle LoadLid(ReadOnlySpan<byte> data)
    {
        fixed (byte* bytes = data)
        {
            var result = LidLoad(bytes, (nuint)data.Length);
            return result == 0 ? throw new TinyAsrException("Invalid TinyLid model.") : new LidHandle(result);
        }
    }

    internal static unsafe LanguageDetection? Detect(LidHandle model, ReadOnlySpan<float> samples, string? candidates)
    {
        var language = new byte[32];
        fixed (float* pcm = samples)
        {
            var result = LidDetect(model, pcm, (nuint)samples.Length, candidates, language, 32, out var probability);
            return result switch
            {
                0 => null,
                1 => new LanguageDetection(Encoding.UTF8.GetString(language, 0, Array.IndexOf(language, (byte)0)), probability),
                _ => throw new TinyAsrException("TinyLid detection failed.")
            };
        }
    }

    [LibraryImport(Library, EntryPoint = "tasrnet_abi_version")]
    internal static partial uint Abi();

    [LibraryImport(Library, EntryPoint = "tinyasr_version")]
    internal static partial uint Version();

    [LibraryImport(Library, EntryPoint = "tasrnet_upstream_commit")]
    internal static partial nint Commit();

    [LibraryImport(Library, EntryPoint = "tinyasr_load")]
    internal static unsafe partial nint LoadBytes(byte* asr, nuint asrLen, byte* vad, nuint vadLen, [Out] byte[] error, nuint size);

    [LibraryImport(Library, EntryPoint = "tinyasr_load_file", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint LoadFile(string asr, string vad, [Out] byte[] error, nuint size);

    [LibraryImport(Library, EntryPoint = "tinyasr_free")]
    internal static partial void Free(nint model);

    [LibraryImport(Library, EntryPoint = "tinyasr_lang_count")]
    internal static partial uint Count(ModelHandle model);

    [LibraryImport(Library, EntryPoint = "tinyasr_lang")]
    internal static partial nint Language(ModelHandle model, uint index);

    [LibraryImport(Library, EntryPoint = "tinyasr_set_threads")]
    internal static partial void SetThreads(ModelHandle model, uint count);

    [LibraryImport(Library, EntryPoint = "tinyasr_file_new", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint FileNew(nint model, string language, uint beam, [Out] byte[] error, nuint size);

    [LibraryImport(Library, EntryPoint = "tinyasr_file_free")]
    internal static partial void FileFree(nint file);

    [LibraryImport(Library, EntryPoint = "tinyasr_file_push")]
    internal static unsafe partial void FilePush(FileHandle file, float* pcm, nuint count);

    [LibraryImport(Library, EntryPoint = "tinyasr_file_finish")]
    internal static partial void FileFinish(FileHandle file);

    [LibraryImport(Library, EntryPoint = "tinyasr_file_next")]
    internal static partial nint FileNext(FileHandle file);

    [LibraryImport(Library, EntryPoint = "tinyasr_session_new", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint SessionNew(nint model, string language, nint clock, uint beam, int lowCpu, [Out] byte[] error, nuint size);

    [LibraryImport(Library, EntryPoint = "tinyasr_session_free")]
    internal static partial void SessionFree(nint session);

    [LibraryImport(Library, EntryPoint = "tinyasr_session_push")]
    internal static unsafe partial nint SessionPush(SessionHandle session, float* pcm, nuint count);

    [LibraryImport(Library, EntryPoint = "tinyasr_session_finish")]
    internal static partial nint SessionFinish(SessionHandle session);

    [LibraryImport(Library, EntryPoint = "tinylid_load")]
    internal static unsafe partial nint LidLoad(byte* data, nuint length);

    [LibraryImport(Library, EntryPoint = "tinylid_free")]
    internal static partial void LidFree(nint model);

    [LibraryImport(Library, EntryPoint = "tinylid_detect", StringMarshalling = StringMarshalling.Utf8)]
    internal static unsafe partial int LidDetect(LidHandle model, float* pcm, nuint count, string? candidates, [Out] byte[] lang, nuint size, out float probability);
}

internal sealed class ModelHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    internal ModelHandle(nint value) : base(true) => SetHandle(value);
    protected override bool ReleaseHandle()
    {
        Native.Free(handle);
        return true;
    }
}

internal sealed class LidHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    internal LidHandle(nint value) : base(true) => SetHandle(value);
    protected override bool ReleaseHandle()
    {
        Native.LidFree(handle);
        return true;
    }
}

// Each borrower takes a reference before the owner can be disposed.
internal sealed class ModelLease : SafeHandleZeroOrMinusOneIsInvalid
{
    private readonly ModelHandle model;

    internal ModelLease(ModelHandle model) : base(true)
    {
        this.model = model;
        bool acquired = false;
        model.DangerousAddRef(ref acquired);
        SetHandle(model.DangerousGetHandle());
    }

    protected override bool ReleaseHandle()
    {
        model.DangerousRelease();
        return true;
    }
}

internal sealed class FileHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    private readonly ModelLease lease;

    internal FileHandle(ModelLease lease, string language, uint beam) : base(true)
    {
        this.lease = lease;
        var error = new byte[Native.ErrorSize];
        bool acquired = false;
        lease.DangerousAddRef(ref acquired);
        try
        {
            SetHandle(Native.FileNew(lease.DangerousGetHandle(), language, beam, error, Native.ErrorSize));
            if (IsInvalid) throw Native.Error(error, "Cannot create file transcription");
        }
        catch
        {
            lease.DangerousRelease();
            throw;
        }
    }

    protected override bool ReleaseHandle()
    {
        Native.FileFree(handle);
        lease.DangerousRelease();
        return true;
    }
}

internal sealed class SessionHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    private readonly ModelLease lease;

    internal SessionHandle(ModelLease lease, string language, uint beam, bool lowCpu) : base(true)
    {
        this.lease = lease;
        var error = new byte[Native.ErrorSize];
        bool acquired = false;
        lease.DangerousAddRef(ref acquired);
        try
        {
            SetHandle(Native.SessionNew(lease.DangerousGetHandle(), language, 0, beam, lowCpu ? 1 : 0, error, Native.ErrorSize));
            if (IsInvalid) throw Native.Error(error, "Cannot create streaming session");
        }
        catch
        {
            lease.DangerousRelease();
            throw;
        }
    }

    protected override bool ReleaseHandle()
    {
        Native.SessionFree(handle);
        lease.DangerousRelease();
        return true;
    }
}
