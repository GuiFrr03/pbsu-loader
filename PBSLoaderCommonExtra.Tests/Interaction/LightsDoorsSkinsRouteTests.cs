using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using PBSLoaderCommonExtra.Core.Conversion;
using PBSLoaderCommonExtra.Core.Diagnostics;
using PBSLoaderCommonExtra.Core.Gltf;
using PBSLoaderCommonExtra.Core.Interaction;
using PBSLoaderCommonExtra.Core.Manifest;
using PBSLoaderCommonExtra.Core.Rendering;
using PBSLoaderCommonExtra.Core.Screens;
using PBSLoaderCommonExtra.Core.Shell;
using PBSLoaderCommonExtra.Core.State;
using PBSLoaderCommonExtra.Tests.Gltf;
using PBSLoaderCommonExtra.Tests.Manifest;
using Xunit;

namespace PBSLoaderCommonExtra.Tests.Interaction;

public sealed class LightsDoorsSkinsRouteTests : IDisposable
{
    readonly string _buses = Path.Combine(Path.GetTempPath(), "extra-f123-" + Guid.NewGuid().ToString("N"));

    public LightsDoorsSkinsRouteTests() => Directory.CreateDirectory(_buses);

    public void Dispose()
    {
        try { Directory.Delete(_buses, recursive: true); }
        catch (IOException) { }
    }

