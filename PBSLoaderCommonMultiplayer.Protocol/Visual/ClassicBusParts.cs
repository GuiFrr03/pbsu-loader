using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PBSLoaderCommonMultiplayer.Protocol.Content;

namespace PBSLoaderCommonMultiplayer.Protocol.Visual
{
    /// <summary>Peça de sanfona de um articulado/biarticulado, ligando duas seções adjacentes.</summary>
    public readonly record struct ArticulationPart(int FrontSection, int RearSection, bool IsMiddle);

    /// <summary>Peça de roda ou braço de suspensão identificada pelo nome no mod clássico.</summary>
    public readonly record struct WheelPart(string Slot, bool Steers, bool IsSuspension);

    /// <summary>Peça pertencente a uma folha de porta (<c>_rdoor_1x1_</c>, <c>_ldoor_2x2_</c>).</summary>
    public readonly record struct DoorPart(bool IsLeft, int DoorNumber, int Leaf);

    /// <summary>
    /// Tipo de letreiro/itinerário de uma peça no mod clássico, com as mesmas classes que o carregador do jogo monta em
    /// <c>TrocaItinerario</c> (cada uma lê a sua imagem da pasta da linha).
    /// </summary>
    public enum DisplaySlot
    {
        None,
        /// <summary>LED frontal, quadros <c>1.png</c>..<c>3.png</c>.</summary>
        FrontDigital,
        /// <summary>Capelinha digital (<c>capelinhaDigital.png</c>).</summary>
        BackDigital,
        /// <summary>Lona só com a linha (<c>lonaLinha.png</c>).</summary>
        RouteCloth,
        /// <summary>Lona só com o destino (<c>lonaDestino.png</c>).</summary>
        DestinationCloth,
        /// <summary>Capelinha de PVC (<c>capelinhaPVC.png</c>).</summary>
        RoutePlate,
        /// <summary>Placa lateral (<c>placa1.png</c>).</summary>
        SidePlate,
        /// <summary>Placa frontal 1 (<c>placa2.png</c>).</summary>
        FrontPlate1,
        /// <summary>Placa frontal 2 (<c>placa3.png</c>).</summary>
        FrontPlate2,
        /// <summary>Letreiro rolante 1..3 (<c>scrollPanel1.png</c>..).</summary>
        Scroll1,
        Scroll2,
        Scroll3,
    }

    /// <summary>
    /// Regras de peças do mod clássico para fantoches: filtra camadas de chuva e quadros extras de animação de limpadores
    /// (que podem ficar ativos na exportação), reconhece slots de pintura (<c>skin001</c>..) e peças de sanfona.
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

