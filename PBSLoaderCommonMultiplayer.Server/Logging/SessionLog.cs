using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PBSLoaderCommonMultiplayer.Server.Logging
{
    internal sealed record SessionEvent(
        [property: JsonPropertyName("utc")] DateTime Utc,
        [property: JsonPropertyName("operation")] string Operation,
        [property: JsonPropertyName("player_id")] int? PlayerId = null,
        [property: JsonPropertyName("name")] string? Name = null,
        [property: JsonPropertyName("address")] string? Address = null,
        [property: JsonPropertyName("vehicle")] string? Vehicle = null,
        [property: JsonPropertyName("reason")] string? Reason = null);

    internal interface ISessionLog
    {
        void Write(SessionEvent entry);
    }

    /// <summary>
    /// Arquivo JSONL só de acréscimo, um por dia UTC. Falha de escrita vai para o console e o jogo continua:
    /// ninguém deve cair porque o disco encheu.
    /// </summary>
    internal sealed class JsonlSessionLog : ISessionLog
    {
        static readonly JsonSerializerOptions Options = new()
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };

        readonly string _folder;
        readonly Action<string> _reportFailure;

        public JsonlSessionLog(string folder, Action<string> reportFailure)
        {
            _folder = folder;
            _reportFailure = reportFailure;
        }

        public int FailedWrites { get; private set; }

        public void Write(SessionEvent entry)
        {
            try
            {
                Directory.CreateDirectory(_folder);
                string file = Path.Combine(_folder, $"sessao-{entry.Utc:yyyyMMdd}.jsonl");
                string line = JsonSerializer.Serialize(entry, Options) + "\n";
                using var stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.Read);
                byte[] bytes = Encoding.UTF8.GetBytes(line);
                stream.Write(bytes, 0, bytes.Length);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                FailedWrites++;
                _reportFailure($"log da sessão não gravou: {e.Message}");
            }
        }
    }

    /// <summary>Endereço que aparece no log: dá para ver abuso vindo de uma rede, não dá para achar uma casa.</summary>
    internal static class AddressMasking
    {
        public static string Mask(IPAddress address)
        {
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            byte[] bytes = address.GetAddressBytes();
            if (address.AddressFamily == AddressFamily.InterNetwork)
                return $"{bytes[0]}.{bytes[1]}.{bytes[2]}.0/24";
            for (int i = 6; i < bytes.Length; i++) bytes[i] = 0;
            return new IPAddress(bytes) + "/48";
        }
    }
}
