using System;
using System.Collections.Generic;
using System.Linq;

namespace PBSLoaderCommonMultiplayer.Protocol.Visual
{
    /// <summary>
    /// Sala privada P2P, lado do cliente: qual pacote de letreiro cada jogador ofereceu. Diz quando um pacote ficou sem
    /// ninguém que o sirva, para o download dele ser largado na hora.
    /// </summary>
    public sealed class SignOfferBook
    {
        readonly Dictionary<ushort, (string ShaHex, string Sign)> _byPlayer = new();

        public void Record(ushort playerId, string shaHex, string sign) => _byPlayer[playerId] = (shaHex, sign);

        /// <summary>
        /// O jogador trocou de letreiro. Devolve o hash que ele oferecia se o letreiro novo é outro e ninguém mais oferece o
        /// mesmo pacote; senão null.
        /// </summary>
        public string? SignChanged(ushort playerId, string sign)
        {
            if (!_byPlayer.TryGetValue(playerId, out var offer) || string.Equals(offer.Sign, sign, StringComparison.OrdinalIgnoreCase))
                return null;
            return Forget(playerId);
        }

        /// <summary>O jogador saiu: devolve o hash que só ele oferecia, ou null.</summary>
        public string? Forget(ushort playerId)
        {
            if (!_byPlayer.Remove(playerId, out var offer)) return null;
            bool stillOffered = _byPlayer.Values.Any(o => string.Equals(o.ShaHex, offer.ShaHex, StringComparison.OrdinalIgnoreCase));
            return stillOffered ? null : offer.ShaHex;
        }

        public void Clear() => _byPlayer.Clear();
    }
}
