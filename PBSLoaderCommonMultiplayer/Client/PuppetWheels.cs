using System;
using System.Collections.Generic;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Agrupa rodas (<c>_wheel_fl_</c>..) e braços de suspensão (<c>_wheel_suspension_fl_</c>..) de um <c>ModelSlot</c>:
    /// gira as rodas conforme a velocidade da seção, esterça o eixo dianteiro pelo <c>Steering</c> do snapshot e ajusta o
    /// curso vertical da suspensão mantendo os pneus encostados no solo em lombadas, rampas e curvas.
    /// </summary>
    internal sealed class PuppetWheels
    {
        const float MaxSteerDegrees = 36f;
        const float MinRadius = 0.25f;
        const float MaxRadius = 0.72f;
        const float MaxCompression = 0.18f;
        const float MaxDroop = 0.16f;
        const float RayStartAboveHub = 0.45f;
        const float RayExtraBelow = 0.45f;
        const float SuspensionDamp = 16f;
        const float SteerDamp = 14f;
        const float GroundCheckMaxDistance = 90f;

        sealed class WheelGroup
        {
            public readonly int Section;
            public readonly string Slot;
            public readonly bool Steers;
            public readonly List<Transform> WheelParts = new();
            public readonly List<Transform> SuspensionParts = new();
            public Transform? WheelPivot;
            public Transform? SuspensionPivot;
            public Vector3 RestLocalPosition;
            public float Radius = 0.48f;
            public float SpinDegrees;
            public float CurrentSteer;
            public float CurrentOffsetY;
            public bool Ready;

            public WheelGroup(int section, string slot, bool steers)
            {
                Section = section;
                Slot = slot;
                Steers = steers;
            }
        }

        readonly Dictionary<(int Section, string Slot), WheelGroup> _groups = new();
        readonly List<WheelGroup> _list = new();
        int _frameCounter;

        internal void Register(int section, WheelPart info, Transform partTransform)
        {
            (int, string) key = (section, info.Slot);
            if (!_groups.TryGetValue(key, out WheelGroup? group))
            {
                group = new WheelGroup(section, info.Slot, info.Steers);
                _groups[key] = group;
                _list.Add(group);
            }
            if (info.IsSuspension) group.SuspensionParts.Add(partTransform);
            else group.WheelParts.Add(partTransform);
        }

        /// <summary>Cria os pivôs no centro geométrico de cada roda após todas as peças do LOD serem montadas.</summary>
        internal void FinalizeRig(IReadOnlyList<GameObject> containers)
        {
            foreach (WheelGroup group in _list)
            {
                if (group.Section >= containers.Count || group.WheelParts.Count == 0) continue;
                Transform container = containers[group.Section].transform;

                bool hasBounds = false;
                Vector3 min = Vector3.zero, max = Vector3.zero;
                foreach (Transform part in group.WheelParts)
                {
                    if (part == null || part.WasCollected) continue;
                    MeshFilter? filter = part.GetComponent<MeshFilter>();
                    Mesh? mesh = filter != null ? filter.sharedMesh : null;
                    if (mesh == null) continue;
                    Bounds local = mesh.bounds;
                    Matrix4x4 toContainer = Matrix4x4.TRS(part.localPosition, part.localRotation, part.localScale);
                    foreach (Vector3 corner in Corners(local))
                    {
                        Vector3 p = toContainer.MultiplyPoint3x4(corner);
                        if (!hasBounds)
                        {
                            min = max = p;
                            hasBounds = true;
                        }
                        else
                        {
                            min = Vector3.Min(min, p);
                            max = Vector3.Max(max, p);
                        }
                    }
                }
                if (!hasBounds) continue;

                Vector3 center = (min + max) * 0.5f;
                group.RestLocalPosition = center;
                group.Radius = Mathf.Clamp((max.y - min.y) * 0.5f, MinRadius, MaxRadius);

                var pivotObj = new GameObject($"Roda_{group.Slot}");
                Transform pivot = pivotObj.transform;
                pivot.SetParent(container, false);
                pivot.localPosition = center;
                pivot.localRotation = Quaternion.identity;
                pivot.localScale = Vector3.one;
                foreach (Transform part in group.WheelParts)
                {
                    if (part == null || part.WasCollected) continue;
                    // Reparentamento em espaço local evita corrupção de escala negativa (-1) no SetParent(worldPositionStays: true).
                    Vector3 oldPos = part.localPosition;
                    Quaternion oldRot = part.localRotation;
                    Vector3 oldScale = part.localScale;
                    part.SetParent(pivot, worldPositionStays: false);
                    part.localPosition = oldPos - center;
                    part.localRotation = oldRot;
                    part.localScale = oldScale;
                }
                group.WheelPivot = pivot;

                if (group.SuspensionParts.Count > 0)
                {
                    var suspObj = new GameObject($"Suspensao_{group.Slot}");
                    Transform susp = suspObj.transform;
                    susp.SetParent(container, false);
                    susp.localPosition = Vector3.zero;
                    susp.localRotation = Quaternion.identity;
                    susp.localScale = Vector3.one;
                    foreach (Transform part in group.SuspensionParts)
                    {
                        if (part == null || part.WasCollected) continue;
                        Vector3 oldPos = part.localPosition;
                        Quaternion oldRot = part.localRotation;
                        Vector3 oldScale = part.localScale;
                        part.SetParent(susp, worldPositionStays: false);
                        part.localPosition = oldPos;
                        part.localRotation = oldRot;
                        part.localScale = oldScale;
                    }
                    group.SuspensionPivot = susp;
                }
                group.Ready = true;
            }
        }

        internal void Update(float dt, IReadOnlyList<SectionPose> poses, IReadOnlyList<GameObject> sections, sbyte steeringByte,
            float? distanceToCamera)
        {
            if (_list.Count == 0 || dt <= 0f) return;
            _frameCounter++;
            bool probeGround = (distanceToCamera ?? 0f) <= GroundCheckMaxDistance && (_frameCounter & 1) == 0;
            float targetSteer = (steeringByte / 127f) * MaxSteerDegrees;
            float steerLerp = Math.Min(1f, dt * SteerDamp);
            float suspLerp = Math.Min(1f, dt * SuspensionDamp);

            foreach (WheelGroup group in _list)
            {
                if (!group.Ready || group.WheelPivot == null || group.WheelPivot.WasCollected) continue;
                if (group.Section >= sections.Count || group.Section >= poses.Count) continue;
                Transform section = sections[group.Section].transform;
                if (section == null || section.WasCollected) continue;

                Vector3 velocity = LocalVehicleCapture.ToUnity(poses[group.Section].Velocity);
                float forwardSpeed = Vector3.Dot(velocity, section.forward);
                if (Math.Abs(forwardSpeed) > 0.02f)
                {
                    float deltaDeg = (forwardSpeed * dt / group.Radius) * Mathf.Rad2Deg;
                    group.SpinDegrees = (group.SpinDegrees + deltaDeg) % 360f;
                }

                if (group.Steers)
                    group.CurrentSteer = Mathf.Lerp(group.CurrentSteer, targetSteer, steerLerp);

                if (probeGround)
                {
                    float desiredY = SampleGroundOffset(section, group, sections);
                    group.CurrentOffsetY = Mathf.Lerp(group.CurrentOffsetY, desiredY, suspLerp);
                }
                else if ((distanceToCamera ?? 0f) > GroundCheckMaxDistance && Math.Abs(group.CurrentOffsetY) > 1e-3f)
                {
                    group.CurrentOffsetY = Mathf.Lerp(group.CurrentOffsetY, 0f, suspLerp);
                }

                group.WheelPivot.localPosition = group.RestLocalPosition + Vector3.up * group.CurrentOffsetY;
                group.WheelPivot.localRotation = group.Steers
                    ? Quaternion.Euler(0f, group.CurrentSteer, 0f) * Quaternion.Euler(group.SpinDegrees, 0f, 0f)
                    : Quaternion.Euler(group.SpinDegrees, 0f, 0f);

                if (group.SuspensionPivot != null && !group.SuspensionPivot.WasCollected)
                    group.SuspensionPivot.localPosition = Vector3.up * group.CurrentOffsetY;
            }
        }

        static float SampleGroundOffset(Transform section, WheelGroup group, IReadOnlyList<GameObject> ownSections)
        {
            Vector3 restWorld = section.TransformPoint(group.RestLocalPosition);
            Vector3 up = section.up;
            Vector3 origin = restWorld + up * RayStartAboveHub;
            float maxDist = RayStartAboveHub + group.Radius + RayExtraBelow;

            RaycastHit[] hits = Physics.RaycastAll(origin, -up, maxDist, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float bestDist = float.PositiveInfinity;
            bool found = false;
            foreach (RaycastHit hit in hits)
            {
                if (hit.collider == null || IsOwnCollider(hit.collider.transform, ownSections)) continue;
                if (hit.distance < bestDist)
                {
                    bestDist = hit.distance;
                    found = true;
                }
            }
            if (!found) return 0f;

            // Distância esperada do ponto de origem do raio até o chão em repouso = RayStartAboveHub + Radius.
            float restDist = RayStartAboveHub + group.Radius;
            float delta = restDist - bestDist;
            return Mathf.Clamp(delta, -MaxDroop, MaxCompression);
        }

        static bool IsOwnCollider(Transform t, IReadOnlyList<GameObject> ownSections)
        {
            for (int i = 0; i < ownSections.Count; i++)
            {
                GameObject s = ownSections[i];
                if (s != null && !s.WasCollected && t.IsChildOf(s.transform)) return true;
            }
            return false;
        }

        static IEnumerable<Vector3> Corners(Bounds b)
        {
            Vector3 min = b.min, max = b.max;
            yield return new Vector3(min.x, min.y, min.z);
            yield return new Vector3(min.x, min.y, max.z);
            yield return new Vector3(min.x, max.y, min.z);
            yield return new Vector3(min.x, max.y, max.z);
            yield return new Vector3(max.x, min.y, min.z);
            yield return new Vector3(max.x, min.y, max.z);
            yield return new Vector3(max.x, max.y, min.z);
            yield return new Vector3(max.x, max.y, max.z);
        }
    }
}
