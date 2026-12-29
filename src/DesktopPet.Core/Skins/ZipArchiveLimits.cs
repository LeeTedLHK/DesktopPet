using System.Buffers.Binary;

namespace DesktopPet.Skins;

/// <summary>Bounds ZIP metadata before ZipArchive materializes its central directory.</summary>
internal static class ZipArchiveLimits
{
    private const uint EndSignature = 0x06054b50;
    private const uint Zip64EndSignature = 0x06064b50;
    private const uint Zip64LocatorSignature = 0x07064b50;
    private const int EndSize = 22;
    private const int LocatorSize = 20;
    private const int Zip64EndSize = 56;
    // A supported path has at most wrapper/action/file, with Windows components of 255
    // UTF-16 characters. Allow four UTF-8 bytes each plus 1 KiB of extra fields/comments.
    // This aggregate budget is about 20 MiB at the existing 5,032-entry limit.
    private const int DirectoryBytesPerEntry = 46 + (3 * 255 * 4 + 2) + 1024;

    public static int Validate(Stream stream, int maximumEntries)
    {
        var originalPosition = stream.Position;
        try
        {
            var tail = new byte[(int)Math.Min(stream.Length, EndSize + ushort.MaxValue)];
            stream.Position = stream.Length - tail.Length;
            stream.ReadExactly(tail);
            var endIndex = tail.Length - EndSize;
            // Use the last signature, as ZipArchive does; do not accept an earlier
            // summary if a later one would make ZipArchive read different limits.
            while (endIndex >= 0 && UInt32(tail.AsSpan(endIndex)) != EndSignature) endIndex--;
            if (endIndex < 0) throw Invalid("end record is missing or truncated");
            var end = tail.AsSpan(endIndex, EndSize);
            if (UInt16(end[20..]) != tail.Length - endIndex - EndSize)
                throw Invalid("end record comment length is inconsistent");
            var endPosition = stream.Length - tail.Length + endIndex;
            ulong count = UInt16(end[10..]);
            ulong directorySize = UInt32(end[12..]);
            ulong directoryOffset = UInt32(end[16..]);
            var summaryPosition = endPosition;
            var needsZip64 = UInt16(end[4..]) == ushort.MaxValue || UInt16(end[6..]) == ushort.MaxValue ||
                UInt16(end[8..]) == ushort.MaxValue || count == ushort.MaxValue ||
                directorySize == uint.MaxValue || directoryOffset == uint.MaxValue;

            Span<byte> locator = stackalloc byte[LocatorSize];
            var hasZip64 = false;
            var legacyDirectoryEndsAtEnd = directoryOffset <= (ulong)endPosition &&
                directorySize == (ulong)endPosition - directoryOffset;
            // A complete legacy directory may end with a comment that resembles a
            // locator. An optional ZIP64 summary occupies a gap after that directory.
            if (endPosition >= LocatorSize && (needsZip64 || !legacyDirectoryEndsAtEnd))
            {
                stream.Position = endPosition - LocatorSize;
                stream.ReadExactly(locator);
                hasZip64 = UInt32(locator) == Zip64LocatorSignature;
            }
            if (needsZip64 && !hasZip64) throw Invalid("ZIP64 locator is missing");
            if (hasZip64)
            {
                var locatorPosition = endPosition - LocatorSize;
                if (UInt32(locator[4..]) != 0 || UInt32(locator[16..]) != 1)
                    throw Invalid("multi-volume ZIP64 archives are not supported");
                var recordOffset = UInt64(locator[8..]);
                if (locatorPosition < Zip64EndSize || recordOffset > (ulong)(locatorPosition - Zip64EndSize))
                    throw Invalid("ZIP64 record offset is out of range");
                summaryPosition = (long)recordOffset;
                Span<byte> record = stackalloc byte[Zip64EndSize];
                stream.Position = summaryPosition;
                stream.ReadExactly(record);
                if (UInt32(record) != Zip64EndSignature || UInt64(record[4..]) < 44 ||
                    UInt64(record[4..]) != (ulong)(locatorPosition - summaryPosition - 12))
                    throw Invalid("ZIP64 record size is inconsistent");
                if (UInt32(record[16..]) != 0 || UInt32(record[20..]) != 0 ||
                    UInt64(record[24..]) != UInt64(record[32..]))
                    throw Invalid("multi-volume ZIP64 archives are not supported");
                count = UInt64(record[32..]);
                directorySize = UInt64(record[40..]);
                directoryOffset = UInt64(record[48..]);
                if (!Matches(UInt16(end[8..]), count, ushort.MaxValue) ||
                    !Matches(UInt16(end[10..]), count, ushort.MaxValue) ||
                    !Matches(UInt32(end[12..]), directorySize, uint.MaxValue) ||
                    !Matches(UInt32(end[16..]), directoryOffset, uint.MaxValue))
                    throw Invalid("ZIP64 and legacy summaries disagree");
            }
            if ((UInt16(end[4..]) != 0 && !(hasZip64 && UInt16(end[4..]) == ushort.MaxValue)) ||
                (UInt16(end[6..]) != 0 && !(hasZip64 && UInt16(end[6..]) == ushort.MaxValue)) ||
                (!hasZip64 && UInt16(end[8..]) != count))
                throw Invalid("multi-volume archives are not supported");
            if (count > (ulong)maximumEntries)
                throw new InvalidDataException("Skin archive has too many frame or directory entries.");
            if (directorySize > (ulong)maximumEntries * DirectoryBytesPerEntry)
                throw Invalid("central directory exceeds the metadata byte budget");
            // Subtraction keeps hostile 64-bit declarations from wrapping. Requiring
            // the declared span to end at the summary also rejects understated sizes.
            if (directoryOffset > (ulong)summaryPosition ||
                directorySize != (ulong)summaryPosition - directoryOffset || directorySize < count * 46)
                throw Invalid("central directory offset or size is inconsistent");
            return (int)count;
        }
        catch (EndOfStreamException error)
        {
            throw new InvalidDataException("Skin ZIP summary is truncated.", error);
        }
        finally { stream.Position = originalPosition; }
    }

    private static bool Matches(ulong legacy, ulong value, ulong sentinel) => legacy == sentinel || legacy == value;
    private static ushort UInt16(ReadOnlySpan<byte> value) => BinaryPrimitives.ReadUInt16LittleEndian(value);
    private static uint UInt32(ReadOnlySpan<byte> value) => BinaryPrimitives.ReadUInt32LittleEndian(value);
    private static ulong UInt64(ReadOnlySpan<byte> value) => BinaryPrimitives.ReadUInt64LittleEndian(value);
    private static InvalidDataException Invalid(string detail) => new($"Skin ZIP {detail}.");
}