    string CreatePackage(string manifestText, string folder = "BusF123", TestGlb? glb = null)
    {
        string path = Path.Combine(_buses, folder);
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "pacote.toml"), manifestText);
        File.WriteAllBytes(Path.Combine(path, "modelo.glb"), (glb ?? SampleBus.Glb()).Build());
        return path;
    }

    [Fact]
    public void LightsAreReadValidatedAndPunctualExtensionIsStrippedFromGlb()
    {
        TestGlb glb = SampleBus.Glb();
        int spotNode = glb.Node("FarolEsq", new[] { -0.8f, 0.9f, 5.0f });
        glb.Node("LuzSalao", new[] { 0f, 2.4f, 0f });
        glb.Json["extensionsUsed"] = new JsonArray("KHR_lights_punctual");
        glb.Json["extensions"] = new JsonObject
        {
            ["KHR_lights_punctual"] = new JsonObject { ["lights"] = new JsonArray(new JsonObject { ["type"] = "spot" }) },
        };
        glb.Json["nodes"]![spotNode]!["extensions"] = new JsonObject
        {
            ["KHR_lights_punctual"] = new JsonObject { ["light"] = 0 },
        };

        string manifestText = PackageFolder.ValidManifest + """

            [[luz]]
            no = "FarolEsq"
            tipo = "spot"
            quando = "jogo.farol"
            cor = "#FFF4D6"
            intensidade = 3.5
            alcance_m = 40
            angulo = 55
            atmosfera = 1.6

            [[luz]]
            no = "LuzSalao"
            tipo = "ponto"
            quando = "jogo.luz_interna_1 ou jogo.porta_d1"
            cor = "#E8F4FF"
            intensidade = 1.5
            alcance_m = 5
            """;

        string package = CreatePackage(manifestText, "BusLuz", glb);
        ManifestReadResult read = PackageManifestReader.Read(package);
        Assert.True(read.Succeeded, string.Join("; ", read.Diagnostics));
        Assert.Equal(2, read.Manifest!.Lights!.Count);
        Assert.Equal(LightKind.Spot, read.Manifest.Lights[0].Kind);
        Assert.Equal("#FFF4D6", read.Manifest.Lights[0].ColorHex);
        Assert.Equal(1.6, read.Manifest.Lights[0].Atmosphere, 3);
        Assert.Equal(LightKind.Point, read.Manifest.Lights[1].Kind);
        Assert.Equal(1.0, read.Manifest.Lights[1].Atmosphere, 3);

        ConversionResult converted = ModelConverter.Convert(read.Manifest, glb.Build());
        Assert.True(converted.Succeeded, string.Join("; ", converted.Diagnostics));
        GlbContainer outGlb = GlbContainer.Read(converted.Glb!, "out.glb", new System.Collections.Generic.List<PackageDiagnostic>())!;
        Assert.Null(outGlb.Json["extensionsUsed"]);
        Assert.Null(outGlb.Json["extensions"]);
        Assert.Null(outGlb.Json["nodes"]![spotNode]!["extensions"]);
    }

    [Fact]
    public void RejectsPointLightWithSpotAngleOrBadColor()
    {
        string badPoint = PackageFolder.ValidManifest + """

            [[luz]]
            no = "LuzSalao"
            tipo = "ponto"
            quando = "jogo.eletrica"
            angulo = 45
            cor = "vermelho"
            """;
        string package = CreatePackage(badPoint, "BadLuz");
        ManifestReadResult read = PackageManifestReader.Read(package);
        Assert.False(read.Succeeded);
        Assert.Contains(read.Diagnostics, d => d.Message.Contains("spot"));
        Assert.Contains(read.Diagnostics, d => d.Message.Contains("#RRGGBB"));
    }

    [Fact]
    public void ConfigurableDoorsEmitCustomAnglesTimesAndZeroRotateForSlideAndClip()
    {
        string manifestText = """
            formato = 1
            id = "onibus-portas"
            nome = "Ônibus Portas"
            autor = "Fulano"
            versao = "1.0.0"

            [modelo]
            arquivo = "modelo.glb"

            [chassi]
            tipo = "rigido"
            massa_kg = 11000

            [rodas]
            raio_m = 0.52
            dianteira_esquerda = "Roda.DE"
            dianteira_direita = "Roda.DD"
            traseira_esquerda = "Roda.TE"
            traseira_direita = "Roda.TD"

            [[portas]]
            lado = "direito"
            folhas = ["Porta1.A", "Porta1.B"]
            uso = "entrada"
            animacao = "girar"
            angulo_1 = 80
            angulo_2 = -80
            tempo_1 = 2.0
            tempo_2 = 1.2

            [[portas]]
            lado = "direito"
            folhas = ["Porta2"]
            uso = "saida"
            animacao = "deslizante"
            deslocamento_1 = -0.8
            tempo_1 = 1.1
            """;

        string package = CreatePackage(manifestText, "BusPortas");
        PackageBuildResult build = PackageBuilder.Build(package);
        Assert.Equal(BuildStatus.Built, build.Status);

        string porta1 = File.ReadAllText(Path.Combine(package, "_gerado", "porta_d1.txt"));
        Assert.Contains("anim_rotate_1=80", porta1);
        Assert.Contains("anim_rotate_2=-80", porta1);
        Assert.Contains("anim_time_1=2", porta1);
        Assert.Contains("anim_time_2=1.2", porta1);

        string porta2 = File.ReadAllText(Path.Combine(package, "_gerado", "porta_d2.txt"));
        Assert.Contains("anim_rotate_1=0", porta2);
        Assert.Contains("anim_rotate_2=0", porta2);
        Assert.Contains("anim_time_1=1.1", porta2);
    }

    [Fact]
    public void LuaScreenReadsRouteAndDestinationData()
    {
        var canvas = new ScreenCanvas(128, 32);
        StateRegistry registry = StateRegistry.Create(Array.Empty<ValueDefinition>());
        var route = new RouteSnapshot("875P-10 METRO BARRA FUNDA", "Terminal Lapa", "Av. Sumaré", 342.5, 18, 4);
        Assert.Equal("875P-10", route.Code);
        Assert.Equal("METRO BARRA FUNDA", route.Destination);

        string lua = """
            function desenhar()
                tela.limpar("#000000")
                local msg = linha.codigo() .. "|" .. linha.destino() .. "|" .. linha.parada_atual() .. "|" .. linha.proxima_parada() .. "|" .. tostring(linha.passageiros()) .. "|" .. tostring(linha.letreiro())
                if linha.distancia_proxima_m() > 300 and msg == "875P-10|METRO BARRA FUNDA|Terminal Lapa|Av. Sumaré|18|4" then
                    tela.retangulo(0, 0, 10, 10, "#FFAA00")
                end
            end
            """;

        var script = new ScreenScript("letreiro.lua", lua, canvas, registry, () => route);
        Assert.True(script.Start(), script.Error);
        script.Draw();
        Assert.Null(script.Error);
        Assert.Equal(255, canvas.Pixels[0]);
        Assert.Equal(170, canvas.Pixels[1]);
        Assert.Equal(0, canvas.Pixels[2]);
    }

    [Fact]
    public void SkinsFolderEmitsIniKeyAndSkinFileParsesPaintAndMaterials()
    {
        string package = CreatePackage(PackageFolder.ValidManifest + "\n[skins]\npasta = \"skins\"\n", "BusSkins");
        string skinsDir = Path.Combine(package, "skins");
        Directory.CreateDirectory(skinsDir);
        File.WriteAllBytes(Path.Combine(skinsDir, "sptrans.png"), new byte[] { 1 });
        File.WriteAllBytes(Path.Combine(skinsDir, "bancos.png"), new byte[] { 2 });
        string skinTxt = Path.Combine(skinsDir, "SPTrans.txt");
        File.WriteAllText(skinTxt, "[skin]\nskin001=sptrans.png\n[materiais]\nEstofado=bancos.png\nFora=../modelo.glb\n");

        PackageBuildResult build = PackageBuilder.Build(package);
        Assert.Equal(BuildStatus.Built, build.Status);
        string ini = File.ReadAllText(Path.Combine(_buses, "onibus-teste" + ShellGenerator.IniSuffix));
        Assert.Contains("skins=../skins", ini);

        SkinFile? parsed = SkinFile.Read(skinTxt, skinsDir);
        Assert.NotNull(parsed);
        Assert.Equal(Path.Combine(skinsDir, "sptrans.png"), parsed!.PaintTexture);
        Assert.Equal(Path.Combine(skinsDir, "bancos.png"), parsed.MaterialTextures["Estofado"]);
        Assert.False(parsed.MaterialTextures.ContainsKey("Fora"));
    }

    [Fact]
    public void CamerasMirrorsAndLiveMonitorsStripGltfCamerasAndEmitIniSections()
    {
        TestGlb glb = SampleBus.Glb();
        int camDriver = glb.Node("CamMotorista", new[] { -0.7f, 2.0f, 4.8f });
        glb.Node("BancoMotorista", new[] { -0.7f, 1.15f, 4.9f });
        glb.Node("CamPassageiro", new[] { 0.0f, 1.9f, -1.0f });
        glb.Node("EspelhoEsq", new[] { -1.35f, 1.85f, 5.2f });
        glb.Node("EspelhoDir", new[] { 1.35f, 1.85f, 5.2f });
        glb.Node("EspelhoMeio", new[] { 0.0f, 2.35f, 4.9f });
        glb.Node("TelaRe", new[] { -0.4f, 1.3f, 5.1f });
        glb.Node("LuzLimpador", new[] { -0.5f, 1.25f, 5.1f });
        int camRe = glb.Node("CamRe", new[] { 0.0f, 2.6f, -5.8f });
        glb.Json["cameras"] = new JsonArray(new JsonObject { ["type"] = "perspective" });
        glb.Json["nodes"]![camDriver]!["camera"] = 0;
        glb.Json["nodes"]![camRe]!["camera"] = 0;

        string manifestText = PackageFolder.ValidManifest + """

            [cameras]
            motorista = "CamMotorista"
            passageiro = "CamPassageiro"
            espelho_esquerdo = "EspelhoEsq"
            espelho_direito = "EspelhoDir"
            espelho_meio = "EspelhoMeio"

            [banco_motorista]
            no = "BancoMotorista"

            [[monitor]]
            tela = "TelaRe"
            camera = "CamRe"
            quando = "jogo.re ou clima.chuva > 0"
            largura_px = 512
            altura_px = 256
            fov = 110
            atualizar_hz = 20
            espelhar = true

            [[animar]]
            no = "LuzLimpador"
            tipo = "mostrar"
            valor = "jogo.limpadores > 0 ou clima.molhado > 0.2"
            """;

        string package = CreatePackage(manifestText, "BusCam", glb);
        PackageBuildResult build = PackageBuilder.Build(package);
        Assert.True(build.Status == BuildStatus.Built, string.Join("; ", build.Diagnostics));

        byte[] outBytes = File.ReadAllBytes(Path.Combine(package, "_gerado", "modelo.glb"));
        GlbContainer outGlb = GlbContainer.Read(outBytes, "out.glb", new System.Collections.Generic.List<PackageDiagnostic>())!;
        Assert.Null(outGlb.Json["cameras"]);
        Assert.Null(outGlb.Json["nodes"]![camDriver]!["camera"]);
        Assert.Null(outGlb.Json["nodes"]![camRe]!["camera"]);

        string ini = File.ReadAllText(Path.Combine(_buses, "onibus-teste" + ShellGenerator.IniSuffix));
        Assert.Contains("[posDriverHead]", ini);
        Assert.Contains("[posDriverHumanoid]", ini);
        Assert.Contains("[posPassengerCam1]", ini);
        Assert.Contains("[leftMirror]", ini);
        Assert.Contains("[rightMirror]", ini);
        Assert.Contains("[middleMirror]", ini);
    }

    [Fact]
    public void RotarySelectorAndRockerSwitchParseStepAndWrapCorrectly()
    {
        TestGlb glb = SampleBus.Glb();
        glb.Node("SeletorFarol", new[] { -0.6f, 1.2f, 5.0f });
        glb.Node("SeletorCustom", new[] { -0.5f, 1.2f, 5.0f });
        glb.Node("SwitchInterna", new[] { -0.4f, 1.2f, 5.0f });

        string manifestText = PackageFolder.ValidManifest + """

            [[parametro]]
            nome = "painel.estagio"
            minimo = 0
            maximo = 3
            inicial = 0

            [[botao]]
            no = "SeletorFarol"
            nome = "Farol"
            tipo = "giratorio"
            acao = "seletor_farol"
            posicoes = 3
            giro_graus = 45
            giro_eixo = "y"

            [[botao]]
            no = "SeletorCustom"
            nome = "Modo"
            tipo = "giratorio"
            estado = "painel.estagio"
            posicoes = 4
            giro_graus = 30
            giro_eixo = "-z"

            [[botao]]
            no = "SwitchInterna"
            nome = "Luz Salão"
            tipo = "alternar"
            acao = "luz_interna_1"
            curso_mm = 2
            curso_eixo = "-y"
            giro_graus = 18
            giro_eixo = "x"
            """;

        string package = CreatePackage(manifestText, "BusRotary", glb);
        ManifestReadResult read = PackageManifestReader.Read(package);
        Assert.True(read.Succeeded, string.Join("; ", read.Diagnostics));
        Assert.Equal(3, read.Manifest!.Buttons!.Count);

        ButtonSection farol = read.Manifest.Buttons[0];
        Assert.Equal(ButtonKind.Rotary, farol.Kind);
        Assert.Equal(GameAction.HeadlightSelector, farol.Action);
        Assert.Equal(45, farol.RotateDeg);
        Assert.Equal(3, farol.Positions);
        Assert.Equal(0, farol.TravelMm);

        ButtonSection sw = read.Manifest.Buttons[2];
        Assert.Equal(ButtonKind.Toggle, sw.Kind);
        Assert.Equal(2, sw.TravelMm);
        Assert.Equal(18, sw.RotateDeg);

        StateRegistry registry = StateRegistry.Create(read.Manifest.Values);
        var farolLogic = new ButtonLogic(farol, registry);
        Assert.Equal(1, farolLogic.Press(+1, 0)!.Value.Position);
        Assert.Equal(2, farolLogic.Press(+1, 1)!.Value.Position);
        Assert.Equal(0, farolLogic.Press(+1, 2)!.Value.Position);
        Assert.Equal(2, farolLogic.Press(-1, 0)!.Value.Position);

        var customLogic = new ButtonLogic(read.Manifest.Buttons[1], registry);
        customLogic.Press(+1);
        customLogic.Press(+1);
        Assert.Equal(2, customLogic.Position);
        Assert.Equal(2, registry.Values[registry.IndexOf("painel.estagio")]);
        customLogic.Step(1.0);
        Assert.Equal(2.0, customLogic.Depth, 4);
    }
}
