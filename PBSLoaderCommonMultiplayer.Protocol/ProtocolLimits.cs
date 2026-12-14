namespace PBSLoaderCommonMultiplayer.Protocol
{
    public static class ProtocolLimits
    {
        /// <summary>"PBMP" em little-endian: primeiro campo do Hello e das mensagens de informação sem conexão.</summary>
        public const uint Magic = 0x504D4250;

        /// <summary>Sobe a cada mudança incompatível no formato da rede.</summary>
        public const ushort Version = 3;

        public const int MaxNameChars = 24;

        /// <summary>Bytes UTF-8 de um nome de jogador (24 caracteres de até 3 bytes).</summary>
        public const int MaxNameBytes = 72;

        /// <summary>Bytes UTF-8 de um id de veículo (nome do .ini do mod clássico) ou de um arquivo de pintura.</summary>
        public const int MaxIdentifierBytes = 96;

        /// <summary>Bytes UTF-8 do texto do letreiro.</summary>
        public const int MaxSignBytes = 64;

        /// <summary>Comprimento máximo de uma mensagem de chat em caracteres.</summary>
        public const int MaxChatChars = 160;

        /// <summary>Bytes UTF-8 máximos de uma mensagem de chat.</summary>
        public const int MaxChatBytes = 320;

        /// <summary>Bytes UTF-8 do nome do servidor e do nome do mapa na resposta de informação.</summary>
        public const int MaxServerTextBytes = 64;

        /// <summary>Seções rígidas de um ônibus: cabine e até três reboques.</summary>
        public const int MaxSections = 4;

        public const int NonceBytes = 16;

        /// <summary>Tamanho da prova de senha HMAC-SHA256.</summary>
        public const int ProofBytes = 32;

        /// <summary>SHA-256 do <c>catalogo.json</c> que o servidor serve, anunciado na consulta e no desafio.</summary>
        public const int CatalogDigestBytes = 32;

        /// <summary>Chave pública ECDSA P-256 do servidor (X || Y).</summary>
        public const int PublicKeyBytes = 64;

        /// <summary>Assinatura ECDSA P-256 em formato IEEE P1363 (R || S).</summary>
        public const int SignatureBytes = 64;

        /// <summary>Tamanho exato da consulta de informação; maior que qualquer resposta, para o servidor nunca amplificar.</summary>
        public const int InfoRequestBytes = 320;

        /// <summary>Maior lote de snapshots que o servidor manda: a LiteNetLib recusa pacote não confiável acima de 1023 bytes.</summary>
        public const int MaxBatchBytes = 1000;

        /// <summary>Coordenada além disto (metros) é recusada como corrompida ou forjada.</summary>
        public const float MaxCoordinate = 100_000f;

        /// <summary>Velocidade linear acima disto (m/s, 360 km/h) é recusada.</summary>
        public const float MaxSpeed = 100f;
    }
}
