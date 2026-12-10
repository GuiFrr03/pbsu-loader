using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using PBSLoaderCommonExtra.Core.Diagnostics;
using PBSLoaderCommonExtra.Core.Gltf;
using PBSLoaderCommonExtra.Core.Interaction;
using PBSLoaderCommonExtra.Core.Manifest;
using PBSLoaderCommonExtra.Core.Rendering;
using PBSLoaderCommonExtra.Core.Text;

namespace PBSLoaderCommonExtra.Core.Conversion;

/// <summary>Resultado da conversão do modelo.</summary>
/// <param name="Glb">GLB pronto para o jogo, ou null se houve erro.</param>
/// <param name="Layout">Posições medidas no modelo convertido, ou null se houve erro.</param>
/// <param name="Diagnostics">Problemas encontrados.</param>
/// <param name="Materials">Shader do Extra para cada material, pelo que o glTF declara.</param>
public sealed record ConversionResult(byte[]? Glb, ModelLayout? Layout, IReadOnlyList<PackageDiagnostic> Diagnostics,
    IReadOnlyList<MaterialPlan>? Materials = null)
{
    /// <summary>A conversão terminou sem erro.</summary>
    public bool Succeeded => Glb is not null;
}

/// <summary>
/// Converte o GLB exportado pelo criador no GLB que o jogo carrega: gira para a frente ficar onde o jogo espera,
/// renomeia os nós do <c>pacote.toml</c> para as marcas do jogo e mede as posições que vão para a casca.
/// </summary>
public static class ModelConverter
{
    // O Piglet do jogo nega o Z do glTF (medido na E0), então um modelo com a frente em +Z chegaria de ré; meia volta
    // em Y nos nós do topo deixa a frente em +Z no jogo sem trocar esquerda e direita.
    static readonly Quaternion HalfTurnY = new(0, 1, 0, 0);

    static readonly string[] UnsupportedExtensions = { "KHR_draco_mesh_compression", "EXT_meshopt_compression", "KHR_texture_basisu" };

    sealed record Rename(int Node, string GameName, string SourceName);

    sealed record PartNodes(int Joint, string JointName, HashSet<int> Nodes);

    /// <summary>Converte <paramref name="glb"/> segundo <paramref name="manifest"/>.</summary>
    public static ConversionResult Convert(PackageManifest manifest, byte[] glb)
    {
        var diagnostics = new List<PackageDiagnostic>();
        string file = manifest.Model.File;
        GlbContainer? container = GlbContainer.Read(glb, file, diagnostics);
        if (container is null) return Fail(diagnostics);

        GltfDocument? document = GltfDocument.Open(container, out string? structureError);
        string? error = structureError ?? CheckFeatures(container.Json);
        if (document is null || error is not null) return Fail(diagnostics, InvalidModel(file, error!));

        List<Rename> renames = ResolveRenames(manifest, document, diagnostics);
        List<PartNodes> parts = ResolveParts(manifest, document, renames, diagnostics);
        if (diagnostics.Any(IsError)) return Fail(diagnostics);

        if (manifest.Model.Front == ModelFront.PositiveZ && TurnHalfAroundY(document) is { } animationError)
            return Fail(diagnostics, InvalidModel(file, animationError));

        if (BakeArticulationMeshes(document) is { } bakeError)
            return Fail(diagnostics, InvalidModel(file, bakeError));

        ModelLayout? layout = MeasureLayout(manifest, document, renames, parts, diagnostics);
        if (layout is null) return Fail(diagnostics);

        if (NormalizeSteeringWheel(document, renames) is { } steeringError)
            return Fail(diagnostics, InvalidModel(file, steeringError));

        foreach (Rename rename in renames) document.RenameNode(rename.Node, rename.GameName);
        MarkParts(document, manifest, renames, parts);
        if (layout.StandingAreas is { Count: > 0 })
            layout = FinalizeStandingAreas(document, manifest, layout);
        CompleteEmissiveTextures(container.Json);
        StripPunctualLights(container.Json);
        StripGltfCameras(container.Json);
        return new ConversionResult(container.Write(), layout, diagnostics, MaterialPlanner.Plan(container.Json));
    }

    // O Blender exporta nós Camera com a propriedade glTF "camera"; removemos do GLB convertido para o Piglet manter
    // só o Transform (posição/orientação exatas) sem criar uma Unity Camera ativa que sequestre a tela do jogo.
    static void StripGltfCameras(JsonObject json)
    {
        json.Remove("cameras");
        if (json["nodes"] is JsonArray nodes)
            foreach (JsonObject node in nodes.OfType<JsonObject>()) node.Remove("camera");
    }

    // O Blender exporta os nós de Light com KHR_lights_punctual; removemos a extensão do GLB convertido para o Piglet
    // manter só o Transform do nó (posição/rotação exatas) sem criar luzes duplicadas fora do controle do Extra.
    static void StripPunctualLights(JsonObject json)
    {
        const string ext = "KHR_lights_punctual";
        RemoveFromExtensionList(json, "extensionsUsed", ext);
        RemoveFromExtensionList(json, "extensionsRequired", ext);
        RemoveExtensionObject(json, ext);
        if (json["nodes"] is JsonArray nodes)
            foreach (JsonObject node in nodes.OfType<JsonObject>()) RemoveExtensionObject(node, ext);
    }

