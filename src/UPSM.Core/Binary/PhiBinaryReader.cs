using System.Buffers.Binary;
using System.Text;

namespace UPSM.Core.Binary;

/// <summary>
/// Sequential binary reader with transparent LSB-first bit-packing support,
/// matching UPSM/core/phi_struct.py Reader.
/// </summary>
public sealed class PhiBinaryReader
{
    private readonly byte[] _data;
    private int _pos;
    private byte _bitByte;
    private bool _bitActive;
    private int _bitIndex;

    public PhiBinaryReader(byte[] data, int pos = 0)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _pos = pos;
    }

    public int Position
    {
        get => _pos;
        set
        {
            _pos = value;
            _bitActive = false;
            _bitIndex = 0;
        }
    }

    public int Remaining => _data.Length - _pos;

    public int ReadBit()
    {
        if (!_bitActive || _bitIndex >= 8)
        {
            EnsureAvailable(1);
            _bitByte = _data[_pos++];
            _bitActive = true;
            _bitIndex = 0;
        }
        int val = (_bitByte >> _bitIndex) & 1;
        _bitIndex++;
        return val;
    }

    public bool ReadBitBool() => ReadBit() != 0;

    private void CloseBits()
    {
        _bitActive = false;
        _bitIndex = 0;
    }

    public int[] ReadBits(int length = 8)
    {
        CloseBits();
        EnsureAvailable(1);
        byte b = _data[_pos++];
        var bits = new int[length];
        for (int i = 0; i < length; i++)
        {
            bits[i] = (b >> i) & 1;
        }
        return bits;
    }

    public byte ReadByte()
    {
        CloseBits();
        EnsureAvailable(1);
        return _data[_pos++];
    }

    public byte[] ReadBytes(int count)
    {
        CloseBits();
        EnsureAvailable(count);
        var slice = new byte[count];
        Buffer.BlockCopy(_data, _pos, slice, 0, count);
        _pos += count;
        return slice;
    }

    /// <summary>
    /// Reads the low 4 bits of the current byte. Must be followed immediately by ReadNibbleHigh().
    /// </summary>
    public int ReadNibbleLow()
    {
        CloseBits();
        EnsureAvailable(1);
        return _data[_pos++] & 0x0F;
    }

    /// <summary>
    /// Reads the high 4 bits of the byte previously read by ReadNibbleLow().
    /// </summary>
    public int ReadNibbleHigh()
    {
        CloseBits();
        if (_pos <= 0) throw new InvalidOperationException("ReadNibbleHigh called before ReadNibbleLow.");
        return (_data[_pos - 1] >> 4) & 0x0F;
    }

    public ushort ReadUInt16()
    {
        CloseBits();
        EnsureAvailable(2);
        ushort val = BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(_pos, 2));
        _pos += 2;
        return val;
    }

    public uint ReadUInt32()
    {
        CloseBits();
        EnsureAvailable(4);
        uint val = BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(_pos, 4));
        _pos += 4;
        return val;
    }

    public float ReadSingle()
    {
        CloseBits();
        EnsureAvailable(4);
        float val = BinaryPrimitives.ReadSingleLittleEndian(_data.AsSpan(_pos, 4));
        _pos += 4;
        return val;
    }

    public int ReadVarInt()
    {
        CloseBits();
        EnsureAvailable(1);
        byte b0 = _data[_pos++];
        if (b0 > 127)
        {
            EnsureAvailable(1);
            byte b1 = _data[_pos++];
            return (b0 & 0x7F) | (b1 << 7);
        }
        return b0;
    }

    public string ReadString()
    {
        CloseBits();
        int len = ReadVarInt();
        if (len == 0) return string.Empty;
        EnsureAvailable(len);
        string s = Encoding.UTF8.GetString(_data, _pos, len);
        _pos += len;
        return s;
    }

    public int[] ReadMoney()
    {
        var money = new int[5];
        for (int i = 0; i < 5; i++)
        {
            money[i] = ReadVarInt();
        }
        return money;
    }

    public int[] ReadTriple()
    {
        return new[] { (int)ReadUInt16(), (int)ReadUInt16(), (int)ReadUInt16() };
    }

    private void EnsureAvailable(int count)
    {
        if (_pos + count > _data.Length)
            throw new EndOfStreamException($"Attempted to read {count} byte(s) at offset {_pos}, but buffer length is {_data.Length}.");
    }
}
