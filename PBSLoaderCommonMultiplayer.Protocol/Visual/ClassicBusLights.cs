using System;
using System.IO;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Messages;

namespace PBSLoaderCommonMultiplayer.Protocol.Visual
{
    /// <summary>
    /// Luzes externas do mod clássico. O mod marca a peça pelo nome (<c>_tex_brake_</c>, <c>_t1_tex_left_blinker_</c>) e o
    /// <c>.ini</c> aponta, em <c>[specialTextures]</c>, a textura "acesa" que o jogo põe no lugar quando a luz liga.
    /// </summary>
    public static class ClassicBusLights
    {
        const string NamePrefix = "_tex_";
        const string NumberedLight = "light_";
        const int MaxLightNumberDigits = 3;

        static readonly string[] FixedMarks =
        {
            "brake2", "brake", "reverse", "left_blinker", "right_blinker", "low_beam", "high_beam", "stop_request", "electric",
        };

        /// <summary>A marca de luz do nome do objeto (<c>brake</c>, <c>light_3</c>...), ou null quando não é peça de luz.</summary>
        public static string? MarkOf(string objectName)
        {
            for (int at = objectName.IndexOf(NamePrefix, StringComparison.OrdinalIgnoreCase); at >= 0;
                 at = objectName.IndexOf(NamePrefix, at + 1, StringComparison.OrdinalIgnoreCase))
            {
                string rest = objectName.Substring(at + NamePrefix.Length);
                string? mark = FixedMarkAtStart(rest) ?? NumberedMarkAtStart(rest);
                if (mark != null) return mark;
            }
            return null;
        }

        /// <summary>O bit do snapshot que acende a marca, ou <see cref="LightFlags.None"/> para marca sem bit (luz 5 em diante).</summary>
        public static LightFlags FlagOf(string mark) => mark switch
        {
            "brake" => LightFlags.Brake,
            "brake2" => LightFlags.Brake2,
            "reverse" => LightFlags.Reverse,
            "left_blinker" => LightFlags.LeftBlinker,
            "right_blinker" => LightFlags.RightBlinker,
            "low_beam" => LightFlags.LowBeam,
            "high_beam" => LightFlags.HighBeam,
            "stop_request" => LightFlags.StopRequest,
            "electric" => LightFlags.Electric,
            "light_1" => LightFlags.Light1,
            "light_2" => LightFlags.Light2,
            "light_3" => LightFlags.Light3,
            "light_4" => LightFlags.Light4,
            _ => LightFlags.None,
        };

        /// <summary>A chave de <c>[specialTextures]</c> com a textura acesa da marca.</summary>
        public static string LitTextureKey(string mark) => mark == "stop_request" ? "stopRequestLightsOn" : "externalLightsOn";

        /// <summary>
        /// Caminho completo da textura acesa da marca: <c>&lt;baseDir&gt;/&lt;pasta de texturas&gt;/&lt;arquivo&gt;</c> dentro de
        /// <paramref name="busesRoot"/>. Null quando o <c>.ini</c> não aponta nenhuma, o caminho sai da pasta de ônibus ou o
        /// arquivo não existe.
        /// </summary>
        public static string? LitTexturePath(string busesRoot, ClassicModIni ini, string mark)
        {
            string? folder = ini.Get("config", "baseDir");
            string? file = ini.Get("specialTextures", LitTextureKey(mark));
            if (folder == null || file == null) return null;
            string textures = ini.Get("folders", "textures") ?? "textures";
            string? relative = ContentPaths.NormalizeFilePath(folder + "/" + textures + "/" + file);
            if (relative == null) return null;
            try
            {
                string full = ContentPaths.ResolveInside(busesRoot, relative);
                return File.Exists(full) ? full : null;
            }
            catch (ContentRejectedException)
            {
                return null;
            }
        }

        static string? FixedMarkAtStart(string rest)
        {
            foreach (string mark in FixedMarks)
            {
                if (rest.Length > mark.Length && rest[mark.Length] == '_' && rest.StartsWith(mark, StringComparison.OrdinalIgnoreCase)) return mark;
            }
            return null;
        }

        static string? NumberedMarkAtStart(string rest)
        {
            if (!rest.StartsWith(NumberedLight, StringComparison.OrdinalIgnoreCase)) return null;
            int digits = 0;
            while (NumberedLight.Length + digits < rest.Length && rest[NumberedLight.Length + digits] is >= '0' and <= '9') digits++;
            int end = NumberedLight.Length + digits;
            if (digits == 0 || digits > MaxLightNumberDigits || end >= rest.Length || rest[end] != '_') return null;
            return NumberedLight + rest.Substring(NumberedLight.Length, digits);
        }
    }
}
