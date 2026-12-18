using System;
using System.Collections.Concurrent;
using MelonLoader;
using UnityEngine;

namespace PBSLoaderCommonUtils.Discord
{
    /// <summary>
    /// Presença do jogo no Discord (Rich Presence): mapa, tempo de partida e ônibus; numa sala multiplayer, a sala com os
    /// jogadores e, se a sala for aberta, o botão "Participar". O SDK cuida de tudo sozinho; um mod só usa
    /// <see cref="DefinirSala"/> e <see cref="EntradaPedida"/>. O jogador desliga tudo nas preferências da PBSLoaderCommonUtils.
    /// </summary>
    public static class PresencaDiscord
    {
        /// <summary>Identificador do aplicativo do jogo no portal de desenvolvedores do Discord.</summary>
        public const string IdDoAplicativo = "1554219761548664853";

        const float IntervaloDeLeitura = 1f;

        static MelonPreferences_Entry<bool> _ativa;
        static MelonPreferences_Entry<bool> _botaoEntrar;
        static DiscordIpcClient _cliente;
        static SalaDiscord _sala;
        static long _inicioUnix;
        static int _geracaoDoMapa = -1;
        static float _proximaLeitura;
        static bool _estavaAtiva;
        static string _entradaPendente;
        static readonly ConcurrentQueue<string> _entradasRecebidas = new();
        static readonly Inscritos<Action<string>> _entradaPedida = new("EntradaPedida");

        /// <summary>
        /// Alguém clicou em "Participar" na sala do Discord. O argumento é o <see cref="SalaDiscord.SegredoDeEntrada"/> da sala.
        /// Chega no quadro da PBSLoaderCommonUtils, na thread principal. Se o jogo ainda estava abrindo, o pedido espera o primeiro
        /// inscrito.
        /// </summary>
        public static event Action<string> EntradaPedida { add => _entradaPedida.Add(value); remove => _entradaPedida.Remove(value); }

        /// <summary>Mostra o jogo no Discord. Desligado, a presença é apagada em até um segundo.</summary>
        public static bool Ativa
        {
            get => _ativa?.Value ?? false;
            set { if (_ativa != null) _ativa.Value = value; }
        }

        /// <summary>Deixa os amigos entrarem na sala pelo Discord. Vale para a próxima atualização da presença.</summary>
        public static bool BotaoDeEntrar
        {
            get => _botaoEntrar?.Value ?? false;
            set { if (_botaoEntrar != null) _botaoEntrar.Value = value; }
        }

        /// <summary>Informa a sala em que o jogador está (chame de novo quando o número de jogadores mudar).</summary>
        public static void DefinirSala(SalaDiscord sala)
        {
            _sala = sala;
            _proximaLeitura = 0f;
        }

        /// <summary>O jogador saiu da sala.</summary>
        public static void LimparSala() => DefinirSala(null);

        internal static void CriarPreferencias(MelonPreferences_Category c)
        {
            _ativa = c.CreateEntry("DiscordAtivo", true, "Mostrar o jogo no Discord",
                "Mostra no seu perfil do Discord o mapa, há quanto tempo você joga e o ônibus. Em sala multiplayer, mostra também a sala.");
            _botaoEntrar = c.CreateEntry("DiscordBotaoEntrar", true, "Botão de participar no Discord",
                "Em sala multiplayer aberta, deixa seus amigos entrarem pelo Discord. Registra o jogo como programa do Discord no seu usuário do Windows.");
        }

        internal static void Iniciar()
        {
            if (_ativa == null) return;
            _cliente = new DiscordIpcClient(IdDoAplicativo, mensagem => MelonLogger.Msg("[Discord] " + mensagem));
            _cliente.JoinRequested += _entradasRecebidas.Enqueue;
            _cliente.Start();
            if (_botaoEntrar.Value) RegistrarProtocolo();
        }

        static void RegistrarProtocolo()
        {
            try
            {
                if (ProtocolRegistration.Register(IdDoAplicativo, Environment.ProcessPath))
                    MelonLogger.Msg("[Discord] jogo registrado para o botão de participar");
            }
            catch (Exception e) { MelonLogger.Warning("[Discord] não consegui registrar o jogo: " + e.Message); }
        }

        internal static void Quadro()
        {
            if (_cliente == null) return;
            EntregarEntradas();
            if (Time.unscaledTime < _proximaLeitura) return;
            _proximaLeitura = Time.unscaledTime + IntervaloDeLeitura;

            bool ativa = _ativa.Value;
            if (ativa)
            {
                _cliente.SetActivity(PresenceBuilder.Build(LerJogo()));
            }
            else if (_estavaAtiva) _cliente.SetActivity(null);
            _estavaAtiva = ativa;
        }

        static void EntregarEntradas()
        {
            while (_entradasRecebidas.TryDequeue(out string segredo)) _entradaPendente = segredo;
            if (_entradaPendente == null || _entradaPedida.Vazio) return;
            string entrega = _entradaPendente;
            _entradaPendente = null;
            _entradaPedida.Disparar(entrega);
        }

        static PresenceSnapshot LerJogo()
        {
            var fase = Sdk.Fase;
            var foto = new PresenceSnapshot
            {
                Phase = fase == Fase.Dirigindo ? PresencePhase.Driving
                    : fase == Fase.Carregando ? PresencePhase.Loading
                    : fase == Fase.Selecao ? PresencePhase.Selection
                    : PresencePhase.Menu,
                Room = _sala,
                ShowJoinButton = _botaoEntrar.Value
            };
            if (fase == Fase.Dirigindo)
            {
                foto.MapName = Mapas.Mapa.Nome;
                foto.VehicleName = Veiculos.Veiculo.Nome;
                foto.StartedAtUnix = InicioDoMapa();
            }
            else
            {
                _inicioUnix = 0;
                if (fase == Fase.Carregando) foto.MapName = Partida.Sessao.Mapa;
            }
            return foto;
        }

        // O relógio recomeça a cada mapa novo, não a cada troca de ônibus.
        static long InicioDoMapa()
        {
            if (_inicioUnix == 0 || _geracaoDoMapa != Mapas.Mapa.Geracao)
            {
                _inicioUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                _geracaoDoMapa = Mapas.Mapa.Geracao;
            }
            return _inicioUnix;
        }

        internal static void Encerrar()
        {
            _cliente?.Dispose();
            _cliente = null;
        }
    }
}
