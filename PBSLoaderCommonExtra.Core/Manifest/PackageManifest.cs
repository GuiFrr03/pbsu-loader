using System.Collections.Generic;

namespace PBSLoaderCommonExtra.Core.Manifest;

/// <summary>Direção da frente do ônibus no GLB exportado.</summary>
public enum ModelFront
{
    /// <summary>Frente em +Z, a convenção do glTF exportado pelo Blender.</summary>
    PositiveZ,

    /// <summary>Frente em −Z.</summary>
    NegativeZ,
}

/// <summary>Tipo de chassi.</summary>
public enum ChassisType
{
    /// <summary>Ônibus rígido 4x2 (2 eixos).</summary>
    Rigid,

    /// <summary>Ônibus rígido trucado 6x2 (1 eixo dianteiro + 2 traseiros).</summary>
    Rigid6x2,

    /// <summary>Ônibus rígido trucado frontal 6x2 (2 eixos dianteiros esterçantes + 1 traseiro, ex.: VW 26.280).</summary>
    TwinSteer6x2,

    /// <summary>Ônibus rígido trucado duplo 8x2 (2 eixos dianteiros esterçantes + 2 traseiros, ex.: DD).</summary>
    Rigid8x2,

    /// <summary>Articulado (3 eixos, 2 partes com 1 articulação).</summary>
    Articulated,

    /// <summary>Super articulado (4 eixos, 2 partes com 2 eixos no reboque; template <c>articulated_pusher_double</c>).</summary>
    SuperArticulated,

    /// <summary>Biarticulado (4 eixos, 3 partes com 2 articulações).</summary>
    BiArticulated,
}

/// <summary>Qual parte do articulado traciona.</summary>
public enum Traction
{
    /// <summary>Motor e eixo de tração na parte de trás (empurrador).</summary>
    Pusher,

    /// <summary>Motor e eixo de tração na parte da frente (puxador).</summary>
    Puller,
}

/// <summary>Lado do ônibus, do ponto de vista do motorista.</summary>
public enum VehicleSide
{
    /// <summary>Direito.</summary>
    Right,

    /// <summary>Esquerdo.</summary>
    Left,
}

/// <summary>Uso de uma porta pelos passageiros.</summary>
public enum DoorUse
{
    /// <summary>Só entrada.</summary>
    Entrance,

    /// <summary>Só saída.</summary>
    Exit,

    /// <summary>Entrada e saída.</summary>
    Both,
}

/// <summary>Sistema de som escolhido pelo pacote: clássico do jogo ou bancos do FMOD Studio (nunca os dois).</summary>
public enum SoundMode
{
    /// <summary>Sons clássicos do Proton Bus (embutidos do jogo ou um arquivo <c>sounds1.txt</c>).</summary>
    Classic,

    /// <summary>Bancos do FMOD Studio (<c>som/</c> e opcionalmente <c>som.toml</c>); os sons clássicos do ônibus ficam mudos.</summary>
    Fmod,
}

/// <summary>Seção <c>[som]</c>.</summary>
/// <param name="Mode">Sistema de som do pacote.</param>
/// <param name="ClassicFile">Arquivo <c>sounds1.txt</c> clássico relativo à pasta do pacote, ou null para os sons padrão do jogo (só no modo clássico).</param>
public sealed record SoundPackageSection(SoundMode Mode, string? ClassicFile = null);

/// <summary>Seção <c>[modelo]</c>.</summary>
/// <param name="File">Caminho do GLB, relativo à pasta do pacote.</param>
/// <param name="Front">Frente do ônibus no GLB.</param>
public sealed record ModelSection(string File, ModelFront Front);

