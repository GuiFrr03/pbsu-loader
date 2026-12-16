using System;
using System.Text;

namespace PBSLoaderCommonMultiplayer.Protocol.Security
{
    /// <summary>
    /// Assinatura ECDSA P-256 do manifesto de uma release do mp-servidor. O domínio próprio impede que uma assinatura de
    /// release valha como <c>InfoResponse</c> ou <c>Challenge</c>, e o contrário.
    /// </summary>
    public static class ReleaseSignature
    {
        static readonly byte[] Domain = Encoding.ASCII.GetBytes("PBMP-RELEASE-v1");

        public static byte[] Sign(ServerIdentity key, ReadOnlySpan<byte> manifest) => key.SignRaw(Payload(manifest));

        /// <summary>Falso para chave ou assinatura de tamanho errado, em vez de lançar.</summary>
        public static bool Verify(ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> manifest, ReadOnlySpan<byte> signature) =>
            ServerIdentity.VerifyRaw(publicKey, Payload(manifest), signature);

        static byte[] Payload(ReadOnlySpan<byte> manifest)
        {
            var payload = new byte[Domain.Length + manifest.Length];
            Domain.CopyTo(payload, 0);
            manifest.CopyTo(payload.AsSpan(Domain.Length));
            return payload;
        }
    }
}
