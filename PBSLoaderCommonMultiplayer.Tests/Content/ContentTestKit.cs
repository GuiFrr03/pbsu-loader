using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol.Content;

namespace PBSLoaderCommonMultiplayer.Tests.Content
{
    /// <summary>Pasta temporária ao lado dos binários do teste (no L:, porque o C: não tem espaço).</summary>
    internal sealed class TempFolder : IDisposable
    {
        public TempFolder()
        {
            Path = System.IO.Path.Combine(AppContext.BaseDirectory, "tmp-content", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public string Sub(string relative) => System.IO.Path.Combine(Path, relative);

        public string Write(string relative, byte[] content)
        {
            string full = Sub(relative);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, content);
            return full;
        }

        public void Dispose()
        {
            // A remoção recursiva do .NET recusa entrar numa junção; ela sai antes, sozinha, sem levar o alvo.
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 };
            foreach (string dir in Directory.EnumerateDirectories(Path, "*", options))
            {
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) Directory.Delete(dir);
            }
            Directory.Delete(Path, recursive: true);
        }
    }

    /// <summary>Guarda os blocos em memória e conta quantos foram gravados.</summary>
    internal sealed class MemorySink : IChunkSink
    {
        public readonly Dictionary<string, byte[]> Chunks = new();
        public int Puts;

        public int? StoredSizeOf(string sha256, int rawSize) => Chunks.TryGetValue(sha256, out byte[]? stored) ? stored.Length : null;

        public void Put(string sha256, byte[] stored)
        {
            Puts++;
            Chunks[sha256] = stored;
        }
    }

    internal static class ContentData
    {
        public static byte[] Random(int size, int seed)
        {
            var bytes = new byte[size];
            new Random(seed).NextBytes(bytes);
            return bytes;
        }

        public static byte[] Repeated(int size) => Enumerable.Repeat((byte)'a', size).ToArray();

        /// <summary>Cabeçalho PNG com as dimensões dadas seguido de bytes aleatórios: basta para a leitura de tamanho.</summary>
        public static byte[] PngHeader(uint width, uint height, int size = 300, int seed = 1)
        {
            byte[] bytes = Random(Math.Max(size, 24), seed);
            new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' }.CopyTo(bytes, 0);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16), width);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20), height);
            return bytes;
        }

        public static string Hash(char c) => new(c, ContentHash.HexLength);

        public static ManifestFile SmallFile(string path, byte[] content)
        {
            string sha = ContentHash.Of(content);
            var chunks = content.Length == 0
                ? Array.Empty<ManifestChunk>()
                : new[] { new ManifestChunk(sha, content.Length, content.Length + 1) };
            return new ManifestFile(path, content.Length, sha, chunks);
        }

        public static ContentManifest Manifest(params ManifestFile[] files) =>
            new(ContentKind.Bus, "Onibus Teste", ContentManifest.DefaultChunkSize, files);

        /// <summary>Junção de pasta (não exige administrador no Windows).</summary>
        public static bool TryCreateJunction(string link, string target)
        {
            if (!OperatingSystem.IsWindows()) return false;
            using Process process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            })!;
            process.WaitForExit();
            return Directory.Exists(link);
        }
    }
}
