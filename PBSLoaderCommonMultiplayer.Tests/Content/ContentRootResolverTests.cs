using System;
using System.IO;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using Xunit;
using static PBSLoaderCommonMultiplayer.Tests.Content.ContentData;

namespace PBSLoaderCommonMultiplayer.Tests.Content
{
    public class ContentRootResolverTests
    {
        const string Game = @"C:\Users\jogador\Downloads\ProtonBus307-Windows-64-2023-06-22\PBSU V307";

        [Theory]
        [InlineData(null, @"C:\PBSMP")]
        [InlineData("", @"C:\PBSMP")]
        [InlineData("  ", @"C:\PBSMP")]
        [InlineData("d", @"D:\PBSMP")]
        [InlineData("D:", @"D:\PBSMP")]
        [InlineData(@"D:\", @"D:\PBSMP")]
        [InlineData("D:/", @"D:\PBSMP")]
        [InlineData(@"""E:""", @"E:\PBSMP")]
        [InlineData(@"D:\Jogos", @"D:\Jogos\PBSMP")]
        [InlineData(@"D:\Jogos\", @"D:\Jogos\PBSMP")]
        [InlineData(@"D:\Jogos\pbsmp", @"D:\Jogos\pbsmp")]
        public void PreferredRootIsAlwaysAPbsmpFolder(string? configured, string expected)
        {
            Assert.Equal(expected, ContentRootResolver.Preferred(configured, Game));
        }

        [Theory]
        [InlineData("jogos")]
        [InlineData(@"D:jogos")]
        [InlineData(@"..\PBSMP")]
        public void RelativeFoldersAreNotAccepted(string configured)
        {
            Assert.Null(ContentRootResolver.Preferred(configured, Game));
        }

        [Fact]
        public void TheGameInstallFolderNoLongerAddsToThePath()
        {
            Assert.Equal(ContentRootResolver.Preferred("", @"C:\curto"), ContentRootResolver.Preferred("", Game));
        }

        [Fact]
        public void AUsableFolderIsChosen()
        {
            ContentRootChoice choice = ContentRootResolver.Choose("D:", Game, @"C:\reserva", _ => true);

            Assert.Equal(new ContentRootChoice(@"D:\PBSMP", false, null), choice);
        }

        [Fact]
        public void AFolderThatCannotBeWrittenFallsBackWithTheReason()
        {
            ContentRootChoice choice = ContentRootResolver.Choose("D:", Game, @"C:\reserva", _ => false);

            Assert.Equal(@"C:\reserva", choice.Root);
            Assert.True(choice.IsFallback);
            Assert.Contains(@"D:\PBSMP", choice.Problem);
        }

        [Fact]
        public void ARelativeFolderFallsBackWithoutTouchingTheDisk()
        {
            bool probed = false;

            ContentRootChoice choice = ContentRootResolver.Choose("jogos", Game, @"C:\reserva", _ => probed = true);

            Assert.True(choice.IsFallback);
            Assert.False(probed);
            Assert.Contains("jogos", choice.Problem);
        }

        [Fact]
        public void CanUseCreatesTheFolderAndLeavesNoProbeBehind()
        {
            using var temp = new TempFolder();
            string root = Path.Combine(temp.Path, "PBSMP");

            Assert.True(ContentRootResolver.CanUse(root));
            Assert.True(Directory.Exists(root));
            Assert.Empty(Directory.GetFileSystemEntries(root));
        }

        [Fact]
        public void CanUseRefusesAPathThatIsAFile()
        {
            using var temp = new TempFolder();
            string file = Path.Combine(temp.Path, "PBSMP");
            File.WriteAllText(file, "x");

            Assert.False(ContentRootResolver.CanUse(file));
        }

        [Fact]
        public void CanUseRefusesAJunction()
        {
            using var temp = new TempFolder();
            using var outside = new TempFolder();
            string link = Path.Combine(temp.Path, "PBSMP");
            if (!TryCreateJunction(link, outside.Path)) return;

            Assert.False(ContentRootResolver.CanUse(link));
        }

        [Fact]
        public void AJunctionedLegacyFolderIsNotDeleted()
        {
            using var temp = new TempFolder();
            using var outside = new TempFolder();
            string legacy = Path.Combine(temp.Path, "conteudo");
            if (!TryCreateJunction(legacy, outside.Path)) return;

            Assert.False(ContentRootResolver.ShouldDeleteLegacy(legacy, new ContentRootChoice(Path.Combine(temp.Path, "PBSMP"), false, null)));
        }

        [Fact]
        public void TheLegacyFolderIsDeletedOnlyWhenAnotherRootIsInUse()
        {
            using var temp = new TempFolder();
            string legacy = Path.Combine(temp.Path, "UserData", "conteudo");
            Directory.CreateDirectory(legacy);
            string chosen = Path.Combine(temp.Path, "PBSMP");

            Assert.True(ContentRootResolver.ShouldDeleteLegacy(legacy, new ContentRootChoice(chosen, false, null)));
            Assert.False(ContentRootResolver.ShouldDeleteLegacy(legacy, new ContentRootChoice(legacy, true, "sem permissão")));
            Assert.False(ContentRootResolver.ShouldDeleteLegacy(legacy, new ContentRootChoice(legacy + Path.DirectorySeparatorChar, false, null)));
            Assert.False(ContentRootResolver.ShouldDeleteLegacy(legacy, new ContentRootChoice(Path.Combine(legacy, "PBSMP"), false, null)));
            Assert.False(ContentRootResolver.ShouldDeleteLegacy(legacy, new ContentRootChoice(Path.Combine(temp.Path, "UserData"), false, null)));
        }

        [Fact]
        public void AMissingLegacyFolderIsLeftAlone()
        {
            using var temp = new TempFolder();

            Assert.False(ContentRootResolver.ShouldDeleteLegacy(Path.Combine(temp.Path, "nada"), new ContentRootChoice(@"C:\PBSMP", false, null)));
        }
    }
}
