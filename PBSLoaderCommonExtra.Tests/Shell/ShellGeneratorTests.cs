using System;
using System.Linq;
using System.Numerics;
using PBSLoaderCommonExtra.Core.Conversion;
using PBSLoaderCommonExtra.Core.Manifest;
using PBSLoaderCommonExtra.Core.Shell;
using Xunit;

namespace PBSLoaderCommonExtra.Tests.Shell;

public class ShellGeneratorTests
{
    static PackageManifest Manifest(bool steering = true) =>
        new(1, "caio-teste", "Caio Teste", "Autor", "1.0.0",
            new ModelSection("modelo.glb", ModelFront.PositiveZ),
            new ChassisSection(ChassisType.Rigid, 11000),
            new WheelsSection(0.5, "a", "b", "c", "d"),
            steering ? new SteeringWheelSection("v", 2.5) : null,
            Array.Empty<DoorSection>(), null, Array.Empty<PBSLoaderCommonExtra.Core.State.ValueDefinition>());

    static ModelLayout Layout(bool steering = true, params DoorLayout[] doors) =>
        new(new Vector3(-0.95f, 0.5f, 3.7f), new Vector3(0.95f, 0.5f, 3.7f),
            new Vector3(-0.95f, 0.5f, -2.3f), new Vector3(0.95f, 0.5f, -2.3f),
            steering ? new Vector3(-0.7f, 1.5f, 5.6f) : null,
            steering ? Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 4) : null,
            doors, 12, new Vector3(-1.25f, 0.2f, -5f), new Vector3(1.25f, 3f, 6.5f));

    static readonly DoorLayout[] Doors =
    {
        new(VehicleSide.Right, 1, DoorUse.Entrance, new[] { new Vector3(1.27f, 1.6f, 5.35f), new Vector3(1.27f, 1.6f, 4.85f) }),
        new(VehicleSide.Right, 2, DoorUse.Exit, new[] { new Vector3(1.27f, 1.6f, -0.5f) }),
        new(VehicleSide.Left, 1, DoorUse.Both, new[] { new Vector3(-1.27f, 1.6f, 1f) }),
    };

    [Fact]
    public void IniPointsToTheGeneratedFolderAndFiles()
    {
        ShellFiles shell = ShellGenerator.Generate(Manifest(), Layout(doors: Doors), "Caio Teste");

        Assert.Equal("caio-teste.extra.ini", shell.IniFileName);
        Assert.Contains("[mod]\r\nname=Caio Teste\r\nbusModVersion=2\r\n", shell.IniText);
        Assert.Contains("baseDir=Caio Teste/_gerado\r\n", shell.IniText);
        Assert.Contains("engine1auto=motor.txt\r\nengine1manual=motor_manual.txt\r\nwheels1=rodas.txt\r\nmodels1=modelo.txt\r\n", shell.IniText);
        Assert.Contains("[doors]\r\nrightdoor1=porta_d1.txt\r\nrightdoor2=porta_d2.txt\r\nleftdoor1=porta_e1.txt\r\n", shell.IniText);
        Assert.Contains("[data]\r\ntemplate=4x2\r\nmass1=11000\r\n", shell.IniText);
        Assert.Equal(new[] { "modelo.txt", "motor.txt", "motor_manual.txt", "porta_d1.txt", "porta_d2.txt", "porta_e1.txt", "rodas.txt" },
            shell.GeneratedFiles.Keys.OrderBy(k => k, StringComparer.Ordinal));
    }

    [Fact]
    public void CollisionBoxStartsAboveTheGround()
    {
        string ini = ShellGenerator.Generate(Manifest(), Layout(), "p").IniText;

        Assert.Contains("[collision1]\r\nposX=0\r\nposY=1.9\r\nposZ=0.75\r\nsizeX=2.5\r\nsizeY=2.2\r\nsizeZ=11.5\r\n", ini);
        Assert.Contains("[posCenterOfMass1]\r\nposX=0\r\nposY=0.6\r\nposZ=0.7\r\n", ini);
    }

    [Fact]
    public void FlatModelStillGetsACollisionBoxHalfAMeterTall()
    {
        ModelLayout flat = Layout() with { BoundsMin = new Vector3(-1, 0, -5), BoundsMax = new Vector3(1, 0.1f, 5) };

        Assert.Contains("sizeY=0.5\r\n", ShellGenerator.Generate(Manifest(), flat, "p").IniText);
    }

    [Fact]
    public void SteeringWheelGivesDriverHeadAndTilt()
    {
        ShellFiles shell = ShellGenerator.Generate(Manifest(), Layout(), "p");

        Assert.Contains("[posDriverHead]\r\nposX=-0.7\r\nposY=1.9\r\nposZ=5.2\r\n", shell.IniText);
        string model = shell.GeneratedFiles["modelo.txt"];
        Assert.Contains("[part1_gltf]\r\nmodel1=modelo.glb\r\n", model);
        Assert.Contains("[steering_wheel]\r\nposX=-0.7\r\nposY=1.5\r\nposZ=5.6\r\nrotX=-45\r\nrotY=0\r\nrotZ=0\r\n", model);
        Assert.Contains("totalTurningAngle=900\r\n", model);
    }

    [Fact]
    public void WithoutSteeringWheelThereIsNoDriverHeadNorSteeringSection()
    {
        ShellFiles shell = ShellGenerator.Generate(Manifest(steering: false), Layout(steering: false), "p");

        Assert.DoesNotContain("posDriverHead", shell.IniText);
        Assert.DoesNotContain("posDriverHumanoid", shell.IniText);
        Assert.DoesNotContain("steering_wheel", shell.GeneratedFiles["modelo.txt"]);
    }

    [Fact]
    public void DriverSeatEmitsDriverHumanoidPosition()
    {
        ShellFiles shell = ShellGenerator.Generate(Manifest(), Layout() with { DriverSeat = new Vector3(-0.69f, 1.15f, 5.1f) }, "p");

        Assert.Contains("[posDriverHumanoid]\r\nposX=-0.69\r\nposY=1.15\r\nposZ=5.1\r\n", shell.IniText);
    }

    [Fact]
    public void WheelsUseTheLayoutPositionsAndRadius()
    {
        string wheels = ShellGenerator.Generate(Manifest(), Layout(), "p").GeneratedFiles["rodas.txt"];

        Assert.Contains("[leftwheel1]\r\nposX=-0.95\r\nposY=0.5\r\nposZ=3.7\r\nmass=20\r\nradius=0.5\r\nwcenterx=-0.1\r\n", wheels);
        Assert.Contains("[rightwheel2]\r\nposX=0.95\r\nposY=0.5\r\nposZ=-2.3\r\n", wheels);
    }

    [Fact]
    public void DoorsOpenAtTheFloorWithHingesOnTheLeaves()
    {
        ShellFiles shell = ShellGenerator.Generate(Manifest(), Layout(doors: Doors), "p");

        string first = shell.GeneratedFiles["porta_d1.txt"];
        Assert.Contains("[rightdoor1]\r\nposX=1.27\r\nposY=0.26\r\nposZ=5.1\r\nisEntrance=1\r\nisExit=0\r\ngetPathsFromModel=1\r\n", first);
        Assert.Contains("[anim1_door1]\r\nposX=1.27\r\nposY=1.6\r\nposZ=5.35\r\n", first);
        Assert.Contains("[anim1_door2]\r\nposX=1.27\r\nposY=1.6\r\nposZ=4.85\r\n", first);
        Assert.Contains("isEntrance=0\r\nisExit=1\r\n", shell.GeneratedFiles["porta_d2.txt"]);
        Assert.Contains("[leftdoor1]", shell.GeneratedFiles["porta_e1.txt"]);
        Assert.Contains("isEntrance=1\r\nisExit=1\r\n", shell.GeneratedFiles["porta_e1.txt"]);
    }

    [Fact]
    public void EngineFilesHaveBothGearboxesAndWindowsLineEndings()
    {
        ShellFiles shell = ShellGenerator.Generate(Manifest(), Layout(), "p");

        Assert.Contains("[automatic_gearbox]\r\n", shell.GeneratedFiles["motor.txt"]);
        Assert.Contains("[manual_gearbox]\r\n", shell.GeneratedFiles["motor_manual.txt"]);
        Assert.Contains("[pos_ackerman]\r\nposY=0.5\r\nposZ=-2.3\r\n", shell.GeneratedFiles["motor_manual.txt"]);
        Assert.DoesNotContain("\n", shell.GeneratedFiles["motor.txt"].Replace("\r\n", ""));
    }

    [Theory]
    [InlineData(90, 30, 0)]
    [InlineData(-90, 10, 20)]
    [InlineData(90, -45, 45)]
    public void GimbalLockKeepsTheSameRotationWithZeroZ(float x, float y, float z)
    {
        static Quaternion Axis(Vector3 axis, float degrees) => Quaternion.CreateFromAxisAngle(axis, degrees * MathF.PI / 180);
        Quaternion original = Axis(Vector3.UnitY, y) * Axis(Vector3.UnitX, x) * Axis(Vector3.UnitZ, z);

        Vector3 euler = UnityEuler.FromQuaternion(original);
        Quaternion rebuilt = Axis(Vector3.UnitY, euler.Y) * Axis(Vector3.UnitX, euler.X) * Axis(Vector3.UnitZ, euler.Z);

        Assert.Equal(0f, euler.Z);
        Assert.True(MathF.Abs(Quaternion.Dot(original, rebuilt)) > 0.9999f, $"{euler}");
    }

    [Fact]
    public void NegativeZeroIsWrittenAsZero()
    {
        Assert.Equal("0", IniWriter.Number(-0.0));
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(30, 0, 0)]
    [InlineData(0, 90, 0)]
    [InlineData(0, 0, -45)]
    [InlineData(30, 40, 50)]
    [InlineData(-20, 170, 10)]
    public void EulerAnglesFollowUnityOrder(float x, float y, float z)
    {
        static Quaternion Axis(Vector3 axis, float degrees) => Quaternion.CreateFromAxisAngle(axis, degrees * MathF.PI / 180);
        Quaternion unity = Axis(Vector3.UnitY, y) * Axis(Vector3.UnitX, x) * Axis(Vector3.UnitZ, z);

        Vector3 euler = UnityEuler.FromQuaternion(unity);

        Assert.True(Vector3.Distance(new Vector3(x, y, z), euler) < 0.01f, $"esperado ({x}, {y}, {z}), veio {euler}");
    }
}
