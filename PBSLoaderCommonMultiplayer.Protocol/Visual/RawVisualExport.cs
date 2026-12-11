using System;
using System.Collections.Generic;
using System.IO;
using PBSLoaderCommonMultiplayer.Protocol.Content;

namespace PBSLoaderCommonMultiplayer.Protocol.Visual
{
    /// <summary>
    /// Grava o pacote bruto (LOD0) que o jogo exporta. Malhas e texturas vão para uma pasta <c>.parcial</c> ao lado do destino
    /// assim que chegam, para não segurar o ônibus inteiro na memória; o <see cref="Commit"/> valida a descrição e só então troca
    /// a pasta. Sem o commit (erro ou jogo fechado no meio), o destino fica como estava e a pasta parcial é apagada.
    /// </summary>
    public sealed class RawVisualExport : IDisposable
    {
        const string StagingSuffix = ".parcial";
        const string PreviousSuffix = ".anterior";

        readonly string _target;
        readonly string _staging;
        readonly List<VisualMeshInfo> _meshes = new();
        readonly List<VisualTexture> _textures = new();
        bool _committed;

        public RawVisualExport(string targetFolder)
        {
            _target = Path.GetFullPath(targetFolder);
            _staging = _target + StagingSuffix;
            if (Directory.Exists(_staging)) Directory.Delete(_staging, true);
            Directory.CreateDirectory(_staging);
        }

        public IReadOnlyList<VisualMeshInfo> Meshes => _meshes;

        public IReadOnlyList<VisualTexture> Textures => _textures;

        /// <summary>Grava a malha e devolve o índice dela; lança <see cref="ContentRejectedException"/> se ela for inválida.</summary>
        public int AddMesh(MeshData mesh)
        {
            if (_meshes.Count >= VisualPackageJson.MaxMeshes) throw new ContentRejectedException("package too large");
            byte[] data = MeshBinary.Write(mesh);
            int index = _meshes.Count;
            File.WriteAllBytes(Path.Combine(_staging, VisualPackageFiles.Mesh(index)), data);
            _meshes.Add(new VisualMeshInfo(mesh.VertexCount, mesh.TriangleCount));
            return index;
        }

        /// <summary>
        /// Grava a cadeia de mips (o <c>GetRawTextureData</c> da textura comprimida) e devolve o índice dela. O tamanho tem de
        /// bater com as dimensões e os mips.
        /// </summary>
        public int AddTexture(int width, int height, TextureCodec codec, int mips, byte[] chain)
        {
            if (_textures.Count >= VisualPackageJson.MaxTextures) throw new ContentRejectedException("package too large");
            TextureMips.Validate(width, height, codec, mips);
            if (chain.LongLength != TextureMips.ChainBytes(width, height, codec, mips))
                throw new ContentRejectedException("texture size does not match its mips");
            int index = _textures.Count;
            File.WriteAllBytes(Path.Combine(_staging, VisualPackageFiles.Texture(index)), chain);
            _textures.Add(new VisualTexture(width, height, codec, mips));
            return index;
        }

        /// <summary>Valida a descrição, grava o <c>pacote.json</c> e põe a pasta no lugar do destino, que é substituído.</summary>
        public VisualPackage Commit(IReadOnlyList<VisualSection> sections, IReadOnlyList<VisualPart> parts, IReadOnlyList<VisualMaterial> materials)
        {
            if (_committed) throw new InvalidOperationException("export already committed");
            var package = new VisualPackage(0, sections, parts, materials, _textures, _meshes);
            File.WriteAllBytes(Path.Combine(_staging, VisualPackageFiles.Description), VisualPackageJson.Write(package));
            string previous = _target + PreviousSuffix;
            if (Directory.Exists(previous)) Directory.Delete(previous, true);
            bool hadPrevious = Directory.Exists(_target);
            if (hadPrevious) Directory.Move(_target, previous);
            try
            {
                Directory.Move(_staging, _target);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (hadPrevious) Directory.Move(previous, _target);
                throw;
            }
            _committed = true;
            if (hadPrevious) TryDelete(previous);
            return package;
        }

        static void TryDelete(string folder)
        {
            try
            {
                Directory.Delete(folder, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Sobra que o preparar não lê; a próxima exportação do mesmo ônibus a apaga antes de começar.
            }
        }

        public void Dispose()
        {
            if (!_committed && Directory.Exists(_staging)) TryDelete(_staging);
        }
    }
}
