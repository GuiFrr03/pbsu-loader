using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using PBSLoaderCommonExtra.Core.Conversion;
using PBSLoaderCommonExtra.Core.Manifest;
using PBSLoaderCommonExtra.Core.Rendering;
using System.Text.Json;

namespace PBSLoaderCommonExtra.Core.Shell;

/// <summary>Arquivos da casca: o <c>.ini</c> que vai para <c>buses/</c> e os auxiliares que vão para <c>_gerado/</c>.</summary>
/// <param name="IniFileName">Nome do <c>.ini</c> na pasta <c>buses</c>.</param>
/// <param name="IniText">Conteúdo do <c>.ini</c>.</param>
/// <param name="GeneratedFiles">Nome do arquivo em <c>_gerado/</c> e conteúdo.</param>
public sealed record ShellFiles(string IniFileName, string IniText, IReadOnlyDictionary<string, string> GeneratedFiles);

/// <summary>
/// Gera a casca de mod de ônibus que o jogo monta (formato <c>busModVersion=2</c>, conferido na E0 com linha e
/// passageiros funcionando).
/// </summary>
public static class ShellGenerator
{
    /// <summary>Sufixo dos <c>.ini</c> que o Extra gera; só esses ele pode apagar.</summary>
    public const string IniSuffix = ".extra.ini";

    /// <summary>Pasta, dentro do pacote, onde ficam os arquivos gerados.</summary>
    public const string GeneratedFolder = "_gerado";

    /// <summary>Nome do modelo convertido em <c>_gerado/</c>.</summary>
    public const string ModelFile = "modelo.glb";

    /// <summary>Plano das áreas de passageiros em pé gerado em <c>_gerado/</c>.</summary>
    public const string StandingAreasFile = "lugares_em_pe.json";

    const float SuspensionDistanceM = 0.4f;

    // Com a suspensão comprimida a carroceria desce até o curso dela; a caixa de colisão precisa ficar acima disso com
    // folga, senão encosta no chão e o ônibus se apoia nela e não anda. Ônibus de piso baixo ficam sem colisão nessa
    // faixa até a etapa de física cuidar da colisão.
    const float CollisionGroundGapM = SuspensionDistanceM + 0.4f;

    // Distância do pivô a cada ponta da articulação (articulationN_start/end), ao longo do ônibus.
    const float ArticulationHalfLengthM = 0.3f;

    /// <summary>
    /// Guinada máxima entre duas partes para a qual as caixas de colisão não se tocam; o <c>limite_graus</c> do
    /// <c>fisica.toml</c> não passa disso.
    /// </summary>
    public const float MaxArticulationDegrees = 55f;

    // Arfagem entre as partes que a folga também cobre (a tração do empurrador levanta o reboque alguns graus).
    const float ArticulationPitchDegrees = 5f;
    const float ArticulationMarginM = 0.1f;

    // Onde fica o centro de massa de uma parte entre a junta (0) e o eixo dela (1). O peso que fica na junta pesa na
    // traseira da parte da frente, atrás do eixo dela, e alivia o eixo dianteiro. No empurrador o motor está no reboque
    // e o centro de massa fica praticamente sobre o eixo (o articulado nativo usa 0,91).
    const float PusherTrailerAxleShare = 0.9f;
    const float PartAxleShare = 0.7f;

    const float WheelMassKg = 20f;
    const float WheelCenterOffsetM = 0.1f;

