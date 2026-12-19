using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using MelonLoader;
using MelonLoader.Utils;
using PBSLoaderCommonExtra.Core.Diagnostics;
using PBSLoaderCommonExtra.Core.Shell;
using PBSLoaderCommonExtra.Physics;
using PBSLoaderCommonExtra.Rendering;
using PBSLoaderCommonExtra.State;
using PBSLoaderCommonUtils;
using PBSLoaderCommonUtils.Entrada;
using PBSLoaderCommonUtils.Interface;
using PBSLoaderCommonUtils.Partida;
using PBSLoaderCommonUtils.Veiculos;
using UnityEngine;

[assembly: MelonInfo(typeof(PBSLoaderCommonExtra.PBSLoaderCommonExtraMod), "PBSLoaderCommonExtra", "0.1.5", "nzrn")]
[assembly: MelonGame(null, "Proton Bus Simulator")]
[assembly: MelonAdditionalDependencies("PBSLoaderCommonUtils", "PBSLoaderCommonInterface")]

namespace PBSLoaderCommonExtra;

/// <summary>
/// Fase Extra: gera a casca dos pacotes de ônibus Extra antes de o jogo listar os ônibus e, com um ônibus Extra em uso,
/// cuida dos materiais e do estado dele.
/// </summary>
public sealed class PBSLoaderCommonExtraMod : MelonMod
{
    const string ModName = "PBSLoaderCommonExtra";

    static string ReportPath => Path.Combine(MelonEnvironment.UserDataDirectory, ModName, "relatorio.txt");

    bool _enabled;
    bool _built;
    (DateTime WriteUtc, long Length) _loadedSourceGlbStamp;
    string? _loadedIniContent;
    ExtraBusRenderer? _busRenderer;
    ExtraBusState? _busState;
    ExtraPowertrain? _powertrain;
    ExtraSuspension? _suspension;
    ExtraSystemsState? _systemsState;
    Interaction.ExtraInteraction? _interaction;
    Interaction.SmoothGearLever? _gearLever;
    Screens.ExtraScreens? _screens;
#if FMOD
    Audio.ExtraAudio? _audio;
#endif

    /// <inheritdoc />
    public override void OnInitializeMelon()
    {
        _enabled = Sdk.Requer("2.2", ModName);
        if (!_enabled) return;
        var shaders = new ShaderLibrary(LoggerInstance);
        _busRenderer = new ExtraBusRenderer(shaders, LoggerInstance);
        _busState = new ExtraBusState(ModName, LoggerInstance);
        _powertrain = new ExtraPowertrain(LoggerInstance);
        _suspension = new ExtraSuspension(ModName, LoggerInstance, _powertrain);
        _systemsState = new ExtraSystemsState(_busState, _powertrain);
        _interaction = new Interaction.ExtraInteraction(LoggerInstance, _busState, shaders);
        _gearLever = new Interaction.SmoothGearLever(ModName, LoggerInstance);
        _powertrain.StartLock = _interaction.StartLockReason;
        _screens = new Screens.ExtraScreens(LoggerInstance, _busState);
        _interaction.ButtonEvent += _screens.OnButtonEvent;
        Sdk.VeiculoTrocou += OnVehicleChangedMod;
        Sdk.VeiculoTrocou += _busRenderer.OnVehicleChanged;
        Sdk.CenaCarregou += _ => _busRenderer.OnSceneChanged();
        Sdk.VeiculoTrocou += _busState.OnVehicleChanged;
        Sdk.VeiculoTrocou += _powertrain.OnVehicleChanged;
        Sdk.VeiculoTrocou += _suspension.OnVehicleChanged;
        Sdk.QuadroTardio += _busRenderer.Tick;
        Sdk.QuadroTardio += _busState.Tick;
        Sdk.Quadro += _powertrain.Tick;
        Sdk.Quadro += _suspension.Tick;
        Sdk.Quadro += _systemsState.Tick;
        Sdk.VeiculoTrocou += _interaction.OnVehicleChanged;
        Sdk.Quadro += _interaction.Tick;
        Sdk.VeiculoTrocou += _gearLever.OnVehicleChanged;
        Sdk.QuadroTardio += _gearLever.Tick;
        Sdk.VeiculoTrocou += _screens.OnVehicleChanged;
        Sdk.Quadro += _screens.Tick;
#if FMOD
        _audio = new Audio.ExtraAudio(LoggerInstance, _busState, _powertrain);
        _audio.Start();
        Sdk.VeiculoTrocou += _audio.OnVehicleChanged;
        Sdk.QuadroTardio += _audio.Tick;
        Ganchos.DepoisDoSomDoMotor += _audio.OnGameEngineSound;
#endif
        Atalhos.Registrar(ModName, "Recarregar", "Recarregar pacote Extra", "Ctrl+Alt+R", ReloadCurrentBus,
            "Recarrega modelo.glb, pacote.toml, fisica.toml, som.toml, skins e telas Lua sem fechar o jogo");
    }