    static void RemoveFromExtensionList(JsonObject json, string property, string name)
    {
        if (json[property] is not JsonArray list) return;
        for (int i = list.Count - 1; i >= 0; i--)
            if (JsonRead.String(list[i]) == name) list.RemoveAt(i);
        if (list.Count == 0) json.Remove(property);
    }

    static void RemoveExtensionObject(JsonObject obj, string name)
    {
        if (obj["extensions"] is not JsonObject exts) return;
        exts.Remove(name);
        if (exts.Count == 0) obj.Remove("extensions");
    }

    // Quando o volante tem escala não-unitária ou é filho de um nó escalado (ex.: Empty 0,2 -> volante 5,5),
    // embutir a escala mundial na malha e promovê-lo à raiz impede distorção/shear quando o jogo o reparenta
    // em Volante/VolanteQueGira.
    static string? NormalizeSteeringWheel(GltfDocument document, List<Rename> renames)
    {
        Rename? steering = renames.FirstOrDefault(r => r.GameName == GameNodeNames.SteeringWheel);
        if (steering is null || document.MeshOf(steering.Node) is null || document.Children(steering.Node).Count > 0)
            return null;
        IReadOnlyDictionary<int, Matrix4x4> world = document.WorldMatrices();
        if (!world.TryGetValue(steering.Node, out Matrix4x4 matrix)) return null;
        if (!Matrix4x4.Decompose(matrix, out Vector3 scale, out Quaternion rotation, out Vector3 translation)) return null;
        if (scale.X <= 1e-6f || scale.Y <= 1e-6f || scale.Z <= 1e-6f) return null;

        bool isRoot = document.SceneRoots().Contains(steering.Node);
        bool unitScale = MathF.Abs(scale.X - 1f) < 1e-4f && MathF.Abs(scale.Y - 1f) < 1e-4f && MathF.Abs(scale.Z - 1f) < 1e-4f;
        if (isRoot && unitScale) return null;

        return document.BakeScaleAndDetach(steering.Node, translation, rotation, scale);
    }

    // Quando um material com textura na cor base é marcado como emissivo sem ligar uma segunda textura na emissão,
    // o glTF sai com emissiveFactor > 0 e sem emissiveTexture; o Piglet preencheria _emissiveTexture com branco puro.
    static void CompleteEmissiveTextures(JsonObject json)
    {
        if (json["materials"] is not JsonArray materials) return;
        foreach (JsonObject material in materials.OfType<JsonObject>())
        {
            if (material["emissiveTexture"] is not null) continue;
            if (material["emissiveFactor"] is not JsonArray factor || !factor.Any(c => (JsonRead.Float(c) ?? 0f) > 0f)) continue;
            if (JsonRead.Get(material["pbrMetallicRoughness"], "baseColorTexture") is JsonNode baseTex)
                material["emissiveTexture"] = JsonNode.Parse(baseTex.ToJsonString());
        }
    }

    // O jogo zera a posição e a rotação do nó da sanfona em CriaSanfonaAgora e reconstrói os ossos pelo espaço local
    // da malha: embutir a matriz do nó nos vértices deixa a sanfona na posição e orientação certas na origem do ônibus.
    static string? BakeArticulationMeshes(GltfDocument document)
    {
        IReadOnlyDictionary<int, Matrix4x4> world = document.WorldMatrices();
        for (int node = 0; node < document.NodeCount; node++)
        {
            if (!GameNodeNames.IsArticulation(document.NodeName(node)) || !world.TryGetValue(node, out Matrix4x4 matrix))
                continue;
            if (document.BakeWorldTransformIntoMesh(node, matrix) is { } error) return error;
        }

        return null;
    }

    static string? CheckFeatures(JsonObject json)
    {
        string? extension = (json["extensionsRequired"] as JsonArray)?.Select(JsonRead.String).FirstOrDefault(e => UnsupportedExtensions.Contains(e));
        if (extension is not null) return $"usa {extension}, que o carregador do jogo não lê. Exporte sem compressão.";

        if (json["buffers"] is not JsonArray buffers) return null;
        if (buffers.Count > 1 || buffers.Any(b => JsonRead.Get(b, "uri") is not null))
            return "usa buffer externo. Exporte como .glb com tudo embutido.";
        return null;
    }

