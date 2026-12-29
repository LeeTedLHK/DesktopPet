using System.Buffers.Binary;
using System.IO.Compression;
using DesktopPet.Skins;
using Xunit.Abstractions;

namespace DesktopPet.Tests;

public sealed class SkinZipPreflightTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportZip_RejectsHugeDirectoryBeforeMaterializingEntries(bool lieAboutCount)
    {
        using var workspace = new Workspace();
        var path = workspace.WriteZip(200_000, directories: true);
        if (lieAboutCount)
        {
            var bytes = File.ReadAllBytes(path);
            var eocd = bytes.Length - 22;
            var zip64 = eocd - 76;
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(zip64 + 24), 1);
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(zip64 + 32), 1);
            File.WriteAllBytes(path, bytes);
        }

        var catalog = workspace.Catalog();
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<InvalidDataException>(() => catalog.ImportZip(path));
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        output.WriteLine($"Rejected 200,000-entry ZIP allocated {allocated:N0} bytes (declared count altered: {lieAboutCount}).");
        Assert.True(allocated < 16 * 1024 * 1024, $"Rejected ZIP allocated {allocated:N0} bytes before rejection.");
        Assert.Empty(Directory.EnumerateFileSystemEntries(workspace.Managed));
    }

    [Fact]
    public void ImportZip_AcceptsMaximumArchiveComment()
    {
        using var workspace = new Workspace();
        var path = workspace.WriteZip(1, archiveComment: new string('x', 65535));

        var imported = workspace.Catalog().ImportZip(path);

        Assert.True(File.Exists(imported.PreviewPath));
    }

    [Fact]
    public void ImportZip_AcceptsEntryCommentResemblingZip64Locator()
    {
        using var workspace = new Workspace();
        var path = workspace.WriteZip(1, comment: "PK\u0006\u0007" + new string('x', 16));

        var imported = workspace.Catalog().ImportZip(path);

        Assert.True(File.Exists(imported.PreviewPath));
    }

    [Fact]
    public void ImportZip_AcceptsOptionalZip64SummaryWithLegacyFields()
    {
        using var workspace = new Workspace();
        var path = workspace.WriteZip(1);
        var original = File.ReadAllBytes(path);
        var bytes = AddZip64Summary(original);
        original.AsSpan(original.Length - 22).CopyTo(bytes.AsSpan(bytes.Length - 22));
        File.WriteAllBytes(path, bytes);

        var imported = workspace.Catalog().ImportZip(path);

        Assert.True(File.Exists(imported.PreviewPath));
    }

    [Fact]
    public void ImportZip_RejectsOversizedCentralDirectoryWithFewEntries()
    {
        using var workspace = new Workspace();
        var path = workspace.WriteZip(400, comment: new string('x', 65535));

        Assert.Throws<InvalidDataException>(() => workspace.Catalog().ImportZip(path));
        Assert.Empty(Directory.EnumerateFileSystemEntries(workspace.Managed));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportZip_AcceptsZip64SummaryAndOptionalWrapper(bool wrapper)
    {
        using var workspace = new Workspace();
        var path = workspace.WriteZip(1, prefix: wrapper ? "MyPet/" : "");
        File.WriteAllBytes(path, AddZip64Summary(File.ReadAllBytes(path)));

        var imported = workspace.Catalog().ImportZip(path);

        Assert.True(File.Exists(imported.PreviewPath));
        Assert.Equal(imported.Id, workspace.Catalog().Resolve(imported.Id).Id);
    }

    [Theory]
    [InlineData("size")]
    [InlineData("offset")]
    [InlineData("disks")]
    [InlineData("comment")]
    [InlineData("zip64-size")]
    [InlineData("zip64-offset")]
    [InlineData("zip64-disks")]
    [InlineData("zip64-count")]
    [InlineData("zip64-conflict")]
    public void ImportZip_RejectsDamagedSummary(string damage)
    {
        using var workspace = new Workspace();
        var path = workspace.WriteZip(1);
        var bytes = File.ReadAllBytes(path);
        if (damage.StartsWith("zip64", StringComparison.Ordinal)) bytes = AddZip64Summary(bytes);
        var eocd = bytes.Length - 22;
        var zip64 = eocd - 76;
        switch (damage)
        {
            case "size": BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(eocd + 12), 0); break;
            case "offset": BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(eocd + 16), uint.MaxValue - 1); break;
            case "disks": BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(eocd + 4), 1); BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(eocd + 6), 1); break;
            case "comment": BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(eocd + 20), 1); break;
            case "zip64-size": BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(zip64 + 4), ulong.MaxValue); break;
            case "zip64-offset": BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(eocd - 12), ulong.MaxValue); break;
            case "zip64-disks": BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(eocd - 4), 2); break;
            case "zip64-count": BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(zip64 + 32), 200_000); break;
            case "zip64-conflict": BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(eocd + 12), 0); break;
        }
        File.WriteAllBytes(path, bytes);

        Assert.Throws<InvalidDataException>(() => workspace.Catalog().ImportZip(path));
        Assert.Empty(Directory.EnumerateFileSystemEntries(workspace.Managed));
    }

    private static byte[] AddZip64Summary(byte[] bytes)
    {
        var eocd = bytes.Length - 22;
        var result = new byte[bytes.Length + 76];
        bytes.AsSpan(0, eocd).CopyTo(result);
        var record = result.AsSpan(eocd, 56);
        BinaryPrimitives.WriteUInt32LittleEndian(record, 0x06064b50);
        BinaryPrimitives.WriteUInt64LittleEndian(record[4..], 44);
        BinaryPrimitives.WriteUInt16LittleEndian(record[12..], 45);
        BinaryPrimitives.WriteUInt16LittleEndian(record[14..], 45);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(eocd + 10));
        BinaryPrimitives.WriteUInt64LittleEndian(record[24..], count);
        BinaryPrimitives.WriteUInt64LittleEndian(record[32..], count);
        BinaryPrimitives.WriteUInt64LittleEndian(record[40..], BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(eocd + 12)));
        BinaryPrimitives.WriteUInt64LittleEndian(record[48..], BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(eocd + 16)));
        var locator = result.AsSpan(eocd + 56, 20);
        BinaryPrimitives.WriteUInt32LittleEndian(locator, 0x07064b50);
        BinaryPrimitives.WriteUInt64LittleEndian(locator[8..], (ulong)eocd);
        BinaryPrimitives.WriteUInt32LittleEndian(locator[16..], 1);
        bytes.AsSpan(eocd).CopyTo(result.AsSpan(eocd + 76));
        result.AsSpan(eocd + 76 + 8, 12).Fill(255);
        return result;
    }

    private sealed class Workspace : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "desktop-pet-zip-tests-" + Guid.NewGuid().ToString("N"));
        public string Managed => Path.Combine(_root, "managed");
        public Workspace() => Directory.CreateDirectory(Managed);
        public SkinCatalog Catalog() => new(Path.Combine(_root, "default"), Managed);
        public string WriteZip(int count, bool directories = false, string prefix = "", string comment = "", string archiveComment = "")
        {
            var path = Path.Combine(_root, "skin.zip");
            using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
            archive.Comment = archiveComment;
            for (var i = 0; i < count; i++)
            {
                var entry = archive.CreateEntry(directories ? $"d{i}/" : $"{prefix}Idle/frame{i}.png");
                entry.Comment = comment;
                if (!directories) { using var output = entry.Open(); output.Write(Png()); }
            }
            return path;
        }
        public void Dispose() => Directory.Delete(_root, recursive: true);
        private static byte[] Png()
        {
            using var output = new MemoryStream();
            output.Write([137, 80, 78, 71, 13, 10, 26, 10]);
            var header = new byte[13];
            BinaryPrimitives.WriteUInt32BigEndian(header, 32);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), 32);
            header[8] = 8; header[9] = 6;
            Chunk(output, "IHDR", header);
            using var compressed = new MemoryStream();
            using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, true)) zlib.Write(new byte[32 * 129]);
            Chunk(output, "IDAT", compressed.ToArray());
            Chunk(output, "IEND", []);
            return output.ToArray();
        }
        private static void Chunk(Stream output, string name, byte[] data)
        {
            var type = System.Text.Encoding.ASCII.GetBytes(name);
            Span<byte> value = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(value, (uint)data.Length);
            output.Write(value); output.Write(type); output.Write(data);
            var crc = 0xFFFFFFFFu;
            foreach (var item in type.Concat(data))
            {
                crc ^= item;
                for (var i = 0; i < 8; i++) crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xEDB88320u : 0);
            }
            BinaryPrimitives.WriteUInt32BigEndian(value, ~crc); output.Write(value);
        }
    }
}
