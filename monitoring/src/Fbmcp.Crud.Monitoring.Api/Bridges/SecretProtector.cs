// Copyright (c) 2026 Ioannis Brant-Ioannidis
// SPDX-License-Identifier: MIT

using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;

namespace Fbmcp.Crud.Monitoring.Api.Bridges;

/// <summary>Encrypts external bridge credentials at rest and verifies inbound webhook signatures.</summary>
public sealed class SecretProtector(IDataProtectionProvider provider)
{
    private readonly IDataProtector _protector = provider.CreateProtector("fbmcp-crud.monitoring.bridge-secrets.v1");

    public string Protect(string plaintext) => _protector.Protect(plaintext);

    public string? Unprotect(string? ciphertext)
    {
        if (string.IsNullOrEmpty(ciphertext))
        {
            return null;
        }
        try
        {
            return _protector.Unprotect(ciphertext);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    public static string ComputeHmacSha256Hex(string secret, string payload)
    {
        byte[] key = Encoding.UTF8.GetBytes(secret);
        byte[] data = Encoding.UTF8.GetBytes(payload);
        return Convert.ToHexStringLower(HMACSHA256.HashData(key, data));
    }

    public static bool FixedTimeEqualsHex(string expectedHex, string? actualHex)
    {
        if (string.IsNullOrEmpty(actualHex))
        {
            return false;
        }
        string clean = actualHex.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase)
            ? actualHex[7..]
            : actualHex;
        byte[] a = Encoding.UTF8.GetBytes(expectedHex.ToLowerInvariant());
        byte[] b = Encoding.UTF8.GetBytes(clean.ToLowerInvariant());
        return CryptographicOperations.FixedTimeEquals(a, b);
    }
}
