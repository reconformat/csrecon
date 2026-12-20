// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using ReconFormat.Msgpack;

namespace ReconFormat.Writing;

/// <summary>Checks and encodings shared by the wall and meld writers.</summary>
internal static class WriterSupport
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>A name as msgpack str bytes, after checking it (CLARIFICATIONS.md 2.1.1, 4.3).</summary>
    public static byte[] EncodeName(string name, string what)
    {
        if (name is null) throw new ArgumentNullException(nameof(name), "A " + what + " name must not be null");
        if (name.Length == 0) throw new ArgumentException("A " + what + " name must not be empty (CLARIFICATIONS.md 4.3)", nameof(name));
        try
        {
            StrictUtf8.GetByteCount(name);
        }
        catch (EncoderFallbackException e)
        {
            throw new ArgumentException("The " + what + " name has an unpaired surrogate, which UTF-8 cannot encode", nameof(name), e);
        }
        var w = new MsgpackWriter(name.Length + 8);
        w.Write(name);
        return w.ToArray();
    }

    /// <summary>A new msgpack writer that refuses ext values, as recon data must (2.3.1).</summary>
    public static MsgpackWriter NewWriter(int capacity = 256) => new(capacity) { RefuseExt = true };

    /// <summary>
    /// A metadata map (or a field entry) encoded as msgpack, or null when
    /// there is none: null and empty maps are left out (3.2, 3.3). Accepts a
    /// <see cref="ReconMap"/>, any <see cref="IDictionary"/>, or an
    /// <see cref="IEnumerable{T}"/> of <c>KeyValuePair&lt;string, object?&gt;</c>;
    /// its keys must be strings (2.3.3).
    /// </summary>
    public static byte[]? EncodeMap(object? map, string what, string paramName)
    {
        if (map is null) return null;
        int count;
        switch (map)
        {
            case ReconMap m:
                foreach (var kv in m) CheckKey(kv.Key, what, paramName);
                count = m.Count;
                break;
            case IDictionary d:
                foreach (DictionaryEntry kv in d) CheckKey(kv.Key, what, paramName);
                count = d.Count;
                break;
            case IEnumerable<KeyValuePair<string, object?>> pairs:
                count = 0;
                foreach (var kv in pairs)
                {
                    CheckKey(kv.Key, what, paramName);
                    count++;
                }
                break;
            default:
                throw new ArgumentException(what + " must be a map (ReconMap, IDictionary or key/value pairs with string keys), not " + map.GetType().FullName, paramName);
        }
        if (count == 0) return null;
        var w = NewWriter();
        try
        {
            w.WriteValue(map);
        }
        catch (ArgumentException e)
        {
            throw new ArgumentException(what + ": " + e.Message, paramName, e);
        }
        return w.ToArray();
    }

    private static void CheckKey(object? key, string what, string paramName)
    {
        if (key is string) return;
        throw new ArgumentException(what + " must have string keys (CLARIFICATIONS.md 2.3.3), not " + Describe.TypeOf(key), paramName);
    }

    /// <summary>The empty map, as msgpack.</summary>
    public static readonly byte[] EmptyMap = { 0x80 };

    /// <summary>A transform checked against 8.1, or null for none (null, empty or spaces).</summary>
    /// <exception cref="InvalidTransformException">It is not in the grammar of 8.1.</exception>
    public static string? CheckTransform(string? transform)
    {
        if (transform is null || transform.Replace(" ", "").Length == 0) return null;
        Transform.Parse(transform); // throws InvalidTransformException
        return transform;
    }
}

/// <summary>A declared signal or alias.</summary>
internal sealed class VariableDefinition
{
    public VariableDefinition(string name, byte[] encodedName, byte[]? metadata, VariableDefinition? signal, string? transform)
    {
        Name = name;
        EncodedName = encodedName;
        Metadata = metadata;
        Signal = signal;
        Transform = transform;
    }

    public string Name { get; }

    public byte[] EncodedName { get; }

    /// <summary>Its <c>vmeta</c> entry, encoded; null for none.</summary>
    public byte[]? Metadata { get; }

    /// <summary>An alias's base signal; null for a signal.</summary>
    public VariableDefinition? Signal { get; }

