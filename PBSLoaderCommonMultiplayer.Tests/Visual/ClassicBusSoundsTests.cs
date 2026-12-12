using System.IO;
using System.Text;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using PBSLoaderCommonMultiplayer.Tests.Content;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Visual
{
    public class ClassicBusSoundsTests
    {
        [Fact]
        public void FindsExternalEngineIdleRevHornDoorAndBrakeSounds()
        {
            using var folder = new TempFolder();
            folder.Write("Bus.ini", Encoding.Latin1.GetBytes("[config]\nbaseDir=Bus\nsounds1=sons.txt\n"));
            folder.Write("Bus/sons.txt", Encoding.Latin1.GetBytes(@"
[sound1]
file=Motor/idle_int.ogg
whenToPlay=internalCam
is_idle=1

[sound2]
file=Motor/idle_ext.ogg
whenToPlay=externalCam
is_idle=1

[sound3]
file=Motor/turbo.ogg
whenToPlay=externalCam
is_idle=0
is_turbo=1

[sound4]
file=Motor/rev_ext.ogg
whenToPlay=externalCam
is_idle=0

[horn]
file=Sons/buzina.ogg

[rightDoor1Open]
file=Sons/porta.wav

[parkingBrakeOn]
file=Sons/freio.ogg
"));
            folder.Write("Bus/Motor/idle_int.ogg", new byte[] { 1 });
            folder.Write("Bus/Motor/idle_ext.ogg", new byte[] { 2 });
            folder.Write("Bus/Motor/turbo.ogg", new byte[] { 3 });
            folder.Write("Bus/Motor/rev_ext.ogg", new byte[] { 4 });
            folder.Write("Bus/Sons/buzina.ogg", new byte[] { 5 });
            folder.Write("Bus/Sons/porta.wav", new byte[] { 6 });
            folder.Write("Bus/Sons/freio.ogg", new byte[] { 7 });

            BusSoundFiles? found = ClassicBusSounds.FindLocal(folder.Path, "Bus.ini");
            Assert.NotNull(found);
            Assert.EndsWith("idle_ext.ogg", found!.EngineIdle);
            Assert.EndsWith("rev_ext.ogg", found.EngineRev);
            Assert.EndsWith("buzina.ogg", found.Horn);
            Assert.EndsWith("porta.wav", found.Door);
            Assert.EndsWith("freio.ogg", found.Brake);
        }

        [Fact]
        public void HandlesMissingOrUnsafeSoundFilesGracefully()
        {
            using var folder = new TempFolder();
            Assert.Null(ClassicBusSounds.FindLocal(null, "Bus.ini"));
            Assert.Null(ClassicBusSounds.FindLocal(folder.Path, "../escape.ini"));
            Assert.Null(ClassicBusSounds.FindLocal(folder.Path, "NaoExiste.ini"));

            folder.Write("SemSom.ini", Encoding.Latin1.GetBytes("[config]\nbaseDir=SemSom\nsounds1=sons.txt\n"));
            folder.Write("SemSom/sons.txt", Encoding.Latin1.GetBytes("[horn]\nfile=../../fora.ogg\n"));
            Assert.Null(ClassicBusSounds.FindLocal(folder.Path, "SemSom.ini"));
        }
    }
}
