using System.Collections.Generic;
using System.Numerics;
using PBSLoaderCommonExtra.Core.Manifest;

namespace PBSLoaderCommonExtra.Core.Conversion;

/// <summary>Uma porta já convertida: lado, número no lado, uso, posição de cada folha e configuração da animação.</summary>
public sealed record DoorLayout(
    VehicleSide Side,
    int Number,
    DoorUse Use,
    IReadOnlyList<Vector3> Leaves,
    DoorAnimation Animation = DoorAnimation.Rotate,
    double Angle1 = -90,
    double Angle2 = 90,
    double Time1 = 1.5,
    double Time2 = 0.8);

/// <summary>Uma parte do articulado depois da frente: rodas do eixo (ou dois eixos no superarticulado), pivô da junta, caixa e sanfona.</summary>
public sealed record PartLayout(
    Vector3 WheelLeft,
    Vector3 WheelRight,
    Vector3 Joint,
    Vector3 BoundsMin,
    Vector3 BoundsMax,
    Vector3? ArticulationStart = null,
    Vector3? ArticulationEnd = null,
    Vector3? Wheel2Left = null,
    Vector3? Wheel2Right = null);

/// <summary>Posição e rotação medidas no modelo convertido (usado em retrovisores).</summary>
public sealed record PoseLayout(Vector3 Position, Quaternion Rotation);

/// <summary>
/// Posições medidas no modelo convertido, em metros e na convenção do jogo (frente em +Z, esquerda do motorista em
/// −X, Y para cima), relativas à raiz do modelo. No articulado, a caixa é só da frente e <c>Parts</c> traz as outras.
/// </summary>
public sealed record ModelLayout(
    Vector3 WheelFrontLeft,
    Vector3 WheelFrontRight,
    Vector3 WheelRearLeft,
    Vector3 WheelRearRight,
    Vector3? SteeringWheel,
    Quaternion? SteeringWheelRotation,
    IReadOnlyList<DoorLayout> Doors,
    int SeatCount,
    Vector3 BoundsMin,
    Vector3 BoundsMax,
    IReadOnlyList<PartLayout>? Parts = null,
    Vector3? DriverHead = null,
    Vector3? PassengerCam = null,
    PoseLayout? LeftMirror = null,
    PoseLayout? RightMirror = null,
    PoseLayout? MiddleMirror = null,
    Vector3? WheelFront2Left = null,
    Vector3? WheelFront2Right = null,
    Vector3? WheelRear2Left = null,
    Vector3? WheelRear2Right = null,
    IReadOnlyList<StandingAreaPlan>? StandingAreas = null,
    Vector3? DriverSeat = null);
