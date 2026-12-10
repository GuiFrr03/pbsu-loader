using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using PBSLoaderCommonExtra.Core.Diagnostics;
using PBSLoaderCommonExtra.Core.State;
using PBSLoaderCommonExtra.Core.Text;
using PBSLoaderCommonExtra.Core.Toml;

namespace PBSLoaderCommonExtra.Core.Manifest;

/// <summary>Resultado da leitura do <c>pacote.toml</c>.</summary>
/// <param name="Manifest">O pacote, ou null se houve erro.</param>
/// <param name="Diagnostics">Todos os problemas encontrados, não só o primeiro.</param>
public sealed record ManifestReadResult(PackageManifest? Manifest, IReadOnlyList<PackageDiagnostic> Diagnostics)
{
    /// <summary>O pacote foi lido sem erro.</summary>
    public bool Succeeded => Manifest is not null;
}

/// <summary>Lê e valida o <c>pacote.toml</c> de um ônibus Extra.</summary>
public static class PackageManifestReader
{
    /// <summary>Nome do arquivo na pasta do pacote.</summary>
    public const string FileName = "pacote.toml";

    /// <summary>Versão do formato que esta versão do Extra entende.</summary>
    public const int SupportedFormat = 1;

    /// <summary>Tamanho máximo do arquivo, em bytes.</summary>
    public const int MaxFileBytes = TomlFiles.MaxFileBytes;

    const int MaxDoorsPerSide = 6;

    static readonly Regex IdPattern = new("^[a-z0-9][a-z0-9-]{1,62}[a-z0-9]$", RegexOptions.CultureInvariant);

    /// <summary>O id segue a regra do <c>pacote.toml</c>; serve também para ids lidos de outros arquivos.</summary>
    public static bool IsValidId(string? id) => id is not null && IdPattern.IsMatch(id);
    static readonly Regex VersionPattern = new(@"^\d+\.\d+\.\d+$", RegexOptions.CultureInvariant);

    static readonly Dictionary<string, ModelFront> Fronts = new() { ["+z"] = ModelFront.PositiveZ, ["-z"] = ModelFront.NegativeZ };
    static readonly Dictionary<string, ChassisType> ChassisTypes = new()
    {
        ["rigido"] = ChassisType.Rigid,
        ["trucado"] = ChassisType.Rigid6x2,
        ["trucado_frontal"] = ChassisType.TwinSteer6x2,
        ["trucado_duplo"] = ChassisType.Rigid8x2,
        ["articulado"] = ChassisType.Articulated,
        ["superarticulado"] = ChassisType.SuperArticulated,
        ["biarticulado"] = ChassisType.BiArticulated,
    };
    static readonly Dictionary<string, Traction> Tractions = new() { ["empurrador"] = Traction.Pusher, ["puxador"] = Traction.Puller };
    static readonly Dictionary<string, VehicleSide> Sides = new() { ["direito"] = VehicleSide.Right, ["esquerdo"] = VehicleSide.Left };
    static readonly Dictionary<string, DoorUse> DoorUses = new()
    {
        ["entrada"] = DoorUse.Entrance, ["saida"] = DoorUse.Exit, ["ambas"] = DoorUse.Both,
    };
    static readonly Dictionary<string, DoorAnimation> DoorAnimations = new()
    {
        ["girar"] = DoorAnimation.Rotate, ["deslizante"] = DoorAnimation.Slide, ["clipe"] = DoorAnimation.Clip,
    };
    static readonly Dictionary<string, SoundMode> SoundModes = new()
    {
        ["classico"] = SoundMode.Classic, ["fmod"] = SoundMode.Fmod,
    };