    static List<Rename> ResolveRenames(PackageManifest manifest, GltfDocument document, ICollection<PackageDiagnostic> diagnostics)
    {
        var renames = new List<Rename>();
        foreach ((string source, string gameName) in MappedNodes(manifest))
        {
            if (FindSingle(document, source, manifest.Model.File, diagnostics) is int node) renames.Add(new Rename(node, gameName, source));
        }

        if (manifest.Seats is { } seats)
            renames.AddRange(FindSeats(document, seats.Prefix, renames, manifest.Model.File, diagnostics));

        // Botões, animações, telas, monitores, câmeras e luzes ficam com o nome do criador (o mod os acha por ele); só precisam existir e ser únicos.
        IEnumerable<string> cameraNodes = manifest.Cameras is { } cam
            ? new[] { cam.DriverHead, cam.PassengerCam, cam.LeftMirror, cam.RightMirror, cam.MiddleMirror }.OfType<string>()
            : Enumerable.Empty<string>();
        IEnumerable<string> monitorNodes = (manifest.Monitors ?? Array.Empty<MonitorSection>())
            .SelectMany(m => new[] { m.ScreenNode, m.CameraNode });
        foreach (string node in (manifest.Buttons ?? Array.Empty<Interaction.ButtonSection>()).Select(b => b.Node)
                     .Concat((manifest.Animations ?? Array.Empty<Interaction.AnimationSection>()).Select(a => a.Node))
                     .Concat((manifest.Screens ?? Array.Empty<Screens.ScreenSection>()).Select(s => s.Node))
                     .Concat((manifest.Lights ?? Array.Empty<Interaction.LightSection>()).Select(l => l.Node))
                     .Concat((manifest.StandingAreas ?? Array.Empty<StandingAreaSection>()).Select(a => a.Node))
                     .Concat(cameraNodes)
                     .Concat(manifest.DriverSeat is { } driverSeat ? new[] { driverSeat.Node } : Enumerable.Empty<string>())
                     .Concat(monitorNodes)
                     .Distinct(StringComparer.Ordinal))
            FindSingle(document, node, manifest.Model.File, diagnostics);
        CheckClips(manifest, document, diagnostics);

        CheckStrayMarkers(document, renames, manifest.Model.File, diagnostics);
        return renames;
    }

    static IEnumerable<(string Source, string GameName)> MappedNodes(PackageManifest manifest)
    {
        WheelsSection w = manifest.Wheels;
        yield return (w.FrontLeft, GameNodeNames.WheelFrontLeft);
        yield return (w.FrontRight, GameNodeNames.WheelFrontRight);
        if (manifest.Chassis.Type == ChassisType.Rigid8x2)
        {
            // 8x2: eixo 1 dianteiro, eixo 2 segundo dianteiro (_wheel_rl_), eixo 3 tração (_wheel_rl2_), eixo 4 truck (_wheel_rl3_).
            yield return (w.Front2Left!, GameNodeNames.WheelRearLeft);
            yield return (w.Front2Right!, GameNodeNames.WheelRearRight);
            yield return (w.RearLeft, GameNodeNames.ExtraWheel(VehicleSide.Left, 3));
            yield return (w.RearRight, GameNodeNames.ExtraWheel(VehicleSide.Right, 3));
            yield return (w.Rear2Left!, GameNodeNames.ExtraWheel(VehicleSide.Left, 4));
            yield return (w.Rear2Right!, GameNodeNames.ExtraWheel(VehicleSide.Right, 4));
        }
        else
        {
            yield return (w.RearLeft, GameNodeNames.WheelRearLeft);
            yield return (w.RearRight, GameNodeNames.WheelRearRight);
            if (manifest.Chassis.Type == ChassisType.Rigid6x2 && w.Rear2Left is not null && w.Rear2Right is not null)
            {
                yield return (w.Rear2Left, GameNodeNames.ExtraWheel(VehicleSide.Left, 3));
                yield return (w.Rear2Right, GameNodeNames.ExtraWheel(VehicleSide.Right, 3));
            }
            else if (manifest.Chassis.Type == ChassisType.TwinSteer6x2 && w.Front2Left is not null && w.Front2Right is not null)
            {
                // 6x2 frontal: eixo 1 dianteiro, eixo 2 traseiro (tração do 6x2_nodirectional), eixo 3 segundo dianteiro (esterçante em runtime).
                yield return (w.Front2Left, GameNodeNames.ExtraWheel(VehicleSide.Left, 3));
                yield return (w.Front2Right, GameNodeNames.ExtraWheel(VehicleSide.Right, 3));
            }
        }

        if (manifest.SteeringWheel is { } steering) yield return (steering.Node, GameNodeNames.SteeringWheel);
        IReadOnlyList<PartSection> parts = manifest.Parts ?? Array.Empty<PartSection>();
        int nextWheel = 3;
        for (int i = 0; i < parts.Count; i++)
        {
            yield return (parts[i].LeftWheel, GameNodeNames.ExtraWheel(VehicleSide.Left, nextWheel));
            yield return (parts[i].RightWheel, GameNodeNames.ExtraWheel(VehicleSide.Right, nextWheel));
            nextWheel++;
            if (parts[i].LeftWheel2 is not null && parts[i].RightWheel2 is not null)
            {
                yield return (parts[i].LeftWheel2!, GameNodeNames.ExtraWheel(VehicleSide.Left, nextWheel));
                yield return (parts[i].RightWheel2!, GameNodeNames.ExtraWheel(VehicleSide.Right, nextWheel));
                nextWheel++;
            }
        }

        foreach ((DoorSection door, int number) in NumberDoors(manifest.Doors))
            for (int leaf = 0; leaf < door.Leaves.Count; leaf++)
                yield return (door.Leaves[leaf], GameNodeNames.DoorLeaf(door.Side, number, leaf + 1));
    }

