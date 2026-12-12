using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PBSLoaderCommonMultiplayer.Protocol.Content;

namespace PBSLoaderCommonMultiplayer.Protocol.Visual
{
    /// <summary>
    /// Regras de peças do mod clássico para fantoches: filtra camadas de chuva e quadros extras de animação de limpadores
    /// (que podem ficar ativos na exportação) e reconhece slots de pintura (<c>skin001</c>..) e seus arquivos <c>.txt</c>.
    /// </summary>
    public static class ClassicBusParts
    {
        public const int MaxSkinSlot = 10;

        static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        // Quadro de limpador: "_wipers2_01_.001", "_wipers1_00_", "_wipers2_.039", "_awip_05", "_awip2_02".
        // Botões do painel (_btwipers1_, _multiplex_mwiper1_) são ignorados antes pela checagem explícita.
        static readonly Regex WipersPattern = new(@"_wipers(?<g>[12])_(?:\.(?<dot>\d+)|(?<frame>\d+))",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        static readonly Regex AwipPattern = new(@"_awip(?<g>2?)_(?<frame>\d+)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        static readonly Regex SkinSlotPattern = new(@"skin(?<num>\d{3})(?!\d)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        /// <summary>
        /// Se a peça é uma camada de vidro molhado/chuva do mod clássico (<c>windows_wet</c>, <c>_wet_window</c>,
        /// <c>_ztwn</c>, <c>_ztwc</c>) que não deve aparecer fixa no fantoche.
        /// </summary>
        public static bool IsRainOverlay(string? partName)
        {
            if (string.IsNullOrEmpty(partName)) return false;
            return partName.Contains("windows_wet", StringComparison.OrdinalIgnoreCase)
                || partName.Contains("_wet_window", StringComparison.OrdinalIgnoreCase)
                || partName.Contains("_ztwn", StringComparison.OrdinalIgnoreCase)
                || partName.Contains("_ztwc", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Extrai o grupo (1 ou 2) e o índice do quadro de uma peça de palheta de limpador, ignorando botões/indicadores
        /// do painel (<c>btwiper</c>, <c>mwiper</c>).
        /// </summary>
        public static bool TryParseWiperFrame(string? partName, out int group, out int frame)
        {
            group = 0;
            frame = 0;
            if (string.IsNullOrEmpty(partName)) return false;
            if (partName.Contains("btwiper", StringComparison.OrdinalIgnoreCase)
                || partName.Contains("mwiper", StringComparison.OrdinalIgnoreCase))
                return false;

            Match match = WipersPattern.Match(partName);
            if (match.Success)
            {
                group = match.Groups["g"].Value == "2" ? 2 : 1;
                string digits = match.Groups["frame"].Success ? match.Groups["frame"].Value : match.Groups["dot"].Value;
                return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out frame);
            }

            Match awip = AwipPattern.Match(partName);
            if (awip.Success)
            {
                group = awip.Groups["g"].Value == "2" ? 2 : 1;
                return int.TryParse(awip.Groups["frame"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out frame);
            }

            return false;
        }

        /// <summary>
        /// Menor quadro encontrado por grupo de limpador num ônibus. Alguns mods numeram a partir de 00, outros a partir
        /// de 01 ou têm um único limpador parado num índice maior; guardar o menor mantém a palheta em repouso.
        /// </summary>
        public static Dictionary<int, int> WiperRestFrames(IEnumerable<string?> partNames)
        {
            var rest = new Dictionary<int, int>();
            foreach (string? name in partNames)
            {
                if (!TryParseWiperFrame(name, out int group, out int frame)) continue;
                if (!rest.TryGetValue(group, out int current) || frame < current) rest[group] = frame;
            }
            return rest;
        }

        /// <summary>
        /// Se a peça deve ficar oculta no fantoche: camadas de chuva e quadros de limpador acima do quadro de repouso.
        /// </summary>
        public static bool ShouldHideOnPuppet(string? partName, IReadOnlyDictionary<int, int>? wiperRestFrames = null)
        {
            if (IsRainOverlay(partName)) return true;
            if (!TryParseWiperFrame(partName, out int group, out int frame)) return false;
            int rest = wiperRestFrames != null && wiperRestFrames.TryGetValue(group, out int min) ? min : 0;
            return frame > rest;
        }

        /// <summary>Slot de pintura no nome da peça (<c>skin001</c>..<c>skin010</c>, em minúsculas), ou null.</summary>
        public static string? SkinSlotOf(string? partName)
        {
            if (string.IsNullOrEmpty(partName)) return null;
            Match match = SkinSlotPattern.Match(partName);
            if (!match.Success) return null;
            if (!int.TryParse(match.Groups["num"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int num)) return null;
            if (num < 1 || num > MaxSkinSlot) return null;
            return "skin" + num.ToString("000", CultureInfo.InvariantCulture);
        }

        /// <summary>Decodifica texto de mod clássico: tenta UTF-8 estrito e cai para Latin-1 (acentos do Windows).</summary>
        public static string DecodeText(byte[] bytes)
        {
            try
            {
                return StrictUtf8.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                return Encoding.Latin1.GetString(bytes);
            }
        }

        /// <summary>
        /// Lê um descritor <c>.txt</c> de pintura (<c>[skin]</c> com <c>skin001=arquivo.png</c>..), devolvendo só slots
        /// válidos com caminhos relativos seguros (sem sair da pasta de pinturas).
        /// </summary>
        public static Dictionary<string, string> ParseSkinDefinition(string text)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            ClassicModIni ini = ClassicModIni.Parse(text);
            for (int slot = 1; slot <= MaxSkinSlot; slot++)
            {
                string key = "skin" + slot.ToString("000", CultureInfo.InvariantCulture);
                string? raw = ini.Get("skin", key);
                if (raw == null) continue;
                string? normalized = ContentPaths.NormalizeFilePath(raw);
                if (normalized == null) continue;
                result[key] = normalized;
            }
            return result;
        }
    }
}
