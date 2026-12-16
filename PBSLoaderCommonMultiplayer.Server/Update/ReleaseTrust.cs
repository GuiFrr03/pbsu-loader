using System;

namespace PBSLoaderCommonMultiplayer.Server.Update
{
    /// <summary>
    /// Chave pública do projeto para as releases do mp-servidor (P-256, X || Y). A privada fica só com quem publica; trocar
    /// esta chave faz os servidores já instalados recusarem as próximas releases até serem atualizados à mão.
    /// </summary>
    internal static class ReleaseTrust
    {
        public const string PublicKeyHex =
            "AF4107D272B17826C9799BF9232DF67EA3C073B52F3C9628A5343F3C75FF2E52402E378BF5A95D2275A53A10247FEB6DE3501BC934CD9FD1176B15C10308675C";

        public static byte[] PublicKey => Convert.FromHexString(PublicKeyHex);
    }
}