    void OnVehicleChangedMod()
    {
        _loadedSourceGlbStamp = default;
        _loadedIniContent = null;
        if (!Veiculo.Existe || string.IsNullOrEmpty(Veiculo.Pasta)) return;
        string? packageDir = Path.GetDirectoryName(Veiculo.Pasta.TrimEnd('/', '\\'));
        if (string.IsNullOrEmpty(packageDir) || !File.Exists(Path.Combine(packageDir, "pacote.toml"))) return;
        _loadedSourceGlbStamp = ReadSourceModelStamp(packageDir);
        _loadedIniContent = ReadGeneratedIni(packageDir);
    }

    void ReloadCurrentBus()
    {
        if (_busState?.BusId is not { } id || string.IsNullOrEmpty(Veiculo.Pasta))
        {
            Avisos.Notificar(ModName, "reload", Gravidade.Aviso, "Fase Extra: hot-reload", "Nenhum ônibus Extra em uso no momento");
            return;
        }

        string? packageDir = Path.GetDirectoryName(Veiculo.Pasta.TrimEnd('/', '\\'));
        if (string.IsNullOrEmpty(packageDir)) return;

        var clock = System.Diagnostics.Stopwatch.StartNew();
        (DateTime WriteUtc, long Length) currentGlbStamp = ReadSourceModelStamp(packageDir);
        bool sourceGlbChanged = currentGlbStamp != _loadedSourceGlbStamp;

        PackageBuildResult build;
        try
        {
            build = PackageBuilder.Build(packageDir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LoggerInstance.Error($"{id}: erro ao reconstruir pacote no hot-reload: {e.Message}");
            Avisos.Notificar(ModName, "reload", Gravidade.Falha, "Fase Extra: erro ao recarregar", e.Message);
            return;
        }

        if (build.Status == BuildStatus.Failed)
        {
            string firstError = build.Diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error)?.Message
                ?? "Pacote inválido; veja o log.";
            foreach (PackageDiagnostic d in build.Diagnostics)
            {
                if (d.Severity == DiagnosticSeverity.Error) LoggerInstance.Error($"{id}: {d}");
                else LoggerInstance.Warning($"{id}: {d}");
            }
            Avisos.Notificar(ModName, "reload", Gravidade.Falha, "Fase Extra: erro no pacote", firstError);
            return;
        }

        string? currentIni = ReadGeneratedIni(packageDir);
        bool iniChanged = !string.Equals(currentIni, _loadedIniContent, StringComparison.Ordinal);

        if (sourceGlbChanged || iniChanged)
        {
            var loader = UnityEngine.Object.FindObjectOfType<Il2Cpp.CarregaBusNoInicio>();
            if (loader != null)
            {
                if (loader.tahRecarregando)
                {
                    Avisos.Notificar(ModName, "reload", Gravidade.Aviso, "Fase Extra: aguarde", "O modelo já está sendo recarregado...");
                    return;
                }

                _busState.Save();
                Salvos.GravarAgora();
                _loadedSourceGlbStamp = currentGlbStamp;
                _loadedIniContent = currentIni;
                clock.Stop();
                LoggerInstance.Msg($"{id}: modelo/casca reconstruído em {clock.ElapsedMilliseconds} ms; recarregando ônibus na cena");
                Avisos.Notificar(ModName, "reload", Gravidade.Info, "Fase Extra: recarregando modelo 3D",
                    $"{id} reconstruído em {clock.ElapsedMilliseconds} ms; recarregando ônibus...");
                loader.RecarregaBusaoAtualAgora(true);
                return;
            }

            LoggerInstance.Warning($"{id}: CarregaBusNoInicio não encontrado; aplicando apenas hot-reload de configuração");
        }

        if (!_busState.Reload(out string? error))
        {
            Avisos.Notificar(ModName, "reload", Gravidade.Falha, "Fase Extra: erro ao recarregar", error ?? "Veja o log");
            return;
        }

        _interaction?.OnVehicleChanged();
        _gearLever?.OnVehicleChanged();
        _screens?.Reload();
        _powertrain?.OnVehicleChanged();
        _suspension?.OnVehicleChanged();
#if FMOD
        _audio?.OnVehicleChanged();
#endif
        _busRenderer?.ReloadSkin();
        clock.Stop();
        LoggerInstance.Msg($"{id}: hot-reload concluído em {clock.ElapsedMilliseconds} ms");
        Avisos.Notificar(ModName, "reload", Gravidade.Info, "Fase Extra: pacote recarregado",
            $"{id} atualizado em {clock.ElapsedMilliseconds} ms (TOML, física, telas, som e skin)");
    }

