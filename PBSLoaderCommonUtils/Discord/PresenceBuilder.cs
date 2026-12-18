using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace PBSLoaderCommonUtils.Discord
{
    internal enum PresencePhase { Menu, Selection, Loading, Driving }

    /// <summary>O que o jogo está fazendo agora, já sem nenhuma dependência da Unity.</summary>
    internal sealed class PresenceSnapshot
    {
        internal PresencePhase Phase;
        internal string MapName = "";
        internal string VehicleName = "";
        /// <summary>Quando o jogador entrou neste mapa (segundos Unix); 0 não mostra o tempo.</summary>
        internal long StartedAtUnix;
        internal SalaDiscord Room;
        internal bool ShowJoinButton = true;
    }

    /// <summary>Monta o JSON da atividade do Discord (campo "activity" do comando SET_ACTIVITY).</summary>
    internal static class PresenceBuilder
    {
        // O Discord recusa details/state com menos de 2 ou mais de 128 caracteres e segredos acima de 128 bytes.
        internal const int MaxText = 128;
        internal const int MaxSecretBytes = 128;
        internal const string LargeImageKey = "logo";

        internal static string Build(PresenceSnapshot s)
        {
            (string details, string state) = Texts(s);
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                WriteText(w, "details", details);
                WriteText(w, "state", state);
                if (s.Phase == PresencePhase.Driving && s.StartedAtUnix > 0)
                {
                    w.WriteStartObject("timestamps");
                    w.WriteNumber("start", s.StartedAtUnix);
                    w.WriteEndObject();
                }
                WriteAssets(w, s);
                WriteParty(w, s);
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        internal static (string Details, string State) Texts(PresenceSnapshot s)
        {
            bool inRoom = s.Room != null && s.Room.Nome.Length > 0;
            switch (s.Phase)
            {
                case PresencePhase.Menu:
                    return ("No menu principal", "");
                case PresencePhase.Selection:
                    return (inRoom ? "Multiplayer: " + s.Room.Nome : "Escolhendo ônibus e mapa", "");
                case PresencePhase.Loading:
                    return (inRoom ? "Multiplayer: " + s.Room.Nome : "Carregando a partida", s.MapName);
                default:
                    return inRoom
                        ? ("Multiplayer: " + s.Room.Nome, Join(" · ", s.MapName, s.VehicleName))
                        : (Prefixed("Mapa: ", s.MapName, "Dirigindo"), Prefixed("Ônibus: ", s.VehicleName, ""));
            }
        }

        static string Prefixed(string prefix, string value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : prefix + value.Trim();

        static string Join(string separator, string a, string b)
        {
            bool hasA = !string.IsNullOrWhiteSpace(a), hasB = !string.IsNullOrWhiteSpace(b);
            return hasA && hasB ? a.Trim() + separator + b.Trim() : hasA ? a.Trim() : hasB ? b.Trim() : "";
        }

        static void WriteText(Utf8JsonWriter w, string name, string text)
        {
            string clean = Truncate(text);
            if (clean.Length >= 2) w.WriteString(name, clean);
        }

        static void WriteAssets(Utf8JsonWriter w, PresenceSnapshot s)
        {
            w.WriteStartObject("assets");
            w.WriteString("large_image", LargeImageKey);
            string caption = Join(" · ", s.MapName, s.VehicleName);
            if (Truncate(caption).Length >= 2) w.WriteString("large_text", Truncate(caption));
            w.WriteEndObject();
        }

        static void WriteParty(Utf8JsonWriter w, PresenceSnapshot s)
        {
            SalaDiscord room = s.Room;
            if (room == null || room.Id.Length == 0 || room.Maximo < 1) return;
            w.WriteStartObject("party");
            w.WriteString("id", Truncate(room.Id));
            w.WriteStartArray("size");
            w.WriteNumberValue(Math.Max(1, Math.Min(room.Jogadores, room.Maximo)));
            w.WriteNumberValue(room.Maximo);
            w.WriteEndArray();
            w.WriteEndObject();
            if (s.ShowJoinButton && JoinSecretFits(room.SegredoDeEntrada))
            {
                w.WriteStartObject("secrets");
                w.WriteString("join", room.SegredoDeEntrada);
                w.WriteEndObject();
            }
        }

        internal static bool JoinSecretFits(string secret) =>
            !string.IsNullOrEmpty(secret) && Encoding.UTF8.GetByteCount(secret) <= MaxSecretBytes;

        static string Truncate(string text)
        {
            string value = (text ?? "").Trim();
            if (value.Length <= MaxText) return value;
            // Não corta no meio de um par substituto.
            int cut = char.IsHighSurrogate(value[MaxText - 2]) ? MaxText - 2 : MaxText - 1;
            return value.Substring(0, cut) + "…";
        }
    }
}
