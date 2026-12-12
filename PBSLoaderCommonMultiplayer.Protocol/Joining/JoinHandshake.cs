using System;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Security;
using PBSLoaderCommonMultiplayer.Protocol.Wire;

namespace PBSLoaderCommonMultiplayer.Protocol.Joining
{
    /// <summary>Em que ponto está a entrada num servidor.</summary>
    public enum JoinState
    {
        /// <summary>Conexão pedida; esperando o desafio.</summary>
        Connecting,
        /// <summary>Join enviado; esperando o Welcome.</summary>
        AwaitingWelcome,
        /// <summary>Dentro do servidor; <see cref="JoinHandshake.Welcome"/> tem o id e os outros jogadores.</summary>
        Joined,
        /// <summary>O hash do catálogo no desafio não é o do conteúdo baixado; o Join não foi enviado.</summary>
        ContentChanged,
        /// <summary>A assinatura do desafio falhou ou a chave pública do servidor não bate com a esperada; o Join não foi enviado.</summary>
        IdentityMismatch,
        /// <summary>O servidor pede senha e nenhuma foi dada; o Join não foi enviado.</summary>
        PasswordRequired,
        /// <summary>O servidor recusou ou desconectou com um motivo (<see cref="JoinHandshake.Reason"/>).</summary>
        Rejected,
        /// <summary>Sem resposta dentro de <see cref="JoinHandshake.TimeoutMs"/>.</summary>
        TimedOut,
        /// <summary>A conexão caiu sem motivo, ou o servidor mandou algo fora do protocolo.</summary>
        Failed,
    }

    /// <summary>
    /// Lado do cliente da entrada (Hello → Challenge → Join → Welcome), sem rede: quem usa entrega os pacotes confiáveis
    /// recebidos, o fim da conexão e o relógio, e envia o que <see cref="Receive"/> devolver. Uma instância por tentativa.
    /// </summary>
    public sealed class JoinHandshake
    {
        /// <summary>Prazo da entrada inteira, do pedido de conexão ao Welcome.</summary>
        public const int TimeoutMs = 10_000;

        readonly byte[] _catalogSha256;
        readonly byte[]? _expectedServerPublicKey;
        readonly string? _password;
        readonly VehicleChoice _vehicle;
        readonly long _startedMs;

        /// <summary>
        /// Prepara a entrada. <paramref name="catalogSha256"/> é o hash do catálogo de onde o conteúdo foi baixado;
        /// <paramref name="password"/> vazio ou null quer dizer sem senha. Quando <paramref name="expectedServerPublicKey"/> é
        /// dada, o desafio precisa vir assinado exatamente por essa chave. Lança <see cref="ArgumentException"/> para nome de
        /// jogador, veículo, chave ou hash inválidos.
        /// </summary>
        public JoinHandshake(string playerName, byte[] catalogSha256, string? password, VehicleChoice vehicle, long nowMs,
            byte[]? expectedServerPublicKey = null)
        {
            string name = Validation.TextRules.NormalizePlayerName(playerName) ?? throw new ArgumentException("invalid player name", nameof(playerName));
            if (catalogSha256 == null || catalogSha256.Length != ProtocolLimits.CatalogDigestBytes) throw new ArgumentException("catalog digest", nameof(catalogSha256));
            if (expectedServerPublicKey != null && expectedServerPublicKey.Length != ProtocolLimits.PublicKeyBytes)
                throw new ArgumentException("server public key", nameof(expectedServerPublicKey));
            if (!Validation.TextRules.IsValidIdentifier(vehicle.VehicleId) || !Validation.TextRules.IsValidIdentifier(vehicle.Skin) ||
                vehicle.SectionCount < 1 || vehicle.SectionCount > ProtocolLimits.MaxSections)
                throw new ArgumentException("invalid vehicle", nameof(vehicle));
            _catalogSha256 = (byte[])catalogSha256.Clone();
            _expectedServerPublicKey = expectedServerPublicKey == null ? null : (byte[])expectedServerPublicKey.Clone();
            _password = string.IsNullOrEmpty(password) ? null : password;
            _vehicle = vehicle;
            _startedMs = nowMs;
            HelloPacket = new Hello(ProtocolLimits.Version, name).Encode();
        }

