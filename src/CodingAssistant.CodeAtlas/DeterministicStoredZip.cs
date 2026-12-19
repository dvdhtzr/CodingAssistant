using System.Text;

namespace CodingAssistant.CodeAtlas;

internal sealed record StoredZipEntry(string Path, byte[] Bytes);

/// <summary>
/// Narrow ZIP32 writer for already validated, bounded ASCII paths and exact UTF-8 bytes.
/// Fixed stored entries, DOS date 2000-01-01, no extra fields, descriptors, comments or platform metadata.
/// The ordinary framework ZIP reader and legacy JS reader can consume the result.
/// </summary>
internal static class DeterministicStoredZip
{
    private const ushort Version = 20;
    private const ushort Date = ((2000 - 1980) << 9) | (1 << 5) | 1;

    internal static byte[] Write(IReadOnlyList<StoredZipEntry> entries)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true);
        var central = new List<(byte[] Name, uint Size, uint Crc, uint Offset)>(entries.Count);
        foreach (var entry in entries)
        {
            var name = Encoding.ASCII.GetBytes(entry.Path);
            var size = checked((uint)entry.Bytes.Length);
            var crc = Crc32(entry.Bytes);
            var offset = checked((uint)buffer.Position);
            central.Add((name, size, crc, offset));

            writer.Write(0x04034b50u);
            WriteCommon(writer, crc, size, name.Length);
            writer.Write(name);
            writer.Write(entry.Bytes);
        }

        var centralStart = checked((uint)buffer.Position);
        foreach (var entry in central)
        {
            writer.Write(0x02014b50u);
            writer.Write(Version); // Fixed MS-DOS creator, not the executing OS.
            WriteCommon(writer, entry.Crc, entry.Size, entry.Name.Length);
            writer.Write((ushort)0); // Comment length.
            writer.Write((ushort)0); // Disk number.
            writer.Write((ushort)0); // Internal attributes.
            writer.Write(0u); // External attributes: no symlink or directory metadata.
            writer.Write(entry.Offset);
            writer.Write(entry.Name);
        }

        var centralLength = checked((uint)buffer.Position - centralStart);
        writer.Write(0x06054b50u);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write(checked((ushort)central.Count));
        writer.Write(checked((ushort)central.Count));
        writer.Write(centralLength);
        writer.Write(centralStart);
        writer.Write((ushort)0);
        writer.Flush();
        return buffer.ToArray();
    }

    private static void WriteCommon(BinaryWriter writer, uint crc, uint size, int nameLength)
    {
        writer.Write(Version);
        writer.Write((ushort)0); // ASCII names; no flags or data descriptor.
        writer.Write((ushort)0); // Stored, never compressed.
        writer.Write((ushort)0); // Midnight, fixed DOS time.
        writer.Write(Date);
        writer.Write(crc);
        writer.Write(size);
        writer.Write(size);
        writer.Write(checked((ushort)nameLength));
        writer.Write((ushort)0); // Extra length.
    }

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        var crc = uint.MaxValue;
        foreach (var value in bytes)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0u);
            }
        }

        return ~crc;
    }
}
