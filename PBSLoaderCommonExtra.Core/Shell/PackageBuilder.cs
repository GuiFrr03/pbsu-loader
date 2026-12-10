using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using PBSLoaderCommonExtra.Core.Audio;
using PBSLoaderCommonExtra.Core.Conversion;
using PBSLoaderCommonExtra.Core.Diagnostics;
using PBSLoaderCommonExtra.Core.Gltf;
using PBSLoaderCommonExtra.Core.Manifest;

namespace PBSLoaderCommonExtra.Core.Shell;

/// <summary>O que aconteceu com um pacote.</summary>
public enum BuildStatus
{
    /// <summary>A casca foi gerada agora.</summary>
    Built,

    /// <summary>Nada mudou desde a última geração.</summary>
    UpToDate,

    /// <summary>Erro: o pacote fica sem casca (a dele foi removida).</summary>
    Failed,
}

/// <summary>Resultado de um pacote.</summary>
/// <param name="PackageDirectory">Pasta do pacote.</param>
/// <param name="Id">Id do pacote, se o <c>pacote.toml</c> pôde ser lido.</param>
/// <param name="Status">O que aconteceu.</param>
/// <param name="Diagnostics">Erros e avisos.</param>
public sealed record PackageBuildResult(string PackageDirectory, string? Id, BuildStatus Status, IReadOnlyList<PackageDiagnostic> Diagnostics);

/// <summary>Registro do último build, em <c>_gerado/build.json</c>.</summary>
/// <param name="Id">Id do pacote.</param>
/// <param name="Fingerprint">Versão do Extra e revisão do gerador (<see cref="PackageBuilder.BuildFingerprint"/>).</param>
/// <param name="Inputs">Pasta, tamanho e data de modificação das entradas, para saber se algo mudou.</param>
/// <param name="BuiltAtUtc">Quando foi gerado.</param>
public sealed record BuildRecord(string Id, string Fingerprint, string Inputs, DateTime BuiltAtUtc);

/// <summary>
/// Gera a casca dos pacotes Extra na pasta <c>buses</c> do jogo. Tudo vai para uma pasta temporária e entra por
/// rename; em erro, a casca do pacote sai, para o jogo nunca listar um ônibus pela metade. Um <c>.ini</c> só é
/// apagado se for <c>*.extra.ini</c> e apontar para a pasta do próprio pacote.
/// </summary>
public static class PackageBuilder
{
    /// <summary>Nome do registro do build dentro de <c>_gerado/</c>.</summary>
    public const string RecordFile = "build.json";

    static readonly TimeSpan StaleTemporaryAge = TimeSpan.FromHours(1);
    static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Versão deste Extra.</summary>
    public static string ExtraVersion { get; } = typeof(PackageBuilder).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>
    /// Sobe a cada mudança no que a conversão ou a casca produzem, para cascas antigas serem refeitas sem trocar a
    /// versão. Não usa o identificador do módulo compilado: ele muda entre Debug e Release, e o jogo e o ExtraTool
    /// ficariam refazendo as cascas um do outro.
    /// </summary>
    public const int GeneratorRevision = 12;

    /// <summary>Versão do Extra e revisão do gerador, gravadas no registro do build.</summary>
    public static string BuildFingerprint { get; } = $"{ExtraVersion}+g{GeneratorRevision}";

    /// <summary>
    /// Gera todos os pacotes de <paramref name="busesDirectory"/>, recusa ids repetidos e remove cascas sem pacote.
    /// <paramref name="force"/> refaz mesmo os que parecem atualizados.
    /// </summary>
    public static IReadOnlyList<PackageBuildResult> BuildAll(string busesDirectory, bool force = false)
    {
        CleanStaleIniTemporaries(busesDirectory);
        List<PackageBuildResult> results = Directory.EnumerateDirectories(busesDirectory)
            .Where(d => File.Exists(Path.Combine(d, PackageManifestReader.FileName)))
            .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
            .Select(d => BuildIsolated(d, force))
            .ToList();

        results = RejectDuplicateIds(busesDirectory, results);
        RemoveOrphanShells(busesDirectory, results);
        return results;
    }

    static PackageBuildResult BuildIsolated(string packageDirectory, bool force)
    {
        try
        {
            return Build(packageDirectory, force);
        }
        catch (Exception e)
        {
            // Um pacote com problema inesperado não pode impedir os outros de entrar no jogo.
            return new PackageBuildResult(packageDirectory, null, BuildStatus.Failed, new[]
            {
                Error(DiagnosticCodes.WriteFailed, PackageManifestReader.FileName, $"Erro interno ao gerar a casca ({e.GetType().Name})."),
            });
        }
    }