        /// <summary>Dados do pedido de conexão.</summary>
        public byte[] HelloPacket { get; }

        /// <summary>Estado atual.</summary>
        public JoinState State { get; private set; } = JoinState.Connecting;

        /// <summary>Se a tentativa já terminou, com ou sem sucesso.</summary>
        public bool Finished => State is not (JoinState.Connecting or JoinState.AwaitingWelcome);

        /// <summary>O Welcome recebido; só existe em <see cref="JoinState.Joined"/>.</summary>
        public Welcome? Welcome { get; private set; }

        /// <summary>Chave pública verificada no desafio, ou null antes do desafio válido.</summary>
        public byte[]? ServerPublicKey { get; private set; }

        /// <summary>Motivo dado pelo servidor; só existe em <see cref="JoinState.Rejected"/>.</summary>
        public RejectReason? Reason { get; private set; }

        /// <summary>
        /// Entrega um pacote confiável do servidor. Devolve o Join a enviar pelo canal confiável e ordenado, ou null.
        /// Depois de <see cref="JoinState.Joined"/> os pacotes são da sessão e são ignorados aqui; depois de qualquer outro
        /// fim, também. Em <see cref="JoinState.ContentChanged"/> e <see cref="JoinState.PasswordRequired"/>, quem usa
        /// desconecta.
        /// </summary>
        public byte[]? Receive(ReadOnlySpan<byte> packet)
        {
            if (Finished) return null;
            try
            {
                return State == JoinState.Connecting ? OnChallenge(packet) : OnWelcome(packet);
            }
            catch (MalformedPacketException)
            {
                State = JoinState.Failed;
                return null;
            }
        }

        byte[]? OnChallenge(ReadOnlySpan<byte> packet)
        {
            if (MessageCodec.PeekType(packet) != MessageType.Challenge)
            {
                State = JoinState.Failed;
                return null;
            }
            Challenge challenge = Challenge.Decode(packet);
            if (!ServerIdentity.VerifyChallenge(challenge.ServerPublicKey, ProtocolLimits.Version, challenge.Nonce, challenge.CatalogSha256, challenge.Signature)
                || (_expectedServerPublicKey != null && !challenge.ServerPublicKey.AsSpan().SequenceEqual(_expectedServerPublicKey)))
            {
                State = JoinState.IdentityMismatch;
                return null;
            }
            ServerPublicKey = (byte[])challenge.ServerPublicKey.Clone();
            if (challenge.CatalogSha256 == null || !challenge.CatalogSha256.AsSpan().SequenceEqual(_catalogSha256))
            {
                State = JoinState.ContentChanged;
                return null;
            }
            byte[] proof = Array.Empty<byte>();
            if (challenge.PasswordRequired)
            {
                if (_password == null)
                {
                    State = JoinState.PasswordRequired;
                    return null;
                }
                proof = PasswordProof.Compute(PasswordProof.DeriveKey(_password), challenge.Nonce);
            }
            State = JoinState.AwaitingWelcome;
            return new Join(proof, _vehicle).Encode();
        }

        byte[]? OnWelcome(ReadOnlySpan<byte> packet)
        {
            if (MessageCodec.PeekType(packet) != MessageType.Welcome)
            {
                State = JoinState.Failed;
                return null;
            }
            Welcome = Welcome.Decode(packet);
            State = JoinState.Joined;
            return null;
        }

        /// <summary>
        /// A conexão terminou antes de entrar; <paramref name="data"/> são os dados da desconexão, que podem trazer um
        /// <see cref="Rejected"/>. Depois de entrar, ou depois de outro fim, não muda nada.
        /// </summary>
        public void Disconnected(ReadOnlySpan<byte> data)
        {
            if (Finished) return;
            if (MessageCodec.PeekType(data) == MessageType.Rejected)
            {
                try
                {
                    Reason = Rejected.Decode(data).Reason;
                    State = JoinState.Rejected;
                    return;
                }
                catch (MalformedPacketException)
                {
                }
            }
            State = JoinState.Failed;
        }

        /// <summary>Vence o prazo da entrada.</summary>
        public void Tick(long nowMs)
        {
            if (!Finished && nowMs - _startedMs >= TimeoutMs) State = JoinState.TimedOut;
        }
    }
}
