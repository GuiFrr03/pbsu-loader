using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PBSLoaderCommonMultiplayer.Protocol;
using PBSLoaderCommonMultiplayer.Protocol.Security;
using PBSLoaderCommonMultiplayer.Server.Update;
using PBSLoaderCommonMultiplayer.Tests.Content;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Server
{
    public class ReleaseUpdateTests
    {
        static readonly string Sha = new('a', 64);

        static ReleaseManifest Manifest(string version = "1.2.3") =>
            new(ReleaseManifest.ProductName, new Version(version), 3, $"mp-servidor-{version}.zip", Sha, 1000);

        static byte[] Json(object value) => JsonSerializer.SerializeToUtf8Bytes(value);

        [Fact]
        public void ReleaseSignatureVerifiesOnlyTheSameBytesAndKey()
        {
            using ServerIdentity key = ServerIdentity.Create();
            using ServerIdentity other = ServerIdentity.Create();
            byte[] data = Encoding.UTF8.GetBytes("manifesto");
            byte[] signature = ReleaseSignature.Sign(key, data);

            Assert.True(ReleaseSignature.Verify(key.PublicKey, data, signature));
            Assert.False(ReleaseSignature.Verify(other.PublicKey, data, signature));
            Assert.False(ReleaseSignature.Verify(key.PublicKey, Encoding.UTF8.GetBytes("manifestO"), signature));
            Assert.False(ReleaseSignature.Verify(key.PublicKey, data, signature.AsSpan(0, 10)));
            Assert.False(ReleaseSignature.Verify(new byte[5], data, signature));
        }

        [Fact]
        public void ReleaseSignatureIsNotInterchangeableWithTheServerHandshake()
        {
            using ServerIdentity key = ServerIdentity.Create();
            byte[] info = key.SignInfo(7, 3, null);
            byte[] payload = new byte[13];
            Assert.False(ReleaseSignature.Verify(key.PublicKey, payload, info));
            Assert.False(ServerIdentity.VerifyInfo(key.PublicKey, 7, 3, null, ReleaseSignature.Sign(key, payload)));
        }

        [Fact]
        public void EnvelopeRoundTripsWithTheTrustedKey()
        {
            using ServerIdentity key = ServerIdentity.Create();
            byte[] envelope = ReleaseEnvelope.Create(Manifest(), key);

            ReleaseManifest? opened = ReleaseEnvelope.Open(envelope, key.PublicKey, out string reason);

            Assert.Equal(Manifest(), opened);
            Assert.Equal("", reason);
        }

        [Fact]
        public void EnvelopeSignedByAnotherKeyOrTamperedIsRejected()
        {
            using ServerIdentity key = ServerIdentity.Create();
            using ServerIdentity attacker = ServerIdentity.Create();
            byte[] forged = ReleaseEnvelope.Create(Manifest(), attacker);
            Assert.Null(ReleaseEnvelope.Open(forged, key.PublicKey, out string reason));
            Assert.Contains("assinatura", reason);

            byte[] good = ReleaseEnvelope.Create(Manifest(), key);
            using JsonDocument doc = JsonDocument.Parse(good);
            byte[] otherManifest = Manifest("9.9.9").ToJson();
            byte[] swapped = Json(new
            {
                manifest = Convert.ToBase64String(otherManifest),
                signature = doc.RootElement.GetProperty("signature").GetString(),
            });
            Assert.Null(ReleaseEnvelope.Open(swapped, key.PublicKey, out _));
        }

        [Theory]
        [InlineData("")]
        [InlineData("not json")]
        [InlineData("{\"manifest\":\"%%%\",\"signature\":\"AAAA\"}")]
        [InlineData("{\"manifest\":\"\",\"signature\":\"\"}")]
        [InlineData("null")]
        public void MalformedEnvelopesAreRejected(string text)
        {
            using ServerIdentity key = ServerIdentity.Create();
            Assert.Null(ReleaseEnvelope.Open(Encoding.UTF8.GetBytes(text), key.PublicKey, out string reason));
            Assert.NotEqual("", reason);
        }

        [Fact]
        public void OversizedEnvelopeIsRejectedUnread()
        {
            Assert.Null(ReleaseEnvelope.Open(new byte[ReleaseManifest.MaxEnvelopeBytes + 1], new byte[64], out string reason));
            Assert.Contains("tamanho", reason);
        }

        [Fact]
        public void SignedButInvalidManifestIsStillRejected()
        {
            using ServerIdentity key = ServerIdentity.Create();
            byte[] json = Json(new { product = "mp-servidor", version = "1.2.3", protocol = 3, file = "outro.zip", sha256 = Sha, size = 10 });
            byte[] envelope = Json(new
            {
                manifest = Convert.ToBase64String(json),
                signature = Convert.ToBase64String(ReleaseSignature.Sign(key, json)),
            });
            Assert.Null(ReleaseEnvelope.Open(envelope, key.PublicKey, out string reason));
            Assert.Contains("nome do zip", reason);
        }

        [Theory]
        [InlineData("{\"product\":\"outro\",\"version\":\"1.2.3\",\"protocol\":3,\"file\":\"mp-servidor-1.2.3.zip\",\"sha256\":\"S\",\"size\":10}", "produto")]
        [InlineData("{\"product\":\"mp-servidor\",\"version\":\"1.2\",\"protocol\":3,\"file\":\"mp-servidor-1.2.zip\",\"sha256\":\"S\",\"size\":10}", "versão inválida")]
        [InlineData("{\"product\":\"mp-servidor\",\"version\":\"1.2.3\",\"protocol\":0,\"file\":\"mp-servidor-1.2.3.zip\",\"sha256\":\"S\",\"size\":10}", "protocolo")]
        [InlineData("{\"product\":\"mp-servidor\",\"version\":\"1.2.3\",\"protocol\":70000,\"file\":\"mp-servidor-1.2.3.zip\",\"sha256\":\"S\",\"size\":10}", "protocolo")]
        [InlineData("{\"product\":\"mp-servidor\",\"version\":\"1.2.3\",\"protocol\":3,\"file\":\"mp-servidor-1.2.3.zip\",\"sha256\":\"XYZ\",\"size\":10}", "SHA-256")]
        [InlineData("{\"product\":\"mp-servidor\",\"version\":\"1.2.3\",\"protocol\":3,\"file\":\"mp-servidor-1.2.3.zip\",\"sha256\":\"S\",\"size\":0}", "tamanho")]
        [InlineData("{\"product\":\"mp-servidor\",\"version\":\"1.2.3\",\"protocol\":3,\"file\":\"mp-servidor-1.2.3.zip\",\"sha256\":\"S\",\"size\":99999999999}", "tamanho")]
        [InlineData("{\"product\":", "JSON")]
        [InlineData("null", "vazio")]
        public void ManifestFieldsAreValidated(string template, string expected)
        {
            Assert.Null(ReleaseManifest.Parse(Encoding.UTF8.GetBytes(template.Replace("\"S\"", "\"" + Sha + "\"")), out string reason));
            Assert.Contains(expected, reason);
        }

        [Theory]
        [InlineData("1.2.3", true)]
        [InlineData("0.0.0", true)]
        [InlineData("1.2", false)]
        [InlineData("1.2.3.4", false)]
        [InlineData("1.-2.3", false)]
        [InlineData("a.b.c", false)]
        [InlineData(null, false)]
        public void VersionsMustHaveThreeParts(string? text, bool valid) =>
            Assert.Equal(valid, ReleaseManifest.ParseVersion(text) != null);

        [Fact]
        public void AssemblyVersionIsNormalisedToThreeParts()
        {
            Assert.Equal(new Version(0, 8, 0), ReleaseManifest.Normalize(new Version(0, 8, 0, 0)));
            Assert.Equal(new Version(1, 2, 0), ReleaseManifest.Normalize(new Version(1, 2)));
            Assert.Equal("mp-servidor-v1.2.3", ReleaseManifest.TagName(new Version(1, 2, 3)));
        }

        static object Release(string tag, bool draft = false, bool pre = false, string? version = null, bool zip = true, bool envelope = true,
            string scheme = "https")
        {
            version ??= tag.Replace("mp-servidor-v", "");
            var assets = new System.Collections.Generic.List<object>
            {
                new { name = "LEIA-ME.md", browser_download_url = "https://github.com/x/LEIA-ME.md" },
            };
            if (zip) assets.Add(new { name = $"mp-servidor-{version}.zip", browser_download_url = $"{scheme}://github.com/x/mp-servidor-{version}.zip" });
            if (envelope)
                assets.Add(new { name = $"mp-servidor-{version}.release.json", browser_download_url = $"{scheme}://github.com/x/mp-servidor-{version}.release.json" });
            return new { tag_name = tag, draft, prerelease = pre, assets };
        }

        [Fact]
        public void SelectorPicksTheNewestServerReleaseAndIgnoresTheMod()
        {
            byte[] list = Json(new[]
            {
                Release("pbsloadercommonmultiplayer-v0.9.0", version: "0.9.0"),
                Release("mp-servidor-v0.8.1"),
                Release("mp-servidor-v0.10.0"),
                Release("mp-servidor-v0.9.5"),
            });
            ReleaseCandidate? found = ReleaseSelector.Newest(list, new Version(0, 8, 0));
            Assert.NotNull(found);
            Assert.Equal(new Version(0, 10, 0), found!.Version);
            Assert.Equal("https://github.com/x/mp-servidor-0.10.0.zip", found.ZipUrl.ToString());
            Assert.Equal("https://github.com/x/mp-servidor-0.10.0.release.json", found.EnvelopeUrl.ToString());
        }

        [Fact]
        public void SelectorSkipsDraftsPrereleasesIncompleteAndInsecureReleases()
        {
            byte[] list = Json(new[]
            {
                Release("mp-servidor-v2.0.0", draft: true),
                Release("mp-servidor-v1.9.0", pre: true),
                Release("mp-servidor-v1.8.0", zip: false),
                Release("mp-servidor-v1.7.0", envelope: false),
                Release("mp-servidor-v1.6.0", scheme: "http"),
                Release("mp-servidor-v1.5"),
                Release("mp-servidor-v1.0.1"),
            });
            Assert.Equal(new Version(1, 0, 1), ReleaseSelector.Newest(list, new Version(1, 0, 0))!.Version);
        }

        [Fact]
        public void SelectorNeverGoesBackOrSideways()
        {
            byte[] list = Json(new[] { Release("mp-servidor-v1.0.0"), Release("mp-servidor-v0.9.0") });
            Assert.Null(ReleaseSelector.Newest(list, new Version(1, 0, 0)));
            Assert.Null(ReleaseSelector.Newest(list, new Version(1, 0, 1)));
        }

        [Theory]
        [InlineData("")]
        [InlineData("{not json")]
        [InlineData("{}")]
        [InlineData("[null]")]
        [InlineData("null")]
        public void SelectorToleratesBadLists(string text) =>
            Assert.Null(ReleaseSelector.Newest(Encoding.UTF8.GetBytes(text), new Version(0, 0, 1)));

        [Fact]
        public void SelectorRejectsOversizedLists() =>
            Assert.Null(ReleaseSelector.Newest(new byte[ReleaseSelector.MaxListBytes + 1], new Version(0, 0, 1)));

        [Fact]
        public void EmbeddedReleaseKeyIsAValidP256Point()
        {
            Assert.Equal(ServerIdentity.PublicKeyBytes, ReleaseTrust.PublicKey.Length);
            using ServerIdentity key = ServerIdentity.Create();
            byte[] data = { 1, 2, 3 };
            Assert.False(ReleaseSignature.Verify(ReleaseTrust.PublicKey, data, ReleaseSignature.Sign(key, data)));
        }

        [Fact]
        public void ToolCreatesAKeyAndSignsAZipThatOpensWithIt()
        {
            using var folder = new TempFolder();
            string keyPath = Path.Combine(folder.Path, "chave.key");
            var output = new StringWriter();
            var error = new StringWriter();
            Assert.Equal(0, ReleaseTool.ShowKey(keyPath, output, error));
            Assert.True(File.Exists(keyPath));
            using ServerIdentity key = ServerIdentity.LoadOrCreate(keyPath);
            Assert.Contains(Convert.ToHexString(key.PublicKey), output.ToString());

            string zip = Path.Combine(folder.Path, "mp-servidor-1.4.2.zip");
            File.WriteAllBytes(zip, new byte[] { 9, 8, 7 });
            Assert.Equal(0, ReleaseTool.Sign(keyPath, zip, ProtocolLimits.Version, key.PublicKey, output, error));

            byte[] envelope = File.ReadAllBytes(Path.Combine(folder.Path, "mp-servidor-1.4.2.release.json"));
            ReleaseManifest? manifest = ReleaseEnvelope.Open(envelope, key.PublicKey, out _);
            Assert.NotNull(manifest);
            Assert.Equal(new Version(1, 4, 2), manifest!.Version);
            Assert.Equal(3, manifest.Size);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(new byte[] { 9, 8, 7 })).ToLowerInvariant(), manifest.Sha256);
        }

        [Fact]
        public void ToolWarnsWhenTheKeyIsNotTheEmbeddedOne()
        {
            using var folder = new TempFolder();
            string keyPath = Path.Combine(folder.Path, "chave.key");
            ReleaseTool.ShowKey(keyPath, TextWriter.Null, TextWriter.Null);
            string zip = Path.Combine(folder.Path, "mp-servidor-1.0.0.zip");
            File.WriteAllBytes(zip, new byte[] { 1 });
            var error = new StringWriter();

            Assert.Equal(1, ReleaseTool.Sign(keyPath, zip, 3, ReleaseTrust.PublicKey, TextWriter.Null, error));
            Assert.Contains("não é a embutida", error.ToString());
        }

        [Fact]
        public void CommandLineWiresTheReleaseCommands()
        {
            using var folder = new TempFolder();
            string keyPath = Path.Combine(folder.Path, "chave.key");
            string zip = Path.Combine(folder.Path, "mp-servidor-1.0.0.zip");
            File.WriteAllBytes(zip, new byte[] { 1 });

            Assert.Equal(2, PBSLoaderCommonMultiplayer.Server.Program.Main(new[] { "chave-release" }));
            Assert.Equal(0, PBSLoaderCommonMultiplayer.Server.Program.Main(new[] { "chave-release", "--chave", keyPath }));
            Assert.Equal(2, PBSLoaderCommonMultiplayer.Server.Program.Main(new[] { "assinar-release", "--chave", keyPath }));
            Assert.Equal(2, PBSLoaderCommonMultiplayer.Server.Program.Main(new[] { "assinar-release", "--chave", keyPath, "--zip", zip, "--protocolo", "0" }));
            Assert.Equal(2, PBSLoaderCommonMultiplayer.Server.Program.Main(new[] { "assinar-release", "--chave", keyPath, "--zip", zip, "--protocolo", "99999" }));
            Assert.Equal(1, PBSLoaderCommonMultiplayer.Server.Program.Main(new[] { "assinar-release", "--chave", keyPath, "--zip", zip, "--protocolo", "3" }));
            Assert.Equal(1, PBSLoaderCommonMultiplayer.Server.Program.Main(new[] { "assinar-release", "--chave", keyPath, "--zip", zip }));
            Assert.True(File.Exists(Path.Combine(folder.Path, "mp-servidor-1.0.0.release.json")));
        }

        [Fact]
        public void ToolRefusesBadInputs()
        {
            using var folder = new TempFolder();
            string keyPath = Path.Combine(folder.Path, "chave.key");
            string zip = Path.Combine(folder.Path, "mp-servidor-1.0.0.zip");
            var error = new StringWriter();

            Assert.Equal(2, ReleaseTool.Sign(keyPath, Path.Combine(folder.Path, "servidor.zip"), 3, ReleaseTrust.PublicKey, TextWriter.Null, error));
            Assert.Equal(1, ReleaseTool.Sign(keyPath, zip, 3, ReleaseTrust.PublicKey, TextWriter.Null, error));
            Assert.False(File.Exists(keyPath));

            ReleaseTool.ShowKey(keyPath, TextWriter.Null, TextWriter.Null);
            Assert.Equal(1, ReleaseTool.Sign(keyPath, zip, 3, ReleaseTrust.PublicKey, TextWriter.Null, error));
            File.WriteAllBytes(zip, Array.Empty<byte>());
            Assert.Equal(1, ReleaseTool.Sign(keyPath, zip, 3, ReleaseTrust.PublicKey, TextWriter.Null, error));

            File.WriteAllText(keyPath, "lixo");
            Assert.Equal(1, ReleaseTool.ShowKey(keyPath, TextWriter.Null, error));
            File.WriteAllBytes(zip, new byte[] { 1 });
            Assert.Equal(1, ReleaseTool.Sign(keyPath, zip, 3, ReleaseTrust.PublicKey, TextWriter.Null, error));
        }
    }
}
