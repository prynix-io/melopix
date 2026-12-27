using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace MeloPix.Services;

/// <summary>What is sent for a file: its own bytes, with a few put in between. The file on the PC is never changed.</summary>
public sealed class PhotoContent
{
    private readonly string _path;
    private readonly long _fileLength;
    private readonly List<(byte[]? Bytes, long From, long Length)> _pieces = [];

    private PhotoContent(string path, long fileLength) => (_path, _fileLength) = (path, fileLength);

    public long Length => _pieces.Sum(p => p.Length);
    /// <summary>True when the date the photo was taken had to be added.</summary>
    public bool IsChanged => _pieces.Count > 1;

    public static PhotoContent Whole(string path, long length) => new(path, length) { _pieces = { (null, 0, length) } };

    /// <summary>The file with <paramref name="bytes"/> in place of <paramref name="drop"/> bytes at <paramref name="at"/>.</summary>
    public static PhotoContent With(string path, long length, long at, long drop, byte[] bytes) =>
        new(path, length) { _pieces = { (null, 0, at), (bytes, 0, bytes.Length), (null, at + drop, length - at - drop) } };

    /// <summary>Opens the file. Fails when it is gone or has another size than when it was prepared.</summary>
    public FileStream Open()
    {
        var file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
        if (file.Length == _fileLength) return file;
        file.Dispose();
        throw new IOException("The file has changed");
    }

    /// <summary>The fingerprint of what is sent, or null when the file can't be read.</summary>
    public async Task<byte[]?> HashAsync(CancellationToken stop)
    {
        try
        {
            await using FileStream file = Open();
            using var hash = SHA256.Create();
            await using (var into = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write)) await WriteAsync(file, into, stop);
            return hash.Hash;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public async Task WriteAsync(FileStream file, Stream output, CancellationToken stop)
    {
        var buffer = new byte[1 << 17];
        foreach (var (bytes, from, length) in _pieces)
        {
            if (bytes is not null) { await output.WriteAsync(bytes, stop); continue; }
            file.Position = from;
            for (long left = length; left > 0;)
            {
                int read = await file.ReadAsync(buffer.AsMemory(0, (int)Math.Min(left, buffer.Length)), stop);
                if (read == 0) throw new EndOfStreamException();
                await output.WriteAsync(buffer.AsMemory(0, read), stop);
                left -= read;
            }
        }
    }
}

/// <summary>
/// The phone files a photo under the date inside it, and under today when there is none. This finds files without a date
/// and gives what to send instead. A file it does not understand is sent as it is.
/// </summary>
public static class PhotoDate
{
    private const ushort ExifPointer = 0x8769, Taken = 0x9003, TakenZone = 0x9011;
    private static ReadOnlySpan<byte> ExifMark => "Exif\0\0"u8;

