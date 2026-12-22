using System.Buffers.Binary;
using System.IO.Compression;
using Xpleria.Xraypro.Core;

namespace Xpleria.Xraypro.Geo.Map;

// The bounding box of an extract, from the first block of the file. The stream reader of the
// package does not give it. Format: https://wiki.openstreetmap.org/wiki/PBF_Format
internal static class PbfHeader
{
    public static GeoBounds? ReadBounds(Stream stream)
    {
        Span<byte> length = stackalloc byte[4];
        stream.ReadExactly(length);
        byte[] header = Read(stream, BinaryPrimitives.ReadInt32BigEndian(length));
        byte[] blob = Read(stream, checked((int)Number(header, 3)));
        byte[] block = Field(blob, 1);
        if (block.Length == 0)
        {
            using var packed = new ZLibStream(new MemoryStream(Field(blob, 3)), CompressionMode.Decompress);
            using var plain = new MemoryStream();
            packed.CopyTo(plain);
            block = plain.ToArray();
        }

        byte[] box = Field(block, 1);
        if (box.Length == 0)
        {
            return null;
        }

        double Degrees(int field)
        {
            ulong raw = Number(box, field);
            return ((long)(raw >> 1) ^ -(long)(raw & 1)) / 1e9;
        }

        return new GeoBounds(Degrees(4), Degrees(1), Degrees(3), Degrees(2));
    }

    private static byte[] Read(Stream stream, int count)
    {
        if (count is < 0 or > 64 * 1024 * 1024)
        {
            throw new InvalidDataException("A block of the PBF file has no valid length.");
        }

        var bytes = new byte[count];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static ulong Number(byte[] message, int wanted) => Find(message, wanted).Number;

    private static byte[] Field(byte[] message, int wanted) => Find(message, wanted).Bytes ?? [];

    private static (ulong Number, byte[]? Bytes) Find(byte[] message, int wanted)
    {
        int at = 0;
        ulong Varint()
        {
            ulong value = 0;
            for (int shift = 0; shift < 64 && at < message.Length; shift += 7)
            {
                byte next = message[at++];
                value |= (ulong)(next & 0x7F) << shift;
                if (next < 0x80)
                {
                    return value;
                }
            }

            throw new InvalidDataException("The header of the PBF file is cut off.");
        }

        while (at < message.Length)
        {
            ulong key = Varint();
            ulong number = 0;
            byte[]? bytes = null;
            switch (key & 7)
            {
                case 0:
                    number = Varint();
                    break;
                case 2:
                    int count = checked((int)Varint());
                    bytes = message.AsSpan(at, count).ToArray();
                    at += count;
                    break;
                default:
                    throw new InvalidDataException("The header of the PBF file has an unknown field kind.");
            }

            if (key >> 3 == (ulong)wanted)
            {
                return (number, bytes);
            }
        }

        return (0, null);
    }
}
