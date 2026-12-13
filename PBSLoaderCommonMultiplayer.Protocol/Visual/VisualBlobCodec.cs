using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using PBSLoaderCommonMultiplayer.Protocol.Content;

namespace PBSLoaderCommonMultiplayer.Protocol.Visual
{
    /// <summary>
    /// Empacota uma pasta de pacote visual LOD0 (<c>pacote.json</c> + <c>m*.bin</c> + <c>t*.pbstex</c>) num único bloco
    /// comprimido com Brotli para transferência direta entre jogadores em salas privadas P2P (sem LOD1/LOD2 e sem HTTP), e
    /// desempacota diretamente em <see cref="LoadedVisualPackage"/> pronto para virar <c>PuppetAssets</c>.
    /// </summary>
    public static class VisualBlobCodec
    {
        const uint Magic = 0x56503250; // "P2PV"
        const byte FormatVersion = 1;
        public const long MaxBlobBytes = 48L << 20;
        public const long MaxUnpackedBytes = 128L << 20;

        /// <summary>Empacota a pasta exportada em um bloco Brotli e devolve os bytes + SHA-256 em hex minúsculo.</summary>
        public static (byte[] Blob, byte[] Sha256, string Sha256Hex) PackFolder(string folder, long maxUnpackedBytes = MaxUnpackedBytes)
        {
            string full = Path.GetFullPath(folder);
            long total = 0;
            byte[] jsonBytes = ReadBounded(Path.Combine(full, VisualPackageFiles.Description), VisualPackageJson.MaxBytes, ref total, maxUnpackedBytes);
            VisualPackage package = VisualPackageJson.Read(jsonBytes);
            if (package.Lod != 0) throw new ContentRejectedException("p2p visual blob must be LOD0");

            var textures = new byte[package.Textures.Count][];
            for (int i = 0; i < textures.Length; i++)
            {
                VisualTexture info = package.Textures[i];
                long expected = TextureMips.ChainBytes(info.Width, info.Height, info.Codec, info.Mips);
                textures[i] = ReadBounded(Path.Combine(full, VisualPackageFiles.Texture(i)), expected, ref total, maxUnpackedBytes);
                if (textures[i].LongLength != expected) throw new ContentRejectedException("texture size does not match its mips");
            }

            var meshes = new byte[package.Meshes.Count][];
            for (int i = 0; i < meshes.Length; i++)
            {
                meshes[i] = ReadBounded(Path.Combine(full, VisualPackageFiles.Mesh(i)), maxUnpackedBytes, ref total, maxUnpackedBytes);
                MeshData parsed = MeshBinary.Read(meshes[i]);
                if (parsed.VertexCount != package.Meshes[i].Vertices || parsed.TriangleCount != package.Meshes[i].Triangles)
                    throw new ContentRejectedException("mesh does not match the package");
            }

            using var raw = new MemoryStream((int)Math.Min(total + 1024, int.MaxValue));
            using (var w = new BinaryWriter(raw, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                w.Write(Magic);
                w.Write(FormatVersion);
                w.Write(jsonBytes.Length);
                w.Write(jsonBytes);
                w.Write(textures.Length);
                for (int i = 0; i < textures.Length; i++)
                {
                    w.Write(textures[i].Length);
                    w.Write(textures[i]);
                }
                w.Write(meshes.Length);
                for (int i = 0; i < meshes.Length; i++)
                {
                    w.Write(meshes[i].Length);
                    w.Write(meshes[i]);
                }
            }

            using var compressed = new MemoryStream();
            using (var brotli = new BrotliStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            {
                raw.Position = 0;
                raw.CopyTo(brotli);
            }
            byte[] blob = compressed.ToArray();
            if (blob.LongLength == 0 || blob.LongLength > MaxBlobBytes)
                throw new ContentRejectedException($"p2p visual blob too large ({blob.LongLength} bytes)");
            byte[] sha = SHA256.HashData(blob);
            return (blob, sha, Convert.ToHexString(sha).ToLowerInvariant());
        }

        /// <summary>Descomprime e valida um bloco visual P2P diretamente em memória, pronto para montar no Unity.</summary>
        public static LoadedVisualPackage UnpackToLoaded(ReadOnlySpan<byte> blob, long maxUnpackedBytes = MaxUnpackedBytes)
        {
            if (blob.Length == 0 || blob.Length > MaxBlobBytes)
                throw new ContentRejectedException("p2p visual blob size out of range");

            byte[] unpacked = DecompressBounded(blob, maxUnpackedBytes);
            using var ms = new MemoryStream(unpacked, writable: false);
            using var r = new BinaryReader(ms);
            try
            {
                if (r.ReadUInt32() != Magic || r.ReadByte() != FormatVersion)
                    throw new ContentRejectedException("invalid p2p visual header");

                byte[] jsonBytes = ReadSection(r, VisualPackageJson.MaxBytes);
                VisualPackage package = VisualPackageJson.Read(jsonBytes);
                if (package.Lod != 0) throw new ContentRejectedException("unexpected lod in p2p visual");

                int texCount = r.ReadInt32();
                if (texCount != package.Textures.Count) throw new ContentRejectedException("texture count mismatch");
                var textures = new byte[texCount][];
                for (int i = 0; i < texCount; i++)
                {
                    VisualTexture info = package.Textures[i];
                    long expected = TextureMips.ChainBytes(info.Width, info.Height, info.Codec, info.Mips);
                    textures[i] = ReadSection(r, expected);
                    if (textures[i].LongLength != expected) throw new ContentRejectedException("texture size does not match its mips");
                }

                int meshCount = r.ReadInt32();
                if (meshCount != package.Meshes.Count) throw new ContentRejectedException("mesh count mismatch");
                var meshes = new MeshData[meshCount];
                for (int i = 0; i < meshCount; i++)
                {
                    byte[] meshBytes = ReadSection(r, maxUnpackedBytes);
                    MeshData parsed = MeshBinary.Read(meshBytes);
                    if (parsed.VertexCount != package.Meshes[i].Vertices || parsed.TriangleCount != package.Meshes[i].Triangles)
                        throw new ContentRejectedException("mesh does not match the package");
                    meshes[i] = parsed;
                }

                if (ms.Position != ms.Length) throw new ContentRejectedException("trailing bytes in p2p visual");
                return new LoadedVisualPackage(package, meshes, textures) { Bytes = unpacked.LongLength };
            }
            catch (EndOfStreamException)
            {
                throw new ContentRejectedException("truncated p2p visual blob");
            }
        }

        static byte[] DecompressBounded(ReadOnlySpan<byte> blob, long maxUnpackedBytes)
        {
            try
            {
                using var src = new MemoryStream(blob.ToArray(), writable: false);
                using var brotli = new BrotliStream(src, CompressionMode.Decompress);
                using var dst = new MemoryStream();
                var buffer = new byte[32 * 1024];
                long total = 0;
                int read;
                while ((read = brotli.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += read;
                    if (total > maxUnpackedBytes) throw new ContentRejectedException("p2p visual unpacked size exceeds limit");
                    dst.Write(buffer, 0, read);
                }
                return dst.ToArray();
            }
            catch (InvalidDataException)
            {
                throw new ContentRejectedException("corrupt brotli stream in p2p visual");
            }
        }

        static byte[] ReadSection(BinaryReader reader, long maxLength)
        {
            int len = reader.ReadInt32();
            if (len < 0 || len > maxLength) throw new ContentRejectedException("p2p visual section size invalid");
            byte[] data = reader.ReadBytes(len);
            if (data.Length != len) throw new ContentRejectedException("truncated p2p visual section");
            return data;
        }

        static byte[] ReadBounded(string path, long fileLimit, ref long total, long maxTotal)
        {
            var info = new FileInfo(path);
            if (!info.Exists) throw new ContentRejectedException("missing visual file: " + Path.GetFileName(path));
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw new ContentRejectedException("visual file is a link");
            if (info.Length > fileLimit) throw new ContentRejectedException("visual file too large");
            total += info.Length;
            if (total > maxTotal) throw new ContentRejectedException("visual package exceeds size limit");
            return File.ReadAllBytes(path);
        }
    }
}
