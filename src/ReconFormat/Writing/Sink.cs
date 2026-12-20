// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.IO;

namespace ReconFormat.Writing;

/// <summary>Where a writer's bytes go: appended (walls) or at absolute offsets (melds).</summary>
internal abstract class Sink : IDisposable
{
    /// <summary>Whether <see cref="WriteAt"/> works.</summary>
    public abstract bool Positional { get; }

    /// <summary>Appends bytes after everything written so far.</summary>
    public abstract void Append(byte[] buffer, int offset, int count);

    /// <summary>Writes bytes at an offset from the start of the file.</summary>
    public abstract void WriteAt(long position, byte[] buffer, int offset, int count);

    /// <summary>Pushes buffered bytes on (to the operating system, for a file).</summary>
    public virtual void Flush() { }

    public virtual void Dispose() { }

    public static Sink ForFile(string path)
    {
        if (path is null) throw new ArgumentNullException(nameof(path));
        // Shared for reading, so that a wall still being written can be read
        var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16);
        return new StreamSink(stream, leaveOpen: false);
    }
}

/// <summary>A stream; the file starts at the stream's position when the sink is made.</summary>
internal sealed class StreamSink : Sink
{
    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private readonly long _origin;
    private readonly bool _seekable;

    public StreamSink(Stream stream, bool leaveOpen)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        if (!stream.CanWrite) throw new ArgumentException("The stream cannot be written", nameof(stream));
        _leaveOpen = leaveOpen;
        _seekable = stream.CanSeek;
        _origin = _seekable ? stream.Position : 0;
    }

    public override bool Positional => _seekable;

    public override void Append(byte[] buffer, int offset, int count) => _stream.Write(buffer, offset, count);

    public override void WriteAt(long position, byte[] buffer, int offset, int count)
    {
        if (!_seekable) throw new NotSupportedException("The stream cannot seek");
        long at = _origin + position;
        if (_stream.Position != at) _stream.Position = at;
        _stream.Write(buffer, offset, count);
    }

    public override void Flush() => _stream.Flush();

    public override void Dispose()
    {
        if (_leaveOpen) _stream.Flush();
        else _stream.Dispose();
    }
}

/// <summary>A callback given each run of bytes to append.</summary>
internal sealed class AppendCallbackSink : Sink
{
    private readonly Action<byte[], int, int> _write;

    public AppendCallbackSink(Action<byte[], int, int> write) => _write = write ?? throw new ArgumentNullException(nameof(write));

    public override bool Positional => false;

    public override void Append(byte[] buffer, int offset, int count) => _write(buffer, offset, count);

    public override void WriteAt(long position, byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>A callback given each run of bytes with the offset it goes at.</summary>
internal sealed class PositionalCallbackSink : Sink
{
    private readonly Action<long, byte[], int, int> _writeAt;
    private long _end;

    public PositionalCallbackSink(Action<long, byte[], int, int> writeAt) => _writeAt = writeAt ?? throw new ArgumentNullException(nameof(writeAt));

    public override bool Positional => true;

    public override void Append(byte[] buffer, int offset, int count)
    {
        _writeAt(_end, buffer, offset, count);
        _end += count;
    }

    public override void WriteAt(long position, byte[] buffer, int offset, int count)
    {
        _writeAt(position, buffer, offset, count);
        _end = Math.Max(_end, position + count);
    }
}
