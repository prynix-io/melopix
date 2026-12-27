using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace MeloPix.Services;

/// <summary>Bindings for the DLLs installed by Apple Mobile Device Support. iTunes itself is not needed.</summary>
internal static class AppleNative
{
    private const string MobileDevice = "MobileDevice";
    private const string CoreFoundation = "CoreFoundation";
    private const CallingConvention Cdecl = CallingConvention.Cdecl;

    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), "Apple", "Mobile Device Support");

    static AppleNative() =>
        NativeLibrary.SetDllImportResolver(typeof(AppleNative).Assembly, (name, _, _) =>
            name is MobileDevice or CoreFoundation
                ? NativeLibrary.Load(Path.Combine(Folder, name + ".dll"))
                : IntPtr.Zero);

    public static bool IsInstalled => File.Exists(Path.Combine(Folder, MobileDevice + ".dll"));

    public static void Check(int result, string step)
    {
        if (result != 0)
            throw new PhoneException(step, result, unchecked((uint)result) switch
            {
                0xE800001A => PhoneProblem.Locked,
                0xE8000095 => PhoneProblem.NotTrusted,
                0xE8000096 => PhoneProblem.TrustPending,
                _ => PhoneProblem.Other,
            });
    }

    /// <summary>Reads a CFString and releases it.</summary>
    public static string? TakeString(IntPtr text)
    {
        if (text == IntPtr.Zero) return null;
        byte[] buffer = new byte[1024];
        bool ok = CFStringGetCString(text, buffer, buffer.Length, Utf8Encoding) != 0;
        CFRelease(text);
        return ok ? Encoding.UTF8.GetString(buffer, 0, Array.IndexOf(buffer, (byte)0)) : null;
    }

    private const uint Utf8Encoding = 0x08000100;

    public static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text + '\0');

    public const short PollReadable = 0x0300; // POLLRDNORM | POLLRDBAND

    [StructLayout(LayoutKind.Sequential)]
    public struct PollDescriptor
    {
        public nint Socket;
        public short Events;
        public short Returned;
    }

    /// <summary>Lists the connected USB devices whose ID starts with the filter, each ending in a zero.</summary>
    public const uint PresentUsbDevices = 0x101; // CM_GETIDLIST_FILTER_ENUMERATOR | CM_GETIDLIST_FILTER_PRESENT
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] public static extern int CM_Get_Device_ID_List_SizeW(out uint length, string filter, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] public static extern int CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, uint length, uint flags);

    [DllImport("ws2_32.dll")] public static extern int WSAPoll(ref PollDescriptor sockets, uint count, int milliseconds);

    [DllImport(CoreFoundation, CallingConvention = Cdecl, CharSet = CharSet.Unicode)]
    public static extern IntPtr CFStringCreateWithCharacters(IntPtr allocator, string text, nint length);
    [DllImport(CoreFoundation, CallingConvention = Cdecl)]
    private static extern byte CFStringGetCString(IntPtr text, byte[] buffer, nint size, uint encoding);
    [DllImport(CoreFoundation, CallingConvention = Cdecl)] public static extern IntPtr CFRetain(IntPtr value);
    [DllImport(CoreFoundation, CallingConvention = Cdecl)] public static extern void CFRelease(IntPtr value);
    [DllImport(CoreFoundation, CallingConvention = Cdecl)] public static extern nint CFArrayGetCount(IntPtr array);
    [DllImport(CoreFoundation, CallingConvention = Cdecl)] public static extern IntPtr CFArrayGetValueAtIndex(IntPtr array, nint index);

    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern IntPtr AMDCreateDeviceList();
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern int AMDeviceConnect(IntPtr device);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern int AMDeviceDisconnect(IntPtr device);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern int AMDeviceIsPaired(IntPtr device);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern int AMDevicePair(IntPtr device);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern IntPtr AMDeviceCopyDeviceIdentifier(IntPtr device);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern IntPtr AMDeviceCopyValue(IntPtr device, IntPtr domain, IntPtr key);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern int AMDeviceValidatePairing(IntPtr device);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern int AMDeviceStartSession(IntPtr device);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern int AMDeviceStopSession(IntPtr device);
    [DllImport(MobileDevice, CallingConvention = Cdecl)]
    public static extern int AMDeviceSecureStartService(IntPtr device, IntPtr name, IntPtr options, out IntPtr service);

    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern nint AMDServiceConnectionGetSocket(IntPtr service);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern IntPtr AMDServiceConnectionGetSecureIOContext(IntPtr service);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern void AMDServiceConnectionInvalidate(IntPtr service);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern unsafe int AMDServiceConnectionSend(IntPtr service, byte* data, nuint length);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern unsafe int AMDServiceConnectionReceive(IntPtr service, byte* data, nuint length);

    [DllImport(MobileDevice, CallingConvention = Cdecl)]
    public static extern IntPtr AFCConnectionCreate(IntPtr allocator, nint socket, int closeOnInvalidate, IntPtr callback, IntPtr context);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern int AFCConnectionSetSecureContext(IntPtr connection, IntPtr context);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern int AFCConnectionClose(IntPtr connection);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern int AFCDeviceInfoOpen(IntPtr connection, out IntPtr values);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern int AFCDirectoryOpen(IntPtr connection, byte[] path, out IntPtr folder);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern int AFCDirectoryRead(IntPtr connection, IntPtr folder, out IntPtr entry);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern int AFCDirectoryClose(IntPtr connection, IntPtr folder);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern int AFCFileInfoOpen(IntPtr connection, byte[] path, out IntPtr values);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern int AFCKeyValueRead(IntPtr values, out IntPtr key, out IntPtr value);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern int AFCKeyValueClose(IntPtr values);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern int AFCFileRefOpen(IntPtr connection, byte[] path, ulong mode, out long file);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern int AFCFileRefRead(IntPtr connection, long file, byte[] buffer, ref nuint length);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern int AFCFileRefWrite(IntPtr connection, long file, byte[] buffer, nuint length);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern int AFCFileRefClose(IntPtr connection, long file);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern int AFCRenamePath(IntPtr connection, byte[] from, byte[] to);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern int AFCDirectoryCreate(IntPtr connection, byte[] path);
    [DllImport(MobileDevice, CallingConvention = Cdecl)] public static extern int AFCRemovePath(IntPtr connection, byte[] path);
}

public enum PhoneProblem
{
    Other, NoDriver, NoPhone, ManyPhones, NotTrusted, TrustPending, Locked, OtherAppOpen, SyncLibraryOn, NeverSynced,
    LeftoverSync, SongsWithoutAudio, Disconnected, UnknownIos, SharedArtist, OtherSpelling, SongChanged, OtherSongsChanged,
    NotSynced, NotAnswering, NoMusicLibrary, UnclearLibrary, NoPhotoLibrary, UnknownPhotoLibrary,
}

/// <summary>A step in talking to the phone failed. The message is for the log; the UI words each problem itself.</summary>
public sealed class PhoneException(string step, int code = 0, PhoneProblem problem = PhoneProblem.Other)
    : Exception(code == 0 ? step : $"{step} failed (0x{code:X8})")
{
    public PhoneException(PhoneProblem problem, string step) : this(step, 0, problem) { }

    public PhoneProblem Problem { get; } = problem;

    /// <summary>The kind of device, such as "iPad", when it was still possible to ask.</summary>
    public string? Device { get; set; }

    /// <summary>Names the user needs to act on, such as song titles.</summary>
    public string Detail { get; init; } = "";
}
