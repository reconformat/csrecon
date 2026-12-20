// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
namespace ReconFormat;

/// <summary>
/// Constants of the recon formats (recon-spec CLARIFICATIONS.md section 1.1).
/// </summary>
public static class Recon
{
    /// <summary>The 14 ASCII bytes a wall file starts with.</summary>
    public const string WallIdentifier = "recon:wall:v01";

    /// <summary>The 14 ASCII bytes a meld file starts with.</summary>
    public const string MeldIdentifier = "recon:meld:v01";

    /// <summary>The length of either identifier in bytes.</summary>
    public const int IdentifierLength = 14;

    /// <summary>
    /// Where the msgpack header starts: after the identifier and the 4-byte
    /// big-endian header length.
    /// </summary>
    public const int HeaderOffset = 18;
}
