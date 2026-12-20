// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ReconFormat.Msgpack;

namespace ReconFormat;

/// <summary>
/// One table of a recon file: variables (signals and aliases alike) that share
/// rows, such as the results of one simulation sampled at the same times.
/// </summary>
/// <remarks>
/// A wall table's columns are read when the file is opened; a meld table's are
/// read one at a time, when first asked for. Every method is safe to call from
/// several threads at once. The arrays returned are the caller's own; metadata
/// maps are shared and must not be changed.
/// </remarks>
public abstract class ReconTable
{
    private readonly ReconReader _reader;
    private readonly Dictionary<string, VariableInfo> _variables;
    private readonly string[] _names;

    private protected ReconTable(ReconReader reader, string name, ReconMap metadata, List<VariableInfo> variables)
    {
        _reader = reader;
        Name = name;
        Metadata = metadata;
        _variables = new Dictionary<string, VariableInfo>(StringComparer.Ordinal);
        var names = new List<string>(variables.Count);
        foreach (VariableInfo v in variables)
        {
            // A repeated name (against CLARIFICATIONS.md 4.2): the first one counts
            if (_variables.ContainsKey(v.Name)) continue;
            _variables.Add(v.Name, v);
            names.Add(v.Name);
        }
        _names = names.ToArray();
        Variables = Array.AsReadOnly(_names);
    }

    /// <summary>The table's name.</summary>
    public string Name { get; }

    /// <summary>The table's metadata (<c>tmeta</c>; empty if there is none).</summary>
    public ReconMap Metadata { get; }

    /// <summary>
    /// Every variable, signals and aliases alike: for a meld in the writer's
    /// order (<c>vars</c>), for a wall the signals, then the aliases.
    /// </summary>
    public IReadOnlyList<string> Variables { get; }

    /// <summary>Whether the table has a variable of this name.</summary>
    public bool Contains(string variable) => _variables.ContainsKey(variable ?? throw new ArgumentNullException(nameof(variable)));

    /// <summary>A variable's metadata (its <c>vmeta</c> entry; empty if there is none).</summary>
    /// <exception cref="KeyNotFoundException">The table has no such variable.</exception>
    public ReconMap GetVariableMetadata(string variable) => Info(variable).Metadata;

    /// <summary>
    /// A variable's transform string as stored (CLARIFICATIONS.md section 8), or
    /// null if it has none. Values read are already transformed.
    /// </summary>
    /// <exception cref="KeyNotFoundException">The table has no such variable.</exception>
    public string? GetTransform(string variable) => Info(variable).TransformText;

    /// <summary>
    /// Whether a variable's data can be read: false for a meld variable whose
    /// location was never written, as an interrupted writer leaves it
    /// (CLARIFICATIONS.md 6.4), or a wall alias of no signal. Data that is
    /// present but unreadable (an unknown codec or filter, damage) is found only
    /// when it is read.
    /// </summary>
    /// <exception cref="KeyNotFoundException">The table has no such variable.</exception>
    public abstract bool IsAvailable(string variable);

    /// <summary>
    /// Reads a variable's values as doubles, transformed (CLARIFICATIONS.md
    /// section 8): integers are converted (beyond 2^53, rounded), nil is NaN.
    /// </summary>
    /// <exception cref="KeyNotFoundException">The table has no such variable.</exception>
    /// <exception cref="ReconFormatException">A value is not a number or nil, or the data is damaged.</exception>
    /// <exception cref="ReconException">The data cannot be read (see <see cref="GetValues"/>).</exception>
    public double[] GetDoubles(string variable)
    {
        VariableInfo info = Info(variable);
        Transform? t = info.GetTransform();
        return ReadColumn(info).ToDoubles(t, Label(info));
    }

