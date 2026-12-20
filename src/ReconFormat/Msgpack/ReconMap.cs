// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Collections;
using System.Collections.Generic;

namespace ReconFormat.Msgpack;

/// <summary>
/// A msgpack map: entries in file order, keys of any type. Setting a key that
/// is already present keeps its position and replaces its value, so a map with
/// a repeated key reads as Python's dict does: first position, last value.
/// Keys are compared as Python compares them: <c>1</c>, <c>1.0</c> and
/// <c>true</c> are one key; strings ordinally, with no normalisation.
/// </summary>
public sealed class ReconMap : IEnumerable<KeyValuePair<object?, object?>>
{
    private const int IndexFrom = 9;

    private readonly List<object?> _keys;
    private readonly List<object?> _values;
    private Dictionary<object, int>? _index;
    private int _nullKey = -1;

    /// <summary>Creates an empty map.</summary>
    public ReconMap()
    {
        _keys = new List<object?>();
        _values = new List<object?>();
    }

    /// <summary>Creates an empty map with room for some entries.</summary>
    public ReconMap(int capacity)
    {
        _keys = new List<object?>(capacity);
        _values = new List<object?>(capacity);
    }

    /// <summary>The number of entries.</summary>
    public int Count => _keys.Count;

    /// <summary>The keys, in order.</summary>
    public IReadOnlyList<object?> Keys => _keys;

    /// <summary>The values, in the order of their keys.</summary>
    public IReadOnlyList<object?> Values => _values;

    /// <summary>
    /// Gets or sets the value of a key. Getting an absent key throws
    /// <see cref="KeyNotFoundException"/>; setting one adds it at the end.
    /// </summary>
    public object? this[object? key]
    {
        get => TryGetValue(key, out object? value) ? value : throw new KeyNotFoundException("No key " + key);
        set => Set(key, value);
    }

    /// <summary>Whether the map has a key.</summary>
    public bool ContainsKey(object? key) => Find(key) >= 0;

    /// <summary>Looks a key up.</summary>
    public bool TryGetValue(object? key, out object? value)
    {
        int i = Find(key);
        value = i >= 0 ? _values[i] : null;
        return i >= 0;
    }

    /// <summary>The value of a key, or null if it is absent (as it is when nil).</summary>
    public object? GetValueOrDefault(object? key) => TryGetValue(key, out object? value) ? value : null;

    /// <summary>
    /// Sets a key's value: an existing key keeps its position, a new one is
    /// added at the end.
    /// </summary>
    public void Set(object? key, object? value)
    {
        int i = Find(key);
        if (i >= 0)
        {
            _values[i] = value;
            return;
        }
        int at = _keys.Count;
        _keys.Add(key);
        _values.Add(value);
        if (key is null) _nullKey = at;
        else if (_index != null) _index[key] = at;
        else if (_keys.Count >= IndexFrom) BuildIndex();
    }

    /// <summary>Adds an entry, as <see cref="Set"/> (for collection initialisers).</summary>
    public void Add(object? key, object? value) => Set(key, value);

    /// <summary>The entry at a position.</summary>
    public KeyValuePair<object?, object?> EntryAt(int index) => new(_keys[index], _values[index]);

    /// <inheritdoc/>
    public IEnumerator<KeyValuePair<object?, object?>> GetEnumerator()
    {
        for (int i = 0; i < _keys.Count; i++) yield return new KeyValuePair<object?, object?>(_keys[i], _values[i]);
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private int Find(object? key)
    {
        if (key is null) return _nullKey;
        if (_index != null) return _index.TryGetValue(key, out int i) ? i : -1;
        var cmp = KeyComparer.Instance;
        for (int i = 0; i < _keys.Count; i++)
        {
            if (cmp.Equals(_keys[i], key)) return i;
        }
        return -1;
    }

    private void BuildIndex()
    {
        _index = new Dictionary<object, int>(_keys.Count * 2, KeyComparer.Instance);
        for (int i = 0; i < _keys.Count; i++)
        {
            object? k = _keys[i];
            if (k != null && !_index.ContainsKey(k)) _index[k] = i;
        }
    }

    /// <inheritdoc/>
    public override string ToString() => "ReconMap(" + Count + " entries)";
}
