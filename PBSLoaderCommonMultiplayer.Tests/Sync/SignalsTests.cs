using System.Numerics;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Sync
{
    public class VehicleSignalsTests
    {
        static GameSignals Quiet() => new(HeadlightMode.Off, BlinkerMode.None, false, false, false, 0, false, false, false, false, false,
            new bool[0], 0, 0f);

        [Fact]
        public void QuietBusHasNoLightsNorExtras()
        {
            LocalVehicleState state = VehicleSignals.Compose(Quiet(), new[] { new SectionPose(Vector3.Zero, Quaternion.Identity, Vector3.Zero) });
            Assert.Equal(LightFlags.None, state.Lights);
            Assert.Equal(VehicleExtras.None, state.Extras);
            Assert.Equal(0, state.DoorsOpenMask);
            Assert.Single(state.Sections);
        }

        [Fact]
        public void HeadlightsAndInteriorLightsMapToTheirMarks()
        {
            Assert.Equal(LightFlags.ExternalLights | LightFlags.LowBeam, VehicleSignals.Lights(Quiet() with { Headlights = HeadlightMode.Low }));
            Assert.Equal(LightFlags.ExternalLights | LightFlags.LowBeam | LightFlags.HighBeam,
                VehicleSignals.Lights(Quiet() with { Headlights = HeadlightMode.High }));
            Assert.Equal(LightFlags.Light1 | LightFlags.Light3, VehicleSignals.Lights(Quiet() with { InteriorLights = 0b101 }));
            Assert.Equal(LightFlags.None, VehicleSignals.Lights(Quiet() with { InteriorLights = 0b1000 }));
            Assert.Equal(LightFlags.Brake | LightFlags.Brake2 | LightFlags.Reverse | LightFlags.StopRequest | LightFlags.Electric,
                VehicleSignals.Lights(Quiet() with { Brake = true, Reverse = true, StopRequest = true, Electric = true }));
        }

        [Theory]
        [InlineData(BlinkerMode.Left, true, LightFlags.LeftBlinker)]
        [InlineData(BlinkerMode.Right, true, LightFlags.RightBlinker)]
        [InlineData(BlinkerMode.Hazard, true, LightFlags.LeftBlinker | LightFlags.RightBlinker)]
        [InlineData(BlinkerMode.Hazard, false, LightFlags.None)]
        [InlineData(BlinkerMode.None, true, LightFlags.None)]
        public void BlinkersFollowTheBlinkPhase(BlinkerMode blinker, bool lit, LightFlags expected) =>
            Assert.Equal(expected, VehicleSignals.Lights(Quiet() with { Blinker = blinker, BlinkLit = lit }));

        [Fact]
        public void DoorsExtrasPassengersAndSteering()
        {
            GameSignals signals = Quiet() with
            {
                DoorsOpen = new[] { true, false, true, false, false, false, false, false, true },
                ParkingBrake = true,
                Wipers = true,
                EngineOn = true,
                Horn = true,
                Passengers = 300,
                Steering = -0.5f,
            };
            LocalVehicleState state = VehicleSignals.Compose(signals, new SectionPose[0]);
            Assert.Equal(0b101, state.DoorsOpenMask);
            Assert.Equal(VehicleExtras.ParkingBrake | VehicleExtras.Wipers | VehicleExtras.EngineOn | VehicleExtras.Horn, state.Extras);
            Assert.Equal(255, state.Passengers);
            Assert.Equal(-64, state.Steering);
            Assert.Equal(0, VehicleSignals.Compose(signals with { Passengers = -3 }, new SectionPose[0]).Passengers);
        }

        [Theory]
        [InlineData(2f, 127)]
        [InlineData(-2f, -127)]
        [InlineData(float.NaN, 0)]
        [InlineData(float.PositiveInfinity, 0)]
        public void SteeringIsClampedAndFinite(float steering, int expected) => Assert.Equal(expected, VehicleSignals.SteeringByte(steering));
    }
}
