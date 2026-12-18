using System.Text;
using System.Text.Json;
using PBSLoaderCommonUtils.Discord;
using Xunit;

namespace PBSLoaderCommonUtils.Tests.Discord
{
    public class PresenceBuilderTests
    {
        static JsonElement Parse(PresenceSnapshot snapshot) => JsonDocument.Parse(PresenceBuilder.Build(snapshot)).RootElement;

        static PresenceSnapshot Driving(SalaDiscord room = null) => new()
        {
            Phase = PresencePhase.Driving,
            MapName = "GraficosLab",
            VehicleName = "Millennium III",
            StartedAtUnix = 1_800_000_000,
            Room = room
        };

        [Fact]
        public void SoloDrivingShowsMapVehicleAndStartTime()
        {
            JsonElement activity = Parse(Driving());

            Assert.Equal("Mapa: GraficosLab", activity.GetProperty("details").GetString());
            Assert.Equal("Ônibus: Millennium III", activity.GetProperty("state").GetString());
            Assert.Equal(1_800_000_000, activity.GetProperty("timestamps").GetProperty("start").GetInt64());
            Assert.False(activity.TryGetProperty("party", out _));
            Assert.False(activity.TryGetProperty("secrets", out _));
        }

        [Fact]
        public void MenuHasNoTimerAndNoVehicle()
        {
            JsonElement activity = Parse(new PresenceSnapshot { Phase = PresencePhase.Menu, StartedAtUnix = 1_800_000_000 });

            Assert.Equal("No menu principal", activity.GetProperty("details").GetString());
            Assert.False(activity.TryGetProperty("state", out _));
            Assert.False(activity.TryGetProperty("timestamps", out _));
        }

        [Fact]
        public void OpenRoomPublishesPartyAndJoinSecret()
        {
            JsonElement activity = Parse(Driving(new SalaDiscord("Sala do Zé", "room-1", 3, 8, "10.0.0.5:7777")));

            Assert.Equal("Multiplayer: Sala do Zé", activity.GetProperty("details").GetString());
            Assert.Equal("GraficosLab · Millennium III", activity.GetProperty("state").GetString());
            JsonElement party = activity.GetProperty("party");
            Assert.Equal("room-1", party.GetProperty("id").GetString());
            Assert.Equal(3, party.GetProperty("size")[0].GetInt32());
            Assert.Equal(8, party.GetProperty("size")[1].GetInt32());
            Assert.Equal("10.0.0.5:7777", activity.GetProperty("secrets").GetProperty("join").GetString());
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void RoomWithoutSecretShowsPartyButNoJoinButton(string secret)
        {
            JsonElement activity = Parse(Driving(new SalaDiscord("Privada", "room-2", 2, 4, secret)));

            Assert.True(activity.TryGetProperty("party", out _));
            Assert.False(activity.TryGetProperty("secrets", out _));
        }

        [Fact]
        public void JoinButtonCanBeHiddenByThePlayer()
        {
            PresenceSnapshot snapshot = Driving(new SalaDiscord("Aberta", "room-3", 1, 4, "host:7777"));
            snapshot.ShowJoinButton = false;

            Assert.False(Parse(snapshot).TryGetProperty("secrets", out _));
        }

        [Fact]
        public void SecretOverTheDiscordLimitIsDropped()
        {
            string tooLong = new('a', PresenceBuilder.MaxSecretBytes + 1);

            Assert.False(Parse(Driving(new SalaDiscord("Aberta", "room-4", 1, 4, tooLong))).TryGetProperty("secrets", out _));
            Assert.True(PresenceBuilder.JoinSecretFits(new string('a', PresenceBuilder.MaxSecretBytes)));
        }

        [Fact]
        public void PlayerCountIsKeptInsideTheRoomLimits()
        {
            JsonElement size = Parse(Driving(new SalaDiscord("Cheia", "room-5", 12, 8, "h:7777"))).GetProperty("party").GetProperty("size");

            Assert.Equal(8, size[0].GetInt32());
            Assert.Equal(8, size[1].GetInt32());
        }

        [Fact]
        public void LongTextsAreCutToTheDiscordLimit()
        {
            PresenceSnapshot snapshot = Driving();
            snapshot.MapName = new string('m', 400);

            string details = Parse(snapshot).GetProperty("details").GetString();

            Assert.Equal(PresenceBuilder.MaxText, details.Length);
            Assert.EndsWith("…", details);
        }

        [Fact]
        public void TextsShorterThanTwoCharactersAreOmittedBecauseDiscordRejectsThem()
        {
            PresenceSnapshot snapshot = Driving();
            snapshot.VehicleName = "";

            Assert.False(Parse(snapshot).TryGetProperty("state", out _));
        }

        [Fact]
        public void LoadingShowsTheMapBeingLoaded()
        {
            JsonElement activity = Parse(new PresenceSnapshot { Phase = PresencePhase.Loading, MapName = "Centro" });

            Assert.Equal("Carregando a partida", activity.GetProperty("details").GetString());
            Assert.Equal("Centro", activity.GetProperty("state").GetString());
        }

        [Fact]
        public void BuildProducesUtf8WithoutEscapingAccentsIntoGarbage()
        {
            string json = PresenceBuilder.Build(Driving());

            Assert.Equal("Ônibus: Millennium III", JsonDocument.Parse(Encoding.UTF8.GetBytes(json)).RootElement.GetProperty("state").GetString());
        }
    }
}