    static (DateTime WriteUtc, long Length) ReadSourceModelStamp(string packageDir)
    {
        try
        {
            var read = Core.Manifest.PackageManifestReader.Read(packageDir);
            string file = read.Manifest?.Model.File ?? "modelo.glb";
            var info = new FileInfo(Path.Combine(packageDir, file));
            return info.Exists ? (info.LastWriteTimeUtc, info.Length) : default;
        }
        catch
        {
            return default;
        }
    }

    static string? ReadGeneratedIni(string packageDir)
    {
        try
        {
            var read = Core.Manifest.PackageManifestReader.Read(packageDir);
            string? id = read.Manifest?.Id;
            string? busesDir = Path.GetDirectoryName(packageDir);
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(busesDir)) return null;
            string iniPath = Path.Combine(busesDir, id + ShellGenerator.IniSuffix);
            return File.Exists(iniPath) ? File.ReadAllText(iniPath) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <inheritdoc />
    public override void OnLateInitializeMelon()
    {
        if (_busState is not null) _ = new StateInspector(ModName, _busState);
    }

    // A Utils escreve as gavetas pendentes ao fechar, mas só o que já foi gravado nelas; o estado desde a última
    // gravação periódica entra aqui.
    /// <inheritdoc />
    public override void OnGUI() => _interaction?.OnGUI();

    public override void OnApplicationQuit()
    {
#if FMOD
        _audio?.Stop();
#endif
        _busState?.Save();
        Salvos.GravarAgora();
    }

    // A lista de ônibus já está montada quando a tela de escolha carrega (visto no jogo), então a geração acontece uma
    // vez, assim que o jogo define a pasta de mods no menu. Gerar de novo com a lista montada poderia apagar a casca de
    // um ônibus já listado.
    /// <inheritdoc />
    public override void OnUpdate()
    {
        if (!_enabled || _built) return;
        string buses = Caminhos.ModsDeOnibus;
        if (string.IsNullOrEmpty(buses) || !Directory.Exists(buses)) return;

        _built = true;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            Report(PackageBuilder.BuildAll(buses), clock.ElapsedMilliseconds);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LoggerInstance.Error("não foi possível gerar os pacotes Extra: " + e.Message);
            Avisos.Notificar(ModName, "build", Gravidade.Falha, "Fase Extra: ônibus não gerados", "Pasta de ônibus inacessível; veja o log");
        }
    }

    void Report(IReadOnlyList<PackageBuildResult> results, long elapsedMs)
    {
        int failed = results.Count(r => r.Status == BuildStatus.Failed);
        LoggerInstance.Msg($"{results.Count} pacote(s): {results.Count(r => r.Status == BuildStatus.Built)} gerado(s), "
            + $"{results.Count(r => r.Status == BuildStatus.UpToDate)} atualizado(s), {failed} com erro, {elapsedMs} ms");

        var text = new StringBuilder();
        foreach (PackageBuildResult result in results)
        {
            string folder = Path.GetFileName(result.PackageDirectory);
            text.AppendLine($"[{result.Status}] {folder} ({result.Id ?? "sem id"})");
            foreach (PackageDiagnostic diagnostic in result.Diagnostics)
            {
                text.AppendLine("  " + diagnostic);
                if (diagnostic.Severity == DiagnosticSeverity.Error) LoggerInstance.Error($"{folder}: {diagnostic}");
                else LoggerInstance.Warning($"{folder}: {diagnostic}");
            }
        }

        WriteReport(text.ToString());
        if (failed > 0)
            Avisos.Notificar(ModName, "build", Gravidade.Falha, $"Fase Extra: {failed} ônibus com erro", "Detalhes em UserData/PBSLoaderCommonExtra/relatorio.txt");
    }

    void WriteReport(string text)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ReportPath)!);
            File.WriteAllText(ReportPath, text);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LoggerInstance.Warning("não foi possível gravar o relatório: " + e.Message);
        }
    }
}