        static readonly Regex ArticulationPattern = new(@"_articulation(?<n>[12])_",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        static readonly Regex WheelSuspensionPattern = new(@"_wheel_suspension_(?<slot>[a-z]{2}\d?)(?:_|\b)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        static readonly Regex WheelPattern = new(@"_wheel_(?<slot>(?:fl|fr|rl|rr|ml|mr)\d?)(?:_|\b)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        static readonly Regex WheelAnySlotPattern = new(@"_wheel_(?:[a-z]+_)*?(?<slot>(?:fl|fr|rl|rr|ml|mr)\d?)(?:_|\b)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        static readonly Regex DoorPattern = new(@"_(?<side>[rl])door_(?<num>\d+)x(?<leaf>\d+)(?:_|\b)",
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

        /// <summary>
        /// Identifica se a peça faz parte da sanfona (<c>_articulation1_</c> entre seções 0 e 1, ou <c>_articulation2_</c>
        /// entre seções 1 e 2) e se é o anel central (<c>middle</c>).
        /// </summary>
        public static ArticulationPart? ArticulationOf(string? partName)
        {
            if (string.IsNullOrEmpty(partName)) return null;
            Match match = ArticulationPattern.Match(partName);
            if (!match.Success) return null;
            int front = match.Groups["n"].Value == "2" ? 1 : 0;
            bool middle = partName.Contains("middle", StringComparison.OrdinalIgnoreCase);
            return new ArticulationPart(front, front + 1, middle);
        }

        /// <summary>
        /// Calcula pesos de skinning (osso 0 = seção da frente, osso 1 = seção de trás) ao longo do eixo Z da seção da
        /// frente: vértices na borda dianteira (+Z) acompanham 100% a frente, vértices na borda traseira (-Z) acompanham
        /// 100% a traseira, e peças <paramref name="isMiddle"/> ficam exatamente no meio (50% / 50%).
        /// </summary>
        public static (float FrontWeight, float RearWeight)[] ComputeArticulationWeights(float[] positions, float[] partToFrontMatrix, bool isMiddle)
        {
            int count = positions.Length / 3;
            var weights = new (float FrontWeight, float RearWeight)[count];
            if (count == 0) return weights;
            if (isMiddle)
            {
                for (int i = 0; i < count; i++) weights[i] = (0.5f, 0.5f);
                return weights;
            }

            float[] m = partToFrontMatrix;
            var zValues = new float[count];
            float minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
            for (int i = 0; i < count; i++)
            {
                float x = positions[i * 3], y = positions[i * 3 + 1], z = positions[i * 3 + 2];
                // Terceira linha da matriz coluna-maior (m[2], m[6], m[10], m[14]) dá o Z no espaço da seção da frente.
                float fz = m[2] * x + m[6] * y + m[10] * z + m[14];
                zValues[i] = fz;
                if (fz < minZ) minZ = fz;
                if (fz > maxZ) maxZ = fz;
            }

            float span = maxZ - minZ;
            if (!float.IsFinite(span) || span < 1e-4f)
            {
                for (int i = 0; i < count; i++) weights[i] = (0.5f, 0.5f);
                return weights;
            }

            for (int i = 0; i < count; i++)
            {
                float front = Math.Clamp((zValues[i] - minZ) / span, 0f, 1f);
                weights[i] = (front, 1f - front);
            }
            return weights;
        }

        /// <summary>Identifica uma peça de roda (<c>_wheel_fl_</c>..) ou suspensão (<c>_wheel_suspension_fl_</c>..), ignorando o volante.</summary>
        public static WheelPart? WheelOf(string? partName)
        {
            if (string.IsNullOrEmpty(partName)) return null;
            if (partName.Contains("steering_wheel", StringComparison.OrdinalIgnoreCase)) return null;

            Match susp = WheelSuspensionPattern.Match(partName);
            if (susp.Success)
            {
                string slot = susp.Groups["slot"].Value.ToLowerInvariant();
                return new WheelPart(slot, Steers: false, IsSuspension: true);
            }

            Match wheel = WheelPattern.Match(partName);
            if (wheel.Success)
            {
                string slot = wheel.Groups["slot"].Value.ToLowerInvariant();
                bool steers = slot is "fl" or "fr";
                return new WheelPart(slot, steers, IsSuspension: false);
            }
            return null;
        }

        /// <summary>Se a peça pertence a um conjunto de roda (pneu, aro, suspensão, pinça de freio), excluindo o volante.</summary>
        public static bool IsWheelRelated(string? partName) =>
            !string.IsNullOrEmpty(partName)
            && !partName.Contains("steering_wheel", StringComparison.OrdinalIgnoreCase)
            && (WheelOf(partName) != null || partName.Contains("_wheel_", StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Determina a seção (0 = frente, 1 = vagão traseiro T1, 2 = vagão traseiro T2) de uma peça em ônibus articulados
        /// e biarticulados. Peças marcadas com <c>_t1_</c>/<c>_t2_</c> seguem a marca explícita; rodas, suspensões e pinças
        /// sem essa marca (como <c>_wheel_rl2_</c> ou <c>_wheel_rr3_</c>) são associadas pela coordenada Z em relação às
        /// juntas (<paramref name="joint1Z"/>, <paramref name="joint2Z"/>) ou, na ausência delas, pelo número do eixo.
        /// </summary>
        public static int InferPartSection(string? partName, float centerZ, int sectionCount, float? joint1Z = null, float? joint2Z = null)
        {
            if (sectionCount <= 1 || string.IsNullOrEmpty(partName)) return 0;
            if (sectionCount >= 3 && partName.Contains("_t2_", StringComparison.OrdinalIgnoreCase)) return 2;
            if (sectionCount >= 2 && partName.Contains("_t1_", StringComparison.OrdinalIgnoreCase)) return 1;
            if (!IsWheelRelated(partName)) return 0;

            if (joint1Z.HasValue && float.IsFinite(centerZ))
            {
                if (sectionCount >= 3 && joint2Z.HasValue && centerZ < joint2Z.Value) return 2;
                if (centerZ < joint1Z.Value) return 1;
                return 0;
            }

            Match match = WheelAnySlotPattern.Match(partName);
            if (match.Success)
            {
                string slot = match.Groups["slot"].Value;
                if (slot.Length >= 3 && char.IsDigit(slot[slot.Length - 1]))
                {
                    int axle = slot[slot.Length - 1] - '0';
                    if (sectionCount >= 3 && axle >= 3) return 2;
                    if (sectionCount >= 2 && axle >= 2) return 1;
                }
            }
            return 0;
        }

        /// <summary>Identifica uma peça de folha de porta (<c>_rdoor_1x1_</c>, <c>_ldoor_2x2_</c>), ignorando botões e rampas.</summary>
        public static DoorPart? DoorOf(string? partName)
        {
            if (string.IsNullOrEmpty(partName)) return null;
            if (partName.Contains("doorbutton", StringComparison.OrdinalIgnoreCase)
                || partName.Contains("_ramp_", StringComparison.OrdinalIgnoreCase))
                return null;

            Match match = DoorPattern.Match(partName);
            if (!match.Success) return null;
            if (!int.TryParse(match.Groups["num"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int num) || num < 1 || num > 12)
                return null;
            if (!int.TryParse(match.Groups["leaf"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int leaf) || leaf < 1 || leaf > 4)
                return null;
            bool isLeft = match.Groups["side"].Value.Equals("l", StringComparison.OrdinalIgnoreCase);
            return new DoorPart(isLeft, num, leaf);
        }

        /// <summary>
        /// Se o fantoche mexe nesta peça pelo nome (roda e o que gira com ela, porta, letreiro): ela precisa chegar ao cliente
        /// avulsa, com o nome e a matriz originais, e não pode entrar na mescla por material.
        /// </summary>
        public static bool IsAnimatedOnPuppet(string? partName) =>
            IsWheelRelated(partName) || DoorOf(partName) != null || DisplayOf(partName) != DisplaySlot.None;

        // Mesma ordem e mesmos marcadores de MEPControlesBus no jogo 307: a sigla curta (TDE1...) e o nome longo valem
        // igual, e a primeira classe que casa é a da peça.
        static readonly (string[] Tags, DisplaySlot Slot)[] DisplayTags =
        {
            (new[] { "TDE1", "_display_front_" }, DisplaySlot.FrontDigital),
            (new[] { "TDE2", "_display_back_" }, DisplaySlot.BackDigital),
            (new[] { "TDL1", "_old_display_route_" }, DisplaySlot.RouteCloth),
            (new[] { "TDL2", "_old_display_destination_" }, DisplaySlot.DestinationCloth),
            (new[] { "_plate_route_small_" }, DisplaySlot.RoutePlate),
            (new[] { "_plate_side_" }, DisplaySlot.SidePlate),
            (new[] { "_plate_front1_" }, DisplaySlot.FrontPlate1),
            (new[] { "_plate_front2_" }, DisplaySlot.FrontPlate2),
            (new[] { "_scroll_panel1_" }, DisplaySlot.Scroll1),
            (new[] { "_scroll_panel2_" }, DisplaySlot.Scroll2),
            (new[] { "_scroll_panel3_" }, DisplaySlot.Scroll3),
        };

        /// <summary>
        /// Classe de letreiro da peça, pelos marcadores que o carregador do jogo usa (<c>_display_front_</c> é LED,
        /// <c>_old_display_route_</c> é lona, etc.). Nomes antigos sem sublinhado (<c>display_front</c>) e os letreiros de
        /// ônibus nativos (<c>Letreiros</c>, <c>Letreiro_Traseiro</c>) também entram.
        /// </summary>
        public static DisplaySlot DisplayOf(string? partName)
        {
            if (string.IsNullOrEmpty(partName)) return DisplaySlot.None;
            if (partName.Contains("multiplex", StringComparison.OrdinalIgnoreCase)
                || partName.Contains("ibis", StringComparison.OrdinalIgnoreCase)
                || partName.Contains("click", StringComparison.OrdinalIgnoreCase))
                return DisplaySlot.None;

            foreach ((string[] tags, DisplaySlot slot) in DisplayTags)
                foreach (string tag in tags)
                    if (partName.Contains(tag, StringComparison.OrdinalIgnoreCase)) return slot;

            if (partName.Contains("display_front", StringComparison.OrdinalIgnoreCase)
                || partName.StartsWith("Letreiros", StringComparison.OrdinalIgnoreCase))
                return DisplaySlot.FrontDigital;
            if (partName.Contains("display_back", StringComparison.OrdinalIgnoreCase)
                || partName.Contains("letreiro_traseiro", StringComparison.OrdinalIgnoreCase))
                return DisplaySlot.BackDigital;
            if (partName.Contains("plate_side", StringComparison.OrdinalIgnoreCase))
                return DisplaySlot.SidePlate;
            int scroll = partName.IndexOf("scroll_panel", StringComparison.OrdinalIgnoreCase);
            if (scroll >= 0)
            {
                int digit = scroll + "scroll_panel".Length;
                char n = digit < partName.Length ? partName[digit] : '1';
                return n switch { '2' => DisplaySlot.Scroll2, '3' => DisplaySlot.Scroll3, _ => DisplaySlot.Scroll1 };
            }
            return DisplaySlot.None;
        }
    }
}
