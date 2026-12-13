using System;
using System.IO;
using System.Linq;
using MelonLoader;
using MelonLoader.Utils;
using PBSLoaderCommonInterface;
using PBSLoaderCommonMultiplayer.Protocol.Servers;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using PBSLoaderCommonUtils.Partida;

namespace PBSLoaderCommonMultiplayer.Client
{
    internal sealed class MultiplayerFlow : IDisposable
    {
        ContentSession? _session;
        readonly MelonPreferences_Entry<bool> _animateLoading;
        readonly MelonPreferences_Entry<int> _cacheQuotaMb;
        readonly MelonPreferences_Entry<int> _maxLod0;
        readonly MelonPreferences_Entry<int> _remoteAudioVolume;
        readonly MelonPreferences_Entry<string> _directoryUrl;

        internal MultiplayerFlow()
        {
            string modRoot = Path.Combine(MelonEnvironment.UserDataDirectory, PBSLoaderCommonMultiplayerMod.ModName);
            ContentRoot = Path.Combine(modRoot, "conteudo");
            Trust = new ServerTrustStore(modRoot);
            MelonPreferences_Category preferences = MelonPreferences.CreateCategory(PBSLoaderCommonMultiplayerMod.ModName, "Multiplayer");
            _animateLoading = preferences.CreateEntry("AnimarCarregamento", true, "Animar o carregamento dos ônibus",
                "O anel do contorno sobe e desce enquanto o ônibus de outro jogador carrega. Desligado, ele fica parado.");
            _cacheQuotaMb = preferences.CreateEntry("CacheVisualMB", 5120, "Cota do cache visual (MB)",
                "Espaço máximo em disco para os pacotes de visualização dos ônibus remotos (padrão 5120 MB = 5 GB).");
            _maxLod0 = preferences.CreateEntry("MaximoLod0", 6, "Máximo de ônibus em detalhe total (LOD0)",
                "Quantos ônibus próximos sobem para o modelo completo ao mesmo tempo (padrão 6).");
            _remoteAudioVolume = preferences.CreateEntry("VolumeOutrosJogadores", 75, "Volume dos outros jogadores (%)",
                "Volume de 0 a 100 para motor, portas e sinais sonoros dos ônibus de outros jogadores (0 desliga).");
            _directoryUrl = preferences.CreateEntry("UrlDiretorio", DirectoryProtocol.DefaultDirectoryUrl, "URL do diretório público",
                "Endereço HTTP/HTTPS da lista pública de servidores (deixe vazio para desativar).");
            Servers = new ServerScreen(Trust, OpenContent, () => _directoryUrl.Value);
            Content = new ContentScreens(() => _session, () => Servers.Screen.Abrir(), EnterLine);
            Join = new JoinFlow(() => Servers.PlayerName, () => Servers.Password, () => Content.Skins.Abrir());
            Players = new PlayersPanel(() => Join.Game, _animateLoading, OpenInSessionVehicleSwitch);
            Dock = new MultiplayerDock(() => Join.Joined, () => Players.IsOpen, OpenInSessionVehicleSwitch, () => Players.Toggle());
            Community = new CommunityPrompt();
            Menu.AcaoPrincipal(PBSLoaderCommonMultiplayerMod.ModName, "Multiplayer", "Jogar com outras pessoas num servidor", Servers.Open, 10);
            PainelMods.Nome(PBSLoaderCommonMultiplayerMod.ModName, "Multiplayer", Icones.Globo);
            PainelMods.Acao(PBSLoaderCommonMultiplayerMod.ModName, "Trocar ônibus / pintura", OpenInSessionVehicleSwitch,
                "Troca de ônibus ou pintura sem sair do servidor atual");
            PainelMods.Acao(PBSLoaderCommonMultiplayerMod.ModName, "Jogadores no servidor", () => Players.Toggle(),
                $"Abre ou fecha o painel de jogadores ({PlayersPanel.Shortcut})");
        }

