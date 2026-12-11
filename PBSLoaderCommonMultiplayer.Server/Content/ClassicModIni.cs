using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PBSLoaderCommonMultiplayer.Server.Content
{
    /// <summary>
    /// Leitura mínima do <c>.ini</c> de mod clássico e do <c>.map.txt</c>: seções, <c>chave=valor</c> e comentários com
    /// <c>;</c>. Os mods vêm em Latin-1 (acentos dos comentários), e é assim que o arquivo é lido.
    /// </summary>
    internal sealed class ClassicModIni
    {
        const int MaxBytes = 1 << 20;

        readonly Dictionary<string, Dictionary<string, string>> _sections = new(StringComparer.OrdinalIgnoreCase);

        ClassicModIni()
        {
        }

        public static ClassicModIni Load(string path)
        {
            if (new FileInfo(path).Length > MaxBytes) throw new InvalidDataException("arquivo grande demais para um .ini: " + path);
            return Parse(File.ReadAllText(path, Encoding.Latin1));
        }

        public static ClassicModIni Parse(string text)
        {
            var ini = new ClassicModIni();
            Dictionary<string, string>? current = null;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#') continue;
                if (line[0] == '[' && line[line.Length - 1] == ']')
                {
                    string name = line.Substring(1, line.Length - 2).Trim();
                    if (!ini._sections.TryGetValue(name, out current))
                        ini._sections[name] = current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    continue;
                }
                int equals = line.IndexOf('=');
                if (current == null || equals <= 0) continue;
                current[line.Substring(0, equals).Trim()] = line.Substring(equals + 1).Trim();
            }
            return ini;
        }

        /// <summary>Valor da chave, ou null quando a seção ou a chave não existem ou o valor é vazio.</summary>
        public string? Get(string section, string key) =>
            _sections.TryGetValue(section, out Dictionary<string, string>? values) && values.TryGetValue(key, out string? value) && value.Length > 0
                ? value
                : null;
    }
}
