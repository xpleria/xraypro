namespace Xpleria.Xraypro.Geo.Map;

internal static class PbfError
{
    public static InvalidDataException Damaged(string what) => new($"The PBF file is damaged: {what}.");
}

/// <summary>One field of a protobuf message. A length-delimited value is a slice of the message's array.</summary>
internal readonly record struct ProtoField(int Number, int Wire, ulong Value, int Start, int Length)
{
    public const int VarintWire = 0;
    public const int BytesWire = 2;

    public ulong Varint() => Wire == VarintWire ? Value : throw WrongWire();

    public long Signed() => ProtoReader.ZigZag(Varint());

    public ProtoReader Message(byte[] data) =>
        Wire == BytesWire ? new ProtoReader(data, Start, Length) : throw WrongWire();

    public ReadOnlySpan<byte> Bytes(byte[] data) =>
        Wire == BytesWire ? data.AsSpan(Start, Length) : throw WrongWire();

    // A known field of another wire type is not skipped: that could lose objects without a word.
    public InvalidDataException WrongWire() => PbfError.Damaged($"field {Number} has the wrong wire type");
}

/// <summary>Walks the fields of one message. A copy walks on independently.</summary>
internal struct ProtoReader(byte[] data, int start, int length)
{
    private const int MaxGroupDepth = 64;

    private readonly int _end = start + length;
    private int _position = start;

    public static long ZigZag(ulong value) => (long)(value >> 1) ^ -(long)(value & 1);

    public static ulong ReadVarint(byte[] data, ref int position, int end)
    {
        ulong value = 0;
        for (int shift = 0; shift < 70; shift += 7)
        {
            if (position >= end)
            {
                throw PbfError.Damaged("a number is cut off");
            }

            byte next = data[position++];
            if (shift == 63 && next > 1)
            {
                break;
            }

            value |= (ulong)(next & 0x7F) << shift;
            if (next < 0x80)
            {
                return value;
            }
        }

        throw PbfError.Damaged("a number is longer than 64 bits");
    }

    /// <summary>
    /// The next field. A group, which is obsolete, is passed over as a whole and given as one field without a value,
    /// so that a known field written as a group is refused like any other wrong wire type.
    /// </summary>
    public bool Next(out ProtoField field)
    {
        if (_position >= _end)
        {
            field = default;
            return false;
        }

        field = ReadOne();
        if (field.Wire == 3)
        {
            SkipGroup(field.Number);
        }
        else if (field.Wire == 4)
        {
            throw PbfError.Damaged("a group ends that never started");
        }

        return true;
    }

    private void SkipGroup(int number)
    {
        Span<int> open = stackalloc int[MaxGroupDepth];
        open[0] = number;
        int depth = 1;
        while (depth > 0)
        {
            ProtoField field = ReadOne();
            if (field.Wire == 3)
            {
                if (depth == MaxGroupDepth)
                {
                    throw PbfError.Damaged("groups are nested too deeply");
                }

                open[depth++] = field.Number;
            }
            else if (field.Wire == 4 && open[--depth] != field.Number)
            {
                throw PbfError.Damaged("the start and end of a group do not match");
            }
        }
    }

    private ProtoField ReadOne()
    {
        ulong key = ReadVarint(data, ref _position, _end);
        if (key > uint.MaxValue || key >> 3 == 0)
        {
            throw PbfError.Damaged("a field has no valid number");
        }

        int number = (int)(key >> 3);
        int wire = (int)(key & 7);
        switch (wire)
        {
            case 0:
                return new ProtoField(number, wire, ReadVarint(data, ref _position, _end), 0, 0);
            case 1:
                Skip(8);
                return new ProtoField(number, wire, 0, 0, 0);
            case 2:
                ulong size = ReadVarint(data, ref _position, _end);
                if (size > (ulong)(_end - _position))
                {
                    throw PbfError.Damaged("a length reaches beyond the end of its message");
                }

                _position += (int)size;
                return new ProtoField(number, wire, 0, _position - (int)size, (int)size);
            case 3:
            case 4:
                return new ProtoField(number, wire, 0, 0, 0);
            case 5:
                Skip(4);
                return new ProtoField(number, wire, 0, 0, 0);
            default:
                throw PbfError.Damaged("a field has an unknown wire type");
        }
    }

    private void Skip(int count)
    {
        if (count > _end - _position)
        {
            throw PbfError.Damaged("a field is cut off");
        }

        _position += count;
    }
}

/// <summary>The numbers of one repeated field, whether packed, unpacked or in several pieces.</summary>
internal struct RepeatedVarints(byte[] data, ProtoReader message, int number)
{
    private ProtoReader _message = message;
    private int _position;
    private int _end;

    public bool TryNext(out ulong value)
    {
        while (_position >= _end)
        {
            if (!_message.Next(out ProtoField field))
            {
                value = 0;
                return false;
            }

            if (field.Number != number)
            {
                continue;
            }

            if (field.Wire == ProtoField.VarintWire)
            {
                value = field.Value;
                return true;
            }

            if (field.Wire != ProtoField.BytesWire)
            {
                throw field.WrongWire();
            }

            _position = field.Start;
            _end = field.Start + field.Length;
        }

        value = ProtoReader.ReadVarint(data, ref _position, _end);
        return true;
    }

    /// <summary>How many numbers there are in all. Only for a reader that has not started.</summary>
    public readonly int Count()
    {
        ProtoReader message = _message;
        int count = 0;
        while (message.Next(out ProtoField field))
        {
            if (field.Number != number)
            {
                continue;
            }

            if (field.Wire == ProtoField.VarintWire)
            {
                count++;
                continue;
            }

            ReadOnlySpan<byte> packed = field.Bytes(data);
            if (packed.Length > 0 && packed[^1] >= 0x80)
            {
                throw PbfError.Damaged("a number is cut off");
            }

            foreach (byte next in packed)
            {
                if (next < 0x80)
                {
                    count++;
                }
            }
        }

        return count;
    }
}