/// <summary>Seção <c>[chassi]</c>.</summary>
/// <param name="Type">Tipo de chassi.</param>
/// <param name="MassKg">Massa em kg (no articulado, só a parte da frente).</param>
/// <param name="Traction">Qual parte traciona, no articulado.</param>
/// <param name="DirectionalRear">No trucado 6x2 e trucado duplo 8x2, se o último eixo traseiro é direcional.</param>
public sealed record ChassisSection(
    ChassisType Type,
    double MassKg,
    Traction Traction = Traction.Pusher,
    bool DirectionalRear = true);

/// <summary>Um item de <c>[[parte]]</c>: cada parte do articulado depois da frente, na ordem.</summary>
/// <param name="MassKg">Massa da parte, em kg.</param>
/// <param name="NodePrefix">Os nós do GLB cujo nome começa com este prefixo (e os filhos deles) são desta parte.</param>
/// <param name="LeftWheel">Nó da roda esquerda do 1º eixo desta parte.</param>
/// <param name="RightWheel">Nó da roda direita do 1º eixo desta parte.</param>
/// <param name="Joint">Nó no pivô da articulação entre esta parte e a anterior.</param>
/// <param name="LeftWheel2">Nó da roda esquerda do 2º eixo do reboque (só no super articulado).</param>
/// <param name="RightWheel2">Nó da roda direita do 2º eixo do reboque (só no super articulado).</param>
public sealed record PartSection(
    double MassKg,
    string NodePrefix,
    string LeftWheel,
    string RightWheel,
    string Joint,
    string? LeftWheel2 = null,
    string? RightWheel2 = null);

/// <summary>Seção <c>[rodas]</c>: raio e o nó de cada roda no GLB.</summary>
public sealed record WheelsSection(
    double RadiusM,
    string FrontLeft,
    string FrontRight,
    string RearLeft,
    string RearRight,
    string? Front2Left = null,
    string? Front2Right = null,
    string? Rear2Left = null,
    string? Rear2Right = null);

/// <summary>Seção <c>[volante]</c>.</summary>
/// <param name="Node">Nó do volante no GLB.</param>
/// <param name="Turns">Voltas de batente a batente.</param>
public sealed record SteeringWheelSection(string Node, double Turns);

/// <summary>Como a porta se movimenta ao abrir e fechar.</summary>
public enum DoorAnimation
{
    /// <summary>Gira em torno do pivô de cada folha (<c>angulo_1</c> / <c>angulo_2</c>).</summary>
    Rotate,

    /// <summary>Desliza ao longo do ônibus (porta BRT / correr; <c>deslocamento_1</c> / <c>deslocamento_2</c> em metros).</summary>
    Slide,

    /// <summary>Sem movimento automático: o criador anima a porta por <c>[[clipe]]</c> ligado a <c>jogo.porta_d1</c>...</summary>
    Clip,
}

/// <summary>Um item de <c>[[portas]]</c>.</summary>
/// <param name="Side">Lado.</param>
/// <param name="Leaves">Nós das folhas no GLB (uma ou duas).</param>
/// <param name="Use">Uso pelos passageiros.</param>
/// <param name="Animation">Tipo de movimento das folhas.</param>
/// <param name="Angle1">Ângulo da folha 1 em graus (no modo girar).</param>
/// <param name="Angle2">Ângulo da folha 2 em graus (no modo girar).</param>
/// <param name="Slide1M">Deslocamento da folha 1 em metros ao longo do ônibus (no modo deslizante).</param>
/// <param name="Slide2M">Deslocamento da folha 2 em metros ao longo do ônibus (no modo deslizante).</param>
/// <param name="Time1">Tempo da folha 1 em segundos.</param>
/// <param name="Time2">Tempo da folha 2 em segundos.</param>
public sealed record DoorSection(
    VehicleSide Side,
    IReadOnlyList<string> Leaves,
    DoorUse Use,
    DoorAnimation Animation = DoorAnimation.Rotate,
    double Angle1 = -90,
    double Angle2 = 90,
    double Slide1M = -0.65,
    double Slide2M = 0.65,
    double Time1 = 1.5,
    double Time2 = 0.8);

