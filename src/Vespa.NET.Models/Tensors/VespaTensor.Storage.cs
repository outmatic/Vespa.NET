using System.Collections;
using System.Text.Json.Serialization;

namespace Vespa.Models.Tensors;

public sealed partial class VespaTensor
{
#if NET11_0_OR_GREATER
    // Tensor factories and JSON readers populate one slot. Only callers that assign
    // multiple representations need the array. Format selects what to serialize and
    // can change independently of the stored values.
    private union Payload(Array?, IDictionary?, List<TensorBlock>?, List<TensorCell>?, Payload[]);

    private TensorFormat _slot;
    private Payload _payload;

    private object? Read(TensorFormat slot)
    {
        if (_payload.Value is Payload[] slots)
            return slots[(int)slot].Value;

        return slot == _slot ? _payload.Value : null;
    }

    private void Write(TensorFormat slot, Payload payload)
    {
        if (_payload.Value is Payload[] slots)
            slots[(int)slot] = payload;
        else if (_payload.Value is null || slot == _slot)
        {
            _slot = slot;
            _payload = payload;
        }
        else if (payload.Value is not null)
        {
            var values = new Payload[(int)TensorFormat.Verbose + 1];
            values[(int)_slot] = _payload;
            values[(int)slot] = payload;
            _payload = new(values);
        }
    }

    [JsonIgnore]
    internal Array? InternalDenseValues
    {
        get => (Array?)Read(TensorFormat.IndexedDense);
        set => Write(TensorFormat.IndexedDense, new(value));
    }

    [JsonIgnore]
    internal IDictionary? InternalMappedValues
    {
        get => (IDictionary?)Read(TensorFormat.MappedSingle);
        set => Write(TensorFormat.MappedSingle, new(value));
    }

    [JsonIgnore]
    internal IDictionary? InternalMixedSingleSparse
    {
        get => (IDictionary?)Read(TensorFormat.MixedSingleSparse);
        set => Write(TensorFormat.MixedSingleSparse, new(value));
    }

    private List<TensorBlock>? StoredBlocks
    {
        get => (List<TensorBlock>?)Read(TensorFormat.MixedMultiSparse);
        set => Write(TensorFormat.MixedMultiSparse, new(value));
    }

    private List<TensorCell>? StoredCells
    {
        get => (List<TensorCell>?)Read(TensorFormat.Verbose);
        set => Write(TensorFormat.Verbose, new(value));
    }
#else
    [JsonIgnore]
    internal Array? InternalDenseValues { get; set; }
    [JsonIgnore]
    internal IDictionary? InternalMappedValues { get; set; }
    [JsonIgnore]
    internal IDictionary? InternalMixedSingleSparse { get; set; }
    private List<TensorBlock>? StoredBlocks { get; set; }
    private List<TensorCell>? StoredCells { get; set; }
#endif
}
