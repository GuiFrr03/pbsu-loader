using System;
using System.Buffers;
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
            "COM0", "LPT0", "COM\u00B9", "COM\u00B2", "COM\u00B3", "LPT\u00B9", "LPT\u00B2", "LPT\u00B3",
            "CONIN$", "CONOUT$",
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
        /// Id de veículo (nome do .ini do mod) ou arquivo de pintura. Ele vira nome de arquivo local, então segue
        /// <see cref="IsSafeFileName"/>.
        /// </summary>
        public static bool IsValidIdentifier(string? value) =>
            value != null && Encoding.UTF8.GetByteCount(value) <= ProtocolLimits.MaxIdentifierBytes && IsSafeFileName(value);

        /// <summary>
        /// Um nome de arquivo ou pasta que o Windows aceita sem surpresa: sem separador, sem <c>.</c> nem <c>..</c>,
        /// sem caractere proibido, nome reservado (<c>CON</c>, <c>NUL</c>...), espaço nas pontas, ponto no fim ou
        /// caractere invisível.
        /// </summary>
        public static bool IsSafeFileName(string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || value == "." || value == "..") return false;
            if (value.IndexOfAny(ForbiddenInFileNames) >= 0) return false;
            if (value != value.Trim() || value.EndsWith(".", StringComparison.Ordinal)) return false;
            if (IsReservedDeviceName(value)) return false;
            return !HasHiddenCharacters(value);
        }

        /// <summary>Texto do letreiro: pode ser vazio, sem caractere invisível.</summary>
        public static bool IsValidSign(string? value) => IsDisplayText(value, ProtocolLimits.MaxSignBytes);

        /// <summary>
        /// Mensagem de chat aparada quando válida: de 1 a <see cref="ProtocolLimits.MaxChatChars"/> caracteres,
        /// até <see cref="ProtocolLimits.MaxChatBytes"/> bytes UTF-8, sem caracteres invisíveis nem quebras de linha.
        /// </summary>
        public static string? NormalizeChatMessage(string? message)
        {
            if (message == null) return null;
            string cleaned = message.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
            if (cleaned.Length == 0 || cleaned.Length > ProtocolLimits.MaxChatChars) return null;
            if (Encoding.UTF8.GetByteCount(cleaned) > ProtocolLimits.MaxChatBytes) return null;
            if (HasHiddenCharacters(cleaned)) return null;
            return cleaned;
        }

        /// <summary>Texto só para mostrar ao jogador: pode ser vazio, até <paramref name="maxBytes"/> em UTF-8, sem caractere invisível.</summary>
        public static bool IsDisplayText(string? value, int maxBytes) =>
            value != null && Encoding.UTF8.GetByteCount(value) <= maxBytes && !HasHiddenCharacters(value);

        static bool IsReservedDeviceName(string value)
        {
            int dot = value.IndexOf('.');
            string stem = (dot >= 0 ? value.Substring(0, dot) : value).TrimEnd();
            return Array.Exists(ReservedDeviceNames, n => string.Equals(n, stem, StringComparison.OrdinalIgnoreCase));
        }

        static bool HasHiddenCharacters(string value)
        {
            ReadOnlySpan<char> rest = value;
            while (!rest.IsEmpty)
            {
                // Surrogate solto não vira UTF-8 e nomeia arquivos diferentes no Windows e no Linux.
                if (Rune.DecodeFromUtf16(rest, out Rune rune, out int used) != OperationStatus.Done) return true;
                rest = rest.Slice(used);
                switch (Rune.GetUnicodeCategory(rune))
                {
                    case UnicodeCategory.Control:
                    case UnicodeCategory.Format:
                    case UnicodeCategory.LineSeparator:
                    case UnicodeCategory.ParagraphSeparator:
                    case UnicodeCategory.PrivateUse:
                    case UnicodeCategory.OtherNotAssigned:
                        return true;
                }
                if (IsBlankLetter(rune.Value)) return true;
            }
            return false;
        }

        // Letras do Hangul que aparecem em branco: servem para fingir um nome vazio.
        static bool IsBlankLetter(int c) => c == 0x3164 || c == 0x115F || c == 0x1160 || c == 0xFFA0;
    }
}