    static readonly string[] TableNames = { "modelo", "chassi", "rodas", "volante", "bancos", "banco_motorista", "som", "skins", "cameras" };
    const string DoorsArrayName = "portas";
    const string StateArrayName = "estado";
    const string ParameterArrayName = "parametro";
    const string PartsArrayName = "parte";
    const string MonitorArrayName = "monitor";
    const string StandingAreaArrayName = "area_em_pe";
    static readonly string[] ArrayNames =
    {
        DoorsArrayName, StateArrayName, ParameterArrayName, PartsArrayName, MonitorArrayName, StandingAreaArrayName,
        Interaction.InteractionSectionsReader.ButtonArrayName, Interaction.InteractionSectionsReader.AnimationArrayName,
        Interaction.InteractionSectionsReader.ClipArrayName, Interaction.InteractionSectionsReader.LightArrayName,
        Screens.ScreenSectionsReader.ArrayName,
    };
    static readonly Regex ValueNamePattern = new(@"^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*)*$", RegexOptions.CultureInvariant);

    /// <summary>Lê o <c>pacote.toml</c> de <paramref name="packageDirectory"/>.</summary>
    public static ManifestReadResult Read(string packageDirectory)
    {
        var diagnostics = new List<PackageDiagnostic>();
        string? text = TomlFiles.ReadText(Path.Combine(packageDirectory, FileName), FileName, diagnostics, out bool missing);
        if (missing)
            return Fail(new PackageDiagnostic(DiagnosticCodes.FileNotFound, DiagnosticSeverity.Error, FileName, 0, 0,
                $"O pacote não tem {FileName}."));
        return text is null ? new ManifestReadResult(null, diagnostics) : Parse(text, packageDirectory);
    }

