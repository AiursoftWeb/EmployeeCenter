using System.IO.Compression;

namespace Aiursoft.EmployeeCenter.Services.FileStorage;

public static class OfdContainerValidator
{
    public const int MaximumEntryCount = 1000;
    public const long MaximumUncompressedBytes = 100 * 1024 * 1024;
    public const decimal MaximumCompressionRatio = 100m;
    private const int CopyBufferSize = 81920;

    public static async Task ValidateAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        if (!stream.CanSeek) throw new InvalidDataException("OFD validation requires a seekable stream.");
        var signature = new byte[4];
        if (await stream.ReadAsync(signature, cancellationToken) != signature.Length ||
            !(signature.AsSpan().SequenceEqual("PK\u0003\u0004"u8) ||
              signature.AsSpan().SequenceEqual("PK\u0005\u0006"u8) ||
              signature.AsSpan().SequenceEqual("PK\u0007\u0008"u8)))
            throw new InvalidDataException("The OFD file is not a valid ZIP container.");
        stream.Position = 0;
        if (HasEncryptedEntryFlag(stream)) throw new InvalidDataException("Encrypted OFD entries are not allowed.");
        stream.Position = 0;
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count == 0 || archive.Entries.Count > MaximumEntryCount)
            throw new InvalidDataException("The OFD container entry count is invalid.");
        long uncompressed = 0;
        var hasManifest = false;
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = entry.FullName.Replace('\\', '/');
            if (name.StartsWith('/') || Path.IsPathRooted(name) || name.Split('/').Any(part => part == ".."))
                throw new InvalidDataException("The OFD container contains an unsafe entry name.");
            uncompressed = checked(uncompressed + entry.Length);
            if (uncompressed > MaximumUncompressedBytes)
                throw new InvalidDataException("The OFD container is too large after decompression.");
            if (entry.Length > 0 && (entry.CompressedLength == 0 ||
                entry.Length / (decimal)entry.CompressedLength > MaximumCompressionRatio))
                throw new InvalidDataException("The OFD container compression ratio is unsafe.");
            try
            {
                await using var entryStream = entry.Open();
                var buffer = new byte[CopyBufferSize];
                long readTotal = 0;
                int read;
                while ((read = await entryStream.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    readTotal = checked(readTotal + read);
                    if (readTotal > entry.Length || readTotal > MaximumUncompressedBytes)
                        throw new InvalidDataException("The OFD entry exceeded its declared or permitted size.");
                }
                if (readTotal != entry.Length) throw new InvalidDataException("The OFD entry is truncated.");
            }
            catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
            {
                throw new InvalidDataException("The OFD container contains an unreadable or encrypted entry.", exception);
            }
            hasManifest |= name.Equals("OFD.xml", StringComparison.OrdinalIgnoreCase);
        }
        if (!hasManifest) throw new InvalidDataException("The OFD container does not contain OFD.xml.");
        stream.Position = 0;
    }

    private static bool HasEncryptedEntryFlag(Stream stream)
    {
        var originalPosition = stream.Position;
        try
        {
            var tailLength = (int)Math.Min(stream.Length, 65_557);
            var tail = new byte[tailLength];
            stream.Position = stream.Length - tailLength;
            stream.ReadExactly(tail);
            var endOffset = -1;
            for (var index = tail.Length - 22; index >= 0; index--)
            {
                if (ReadUInt32(tail, index) == 0x06054b50) { endOffset = index; break; }
            }
            if (endOffset < 0) throw new InvalidDataException("The OFD ZIP end record is missing.");
            var entryCount = ReadUInt16(tail, endOffset + 10);
            var centralOffset = ReadUInt32(tail, endOffset + 16);
            stream.Position = centralOffset;
            using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            for (var index = 0; index < entryCount; index++)
            {
                if (stream.Length - stream.Position < 46 || reader.ReadUInt32() != 0x02014b50)
                    throw new InvalidDataException("The OFD ZIP central directory is invalid.");
                reader.ReadBytes(4);
                var flags = reader.ReadUInt16();
                reader.ReadBytes(18);
                var nameLength = reader.ReadUInt16();
                var extraLength = reader.ReadUInt16();
                var commentLength = reader.ReadUInt16();
                reader.ReadBytes(12);
                if ((flags & 1) != 0) return true;
                var next = checked(stream.Position + nameLength + extraLength + commentLength);
                if (next > stream.Length) throw new InvalidDataException("The OFD ZIP central entry exceeds the container.");
                stream.Position = next;
            }
            return false;
        }
        finally
        {
            stream.Position = originalPosition;
        }
    }

    private static ushort ReadUInt16(byte[] data, int offset) =>
        (ushort)(data[offset] | data[offset + 1] << 8);

    private static uint ReadUInt32(byte[] data, int offset) =>
        (uint)(data[offset] | data[offset + 1] << 8 | data[offset + 2] << 16 | data[offset + 3] << 24);
}
