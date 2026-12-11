using PBSLoaderCommonMultiplayer.Protocol.Messages;

namespace PBSLoaderCommonMultiplayer.Protocol.Validation
{
    /// <summary>Regras de um jogador e do veículo dele, as mesmas no servidor e no cliente.</summary>
    public static class PlayerRules
    {
        public static bool IsValidVehicle(VehicleChoice vehicle) =>
            TextRules.IsValidIdentifier(vehicle.VehicleId) &&
            TextRules.IsValidIdentifier(vehicle.Skin) &&
            vehicle.SectionCount >= 1 && vehicle.SectionCount <= ProtocolLimits.MaxSections;

        /// <summary>Descrição que o servidor manda de outro jogador: nome já normalizado, letreiro e veículo válidos.</summary>
        public static bool IsValidDescriptor(PlayerDescriptor player) =>
            TextRules.NormalizePlayerName(player.Name) == player.Name &&
            TextRules.IsValidSign(player.Sign) &&
            IsValidVehicle(player.Vehicle);
    }
}
