using System;
using System.Security.Cryptography;
using System.Text;

namespace PBSLoaderCommonMultiplayer.Protocol.Security
{
    /// <summary>
    /// Desafio e resposta para a senha da sessão: a senha em si nunca passa pela rede. Sem TLS, quem capturar
    /// o nonce e a prova ainda pode testar senhas fracas offline.
    /// </summary>
    public static class PasswordProof
    {
        static readonly byte[] Context = Encoding.ASCII.GetBytes("PBMP-join-v1");

        public static byte[] CreateNonce() => RandomNumberGenerator.GetBytes(ProtocolLimits.NonceBytes);

        /// <summary>Chave derivada da senha; o servidor guarda só ela.</summary>
        public static byte[] DeriveKey(string password) => SHA256.HashData(Encoding.UTF8.GetBytes(password));

        public static byte[] Compute(byte[] key, byte[] nonce)
        {
            using var hmac = new HMACSHA256(key);
            byte[] message = new byte[nonce.Length + Context.Length];
            Buffer.BlockCopy(nonce, 0, message, 0, nonce.Length);
            Buffer.BlockCopy(Context, 0, message, nonce.Length, Context.Length);
            return hmac.ComputeHash(message);
        }

        /// <summary>Confere a prova recebida em tempo constante.</summary>
        public static bool Verify(byte[] key, byte[] nonce, byte[] proof) =>
            proof.Length == ProtocolLimits.ProofBytes && CryptographicOperations.FixedTimeEquals(Compute(key, nonce), proof);
    }
}
