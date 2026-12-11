using System;
using System.IO;

namespace PBSLoaderCommonMultiplayer.Protocol.Content
{
    /// <summary>
    /// Área de preparo dos blocos já baixados e conferidos, guardados crus. É o que permite retomar um download:
    /// o bloco que já está aqui não é pedido de novo.
    /// </summary>
    public sealed class ChunkStaging
    {
        readonly string _folder;

        public ChunkStaging(string folder)
        {
            _folder = folder;
        }

        public bool Has(ManifestChunk chunk)
        {
            var info = new FileInfo(PathOf(chunk.Sha256));
            return info.Exists && info.Length == chunk.Size;
        }

        /// <summary>Decodifica e confere o bloco recebido antes de guardar; lança <see cref="ContentIntegrityException"/>.</summary>
        public void Store(ManifestChunk chunk, ReadOnlySpan<byte> stored)
        {
            byte[] raw = ChunkCodec.Decode(stored, chunk);
            Directory.CreateDirectory(_folder);
            string path = PathOf(chunk.Sha256);
            string temporary = path + ContentPaths.TemporarySuffix;
            File.WriteAllBytes(temporary, raw);
            File.Move(temporary, path, overwrite: true);
        }

        /// <summary>
        /// Conteúdo do bloco, conferido de novo: um arquivo do preparo pode ter sido danificado depois de gravado (queda de
        /// energia). Se não conferir, o bloco é apagado, para o próximo plano pedi-lo outra vez.
        /// </summary>
        public byte[] Read(ManifestChunk chunk)
        {
            string path = PathOf(chunk.Sha256);
            byte[] raw = File.ReadAllBytes(path);
            if (ContentHash.Of(raw) == chunk.Sha256) return raw;
            File.Delete(path);
            throw new ContentIntegrityException("staged chunk is damaged: " + chunk.Sha256);
        }

        public void Clear()
        {
            if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
        }

        string PathOf(string sha256)
        {
            if (!ContentHash.IsWellFormed(sha256)) throw new ContentRejectedException("malformed chunk hash");
            return Path.Combine(_folder, sha256);
        }
    }
}
