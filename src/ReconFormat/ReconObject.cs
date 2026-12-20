// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System.Threading;
using System.Threading.Tasks;
using ReconFormat.Msgpack;

namespace ReconFormat;

/// <summary>
/// One object of a recon file: named fields that are not rows of a table, such
/// as a simulation's parameters or summary results.
/// </summary>
public abstract class ReconObject
{
    private protected ReconObject(string name, ReconMap metadata)
    {
        Name = name;
        Metadata = metadata;
    }

    /// <summary>The object's name.</summary>
    public string Name { get; }

    /// <summary>The object's metadata (empty if there is none). Shared: do not change it.</summary>
    public ReconMap Metadata { get; }

    /// <summary>
    /// Whether the fields can be read: false for a meld object whose location
    /// was never written (CLARIFICATIONS.md 6.4).
    /// </summary>
    public abstract bool IsAvailable { get; }

    /// <summary>
    /// Reads the object's fields: for a wall, its field entries applied in file
    /// order (a later value replaces an earlier one); for a meld, its block. The
    /// map is the caller's own.
    /// </summary>
    /// <exception cref="MissingDataException">The fields are not in the file (6.4).</exception>
    /// <exception cref="UnsupportedCodecException">The meld uses a codec this library cannot decompress (7.5).</exception>
    /// <exception cref="ReconFormatException">The data is damaged.</exception>
    public abstract ReconMap GetFields();

    /// <summary>Asynchronously reads the object's fields (see <see cref="GetFields"/>).</summary>
    public abstract Task<ReconMap> GetFieldsAsync(CancellationToken cancellationToken = default);

    /// <inheritdoc/>
    public override string ToString() => Name;
}