    /// <summary>
    /// Gera a casca do pacote que está na pasta <paramref name="packageFolderName"/> de <c>buses</c>; com
    /// <paramref name="materials"/>, grava também o plano de materiais que o mod aplica no jogo. Quando o pacote usa
    /// som clássico com arquivo próprio (<paramref name="classicSoundText"/>), grava o arquivo em <c>_gerado/</c> e
    /// aponta <c>sounds1</c> para ele.
    /// </summary>
    public static ShellFiles Generate(PackageManifest manifest, ModelLayout layout, string packageFolderName,
        IReadOnlyList<MaterialPlan>? materials = null, string? classicSoundText = null, string? skinsFolder = null)
    {
        bool useClassicFile = manifest.Sound?.Mode == SoundMode.Classic && classicSoundText is not null;
        var files = new Dictionary<string, string>
        {
            ["modelo.txt"] = ModelText(manifest, layout),
            ["rodas.txt"] = WheelsText(manifest, layout),
            ["motor.txt"] = EngineText(layout, EngineDefaults.Automatic),
            ["motor_manual.txt"] = EngineText(layout, EngineDefaults.Manual),
        };
        if (useClassicFile) files[ClassicSoundRewriter.GeneratedFileName] = classicSoundText!;
        foreach (DoorLayout door in layout.Doors) files[DoorFileName(door)] = DoorText(door, GroundY(manifest, layout));
        if (materials is not null) files[ExtraShaders.PlanFile] = JsonSerializer.Serialize(materials);
        if (layout.StandingAreas is { Count: > 0 } standingAreas) files[StandingAreasFile] = JsonSerializer.Serialize(standingAreas);

        return new ShellFiles(manifest.Id + IniSuffix, IniText(manifest, layout, packageFolderName, useClassicFile, skinsFolder), files);
    }

    static string IniText(PackageManifest manifest, ModelLayout layout, string packageFolderName, bool useClassicFile, string? skinsFolder)
    {
        var ini = new IniWriter()
            .Section("mod").Key("name", manifest.Name).Key("busModVersion", "2")
            .Section("config")
            .Key("baseDir", packageFolderName + "/" + GeneratedFolder)
            .Key("engine1auto", "motor.txt").Key("engine1manual", "motor_manual.txt")
            .Key("wheels1", "rodas.txt").Key("models1", "modelo.txt");
        if (useClassicFile) ini.Key("sounds1", ClassicSoundRewriter.GeneratedFileName);
        if (!string.IsNullOrWhiteSpace(skinsFolder)) ini.Key("skins", "../" + skinsFolder.Replace('\\', '/').Trim('/'));

        ini.Section("doors");
        foreach (DoorLayout door in layout.Doors) ini.Key(DoorSectionName(door), DoorFileName(door));

        float ground = GroundY(manifest, layout);
        float centerOfMassY = ground + (float)manifest.Wheels.RadiusM + 0.1f;
        IReadOnlyList<PartLayout> parts = layout.Parts ?? Array.Empty<PartLayout>();
        IReadOnlyList<PartSection> partSections = manifest.Parts ?? Array.Empty<PartSection>();

        ini.Section("data").Key("template", Template(manifest.Chassis)).Key("mass1", manifest.Chassis.MassKg);
        for (int i = 0; i < parts.Count; i++) ini.Key($"mass{i + 2}", partSections[i].MassKg);

        List<(Vector3 Min, Vector3 Max)> boxes = CollisionBoxes(layout, ground);
        ini.Section("posCenterOfMass1").Position(new Vector3(0, centerOfMassY, AxlesMiddleZ(layout)));
        CollisionBox(ini, 1, boxes[0]);
        for (int i = 0; i < parts.Count; i++)
        {
            PartLayout part = parts[i];
            float axleZ = part.Wheel2Left is Vector3 w2l && part.Wheel2Right is Vector3 w2r
                ? (part.WheelLeft.Z + part.WheelRight.Z + w2l.Z + w2r.Z) / 4
                : (part.WheelLeft.Z + part.WheelRight.Z) / 2;
            float share = manifest.Chassis.Traction == Traction.Pusher ? PusherTrailerAxleShare : PartAxleShare;
            ini.Section($"posCenterOfMass{i + 2}").Position(new Vector3(0, centerOfMassY, part.Joint.Z + (axleZ - part.Joint.Z) * share));
            CollisionBox(ini, i + 2, boxes[i + 1]);
            Vector3 artStart = part.ArticulationStart ?? (part.Joint + new Vector3(0, 0, ArticulationHalfLengthM));
            Vector3 artEnd = part.ArticulationEnd ?? (part.Joint - new Vector3(0, 0, ArticulationHalfLengthM));
            ini.Section($"posJoint{i + 1}").Position(part.Joint)
                .Section($"articulation{i + 1}_start").Position(artStart)
                .Section($"articulation{i + 1}_end").Position(artEnd);
        }

        if (layout.DriverHead is Vector3 driverHead)
            ini.Section("posDriverHead").Position(driverHead);
        else if (layout.SteeringWheel is Vector3 steering)
            ini.Section("posDriverHead").Position(steering + new Vector3(0, 0.4f, -0.4f));

        if (layout.DriverSeat is Vector3 driverSeat)
            ini.Section("posDriverHumanoid").Position(driverSeat);

        if (layout.PassengerCam is Vector3 passengerCam)
            ini.Section("posPassengerCam1").Position(passengerCam);
        WriteMirror(ini, "leftMirror", layout.LeftMirror);
        WriteMirror(ini, "rightMirror", layout.RightMirror);
        WriteMirror(ini, "middleMirror", layout.MiddleMirror);
        return ini.ToString();
    }

