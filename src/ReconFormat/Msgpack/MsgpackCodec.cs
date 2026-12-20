// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
namespace ReconFormat.Msgpack;

/// <summary>One-call msgpack decoding and encoding.</summary>
public static class MsgpackCodec
{
    /// <summary>
    /// Decodes one msgpack value that fills the array exactly (see
    /// <see cref="MsgpackReader"/> for the types it decodes to).
    /// </summary>
    /// <exception cref="ReconFormatException">The data is not one complete msgpack value.</exception>
    public static object? Decode(byte[] data) => Decode(data, 0, data?.Length ?? 0);

    /// <summary>Decodes one msgpack value that fills a range of an array exactly.</summary>
    /// <exception cref="ReconFormatException">The data is not one complete msgpack value.</exception>
    public static object? Decode(byte[] data, int offset, int count)
    {
        var reader = new MsgpackReader(data, offset, count);
        object? value = reader.Read();
        if (!reader.IsAtEnd)
        {
            throw new ReconFormatException(reader.Remaining + " bytes follow the msgpack value (at byte " + reader.Position + ")");
        }
        return value;
    }

    /// <summary>Encodes one value (see <see cref="MsgpackWriter.WriteValue(object)"/> for the types it takes).</summary>
    public static byte[] Encode(object? value)
    {
        var writer = new MsgpackWriter();
        writer.WriteValue(value);
        return writer.ToArray();
    }
}
