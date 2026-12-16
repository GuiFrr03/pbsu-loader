using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using PBSLoaderCommonInterface.Atualizacoes;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Interface
{
    public class ModUpdateCheckTests
    {
        const string Repo = "Sebola3461/pbsu-loader";
        static readonly CatalogMod Ui = new("PBSLoaderCommonInterface", Repo, "pbsloadercommoninterface-v", "PBSLoaderCommonInterface.dll");
        static readonly CatalogMod Mp = new("PBSLoaderCommonMultiplayer", Repo, "pbsloadercommonmultiplayer-v", "PBSLoaderCommonMultiplayer.zip");

        static string Release(string tag, string asset, bool draft = false, bool pre = false, string? url = null) =>
            $"{{\"tag_name\":\"{tag}\",\"draft\":{(draft ? "true" : "false")},\"prerelease\":{(pre ? "true" : "false")}," +
            $"\"html_url\":\"{url ?? $"https://github.com/{Repo}/releases/tag/{tag}"}\",\"assets\":[{{\"name\":\"{asset}\"}}]}}";

        static string Releases(params string[] items) => "[" + string.Join(",", items) + "]";

        [Theory]
        [InlineData("0.12.2", "0.12.2.0")]
        [InlineData("v1.2", "1.2.0.0")]
        [InlineData("1", "1.0.0.0")]
        [InlineData("1.2.0-beta", "1.2.0.0")]
        [InlineData("1.2.3.4", "1.2.3.4")]
        [InlineData(" V0.9.0 ", "0.9.0.0")]
        public void ParseVersionNormalizesLikeTheInstaller(string text, string expected) =>
            Assert.Equal(Version.Parse(expected), ModUpdateCheck.ParseVersion(text));

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("beta")]
        [InlineData("...")]
        [InlineData("1..2")]
        public void ParseVersionRejectsTextWithoutVersion(string? text) => Assert.Null(ModUpdateCheck.ParseVersion(text!));

        [Fact]
        public void ShortVersionOmitsAZeroRevision()
        {
            Assert.Equal("0.12.3", ModUpdateCheck.Short(new Version(0, 12, 3, 0)));
            Assert.Equal("1.2.3.4", ModUpdateCheck.Short(new Version(1, 2, 3, 4)));
        }

        [Fact]
        public void ParseCatalogKeepsCompleteEntriesOnly()
        {
            string json = "{\"mods\":[" +
                "{\"id\":\"A\",\"repo\":\"o/r\",\"tag\":\"a-v\",\"arquivo\":\"A.dll\"}," +
                "{\"id\":\"B\",\"repo\":\"o/r\",\"tag\":\"b-v\"}," +
                "{\"id\":\"C\",\"repo\":\"no-slash\",\"tag\":\"c-v\",\"arquivo\":\"C.dll\"}," +
                "{\"id\":\"D\",\"repo\":\"o/..\",\"tag\":\"d-v\",\"arquivo\":\"D.dll\"}," +
                "{\"id\":\"E\",\"repo\":\"o/r?x=1\",\"tag\":\"e-v\",\"arquivo\":\"E.dll\"}," +
                "{\"id\":7,\"repo\":\"o/r\",\"tag\":\"f-v\",\"arquivo\":\"F.dll\"}," +
                "\"junk\"]}";
            IReadOnlyList<CatalogMod> mods = ModUpdateCheck.ParseCatalog(json);
            Assert.Equal(new[] { new CatalogMod("A", "o/r", "a-v", "A.dll") }, mods);
        }

        [Theory]
        [InlineData("[]")]
        [InlineData("{}")]
        [InlineData("{\"mods\":{}}")]
        public void ParseCatalogWithoutModListIsEmpty(string json) => Assert.Empty(ModUpdateCheck.ParseCatalog(json));

        [Fact]
        public void ParseCatalogRejectsInvalidJson() =>
            Assert.ThrowsAny<JsonException>(() => ModUpdateCheck.ParseCatalog("<html>"));

        [Fact]
        public void ParseCatalogReadsTheRepositoryCatalog()
        {
            string path = System.IO.Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "catalogo.json");
            IReadOnlyList<CatalogMod> mods = ModUpdateCheck.ParseCatalog(System.IO.File.ReadAllText(path));
            Assert.Contains(mods, m => m == Ui);
            Assert.Contains(mods, m => m == Mp);
        }

        [Fact]
        public void NewestReleasePicksTheHighestPublishedVersionWithTheAsset()
        {
            string json = Releases(
                Release("pbsloadercommoninterface-v0.12.10", "PBSLoaderCommonInterface.dll", draft: true),
                Release("pbsloadercommoninterface-v0.12.9", "PBSLoaderCommonInterface.dll", pre: true),
                Release("pbsloadercommoninterface-v0.12.8", "Outro.dll"),
                Release("pbsloadercommoninterface-v0.12.3", "PBSLoaderCommonInterface.dll"),
                Release("pbsloadercommoninterface-v0.12.4", "PBSLoaderCommonInterface.dll"),
                Release("pbsloadercommoninterface-vbeta", "PBSLoaderCommonInterface.dll"),
                Release("pbsloadercommonmultiplayer-v9.0.0", "PBSLoaderCommonInterface.dll"),
                Release("pbsloadercommoninterface-v0.12.2", "PBSLoaderCommonInterface.dll"),
                "{\"draft\":false}",
                "{\"tag_name\":\"pbsloadercommoninterface-v5.0.0\"}",
                "{\"tag_name\":\"pbsloadercommoninterface-v6.0.0\",\"assets\":{}}");
            LatestRelease? latest = ModUpdateCheck.NewestRelease(json, Ui);
            Assert.NotNull(latest);
            Assert.Equal(new Version(0, 12, 4, 0), latest!.Version);
            Assert.Equal($"https://github.com/{Repo}/releases/tag/pbsloadercommoninterface-v0.12.4", latest.Url);
        }

        [Theory]
        [InlineData("https://evil.example/releases/x")]
        [InlineData("http://github.com/Sebola3461/pbsu-loader/releases/tag/x")]
        [InlineData("https://github.com/Sebola3461/pbsu-loader/releasesX")]
        public void NewestReleaseNeverPointsOutsideTheRepository(string url)
        {
            LatestRelease? latest = ModUpdateCheck.NewestRelease(
                Releases(Release("pbsloadercommoninterface-v1.0.0", "PBSLoaderCommonInterface.dll", url: url)), Ui);
            Assert.Equal($"https://github.com/{Repo}/releases", latest!.Url);
        }

        [Fact]
        public void NewestReleaseWithoutPageUsesTheReleasesList()
        {
            string json = "[{\"tag_name\":\"pbsloadercommoninterface-v1.0.0\",\"assets\":[{\"name\":\"PBSLoaderCommonInterface.dll\"}]}]";
            Assert.Equal($"https://github.com/{Repo}/releases", ModUpdateCheck.NewestRelease(json, Ui)!.Url);
        }

        [Theory]
        [InlineData("[]")]
        [InlineData("{\"message\":\"API rate limit exceeded\"}")]
        public void NewestReleaseIsNullWhenNothingMatches(string json) => Assert.Null(ModUpdateCheck.NewestRelease(json, Ui));

        [Fact]
        public void CompareListsOnlyInstalledModsBehindTheLatest()
        {
            var extra = new CatalogMod("PBSLoaderCommonExtra", Repo, "pbsloadercommonextra-v", "PBSLoaderCommonExtra.zip");
            var utils = new CatalogMod("PBSLoaderCommonUtils", Repo, "pbsloadercommonutils-v", "PBSLoaderCommonUtils.dll");
            var installed = new Dictionary<string, string>
            {
                ["PBSLoaderCommonInterface"] = "0.12.2",
                ["PBSLoaderCommonMultiplayer"] = "0.9.0",
                ["PBSLoaderCommonUtils"] = "sem versão",
                ["OutroMod"] = "1.0.0",
            };
            var latest = new Dictionary<string, LatestRelease?>
            {
                ["PBSLoaderCommonInterface"] = new(new Version(0, 12, 3, 0), "u1"),
                ["PBSLoaderCommonMultiplayer"] = new(new Version(0, 9, 0, 0), "u2"),
                ["PBSLoaderCommonExtra"] = new(new Version(9, 0, 0, 0), "u3"),
                ["PBSLoaderCommonUtils"] = new(new Version(9, 0, 0, 0), "u4"),
            };
            IReadOnlyList<ModUpdate> updates = ModUpdateCheck.Compare(new[] { Ui, Mp, extra, utils }, installed, m => latest[m.Id]);
            Assert.Equal(new[] { new ModUpdate("PBSLoaderCommonInterface", new Version(0, 12, 2, 0), new Version(0, 12, 3, 0), "u1") }, updates);
        }

        [Fact]
        public void CompareIgnoresModsWithoutRelease()
        {
            var installed = new Dictionary<string, string> { ["PBSLoaderCommonInterface"] = "0.1.0" };
            Assert.Empty(ModUpdateCheck.Compare(new[] { Ui }, installed, _ => null));
        }

        [Fact]
        public void CompareTreatsShortAndLongVersionsAsEqual()
        {
            var installed = new Dictionary<string, string> { ["PBSLoaderCommonInterface"] = "0.12" };
            Assert.Empty(ModUpdateCheck.Compare(new[] { Ui }, installed, _ => new LatestRelease(ModUpdateCheck.ParseVersion("0.12.0"), "u")));
        }

        [Fact]
        public void SignatureIsOrderIndependentAndChangesWithTheVersion()
        {
            var a = new ModUpdate("B", new Version(1, 0, 0, 0), new Version(1, 1, 0, 0), "u");
            var b = new ModUpdate("A", new Version(1, 0, 0, 0), new Version(2, 0, 0, 0), "u");
            Assert.Equal("A=2.0.0;B=1.1.0", ModUpdateCheck.Signature(new[] { a, b }));
            Assert.Equal(ModUpdateCheck.Signature(new[] { a, b }), ModUpdateCheck.Signature(new[] { b, a }));
            Assert.NotEqual(ModUpdateCheck.Signature(new[] { a, b }),
                ModUpdateCheck.Signature(new[] { a, b with { Latest = new Version(2, 0, 1, 0) } }));
        }

        [Fact]
        public void DescribeListsOneLinePerMod()
        {
            var updates = new[]
            {
                new ModUpdate("A", new Version(1, 0, 0, 0), new Version(1, 1, 0, 0), "u"),
                new ModUpdate("B", new Version(0, 9, 0, 0), new Version(0, 9, 1, 0), "u"),
            };
            Assert.Equal("• A: 1.0.0 → 1.1.0\n• B: 0.9.0 → 0.9.1", ModUpdateCheck.Describe(updates));
            Assert.Equal(2, ModUpdateCheck.Describe(updates).Split('\n').Count());
        }

        [Fact]
        public void ReleasesUrlTargetsTheGitHubApi() =>
            Assert.Equal("https://api.github.com/repos/o/r/releases?per_page=100", ModUpdateCheck.ReleasesUrl("o/r"));
    }
}