    /// <summary>Numera as portas por lado, na ordem do <c>pacote.toml</c>, a partir de 1.</summary>
    internal static IEnumerable<(DoorSection Door, int Number)> NumberDoors(IEnumerable<DoorSection> doors)
    {
        var counters = new Dictionary<VehicleSide, int>();
        foreach (DoorSection door in doors)
        {
            counters[door.Side] = counters.GetValueOrDefault(door.Side) + 1;
            yield return (door, counters[door.Side]);
        }
    }

    static int? FindSingle(GltfDocument document, string name, string file, ICollection<PackageDiagnostic> diagnostics)
    {
        IReadOnlyList<int> found = document.FindNodes(name);
        if (found.Count == 1) return found[0];

        if (found.Count > 1)
        {
            diagnostics.Add(Error(DiagnosticCodes.AmbiguousNode, file, $"Há {found.Count} nós chamados \"{name}\" no modelo; o nome precisa ser único."));
            return null;
        }

        string? closest = NameSuggester.FindClosest(name, document.NodeNames());
        diagnostics.Add(Error(DiagnosticCodes.NodeNotFound, file, $"O nó \"{name}\" do pacote.toml não existe no modelo.")
            with { Suggestion = closest is null ? null : $"Você quis dizer \"{closest}\"?" });
        return null;
    }

    // Os nós de cada parte são os que começam com o prefixo dela e tudo que estiver abaixo deles na hierarquia.
    static List<PartNodes> ResolveParts(PackageManifest manifest, GltfDocument document, List<Rename> renames,
        ICollection<PackageDiagnostic> diagnostics)
    {
        var result = new List<PartNodes>();
        IReadOnlyList<PartSection> parts = manifest.Parts ?? Array.Empty<PartSection>();
        if (parts.Count == 0) return result;

        string file = manifest.Model.File;
        HashSet<int> renamed = renames.Select(r => r.Node).ToHashSet();
        var owner = new Dictionary<int, int>();
        for (int i = 0; i < parts.Count; i++)
        {
            List<int> roots = PartRoots(document, parts[i].NodePrefix, renamed).ToList();
            if (roots.Count == 0)
                diagnostics.Add(Error(DiagnosticCodes.NodeNotFound, file, $"Nenhum nó começa com \"{parts[i].NodePrefix}\", o prefixo da parte {i + 1}."));
            var nodes = new HashSet<int>();
            foreach (int root in roots) CollectSubtree(document, root, nodes);
            // As rodas da parte podem estar fora dos nós com prefixo; a caixa da frente não pode alcançá-las.
            foreach (Rename wheel in renames.Where(r => r.SourceName == parts[i].LeftWheel || r.SourceName == parts[i].RightWheel
                || r.SourceName == parts[i].LeftWheel2 || r.SourceName == parts[i].RightWheel2))
                CollectSubtree(document, wheel.Node, nodes);
            foreach (int node in nodes)
            {
                if (owner.TryGetValue(node, out int other) && other != i)
                    diagnostics.Add(Error(DiagnosticCodes.AmbiguousNode, file,
                        $"O nó \"{document.NodeName(node)}\" está nas partes {other + 1} e {i + 1}; os prefixos não podem se sobrepor."));
                owner[node] = i;
            }

            if (FindSingle(document, parts[i].Joint, file, diagnostics) is int joint)
                result.Add(new PartNodes(joint, parts[i].Joint, nodes));
        }

        return result;
    }

    static IEnumerable<int> PartRoots(GltfDocument document, string prefix, HashSet<int> renamed) =>
        Enumerable.Range(0, document.NodeCount)
            .Where(n => !renamed.Contains(n) && document.NodeName(n).StartsWith(prefix, StringComparison.Ordinal));

