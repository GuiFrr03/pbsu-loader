using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Il2CppMep;
using MelonLoader;
using MelonLoader.Utils;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using PBSLoaderCommonUtils;
using PBSLoaderCommonUtils.Partida;
using PBSLoaderCommonUtils.Veiculos;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Export
{
    /// <summary>
    /// Exportação em lote pedida pelo dono do servidor (<c>--pbsloadercommonmultiplayer-exportar=&lt;pasta preparada&gt;</c>):
    /// com o jogador já dirigindo, carrega pelo próprio jogo cada ônibus do catálogo que ainda não tem pacote bruto, exporta e
    /// destrói, um por vez. No fim grava o relatório e fecha o jogo; a sessão não serve para jogar.
    /// </summary>
    internal sealed class VisualExportRun
    {
        // Relógio real, não Time.time: o carregamento do jogo prende a thread principal e o Time.time anda no máximo
        // maximumDeltaTime por quadro, então um prazo medido nele estoura muito depois do que diz.
        const float SettleBeforeStartSeconds = 3f;
        // A primeira carga da sessão levou 210 s no teste (GRT3D, disco frio); as seguintes, de 3 a 35 s.
        const float LoadTimeoutSeconds = 600f;
        const float SettleAfterLoadSeconds = 1f;

        enum Stage { WaitingForDrive, Starting, Loading, Settling, Cleaning, Done }

        sealed record Job(CatalogVehicle Vehicle, string RawFolder, string IniPath);

        readonly string _preparedFolder;
        readonly string _reportPath;
        readonly Queue<Job> _jobs = new();
        readonly HashSet<IntPtr> _playerAssets = new();
        Stage _stage;
        readonly Stopwatch _stageClock = new();
        Job? _current;
        GameObject? _loaderObject;
        Il2Cpp.CarregaModBusV1? _loader;
        GameObject? _puppet;
        IntPtr _playerControls;
        int _exported, _failed, _skipped;

        internal VisualExportRun(string preparedFolder)
        {
            _preparedFolder = Path.GetFullPath(preparedFolder);
            string folder = Path.Combine(MelonEnvironment.UserDataDirectory, PBSLoaderCommonMultiplayerMod.ModName);
            Directory.CreateDirectory(folder);
            _reportPath = Path.Combine(folder, "exportacao.txt");
            File.WriteAllText(_reportPath, "");
            Log($"exportação de pacotes de visualização para \"{_preparedFolder}\"; esperando o jogador dirigir");
        }

        public void Tick()
        {
            try
            {
                Step();
            }
            catch (Exception e)
            {
                // Um ônibus que quebra a exportação não pode parar o lote: registra, limpa e segue para o próximo.
                Log($"ERRO em {_current?.Vehicle.Id ?? "(planejamento)"}: {e}");
                if (_current != null)
                {
                    _failed++;
                    _current = null;
                    Enter(Stage.Cleaning);
                    CleanUpPuppet();
                }
                else if (_stage == Stage.WaitingForDrive) Finish();
            }
        }

        void Step()
        {
            double elapsed = _stageClock.Elapsed.TotalSeconds;
            switch (_stage)
            {
                case Stage.WaitingForDrive:
                    if (Sdk.Fase != Fase.Dirigindo || !Veiculo.Existe) return;
                    if (!_stageClock.IsRunning) _stageClock.Start();
                    else if (elapsed > SettleBeforeStartSeconds) Plan();
                    break;
                case Stage.Starting:
                    StartNext();
                    break;
                case Stage.Loading:
                    WaitForLoad(elapsed);
                    break;
                case Stage.Settling:
                    if (elapsed > SettleAfterLoadSeconds) CaptureCurrent();
                    break;
                case Stage.Cleaning:
                    _current = null;
                    Enter(Stage.Starting);
                    RestoreSingletons();
                    Log("  memória do processo: " + ProcessMegabytes());
                    break;
            }
        }

        void Enter(Stage stage)
        {
            _stage = stage;
            _stageClock.Restart();
        }

        void Plan()
        {
            string catalogPath = Path.Combine(_preparedFolder, CatalogJson.FileName);
            ContentCatalog catalog;
            try
            {
                if (new FileInfo(catalogPath).Length > CatalogJson.MaxBytes) throw new ContentRejectedException("catálogo grande demais");
                catalog = CatalogJson.Read(File.ReadAllBytes(catalogPath));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ContentRejectedException)
            {
                Log($"catálogo ilegível em \"{catalogPath}\": {e.Message}. Rode o preparar do servidor antes.");
                Finish();
                return;
            }

            string busesRoot = Caminhos.ModsDeOnibus;
            foreach (CatalogVehicle vehicle in catalog.Vehicles)
            {
                string raw;
                try
                {
                    raw = VisualPackageFiles.RawFolder(_preparedFolder, vehicle.ManifestSha256, vehicle.Id);
                }
                catch (ContentRejectedException e)
                {
                    _failed++;
                    Log($"{vehicle.Id}: pasta de exportação recusada ({e.Message})");
                    continue;
                }
                string ini = Path.Combine(busesRoot, vehicle.Id);
                if (File.Exists(Path.Combine(raw, VisualPackageFiles.Description)))
                {
                    _skipped++;
                    Log($"{vehicle.Id}: já exportado (apague \"{raw}\" para exportar de novo)");
                }
                else if (!File.Exists(ini))
                {
                    _failed++;
                    Log($"{vehicle.Id}: não está na pasta de ônibus do jogo (\"{busesRoot}\")");
                }
                else _jobs.Enqueue(new Job(vehicle, raw, ini));
            }
            Log($"{_jobs.Count} para exportar, {_skipped} já exportados, {_failed} recusados ou fora do jogo");

            _playerControls = MEPControlesBus.instance != null ? MEPControlesBus.instance.Pointer : IntPtr.Zero;
            if (Veiculo.Raiz != null) _playerAssets.UnionWith(AssetsOf(Veiculo.Raiz.gameObject).Select(a => a.Pointer));
            Enter(Stage.Starting);
        }

        void StartNext()
        {
            if (!_jobs.TryDequeue(out Job? job))
            {
                Finish();
                return;
            }
            _current = job;
            Log($"{job.Vehicle.Id}: carregando");
            _loaderObject = new GameObject("PBSLoaderCommonMultiplayer_Exportacao");
            _loader = _loaderObject.AddComponent<Il2Cpp.CarregaModBusV1>();
            _loader.StartCoroutine(_loader.LoadBusModV1(job.Vehicle.Id, ""));
            Enter(Stage.Loading);
        }

        void WaitForLoad(double elapsed)
        {
            GameObject? ready = _loader != null ? _loader.busPronto : null;
            if (ready == null)
            {
                if (elapsed <= LoadTimeoutSeconds) return;
                _failed++;
                Log($"{_current!.Vehicle.Id}: o jogo não terminou de carregar em {LoadTimeoutSeconds:0} s");
                CleanUpPuppet();
                Enter(Stage.Cleaning);
                return;
            }
            Log($"{_current!.Vehicle.Id}: carregado em {elapsed:0.0} s");
            _puppet = ready.transform.root.gameObject;
            RestoreSingletons();
            PuppetRig.Neutralize(_puppet);
            int joints = PuppetRig.StraightenSections(_puppet);
            if (joints > 0) Log($"  {joints} juntas de seção endireitadas");
            PuppetRig.PlaceNearCamera(_puppet);
            Enter(Stage.Settling);
        }

        void CaptureCurrent()
        {
            Job job = _current!;
            var watch = Stopwatch.StartNew();
            ClassicModIni ini = ClassicModIni.Load(job.IniPath);
            string busesRoot = Caminhos.ModsDeOnibus;
            var litPaths = new Dictionary<string, string?>(StringComparer.Ordinal);
            string? LitTexturePath(string mark)
            {
                if (!litPaths.TryGetValue(mark, out string? path)) litPaths[mark] = path = ClassicBusLights.LitTexturePath(busesRoot, ini, mark);
                return path;
            }

            using (var export = new RawVisualExport(job.RawFolder))
            {
                (VisualPackage package, CaptureStats s) = BusCapture.Capture(_puppet!, export, LitTexturePath);
                _exported++;
                Log($"{job.Vehicle.Id}: exportado em {watch.Elapsed.TotalSeconds:0.0} s para \"{job.RawFolder}\"");
                Log($"  {s.Sections} seções, {s.Parts} peças ({s.LightParts} de luz), {s.Meshes} malhas, "
                    + $"{package.Meshes.Sum(m => (long)m.Triangles)} triângulos, {package.Materials.Count} materiais");
                Log($"  {s.Textures} texturas + {s.LitTextures} acesas ({s.SkippedLitTextures} acesas não achadas), {s.TextureBytes / 1048576.0:0.0} MB em DXT");
                Log($"  pulados: {s.SkippedInactive} inativos, {s.SkippedUnreadableMesh} malhas ilegíveis, {s.SkippedOverlays} do jogo, "
                    + $"{s.SkippedForeignPasses} passadas de outros mods; {s.Skinned} skinned congelados");
            }
            Enter(Stage.Cleaning);
            CleanUpPuppet();
        }

        // Malhas e texturas criadas pelo carregamento não somem com o GameObject e se acumulariam ao longo do lote; o
        // UnloadUnusedAssets não serve porque apaga o material dos vidros do jogador (ADR-MP0). Só sai o que foi criado em
        // tempo de execução (id negativo) e não é usado pelo ônibus do jogador. Materiais ficam: podem ser do jogo.
        void CleanUpPuppet()
        {
            GameObject? puppet = _puppet, loaderObject = _loaderObject;
            _puppet = null;
            _loaderObject = null;
            _loader = null;
            int released = 0;
            if (puppet != null)
            {
                foreach (UnityEngine.Object asset in AssetsOf(puppet).Where(a => a.TryCast<Material>() == null))
                {
                    if (asset.GetInstanceID() >= 0 || _playerAssets.Contains(asset.Pointer)) continue;
                    UnityEngine.Object.Destroy(asset);
                    released++;
                }
                UnityEngine.Object.Destroy(puppet);
            }
            if (loaderObject != null) UnityEngine.Object.Destroy(loaderObject);
            if (released > 0) Log($"  {released} malhas e texturas liberadas");
        }

        static IEnumerable<UnityEngine.Object> AssetsOf(GameObject root)
        {
            var seen = new HashSet<IntPtr>();
            foreach (MeshFilter filter in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.sharedMesh != null && seen.Add(filter.sharedMesh.Pointer)) yield return filter.sharedMesh;
            }
            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                SkinnedMeshRenderer? skinned = renderer.TryCast<SkinnedMeshRenderer>();
                if (skinned != null && skinned.sharedMesh != null && seen.Add(skinned.sharedMesh.Pointer)) yield return skinned.sharedMesh;
                foreach (Material? material in renderer.sharedMaterials)
                {
                    if (material == null || !seen.Add(material.Pointer)) continue;
                    yield return material;
                    foreach (string property in material.GetTexturePropertyNames())
                    {
                        Texture? texture = material.GetTexture(property);
                        if (texture != null && seen.Add(texture.Pointer)) yield return texture;
                    }
                }
            }
        }

        // Carregar outro ônibus troca o MEPControlesBus.instance para o dele; o resto do jogo e os mods leem o do jogador.
        void RestoreSingletons()
        {
            if (_playerControls == IntPtr.Zero || (MEPControlesBus.instance != null && MEPControlesBus.instance.Pointer == _playerControls)) return;
            MEPControlesBus? original = UnityEngine.Object.FindObjectsOfType<MEPControlesBus>().FirstOrDefault(c => c.Pointer == _playerControls);
            if (original != null) MEPControlesBus.instance = original;
        }

        void Finish()
        {
            if (_stage == Stage.Done) return;
            _stage = Stage.Done;
            Log($"fim: {_exported} exportados, {_skipped} já estavam, {_failed} com falha. Rode o preparar do servidor de novo.");
            MelonLogger.Msg($"[{PBSLoaderCommonMultiplayerMod.ModName}] relatório em {_reportPath}");
            Application.Quit();
        }

        void Log(string line)
        {
            MelonLogger.Msg($"[{PBSLoaderCommonMultiplayerMod.ModName}] {line}");
            try
            {
                File.AppendAllText(_reportPath, $"[{DateTime.Now:HH:mm:ss}] {line}{Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // O relatório em arquivo é cópia do log do MelonLoader; perder uma linha não pode parar o lote.
            }
        }

        static string ProcessMegabytes()
        {
            using Process process = Process.GetCurrentProcess();
            return $"{process.WorkingSet64 / 1048576.0:0} MB";
        }
    }
}