        internal string ContentRoot { get; }

        internal ServerTrustStore Trust { get; }

        /// <summary>Falso só no autoteste, para o conteúdo vir pela rede mesmo que o jogador já o tenha.</summary>
        internal bool CopyFromPlayerMods { get; set; } = true;

        internal ServerScreen Servers { get; }

        internal ContentScreens Content { get; }

        internal JoinFlow Join { get; }

        internal PlayersPanel Players { get; }

        internal MultiplayerDock Dock { get; }

        internal CommunityPrompt Community { get; }

        internal ContentSession? Session => _session;

        internal void Tick()
        {
            Community.Tick();
            Servers.Tick();
            Join.Tick();
            Dock.Tick();
            if (Content.InSessionMode && !Join.Joined)
            {
                Content.InSessionMode = false;
                if (Content.Skins.Aberta) Content.Skins.Fechar();
                if (Content.Vehicles.Aberta) Content.Vehicles.Fechar();
            }
            if (Join.Game == null) return;
            PuppetDirector puppets = Join.Game.Puppets;
            puppets.Animate = _animateLoading.Value;
            puppets.AudioVolume = Math.Clamp(_remoteAudioVolume.Value, 0, 100) / 100f;
            puppets.CacheQuotaBytes = (long)Math.Clamp(_cacheQuotaMb.Value, 256, 65536) << 20;
            int maxLod0 = Math.Clamp(_maxLod0.Value, 0, 32);
            if (puppets.LodSettings.MaxLod0 != maxLod0) puppets.LodSettings = puppets.LodSettings with { MaxLod0 = maxLod0 };
        }

        void OpenInSessionVehicleSwitch()
        {
            if (_session == null || !Join.Joined) return;
            Content.InSessionMode = true;
            Content.Vehicles.Abrir();
        }

        string? EnterLine(ContentRow vehicle, string? skin)
        {
            if (_session == null) return "O conteúdo do servidor ainda não foi lido.";
            if (Content.InSessionMode && Join.Joined)
            {
                string? switchError = Join.SwitchVehicle(_session, vehicle, skin);
                if (switchError == null)
                {
                    Content.InSessionMode = false;
                    Content.Skins.Fechar();
                    Content.Vehicles.Fechar();
                    Players.Close();
                }
                return switchError;
            }
            string? error = Join.OpenLineScreen(_session, vehicle, skin);
            if (error == null)
            {
                Content.Skins.Fechar();
                Content.Vehicles.Fechar();
                Servers.Screen.Fechar();
            }
            return error;
        }

        internal void OpenContent(ServerEntry server)
        {
            Content.InSessionMode = false;
            if (server.Info != null)
            {
                TrustCheck check = Trust.Check(server.Address.ToString(), server.Info.ServerPublicKey);
                if (check.Outcome == TrustOutcome.Mismatch) return;
                if (check.Outcome == TrustOutcome.FirstUse) Trust.Trust(server.Address.ToString(), server.Info.ServerPublicKey);
            }
            if (_session == null || !_session.Matches(server) || _session.CatalogError != null)
            {
                _session?.Dispose();
                _session = null;
                Directory.CreateDirectory(ContentRoot);
                _session = new ContentSession(server, ContentRoot, CopyFromPlayerMods ? PlayerModFolders() : Array.Empty<string>());
                _session.LoadCatalog();
            }
            Content.Vehicles.Abrir();
        }

        // O índice local copia em vez de baixar o que o jogador já tem; as pastas do jogo só são lidas.
        static string[] PlayerModFolders() =>
            new[] { Caminhos.ModsDeOnibus, Caminhos.ModsDeMapas }.Where(p => !string.IsNullOrEmpty(p) && Directory.Exists(p)).ToArray();

        public void Dispose()
        {
            Dock.Dispose();
            Join.Dispose();
            _session?.Dispose();
            Servers.Dispose();
        }
    }
}
