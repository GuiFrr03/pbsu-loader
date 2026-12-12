using System.Collections.Generic;
using System.Text;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Visual
{
    public sealed class ClassicBusPartsTests
    {
        [Theory]
        [InlineData("_transparent__windows_wet_ ")]
        [InlineData("_transparent_ _wet_window_ _windows_wetorclear1_")]
        [InlineData("_transparent_ _wet_window_ _windows_wetorclear2_")]
        [InlineData("_t1_windows_wet__passenger_windows_front_off_")]
        [InlineData("_rdoor_1x1__windows_wet_transparent_")]
        [InlineData("_ztwn_glass")]
        [InlineData("_ztwc2_parabrisa")]
        public void RainOverlaysAreHidden(string partName)
        {
            Assert.True(ClassicBusParts.IsRainOverlay(partName));
            Assert.True(ClassicBusParts.ShouldHideOnPuppet(partName));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("_glass001__transparent_")]
        [InlineData("_skin001_.001_ref001_")]
        [InlineData("_btwipers1_off_ _btwipers2_off_")]
        [InlineData("_btwipers1_on_ _btwipers2_on_")]
        [InlineData("_multiplex_mwiper1_")]
        [InlineData("_multiplex_mwiper2_")]
        [InlineData("Main_Vidros")]
        public void DryGlassAndDashboardButtonsStayVisible(string? partName)
        {
            Assert.False(ClassicBusParts.IsRainOverlay(partName));
            Assert.False(ClassicBusParts.ShouldHideOnPuppet(partName));
        }

        [Fact]
        public void ZeroIndexedWipersKeepRestFrameAndHideMotionFrames()
        {
            string[] busscar =
            {
                "_wipers1_00_",
                "_wipers2_00_.001",
                "_wipers2_01_.001",
                "_wipers2_25_.001",
                "_wipers2_46_.001",
                "_btwipers1_off_ _btwipers2_off_",
            };
            Dictionary<int, int> rest = ClassicBusParts.WiperRestFrames(busscar);
            Assert.Equal(0, rest[1]);
            Assert.Equal(0, rest[2]);
            Assert.False(ClassicBusParts.ShouldHideOnPuppet("_wipers1_00_", rest));
            Assert.False(ClassicBusParts.ShouldHideOnPuppet("_wipers2_00_.001", rest));
            Assert.True(ClassicBusParts.ShouldHideOnPuppet("_wipers2_01_.001", rest));
            Assert.True(ClassicBusParts.ShouldHideOnPuppet("_wipers2_25_.001", rest));
            Assert.True(ClassicBusParts.ShouldHideOnPuppet("_wipers2_46_.001", rest));
            Assert.False(ClassicBusParts.ShouldHideOnPuppet("_btwipers1_off_ _btwipers2_off_", rest));
        }

        [Fact]
        public void OneIndexedAndDotIndexedAndSingleWipersKeepTheirLowestFrame()
        {
            // Mod numerado a partir de 01 (ex.: GUI Millennium IV)
            string[] oneBased = { "_wipers1_01_.001", "_wipers2_01_.001", "_wipers2_02_.001", "_wipers2_47_.001" };
            Dictionary<int, int> restOne = ClassicBusParts.WiperRestFrames(oneBased);
            Assert.False(ClassicBusParts.ShouldHideOnPuppet("_wipers1_01_.001", restOne));
            Assert.False(ClassicBusParts.ShouldHideOnPuppet("_wipers2_01_.001", restOne));
            Assert.True(ClassicBusParts.ShouldHideOnPuppet("_wipers2_02_.001", restOne));
            Assert.True(ClassicBusParts.ShouldHideOnPuppet("_wipers2_47_.001", restOne));

            // Mod com ponto antes do quadro (ex.: MR3D Move BH)
            string[] dotBased = { "_wipers1_.00", "_wipers2_.000", "_wipers2_.001", "_wipers2_.039" };
            Dictionary<int, int> restDot = ClassicBusParts.WiperRestFrames(dotBased);
            Assert.False(ClassicBusParts.ShouldHideOnPuppet("_wipers1_.00", restDot));
            Assert.False(ClassicBusParts.ShouldHideOnPuppet("_wipers2_.000", restDot));
            Assert.True(ClassicBusParts.ShouldHideOnPuppet("_wipers2_.001", restDot));
            Assert.True(ClassicBusParts.ShouldHideOnPuppet("_wipers2_.039", restDot));

            // Mod com dois objetos no quadro de repouso (ex.: TM Torino 1999)
            string[] multiRest = { "_wipers2_00_.000", "_wipers2_00_.003", "_wipers2_01_.000" };
            Dictionary<int, int> restMulti = ClassicBusParts.WiperRestFrames(multiRest);
            Assert.False(ClassicBusParts.ShouldHideOnPuppet("_wipers2_00_.000", restMulti));
            Assert.False(ClassicBusParts.ShouldHideOnPuppet("_wipers2_00_.003", restMulti));
            Assert.True(ClassicBusParts.ShouldHideOnPuppet("_wipers2_01_.000", restMulti));

            // Mod com palheta única em índice maior (ex.: PHX Torino Express)
            Dictionary<int, int> restSingle = ClassicBusParts.WiperRestFrames(new[] { "_wipers1_04_.008" });
            Assert.False(ClassicBusParts.ShouldHideOnPuppet("_wipers1_04_.008", restSingle));

            // AWIP clássico
            Dictionary<int, int> restAwip = ClassicBusParts.WiperRestFrames(new[] { "_awip_00", "_awip_05", "_awip2_00", "_awip2_03" });
            Assert.False(ClassicBusParts.ShouldHideOnPuppet("_awip_00", restAwip));
            Assert.True(ClassicBusParts.ShouldHideOnPuppet("_awip_05", restAwip));
            Assert.False(ClassicBusParts.ShouldHideOnPuppet("_awip2_00", restAwip));
            Assert.True(ClassicBusParts.ShouldHideOnPuppet("_awip2_03", restAwip));
        }

        [Theory]
        [InlineData("_skin001_.001_ref001_", "skin001")]
        [InlineData("RetEsq_ref001_skin001_", "skin001")]
        [InlineData("_t1_skin002_", "skin002")]
        [InlineData("_key_stage1_skin010_.001", "skin010")]
        [InlineData("Placa_SKIN004_.002", "skin004")]
        [InlineData("carroceria", null)]
        [InlineData("_skin000_", null)]
        [InlineData("_skin011_", null)]
        [InlineData("_skin0012_", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        public void SkinSlotIsExtractedAndNormalized(string? partName, string? expected) =>
            Assert.Equal(expected, ClassicBusParts.SkinSlotOf(partName));

        [Fact]
        public void ParseSkinDefinitionAcceptsValidSlotsAndRejectsTraversal()
        {
            string txt = "[skin]\nskin001=1553 Vb Transportes.png\nskin002=Placa.png\nskin003=\nskin004=../segredo.png\nskin005=C:\\windows\\x.png\n";
            Dictionary<string, string> slots = ClassicBusParts.ParseSkinDefinition(txt);
            Assert.Equal(2, slots.Count);
            Assert.Equal("1553 Vb Transportes.png", slots["skin001"]);
            Assert.Equal("Placa.png", slots["skin002"]);
        }

        [Fact]
        public void DecodeTextHandlesBothUtf8AndLatin1()
        {
            byte[] utf8 = Encoding.UTF8.GetBytes("[skin]\nskin001=Metrópole Paulista.png\n");
            byte[] latin1 = Encoding.Latin1.GetBytes("[skin]\nskin001=Metrópole Paulista.png\n");
            Assert.Contains("Metrópole Paulista.png", ClassicBusParts.DecodeText(utf8));
            Assert.Contains("Metrópole Paulista.png", ClassicBusParts.DecodeText(latin1));
        }

        [Theory]
        [InlineData("_articulation1_ref007_", 0, 1, false)]
        [InlineData("_articulation1_middle_ref007_", 0, 1, true)]
        [InlineData("_articulation1_ middle_.001", 0, 1, true)]
        [InlineData("sanfona-sanfona-ext-2-Sanfona_articulation2_nolight_", 1, 2, false)]
        [InlineData("_articulation2_middle_", 1, 2, true)]
        public void ArticulationPartsAreDetected(string partName, int front, int rear, bool isMiddle)
        {
            ArticulationPart? parsed = ClassicBusParts.ArticulationOf(partName);
            Assert.Equal(new ArticulationPart(front, rear, isMiddle), parsed);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("Gelenk_Piso")]
        [InlineData("_skin001_")]
        public void RegularPartsAreNotArticulation(string? partName) =>
            Assert.Null(ClassicBusParts.ArticulationOf(partName));

        [Fact]
        public void ComputeArticulationWeightsBlendsAlongZAndCentersMiddle()
        {
            float[] identity = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
            float[] positions =
            {
                0f, 0f, -6f, // borda traseira (seção 1)
                0f, 1f, -5f, // meio
                0f, 2f, -4f, // borda dianteira (seção 0)
            };

            (float FrontWeight, float RearWeight)[] bellows = ClassicBusParts.ComputeArticulationWeights(positions, identity, isMiddle: false);
            Assert.Equal((0f, 1f), bellows[0]);
            Assert.Equal((0.5f, 0.5f), bellows[1]);
            Assert.Equal((1f, 0f), bellows[2]);

            (float FrontWeight, float RearWeight)[] middle = ClassicBusParts.ComputeArticulationWeights(positions, identity, isMiddle: true);
            Assert.All(middle, w => Assert.Equal((0.5f, 0.5f), w));

            // Malha achatada (span ~ 0) também divide 50/50 sem NaN.
            float[] flat = { 0f, 0f, -5f, 1f, 0f, -5f };
            Assert.All(ClassicBusParts.ComputeArticulationWeights(flat, identity, isMiddle: false), w => Assert.Equal((0.5f, 0.5f), w));
            Assert.Empty(ClassicBusParts.ComputeArticulationWeights(System.Array.Empty<float>(), identity, isMiddle: false));
        }
    }
}
