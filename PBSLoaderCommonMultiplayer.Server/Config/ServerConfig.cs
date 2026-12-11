using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using PBSLoaderCommonMultiplayer.Protocol;
using Tomlyn;
using Tomlyn.Model;

namespace PBSLoaderCommonMultiplayer.Server.Config
{
    internal sealed record ServerConfig(
        string ServerName,
        int Port,
        int MaxPlayers,
        int MaxPerAddress,
        string Password,
        string MapName,
        string LogFolder)
    {
        internal const int MaxPlayersLimit = 64;

        public bool PasswordRequired => Password.Length > 0;
    }

    /// <summary>Lê o servidor.toml e lista todos os problemas de uma vez, para quem administra corrigir tudo numa passada só.</summary>
    internal static class ServerConfigLoader
    {
        internal sealed record Result(ServerConfig? Config, IReadOnlyList<string> Errors);

        public static Result LoadFile(string path)
        {
            if (!File.Exists(path)) return new Result(null, new[] { $"arquivo não encontrado: {path}" });
            string folder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".";
            return Parse(File.ReadAllText(path), folder);
        }

        public static Result Parse(string text, string baseFolder)
        {
            var errors = new List<string>();
            TomlTable root;
            try
            {
                root = Toml.ToModel(text);
            }
            catch (TomlException e)
            {
                return new Result(null, new[] { "TOML inválido: " + e.Message });
            }

            TomlTable server = Section(root, "servidor", errors);
            TomlTable map = Section(root, "mapa", errors);
            TomlTable log = Section(root, "log", errors);

            string name = Text(server, "servidor.nome", "nome", "Servidor PBSU", errors);
            int port = Integer(server, "servidor.porta", "porta", 7777, 1024, 65535, errors);
            int maxPlayers = Integer(server, "servidor.max_jogadores", "max_jogadores", 32, 1, ServerConfig.MaxPlayersLimit, errors);
            int maxPerAddress = Integer(server, "servidor.max_por_ip", "max_por_ip", 4, 1, ServerConfig.MaxPlayersLimit, errors);
            string password = Text(server, "servidor.senha", "senha", "", errors, trim: false);
            string mapName = Text(map, "mapa.nome", "nome", "", errors);
            string logFolder = Text(log, "log.pasta", "pasta", "logs", errors);

            CheckServerText(name, "servidor.nome", errors);
            CheckServerText(mapName, "mapa.nome", errors);
            if (mapName.Length == 0) errors.Add("mapa.nome é obrigatório");
            if (password.Length > 128) errors.Add("servidor.senha passa de 128 caracteres");

            if (errors.Count > 0) return new Result(null, errors);
            string logPath = Path.IsPathRooted(logFolder) ? logFolder : Path.Combine(baseFolder, logFolder);
            return new Result(new ServerConfig(name, port, maxPlayers, maxPerAddress, password, mapName, logPath), errors);
        }

        static TomlTable Section(TomlTable root, string key, List<string> errors)
        {
            if (!root.TryGetValue(key, out object? value)) return new TomlTable();
            if (value is TomlTable table) return table;
            errors.Add($"[{key}] deveria ser uma seção");
            return new TomlTable();
        }

        static string Text(TomlTable table, string label, string key, string fallback, List<string> errors, bool trim = true)
        {
            if (!table.TryGetValue(key, out object? value)) return fallback;
            if (value is string text) return trim ? text.Trim() : text;
            errors.Add($"{label} deveria ser texto");
            return fallback;
        }

        static int Integer(TomlTable table, string label, string key, int fallback, int min, int max, List<string> errors)
        {
            if (!table.TryGetValue(key, out object? value)) return fallback;
            if (value is long number && number >= min && number <= max) return (int)number;
            errors.Add($"{label} deveria ser um número inteiro entre {min} e {max}");
            return fallback;
        }

        static void CheckServerText(string value, string label, List<string> errors)
        {
            if (Encoding.UTF8.GetByteCount(value) > ProtocolLimits.MaxServerTextBytes)
                errors.Add($"{label} passa de {ProtocolLimits.MaxServerTextBytes} bytes");
            foreach (char c in value)
            {
                if (!char.IsControl(c)) continue;
                errors.Add($"{label} tem caractere de controle");
                break;
            }
        }
    }
}