    static void WriteMirror(IniWriter ini, string section, PoseLayout? mirror)
    {
        if (mirror is not { } m) return;
        Vector3 euler = UnityEuler.FromQuaternion(m.Rotation);
        ini.Section(section).Position(m.Position).Key("rotX", euler.X).Key("rotY", euler.Y).Key("rotZ", euler.Z);
    }

    /// <summary>Template do jogo para o chassi: eixos, partes e tração.</summary>
    internal static string Template(ChassisSection chassis) => chassis.Type switch
    {
        ChassisType.Rigid6x2 => chassis.DirectionalRear ? "6x2" : "6x2_nodirectional",
        ChassisType.TwinSteer6x2 => "6x2_nodirectional",
        ChassisType.Rigid8x2 => chassis.DirectionalRear ? "8x2" : "8x2_nodirectional",
        ChassisType.Articulated => chassis.Traction == Traction.Puller ? "articulated_puller" : "articulated_pusher",
        ChassisType.SuperArticulated => "articulated_pusher_double",
        ChassisType.BiArticulated => "biarticulated",
        _ => "4x2",
    };

    static List<(Vector3 Min, Vector3 Max)> CollisionBoxes(ModelLayout layout, float ground)
    {
        var boxes = new List<(Vector3 Min, Vector3 Max)> { Lifted(layout.BoundsMin, layout.BoundsMax, ground) };
        foreach (PartLayout part in layout.Parts ?? Array.Empty<PartLayout>()) boxes.Add(Lifted(part.BoundsMin, part.BoundsMax, ground));
        IReadOnlyList<PartLayout> parts = layout.Parts ?? Array.Empty<PartLayout>();
        for (int i = 0; i < parts.Count; i++) ClearJoint(boxes, i, parts[i].Joint);
        return boxes;
    }

    static (Vector3 Min, Vector3 Max) Lifted(Vector3 min, Vector3 max, float ground)
    {
        float bottom = Math.Max(min.Y, ground + CollisionGroundGapM);
        return (min with { Y = bottom }, max with { Y = Math.Max(max.Y, bottom + 0.5f) });
    }

    // A junta do jogo deixa as partes colidirem entre si: a caixa da frente termina no pivô e a de trás começa atrás
    // dele o bastante para a quina dela, girando até MaxArticulationDegrees (e arfando), não entrar na outra, e vice-versa.
    static void ClearJoint(List<(Vector3 Min, Vector3 Max)> boxes, int front, Vector3 joint)
    {
        (Vector3 frontMin, Vector3 frontMax) = boxes[front];
        (Vector3 rearMin, Vector3 rearMax) = boxes[front + 1];
        frontMin.Z = Math.Clamp(joint.Z, frontMin.Z, frontMax.Z);
        float ahead = frontMin.Z - joint.Z;

        float halfWidth = new[] { frontMin.X, frontMax.X, rearMin.X, rearMax.X }.Max(MathF.Abs);
        float height = Math.Max(frontMax.Y, rearMax.Y) - joint.Y;
        float yaw = MaxArticulationDegrees * MathF.PI / 180, pitch = ArticulationPitchDegrees * MathF.PI / 180;
        float swing = halfWidth * MathF.Sin(yaw) + height * MathF.Sin(pitch);
        float behind = Math.Max(Math.Max((swing - ahead) / MathF.Cos(yaw), swing - ahead * MathF.Cos(yaw)), 0) + ArticulationMarginM;

        rearMax.Z = Math.Max(Math.Min(rearMax.Z, joint.Z - behind), rearMin.Z + 0.5f);
        boxes[front] = (frontMin, frontMax);
        boxes[front + 1] = (rearMin, rearMax);
    }

