// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Text;

namespace ReconFormat.Tests;

internal static class Hex
{
    public static byte[] Bytes(string hex)
    {
        hex = hex.Replace(" ", string.Empty);
        var b = new byte[hex.Length / 2];
        for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(hex.Substring(2 * i, 2), 16);
        return b;
    }

    public static string Of(byte[] bytes)
    {
        var sb = new StringBuilder(bytes.Length * 2);
        foreach (byte x in bytes) sb.Append(x.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    public static byte[] Concat(params byte[][] parts)
    {
        int n = 0;
        foreach (var p in parts) n += p.Length;
        var r = new byte[n];
        int at = 0;
        foreach (var p in parts)
        {
            Buffer.BlockCopy(p, 0, r, at, p.Length);
            at += p.Length;
        }
        return r;
    }

    public static byte[] Repeat(byte value, int count)
    {
        var b = new byte[count];
        for (int i = 0; i < count; i++) b[i] = value;
        return b;
    }
}
