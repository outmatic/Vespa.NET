using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace Vespa.Models.Tensors;

/// <summary>Decodes hex-encoded tensor cells using their declared numeric type.</summary>
internal readonly ref struct TensorHexDecoder
{
    private readonly ReadOnlySpan<byte> _utf8;
    private readonly string? _text;

    internal TensorHexDecoder(string text) => _text = text;

    internal TensorHexDecoder(ref Utf8JsonReader reader)
    {
        if (reader.HasValueSequence || reader.ValueIsEscaped || !Ascii.IsValid(reader.ValueSpan))
            _text = reader.GetString();
        else
            _utf8 = reader.ValueSpan;
    }

    /// <summary>
    /// Decodes the documented hex string form for dense tensor values: each cell is the
    /// big-endian bit pattern of its value — 2 hex digits for int8, 4 for bfloat16,
    /// 8 for float, 16 for double. A type specification is required to determine cell width.
    /// </summary>
    internal Array Decode(string? tensorType, Type valueType)
    {
        if (tensorType is null)
            throw new JsonException(
                "Hex tensor values require a tensor type. Use [VespaTensor] on the model property, " +
                "configure VespaTensorConverter with a type, or request the self-describing 'hex' format instead of 'hex-value'.");

        if (valueType == typeof(sbyte))
        {
            var values = new sbyte[CellCount(2)];
            for (var i = 0; i < values.Length; i++)
                values[i] = unchecked((sbyte)ParseCell<uint>(i, 2));

            return values;
        }

        // bfloat16 is stored in memory as float but hex-encoded as 2 bytes
        // (the upper half of the float32 bit pattern).
        if (tensorType.Contains("<bfloat16>", StringComparison.Ordinal))
        {
            var values = new float[CellCount(4)];
            for (var i = 0; i < values.Length; i++)
                values[i] = BitConverter.UInt32BitsToSingle(ParseCell<uint>(i, 4) << 16);

            return values;
        }

        if (valueType == typeof(float))
            return DecodeFloats();

        var doubles = new double[CellCount(16)];
        for (var i = 0; i < doubles.Length; i++)
            doubles[i] = BitConverter.UInt64BitsToDouble(ParseCell<ulong>(i, 16));

        return doubles;
    }

    internal float[] DecodeFloats()
    {
        var values = new float[CellCount(8)];
        for (var i = 0; i < values.Length; i++)
            values[i] = BitConverter.UInt32BitsToSingle(ParseCell<uint>(i, 8));

        return values;
    }

    private int CellCount(int digitsPerCell)
    {
        var length = _text?.Length ?? _utf8.Length;
        if (length % digitsPerCell != 0)
            throw new JsonException($"Hex tensor value length {length} is not a multiple of {digitsPerCell} hex digits per cell");

        return length / digitsPerCell;
    }

    private T ParseCell<T>(int index, int width) where T : struct, IBinaryInteger<T>
    {
        var start = index * width;
        var valid = _text is null
            ? T.TryParse(_utf8.Slice(start, width), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)
            : T.TryParse(_text.AsSpan(start, width), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        if (valid)
            return value;
        var digits = _text?.Substring(start, width) ?? Encoding.UTF8.GetString(_utf8.Slice(start, width));

        throw new JsonException($"Invalid hex digits in tensor value: '{digits}'");
    }
}
