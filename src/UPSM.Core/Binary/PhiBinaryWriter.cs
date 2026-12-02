using System.Buffers.Binary;
using System.Text;

namespace UPSM.Core.Binary;

/// <summary>
/// Sequential binary writer with transparent LSB-first bit-packing support,
/// matching UPSM/core/phi_struct.py Writer.
/// </summary>
public sealed class PhiBinaryWriter
{
    private readonly List<byte> _buf = new();
    private byte _bitByte;
    private bool _bitActive;
    private int _bitIndex;

    public void WriteBit(int value)
    {
        if (!_bitActive || _bitIndex >= 8)
        {
            FlushBits();
            _bitByte = 0;
            _bitActive = true;
            _bitIndex = 0;
        }
        int mask = 1 << _bitIndex;
        _bitByte = (byte)((_bitByte & ~mask) | ((value != 0 ? 1 : 0) << _bitIndex));
        _bitIndex++;
    }

    public void WriteBit(bool value) => WriteBit(value ? 1 : 0);

    public void FlushBits()
    {
        if (_bitActive)
        {
            _bitActive = false;
            _bitIndex = 0;
            _buf.Add(_bitByte);
            _bitByte = 0;
        }
    }

    public void WriteBits(IReadOnlyList<int> bits)
    {
        FlushBits();
        byte b = 0;
        int limit = Math.Min(8, bits.Count);
        for (int i = 0; i < limit; i++)
        {
            if (bits[i] != 0)
                b |= (byte)(1 << i);
        }
        _buf.Add(b);
    }

    public void WriteByte(byte value)
    {
        FlushBits();
        _buf.Add(value);
    }

    public void WriteBytes(ReadOnlySpan<byte> bytes)
    {
        FlushBits();
        for (int i = 0; i < bytes.Length; i++)
            _buf.Add(bytes[i]);
    }

    public void WriteNibbleLow(int value)
    {
        FlushBits();
        _buf.Add((byte)(value & 0x0F));
    }

    public void WriteNibbleHigh(int value)
    {
        FlushBits();
        if (_buf.Count == 0)
            throw new InvalidOperationException("WriteNibbleHigh called before WriteNibbleLow.");
        _buf[^1] = (byte)((_buf[^1] & 0x0F) | ((value & 0x0F) << 4));
    }

    public void WriteUInt16(int value)
    {
        FlushBits();
        ushort clamped = (ushort)Math.Clamp(value, 0, ushort.MaxValue);
        Span<byte> tmp = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(tmp, clamped);
        _buf.Add(tmp[0]);
        _buf.Add(tmp[1]);
    }

    public void WriteUInt32(long value)
    {
        FlushBits();
        uint clamped = (uint)Math.Clamp(value, 0, uint.MaxValue);
        Span<byte> tmp = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(tmp, clamped);
        _buf.Add(tmp[0]);
        _buf.Add(tmp[1]);
        _buf.Add(tmp[2]);
        _buf.Add(tmp[3]);
    }

    public void WriteSingle(float value)
    {
        FlushBits();
        Span<byte> tmp = stackalloc byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(tmp, value);
        _buf.Add(tmp[0]);
        _buf.Add(tmp[1]);
        _buf.Add(tmp[2]);
        _buf.Add(tmp[3]);
    }

    public void WriteVarInt(int value)
    {
        FlushBits();
        int v = Math.Max(0, value);
        if (v > 127)
        {
            _buf.Add((byte)((v & 0x7F) | 0x80));
            _buf.Add((byte)((v >> 7) & 0xFF));
        }
        else
        {
            _buf.Add((byte)v);
        }
    }

    public void WriteString(string? value)
    {
        FlushBits();
        byte[] utf8 = Encoding.UTF8.GetBytes(value ?? string.Empty);
        WriteVarInt(utf8.Length);
        WriteBytes(utf8);
    }

    public void WriteMoney(IReadOnlyList<int> money)
    {
        for (int i = 0; i < 5; i++)
        {
            WriteVarInt(i < money.Count ? money[i] : 0);
        }
    }

    public void WriteTriple(IReadOnlyList<int> triple)
    {
        for (int i = 0; i < 3; i++)
        {
            WriteUInt16(i < triple.Count ? triple[i] : 0);
        }
    }

    public byte[] ToArray()
    {
        FlushBits();
        return _buf.ToArray();
    }
}