    static void CollisionBox(IniWriter ini, int part, (Vector3 Min, Vector3 Max) box)
    {
        Vector3 center = (box.Min + box.Max) / 2;
        Vector3 size = box.Max - box.Min;
        ini.Section($"collision{part}").Position(center).Key("sizeX", size.X).Key("sizeY", size.Y).Key("sizeZ", size.Z);
    }

    static string ModelText(PackageManifest manifest, ModelLayout layout)
    {
        var text = new IniWriter().Section("part1_gltf").Key("model1", ModelFile);
        if (manifest.SteeringWheel is { } steering && layout.SteeringWheel is Vector3 position)
        {
            Vector3 euler = UnityEuler.FromQuaternion(layout.SteeringWheelRotation ?? Quaternion.Identity);
            text.Section("steering_wheel").Position(position)
                .Key("rotX", euler.X).Key("rotY", euler.Y).Key("rotZ", euler.Z)
                .Key("rotate_on_X", "0").Key("rotate_on_Y", "1").Key("rotate_on_z", "0")
                .Key("totalTurningAngle", steering.Turns * 360);
        }

        return text.ToString();
    }

    static string WheelsText(PackageManifest manifest, ModelLayout layout)
    {
        var text = new IniWriter();
        Wheel(text, "leftwheel1", layout.WheelFrontLeft, manifest, -WheelCenterOffsetM);
        Wheel(text, "rightwheel1", layout.WheelFrontRight, manifest, WheelCenterOffsetM);
        if (manifest.Chassis.Type == ChassisType.Rigid8x2 && layout.WheelFront2Left is Vector3 f2l && layout.WheelFront2Right is Vector3 f2r)
        {
            Wheel(text, "leftwheel2", f2l, manifest, -WheelCenterOffsetM);
            Wheel(text, "rightwheel2", f2r, manifest, WheelCenterOffsetM);
            Wheel(text, "leftwheel3", layout.WheelRearLeft, manifest, -WheelCenterOffsetM);
            Wheel(text, "rightwheel3", layout.WheelRearRight, manifest, WheelCenterOffsetM);
            if (layout.WheelRear2Left is Vector3 r2l && layout.WheelRear2Right is Vector3 r2r)
            {
                Wheel(text, "leftwheel4", r2l, manifest, -WheelCenterOffsetM);
                Wheel(text, "rightwheel4", r2r, manifest, WheelCenterOffsetM);
            }
        }
        else
        {
            Wheel(text, "leftwheel2", layout.WheelRearLeft, manifest, -WheelCenterOffsetM);
            Wheel(text, "rightwheel2", layout.WheelRearRight, manifest, WheelCenterOffsetM);
            if (manifest.Chassis.Type == ChassisType.Rigid6x2 && layout.WheelRear2Left is Vector3 r2l && layout.WheelRear2Right is Vector3 r2r)
            {
                Wheel(text, "leftwheel3", r2l, manifest, -WheelCenterOffsetM);
                Wheel(text, "rightwheel3", r2r, manifest, WheelCenterOffsetM);
            }
            else if (manifest.Chassis.Type == ChassisType.TwinSteer6x2 && layout.WheelFront2Left is Vector3 tf2l && layout.WheelFront2Right is Vector3 tf2r)
            {
                Wheel(text, "leftwheel3", tf2l, manifest, -WheelCenterOffsetM);
                Wheel(text, "rightwheel3", tf2r, manifest, WheelCenterOffsetM);
            }

            IReadOnlyList<PartLayout> parts = layout.Parts ?? Array.Empty<PartLayout>();
            int nextWheel = 3;
            for (int i = 0; i < parts.Count; i++)
            {
                Wheel(text, $"leftwheel{nextWheel}", parts[i].WheelLeft, manifest, -WheelCenterOffsetM);
                Wheel(text, $"rightwheel{nextWheel}", parts[i].WheelRight, manifest, WheelCenterOffsetM);
                nextWheel++;
                if (parts[i].Wheel2Left is Vector3 p2l && parts[i].Wheel2Right is Vector3 p2r)
                {
                    Wheel(text, $"leftwheel{nextWheel}", p2l, manifest, -WheelCenterOffsetM);
                    Wheel(text, $"rightwheel{nextWheel}", p2r, manifest, WheelCenterOffsetM);
                    nextWheel++;
                }
            }
        }

        return text.ToString();
    }

