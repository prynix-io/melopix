using static MeloPix.Services.AppleNative;

namespace MeloPix.Services;

/// <summary>The iPhone or iPad connected by USB. Opens the two services the app uses.</summary>
public sealed class AppleDevice : IDisposable
{
    private readonly IntPtr _device;

    private AppleDevice(IntPtr device)
    {
        _device = device;
        Id = TakeString(AMDeviceCopyDeviceIdentifier(device)) ?? "";
    }

    public string Id { get; }

    /// <summary>"iPhone", "iPad" or "iPod". Known once the device was connected to; it answers this even before "Trust".</summary>
    public string? Kind { get; private set; }

    public static AppleDevice Open()
    {
        if (!IsInstalled) throw new PhoneException(PhoneProblem.NoDriver, "Apple Mobile Device Support is not installed");
        IntPtr devices = AMDCreateDeviceList();
        try
        {
            if (devices == IntPtr.Zero || CFArrayGetCount(devices) == 0)
                throw IsPluggedIn() ? new PhoneException(PhoneProblem.NotAnswering, "Plugged in, but Apple's driver does not list it") : new PhoneException(PhoneProblem.NoPhone, "No iPhone connected");
            if (CFArrayGetCount(devices) > 1) throw new PhoneException(PhoneProblem.ManyPhones, "More than one iPhone connected");
            return new AppleDevice(CFRetain(CFArrayGetValueAtIndex(devices, 0)));
        }
        finally { if (devices != IntPtr.Zero) CFRelease(devices); }
    }

    /// <summary>True when Windows sees an iPhone, iPad or iPod on a cable, even if Apple's driver can't talk to it.</summary>
    public static bool IsPluggedIn()
    {
        if (CM_Get_Device_ID_List_SizeW(out uint length, "USB", PresentUsbDevices) != 0 || length == 0) return false;
        char[] ids = new char[length];
        if (CM_Get_Device_ID_ListW("USB", ids, length, PresentUsbDevices) != 0) return false;
        return new string(ids).Split('\0').Any(IsPhone);
    }

    /// <summary>Apple's product numbers 1290 to 12AF are iPhones, iPads and iPods. Its keyboards and earphones have others.</summary>
    public static bool IsPhone(string usbId) =>
        usbId.StartsWith(@"USB\VID_05AC&PID_12", StringComparison.OrdinalIgnoreCase) && usbId.Length > 21
        && int.TryParse(usbId.AsSpan(17, 4), System.Globalization.NumberStyles.HexNumber, null, out int product) && product is >= 0x1290 and <= 0x12AF;

    public (string Name, string IosVersion) Describe() =>
        InSession(() => (Value("DeviceName") ?? "iPhone", Value("ProductVersion") ?? "?"));

    public PhoneFiles OpenFiles() => new(StartService("com.apple.afc"));

    public SyncLink OpenSyncLink() => new(StartService("com.apple.atc"));

    private IntPtr StartService(string name) => InSession(() =>
    {
        IntPtr text = CFStringCreateWithCharacters(IntPtr.Zero, name, name.Length);
        try
        {
            Check(AMDeviceSecureStartService(_device, text, IntPtr.Zero, out IntPtr service), "start " + name);
            return service;
        }
        finally { CFRelease(text); }
    });

    private string? Value(string key)
    {
        IntPtr text = CFStringCreateWithCharacters(IntPtr.Zero, key, key.Length);
        try { return TakeString(AMDeviceCopyValue(_device, IntPtr.Zero, text)); }
        finally { CFRelease(text); }
    }

    private T InSession<T>(Func<T> work)
    {
        Check(AMDeviceConnect(_device), "connect");
        try
        {
            Kind ??= Value("DeviceClass");
            // Without iTunes on the PC nothing else asks the phone to show its "Trust This Computer?" question.
            if (AMDeviceIsPaired(_device) == 0) Check(AMDevicePair(_device), "pair");
            Check(AMDeviceValidatePairing(_device), "validate pairing");
            Check(AMDeviceStartSession(_device), "start session");
            try { return work(); }
            finally { AMDeviceStopSession(_device); }
        }
        catch (PhoneException ex)
        {
            ex.Device = Kind;
            throw;
        }
        finally { AMDeviceDisconnect(_device); }
    }

    public void Dispose() => CFRelease(_device);
}
