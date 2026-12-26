using System.Numerics;

namespace Xpleria.Xraypro.Geo.Map;

/// <summary>A protobuf message in the making.</summary>
internal sealed class ProtoWriter
{
    private byte[] _data = [];

    public int Length { get; private set; }

    public ReadOnlySpan<byte> Written => _data.AsSpan(0, Length);

    public void Clear() => Length = 0;

    public void Varint(ulong value)
    {
        Reserve(10);
        while (value >= 0x80)
        {
            _data[Length++] = (byte)(value | 0x80);
            value >>= 7;
        }

        _data[Length++] = (byte)value;
    }

    public void Signed(long value) => Varint((ulong)((value << 1) ^ (value >> 63)));

    public void Number(int field, ulong value)
    {
        Varint((ulong)field << 3);
        Varint(value);
    }

    public void SignedNumber(int field, long value)
    {
        Varint((ulong)field << 3);
        Signed(value);
    }

    public void Bytes(int field, ReadOnlySpan<byte> value)
    {
        Varint(((ulong)field << 3) | ProtoField.BytesWire);
        Varint((ulong)value.Length);
        Reserve(value.Length);
        value.CopyTo(_data.AsSpan(Length));
        Length += value.Length;
    }

    /// <summary>A message or a packed list; nothing when it is empty.</summary>
    public void Nested(int field, ProtoWriter value)
    {
        if (value.Length > 0)
        {
            Bytes(field, value.Written);
        }
    }

    public void Append(ProtoWriter other)
    {
        Reserve(other.Length);
        other.Written.CopyTo(_data.AsSpan(Length));
        Length += other.Length;
    }

    private void Reserve(int count)
    {
        if (_data.Length - Length < count)
        {
            int size = (int)Math.Min(BitOperations.RoundUpToPowerOf2((uint)Math.Max(64, Length + count)), Array.MaxLength);
            Array.Resize(ref _data, size);
        }
    }
}
