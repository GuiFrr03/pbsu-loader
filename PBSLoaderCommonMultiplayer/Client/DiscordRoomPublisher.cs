using System;
using PBSLoaderCommonMultiplayer.Protocol.Servers;
using PBSLoaderCommonUtils.Discord;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>Conta ao Discord em que sala o jogador está; só muda a presença quando algo da sala muda.</summary>
    internal sealed class DiscordRoomPublisher
    {
        readonly JoinFlow _join;
        (string Name, string Id, int Players, int Max, string? Secret)? _published;
        string? _privateId;

        internal DiscordRoomPublisher(JoinFlow join) => _join = join;

        internal void Tick()
        {
            (string, string, int, int, string?)? room = _join.Joined ? CurrentRoom() : null;
            if (room == _published) return;
            _published = room;
            if (room is not { } r)
            {
                _privateId = null;
                PresencaDiscord.LimparSala();
                return;
            }
            PresencaDiscord.DefinirSala(new SalaDiscord(r.Item1, r.Item2, r.Item3, r.Item4, r.Item5));
        }

        (string Name, string Id, int Players, int Max, string? Secret) CurrentRoom()
        {
            int players = _join.Game == null ? 1 : _join.Game.Roster.Players.Count + 1;
            if (_join.IsPrivateRoom)
            {
                // O convidado não sabe o limite da sala; sem id, o Discord não mostra a contagem.
                int max = _join.ActiveHost?.Config.MaxPlayers ?? 0;
                _privateId ??= max > 0 ? "private-" + Guid.NewGuid().ToString("N") : "";
                return (_join.SessionDisplayName, _privateId, players, max, null);
            }
            ServerEntry? server = _join.ServerEntry;
            bool? password = server?.Info?.PasswordRequired ?? server?.DirectoryInfo?.PasswordRequired;
            int serverMax = server?.Info?.MaxPlayers ?? server?.DirectoryInfo?.MaxPlayers ?? 0;
            string? secret = server != null && DiscordJoinSecret.CanInvite(false, password) ? DiscordJoinSecret.Encode(server.Address) : null;
            string id = server != null ? "server-" + server.Address : "";
            return (_join.SessionDisplayName, id, players, Math.Max(serverMax, players), secret);
        }
    }
}
