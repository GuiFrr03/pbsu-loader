using System;
using System.Collections.Generic;
using PBSLoaderCommonMultiplayer.Protocol.Messages;

namespace PBSLoaderCommonMultiplayer.Protocol.Sync
{
    public enum HeadlightMode { Off, Low, High }

    public enum BlinkerMode { None, Left, Right, Hazard }

    /// <summary>
    /// O que o jogo diz do ônibus local, sem tipos do jogo. <see cref="InteriorLights"/> é a máscara das luzes internas
    /// (bit 0 = luz 1); <see cref="Steering"/> vai de -1 (esquerda) a 1 (direita).
    /// </summary>
    public sealed record GameSignals(
        HeadlightMode Headlights,
        BlinkerMode Blinker,
        bool BlinkLit,
        bool Reverse,
        bool Brake,
        int InteriorLights,
        bool StopRequest,
        bool Electric,
        bool ParkingBrake,
        bool Wipers,
        bool EngineOn,
        IReadOnlyList<bool> DoorsOpen,
        int Passengers,
        float Steering,
        bool Horn = false);

    /// <summary>Traduz os sinais do jogo para os campos do snapshot.</summary>
    public static class VehicleSignals
    {
        const int InteriorLightBits = 3;

        public static LocalVehicleState Compose(GameSignals signals, IReadOnlyList<SectionPose> sections) => new(
            sections,
            Lights(signals),
            DoorMask(signals.DoorsOpen),
            Extras(signals),
            (byte)Math.Clamp(signals.Passengers, 0, byte.MaxValue),
            SteeringByte(signals.Steering));

        public static LightFlags Lights(GameSignals s)
        {
            LightFlags lights = LightFlags.None;
            if (s.Headlights != HeadlightMode.Off) lights |= LightFlags.ExternalLights | LightFlags.LowBeam;
            if (s.Headlights == HeadlightMode.High) lights |= LightFlags.HighBeam;
            if (s.BlinkLit && s.Blinker is BlinkerMode.Left or BlinkerMode.Hazard) lights |= LightFlags.LeftBlinker;
            if (s.BlinkLit && s.Blinker is BlinkerMode.Right or BlinkerMode.Hazard) lights |= LightFlags.RightBlinker;
            if (s.Reverse) lights |= LightFlags.Reverse;
            if (s.Brake) lights |= LightFlags.Brake | LightFlags.Brake2;
            if (s.StopRequest) lights |= LightFlags.StopRequest;
            if (s.Electric) lights |= LightFlags.Electric;
            for (int bit = 0; bit < InteriorLightBits; bit++)
                if ((s.InteriorLights & (1 << bit)) != 0) lights |= (LightFlags)((uint)LightFlags.Light1 << bit);
            return lights;
        }

        /// <summary>Um bit por porta, na ordem do jogo; só as oito primeiras cabem.</summary>
        public static byte DoorMask(IReadOnlyList<bool> doorsOpen)
        {
            int mask = 0;
            for (int i = 0; i < Math.Min(doorsOpen.Count, 8); i++)
                if (doorsOpen[i]) mask |= 1 << i;
            return (byte)mask;
        }

        public static VehicleExtras Extras(GameSignals s)
        {
            VehicleExtras extras = VehicleExtras.None;
            if (s.ParkingBrake) extras |= VehicleExtras.ParkingBrake;
            if (s.Wipers) extras |= VehicleExtras.Wipers;
            if (s.EngineOn) extras |= VehicleExtras.EngineOn;
            if (s.Horn) extras |= VehicleExtras.Horn;
            return extras;
        }

        /// <summary>Volante em -127..127; valor fora de -1..1 ou não finito vira o limite ou o centro.</summary>
        public static sbyte SteeringByte(float steering) =>
            float.IsFinite(steering) ? (sbyte)MathF.Round(Math.Clamp(steering, -1f, 1f) * 127f) : (sbyte)0;
    }
}
