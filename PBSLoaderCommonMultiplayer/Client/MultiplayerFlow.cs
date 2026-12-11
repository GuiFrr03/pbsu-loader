using System;
using System.IO;
using System.Linq;
using MelonLoader;
using MelonLoader.Utils;
using PBSLoaderCommonInterface;
using PBSLoaderCommonMultiplayer.Protocol.Servers;
using PBSLoaderCommonUtils.Partida;

namespace PBSLoaderCommonMultiplayer.Client
{
    internal sealed class MultiplayerFlow : IDisposable
    {
        ContentSession? _session;
        readonly MelonPreferences_Entry<bool> _animateLoading;

        internal MultiplayerFlow()
        {
            ContentRoot = Path.Combine(MelonEnvironment.UserDataDirectory, PBSLoaderCommonMultiplayerMod.ModName, "conteudo");
            Servers = new ServerScreen(OpenContent);
            Content = new ContentScreens(() => _session, () => Servers.Screen.Abrir(), EnterLine);
            Join = new JoinFlow(() => Servers.PlayerName, () => Servers.Password, () => Content.Vehicles.Abrir());
            MelonPreferences_Category preferences = MelonPreferences.CreateCategory(PBSLoaderCommonMultiplayerMod.ModName, "Multiplayer");
            _animateLoading = preferences.CreateEntry("AnimarCarregamento", true, "Animar o carregamento dos ônibus",
                "O anel do contorno sobe e desce enquanto o ônibus de outro jogador carrega. Desligado, ele fica parado.");
            Players = new PlayersPanel(() => Join.Game, _animateLoading);
            Menu.AcaoPrincipal(PBSLoaderCommonMultiplayerMod.ModName, "Multiplayer", "Jogar com outras pessoas num servidor", Servers.Open, 10);
        }

        internal string ContentRoot { get; }

        /// <summary>Falso só no autoteste, para o conteúdo vir pela rede mesmo que o jogador já o tenha.</summary>
        internal bool CopyFromPlayerMods { get; set; } = true;

        internal ServerScreen Servers { get; }

        internal ContentScreens Content { get; }

        internal JoinFlow Join { get; }

        internal PlayersPanel Players { get; }

        internal ContentSession? Session => _session;

        internal void Tick()
        {
            Servers.Tick();
            Join.Tick();
            if (Join.Game != null) Join.Game.Puppets.Animate = _animateLoading.Value;
        }

        string? EnterLine(ContentRow vehicle)
        {
            if (_session == null) return "O conteúdo do servidor ainda não foi lido.";
            string? error = Join.OpenLineScreen(_session, vehicle);
            if (error == null)
            {
                Content.Vehicles.Fechar();
                Content.Content.Fechar();
                Servers.Screen.Fechar();
            }
            return error;
        }

        internal void OpenContent(ServerEntry server)
        {
            if (_session == null || !_session.Matches(server) || _session.CatalogError != null)
            {
                _session?.Dispose();
                _session = null;
                Directory.CreateDirectory(ContentRoot);
                _session = new ContentSession(server, ContentRoot, CopyFromPlayerMods ? PlayerModFolders() : Array.Empty<string>());
                _session.LoadCatalog();
            }
            Content.Content.Abrir();
        }

        // O índice local copia em vez de baixar o que o jogador já tem; as pastas do jogo só são lidas.
        static string[] PlayerModFolders() =>
            new[] { Caminhos.ModsDeOnibus, Caminhos.ModsDeMapas }.Where(p => !string.IsNullOrEmpty(p) && Directory.Exists(p)).ToArray();

        public void Dispose()
        {
            Join.Dispose();
            _session?.Dispose();
            Servers.Dispose();
        }
    }
}
