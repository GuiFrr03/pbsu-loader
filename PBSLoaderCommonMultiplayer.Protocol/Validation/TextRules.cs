using System;
using System.Globalization;
using System.Text;

namespace PBSLoaderCommonMultiplayer.Protocol.Validation
{
    public static class TextRules
    {
        // Proibidos em nome de arquivo no Windows. A lista é fixa para o servidor no Linux decidir igual ao jogo.
        static readonly char[] ForbiddenInFileNames = { '<', '>', ':', '"', '/', '\\', '|', '?', '*' };

        static readonly string[] ReservedDeviceNames =
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        };

        /// <summary>
        /// Nome aparado quando válido: de 1 a 24 caracteres, com pelo menos uma letra ou dígito e sem caractere
        /// invisível. Caso contrário, null.
        /// </summary>
        public static string? NormalizePlayerName(string? name)
        {
            if (name == null) return null;
            string trimmed = name.Trim();
            if (trimmed.Length == 0 || trimmed.Length > ProtocolLimits.MaxNameChars) return null;
            if (HasHiddenCharacters(trimmed)) return null;
            foreach (char c in trimmed)
                if (char.IsLetterOrDigit(c)) return trimmed;
            return null;
        }

        /// <summary>
        /// Id de veículo (nome do .ini do mod) ou arquivo de pintura. Nas próximas etapas ele vira parte de um
        /// caminho local, então tudo o que sairia da pasta ou não é nome de arquivo válido no Windows é recusado já aqui.
        /// </summary>
        public static bool IsValidIdentifier(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            if (Encoding.UTF8.GetByteCount(value) > ProtocolLimits.MaxIdentifierBytes) return false;
            if (value.Contains("..") || value.IndexOfAny(ForbiddenInFileNames) >= 0) return false;
            if (value != value.Trim() || value.EndsWith(".", StringComparison.Ordinal)) return false;
            if (IsReservedDeviceName(value)) return false;
            return !HasHiddenCharacters(value);
        }

        /// <summary>Texto do letreiro: pode ser vazio, sem caractere invisível.</summary>
        public static bool IsValidSign(string? value) =>
            value != null && Encoding.UTF8.GetByteCount(value) <= ProtocolLimits.MaxSignBytes && !HasHiddenCharacters(value);

        static bool IsReservedDeviceName(string value)
        {
            int dot = value.IndexOf('.');
            string stem = (dot >= 0 ? value.Substring(0, dot) : value).TrimEnd();
            return Array.Exists(ReservedDeviceNames, n => string.Equals(n, stem, StringComparison.OrdinalIgnoreCase));
        }

        static bool HasHiddenCharacters(string value)
        {
            foreach (char c in value)
            {
                switch (char.GetUnicodeCategory(c))
                {
                    case UnicodeCategory.Control:
                    case UnicodeCategory.Format:
                    case UnicodeCategory.LineSeparator:
                    case UnicodeCategory.ParagraphSeparator:
                    case UnicodeCategory.PrivateUse:
                    case UnicodeCategory.OtherNotAssigned:
                        return true;
                }
                if (IsBlankLetter(c)) return true;
            }
            return false;
        }

        // Letras do Hangul que aparecem em branco: servem para fingir um nome vazio.
        static bool IsBlankLetter(char c) => c == 'ㅤ' || c == 'ᅟ' || c == 'ᅠ' || c == 'ﾠ';
    }
}
