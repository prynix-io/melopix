using System.IO;
using System.Runtime.InteropServices;
using static MeloPix.Services.AppleNative;

namespace MeloPix.Services;

/// <summary>File access to the iPhone's media partition (AFC). Not thread-safe.</summary>
public sealed class PhoneFiles : IDisposable, IPhotoSource
{
    private const ulong ModeRead = 1;
    private const ulong ModeCreate = 3;
    private const int ObjectNotFound = 8;

    private readonly IntPtr _service;
    private readonly IntPtr _connection;

    internal PhoneFiles(IntPtr service)
    {
        _service = service;
        _connection = AFCConnectionCreate(IntPtr.Zero, AMDServiceConnectionGetSocket(service), 0, IntPtr.Zero, IntPtr.Zero);
        if (_connection == IntPtr.Zero)
        {
            AMDServiceConnectionInvalidate(service);
            CFRelease(service);
            throw new PhoneException("open file connection");
        }
        IntPtr secure = AMDServiceConnectionGetSecureIOContext(service);
        if (secure != IntPtr.Zero) AFCConnectionSetSecureContext(_connection, secure);
    }

    /// <summary>File attributes (st_size, st_mtime in nanoseconds, st_ifmt), or null when the path does not exist.</summary>
    public IReadOnlyDictionary<string, string>? Info(string path)
    {
        int result = AFCFileInfoOpen(_connection, Utf8(path), out IntPtr values);
        if (result == ObjectNotFound) return null;
        Check(result, "stat " + path);
        return ReadPairs(values);
    }

    public long FreeBytes()
    {
        Check(AFCDeviceInfoOpen(_connection, out IntPtr values), "read free space");
        return long.TryParse(ReadPairs(values).GetValueOrDefault("FSFreeBytes"), out long free) ? free : 0;
    }

    private static Dictionary<string, string> ReadPairs(IntPtr values)
    {
        var info = new Dictionary<string, string>();
        try
        {
            while (AFCKeyValueRead(values, out IntPtr key, out IntPtr value) == 0 && key != IntPtr.Zero)
                info[Marshal.PtrToStringUTF8(key)!] = Marshal.PtrToStringUTF8(value) ?? "";
        }
        finally { AFCKeyValueClose(values); }
        return info;
    }

    public bool Exists(string path) => Info(path) is not null;

    public long Size(string path) =>
        long.Parse((Info(path) ?? throw new PhoneException("Not on the iPhone: " + path))["st_size"]);

    public IReadOnlyList<string> List(string path)
    {
        Check(AFCDirectoryOpen(_connection, Utf8(path), out IntPtr folder), "list " + path);
        var names = new List<string>();
        try
        {
            while (AFCDirectoryRead(_connection, folder, out IntPtr entry) == 0 && entry != IntPtr.Zero)
            {
                string name = Marshal.PtrToStringUTF8(entry)!;
                if (name is not ("." or "..")) names.Add(name);
            }
        }
        finally { AFCDirectoryClose(_connection, folder); }
        return names;
    }

    public long? FindSize(string path) =>
        Info(path) is { } info && info.GetValueOrDefault("st_ifmt") == "S_IFREG" ? long.Parse(info["st_size"]) : null;

    public IReadOnlyList<string> Names(string folder) => Exists(folder) ? List(folder) : [];

    /// <summary>Copies a file from the phone. <paramref name="read"/> gets the bytes read so far.</summary>
    public void Read(string path, Stream output, CancellationToken stop = default, Action<long>? read = null)
    {
        Check(AFCFileRefOpen(_connection, Utf8(path), ModeRead, out long file), "open " + path);
        try
        {
            byte[] buffer = new byte[256 * 1024];
            long total = 0;
            while (true)
            {
                stop.ThrowIfCancellationRequested();
                nuint length = (nuint)buffer.Length;
                Check(AFCFileRefRead(_connection, file, buffer, ref length), "read " + path);
                if (length == 0) return;
                output.Write(buffer, 0, (int)length);
                read?.Invoke(total += (long)length);
            }
        }
        finally { AFCFileRefClose(_connection, file); }
    }

    public byte[] ReadAll(string path)
    {
        using var memory = new MemoryStream();
        Read(path, memory);
        return memory.ToArray();
    }

    /// <summary>Writes a file that must not exist yet, so nothing on the phone is ever overwritten.</summary>
    public void WriteNew(string path, Stream input, Action<long>? written = null)
    {
        if (Exists(path)) throw new PhoneException("Already exists on the iPhone: " + path);
        Check(AFCFileRefOpen(_connection, Utf8(path), ModeCreate, out long file), "create " + path);
        int close;
        try
        {
            byte[] buffer = new byte[256 * 1024];
            int length;
            long total = 0;
            while ((length = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                Check(AFCFileRefWrite(_connection, file, buffer, (nuint)length), "write " + path);
                written?.Invoke(total += length);
            }
        }
        finally { close = AFCFileRefClose(_connection, file); }
        Check(close, "close " + path);
    }

    public void RenameNew(string from, string to)
    {
        if (Exists(to)) throw new PhoneException("Already exists on the iPhone: " + to);
        Check(AFCRenamePath(_connection, Utf8(from), Utf8(to)), "rename " + from);
    }

    public void EnsureFolder(string path)
    {
        if (!Exists(path)) Check(AFCDirectoryCreate(_connection, Utf8(path)), "create " + path);
    }

    /// <summary>Writes a new file under a temporary name first, so a cut connection never leaves half of it in place.</summary>
    public void WriteNewWhole(string path, byte[] bytes)
    {
        string temporary = path + ".tmp";
        if (Exists(path)) throw new PhoneException("Already exists on the iPhone: " + path);
        if (Exists(temporary)) throw new PhoneException("Already exists on the iPhone: " + temporary);
        try
        {
            WriteNew(temporary, new MemoryStream(bytes));
            if (!ReadAll(temporary).AsSpan().SequenceEqual(bytes)) throw new PhoneException("Read back differs: " + path);
            RenameNew(temporary, path);
        }
        catch
        {
            try { if (Exists(temporary)) Remove(temporary); }
            catch (PhoneException) { }
            throw;
        }
    }

    public void Remove(string path) => Check(AFCRemovePath(_connection, Utf8(path)), "remove " + path);

    public void Dispose()
    {
        AFCConnectionClose(_connection);
        AMDServiceConnectionInvalidate(_service);
        CFRelease(_service);
    }
}
