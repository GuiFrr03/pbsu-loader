using System;

namespace PBSLoaderCommonMultiplayer.Protocol.Messages
{
    /// <summary>Primeiro byte de todo pacote.</summary>
    public enum MessageType : byte
    {
        /// <summary>Saudação do cliente, nos dados do pedido de conexão.</summary>
        Hello = 1,
        Challenge = 2,
        Join = 3,
        Welcome = 4,
        PlayerJoined = 5,
        PlayerLeft = 6,
        ChangeVehicle = 7,
        VehicleChanged = 8,
        SetSign = 9,
        SignChanged = 10,
        Snapshot = 11,
        SnapshotBatch = 12,
        /// <summary>Consulta ao servidor sem conexão.</summary>
        InfoRequest = 13,
        /// <summary>Resposta do servidor sem conexão.</summary>
        InfoResponse = 14,
        /// <summary>Motivo de recusa ou expulsão, nos dados da desconexão.</summary>
        Rejected = 15,
        /// <summary>Lote compacto de veículos de tráfego AI simulados pelo servidor (4 Hz, não confiável).</summary>
        TrafficBatch = 16,
        /// <summary>Pulso de relógio do servidor em ms para manter semáforos sincronizados independente do relógio do PC.</summary>
        ServerClock = 17,
        /// <summary>Anúncio de pacote visual LOD0 capturado em tempo real numa sala privada P2P.</summary>
        VisualOffer = 18,
        /// <summary>Pedido de um pacote visual P2P pelo seu SHA-256 quando o cliente ainda não o tem em cache.</summary>
        VisualRequest = 19,
        /// <summary>Bloco binário de um pacote visual P2P enviado pelo canal confiável.</summary>
        VisualChunk = 20,
        /// <summary>Estado de jogador caminhando a pé (FreeWalk): posição no mapa, direção, velocidade e agachamento.</summary>
        WalkerState = 21,
        /// <summary>Mensagem de chat enviada do cliente para o servidor/host.</summary>
        ChatSend = 22,
        /// <summary>Mensagem de chat ou aviso de sistema difundido pelo servidor/host para os jogadores.</summary>
        ChatMessage = 23,
        /// <summary>Sala privada P2P: o jogador tem as imagens do letreiro num pacote com este hash (<see cref="SignOffer"/>).</summary>
        SignOffer = 24,
        /// <summary>Servidor dedicado: semente dos sorteios do mapa (objetos <c>_rand_</c>) da sessão (<see cref="MapRandomSeed"/>).</summary>
        MapRandomSeed = 25,
        /// <summary>Recursos da sessão além do protocolo base (<see cref="SessionFeatures"/>).</summary>
        SessionFeatures = 26,
        /// <summary>Bancos e colisores reais do ônibus de um jogador (<see cref="VehicleLayout"/>, ADR-MP10).</summary>
        VehicleLayout = 27,
        RideRequest = 28,
        RideState = 29,
        RideRefused = 30,
        RideLeave = 31,
        RideOptions = 32,
        RideEject = 33,
    }

    /// <summary>Só o código vai pela rede.</summary>
    public enum RejectReason : byte
    {
        ProtocolMismatch = 1,
        ServerFull = 2,
        WrongPassword = 3,
        /// <summary>Nome vazio, longo demais ou com caractere invisível.</summary>
        InvalidName = 4,
        /// <summary>Id de veículo ou de pintura malformado.</summary>
        InvalidVehicle = 5,
        TooManyFromAddress = 6,
        /// <summary>Pacotes demais ou pacotes inválidos.</summary>
        Flooding = 7,
        AuthTimeout = 8,
        Kicked = 9,
        ServerShutdown = 10,
        MalformedHello = 11,
    }

    /// <summary>
    /// Luzes de um ônibus de mod clássico. Cada bit corresponde a uma peça <c>_tex_&lt;nome&gt;_</c>, o nome que o jogo usa
    /// para acender a carroceria (ADR-MP0, decisão (a)).
    /// </summary>
    [Flags]
    public enum LightFlags : uint
    {
        None = 0,
        /// <summary><c>_tex_low_beam_</c>.</summary>
        LowBeam = 1 << 0,
        /// <summary><c>_tex_high_beam_</c>.</summary>
        HighBeam = 1 << 1,
        /// <summary><c>_tex_brake_</c>.</summary>
        Brake = 1 << 2,
        /// <summary><c>_tex_brake2_</c>.</summary>
        Brake2 = 1 << 3,
        /// <summary><c>_tex_reverse_</c>.</summary>
        Reverse = 1 << 4,
        /// <summary><c>_tex_left_blinker_</c>.</summary>
        LeftBlinker = 1 << 5,
        /// <summary><c>_tex_right_blinker_</c>.</summary>
        RightBlinker = 1 << 6,
        /// <summary><c>_tex_stop_request_</c>.</summary>
        StopRequest = 1 << 7,
        /// <summary><c>_tex_electric_</c>.</summary>
        Electric = 1 << 8,
        /// <summary><c>_tex_external_lights_</c>.</summary>
        ExternalLights = 1 << 9,
        /// <summary><c>_tex_light_1_</c>.</summary>
        Light1 = 1 << 10,
        /// <summary><c>_tex_light_2_</c>.</summary>
        Light2 = 1 << 11,
        /// <summary><c>_tex_light_3_</c>.</summary>
        Light3 = 1 << 12,
        /// <summary><c>_tex_light_4_</c>.</summary>
        Light4 = 1 << 13,
    }

    [Flags]
    public enum VehicleExtras : byte
    {
        None = 0,
        ParkingBrake = 1 << 0,
        Wipers = 1 << 1,
        EngineOn = 1 << 2,
        Horn = 1 << 3,
    }
}