/// <summary>Seção <c>[bancos]</c>.</summary>
/// <param name="Prefix">Todo nó cujo nome começa com este prefixo vira um banco.</param>
public sealed record SeatsSection(string Prefix);

/// <summary>Seção <c>[banco_motorista]</c>: nó opcional do GLB com a posição do personagem motorista sentado.</summary>
/// <param name="Node">Nome do nó no GLB.</param>
public sealed record DriverSeatSection(string Node);

/// <summary>Seção <c>[skins]</c>.</summary>
/// <param name="Folder">Pasta das skins (com arquivos <c>.txt</c> e imagens), relativa à pasta do pacote.</param>
public sealed record SkinsSection(string Folder);

/// <summary>Seção <c>[cameras]</c>: nós opcionais do GLB para cabeça do motorista, passageiro e retrovisores.</summary>
public sealed record CamerasSection(
    string? DriverHead = null,
    string? PassengerCam = null,
    string? LeftMirror = null,
    string? RightMirror = null,
    string? MiddleMirror = null);

/// <summary>Um item de <c>[[monitor]]</c>: câmera ao vivo renderizada numa malha do painel (ré, porta, salão).</summary>
public sealed record MonitorSection(
    string ScreenNode,
    string CameraNode,
    string When,
    int WidthPx = 512,
    int HeightPx = 256,
    double FovDeg = 90,
    double RefreshHz = 15,
    bool FlipHorizontal = false);

/// <summary>Um item de <c>[[area_em_pe]]</c>: malha 3D lisa usada para distribuir passageiros em pé no ônibus.</summary>
/// <param name="Node">Nó do GLB com a malha da área (fica oculta no jogo).</param>
/// <param name="SpacingM">Espaçamento mínimo entre passageiros em pé, em metros.</param>
/// <param name="BeforeTurnstile">Se os lugares desta área ficam antes da catraca.</param>
/// <param name="Part">Parte do ônibus (0 = frente/rígido, 1 = 1º reboque, 2 = 2º reboque).</param>
public sealed record StandingAreaSection(
    string Node,
    double SpacingM = 0.50,
    bool BeforeTurnstile = false,
    int Part = 0);

/// <summary>
/// O <c>pacote.toml</c> de um ônibus Extra, já validado. <c>Values</c> são os estados e parâmetros declarados em
/// <c>[[estado]]</c> e <c>[[parametro]]</c> (lista vazia quando não há); <c>Parts</c>, as partes do articulado depois
/// da frente (vazia no rígido); <c>Buttons</c>, <c>Animations</c> e <c>Clips</c>, os <c>[[botao]]</c>, <c>[[animar]]</c> e
/// <c>[[clipe]]</c>.
/// </summary>
public sealed record PackageManifest(
    int Format,
    string Id,
    string Name,
    string Author,
    string Version,
    ModelSection Model,
    ChassisSection Chassis,
    WheelsSection Wheels,
    SteeringWheelSection? SteeringWheel,
    IReadOnlyList<DoorSection> Doors,
    SeatsSection? Seats,
    IReadOnlyList<State.ValueDefinition> Values,
    IReadOnlyList<PartSection>? Parts = null,
    IReadOnlyList<Interaction.ButtonSection>? Buttons = null,
    IReadOnlyList<Interaction.AnimationSection>? Animations = null,
    IReadOnlyList<Interaction.ClipSection>? Clips = null,
    IReadOnlyList<Screens.ScreenSection>? Screens = null,
    SoundPackageSection? Sound = null,
    IReadOnlyList<Interaction.LightSection>? Lights = null,
    SkinsSection? Skins = null,
    CamerasSection? Cameras = null,
    IReadOnlyList<MonitorSection>? Monitors = null,
    IReadOnlyList<StandingAreaSection>? StandingAreas = null,
    DriverSeatSection? DriverSeat = null);