    /// <summary>
    /// Reads a variable's values, transformed (CLARIFICATIONS.md section 8), as
    /// the msgpack types decode (see <see cref="MsgpackReader"/>): a column of
    /// floats gives boxed <see cref="double"/>s (or <see cref="float"/>s).
    /// </summary>
    /// <exception cref="KeyNotFoundException">The table has no such variable.</exception>
    /// <exception cref="MissingDataException">The data is not in the file (<see cref="IsAvailable"/>).</exception>
    /// <exception cref="InvalidTransformException">The variable's transform is not valid (8.3: the variable is refused, the rest of the file is not).</exception>
    /// <exception cref="UnsupportedCodecException">The meld uses a codec this library cannot decompress (7.5).</exception>
    /// <exception cref="UnsupportedFilterException">The variable uses an unknown filter (7.7).</exception>
    /// <exception cref="ReconFormatException">The data is damaged.</exception>
    public object?[] GetValues(string variable)
    {
        VariableInfo info = Info(variable);
        Transform? t = info.GetTransform();
        return ReadColumn(info).ToValues(t);
    }

    /// <summary>Asynchronously reads a variable as doubles (see <see cref="GetDoubles"/>).</summary>
    public async Task<double[]> GetDoublesAsync(string variable, CancellationToken cancellationToken = default)
    {
        VariableInfo info = Info(variable);
        Transform? t = info.GetTransform();
        Column column = await ReadColumnAsync(info, cancellationToken).ConfigureAwait(false);
        return column.ToDoubles(t, Label(info));
    }

    /// <summary>Asynchronously reads a variable's values (see <see cref="GetValues"/>).</summary>
    public async Task<object?[]> GetValuesAsync(string variable, CancellationToken cancellationToken = default)
    {
        VariableInfo info = Info(variable);
        Transform? t = info.GetTransform();
        Column column = await ReadColumnAsync(info, cancellationToken).ConfigureAwait(false);
        return column.ToValues(t);
    }

    /// <inheritdoc/>
    public override string ToString() => Name;

    private protected ReconReader Reader => _reader;

    private protected VariableInfo Info(string variable)
    {
        if (variable is null) throw new ArgumentNullException(nameof(variable));
        if (_variables.TryGetValue(variable, out VariableInfo? info)) return info;
        throw new KeyNotFoundException("Table " + Name + " has no variable " + variable);
    }

    private protected string Label(VariableInfo info) => Name + "." + info.Name;

    /// <summary>The variable's column, untransformed.</summary>
    private protected abstract Column ReadColumn(VariableInfo info);

    /// <summary>The variable's column, untransformed, read asynchronously.</summary>
    private protected abstract Task<Column> ReadColumnAsync(VariableInfo info, CancellationToken cancellationToken);
}

/// <summary>What a table knows of one variable from the header.</summary>
internal class VariableInfo
{
    private readonly object? _transform;
    private Transform? _parsed;
    private int _state; // 0 not parsed, 1 parsed, 2 invalid

    public VariableInfo(string name, ReconMap metadata, object? transform)
    {
        Name = name;
        Metadata = metadata;
        _transform = transform;
        TransformText = transform is string s && s.Replace(" ", "").Length > 0 ? s : null;
        if (transform != null && !(transform is string)) TransformText = Describe.Value(transform);
    }

    public string Name { get; }

    public ReconMap Metadata { get; }

    public string? TransformText { get; }

    /// <summary>The parsed transform, or null for none.</summary>
    /// <exception cref="InvalidTransformException">It is not valid (8.3: this variable is refused).</exception>
    public Transform? GetTransform()
    {
        int state = Volatile.Read(ref _state);
        if (state == 1) return _parsed;
        if (state == 0)
        {
            if (_transform is null || (_transform is string && TransformText is null))
            {
                Volatile.Write(ref _state, 1);
                return null;
            }
            if (_transform is string s && Transform.TryParse(s, out Transform? t))
            {
                _parsed = t;
                Volatile.Write(ref _state, 1);
                return t;
            }
            Volatile.Write(ref _state, 2);
        }
        throw new InvalidTransformException(TransformText ?? "");
    }
}