    /// <summary>Lê o pacote e converte o modelo em memória, sem gravar nada; devolve as medidas ou null com erro.</summary>
    public static (PackageManifest? Manifest, ModelLayout? Layout, IReadOnlyList<PackageDiagnostic> Diagnostics) Validate(string packageDirectory)
    {
        ManifestReadResult manifestResult = PackageManifestReader.Read(packageDirectory);
        var diagnostics = new List<PackageDiagnostic>(manifestResult.Diagnostics);
        if (manifestResult.Manifest is not { } manifest) return (null, null, diagnostics);
        CheckSoundConfiguration(packageDirectory, manifest, diagnostics);
        ModelLayout? layout = ReadAndConvert(packageDirectory, manifest, diagnostics)?.Layout;
        if (diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error)) return (null, null, diagnostics);
        return (manifest, layout, diagnostics);
    }

    /// <summary>
    /// Gera um pacote só, como <see cref="BuildAll"/> faria com ele: recusa o id se outro pacote da mesma pasta
    /// <c>buses</c> também o usa, e erro inesperado vira diagnóstico.
    /// </summary>
    public static PackageBuildResult BuildSingle(string packageDirectory, bool force = false)
    {
        string fullPath = Path.GetFullPath(packageDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string? buses = Path.GetDirectoryName(fullPath);
        if (buses is null)
            return new PackageBuildResult(fullPath, null, BuildStatus.Failed,
                new[] { Error(DiagnosticCodes.WriteFailed, PackageManifestReader.FileName, "O pacote precisa estar dentro da pasta buses do jogo.") });

        string? id = PackageManifestReader.Read(fullPath).Manifest?.Id;
        bool duplicated = id is not null && Directory.EnumerateDirectories(buses)
            .Where(d => !string.Equals(Path.GetFullPath(d), fullPath, StringComparison.OrdinalIgnoreCase))
            .Any(d => File.Exists(Path.Combine(d, PackageManifestReader.FileName)) && PackageManifestReader.Read(d).Manifest?.Id == id);
        if (!duplicated) return BuildIsolated(fullPath, force);

        return new PackageBuildResult(fullPath, id, BuildStatus.Failed, new[]
        {
            Error(DiagnosticCodes.DuplicateId, PackageManifestReader.FileName, $"Outro pacote em buses/ também usa o id \"{id}\"; cada pacote precisa de um id próprio."),
        });
    }

    /// <summary>Gera a casca de um pacote; a pasta <c>buses</c> é a pasta-mãe dele.</summary>
    public static PackageBuildResult Build(string packageDirectory, bool force = false)
    {
        packageDirectory = Path.GetFullPath(packageDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var context = new PackageContext(packageDirectory);
        RestoreOrCleanGenerated(packageDirectory);
        BuildRecord? previous = ReadRecord(packageDirectory);

        ManifestReadResult manifestResult = PackageManifestReader.Read(packageDirectory);
        if (manifestResult.Manifest is not { } manifest)
            return context.Failed(previous?.Id, null, manifestResult.Diagnostics);

        var diagnostics = new List<PackageDiagnostic>(manifestResult.Diagnostics);
        CheckSoundConfiguration(packageDirectory, manifest, diagnostics);
        if (diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            return context.Failed(previous?.Id, manifest.Id, diagnostics);

        string? inputs = DescribeInputs(context, manifest, diagnostics);
        if (inputs is null) return context.Failed(previous?.Id, manifest.Id, diagnostics);
        if (!force && IsUpToDate(previous, manifest, inputs, context))
            return new PackageBuildResult(packageDirectory, manifest.Id, BuildStatus.UpToDate, diagnostics);

        if (ReadAndConvert(packageDirectory, manifest, diagnostics) is not { Succeeded: true } conversion)
            return context.Failed(previous?.Id, manifest.Id, diagnostics);

        string? classicSoundText = ReadClassicSound(packageDirectory, manifest, diagnostics);
        if (diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            return context.Failed(previous?.Id, manifest.Id, diagnostics);

        string? skinsFolder = ResolveSkinsFolder(packageDirectory, manifest);
        ShellFiles shell = ShellGenerator.Generate(manifest, conversion.Layout!, context.FolderName, conversion.Materials, classicSoundText, skinsFolder);
        var record = new BuildRecord(manifest.Id, BuildFingerprint, inputs, DateTime.UtcNow);
        if (WriteShell(context, shell, conversion.Glb!, record) is { } writeError)
        {
            diagnostics.Add(writeError);
            return context.Failed(previous?.Id, manifest.Id, diagnostics);
        }

        if (previous is not null && previous.Id != manifest.Id) context.DeleteOwnIni(previous.Id);
        return new PackageBuildResult(packageDirectory, manifest.Id, BuildStatus.Built, diagnostics);
    }

    static string? DescribeInputs(PackageContext context, PackageManifest manifest, ICollection<PackageDiagnostic> diagnostics)
    {
        try
        {
            var manifestFile = new FileInfo(Path.Combine(context.PackageDirectory, PackageManifestReader.FileName));
            var modelFile = new FileInfo(Path.Combine(context.PackageDirectory, manifest.Model.File));
            string classicPart = "";
            if (manifest.Sound is { Mode: SoundMode.Classic, ClassicFile: { } classicFile })
            {
                var soundFile = new FileInfo(Path.Combine(context.PackageDirectory, classicFile));
                classicPart = $"|{classicFile}:{soundFile.Length}:{soundFile.LastWriteTimeUtc.Ticks}";
            }

            string skinsPart = ResolveSkinsFolder(context.PackageDirectory, manifest) is { } sk ? $"|skins:{sk}" : "";
            return $"{context.FolderName}|{manifestFile.Length}:{manifestFile.LastWriteTimeUtc.Ticks}|"
                + $"{manifest.Model.File}:{modelFile.Length}:{modelFile.LastWriteTimeUtc.Ticks}{classicPart}{skinsPart}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            diagnostics.Add(Error(DiagnosticCodes.FileNotFound, manifest.Model.File, "Não foi possível ler o modelo ou os arquivos do pacote: " + Reason(e)));
            return null;
        }
    }

    static string? ResolveSkinsFolder(string packageDirectory, PackageManifest manifest)
    {
        string candidate = manifest.Skins?.Folder ?? Rendering.SkinFile.DefaultFolder;
        return Directory.Exists(Path.Combine(packageDirectory, candidate)) ? candidate : null;
    }

    static string? ReadClassicSound(string packageDirectory, PackageManifest manifest, ICollection<PackageDiagnostic> diagnostics)
    {
        if (manifest.Sound is not { Mode: SoundMode.Classic, ClassicFile: { } classicFile }) return null;
        string path = Path.Combine(packageDirectory, classicFile);
        try
        {
            if (new FileInfo(path).Length > ClassicSoundRewriter.MaxFileBytes)
            {
                diagnostics.Add(Error(DiagnosticCodes.FileTooLarge, classicFile, "O arquivo de som clássico passa de 10 MB."));
                return null;
            }
            string raw = ClassicSoundRewriter.ReadText(path);
            return ClassicSoundRewriter.RewriteForGeneratedFolder(raw, packageDirectory, classicFile);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            diagnostics.Add(Error(DiagnosticCodes.FileNotFound, classicFile, "Não foi possível ler o arquivo de som clássico: " + Reason(e)));
            return null;
        }
    }

    static void CheckSoundConfiguration(string packageDirectory, PackageManifest manifest, ICollection<PackageDiagnostic> diagnostics)
    {
        if (manifest.Sound is not { } sound) return;

        if (sound.Mode == SoundMode.Fmod)
        {
            SoundReadResult read = SoundManifestReader.Read(packageDirectory, manifest.Values);
            foreach (PackageDiagnostic diagnostic in read.Diagnostics) diagnostics.Add(diagnostic);
            if (read.Missing)
            {
                diagnostics.Add(new PackageDiagnostic(DiagnosticCodes.FileNotFound, DiagnosticSeverity.Warning,
                    PackageManifestReader.FileName, 0, 0,
                    $"O pacote escolheu [som] modo = \"fmod\", mas não há {SoundManifestReader.FileName} nem .bank em {SoundManifestReader.BankFolder}/."));
            }
            else if (read.Manifest is { HasMasterBank: false })
            {
                diagnostics.Add(new PackageDiagnostic(DiagnosticCodes.FileNotFound, DiagnosticSeverity.Warning,
                    SoundManifestReader.BankFolder, 0, 0,
                    $"Falta o Master.bank em {SoundManifestReader.BankFolder}/; sem ele o FMOD carrega os bancos, mas nenhum evento toca."));
            }
            return;
        }

        bool hasFmodFiles = File.Exists(Path.Combine(packageDirectory, SoundManifestReader.FileName))
            || SoundManifestReader.DiscoverBanks(packageDirectory).Count > 0;
        if (hasFmodFiles)
        {
            diagnostics.Add(new PackageDiagnostic(DiagnosticCodes.InvalidValue, DiagnosticSeverity.Warning,
                PackageManifestReader.FileName, 0, 0,
                "O pacote está em modo de som clássico; som.toml e bancos em som/ serão ignorados (o Extra não mistura FMOD com som clássico)."));
        }
    }

    static bool IsUpToDate(BuildRecord? previous, PackageManifest manifest, string inputs, PackageContext context) =>
        previous is not null && previous.Id == manifest.Id && previous.Fingerprint == BuildFingerprint && previous.Inputs == inputs
        && File.Exists(context.IniPath(manifest.Id))
        && File.Exists(Path.Combine(context.GeneratedDirectory, ShellGenerator.ModelFile))
        && (manifest.StandingAreas is not { Count: > 0 }
            || File.Exists(Path.Combine(context.GeneratedDirectory, ShellGenerator.StandingAreasFile)))
        && (manifest.Sound is not { Mode: SoundMode.Classic, ClassicFile: not null }
            || File.Exists(Path.Combine(context.GeneratedDirectory, ClassicSoundRewriter.GeneratedFileName)));

    static ConversionResult? ReadAndConvert(string packageDirectory, PackageManifest manifest, List<PackageDiagnostic> diagnostics)
    {
        if (ReadModel(packageDirectory, manifest, diagnostics) is not { } glb) return null;
        ConversionResult conversion = ModelConverter.Convert(manifest, glb);
        diagnostics.AddRange(conversion.Diagnostics);
        return conversion;
    }

    static byte[]? ReadModel(string packageDirectory, PackageManifest manifest, ICollection<PackageDiagnostic> diagnostics)
    {
        string path = Path.Combine(packageDirectory, manifest.Model.File);
        try
        {
            if (new FileInfo(path).Length <= GlbContainer.MaxFileBytes) return File.ReadAllBytes(path);
            diagnostics.Add(Error(DiagnosticCodes.FileTooLarge, manifest.Model.File, "O modelo passa de 1 GB."));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            diagnostics.Add(Error(DiagnosticCodes.FileNotFound, manifest.Model.File, "Não foi possível ler o modelo: " + Reason(e)));
        }

        return null;
    }

    static PackageDiagnostic? WriteShell(PackageContext context, ShellFiles shell, byte[] glb, BuildRecord record)
    {
        string token = Guid.NewGuid().ToString("N");
        string generated = context.GeneratedDirectory;
        string staging = generated + ".tmp-" + token;
        string retired = generated + ".old-" + token;
        string ini = Path.Combine(context.BusesDirectory, shell.IniFileName);
        string iniStaging = ini + ".tmp-" + token;
        try
        {
            Directory.CreateDirectory(staging);
            File.WriteAllBytes(Path.Combine(staging, ShellGenerator.ModelFile), glb);
            foreach ((string name, string text) in shell.GeneratedFiles) File.WriteAllText(Path.Combine(staging, name), text, Utf8NoBom);
            File.WriteAllText(Path.Combine(staging, RecordFile), JsonSerializer.Serialize(record), Utf8NoBom);
            File.WriteAllText(iniStaging, shell.IniText, Utf8NoBom);

            if (Directory.Exists(generated)) Directory.Move(generated, retired);
            Directory.Move(staging, generated);
            File.Move(iniStaging, ini, overwrite: true);
            TryDeleteDirectory(retired);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            TryDeleteDirectory(staging);
            TryDeleteFile(iniStaging);
            if (!Directory.Exists(generated) && Directory.Exists(retired)) TryMoveDirectory(retired, generated);
            return Error(DiagnosticCodes.WriteFailed, ShellGenerator.GeneratedFolder, "Não foi possível gravar a casca: " + Reason(e));
        }
    }

    /// <summary>
    /// Sobras de um build que caiu no meio: se <c>_gerado</c> sumiu entre os dois renames, a cópia antiga volta para o
    /// lugar (o <c>.ini</c> ainda aponta para ela); o resto é apagado.
    /// </summary>
    static void RestoreOrCleanGenerated(string packageDirectory)
    {
        string generated = Path.Combine(packageDirectory, ShellGenerator.GeneratedFolder);
        List<string> leftovers = Directory.EnumerateDirectories(packageDirectory)
            .Where(d => IsTemporaryName(Path.GetFileName(d)))
            .OrderByDescending(Directory.GetLastWriteTimeUtc)
            .ToList();

        string? retired = leftovers.FirstOrDefault(d => Path.GetFileName(d).StartsWith(ShellGenerator.GeneratedFolder + ".old-", StringComparison.Ordinal));
        if (!Directory.Exists(generated) && retired is not null) TryMoveDirectory(retired, generated);
        foreach (string folder in leftovers.Where(Directory.Exists)) TryDeleteDirectory(folder);
    }

    static bool IsTemporaryName(string name) =>
        name.StartsWith(ShellGenerator.GeneratedFolder + ".tmp-", StringComparison.Ordinal)
        || name.StartsWith(ShellGenerator.GeneratedFolder + ".old-", StringComparison.Ordinal);

    static void CleanStaleIniTemporaries(string busesDirectory)
    {
        DateTime limit = DateTime.UtcNow - StaleTemporaryAge;
        foreach (string file in Directory.EnumerateFiles(busesDirectory))
        {
            if (Path.GetFileName(file).Contains(ShellGenerator.IniSuffix + ".tmp-", StringComparison.OrdinalIgnoreCase)
                && File.GetLastWriteTimeUtc(file) < limit)
                TryDeleteFile(file);
        }
    }

    static List<PackageBuildResult> RejectDuplicateIds(string busesDirectory, List<PackageBuildResult> results)
    {
        HashSet<string> duplicated = results.Where(r => r.Id is not null).GroupBy(r => r.Id!).Where(g => g.Count() > 1)
            .Select(g => g.Key).ToHashSet();
        foreach (string id in duplicated) TryDeleteFile(Path.Combine(busesDirectory, id + ShellGenerator.IniSuffix));

        return results.Select(r => r.Id is null || !duplicated.Contains(r.Id) ? r : r with
        {
            Status = BuildStatus.Failed,
            Diagnostics = r.Diagnostics.Append(Error(DiagnosticCodes.DuplicateId, PackageManifestReader.FileName,
                $"Outro pacote em buses/ também usa o id \"{r.Id}\"; cada pacote precisa de um id próprio.")).ToList(),
        }).ToList();
    }

    static void RemoveOrphanShells(string busesDirectory, List<PackageBuildResult> results)
    {
        HashSet<string> alive = results.Where(r => r.Status != BuildStatus.Failed).Select(r => r.Id + ShellGenerator.IniSuffix)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string ini in Directory.EnumerateFiles(busesDirectory))
        {
            string name = Path.GetFileName(ini);
            if (name.EndsWith(ShellGenerator.IniSuffix, StringComparison.OrdinalIgnoreCase) && !alive.Contains(name)) TryDeleteFile(ini);
        }
    }

    static BuildRecord? ReadRecord(string packageDirectory)
    {
        try
        {
            string path = Path.Combine(packageDirectory, ShellGenerator.GeneratedFolder, RecordFile);
            return File.Exists(path) ? JsonSerializer.Deserialize<BuildRecord>(File.ReadAllText(path)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    sealed class PackageContext
    {
        public PackageContext(string packageDirectory)
        {
            PackageDirectory = packageDirectory;
            BusesDirectory = Path.GetDirectoryName(packageDirectory)!;
            FolderName = Path.GetFileName(packageDirectory);
            GeneratedDirectory = Path.Combine(packageDirectory, ShellGenerator.GeneratedFolder);
        }

        public string PackageDirectory { get; }
        public string BusesDirectory { get; }
        public string FolderName { get; }
        public string GeneratedDirectory { get; }

        public string IniPath(string id) => Path.Combine(BusesDirectory, id + ShellGenerator.IniSuffix);

        public PackageBuildResult Failed(string? previousId, string? id, IReadOnlyList<PackageDiagnostic> diagnostics)
        {
            if (previousId is not null) DeleteOwnIni(previousId);
            if (id is not null) DeleteOwnIni(id);
            return new PackageBuildResult(PackageDirectory, id, BuildStatus.Failed, diagnostics);
        }

        /// <summary>Apaga o <c>.ini</c> do id só se ele for válido e o arquivo apontar para a pasta deste pacote.</summary>
        public void DeleteOwnIni(string id)
        {
            if (!PackageManifestReader.IsValidId(id)) return;
            string path = IniPath(id);
            try
            {
                string ownLine = $"baseDir={FolderName}/{ShellGenerator.GeneratedFolder}";
                if (File.Exists(path) && File.ReadLines(path).Any(line => line.Trim() == ownLine)) File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    static void TryDeleteFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static void TryMoveDirectory(string from, string to)
    {
        try { Directory.Move(from, to); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static string Reason(Exception e) =>
        e is UnauthorizedAccessException ? "sem permissão de escrita ou leitura." : "disco cheio, arquivo em uso ou caminho indisponível.";

    static PackageDiagnostic Error(string code, string file, string message) => new(code, DiagnosticSeverity.Error, file, 0, 0, message);
}
