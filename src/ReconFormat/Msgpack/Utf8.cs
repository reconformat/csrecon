// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System.Text;

namespace ReconFormat.Msgpack;

/// <summary>
/// UTF-8 decoding that never fails (CLARIFICATIONS.md 2.1.4): each maximal
/// ill-formed subpart becomes one U+FFFD (Unicode 15, section 3.9, table 3-8),
/// as Python's "replace" error handler, TextDecoder (tsrecon) and the Julia and
/// MATLAB implementations do. .NET Framework's own decoder does not follow that
/// practice for every input, so invalid bytes are decoded here rather than by
/// <see cref="Encoding.UTF8"/>, which is used only for valid input (where every
/// runtime agrees).
/// </summary>
internal static class Utf8
{
    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static string Decode(byte[] b, int start, int count)
    {
        if (count == 0) return string.Empty;
        int end = start + count;
        int i = start;
        while (i < end && b[i] < 0x80) i++;
        if (i == end)
        {
            // ASCII, the usual case for names
            var chars = new char[count];
            for (int k = 0; k < count; k++) chars[k] = (char)b[start + k];
            return new string(chars);
        }
        if (IsValid(b, i, end)) return Encoding.UTF8.GetString(b, start, count);
        return DecodeReplacing(b, start, end);
    }

    /// <summary>Encodes a string, refusing unpaired surrogates (they have no UTF-8 form).</summary>
    public static byte[] Encode(string s) => Strict.GetBytes(s);

    /// <summary>Encodes into a buffer at an index (which the caller has sized with <see cref="ByteCount"/>).</summary>
    public static int Encode(string s, byte[] buffer, int index) => Strict.GetBytes(s, 0, s.Length, buffer, index);

    /// <summary>The number of bytes a string encodes to, refusing unpaired surrogates.</summary>
    public static int ByteCount(string s) => Strict.GetByteCount(s);

    /// <summary>
    /// The length of the well-formed sequence starting at <paramref name="i"/>,
    /// or minus the length of its maximal ill-formed subpart (at least 1).
    /// </summary>
    private static int Sequence(byte[] b, int i, int end)
    {
        byte lead = b[i];
        if (lead < 0x80) return 1;
        int need;
        byte lo = 0x80, hi = 0xBF; // the range allowed for the second byte
        if (lead >= 0xC2 && lead <= 0xDF) need = 1;
        else if (lead == 0xE0) { need = 2; lo = 0xA0; }
        else if (lead >= 0xE1 && lead <= 0xEC) need = 2;
        else if (lead == 0xED) { need = 2; hi = 0x9F; }
        else if (lead >= 0xEE && lead <= 0xEF) need = 2;
        else if (lead == 0xF0) { need = 3; lo = 0x90; }
        else if (lead >= 0xF1 && lead <= 0xF3) need = 3;
        else if (lead == 0xF4) { need = 3; hi = 0x8F; }
        else return -1; // 80..C1, F5..FF can never start a sequence
        for (int k = 1; k <= need; k++)
        {
            if (i + k >= end) return -k;
            byte c = b[i + k];
            bool ok = k == 1 ? c >= lo && c <= hi : c >= 0x80 && c <= 0xBF;
            if (!ok) return -k;
        }
        return need + 1;
    }

    private static bool IsValid(byte[] b, int i, int end)
    {
        while (i < end)
        {
            int n = Sequence(b, i, end);
            if (n < 0) return false;
            i += n;
        }
        return true;
    }

    private static string DecodeReplacing(byte[] b, int i, int end)
    {
        var sb = new StringBuilder(end - i);
        while (i < end)
        {
            int n = Sequence(b, i, end);
            if (n < 0)
            {
                sb.Append('�');
                i -= n;
            }
            else
            {
                sb.Append(n == 1 ? ((char)b[i]).ToString() : Encoding.UTF8.GetString(b, i, n));
                i += n;
            }
        }
        return sb.ToString();
    }
}