    static void Wheel(IniWriter text, string section, Vector3 position, PackageManifest manifest, float centerOffset) =>
        text.Section(section).Position(position)
            .Key("mass", WheelMassKg).Key("radius", manifest.Wheels.RadiusM).Key("wcenterx", centerOffset)
            .Key("suspensionDistance", SuspensionDistanceM).Key("suspensionAnchor", 0.3)
            .Key("springRate", 252257).Key("damperRate", 25215).Key("groundPenetration", 0.01);

    static string EngineText(ModelLayout layout, string gearbox)
    {
        float rearAxleZ = (layout.WheelRearLeft.Z + layout.WheelRearRight.Z) / 2;
        float wheelY = (layout.WheelRearLeft.Y + layout.WheelRearRight.Y) / 2;
        string fixedPart = (EngineDefaults.Engine + gearbox + EngineDefaults.Driveline).Replace("\r\n", "\n").Replace("\n", "\r\n");
        return fixedPart + new IniWriter().Section("pos_ackerman").Key("posY", wheelY).Key("posZ", rearAxleZ);
    }

    static string DoorText(DoorLayout door, float ground)
    {
        Vector3 floor = new(door.Leaves.Average(l => l.X), ground + 0.26f, door.Leaves.Average(l => l.Z));
        double rotate1 = door.Animation == DoorAnimation.Rotate ? door.Angle1 : 0;
        double rotate2 = door.Animation == DoorAnimation.Rotate ? door.Angle2 : 0;
        var text = new IniWriter().Section(DoorSectionName(door)).Position(floor)
            .Key("isEntrance", door.Use is DoorUse.Entrance or DoorUse.Both ? "1" : "0")
            .Key("isExit", door.Use is DoorUse.Exit or DoorUse.Both ? "1" : "0")
            .Key("getPathsFromModel", "1").Key("maxPathsToCheck", "30")
            .Key("anim_type", "1").Key("anim_rotate_1", rotate1).Key("anim_rotate_2", rotate2)
            .Key("anim_time_1", door.Time1).Key("anim_time_2", door.Time2);
        for (int leaf = 0; leaf < door.Leaves.Count; leaf++)
            text.Section($"anim1_door{leaf + 1}").Position(door.Leaves[leaf]);
        return text.ToString();
    }

    static string DoorSectionName(DoorLayout door) => $"{(door.Side == VehicleSide.Right ? "right" : "left")}door{door.Number}";

    static string DoorFileName(DoorLayout door) => $"porta_{(door.Side == VehicleSide.Right ? "d" : "e")}{door.Number}.txt";

    /// <summary>Altura do chão no modelo: centro das rodas menos o raio.</summary>
    static float GroundY(PackageManifest manifest, ModelLayout layout) =>
        new[] { layout.WheelFrontLeft, layout.WheelFrontRight, layout.WheelRearLeft, layout.WheelRearRight }.Average(w => w.Y)
        - (float)manifest.Wheels.RadiusM;

    static float AxlesMiddleZ(ModelLayout layout) =>
        (layout.WheelFrontLeft.Z + layout.WheelFrontRight.Z + layout.WheelRearLeft.Z + layout.WheelRearRight.Z) / 4;
}
