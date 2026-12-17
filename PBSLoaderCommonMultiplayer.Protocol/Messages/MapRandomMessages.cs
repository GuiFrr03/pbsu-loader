using System;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using PBSLoaderCommonMultiplayer.Protocol.Wire;

namespace PBSLoaderCommonMultiplayer.Protocol.Messages
{
    /// <summary>
    /// Servidor dedicado, logo depois do <see cref="Welcome"/>: semente dos sorteios que o jogo faz ao carregar cada tile do
    /// mapa (objetos <c>_rand_NN_</c>, como carros estacionados), para todos verem o mesmo resultado (<see cref="MapRandomRules"/>).
    /// </summary>
    public sealed record MapRandomSeed(uint Seed)
    {
        public byte[] Encode() => MessageCodec.Begin(MessageType.MapRandomSeed).WriteUInt32(Seed).ToArray();

        public static MapRandomSeed Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.MapRandomSeed);
            var message = new MapRandomSeed(r.ReadUInt32());
            r.EnsureEnd();
            return message;
        }
    }
}
