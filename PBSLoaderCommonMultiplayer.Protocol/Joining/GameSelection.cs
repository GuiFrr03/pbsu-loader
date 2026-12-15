using System;
using System.Collections.Generic;
using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Validation;

namespace PBSLoaderCommonMultiplayer.Protocol.Joining
{
    /// <summary>Uma chave de MepPrefs do jogo, texto ou número (<paramref name="DefaultNumber"/> é o padrão nativo usado no backup).</summary>
    public sealed record GamePref(string Key, string? Text, int? Number, int DefaultNumber = 0);

    /// <summary>
    /// O que o jogo precisa para abrir o mapa e o ônibus do servidor: as chaves de MepPrefs que a escolha de mapa, de
    /// ônibus e de pintura gravariam, e as pastas que ocupam o lugar de <c>ProtonPaths.pastaModsMapas</c> e
    /// <c>pastaModsBuses</c> durante a sessão (ADR-MP4, "Desenho da MP4d").
    /// </summary>
    public sealed class GameSelection
    {
        /// <summary>As chaves que a sessão grava, para guardar e devolver os valores do jogador.</summary>
        public static readonly IReadOnlyList<string> PrefKeys = new[]
        {
            "mapa",
            "mapamod",
            "ehModMapa",
            "onibusDaPasta",
            "usarModBus",
            "skinDoMod",
            "ativarGridPrasArvores",
            "usarTriggerPrasArvores",
        };

        const string MapFileSuffix = ".map.txt";
        const string BusFileSuffix = ".ini";
        const string SkinFileSuffix = ".txt";

        GameSelection(string mapsFolder, string busesFolder, VehicleChoice vehicle, IReadOnlyList<GamePref> prefs)
        {
            MapsFolder = mapsFolder;
            BusesFolder = busesFolder;
            Vehicle = vehicle;
            Prefs = prefs;
        }

        /// <summary>Pasta de mapas da sessão, com <c>/</c> no fim, como o jogo monta a dele.</summary>
        public string MapsFolder { get; }

        /// <summary>Pasta de ônibus da sessão, com <c>/</c> no fim.</summary>
        public string BusesFolder { get; }

        /// <summary>O veículo anunciado no Join. O número de seções só se conhece depois da carga: vai 1.</summary>
        public VehicleChoice Vehicle { get; }

        /// <summary>As chaves a gravar, na ordem de <see cref="PrefKeys"/>.</summary>
        public IReadOnlyList<GamePref> Prefs { get; }

        /// <summary>
        /// Monta a escolha. <paramref name="skin"/> null usa a primeira pintura do catálogo. <paramref name="mapRoot"/> e
        /// <paramref name="busRoot"/> são as raízes instaladas dos itens. Lança <see cref="ContentRejectedException"/> se
        /// um nome do catálogo não é um arquivo seguro do tipo esperado, se o ônibus não tem pintura ou se a pintura não é dele.
        /// </summary>
        public static GameSelection Create(CatalogMap map, CatalogVehicle vehicle, string? skin, string mapRoot, string busRoot)
        {
            RequireFile(map.MapFile, MapFileSuffix, "map file");
            RequireFile(vehicle.Id, BusFileSuffix, "vehicle id");
            if (vehicle.Skins.Count == 0) throw new ContentRejectedException("vehicle has no skin");
            string chosen = skin ?? vehicle.Skins[0];
            if (!vehicle.Skins.Contains(chosen, StringComparer.Ordinal)) throw new ContentRejectedException("skin is not in the catalog");
            RequireFile(chosen, SkinFileSuffix, "skin");
            if (!TextRules.IsValidIdentifier(vehicle.Id) || !TextRules.IsValidIdentifier(chosen))
                throw new ContentRejectedException("identifier too long");

            var prefs = new[]
            {
                new GamePref("mapa", "ModMap", null),
                new GamePref("mapamod", map.MapFile, null),
                new GamePref("ehModMapa", null, 1),
                new GamePref("onibusDaPasta", vehicle.Id, null),
                new GamePref("usarModBus", null, 1),
                new GamePref("skinDoMod", chosen, null),
                // Desativa otimização de árvores por grid e por distância/trigger durante o multiplayer para evitar erros visuais.
                new GamePref("ativarGridPrasArvores", null, 0, DefaultNumber: 1),
                new GamePref("usarTriggerPrasArvores", null, 0, DefaultNumber: 1),
            };
            return new GameSelection(AsGameFolder(mapRoot), AsGameFolder(busRoot), new VehicleChoice(vehicle.Id, chosen, 1), prefs);
        }

        /// <summary>
        /// Monta a escolha para sala privada P2P diretamente das pastas de mods locais do jogador (sem catálogo estático).
        /// Quando o ônibus não possui arquivo de pintura <c>.txt</c>, grava <c>skinDoMod=""</c> e anuncia <c>default.txt</c>
        /// no protocolo.
        /// </summary>
        public static GameSelection CreateLocal(LocalMapInfo map, LocalBusInfo bus, string? skin)
        {
            RequireFile(map.MapFile, MapFileSuffix, "map file");
            RequireFile(bus.Id, BusFileSuffix, "vehicle id");
            if (!TextRules.IsValidIdentifier(bus.Id)) throw new ContentRejectedException("identifier too long");

            string? chosen = skin;
            if (string.IsNullOrWhiteSpace(chosen))
                chosen = bus.Skins.Count > 0 ? bus.Skins[0] : null;
            if (chosen != null)
            {
                if (!TextRules.IsValidIdentifier(chosen)) throw new ContentRejectedException("bad skin");
                string ext = System.IO.Path.GetExtension(chosen).ToLowerInvariant();
                if (ext is not (SkinFileSuffix or ".png" or ".jpg" or ".jpeg" or ".bmp" or ".tga") || chosen.Length <= ext.Length)
                    throw new ContentRejectedException("bad skin");
            }

            string wireSkin = chosen ?? "default.txt";
            var prefs = new[]
            {
                new GamePref("mapa", "ModMap", null),
                new GamePref("mapamod", map.MapFile, null),
                new GamePref("ehModMapa", null, 1),
                new GamePref("onibusDaPasta", bus.Id, null),
                new GamePref("usarModBus", null, 1),
                new GamePref("skinDoMod", chosen ?? "", null),
                // Desativa otimização de árvores por grid e por distância/trigger durante o multiplayer para evitar erros visuais.
                new GamePref("ativarGridPrasArvores", null, 0, DefaultNumber: 1),
                new GamePref("usarTriggerPrasArvores", null, 0, DefaultNumber: 1),
            };
            return new GameSelection(AsGameFolder(map.MapsFolder), AsGameFolder(bus.BusesFolder), new VehicleChoice(bus.Id, wireSkin, 1), prefs);
        }

        static void RequireFile(string name, string suffix, string what)
        {
            if (!TextRules.IsSafeFileName(name) || !name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) || name.Length == suffix.Length)
                throw new ContentRejectedException("bad " + what);
        }

        /// <summary>O caminho com <c>/</c> no lugar de <c>\</c> e uma <c>/</c> no fim: o jogo concatena o nome do arquivo direto.</summary>
        public static string AsGameFolder(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) throw new ArgumentException("empty folder", nameof(folder));
            return folder.Replace('\\', '/').TrimEnd('/') + "/";
        }
    }
}
