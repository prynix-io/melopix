using System.IO;

namespace MeloPix.Services;

/// <summary>What the phone's database needs to know about an MP3's audio, counted from its frames.</summary>
public sealed record Mp3Audio(int FormatCode, int SampleRate, int Channels, int BitRateKbps, long Samples)
{
    public long Milliseconds => Samples * 1000 / SampleRate;

    private static readonly int[] RatesV1 = [44100, 48000, 32000];
    private static readonly int[] KbpsV1 = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320];
    private static readonly int[] KbpsV2 = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160];

    /// <summary>Reads every frame header. Throws InvalidDataException when the file is not a playable MP3.</summary>
    public static Mp3Audio Read(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        int at = SkipId3(data);
        // Some files carry padding before the first frame; two matching headers in a row mark the real start.
        int limit = Math.Min(data.Length - 4, at + 128 * 1024);
        while (at < limit && !(Header(data, at) is { } h && Header(data, at + h.Size) is { } n && h.Matches(n))) at++;
        if (at >= limit || Header(data, at) is not { } first) throw new InvalidDataException("Not an MP3 file");

        long frames = 0, bytes = 0;
        if (IsInfoFrame(data, at, first)) at += first.Size;
        while (Header(data, at) is { } frame && frame.Matches(first) && at + frame.Size <= data.Length)
        {
            frames++;
            bytes += frame.Size;
            at += frame.Size;
        }
        if (frames == 0) throw new InvalidDataException("The MP3 file has no audio");

        long samples = frames * first.Samples;
        int kbps = (int)Math.Round(bytes * 8.0 * first.Rate / samples / 1000);
        // Padding makes a constant 128 kbps average out a hair off; report the nominal value then.
        if (Math.Abs(kbps - first.Kbps) <= 1) kbps = first.Kbps;
        return new Mp3Audio(first.FormatCode, first.Rate, first.Channels, kbps, samples);
    }

    private static int SkipId3(byte[] data)
    {
        int at = 0;
        while (at + 10 <= data.Length && data[at] == 'I' && data[at + 1] == 'D' && data[at + 2] == '3')
        {
            int size = data[at + 6] << 21 | data[at + 7] << 14 | data[at + 8] << 7 | data[at + 9];
            at += 10 + size + ((data[at + 5] & 0x10) != 0 ? 10 : 0);
        }
        return at;
    }

    private static bool IsInfoFrame(byte[] data, int at, FrameHeader frame)
    {
        ReadOnlySpan<byte> body = data.AsSpan(at, Math.Min(frame.Size, data.Length - at));
        body = body[..Math.Min(body.Length, 64)];
        return body.IndexOf("Xing"u8) >= 0 || body.IndexOf("Info"u8) >= 0 || body.IndexOf("VBRI"u8) >= 0;
    }

    private readonly record struct FrameHeader(int FormatCode, int Rate, int Channels, int Kbps, int Samples, int Size)
    {
        public bool Matches(FrameHeader other) => FormatCode == other.FormatCode && Rate == other.Rate;
    }

    private static FrameHeader? Header(byte[] data, int at)
    {
        if (at < 0 || at + 4 > data.Length || data[at] != 0xFF || (data[at + 1] & 0xE0) != 0xE0) return null;
        int version = data[at + 1] >> 3 & 3, layer = data[at + 1] >> 1 & 3;
        int bitRate = data[at + 2] >> 4, rate = data[at + 2] >> 2 & 3, padding = data[at + 2] >> 1 & 1;
        if (version == 1 || layer != 1 || bitRate is 0 or 15 || rate == 3) return null;
        bool v1 = version == 3;
        int hertz = RatesV1[rate] >> (v1 ? 0 : version == 2 ? 1 : 2);
        int kbps = (v1 ? KbpsV1 : KbpsV2)[bitRate];
        int samples = v1 ? 1152 : 576;
        return new FrameHeader(v1 ? 301 : version == 2 ? 302 : 303, hertz, data[at + 3] >> 6 == 3 ? 1 : 2, kbps,
            samples, samples / 8 * kbps * 1000 / hertz + padding);
    }
}
