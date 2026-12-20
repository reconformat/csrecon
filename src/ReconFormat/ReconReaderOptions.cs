// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using ReconFormat.IO;

namespace ReconFormat;

/// <summary>Which recon format a file is in.</summary>
public enum ReconFileFormat
{
    /// <summary>A <c>wall</c> file: a header, then entries appended while a simulation runs.</summary>
    Wall,

    /// <summary>A <c>meld</c> file: a header locating one block per column and object.</summary>
    Meld,
}

/// <summary>Options for opening a <see cref="ReconReader"/>.</summary>
public sealed class ReconReaderOptions
{
    /// <summary>The default <see cref="CacheSize"/>: 64 MiB.</summary>
    public const long DefaultCacheSize = 64L * 1024 * 1024;

    /// <summary>The default <see cref="MaxBlockSize"/>: 256 MiB.</summary>
    public const int DefaultMaxBlockSize = 256 * 1024 * 1024;

    /// <summary>The largest <see cref="MaxBlockSize"/>: the largest byte array .NET allows.</summary>
    public const int MaxMaxBlockSize = 0x7FFFFFC7 - 1;

    private long _cacheSize = DefaultCacheSize;
    private int _maxBlockSize = DefaultMaxBlockSize;

    internal static readonly ReconReaderOptions Default = new();

    /// <summary>
    /// Whether a source or stream passed in stays open when the reader is
    /// disposed (and, for a wall, once it has been read). Defaults to false: the
    /// reader disposes it. Sources the reader opens itself (from a path or URL)
    /// are always disposed.
    /// </summary>
    public bool LeaveOpen { get; set; }

    /// <summary>
    /// Meld only: roughly how many bytes of decoded columns are kept for reuse
    /// (least recently used first out). Defaults to <see cref="DefaultCacheSize"/>;
    /// 0 turns the cache off.
    /// </summary>
    public long CacheSize
    {
        get => _cacheSize;
        set => _cacheSize = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>
    /// The largest block the reader will hold, in bytes: a meld block as stored
    /// and as decompressed, or one wall entry. A compressed block that would
    /// expand past it is refused with <see cref="ReconFormatException"/>, so a
    /// decompression bomb cannot exhaust memory. Defaults to
    /// <see cref="DefaultMaxBlockSize"/>.
    /// </summary>
    public int MaxBlockSize
    {
        get => _maxBlockSize;
        set => _maxBlockSize = value > 0 && value <= MaxMaxBlockSize ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>Options for the HTTP source when a file is opened from a URL.</summary>
    public HttpSourceOptions? Http { get; set; }
}
