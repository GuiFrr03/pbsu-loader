using System;
using System.Collections.Generic;
using System.IO;
using PBSLoaderCommonMultiplayer.Protocol.Content;

namespace PBSLoaderCommonMultiplayer.Protocol.Visual
{
    /// <summary>Pacote de visualização inteiro na memória, já validado, pronto para virar objetos do Unity.</summary>
    public sealed record LoadedVisualPackage(VisualPackage Package, IReadOnlyList<MeshData> Meshes, IReadOnlyList<byte[]> Textures)
    {
        public long Bytes { get; init; }
    }

    /// <summary>
    /// Lê um pacote do cache (<see cref="ContentRoots.VisualRoot"/>). Não usa nada do Unity, então roda numa thread de
    /// trabalho. Os nomes dos arquivos saem do índice (<see cref="VisualPackageFiles"/>), nunca do <c>pacote.json</c>.
    /// </summary>
    public static class VisualPackageReader
    {
        /// <summary>Teto padrão de um pacote na memória.</summary>
        public const long DefaultMaxBytes = 256L << 20;

        /// <summary>Lê e confere; qualquer problema, inclusive de disco, vira <see cref="ContentRejectedException"/>.</summary>
        public static LoadedVisualPackage Read(string cacheRoot, string manifestSha256, int expectedLod, long maxBytes = DefaultMaxBytes)
        {
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cacheRoot));
            string folder = Path.GetFullPath(ContentRoots.VisualRoot(root, manifestSha256));
            try
            {
                if (ContentPaths.PassesThroughLink(root, folder)) throw new ContentRejectedException("package folder goes through a link");
                return ReadFolder(folder, expectedLod, maxBytes);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new ContentRejectedException("package could not be read: " + e.GetType().Name);
            }
        }

        static LoadedVisualPackage ReadFolder(string folder, int expectedLod, long maxBytes)
        {
            long total = 0;
            VisualPackage package = VisualPackageJson.Read(ReadFile(folder, VisualPackageFiles.Description, VisualPackageJson.MaxBytes, ref total, maxBytes));
            if (package.Lod != expectedLod) throw new ContentRejectedException("unexpected lod");

            var textures = new byte[package.Textures.Count][];
            for (int i = 0; i < textures.Length; i++)
            {
                VisualTexture info = package.Textures[i];
                long expected = TextureMips.ChainBytes(info.Width, info.Height, info.Codec, info.Mips);
                textures[i] = ReadFile(folder, VisualPackageFiles.Texture(i), expected, ref total, maxBytes);
                if (textures[i].LongLength != expected) throw new ContentRejectedException("texture size does not match its mips");
            }

            var meshes = new MeshData[package.Meshes.Count];
            for (int i = 0; i < meshes.Length; i++)
            {
                MeshData mesh = MeshBinary.Read(ReadFile(folder, VisualPackageFiles.Mesh(i), maxBytes, ref total, maxBytes));
                VisualMeshInfo info = package.Meshes[i];
                if (mesh.VertexCount != info.Vertices || mesh.TriangleCount != info.Triangles)
                    throw new ContentRejectedException("mesh does not match the package");
                meshes[i] = mesh;
            }
            return new LoadedVisualPackage(package, meshes, textures) { Bytes = total };
        }

        static byte[] ReadFile(string folder, string name, long fileLimit, ref long total, long maxBytes)
        {
            string path = Path.Combine(folder, name);
            var file = new FileInfo(path);
            if (!file.Exists) throw new ContentRejectedException("missing package file");
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0) throw new ContentRejectedException("package file is a link");
            if (file.Length > fileLimit) throw new ContentRejectedException("package file too large");
            total += file.Length;
            if (total > maxBytes) throw new ContentRejectedException("package too large");
            return File.ReadAllBytes(path);
        }
    }
}
