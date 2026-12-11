using System;
using System.IO;
using System.Security.Cryptography;

namespace PBSLoaderCommonMultiplayer.Protocol.Content
{
    /// <summary>SHA-256 em hexadecimal minúsculo, a forma usada no manifesto.</summary>
    public static class ContentHash
    {
        public const int HexLength = 64;

        public static string Of(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

        public static string OfFile(string path)
        {
            using FileStream stream = OpenSequential(path);
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
        }

        public static string Finish(IncrementalHash hash) => Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();

        public static bool IsWellFormed(string? value)
        {
            if (value == null || value.Length != HexLength) return false;
            foreach (char c in value)
                if (!(c >= '0' && c <= '9') && !(c >= 'a' && c <= 'f')) return false;
            return true;
        }

        internal static FileStream OpenSequential(string path) =>
            new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
    }
}
