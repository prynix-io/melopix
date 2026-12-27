using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Claunia.PropertyList;
using static MeloPix.Services.AppleNative;

namespace MeloPix.Services;

/// <summary>
/// The phone's music sync service (com.apple.atc): each message is a little-endian length followed by
/// a binary property list. Protocol reference: rustunes docs/02 (MIT, Feim Biba).
/// Everything runs on the caller's thread, because the connection's TLS state must not be used by two threads.
/// </summary>
public sealed class SyncLink : IDisposable
{
    private const int MaxFrame = 16 * 1024 * 1024;

    private readonly IntPtr _service;
    private readonly nint _socket;
    // At least one whole TLS record (16 KB), so nothing stays hidden in the TLS layer where polling cannot see it.
    private readonly byte[] _chunk = new byte[64 * 1024];
    private readonly List<byte> _pending = [];
    private DateTime _lastSent = DateTime.UtcNow;

    internal SyncLink(IntPtr service)
    {
        _service = service;
        _socket = AMDServiceConnectionGetSocket(service);
    }

    public unsafe void Send(string command, int session, NSDictionary? parameters = null)
    {
        var message = new NSDictionary();
        message.Add("Session", new NSNumber(session));
        message.Add("Command", new NSString(command));
        if (parameters is not null) message.Add("Params", parameters);
        byte[] body = BinaryPropertyListWriter.WriteToArray(message);
        byte[] frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(frame, (uint)body.Length);
        body.CopyTo(frame, 4);

        fixed (byte* start = frame)
        {
            for (int done = 0; done < frame.Length;)
            {
                int count = AMDServiceConnectionSend(_service, start + done, (nuint)(frame.Length - done));
                if (count <= 0) throw new PhoneException(PhoneProblem.Disconnected, "send " + command);
                done += count;
            }
        }
        _lastSent = DateTime.UtcNow;
    }

    /// <summary>The phone drops a link it hears nothing on for 45 seconds, so long uploads call this.</summary>
    public void KeepAlive(int session)
    {
        if (DateTime.UtcNow - _lastSent > TimeSpan.FromSeconds(10)) Send("Ping", session);
    }

    /// <summary>The next message, or null on timeout. Throws when the phone has closed the link.</summary>
    public unsafe NSDictionary? Receive(TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            if (TakeFrame() is { } body) return (NSDictionary)PropertyListParser.Parse(body);

            int wait = (int)Math.Max(0, (timeout - clock.Elapsed).TotalMilliseconds);
            var poll = new PollDescriptor { Socket = _socket, Events = PollReadable };
            int ready = WSAPoll(ref poll, 1, wait);
            if (ready < 0) throw new PhoneException("wait for the iPhone");
            if (ready == 0) return null;

            int count;
            fixed (byte* start = _chunk) count = AMDServiceConnectionReceive(_service, start, (nuint)_chunk.Length);
            if (count <= 0) throw new PhoneException(PhoneProblem.Disconnected, "The iPhone closed the sync link");
            _pending.AddRange(_chunk.AsSpan(0, count));
        }
    }

    private byte[]? TakeFrame()
    {
        if (_pending.Count < 4) return null;
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(CollectionsMarshal.AsSpan(_pending));
        if (length is 0 or > MaxFrame) throw new PhoneException("Unexpected sync message length");
        if (_pending.Count < 4 + (int)length) return null;
        byte[] body = _pending.GetRange(4, (int)length).ToArray();
        _pending.RemoveRange(0, 4 + (int)length);
        return body;
    }

    public void Dispose()
    {
        AMDServiceConnectionInvalidate(_service);
        CFRelease(_service);
    }
}