    /// <summary>Lê o conteúdo de um <c>pacote.toml</c>; <paramref name="packageDirectory"/> resolve o caminho do modelo.</summary>
    /// <exception cref="ArgumentException"><paramref name="packageDirectory"/> vazio.</exception>
    public static ManifestReadResult Parse(string text, string packageDirectory)
    {
        if (string.IsNullOrWhiteSpace(packageDirectory))
            throw new ArgumentException("A pasta do pacote é obrigatória.", nameof(packageDirectory));

        var diagnostics = new List<PackageDiagnostic>();
        TomlDocument? document = TomlDocumentParser.Parse(text, FileName, diagnostics);
        if (document is null) return new ManifestReadResult(null, diagnostics);

        var root = new SectionReader(document.Root, FileName, diagnostics);
        int? format = root.Integer("formato", required: true);
        if (!CheckFormat(format, root)) return new ManifestReadResult(null, diagnostics);

        string? id = root.String("id", required: true);
        string? name = root.String("nome", required: true);
        string? author = root.String("autor", required: true);
        string? version = root.String("versao", required: true);
        root.ReportUnknownKeys();
        CheckPattern(id, IdPattern, root, "id", "só letras minúsculas sem acento, números e hífen, de 3 a 64 caracteres");
        if (name is not null && name.Any(char.IsControl))
            root.ReportAt("nome", DiagnosticCodes.InvalidValue, "\"nome\" não pode ter quebra de linha nem caractere de controle.");
        CheckPattern(version, VersionPattern, root, "versao", "no formato 1.0.0");

        var tables = CollectTables(document, diagnostics);
        ModelSection? model = ReadModel(Required(tables, "modelo", diagnostics), packageDirectory, diagnostics);
        ChassisSection? chassis = ReadChassis(Required(tables, "chassi", diagnostics), diagnostics);
        WheelsSection? wheels = ReadWheels(Required(tables, "rodas", diagnostics), chassis, diagnostics);
        SteeringWheelSection? steering = Optional(tables, "volante") is { } s ? ReadSteeringWheel(s, diagnostics) : null;
        SeatsSection? seats = Optional(tables, "bancos") is { } b ? ReadSeats(b, diagnostics) : null;
        DriverSeatSection? driverSeat = Optional(tables, "banco_motorista") is { } ds ? ReadDriverSeat(ds, diagnostics) : null;
        SoundPackageSection? sound = Optional(tables, "som") is { } sm ? ReadSound(sm, packageDirectory, diagnostics) : null;
        SkinsSection? skins = Optional(tables, "skins") is { } sk ? ReadSkins(sk, packageDirectory, diagnostics) : null;
        CamerasSection? cameras = Optional(tables, "cameras") is { } cm ? ReadCameras(cm, diagnostics) : null;
        List<DoorSection> doors = ReadDoors(document, diagnostics);
        List<PartSection> parts = ReadParts(document, chassis, diagnostics);
        List<ValueDefinition> values = ValueSectionsReader.Read(document, StateArrayName, ParameterArrayName, ValueNamePattern, diagnostics);

        var (buttons, animations) = diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error)
            ? (new List<Interaction.ButtonSection>(), new List<Interaction.AnimationSection>())
            : Interaction.InteractionSectionsReader.Read(document, values, FileName, diagnostics);
        List<Interaction.ClipSection> clips = diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error)
            ? new List<Interaction.ClipSection>()
            : Interaction.InteractionSectionsReader.ReadClips(document, values, FileName, diagnostics);
        List<Interaction.LightSection> lights = diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error)
            ? new List<Interaction.LightSection>()
            : Interaction.InteractionSectionsReader.ReadLights(document, values, FileName, diagnostics);
        List<MonitorSection> monitors = diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error)
            ? new List<MonitorSection>()
            : ReadMonitors(document, values, diagnostics);
        List<StandingAreaSection> standingAreas = ReadStandingAreas(document, parts, diagnostics);
        List<Screens.ScreenSection> screens = Screens.ScreenSectionsReader.Read(document, packageDirectory, FileName, diagnostics);

        CheckDuplicateNodes(wheels, steering, doors, seats, parts, diagnostics);
        CheckInteractionNodes(buttons, animations, screens, lights, monitors, standingAreas, wheels, steering, doors, seats, parts, diagnostics);

        bool hasErrors = diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);
        if (hasErrors || model is null || chassis is null || wheels is null)
            return new ManifestReadResult(null, diagnostics);

        var manifest = new PackageManifest(format!.Value, id!, name!, author!, version!, model, chassis, wheels, steering, doors, seats, values, parts, buttons, animations, clips, screens, sound, lights, skins, cameras, monitors, standingAreas, driverSeat);
        return new ManifestReadResult(manifest, diagnostics);
    }

    static ManifestReadResult Fail(PackageDiagnostic diagnostic) => new(null, new[] { diagnostic });

    static bool CheckFormat(int? format, SectionReader root)
    {
        if (format is null || format == SupportedFormat) return true;
        root.ReportAt("formato", DiagnosticCodes.UnsupportedFormat,
            $"Formato {format} não é suportado por esta versão do Extra (ela lê o formato {SupportedFormat}). Atualize o Extra.");
        return false;
    }

    static void CheckPattern(string? value, Regex pattern, SectionReader reader, string key, string rule)
    {
        if (value is null || pattern.IsMatch(value)) return;
        reader.ReportAt(key, DiagnosticCodes.InvalidValue, $"\"{key}\" precisa ser {rule}.");
    }

    static Dictionary<string, TomlSection> CollectTables(TomlDocument document, ICollection<PackageDiagnostic> diagnostics) =>
        TomlFiles.CollectTables(document, FileName, TableNames, ArrayNames, diagnostics);

    static TomlSection? Required(Dictionary<string, TomlSection> tables, string name, ICollection<PackageDiagnostic> diagnostics) =>
        TomlFiles.Required(tables, name, FileName, diagnostics);

    static TomlSection? Optional(Dictionary<string, TomlSection> tables, string name) => TomlFiles.Optional(tables, name);

    static ModelSection? ReadModel(TomlSection? section, string packageDirectory, ICollection<PackageDiagnostic> diagnostics)
    {
        if (section is null) return null;
        var reader = new SectionReader(section, FileName, diagnostics);
        string? file = reader.String("arquivo", required: true);
        ModelFront? front = reader.Choice("frente", required: false, Fronts, ModelFront.PositiveZ);
        reader.ReportUnknownKeys();
        if (file is null || front is null || !CheckModelFile(file, packageDirectory, reader)) return null;
        return new ModelSection(file, front.Value);
    }

    static bool CheckModelFile(string file, string packageDirectory, SectionReader reader)
    {
        if (!file.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
        {
            reader.ReportAt("arquivo", DiagnosticCodes.InvalidValue, "O modelo precisa ser um arquivo .glb.");
            return false;
        }

        if (!IsInsideDirectory(file, packageDirectory))
        {
            reader.ReportAt("arquivo", DiagnosticCodes.UnsafePath,
                "O caminho do modelo precisa ser relativo e ficar dentro da pasta do pacote (sem \"..\" nem unidade).");
            return false;
        }

        if (File.Exists(Path.Combine(packageDirectory, file))) return true;
        reader.ReportAt("arquivo", DiagnosticCodes.FileNotFound, $"O modelo \"{file}\" não existe na pasta do pacote.");
        return false;
    }

    internal static bool IsInsideDirectory(string relativePath, string directory)
    {
        if (Path.IsPathRooted(relativePath)) return false;
        string root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string full = Path.GetFullPath(Path.Combine(root, relativePath));
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    static ChassisSection? ReadChassis(TomlSection? section, ICollection<PackageDiagnostic> diagnostics)
    {
        if (section is null) return null;
        var reader = new SectionReader(section, FileName, diagnostics);
        ChassisType? type = reader.Choice<ChassisType>("tipo", required: true, ChassisTypes);
        double? mass = reader.Number("massa_kg", required: true, min: 1000, max: 60000);
        Traction? traction = reader.Choice<Traction>("tracao", required: false, Tractions, Traction.Pusher);
        bool? directional = reader.Bool("direcional", required: false, fallback: true);
        reader.ReportUnknownKeys();
        bool isArticulated = type is ChassisType.Articulated or ChassisType.SuperArticulated or ChassisType.BiArticulated;
        if (type is not null && !isArticulated && section.Entries.Any(e => e.Key == "tracao"))
            reader.ReportAt("tracao", DiagnosticCodes.InvalidValue, "\"tracao\" só vale nos chassis articulado, superarticulado ou biarticulado.");
        if (type == ChassisType.BiArticulated && traction == Traction.Pusher && section.Entries.Any(e => e.Key == "tracao"))
            reader.ReportAt("tracao", DiagnosticCodes.NotSupported, "O biarticulado do jogo é puxador; tire \"tracao\" ou use \"puxador\".");
        if (type == ChassisType.SuperArticulated && traction == Traction.Puller && section.Entries.Any(e => e.Key == "tracao"))
            reader.ReportAt("tracao", DiagnosticCodes.NotSupported, "O superarticulado do jogo é empurrador (articulated_pusher_double); tire \"tracao\" ou use \"empurrador\".");
        if (type is not null && type is not (ChassisType.Rigid6x2 or ChassisType.Rigid8x2) && section.Entries.Any(e => e.Key == "direcional"))
            reader.ReportAt("direcional", DiagnosticCodes.InvalidValue, "\"direcional\" só vale no chassi trucado (6x2) ou trucado_duplo (8x2).");
        if (type is null || mass is null || traction is null || directional is null) return null;
        Traction effectiveTraction = type switch
        {
            ChassisType.BiArticulated => Traction.Puller,
            ChassisType.SuperArticulated => Traction.Pusher,
            _ => traction.Value,
        };
        return new ChassisSection(type.Value, mass.Value, effectiveTraction, directional.Value);
    }

    static WheelsSection? ReadWheels(TomlSection? section, ChassisSection? chassis, ICollection<PackageDiagnostic> diagnostics)
    {
        if (section is null) return null;
        var reader = new SectionReader(section, FileName, diagnostics);
        bool needsFront2 = chassis?.Type is ChassisType.TwinSteer6x2 or ChassisType.Rigid8x2;
        bool needsRear2 = chassis?.Type is ChassisType.Rigid6x2 or ChassisType.Rigid8x2;
        double? radius = reader.Number("raio_m", required: true, min: 0.2, max: 1.0);
        string? frontLeft = reader.String("dianteira_esquerda", required: true);
        string? frontRight = reader.String("dianteira_direita", required: true);
        string? front2Left = reader.String("dianteira_2_esquerda", required: needsFront2);
        string? front2Right = reader.String("dianteira_2_direita", required: needsFront2);
        string? rearLeft = reader.String("traseira_esquerda", required: true);
        string? rearRight = reader.String("traseira_direita", required: true);
        string? rear2Left = reader.String("traseira_2_esquerda", required: needsRear2);
        string? rear2Right = reader.String("traseira_2_direita", required: needsRear2);
        reader.ReportUnknownKeys();
        if (radius is null || frontLeft is null || frontRight is null || rearLeft is null || rearRight is null) return null;
        if (needsFront2 && (front2Left is null || front2Right is null)) return null;
        if (needsRear2 && (rear2Left is null || rear2Right is null)) return null;
        return new WheelsSection(radius.Value, frontLeft, frontRight, rearLeft, rearRight, front2Left, front2Right, rear2Left, rear2Right);
    }

    static SteeringWheelSection? ReadSteeringWheel(TomlSection section, ICollection<PackageDiagnostic> diagnostics)
    {
        var reader = new SectionReader(section, FileName, diagnostics);
        string? node = reader.String("no", required: true);
        double? turns = reader.Number("voltas", required: false, min: 0.5, max: 5, fallback: 2.5);
        reader.ReportUnknownKeys();
        return node is null || turns is null ? null : new SteeringWheelSection(node, turns.Value);
    }

    static SeatsSection? ReadSeats(TomlSection section, ICollection<PackageDiagnostic> diagnostics)
    {
        var reader = new SectionReader(section, FileName, diagnostics);
        string? prefix = reader.String("prefixo", required: true);
        reader.ReportUnknownKeys();
        return prefix is null ? null : new SeatsSection(prefix);
    }

    static DriverSeatSection? ReadDriverSeat(TomlSection section, ICollection<PackageDiagnostic> diagnostics)
    {
        var reader = new SectionReader(section, FileName, diagnostics);
        string? node = reader.String("no", required: true);
        reader.ReportUnknownKeys();
        return node is null ? null : new DriverSeatSection(node);
    }

    static SkinsSection? ReadSkins(TomlSection section, string packageDirectory, ICollection<PackageDiagnostic> diagnostics)
    {
        var reader = new SectionReader(section, FileName, diagnostics);
        string? folder = reader.String("pasta", required: false) ?? Rendering.SkinFile.DefaultFolder;
        reader.ReportUnknownKeys();
        string normalized = folder.Replace('\\', '/').Trim('/');
        if (normalized.Length == 0 || !IsInsideDirectory(normalized, packageDirectory))
        {
            reader.ReportAt("pasta", DiagnosticCodes.UnsafePath,
                "A pasta de skins precisa ser relativa e ficar dentro da pasta do pacote (ex.: \"skins\").");
            return null;
        }

        return new SkinsSection(normalized);
    }

    static CamerasSection? ReadCameras(TomlSection section, ICollection<PackageDiagnostic> diagnostics)
    {
        var reader = new SectionReader(section, FileName, diagnostics);
        string? driver = reader.String("motorista", required: false);
        string? passenger = reader.String("passageiro", required: false);
        string? left = reader.String("espelho_esquerdo", required: false);
        string? right = reader.String("espelho_direito", required: false);
        string? middle = reader.String("espelho_meio", required: false);
        reader.ReportUnknownKeys();
        return new CamerasSection(driver, passenger, left, right, middle);
    }

    static List<MonitorSection> ReadMonitors(TomlDocument document, IReadOnlyList<ValueDefinition> values, ICollection<PackageDiagnostic> diagnostics)
    {
        StateRegistry registry = StateRegistry.Create(values);
        var monitors = new List<MonitorSection>();
        foreach (TomlSection section in document.Sections.Where(s => s.Name == MonitorArrayName && s.IsArrayItem))
        {
            var reader = new SectionReader(section, FileName, diagnostics);
            string? screen = reader.String("tela", required: true);
            string? camera = reader.String("camera", required: true);
            string? when = reader.String("quando", required: false) ?? "jogo.eletrica";
            int? width = reader.Integer("largura_px", required: false, min: 64, max: 1024, fallback: 512);
            int? height = reader.Integer("altura_px", required: false, min: 64, max: 1024, fallback: 256);
            double? fov = reader.Number("fov", required: false, min: 20, max: 150, fallback: 90);
            double? hz = reader.Number("atualizar_hz", required: false, min: 1, max: 30, fallback: 15);
            bool? flip = reader.Bool("espelhar", required: false, fallback: false);
            reader.ReportUnknownKeys();
            if (screen is null || camera is null || width is null || height is null || fov is null || hz is null || flip is null) continue;

            if (State.Expressions.Expression.Compile(when, registry, out State.Expressions.ExpressionError? error) is null)
            {
                reader.ReportAt("quando", DiagnosticCodes.InvalidValue, $"Expressão inválida na coluna {error!.Column}: {error.Message}");
                continue;
            }

            monitors.Add(new MonitorSection(screen, camera, when, width.Value, height.Value, fov.Value, hz.Value, flip.Value));
        }

        return monitors;
    }

    static List<StandingAreaSection> ReadStandingAreas(TomlDocument document, IReadOnlyList<PartSection> parts, ICollection<PackageDiagnostic> diagnostics)
    {
        var areas = new List<StandingAreaSection>();
        foreach (TomlSection section in document.Sections.Where(s => s.Name == StandingAreaArrayName && s.IsArrayItem))
        {
            var reader = new SectionReader(section, FileName, diagnostics);
            string? node = reader.String("no", required: true);
            double? spacing = reader.Number("espacamento_m", required: false, min: 0.25, max: 2.0, fallback: 0.50);
            bool? beforeTurnstile = reader.Bool("antes_da_catraca", required: false, fallback: false);
            int? part = reader.Integer("parte", required: false, min: 0, max: 2, fallback: 0);
            reader.ReportUnknownKeys();
            if (part is { } partValue && partValue > parts.Count)
            {
                reader.ReportAt("parte", DiagnosticCodes.InvalidValue,
                    parts.Count == 0
                        ? "\"parte\" só pode ser maior que 0 em ônibus articulado com [[parte]]."
                        : $"\"parte\" precisa ficar entre 0 e {parts.Count}.");
            }

            if (node is null || spacing is null || beforeTurnstile is null || part is null || part.Value > parts.Count) continue;

            areas.Add(new StandingAreaSection(node, spacing.Value, beforeTurnstile.Value, part.Value));
        }

        return areas;
    }

    static SoundPackageSection? ReadSound(TomlSection section, string packageDirectory, ICollection<PackageDiagnostic> diagnostics)
    {
        var reader = new SectionReader(section, FileName, diagnostics);
        SoundMode? mode = reader.Choice("modo", required: true, SoundModes);
        string? classicFile = reader.String("arquivo", required: false);
        reader.ReportUnknownKeys();
        if (mode is null) return null;

        if (mode == SoundMode.Fmod)
        {
            if (classicFile is not null)
            {
                reader.ReportAt("arquivo", DiagnosticCodes.InvalidValue,
                    "\"arquivo\" só vale quando modo = \"classico\"; escolha bancos do FMOD ou som clássico, sem misturar os dois.");
                return null;
            }
            return new SoundPackageSection(SoundMode.Fmod);
        }

        if (classicFile is not null && !CheckClassicSoundFile(classicFile, packageDirectory, reader)) return null;
        return new SoundPackageSection(SoundMode.Classic, classicFile);
    }

    static bool CheckClassicSoundFile(string file, string packageDirectory, SectionReader reader)
    {
        if (!file.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
        {
            reader.ReportAt("arquivo", DiagnosticCodes.InvalidValue, "O arquivo de som clássico precisa ser um .txt (ex.: sounds1.txt).");
            return false;
        }

        if (!IsInsideDirectory(file, packageDirectory))
        {
            reader.ReportAt("arquivo", DiagnosticCodes.UnsafePath,
                "O caminho do som clássico precisa ser relativo e ficar dentro da pasta do pacote (sem \"..\" nem unidade).");
            return false;
        }

        if (File.Exists(Path.Combine(packageDirectory, file))) return true;
        reader.ReportAt("arquivo", DiagnosticCodes.FileNotFound, $"O arquivo de som clássico \"{file}\" não existe na pasta do pacote.");
        return false;
    }

    static List<DoorSection> ReadDoors(TomlDocument document, ICollection<PackageDiagnostic> diagnostics)
    {
        var doors = new List<DoorSection>();
        foreach (TomlSection section in document.Sections.Where(s => s.Name == DoorsArrayName && s.IsArrayItem))
        {
            var reader = new SectionReader(section, FileName, diagnostics);
            VehicleSide? side = reader.Choice<VehicleSide>("lado", required: true, Sides);
            IReadOnlyList<string>? leaves = reader.StringList("folhas", required: true, minCount: 1, maxCount: 2);
            DoorUse? use = reader.Choice<DoorUse>("uso", required: true, DoorUses);
            DoorAnimation? animation = reader.Choice("animacao", required: false, DoorAnimations, DoorAnimation.Rotate);
            double? angle1 = reader.Number("angulo_1", required: false, -180, 180, -90);
            double? angle2 = reader.Number("angulo_2", required: false, -180, 180, 90);
            double? slide1 = reader.Number("deslocamento_1", required: false, -3, 3, -0.65);
            double? slide2 = reader.Number("deslocamento_2", required: false, -3, 3, 0.65);
            double? time1 = reader.Number("tempo_1", required: false, 0.1, 10, 1.5);
            double? time2 = reader.Number("tempo_2", required: false, 0.1, 10, 0.8);
            reader.ReportUnknownKeys();
            if (side is null || leaves is null || use is null || animation is null
                || angle1 is null || angle2 is null || slide1 is null || slide2 is null || time1 is null || time2 is null) continue;

            if (doors.Count(d => d.Side == side) == MaxDoorsPerSide)
                reader.ReportAtSection(DiagnosticCodes.InvalidValue, $"O jogo aceita no máximo {MaxDoorsPerSide} portas por lado.");
            else
                doors.Add(new DoorSection(side.Value, leaves, use.Value, animation.Value, angle1.Value, angle2.Value, slide1.Value, slide2.Value, time1.Value, time2.Value));
        }

        return doors;
    }

    static List<PartSection> ReadParts(TomlDocument document, ChassisSection? chassis, ICollection<PackageDiagnostic> diagnostics)
    {
        var parts = new List<PartSection>();
        bool needsSecondAxle = chassis?.Type == ChassisType.SuperArticulated;
        List<TomlSection> sections = document.Sections.Where(s => s.Name == PartsArrayName && s.IsArrayItem).ToList();
        foreach (TomlSection section in sections)
        {
            var reader = new SectionReader(section, FileName, diagnostics);
            double? mass = reader.Number("massa_kg", required: true, min: 500, max: 40000);
            string? prefix = reader.String("prefixo", required: true);
            string? left = reader.String("roda_esquerda", required: true);
            string? right = reader.String("roda_direita", required: true);
            string? left2 = reader.String("roda_2_esquerda", required: needsSecondAxle);
            string? right2 = reader.String("roda_2_direita", required: needsSecondAxle);
            string? joint = reader.String("junta", required: true);
            reader.ReportUnknownKeys();
            if (mass is not null && prefix is not null && left is not null && right is not null && joint is not null
                && (!needsSecondAxle || (left2 is not null && right2 is not null)))
                parts.Add(new PartSection(mass.Value, prefix, left, right, joint, left2, right2));
        }

        int expected = chassis?.Type switch
        {
            ChassisType.Articulated or ChassisType.SuperArticulated => 1,
            ChassisType.BiArticulated => 2,
            _ => 0,
        };
        if (chassis is not null && sections.Count != expected)
            diagnostics.Add(new PackageDiagnostic(DiagnosticCodes.InvalidValue, DiagnosticSeverity.Error, FileName,
                sections.FirstOrDefault()?.Line ?? 0, sections.FirstOrDefault()?.Column ?? 0,
                $"O chassi \"{ChassisTypes.First(t => t.Value == chassis.Type).Key}\" precisa de {expected} [[parte]] (uma por parte depois da frente); há {sections.Count}."));
        return parts;
    }

    static IEnumerable<string> AllWheelNodes(WheelsSection? wheels, IEnumerable<PartSection> parts)
    {
        if (wheels is not null)
        {
            yield return wheels.FrontLeft;
            yield return wheels.FrontRight;
            yield return wheels.RearLeft;
            yield return wheels.RearRight;
            if (wheels.Front2Left is not null) yield return wheels.Front2Left;
            if (wheels.Front2Right is not null) yield return wheels.Front2Right;
            if (wheels.Rear2Left is not null) yield return wheels.Rear2Left;
            if (wheels.Rear2Right is not null) yield return wheels.Rear2Right;
        }

        foreach (PartSection part in parts)
        {
            yield return part.LeftWheel;
            yield return part.RightWheel;
            if (part.LeftWheel2 is not null) yield return part.LeftWheel2;
            if (part.RightWheel2 is not null) yield return part.RightWheel2;
        }
    }

    // Um nó só pode ser um botão ou uma animação, e nunca uma peça que o jogo já move (roda, volante, porta, junta).
    static void CheckInteractionNodes(List<Interaction.ButtonSection> buttons, List<Interaction.AnimationSection> animations,
        List<Screens.ScreenSection> screens, List<Interaction.LightSection> lights, List<MonitorSection> monitors,
        List<StandingAreaSection> standingAreas,
        WheelsSection? wheels, SteeringWheelSection? steering, List<DoorSection> doors, SeatsSection? seats, List<PartSection> parts,
        ICollection<PackageDiagnostic> diagnostics)
    {
        var taken = new HashSet<string>(AllWheelNodes(wheels, parts), StringComparer.Ordinal);
        if (steering is not null) taken.Add(steering.Node);
        taken.UnionWith(doors.SelectMany(d => d.Leaves));
        taken.UnionWith(parts.Select(p => p.Joint));

        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (string node in buttons.Select(b => b.Node).Concat(animations.Select(a => a.Node)).Concat(screens.Select(s => s.Node)).Concat(lights.Select(l => l.Node)).Concat(monitors.Select(m => m.ScreenNode)).Concat(standingAreas.Select(a => a.Node)))
        {
            if (taken.Contains(node))
                diagnostics.Add(NodeError($"O nó \"{node}\" já é uma peça do ônibus (roda, volante, porta ou junta); botão, animação, tela, monitor, luz e área em pé precisam de nó próprio."));
            else if (!used.Add(node))
                diagnostics.Add(NodeError($"O nó \"{node}\" aparece em mais de um [[botao]]/[[animar]]/[[tela]]/[[monitor]]/[[luz]]/[[area_em_pe]]."));
            else if (seats is not null && node.StartsWith(seats.Prefix, StringComparison.Ordinal))
                diagnostics.Add(NodeError($"O nó \"{node}\" começa com o prefixo dos bancos (\"{seats.Prefix}\") e viraria banco também."));
        }
    }

    static void CheckDuplicateNodes(WheelsSection? wheels, SteeringWheelSection? steering, List<DoorSection> doors,
        SeatsSection? seats, List<PartSection> parts, ICollection<PackageDiagnostic> diagnostics)
    {
        var nodes = new List<string>(AllWheelNodes(wheels, parts));
        foreach (PartSection part in parts) nodes.Add(part.Joint);
        if (steering is not null) nodes.Add(steering.Node);
        nodes.AddRange(doors.SelectMany(d => d.Leaves));

        foreach (string node in nodes.GroupBy(n => n).Where(g => g.Count() > 1).Select(g => g.Key))
            diagnostics.Add(NodeError($"O nó \"{node}\" foi usado em mais de um lugar (rodas, volante, portas)."));

        if (seats is null) return;
        foreach (string node in nodes.Distinct().Where(n => n.StartsWith(seats.Prefix, StringComparison.Ordinal)))
            diagnostics.Add(NodeError($"O nó \"{node}\" começa com o prefixo dos bancos (\"{seats.Prefix}\") e viraria banco também."));
    }

    static PackageDiagnostic NodeError(string message) =>
        new(DiagnosticCodes.DuplicateNode, DiagnosticSeverity.Error, FileName, 0, 0, message);
}
