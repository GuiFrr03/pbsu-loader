using System.Numerics;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Security;
using PBSLoaderCommonMultiplayer.Protocol.Validation;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Protocol
{
    public class RulesTests
    {
        [Theory]
        [InlineData("  Motorista  ", "Motorista")]
        [InlineData("José da Silva", "José da Silva")]
        public void ValidNamesAreTrimmed(string input, string expected)
        {
            Assert.Equal(expected, TextRules.NormalizePlayerName(input));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("   ")]
        [InlineData("1234567890123456789012345")]
        [InlineData("tab\there")]
        [InlineData("zero\u200bwidth")]
        [InlineData("\u3164")]
        [InlineData("a\u3164b")]
        [InlineData("linha\u2028nova")]
        [InlineData("---")]
        [InlineData("\ue000")]
        public void InvalidNamesAreRefused(string? input)
        {
            Assert.Null(TextRules.NormalizePlayerName(input));
        }

        [Theory]
        [InlineData("[PHX] Marcopolo Torino Express BT6.ini", true)]
        [InlineData("24417.txt", true)]
        [InlineData("", false)]
        [InlineData(" ", false)]
        [InlineData(null, false)]
        [InlineData("..\\..\\x.dll", false)]
        [InlineData("a/b.ini", false)]
        [InlineData("a\\b.ini", false)]
        [InlineData("C:x.ini", false)]
        [InlineData("x\u0001.ini", false)]
        [InlineData("a<b.ini", false)]
        [InlineData("a|b.ini", false)]
        [InlineData("a?.ini", false)]
        [InlineData("a*.ini", false)]
        [InlineData("a\".ini", false)]
        [InlineData("CON", false)]
        [InlineData("nul.ini", false)]
        [InlineData("COM1.txt", false)]
        [InlineData("lpt9 .ini", false)]
        [InlineData("CONSOLE.ini", true)]
        [InlineData("COM10.ini", true)]
        [InlineData(".", false)]
        [InlineData("bus.", false)]
        [InlineData(" bus.ini", false)]
        [InlineData("bus.ini ", false)]
        [InlineData("bus\u200b.ini", false)]
        public void IdentifiersCannotLeaveAFolder(string? value, bool valid)
        {
            Assert.Equal(valid, TextRules.IsValidIdentifier(value));
        }

        [Fact]
        public void SignRefusesHiddenCharactersButAcceptsEmpty()
        {
            Assert.True(TextRules.IsValidSign(""));
            Assert.True(TextRules.IsValidSign("1012-10 Centro"));
            Assert.False(TextRules.IsValidSign("Centro\u202e"));
            Assert.False(TextRules.IsValidSign(null));
        }

        [Fact]
        public void IdentifierOverTheByteLimitIsRefused()
        {
            Assert.False(TextRules.IsValidIdentifier(new string('é', 49)));
        }

        [Theory]
        [InlineData("", true)]
        [InlineData("800 Centro", true)]
        [InlineData(null, false)]
        [InlineData("a\nb", false)]
        public void SignRules(string? value, bool valid)
        {
            Assert.Equal(valid, TextRules.IsValidSign(value));
            Assert.False(TextRules.IsValidSign(new string('x', 65)));
        }

        [Fact]
        public void SanitizeNormalizesRotation()
        {
            VehicleSnapshot snapshot = MessageTests.Snapshot(1, Vector3.Zero) with
            {
                Sections = new[] { new SectionPose(Vector3.Zero, new Quaternion(0, 0, 0, 1.2f), Vector3.Zero), new SectionPose(Vector3.One, Quaternion.Identity, Vector3.Zero) },
            };
            VehicleSnapshot? clean = SnapshotRules.Sanitize(snapshot, 2);
            Assert.NotNull(clean);
            Assert.Equal(1f, clean!.Sections[0].Rotation.Length(), 4);
        }

        [Fact]
        public void SanitizeRefusesImplausibleStates()
        {
            Assert.Null(SnapshotRules.Sanitize(MessageTests.Snapshot(1, Vector3.Zero, 1), 2));
            Assert.Null(SnapshotRules.Sanitize(MessageTests.Snapshot(1, new Vector3(0, 0, 200_000)), 2));
            Assert.Null(SnapshotRules.Sanitize(MessageTests.Snapshot(1, new Vector3(200_000, 0, 0)), 2));
            Assert.Null(SnapshotRules.Sanitize(MessageTests.Snapshot(1, new Vector3(0, -200_000, 0)), 2));
            Assert.Null(SnapshotRules.Sanitize(WithPose(new SectionPose(Vector3.Zero, Quaternion.Identity, new Vector3(150, 0, 0))), 1));
            Assert.Null(SnapshotRules.Sanitize(WithPose(new SectionPose(Vector3.Zero, new Quaternion(0, 0, 0, 0.1f), Vector3.Zero)), 1));
            Assert.Null(SnapshotRules.Sanitize(WithPose(new SectionPose(Vector3.Zero, new Quaternion(0, 0, 0, 3f), Vector3.Zero)), 1));
        }

        static VehicleSnapshot WithPose(SectionPose pose) => MessageTests.Snapshot(1, Vector3.Zero, 1) with { Sections = new[] { pose } };

        [Fact]
        public void SequenceComparisonWrapsAround()
        {
            Assert.True(SnapshotRules.IsNewer(2, 1));
            Assert.False(SnapshotRules.IsNewer(1, 1));
            Assert.False(SnapshotRules.IsNewer(1, 2));
            Assert.True(SnapshotRules.IsNewer(3, uint.MaxValue - 2));
        }

        [Fact]
        public void PasswordProofMatchesOnlyTheRightPassword()
        {
            byte[] nonce = PasswordProof.CreateNonce();
            byte[] key = PasswordProof.DeriveKey("segredo");
            byte[] proof = PasswordProof.Compute(key, nonce);
            Assert.True(PasswordProof.Verify(key, nonce, proof));
            Assert.False(PasswordProof.Verify(PasswordProof.DeriveKey("outra"), nonce, proof));
            Assert.False(PasswordProof.Verify(key, PasswordProof.CreateNonce(), proof));
            Assert.False(PasswordProof.Verify(key, nonce, new byte[3]));
        }
    }
}
