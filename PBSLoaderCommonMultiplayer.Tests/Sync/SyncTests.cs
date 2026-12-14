using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using PBSLoaderCommonMultiplayer.Protocol;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Sync
{
    internal static class Snap
    {
        public static VehicleSnapshot At(uint sequence, uint clientTimeMs, Vector3 position, Vector3? velocity = null, int sections = 1,
            LightFlags lights = LightFlags.None, Quaternion? rotation = null) =>
            new(sequence, clientTimeMs, lights, 0, VehicleExtras.None, 0, 0,
                Enumerable.Range(0, sections).Select(i => new SectionPose(position - new Vector3(0, 0, 12 * i), rotation ?? Quaternion.Identity,
                    velocity ?? Vector3.Zero)).ToArray());
    }

    public class SnapshotInterpolatorTests
    {
        [Fact]
        public void NothingToShowBeforeTheFirstSnapshot() => Assert.Null(new SnapshotInterpolator(1).Sample(0));

        [Theory]
        [InlineData(0)]
        [InlineData(ProtocolLimits.MaxSections + 1)]
        public void SectionCountMustBeValid(int sections) =>
            Assert.Throws<ArgumentOutOfRangeException>(() => new SnapshotInterpolator(sections));

        [Fact]
        public void SteadyStreamIsDrawnBetweenTwoSnapshotsWithTheRenderDelay()
        {
            var motion = new SnapshotInterpolator(1);
            var velocity = new Vector3(10, 0, 0);
            for (uint i = 0; i <= 10; i++) Assert.True(motion.Add(Snap.At(i + 1, 5000 + i * 50, new Vector3(i * 0.5f, 0, 0), velocity), 1000 + i * 50));

            Assert.Equal(125, motion.DelayMs);
            InterpolatedState state = motion.Sample(1500)!;
            Assert.False(state.Extrapolated);
            // 1500 ms local = 5500 ms do remetente; menos 125 ms de atraso, 5375 ms = 3,75 m em linha reta a 10 m/s.
            Assert.Equal(3.75f, state.Sections[0].Position.X, 3);
            Assert.Equal(10f, state.Sections[0].Velocity.X, 3);
        }

        [Fact]
        public void JitterDoesNotMoveTheClockForward()
        {
            var motion = new SnapshotInterpolator(1);
            motion.Add(Snap.At(1, 0, Vector3.Zero), 100);
            motion.Add(Snap.At(2, 50, Vector3.UnitX), 250);
            motion.Add(Snap.At(3, 100, new Vector3(2, 0, 0)), 200);
            // O menor atraso (100 ms) vale; o pacote atrasado do meio só sobe o relógio 1% da diferença.
            Assert.Equal(2f, motion.Sample(200 + 100 + 1000)!.Sections[0].Position.X, 3);
        }

        [Fact]
        public void BeforeTheBufferStartsTheFirstPoseIsHeld()
        {
            var motion = new SnapshotInterpolator(1);
            motion.Add(Snap.At(1, 1000, new Vector3(5, 0, 0)), 0);
            motion.Add(Snap.At(2, 1050, new Vector3(6, 0, 0)), 50);
            InterpolatedState state = motion.Sample(0)!;
            Assert.Equal(5f, state.Sections[0].Position.X);
            Assert.False(state.Extrapolated);
        }

        [Fact]
        public void ASingleSnapshotIsHeldUntilTheDelayPassesThenExtrapolatedAndFrozen()
        {
            var motion = new SnapshotInterpolator(1);
            motion.Add(Snap.At(1, 0, Vector3.Zero, new Vector3(4, 0, 0)), 0);
            Assert.Equal(0f, motion.Sample(50)!.Sections[0].Position.X);

            InterpolatedState ahead = motion.Sample(200)!;
            Assert.True(ahead.Extrapolated);
            Assert.Equal(0.4f, ahead.Sections[0].Position.X, 3);
            Assert.Equal(1f, motion.Sample(10_000)!.Sections[0].Position.X, 3);
        }

        [Fact]
        public void AfterTheLastSnapshotItExtrapolatesFromTheNewest()
        {
            var motion = new SnapshotInterpolator(1);
            motion.Add(Snap.At(1, 0, Vector3.Zero, new Vector3(10, 0, 0)), 0);
            motion.Add(Snap.At(2, 50, new Vector3(0.5f, 0, 0), new Vector3(10, 0, 0)), 50);
            InterpolatedState state = motion.Sample(50 + 125 + 100)!;
            Assert.True(state.Extrapolated);
            Assert.Equal(1.5f, state.Sections[0].Position.X, 3);
        }

        [Fact]
        public void RepeatedOldOrImplausibleSnapshotsAreRefused()
        {
            var motion = new SnapshotInterpolator(2);
            Assert.True(motion.Add(Snap.At(5, 100, Vector3.Zero, sections: 2), 0));
            Assert.False(motion.Add(Snap.At(5, 150, Vector3.Zero, sections: 2), 0));
            Assert.False(motion.Add(Snap.At(4, 150, Vector3.Zero, sections: 2), 0));
            Assert.False(motion.Add(Snap.At(6, 100, Vector3.Zero, sections: 2), 0));
            Assert.False(motion.Add(Snap.At(7, 200, Vector3.Zero, sections: 1), 0));
            Assert.False(motion.Add(Snap.At(8, 200, new Vector3(ProtocolLimits.MaxCoordinate * 2, 0, 0), sections: 2), 0));
            Assert.True(motion.Add(Snap.At(9, 200, Vector3.Zero, sections: 2), 0));
            Assert.Equal(2, motion.Count);
        }

        [Fact]
        public void SequenceAndClockWrapAround()
        {
            var motion = new SnapshotInterpolator(1);
            Assert.True(motion.Add(Snap.At(uint.MaxValue, uint.MaxValue - 25, Vector3.Zero, new Vector3(1, 0, 0)), 0));
            Assert.True(motion.Add(Snap.At(0, 24, new Vector3(0.05f, 0, 0), new Vector3(1, 0, 0)), 50));
            Assert.Equal(0.025f, motion.Sample(50 + 125 - 25)!.Sections[0].Position.X, 3);
        }

        [Fact]
        public void SlowSendersGetALongerDelayUpToTheLimit()
        {
            var motion = new SnapshotInterpolator(1);
            for (uint i = 0; i < 30; i++) motion.Add(Snap.At(i + 1, i * 1000, Vector3.Zero), i * 1000);
            Assert.Equal(SnapshotInterpolator.MaxDelayMs, motion.DelayMs);
            for (uint i = 0; i < SnapshotInterpolator.Capacity + 5; i++) motion.Add(Snap.At(100 + i, 40_000 + i * 50, Vector3.Zero), 40_000 + i * 50);
            Assert.Equal(SnapshotInterpolator.Capacity, motion.Count);
        }

        [Fact]
        public void ASlowerTierRaisesTheDelayAtOnceButMovesTheRenderGradually()
        {
            var motion = new SnapshotInterpolator(1);
            var velocity = new Vector3(10, 0, 0);
            for (uint i = 0; i < 10; i++) motion.Add(Snap.At(i + 1, i * 50, new Vector3(i * 0.5f, 0, 0), velocity), i * 50);
            float before = motion.Sample(450)!.Sections[0].Position.X;
            motion.Add(Snap.At(11, 1450, new Vector3(14.5f, 0, 0), velocity), 1450);
            Assert.Equal(SnapshotInterpolator.MaxDelayMs, motion.DelayMs);

            // 1000 ms depois, o atraso só pôde crescer 200 ms: o desenho andou 800 ms, sem voltar.
            float after = motion.Sample(1450)!.Sections[0].Position.X;
            Assert.Equal(before + 8f, after, 2);
            Assert.True(motion.Sample(1451)!.Sections[0].Position.X >= after);
        }

        [Fact]
        public void RenderTimeNeverGoesBackward()
        {
            var motion = new SnapshotInterpolator(1);
            motion.Add(Snap.At(1, 0, Vector3.Zero, new Vector3(10, 0, 0)), 0);
            motion.Add(Snap.At(2, 50, new Vector3(0.5f, 0, 0), new Vector3(10, 0, 0)), 50);
            float first = motion.Sample(200)!.Sections[0].Position.X;
            Assert.Equal(first, motion.Sample(150)!.Sections[0].Position.X);
        }

        [Fact]
        public void DiscreteStateComesFromTheSnapshotAlreadyReached()
        {
            var motion = new SnapshotInterpolator(1);
            motion.Add(Snap.At(1, 0, Vector3.Zero, lights: LightFlags.LowBeam), 0);
            motion.Add(Snap.At(2, 100, Vector3.Zero, lights: LightFlags.Brake), 100);
            motion.Add(Snap.At(3, 200, Vector3.Zero, lights: LightFlags.Reverse), 200);
            Assert.Equal(LightFlags.Brake, motion.Sample(200 + 100)!.Lights);
        }

        [Fact]
        public void BlendFollowsTheTangentsAndSlerpsTheRotation()
        {
            var a = new SectionPose(Vector3.Zero, Quaternion.Identity, new Vector3(10, 0, 0));
            var b = new SectionPose(new Vector3(1, 0, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2), new Vector3(10, 0, 0));
            SectionPose middle = SnapshotInterpolator.Blend(a, b, 0.5f, 0.1f);
            Assert.Equal(0.5f, middle.Position.X, 4);
            Assert.Equal(MathF.Cos(MathF.PI / 8), middle.Rotation.W, 4);
        }

        [Fact]
        public void ImpossibleJumpsAreTeleportsWithoutBlending()
        {
            var a = new SectionPose(Vector3.Zero, Quaternion.Identity, Vector3.Zero);
            var b = new SectionPose(new Vector3(500, 0, 0), Quaternion.Identity, Vector3.Zero);
            Assert.Equal(Vector3.Zero, SnapshotInterpolator.Blend(a, b, 0.9f, 0.05f).Position);
            Assert.Equal(b.Position, SnapshotInterpolator.Blend(a, b, 1f, 0.05f).Position);
            Assert.Equal(Vector3.Zero, SnapshotInterpolator.Blend(a, b, 0.5f, 0f).Position);
        }
    }

    public class SnapshotPacerTests
    {
        static readonly LocalVehicleState State = new(new[] { new SectionPose(Vector3.One, Quaternion.Identity, Vector3.Zero) },
            LightFlags.Brake, 3, VehicleExtras.EngineOn, 12, -5);

        [Fact]
        public void RateMustBePositive() => Assert.Throws<ArgumentOutOfRangeException>(() => new SnapshotPacer(0));

        [Fact]
        public void KeepsTheCadenceAndNumbersEachSnapshot()
        {
            var pacer = new SnapshotPacer(20);
            Assert.True(pacer.IsDue(0));
            VehicleSnapshot first = pacer.Build(State, 0);
            Assert.Equal(1u, first.Sequence);
            Assert.Equal(LightFlags.Brake, first.Lights);
            Assert.Equal((byte)12, first.Passengers);
            Assert.Equal((sbyte)-5, first.Steering);
            Assert.False(pacer.IsDue(49));
            Assert.True(pacer.IsDue(50));
            VehicleSnapshot second = pacer.Build(State, 66);
            Assert.Equal(2u, second.Sequence);
            Assert.Equal(66u, second.ClientTimeMs);
            Assert.True(pacer.IsDue(100));
        }

        [Fact]
        public void AnEarlySendKeepsTheCadence()
        {
            var pacer = new SnapshotPacer(20);
            pacer.Build(State, 0);
            Assert.Equal(2u, pacer.Build(State, 10).Sequence);
            pacer.Build(State, 20);
            Assert.True(pacer.IsDue(50));
        }

        [Fact]
        public void ALongStallDoesNotSendABurst()
        {
            var pacer = new SnapshotPacer(20);
            pacer.Build(State, 0);
            pacer.Build(State, 5000);
            Assert.False(pacer.IsDue(5049));
            Assert.True(pacer.IsDue(5050));
        }
    }

    public class RemoteRosterTests
    {
        static PlayerDescriptor Player(ushort id, byte sections = 1) => new(id, "p" + id, new VehicleChoice("bus.ini", "pintura.txt", sections), "");

        static byte[] Batch(params RelayedSnapshot[] items) => SnapshotBatch.Encode(items);

        static RemoteRoster Started(out List<string> events)
        {
            var roster = new RemoteRoster();
            var log = new List<string>();
            roster.PlayerAdded += p => log.Add("+" + p.Id);
            roster.PlayerRemoved += p => log.Add("-" + p.Id);
            roster.PlayerVehicleChanged += p => log.Add("v" + p.Id);
            roster.PlayerSignChanged += p => log.Add("s" + p.Id + ":" + p.Sign);
            Assert.True(roster.Apply(new Welcome(1, 20, new[] { Player(2), Player(3, 2) }).Encode(), 0));
            events = log;
            return roster;
        }

        [Fact]
        public void WelcomeAddsTheOthers()
        {
            RemoteRoster roster = Started(out List<string> events);
            Assert.Equal((ushort)1, roster.OwnId);
            Assert.Equal((byte)20, roster.SnapshotRateHz);
            Assert.Equal(new[] { "+2", "+3" }, events);
            Assert.True(roster.TryGet(3, out RemotePlayer p3));
            Assert.Equal("p3", p3.Name);
            Assert.Equal(2, p3.Vehicle.SectionCount);
        }

        [Fact]
        public void PacketsBeforeTheWelcomeAreDropped()
        {
            var roster = new RemoteRoster();
            Assert.False(roster.Apply(new PlayerLeft(2).Encode(), 0));
            Assert.False(roster.Apply(Array.Empty<byte>(), 0));
            Assert.Equal(1, roster.Drops[RosterDrop.BeforeWelcome]);
            Assert.Equal(1, roster.Drops[RosterDrop.UnexpectedType]);
        }

        [Fact]
        public void SnapshotsGoToTheRightPlayerAndBadOnesAreCounted()
        {
            RemoteRoster roster = Started(out _);
            byte[] batch = Batch(
                new RelayedSnapshot(2, Snap.At(1, 0, Vector3.Zero)),
                new RelayedSnapshot(3, Snap.At(1, 0, Vector3.Zero)),
                new RelayedSnapshot(1, Snap.At(1, 0, Vector3.Zero)),
                new RelayedSnapshot(9, Snap.At(1, 0, Vector3.Zero)));
            Assert.True(roster.Apply(batch, 10));
            Assert.Equal(1, roster.SnapshotsApplied);
            Assert.True(roster.TryGet(2, out RemotePlayer p2));
            Assert.Equal(1, p2.Motion.Count);
            Assert.Equal(1, roster.Drops[RosterDrop.StaleOrInvalidSnapshot]);
            Assert.Equal(1, roster.Drops[RosterDrop.OwnPlayer]);
            Assert.Equal(1, roster.Drops[RosterDrop.UnknownPlayer]);
            Assert.False(roster.Apply(Batch(new RelayedSnapshot(9, Snap.At(1, 0, Vector3.Zero))), 10));
        }

        [Fact]
        public void JoinLeaveVehicleAndSignUpdateThePlayers()
        {
            RemoteRoster roster = Started(out List<string> events);
            Assert.True(roster.Apply(new PlayerJoined(Player(4)).Encode(), 0));
            Assert.False(roster.Apply(new PlayerJoined(Player(4)).Encode(), 0));
            Assert.False(roster.Apply(new PlayerJoined(Player(1)).Encode(), 0));
            Assert.True(roster.Apply(Batch(new RelayedSnapshot(4, Snap.At(1, 0, Vector3.Zero))), 0));

            Assert.True(roster.Apply(new VehicleChanged(4, new VehicleChoice("outro.ini", "p.txt", 3)).Encode(), 0));
            Assert.True(roster.TryGet(4, out RemotePlayer p4));
            Assert.Equal(3, p4.Vehicle.SectionCount);
            Assert.Equal(0, p4.Motion.Count);

            // Reanúncio idêntico (mesmo ônibus, pintura e seções) não reinicia o interpolador nem dispara PlayerVehicleChanged.
            Assert.True(roster.Apply(Batch(new RelayedSnapshot(4, Snap.At(2, 10, Vector3.Zero, sections: 3))), 10));
            Assert.Equal(1, p4.Motion.Count);
            int beforeEvents = events.Count;
            Assert.True(roster.Apply(new VehicleChanged(4, new VehicleChoice("outro.ini", "p.txt", 3)).Encode(), 10));
            Assert.Equal(1, p4.Motion.Count);
            Assert.Equal(beforeEvents, events.Count);

            Assert.False(roster.Apply(new VehicleChanged(1, new VehicleChoice("o.ini", "p.txt", 1)).Encode(), 0));
            Assert.False(roster.Apply(new VehicleChanged(8, new VehicleChoice("o.ini", "p.txt", 1)).Encode(), 0));
            Assert.False(roster.Apply(new VehicleChanged(4, new VehicleChoice("o.ini", "p.txt", 0)).Encode(), 0));

            Assert.True(roster.Apply(new SignChanged(4, "Centro").Encode(), 0));
            Assert.False(roster.Apply(new SignChanged(1, "x").Encode(), 0));
            Assert.False(roster.Apply(new SignChanged(8, "x").Encode(), 0));

            Assert.True(roster.Apply(new PlayerLeft(4).Encode(), 0));
            Assert.False(roster.Apply(new PlayerLeft(4).Encode(), 0));
            Assert.Equal(new[] { "+2", "+3", "+4", "v4", "s4:Centro", "-4" }, events);
            Assert.Equal(3, roster.Drops[RosterDrop.UnknownPlayer]);
            Assert.Equal(3, roster.Drops[RosterDrop.OwnPlayer]);
            Assert.Equal(1, roster.Drops[RosterDrop.DuplicatePlayer]);
            Assert.Equal(1, roster.Drops[RosterDrop.Malformed]);
        }

        [Fact]
        public void PlayersWithAnImpossibleSectionCountAreRefused()
        {
            RemoteRoster roster = Started(out _);
            Assert.False(roster.Apply(new PlayerJoined(Player(5, 0)).Encode(), 0));
            Assert.False(roster.TryGet(5, out _));
        }

        [Fact]
        public void MalformedAndUnexpectedPacketsAreCounted()
        {
            RemoteRoster roster = Started(out _);
            byte[] cut = new PlayerLeft(2).Encode()[..2];
            Assert.False(roster.Apply(cut, 0));
            Assert.False(roster.Apply(new SetSign("x").Encode(), 0));
            Assert.Equal(1, roster.Drops[RosterDrop.Malformed]);
            Assert.Equal(1, roster.Drops[RosterDrop.UnexpectedType]);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(RemoteRoster.MaxSnapshotRateHz + 1)]
        public void AWelcomeWithAnImpossibleRateIsRefused(int rate)
        {
            var roster = new RemoteRoster();
            Assert.False(roster.Apply(new Welcome(1, (byte)rate, new[] { Player(2) }).Encode(), 0));
            Assert.Null(roster.OwnId);
            Assert.Empty(roster.Players);
        }

        [Fact]
        public void TextFromTheServerIsCheckedAgain()
        {
            RemoteRoster roster = Started(out _);
            Assert.False(roster.Apply(new PlayerJoined(new PlayerDescriptor(5, " espaço ", new VehicleChoice("a.ini", "b.txt", 1), "")).Encode(), 0));
            Assert.False(roster.Apply(new PlayerJoined(new PlayerDescriptor(6, "ok", new VehicleChoice("a.ini", "..", 1), "")).Encode(), 0));
            Assert.False(roster.Apply(new PlayerJoined(new PlayerDescriptor(7, "ok", new VehicleChoice("a.ini", "b.txt", 1), "a\u200bb")).Encode(), 0));
            Assert.False(roster.Apply(new VehicleChanged(2, new VehicleChoice("..\\x.ini", "b.txt", 1)).Encode(), 0));
            Assert.False(roster.Apply(new SignChanged(2, "a\u200bb").Encode(), 0));
            Assert.Equal(5, roster.Drops[RosterDrop.Malformed]);
            Assert.Equal(2, roster.Players.Count);
        }

        [Fact]
        public void LeavingWithTheOwnIdCountsAsOwnPlayer()
        {
            RemoteRoster roster = Started(out _);
            Assert.False(roster.Apply(new PlayerLeft(1).Encode(), 0));
            Assert.Equal(1, roster.Drops[RosterDrop.OwnPlayer]);
        }

        [Fact]
        public void ANewWelcomeOrClearRemovesEveryone()
        {
            RemoteRoster roster = Started(out List<string> events);
            roster.Start(new Welcome(7, 10, new[] { Player(8) }));
            Assert.Equal((ushort)7, roster.OwnId);
            Assert.Equal(new[] { "+2", "+3", "-2", "-3", "+8" }, events);
            roster.Clear();
            Assert.Null(roster.OwnId);
            Assert.Empty(roster.Players);
        }
    }
}
