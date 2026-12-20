// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;

namespace ReconFormat;

/// <summary>
/// The base class of every exception this library throws for a problem with
/// recon data or with reaching it. Wrong arguments are reported with the usual
/// <see cref="ArgumentException"/> family instead.
/// </summary>
public class ReconException : Exception
{
    /// <summary>Creates an exception with a message.</summary>
    public ReconException(string message) : base(message) { }

    /// <summary>Creates an exception with a message and the exception that caused it.</summary>
    public ReconException(string message, Exception? innerException) : base(message, innerException) { }
}

/// <summary>
/// The data is not valid recon or msgpack: corrupt, of another format, or
/// breaking a rule of the specification.
/// </summary>
public class ReconFormatException : ReconException
{
    /// <summary>Creates an exception with a message.</summary>
    public ReconFormatException(string message) : base(message) { }

    /// <summary>Creates an exception with a message and the exception that caused it.</summary>
    public ReconFormatException(string message, Exception? innerException) : base(message, innerException) { }
}

/// <summary>
/// The data ends before something it must hold: a file shorter than a range it
/// declares, or a msgpack value cut short.
/// </summary>
public class ReconTruncatedException : ReconFormatException
{
    /// <summary>Creates an exception with a message.</summary>
    public ReconTruncatedException(string message) : base(message) { }
}

/// <summary>
/// A transform string that does not follow the grammar of CLARIFICATIONS.md 8.1.
/// It concerns only the variable that carries it: readers report it and read
/// that variable untransformed or refuse it, never the rest of the file (8.3).
/// </summary>
public class InvalidTransformException : ReconFormatException
{
    /// <summary>Creates an exception for a transform string as found in a file.</summary>
    public InvalidTransformException(string transform)
        : base("Invalid transform \"" + transform + "\": expected \"inv\" or \"aff(scale,offset)\"")
    {
        Transform = transform;
    }

    /// <summary>The transform string as found in the file.</summary>
    public string Transform { get; }
}

/// <summary>
/// A meld's data blocks are stored with a codec this library cannot decompress
/// (CLARIFICATIONS.md 7.4, 7.5). The header, with every name and all metadata,
/// can still be read; the data cannot.
/// </summary>
public class UnsupportedCodecException : ReconException
{
    /// <summary>Creates an exception for a codec, as the file names it.</summary>
    public UnsupportedCodecException(string codec)
        : base("The data blocks use the codec " + codec + ", which this reader cannot decompress (CLARIFICATIONS.md 7.5)")
    {
        Codec = codec;
    }

    /// <summary>Creates an exception for a codec with a message of its own (a writer refusing a codec it does not write).</summary>
    public UnsupportedCodecException(string codec, string message)
        : base(message)
    {
        Codec = codec;
    }

    /// <summary>The codec as <c>comp</c> names it (a value that is not a string is shown as text).</summary>
    public string Codec { get; }
}

/// <summary>
/// A meld variable's block uses a filter (its <c>f</c>) this library does not
/// know, or a filter in a file whose <c>comp</c> allows none
/// (CLARIFICATIONS.md 7.7). That variable's data cannot be read.
/// </summary>
public class UnsupportedFilterException : ReconException
{
    /// <summary>Creates an exception for a filter on a variable.</summary>
    public UnsupportedFilterException(string filter, string variable, string message) : base(message)
    {
        Filter = filter;
        Variable = variable;
    }

    /// <summary>The filter as <c>f</c> names it.</summary>
    public string Filter { get; }

    /// <summary>The variable that carries it.</summary>
    public string Variable { get; }
}

/// <summary>
/// The data asked for is not in the file: a meld variable or object whose
/// offset or length is not an unsigned integer, as an interrupted writer
/// leaves it (CLARIFICATIONS.md 6.4), or a wall alias of no signal.
/// </summary>
public class MissingDataException : ReconException
{
    /// <summary>Creates an exception with a message.</summary>
    public MissingDataException(string message) : base(message) { }
}

/// <summary>An HTTP request for part of a file failed.</summary>
public class ReconHttpException : ReconException
{
    /// <summary>Creates an exception for a status code, or 0 when there was no response.</summary>
    public ReconHttpException(int statusCode, Uri uri, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
        Uri = uri;
    }

    /// <summary>The response's status code, or 0 if no response arrived.</summary>
    public int StatusCode { get; }

    /// <summary>The URL being read.</summary>
    public Uri Uri { get; }
}

/// <summary>
/// A remote file changed between two requests (its ETag or Last-Modified
/// differs), so parts already read may not belong with parts read now.
/// </summary>
public class SourceChangedException : ReconException
{
    /// <summary>Creates an exception with a message.</summary>
    public SourceChangedException(string message) : base(message) { }
}