    public static PhotoContent Prepare(string path, DateTimeOffset taken)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            PhotoContent? dated = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".jpg" or ".jpeg" => Jpeg(file, path, taken),
                ".png" => Png(file, path, taken),
                ".mov" or ".mp4" or ".m4v" => Video(file, path, taken),
                _ => null,
            };
            if (dated is not null) return dated;
        }
        catch (Exception ex) when (ex is EndOfStreamException or ArgumentException or OverflowException or IndexOutOfRangeException) { /* Damaged or unusual: the phone may still read it. */ }
        return PhotoContent.Whole(path, file.Length);
    }

    private static byte[] Read(Stream file, long at, int count)
    {
        var bytes = new byte[count];
        file.Position = at;
        file.ReadExactly(bytes);
        return bytes;
    }

    private static PhotoContent? Jpeg(FileStream file, string path, DateTimeOffset taken)
    {
        if (Read(file, 0, 2) is not [0xFF, 0xD8]) return null;
        long at = 2, insertAt = 2;
        while (true)
        {
            byte[] head = Read(file, at, 4);
            if (head[0] != 0xFF) return null;
            int length = BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(2));
            // The picture itself starts here, so there was no Exif block.
            if (head[1] is 0xDA or 0xD9) return Segment(null) is { } added ? PhotoContent.With(path, file.Length, insertAt, 0, added) : null;
            if (head[1] == 0xE1 && length > 8 && Read(file, at + 4, length - 2) is var body && body.AsSpan().StartsWith(ExifMark))
                return Segment(body[ExifMark.Length..]) is { } replaced ? PhotoContent.With(path, file.Length, at, length + 2, replaced) : null;
            at += length + 2;
            if (head[1] == 0xE0) insertAt = at;
        }

        byte[]? Segment(byte[]? exif)
        {
            if (WithDate(exif, taken) is not { } dated || dated.Length + ExifMark.Length + 2 > ushort.MaxValue) return null;
            int length = dated.Length + ExifMark.Length + 2;
            return [0xFF, 0xE1, (byte)(length >> 8), (byte)length, .. ExifMark, .. dated];
        }
    }

    private static PhotoContent? Png(FileStream file, string path, DateTimeOffset taken)
    {
        if (!Read(file, 0, 8).AsSpan().SequenceEqual<byte>([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])) return null;
        long exifAt = -1;
        byte[]? exif = null;
        for (long at = 8; ;)
        {
            byte[] head = Read(file, at, 8);
            long length = BinaryPrimitives.ReadUInt32BigEndian(head);
            string kind = Encoding.ASCII.GetString(head, 4, 4);
            if (kind is "IDAT" or "IEND")
            {
                if (WithDate(exif, taken) is not { } dated) return null;
                byte[] body = [.. "eXIf"u8, .. dated];
                var chunk = new byte[body.Length + 8];
                BinaryPrimitives.WriteInt32BigEndian(chunk, dated.Length);
                body.CopyTo(chunk, 4);
                BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(body.Length + 4), Crc(body));
                return exif is null ? PhotoContent.With(path, file.Length, at, 0, chunk) : PhotoContent.With(path, file.Length, exifAt, exif.Length + 12, chunk);
            }
            if (kind == "eXIf" && length < 1_000_000) (exifAt, exif) = (at, Read(file, at + 8, (int)length));
            // Screenshots keep the date here.
            if (kind == "iTXt" && length < 1_000_000 && Encoding.UTF8.GetString(Read(file, at + 8, (int)length)) is var text
                && (text.Contains("DateCreated") || text.Contains("CreateDate") || text.Contains("DateTimeOriginal"))) return null;
            at += length + 12;
        }
    }

    private static uint Crc(byte[] bytes)
    {
        uint crc = uint.MaxValue;
        foreach (byte b in bytes)
        {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
    }

    private static PhotoContent? Video(FileStream file, string path, DateTimeOffset taken)
    {
        if (Atom(file, 0, file.Length, "moov") is not var (moov, moovEnd) || Atom(file, moov, moovEnd, "mvhd") is not var (header, _)) return null;
        bool isLong = Read(file, header, 1)[0] == 1;
        if (Read(file, header + 4, isLong ? 8 : 4).Any(b => b != 0)) return null;
        // Counted from 1904.
        long seconds = taken.ToUnixTimeSeconds() + 2_082_844_800;
        var bytes = new byte[isLong ? 8 : 4];
        if (isLong) BinaryPrimitives.WriteInt64BigEndian(bytes, seconds);
        else BinaryPrimitives.WriteUInt32BigEndian(bytes, checked((uint)seconds));
        return PhotoContent.With(path, file.Length, header + 4, bytes.Length, bytes);
    }

    /// <summary>Where the contents of an atom start and end.</summary>
    private static (long, long)? Atom(FileStream file, long at, long end, string kind)
    {
        while (at + 8 <= end)
        {
            byte[] head = Read(file, at, 8);
            long size = BinaryPrimitives.ReadUInt32BigEndian(head), start = at + 8;
            if (size == 1) (size, start) = (BinaryPrimitives.ReadInt64BigEndian(Read(file, at + 8, 8)), at + 16);
            else if (size == 0) size = end - at;
            if (size < start - at || at + size > end) return null;
            if (Encoding.ASCII.GetString(head, 4, 4) == kind) return (start, at + size);
            at += size;
        }
        return null;
    }

    /// <summary>
    /// The Exif block with the date added, or null when it has one. New tables go to the end and the old ones are left where
    /// they are, because other parts of the block are found by their position.
    /// </summary>
    internal static byte[]? WithDate(byte[]? exif, DateTimeOffset taken)
    {
        List<byte> block = [.. exif is { Length: >= 14 } ? exif : [0x49, 0x49, 0x2A, 0, 8, 0, 0, 0, 0, 0, 0, 0, 0, 0]];
        bool little = block[0] == 0x49;
        int first = (int)Number(4, 4);
        List<byte[]> main = Table(first);
        int pointer = main.FindIndex(e => Tag(e) == ExifPointer);
        List<byte[]> details = pointer < 0 ? [] : Table((int)Value(main[pointer]));
        if (details.Find(e => Tag(e) == Taken) is { } old && block[(int)Value(old)] is >= (byte)'1' and <= (byte)'9') return null;
        details.RemoveAll(e => Tag(e) is Taken or TakenZone);
        details.Add(Text(Taken, taken.ToString("yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture)));
        details.Add(Text(TakenZone, taken.ToString("zzz", CultureInfo.InvariantCulture)));
        int added = Append(details, 0);
        if (pointer >= 0) Put(first + 2 + pointer * 12 + 8, Bytes((uint)added, 4));
        else
        {
            uint next = Number(first + 2 + main.Count * 12, 4);
            main.Add([.. Bytes(ExifPointer, 2), .. Bytes(4, 2), .. Bytes(1, 4), .. Bytes((uint)added, 4)]);
            Put(4, Bytes((uint)Append(main, next), 4));
        }
        return [.. block];

        uint Number(int at, int size)
        {
            uint number = 0;
            for (int i = 0; i < size; i++) number = number << 8 | block[at + (little ? size - 1 - i : i)];
            return number;
        }
        byte[] Bytes(uint number, int size)
        {
            byte[] bytes = Enumerable.Range(0, size).Select(i => (byte)(number >> 8 * i)).ToArray();
            if (!little) Array.Reverse(bytes);
            return bytes;
        }
        ushort Tag(byte[] entry) => little ? BinaryPrimitives.ReadUInt16LittleEndian(entry) : BinaryPrimitives.ReadUInt16BigEndian(entry);
        uint Value(byte[] entry) => little ? BinaryPrimitives.ReadUInt32LittleEndian(entry.AsSpan(8)) : BinaryPrimitives.ReadUInt32BigEndian(entry.AsSpan(8));
        List<byte[]> Table(int at) => Enumerable.Range(0, (int)Number(at, 2)).Select(i => block.GetRange(at + 2 + i * 12, 12).ToArray()).ToList();
        void Put(int at, byte[] bytes) { for (int i = 0; i < bytes.Length; i++) block[at + i] = bytes[i]; }
        byte[] Text(ushort tag, string text)
        {
            int at = Even();
            block.AddRange(Encoding.ASCII.GetBytes(text + "\0"));
            return [.. Bytes(tag, 2), .. Bytes(2, 2), .. Bytes((uint)text.Length + 1, 4), .. Bytes((uint)at, 4)];
        }
        int Append(List<byte[]> table, uint next)
        {
            int at = Even();
            block.AddRange(Bytes((uint)table.Count, 2));
            foreach (byte[] entry in table.OrderBy(Tag)) block.AddRange(entry);
            block.AddRange(Bytes(next, 4));
            return at;
        }
        int Even()
        {
            if (block.Count % 2 != 0) block.Add(0);
            return block.Count;
        }
    }
}
