// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;

namespace ReconFormat.Msgpack;

/// <summary>
/// A msgpack <c>ext</c> value, kept opaque. Recon defines no ext types
/// (CLARIFICATIONS.md 2.3.2); one is decoded as this so that it survives a
/// round trip rather than stopping a whole file from opening.
/// </summary>
public sealed class MsgpackExt : IEquatable<MsgpackExt>
{
    /// <summary>Creates an ext value.</summary>
    /// <param name="type">The application type, -128 to 127 (negative types are reserved by msgpack).</param>
    /// <param name="data">The payload; not copied.</param>
    public MsgpackExt(sbyte type, byte[] data)
    {
        Type = type;
        Data = data ?? throw new ArgumentNullException(nameof(data));
    }

    /// <summary>The ext type.</summary>
    public sbyte Type { get; }

    /// <summary>The payload.</summary>
    public byte[] Data { get; }

    /// <inheritdoc/>
    public bool Equals(MsgpackExt? other)
    {
        if (other is null || other.Type != Type || other.Data.Length != Data.Length) return false;
        for (int i = 0; i < Data.Length; i++)
        {
            if (Data[i] != other.Data[i]) return false;
        }
        return true;
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as MsgpackExt);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        int h = Type;
        foreach (byte x in Data) h = (h * 31) + x;
        return h;
    }

    /// <inheritdoc/>
    public override string ToString() => "ext(" + Type + ", " + Data.Length + " bytes)";
}