    public bool IsAlias => Signal != null;

    /// <summary>An alias's transform text, checked; null for none.</summary>
    public string? Transform { get; }

    /// <summary>A signal's position in <c>sigs</c> (walls) or among the signals (melds).</summary>
    public int Index { get; set; }

    // Meld only: where the signal's block went (offset -1: not written)
    public long Offset { get; set; } = -1;

    public long Length { get; set; }

    public bool Shuffled { get; set; }
}

/// <summary>The declarations of one table, shared by both writers.</summary>
internal sealed class TableDefinition
{
    private readonly Dictionary<string, VariableDefinition> _byName = new(StringComparer.Ordinal);

    public TableDefinition(string name, byte[] encodedName, byte[]? metadata)
    {
        Name = name;
        EncodedName = encodedName;
        Metadata = metadata;
    }

    public string Name { get; }

    public byte[] EncodedName { get; }

    public byte[]? Metadata { get; }

    /// <summary>Signals and aliases in declaration order.</summary>
    public List<VariableDefinition> Variables { get; } = new();

    public List<VariableDefinition> Signals { get; } = new();

    public List<VariableDefinition> Aliases { get; } = new();

    public bool TryGet(string name, out VariableDefinition? variable) => _byName.TryGetValue(name, out variable);

    public VariableDefinition AddSignal(string name, object? metadata)
    {
        byte[] encoded = WriterSupport.EncodeName(name, "signal");
        Claim(name);
        var v = new VariableDefinition(name, encoded, WriterSupport.EncodeMap(metadata, "The metadata of " + Name + "." + name, nameof(metadata)), null, null)
        {
            Index = Signals.Count,
        };
        Add(v);
        Signals.Add(v);
        return v;
    }

    public VariableDefinition AddAlias(string name, string of, string? transform, object? metadata)
    {
        byte[] encoded = WriterSupport.EncodeName(name, "alias");
        if (of is null) throw new ArgumentNullException(nameof(of));
        Claim(name);
        if (!_byName.TryGetValue(of, out VariableDefinition? signal) || signal.IsAlias)
        {
            throw new ArgumentException(Name + "." + name + ": " + of + " is not a signal of the table (an alias names a signal declared before it; CLARIFICATIONS.md 5.2.1)", nameof(of));
        }
        string? t = WriterSupport.CheckTransform(transform);
        var v = new VariableDefinition(name, encoded, WriterSupport.EncodeMap(metadata, "The metadata of " + Name + "." + name, nameof(metadata)), signal, t);
        Add(v);
        Aliases.Add(v);
        return v;
    }

    private void Claim(string name)
    {
        if (_byName.ContainsKey(name)) throw new ArgumentException("Table " + Name + " already has a variable " + name + " (CLARIFICATIONS.md 4.2)", nameof(name));
    }

    private void Add(VariableDefinition v)
    {
        _byName.Add(v.Name, v);
        Variables.Add(v);
    }

    /// <summary>Writes <c>vmeta</c>: the variables that have metadata, in declaration order.</summary>
    public void WriteVmeta(MsgpackWriter w)
    {
        int n = 0;
        foreach (var v in Variables) if (v.Metadata != null) n++;
        w.WriteMapHeader(n);
        foreach (var v in Variables)
        {
            if (v.Metadata is null) continue;
            w.WriteRaw(v.EncodedName, 0, v.EncodedName.Length);
            w.WriteRaw(v.Metadata, 0, v.Metadata.Length);
        }
    }
}

/// <summary>The one namespace of tables and objects (4.1), and the writer's state.</summary>
internal sealed class FileDefinition
{
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);

    public void Claim(string name)
    {
        if (!_names.Add(name)) throw new ArgumentException("The file already has a table or object called " + name + " (CLARIFICATIONS.md 4.1)", nameof(name));
    }
}

internal static class RawWrite
{
    public static void Raw(this MsgpackWriter w, byte[] bytes) => w.WriteRaw(bytes, 0, bytes.Length);

    public static void Metadata(this MsgpackWriter w, byte[]? metadata) => w.Raw(metadata ?? WriterSupport.EmptyMap);
}
