using System;
using System.IO;
using System.Security.Cryptography;
using PBSLoaderCommonMultiplayer.Protocol.Security;

namespace PBSLoaderCommonMultiplayer.Server.Update
{
    /// <summary>Comandos de quem publica: criar a chave de release e assinar o zip de uma versão.</summary>
    internal static class ReleaseTool
    {
        /// <summary>Cria a chave em <paramref name="keyPath"/> se não existir e escreve a chave pública em hex.</summary>
        public static int ShowKey(string keyPath, TextWriter output, TextWriter error)
        {
            try
            {
                using ServerIdentity key = ServerIdentity.LoadOrCreate(keyPath);
                output.WriteLine("Chave pública da release (vai em ReleaseTrust.PublicKeyHex):");
                output.WriteLine(Convert.ToHexString(key.PublicKey));
                output.WriteLine("Impressão digital: " + key.ShortFingerprint);
                output.WriteLine("Guarde uma cópia de segurança de " + Path.GetFullPath(keyPath) + " fora do repositório.");
                return 0;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                error.WriteLine("Não deu para ler ou criar a chave: " + e.Message);
                return 1;
            }
        }

        /// <summary>
        /// Grava <c>mp-servidor-X.Y.Z.release.json</c> ao lado do zip. A chave precisa existir: criar uma nova aqui
        /// assinaria com uma chave que nenhum servidor aceita.
        /// </summary>
        public static int Sign(string keyPath, string zipPath, ushort protocol, ReadOnlySpan<byte> trustedPublicKey, TextWriter output,
            TextWriter error)
        {
            string zipName = Path.GetFileName(zipPath);
            const string Prefix = ReleaseManifest.ProductName + "-";
            Version? version = zipName.StartsWith(Prefix, StringComparison.Ordinal) && zipName.EndsWith(".zip", StringComparison.Ordinal)
                ? ReleaseManifest.ParseVersion(zipName.Substring(Prefix.Length, zipName.Length - Prefix.Length - 4))
                : null;
            if (version == null)
            {
                error.WriteLine($"O zip precisa se chamar {ReleaseManifest.ProductName}-X.Y.Z.zip: {zipName}");
                return 2;
            }
            if (!File.Exists(keyPath))
            {
                error.WriteLine("Chave de release não encontrada: " + keyPath);
                return 1;
            }
            if (!File.Exists(zipPath))
            {
                error.WriteLine("Zip não encontrado: " + zipPath);
                return 1;
            }
            long size = new FileInfo(zipPath).Length;
            if (size is <= 0 or > ReleaseManifest.MaxZipBytes)
            {
                error.WriteLine($"Zip com tamanho fora do aceito pelos servidores: {size} bytes");
                return 1;
            }
            string sha;
            using (FileStream stream = File.OpenRead(zipPath)) sha = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();

            try
            {
                using ServerIdentity key = ServerIdentity.LoadOrCreate(keyPath);
                var manifest = new ReleaseManifest(ReleaseManifest.ProductName, version, protocol, zipName, sha, size);
                byte[] envelope = ReleaseEnvelope.Create(manifest, key);
                string envelopePath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(zipPath))!, ReleaseManifest.EnvelopeName(version));
                File.WriteAllBytes(envelopePath, envelope);
                output.WriteLine($"Assinado: {envelopePath} (versão {ReleaseManifest.Format(version)}, protocolo {protocol}).");
                if (ReleaseEnvelope.Open(envelope, trustedPublicKey, out _) == null)
                {
                    error.WriteLine("Atenção: esta chave não é a embutida no servidor; os servidores vão recusar esta release.");
                    return 1;
                }
                return 0;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                error.WriteLine("Não deu para assinar: " + e.Message);
                return 1;
            }
        }
    }
}