    static void CollectSubtree(GltfDocument document, int root, HashSet<int> nodes)
    {
        var pending = new Stack<int>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            int node = pending.Pop();
            if (!nodes.Add(node)) continue;
            foreach (int child in document.Children(node)) pending.Push(child);
        }
    }

    // Só os nós com o prefixo recebem a marca: o jogo muda o pai deles para a parte e os filhos vão junto.
    static void MarkParts(GltfDocument document, PackageManifest manifest, List<Rename> renames, List<PartNodes> resolvedParts)
    {
        IReadOnlyList<PartSection> parts = manifest.Parts ?? Array.Empty<PartSection>();
        HashSet<int> renamed = renames.Select(r => r.Node).ToHashSet();
        for (int i = 0; i < parts.Count; i++)
            foreach (int node in PartRoots(document, parts[i].NodePrefix, renamed).ToList())
                document.RenameNode(node, document.NodeName(node) + GameNodeNames.PartSuffix(i + 1));

        foreach (StandingAreaSection area in manifest.StandingAreas ?? Array.Empty<StandingAreaSection>())
        {
            if (area.Part < 1 || area.Part > resolvedParts.Count) continue;
            IReadOnlyList<int> found = document.FindNodes(area.Node);
            if (found.Count != 1) continue;
            int node = found[0];
            if (resolvedParts[area.Part - 1].Nodes.Contains(node)) continue;
            document.RenameNode(node, document.NodeName(node) + GameNodeNames.PartSuffix(area.Part));
        }
    }

    static ModelLayout FinalizeStandingAreas(GltfDocument document, PackageManifest manifest, ModelLayout layout)
    {
        IReadOnlyList<StandingAreaSection> sections = manifest.StandingAreas ?? Array.Empty<StandingAreaSection>();
        IReadOnlyList<StandingAreaPlan> sampled = layout.StandingAreas ?? Array.Empty<StandingAreaPlan>();
        for (int i = 0; i < sampled.Count; i++)
        {
            string originalName = sampled[i].Node;
            int node = i < sections.Count && sections[i].Part >= 1
                ? document.FindNodes(originalName + GameNodeNames.PartSuffix(sections[i].Part)).FirstOrDefault(-1)
                : -1;
            if (node < 0) node = document.FindNodes(originalName).FirstOrDefault(-1);
            if (node >= 0) document.RemoveMesh(node);
        }

        return layout;
    }

    static void CheckClips(PackageManifest manifest, GltfDocument document, ICollection<PackageDiagnostic> diagnostics)
    {
        if (manifest.Clips is not { Count: > 0 } clips) return;
        HashSet<string> names = (document.Json["animations"] as JsonArray ?? new JsonArray())
            .Select(a => JsonRead.String(JsonRead.Get(a, "name")) ?? "").ToHashSet(StringComparer.Ordinal);
        foreach (ClipSection clip in clips.Where(c => !names.Contains(c.Name)))
        {
            string? closest = NameSuggester.FindClosest(clip.Name, names.Where(n => n.Length > 0));
            diagnostics.Add(Error(DiagnosticCodes.NodeNotFound, manifest.Model.File, $"O clipe \"{clip.Name}\" do pacote.toml não existe no modelo.")
                with { Suggestion = closest is null ? null : $"Você quis dizer \"{closest}\"?" });
        }
    }

    static IEnumerable<Rename> FindSeats(GltfDocument document, string prefix, List<Rename> taken, string file,
        ICollection<PackageDiagnostic> diagnostics)
    {
        HashSet<int> used = taken.Select(t => t.Node).ToHashSet();
        List<int> seats = Enumerable.Range(0, document.NodeCount)
            .Where(i => !used.Contains(i) && document.NodeName(i).StartsWith(prefix, StringComparison.Ordinal))
            .OrderBy(document.NodeName, NaturalComparer.Instance)
            .ToList();
        if (seats.Count == 0)
            diagnostics.Add(new PackageDiagnostic(DiagnosticCodes.NodeNotFound, DiagnosticSeverity.Warning, file, 0, 0,
                $"Nenhum nó começa com \"{prefix}\": o ônibus fica sem bancos e os passageiros viajam em pé."));
        return seats.Select((node, i) => new Rename(node, GameNodeNames.Seat(i + 1), document.NodeName(node)));
    }

    static void CheckStrayMarkers(GltfDocument document, List<Rename> renames, string file, ICollection<PackageDiagnostic> diagnostics)
    {
        HashSet<int> renamed = renames.Select(r => r.Node).ToHashSet();
        foreach (string name in Enumerable.Range(0, document.NodeCount).Where(n => !renamed.Contains(n)).Select(document.NodeName)
                     .Where(GameNodeNames.IsGeneratedMarker).Distinct())
            diagnostics.Add(Error(DiagnosticCodes.AmbiguousNode, file,
                $"O modelo já tem um nó \"{name}\", que é uma marca do jogo, fora do pacote.toml; renomeie-o no Blender."));
    }

    static string? TurnHalfAroundY(GltfDocument document)
    {
        IReadOnlyList<int> roots = document.SceneRoots();
        string? error = TurnRootAnimations(document, roots.ToHashSet());
        if (error is not null) return error;
        foreach (int root in roots) document.RotateAboutSceneOrigin(root, HalfTurnY);
        return null;
    }

    static string? TurnRootAnimations(GltfDocument document, HashSet<int> roots)
    {
        if (document.Json["animations"] is not JsonArray animations) return null;
        foreach (JsonNode? animation in animations)
        {
            if (JsonRead.Get(animation, "channels") is not JsonArray channels || JsonRead.Get(animation, "samplers") is not JsonArray samplers)
                continue;
            foreach (JsonNode? channel in channels)
            {
                if (TurnChannel(document, channel, samplers, roots) is { } error) return error;
            }
        }

        return null;
    }

    static string? TurnChannel(GltfDocument document, JsonNode? channel, JsonArray samplers, HashSet<int> roots)
    {
        JsonNode? target = JsonRead.Get(channel, "target");
        int? node = JsonRead.Int(JsonRead.Get(target, "node"));
        string? path = JsonRead.String(JsonRead.Get(target, "path"));
        if (node is null || !roots.Contains(node.Value) || path is not ("translation" or "rotation")) return null;

        if (JsonRead.At(samplers, JsonRead.Int(JsonRead.Get(channel, "sampler"))) is not JsonObject sampler)
            return "animação com amostrador inválido.";

        int components = path == "rotation" ? 4 : 3;
        float[]? values = document.ReadFloatAccessor(JsonRead.Int(sampler["output"]), components);
        if (values is null) return $"a animação de \"{document.NodeName(node.Value)}\" não está em float; exporte sem compactar animações.";

        TurnKeys(values, components);
        int output = document.AppendFloatAccessor(values, components == 4 ? "VEC4" : "VEC3", values.Length / components);
        var copy = (JsonObject)JsonNode.Parse(sampler.ToJsonString())!;
        copy["output"] = output;
        samplers.Add(copy);
        ((JsonObject)channel!)["sampler"] = samplers.Count - 1;
        return null;
    }

    static void TurnKeys(float[] values, int components)
    {
        for (int i = 0; i < values.Length; i += components)
        {
            if (components == 3)
            {
                Vector3 v = Vector3.Transform(new Vector3(values[i], values[i + 1], values[i + 2]), HalfTurnY);
                (values[i], values[i + 1], values[i + 2]) = (v.X, v.Y, v.Z);
                continue;
            }

            Quaternion q = Quaternion.Concatenate(new Quaternion(values[i], values[i + 1], values[i + 2], values[i + 3]), HalfTurnY);
            (values[i], values[i + 1], values[i + 2], values[i + 3]) = (q.X, q.Y, q.Z, q.W);
        }
    }

    static ModelLayout? MeasureLayout(PackageManifest manifest, GltfDocument document, List<Rename> renames,
        List<PartNodes> parts, ICollection<PackageDiagnostic> diagnostics)
    {
        IReadOnlyDictionary<int, Matrix4x4> world = document.WorldMatrices();
        string file = manifest.Model.File;
        var positions = new Dictionary<string, Vector3>();
        Quaternion? steeringRotation = null;
        foreach (Rename rename in renames)
        {
            if (!world.TryGetValue(rename.Node, out Matrix4x4 matrix))
            {
                diagnostics.Add(Error(DiagnosticCodes.NodeNotFound, file, $"O nó \"{rename.SourceName}\" existe, mas não está na cena exportada."));
                continue;
            }

            positions[rename.GameName] = ToGame(matrix.Translation);
            if (rename.GameName != GameNodeNames.SteeringWheel) continue;
            if (Matrix4x4.Decompose(matrix, out Vector3 scale, out Quaternion rotation, out _) && !HasZeroAxis(scale))
                steeringRotation = ToGame(rotation);
            else diagnostics.Add(new PackageDiagnostic(DiagnosticCodes.InvalidModel, DiagnosticSeverity.Warning, file, 0, 0,
                $"Não deu para medir a inclinação do volante \"{rename.SourceName}\" (escala zero em algum eixo?); ele fica reto. Aplique a escala no Blender."));
        }

        var partNodes = new HashSet<int>(parts.SelectMany(p => p.Nodes));
        var standingNodes = new HashSet<int>();
        foreach (StandingAreaSection area in manifest.StandingAreas ?? Array.Empty<StandingAreaSection>())
            foreach (int n in document.FindNodes(area.Node))
                standingNodes.Add(n);
        (Vector3 Min, Vector3 Max)? bounds = MeasureBounds(document, world, n => !partNodes.Contains(n) && !standingNodes.Contains(n));
        if (bounds is null) diagnostics.Add(InvalidModel(file, "a cena não tem nenhuma malha."));
        List<PartLayout> partLayouts = MeasureParts(manifest, document, world, parts, positions, standingNodes, diagnostics);
        List<StandingAreaPlan> standingAreas = MeasureStandingAreas(manifest, document, world, diagnostics);
        if (diagnostics.Any(IsError)) return null;

        List<DoorLayout> doors = NumberDoors(manifest.Doors)
            .Select(d => new DoorLayout(d.Door.Side, d.Number, d.Door.Use,
                Enumerable.Range(1, d.Door.Leaves.Count).Select(leaf => positions[GameNodeNames.DoorLeaf(d.Door.Side, d.Number, leaf)]).ToList(),
                d.Door.Animation, d.Door.Angle1, d.Door.Angle2, d.Door.Time1, d.Door.Time2))
            .ToList();

        Vector3? driverHead = MeasureOptionalPosition(document, world, manifest.Cameras?.DriverHead);
        Vector3? driverSeatPos = MeasureOptionalPosition(document, world, manifest.DriverSeat?.Node);
        Vector3? passengerCam = MeasureOptionalPosition(document, world, manifest.Cameras?.PassengerCam);
        PoseLayout? leftMirror = MeasureOptionalPose(document, world, manifest.Cameras?.LeftMirror);
        PoseLayout? rightMirror = MeasureOptionalPose(document, world, manifest.Cameras?.RightMirror);
        PoseLayout? middleMirror = MeasureOptionalPose(document, world, manifest.Cameras?.MiddleMirror);

        Vector3 frontLeft = positions[GameNodeNames.WheelFrontLeft];
        Vector3 frontRight = positions[GameNodeNames.WheelFrontRight];
        Vector3 rearLeft, rearRight;
        Vector3? front2Left = null, front2Right = null, rear2Left = null, rear2Right = null;
        if (manifest.Chassis.Type == ChassisType.Rigid8x2)
        {
            front2Left = positions[GameNodeNames.WheelRearLeft];
            front2Right = positions[GameNodeNames.WheelRearRight];
            rearLeft = positions[GameNodeNames.ExtraWheel(VehicleSide.Left, 3)];
            rearRight = positions[GameNodeNames.ExtraWheel(VehicleSide.Right, 3)];
            rear2Left = positions[GameNodeNames.ExtraWheel(VehicleSide.Left, 4)];
            rear2Right = positions[GameNodeNames.ExtraWheel(VehicleSide.Right, 4)];
        }
        else
        {
            rearLeft = positions[GameNodeNames.WheelRearLeft];
            rearRight = positions[GameNodeNames.WheelRearRight];
            if (manifest.Chassis.Type == ChassisType.Rigid6x2)
            {
                rear2Left = positions[GameNodeNames.ExtraWheel(VehicleSide.Left, 3)];
                rear2Right = positions[GameNodeNames.ExtraWheel(VehicleSide.Right, 3)];
            }
            else if (manifest.Chassis.Type == ChassisType.TwinSteer6x2)
            {
                front2Left = positions[GameNodeNames.ExtraWheel(VehicleSide.Left, 3)];
                front2Right = positions[GameNodeNames.ExtraWheel(VehicleSide.Right, 3)];
            }
        }

        return new ModelLayout(
            frontLeft, frontRight, rearLeft, rearRight,
            positions.TryGetValue(GameNodeNames.SteeringWheel, out Vector3 steering) ? steering : null,
            steeringRotation,
            doors, renames.Count(r => GameNodeNames.IsSeat(r.GameName)),
            bounds!.Value.Min, bounds.Value.Max, partLayouts.Count > 0 ? partLayouts : null,
            driverHead, passengerCam, leftMirror, rightMirror, middleMirror,
            front2Left, front2Right, rear2Left, rear2Right,
            standingAreas.Count > 0 ? standingAreas : null, driverSeatPos);
    }

    static List<StandingAreaPlan> MeasureStandingAreas(PackageManifest manifest, GltfDocument document,
        IReadOnlyDictionary<int, Matrix4x4> world, ICollection<PackageDiagnostic> diagnostics)
    {
        var result = new List<StandingAreaPlan>();
        string file = manifest.Model.File;
        foreach (StandingAreaSection area in manifest.StandingAreas ?? Array.Empty<StandingAreaSection>())
        {
            IReadOnlyList<int> found = document.FindNodes(area.Node);
            if (found.Count != 1) continue;
            int node = found[0];
            if (!world.TryGetValue(node, out Matrix4x4 matrix))
            {
                diagnostics.Add(Error(DiagnosticCodes.NodeNotFound, file, $"O nó \"{area.Node}\" existe, mas não está na cena exportada."));
                continue;
            }

            if (document.MeshOf(node) is not int mesh)
            {
                diagnostics.Add(InvalidModel(file, $"o nó \"{area.Node}\" de [[area_em_pe]] precisa ser um objeto 3D com malha (não um Empty)."));
                continue;
            }

            IReadOnlyList<(Vector3 A, Vector3 B, Vector3 C)>? triangles = document.ReadTrianglePositions(mesh);
            if (triangles is null)
            {
                diagnostics.Add(InvalidModel(file, $"a malha de \"{area.Node}\" não tem POSITION em float ou índices válidos."));
                continue;
            }

            if (StandingAreaSampler.Sample(area, triangles, matrix, out string? error) is not { } spots)
            {
                diagnostics.Add(InvalidModel(file, error!));
                continue;
            }

            result.Add(new StandingAreaPlan(area.Node, area.BeforeTurnstile, area.Part, spots));
        }

        return result;
    }

    static Vector3? MeasureOptionalPosition(GltfDocument document, IReadOnlyDictionary<int, Matrix4x4> world, string? nodeName) =>
        MeasureOptionalPose(document, world, nodeName)?.Position;

    static PoseLayout? MeasureOptionalPose(GltfDocument document, IReadOnlyDictionary<int, Matrix4x4> world, string? nodeName)
    {
        if (string.IsNullOrEmpty(nodeName)) return null;
        for (int n = 0; n < document.NodeCount; n++)
        {
            if (document.NodeName(n) != nodeName || !world.TryGetValue(n, out Matrix4x4 matrix)) continue;
            Quaternion rot = Matrix4x4.Decompose(matrix, out _, out Quaternion q, out _) ? ToGame(q) : Quaternion.Identity;
            return new PoseLayout(ToGame(matrix.Translation), rot);
        }
        return null;
    }

    static List<PartLayout> MeasureParts(PackageManifest manifest, GltfDocument document, IReadOnlyDictionary<int, Matrix4x4> world,
        List<PartNodes> parts, Dictionary<string, Vector3> positions, HashSet<int> standingNodes, ICollection<PackageDiagnostic> diagnostics)
    {
        var layouts = new List<PartLayout>();
        string file = manifest.Model.File;
        IReadOnlyList<PartSection> partSections = manifest.Parts ?? Array.Empty<PartSection>();
        int nextWheel = 3;
        for (int i = 0; i < parts.Count; i++)
        {
            if (!world.TryGetValue(parts[i].Joint, out Matrix4x4 joint))
            {
                diagnostics.Add(Error(DiagnosticCodes.NodeNotFound, file, $"O nó \"{parts[i].JointName}\" existe, mas não está na cena exportada."));
                continue;
            }

            HashSet<int> nodes = parts[i].Nodes;
            (Vector3 Min, Vector3 Max)? bounds = MeasureBounds(document, world, n => nodes.Contains(n) && !standingNodes.Contains(n));
            if (bounds is null)
            {
                diagnostics.Add(InvalidModel(file, $"a parte {i + 1} não tem nenhuma malha."));
                continue;
            }

            Vector3 jointPos = ToGame(joint.Translation);
            string artMarker = $"_articulation{i + 1}_";
            (Vector3 Min, Vector3 Max)? artBounds = MeasureBounds(document, world,
                n => document.NodeName(n).Contains(artMarker, StringComparison.OrdinalIgnoreCase));
            // CriaBonesSanfonaRuntime.FazAPorra divide [end.Z, start.Z] (comprimento L) em 10 faixas de 0.1*L:
            // - [start.Z - 0.1*L, start.Z]: peso 1.0 no osso 0 (frente) e 0.0 no osso 1 (traseira)
            // - 9 faixas intermediárias (0.9/0.1 até 0.1/0.9) cobrindo (end.Z, start.Z - 0.1*L]
            // - Somente vértices com z <= end.Z caem no último else-if e recebem peso 0.0 no osso 0 e 1.0 no osso 1!
            // Se end.Z for ab.Min.Z, quase toda a moldura traseira tem z > end.Z, recebe 10% de peso no vagão da frente
            // e abre um vão na curva. Avançando end.Z em 1/11 do comprimento da malha (ab.Min.Z + length / 11f),
            // a faixa traseira [ab.Min.Z, end.Z] passa a ter largura 0.1*L (simétrica à faixa frontal) e peso 100% no osso 1.
            Vector3? artStart = null, artEnd = null;
            if (artBounds is { } ab && ab.Max.Z > ab.Min.Z)
            {
                float length = ab.Max.Z - ab.Min.Z;
                artStart = new Vector3(jointPos.X, jointPos.Y, ab.Max.Z);
                artEnd = new Vector3(jointPos.X, jointPos.Y, ab.Min.Z + length / 11f);
            }

            Vector3 wLeft = positions[GameNodeNames.ExtraWheel(VehicleSide.Left, nextWheel)];
            Vector3 wRight = positions[GameNodeNames.ExtraWheel(VehicleSide.Right, nextWheel)];
            nextWheel++;
            Vector3? w2Left = null, w2Right = null;
            if (i < partSections.Count && partSections[i].LeftWheel2 is not null && partSections[i].RightWheel2 is not null)
            {
                w2Left = positions[GameNodeNames.ExtraWheel(VehicleSide.Left, nextWheel)];
                w2Right = positions[GameNodeNames.ExtraWheel(VehicleSide.Right, nextWheel)];
                nextWheel++;
            }

            layouts.Add(new PartLayout(wLeft, wRight, jointPos, bounds.Value.Min, bounds.Value.Max, artStart, artEnd, w2Left, w2Right));
        }

        return layouts;
    }

    static bool HasZeroAxis(Vector3 scale) => MathF.Abs(scale.X) < 1e-6f || MathF.Abs(scale.Y) < 1e-6f || MathF.Abs(scale.Z) < 1e-6f;

    static (Vector3 Min, Vector3 Max)? MeasureBounds(GltfDocument document, IReadOnlyDictionary<int, Matrix4x4> world, Func<int, bool> include)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        bool any = false;
        foreach ((int node, Matrix4x4 matrix) in world)
        {
            if (!include(node) || document.MeshOf(node) is not int mesh) continue;
            foreach ((Vector3 boxMin, Vector3 boxMax) in document.MeshPositionBounds(mesh))
                foreach (Vector3 corner in Corners(boxMin, boxMax))
                {
                    Vector3 game = ToGame(Vector3.Transform(corner, matrix));
                    min = Vector3.Min(min, game);
                    max = Vector3.Max(max, game);
                    any = true;
                }
        }

        return any ? (min, max) : null;
    }

    static IEnumerable<Vector3> Corners(Vector3 a, Vector3 b)
    {
        for (int i = 0; i < 8; i++)
            yield return new Vector3((i & 1) == 0 ? a.X : b.X, (i & 2) == 0 ? a.Y : b.Y, (i & 4) == 0 ? a.Z : b.Z);
    }

    /// <summary>Posição do glTF (já convertido) como o jogo vê depois do Piglet.</summary>
    internal static Vector3 ToGame(Vector3 gltf) => new(gltf.X, gltf.Y, -gltf.Z);

    /// <summary>Rotação do glTF como o jogo vê: espelhar Z troca o eixo para (x, y, −z) e inverte o sentido do giro.</summary>
    internal static Quaternion ToGame(Quaternion gltf) => new(-gltf.X, -gltf.Y, gltf.Z, gltf.W);

    static bool IsError(PackageDiagnostic d) => d.Severity == DiagnosticSeverity.Error;

    static PackageDiagnostic Error(string code, string file, string message) =>
        new(code, DiagnosticSeverity.Error, file, 0, 0, message);

    static PackageDiagnostic InvalidModel(string file, string reason) => Error(DiagnosticCodes.InvalidModel, file, "GLB inválido: " + reason);

    static ConversionResult Fail(List<PackageDiagnostic> diagnostics, PackageDiagnostic? extra = null)
    {
        if (extra is not null) diagnostics.Add(extra);
        return new ConversionResult(null, null, diagnostics);
    }
}
