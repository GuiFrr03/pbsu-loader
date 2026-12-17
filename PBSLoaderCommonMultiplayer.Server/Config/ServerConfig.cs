using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PBSLoaderCommonMultiplayer.Protocol;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Servers;
using PBSLoaderCommonMultiplayer.Protocol.Validation;
using PBSLoaderCommonMultiplayer.Server.Traffic;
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

        public ContentConfig Content { get; init; } = ContentConfig.Empty;

        public TrafficConfig Traffic { get; init; } = TrafficConfig.Default;

        public DirectoryConfig Directory { get; init; } = DirectoryConfig.Default;

        public UpdateConfig Update { get; init; } = UpdateConfig.Default;

        /// <summary>
        /// Seção [estacionados]: mesma semente para os sorteios do mapa (objetos <c>_rand_NN_</c>, como carros parados) de
        /// todos os jogadores.
        /// </summary>
        public bool SharedMapRandom { get; init; } = true;

        /// <summary>Seção [carona]: jogador a pé sobe no ônibus de outro e viaja sentado (ADR-MP10).</summary>
        public bool Rides { get; init; } = true;

        public string IdentityFile { get; init; } = "";
    }

    /// <summary>Como o servidor volta depois de trocar de versão; <see cref="Automatic"/> decide pelo ambiente (ADR-MP9).</summary>
    internal enum RestartMode
    {
        Automatic,
        Relaunch,
        Exit,
    }

    /// <summary>Seção [atualizacao]: busca de versões novas do mp-servidor nas releases do GitHub.</summary>
    internal sealed record UpdateConfig(bool Enabled, int CheckEveryHours, int IdleMinutes, RestartMode Restart)
    {
        public static readonly UpdateConfig Default = new(true, 6, 10, RestartMode.Automatic);
    }

    /// <summary>Seção [diretorio]: anúncio opcional do servidor na lista pública do multiplayer.</summary>
    internal sealed record DirectoryConfig(bool Public, string PublicHost, string Url)
    {
        public static readonly DirectoryConfig Default = new(false, "", DirectoryProtocol.DefaultDirectoryUrl);
    }

    /// <summary>
    /// Seção [conteudo]: de onde o preparar lê os mods e para onde grava; <see cref="BaseUrl"/> é outra hospedagem dos
    /// manifestos e blocos, anunciada no catálogo.
    /// </summary>
    internal sealed record ContentConfig(string BusFolder, string MapFolder, IReadOnlyList<string> Buses, string PreparedFolder, string? BaseUrl,
        bool AutoPrepare = false)
    {
        public static readonly ContentConfig Empty = new("", "", Array.Empty<string>(), "conteudo", null, false);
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
            TomlTable content = Section(root, "conteudo", errors);
            TomlTable traffic = Section(root, "trafego", errors);
            TomlTable directory = Section(root, "diretorio", errors);
            TomlTable update = Section(root, "atualizacao", errors);
            TomlTable parked = Section(root, "estacionados", errors);
            TomlTable rides = Section(root, "carona", errors);

            string name = Text(server, "servidor.nome", "nome", "Servidor PBSU", errors);
            int port = Integer(server, "servidor.porta", "porta", 7777, 1024, 65535, errors);
            int maxPlayers = Integer(server, "servidor.max_jogadores", "max_jogadores", 32, 1, ServerConfig.MaxPlayersLimit, errors);
            int maxPerAddress = Integer(server, "servidor.max_por_ip", "max_por_ip", 4, 1, ServerConfig.MaxPlayersLimit, errors);
            string password = Text(server, "servidor.senha", "senha", "", errors, trim: false);
            string identityFile = Text(server, "servidor.identidade", "identidade", "identidade.key", errors);
            string mapName = Text(map, "mapa.nome", "nome", "", errors);
            string logFolder = Text(log, "log.pasta", "pasta", "logs", errors);

            ContentConfig contentConfig = ReadContent(content, baseFolder, errors);
            TrafficConfig trafficConfig = ReadTraffic(traffic, errors);
            DirectoryConfig directoryConfig = ReadDirectory(directory, errors);
            UpdateConfig updateConfig = ReadUpdate(update, errors);
            bool sharedMapRandom = Flag(parked, "estacionados.habilitado", "habilitado", true, errors);
            bool ridesEnabled = Flag(rides, "carona.habilitado", "habilitado", true, errors);

            CheckServerText(name, "servidor.nome", errors);
            CheckServerText(mapName, "mapa.nome", errors);
            if (mapName.Length == 0 && !(contentConfig.AutoPrepare && contentConfig.MapFolder.Length > 0))
                errors.Add("mapa.nome é obrigatório");
            if (password.Length > 128) errors.Add("servidor.senha passa de 128 caracteres");
            if (identityFile.Length == 0) errors.Add("servidor.identidade não pode ficar vazio");

            string resolvedIdentity = identityFile.Length == 0 ? "" : Rooted(identityFile, baseFolder);
            if (resolvedIdentity.Length > 0 && IsInside(resolvedIdentity, contentConfig.PreparedFolder))
                errors.Add("servidor.identidade não pode ficar dentro de conteudo.pasta_preparada");

            if (errors.Count > 0) return new Result(null, errors);
            return new Result(new ServerConfig(name, port, maxPlayers, maxPerAddress, password, mapName, Rooted(logFolder, baseFolder))
            {
                Content = contentConfig,
                Traffic = trafficConfig,
                Directory = directoryConfig,
                Update = updateConfig,
                SharedMapRandom = sharedMapRandom,
                Rides = ridesEnabled,
                IdentityFile = resolvedIdentity,
            }, errors);
        }

        static UpdateConfig ReadUpdate(TomlTable update, List<string> errors)
        {
            UpdateConfig fallback = UpdateConfig.Default;
            bool enabled = Flag(update, "atualizacao.habilitado", "habilitado", fallback.Enabled, errors);
            int hours = Integer(update, "atualizacao.verificar_a_cada_horas", "verificar_a_cada_horas", fallback.CheckEveryHours, 1, 168, errors);
            int idle = Integer(update, "atualizacao.minutos_vazio", "minutos_vazio", fallback.IdleMinutes, 1, 1440, errors);
            string restart = Text(update, "atualizacao.reinicio", "reinicio", "automatico", errors);
            RestartMode mode = fallback.Restart;
            switch (restart)
            {
                case "automatico": mode = RestartMode.Automatic; break;
                case "relancar": mode = RestartMode.Relaunch; break;
                case "sair": mode = RestartMode.Exit; break;
                default: errors.Add("atualizacao.reinicio deveria ser \"automatico\", \"relancar\" ou \"sair\""); break;
            }
            return new UpdateConfig(enabled, hours, idle, mode);
        }

        static bool IsInside(string filePath, string folderPath)
        {
            string file = Path.GetFullPath(filePath);
            string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderPath)) + Path.DirectorySeparatorChar;
            return file.StartsWith(folder, StringComparison.OrdinalIgnoreCase);
        }

        static DirectoryConfig ReadDirectory(TomlTable directory, List<string> errors)
        {
            bool isPublic = Flag(directory, "diretorio.publico", "publico", DirectoryConfig.Default.Public, errors);
            string publicHost = Text(directory, "diretorio.endereco_publico", "endereco_publico", DirectoryConfig.Default.PublicHost, errors);
            string url = Text(directory, "diretorio.url", "url", DirectoryConfig.Default.Url, errors);
            if (url.Length == 0) url = DirectoryProtocol.DefaultDirectoryUrl;

            if (publicHost.Length > 0)
            {
                string checkText = publicHost.Contains(':') && !publicHost.StartsWith("[", StringComparison.Ordinal)
                    ? $"[{publicHost}]:7777"
                    : $"{publicHost}:7777";
                if (!ServerAddress.TryParse(checkText, out ServerAddress? parsed, out _) || parsed == null)
                    errors.Add("diretorio.endereco_publico deve ser um domínio ou IP válido (sem porta)");
                else
                    publicHost = parsed.Host;
            }
            if (!DirectoryProtocol.IsValidDirectoryUrl(url))
                errors.Add($"diretorio.url deveria ser um endereço http:// ou https:// de até {CatalogJson.MaxUrlChars} caracteres, sem ?consulta, #fragmento nem usuário");

            return new DirectoryConfig(isPublic, publicHost, url.TrimEnd('/'));
        }

        static TrafficConfig ReadTraffic(TomlTable traffic, List<string> errors)
        {
            bool enabled = Flag(traffic, "trafego.habilitado", "habilitado", TrafficConfig.Default.Enabled, errors);
            int maxVehicles = Integer(traffic, "trafego.max_veiculos", "max_veiculos", TrafficConfig.Default.MaxVehicles, 0, 120, errors);
            int radius = Integer(traffic, "trafego.raio_metros", "raio_metros", (int)TrafficConfig.Default.RadiusMetres, 80, 400, errors);
            int maxPerPlayer = Integer(traffic, "trafego.max_por_jogador", "max_por_jogador", TrafficConfig.Default.MaxPerPlayer, 1,
                Protocol.Messages.TrafficBatch.MaxVehiclesPerPacket, errors);
            return new TrafficConfig(enabled && maxVehicles > 0, maxVehicles, radius, maxPerPlayer);
        }

        static ContentConfig ReadContent(TomlTable content, string baseFolder, List<string> errors)
        {
            string busFolder = Text(content, "conteudo.pasta_onibus", "pasta_onibus", "", errors);
            string mapFolder = Text(content, "conteudo.pasta_mapas", "pasta_mapas", "", errors);
            string prepared = Text(content, "conteudo.pasta_preparada", "pasta_preparada", "conteudo", errors);
            string baseUrl = Text(content, "conteudo.url_base", "url_base", "", errors);
            bool autoPrepare = Flag(content, "conteudo.auto_preparar", "auto_preparar", false, errors);
            var buses = new List<string>();
            if (content.TryGetValue("onibus", out object? list))
            {
                if (list is TomlArray array && array.All(item => item is string))
                    buses.AddRange(array.Cast<string>().Select(item => item.Trim()));
                else
                    errors.Add("conteudo.onibus deveria ser uma lista de nomes de .ini");
            }
            if (baseUrl.Length > 0 && !CatalogJson.IsContentBaseUrl(baseUrl))
                errors.Add($"conteudo.url_base deveria ser um endereço http:// ou https:// de até {CatalogJson.MaxUrlChars} caracteres, sem ?consulta, #fragmento nem usuário");
            return new ContentConfig(
                busFolder.Length == 0 ? "" : Rooted(busFolder, baseFolder),
                mapFolder.Length == 0 ? "" : Rooted(mapFolder, baseFolder),
                buses,
                Rooted(prepared, baseFolder),
                baseUrl.Length == 0 ? null : baseUrl.TrimEnd('/'),
                autoPrepare);
        }

        static string Rooted(string path, string baseFolder) => Path.IsPathRooted(path) ? path : Path.Combine(baseFolder, path);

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

        static bool Flag(TomlTable table, string label, string key, bool fallback, List<string> errors)
        {
            if (!table.TryGetValue(key, out object? value)) return fallback;
            if (value is bool flag) return flag;
            errors.Add($"{label} deveria ser verdadeiro ou falso (true/false)");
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
            if (!TextRules.IsDisplayText(value, int.MaxValue))
                errors.Add($"{label} tem caractere de controle ou invisível");
        }
    }
}
