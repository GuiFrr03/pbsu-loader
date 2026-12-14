using System;
using System.Collections.Generic;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Agrupa as peças de cada folha de porta (<c>_rdoor_1x1_</c>, <c>_ldoor_2x2_</c>..) de um <c>ModelSlot</c> sob um
    /// pivô na dobradiça externa e anima a abertura/fechamento suavemente conforme a máscara <c>DoorsOpenMask</c> do snapshot.
    /// </summary>
    internal sealed class PuppetDoors
    {
        const float OpenAngleDegrees = 85f;
        const float OpenSpeedPerSecond = 0.85f;

        sealed class DoorLeaf
        {
            public readonly int Section;
            public readonly DoorPart Info;
            public readonly List<Transform> Parts = new();
            public Transform? Pivot;
            public Vector3 CenterInSection;
            public Vector3 MinInSection;
            public Vector3 MaxInSection;
            public bool HasBounds;
            public float OpenSign;
            public bool Ready;

            public DoorLeaf(int section, DoorPart info)
            {
                Section = section;
                Info = info;
            }
        }

        sealed class DoorGroup
        {
            public readonly bool IsLeft;
            public readonly int DoorNumber;
            public readonly List<DoorLeaf> Leaves = new();
            public int MaskBit = -1;
            public float Progress;

            public DoorGroup(bool isLeft, int doorNumber)
            {
                IsLeft = isLeft;
                DoorNumber = doorNumber;
            }
        }

        readonly Dictionary<(int Section, bool IsLeft, int DoorNumber, int Leaf), DoorLeaf> _leaves = new();
        readonly List<DoorGroup> _groups = new();

        internal void Register(int section, DoorPart info, Transform partTransform)
        {
            (int, bool, int, int) key = (section, info.IsLeft, info.DoorNumber, info.Leaf);
            if (!_leaves.TryGetValue(key, out DoorLeaf? leaf))
            {
                leaf = new DoorLeaf(section, info);
                _leaves[key] = leaf;
                DoorGroup? group = _groups.Find(g => g.IsLeft == info.IsLeft && g.DoorNumber == info.DoorNumber);
                if (group == null)
                {
                    group = new DoorGroup(info.IsLeft, info.DoorNumber);
                    _groups.Add(group);
                }
                group.Leaves.Add(leaf);
            }
            leaf.Parts.Add(partTransform);
        }

        /// <summary>
        /// Ordena as portas na mesma convenção do jogo (direitas R1..R6, depois esquerdas L1..L6) para casar bit a bit com
        /// <c>DoorsOpenMask</c>, e posiciona cada folha na borda externa de dobradiça.
        /// </summary>
        internal void FinalizeRig(IReadOnlyList<GameObject> containers)
        {
            if (_groups.Count == 0) return;
            _groups.Sort((a, b) => a.IsLeft != b.IsLeft ? a.IsLeft.CompareTo(b.IsLeft) : a.DoorNumber.CompareTo(b.DoorNumber));

            for (int bit = 0; bit < _groups.Count; bit++)
            {
                DoorGroup group = _groups[bit];
                group.MaskBit = bit < 8 ? bit : -1;

                // Calcula a caixa combinada de cada folha no espaço da seção para achar o lado da dobradiça.
                foreach (DoorLeaf leaf in group.Leaves) ComputeBounds(leaf);
                List<DoorLeaf> valid = group.Leaves.FindAll(l => l.HasBounds && l.Section < containers.Count);
                if (valid.Count == 0) continue;

                float groupMidZ = 0f;
                foreach (DoorLeaf leaf in valid) groupMidZ += leaf.CenterInSection.z;
                groupMidZ /= valid.Count;

                foreach (DoorLeaf leaf in valid)
                {
                    // Em portas de duas folhas, a folha dianteira articula em maxZ e a traseira em minZ (ambas abrem para dentro).
                    bool isFrontLeaf = valid.Count == 1 || leaf.CenterInSection.z >= groupMidZ;
                    float hingeX = leaf.Info.IsLeft ? leaf.MinInSection.x : leaf.MaxInSection.x;
                    float hingeY = leaf.CenterInSection.y;
                    float hingeZ = isFrontLeaf ? leaf.MaxInSection.z : leaf.MinInSection.z;

                    // Sistema mão-esquerda do Unity: nas portas direitas, -Y na folha dianteira (maxZ) e +Y na traseira (minZ)
                    // abrem para fora (+X), igual ao anim_rotate_1=-90 / anim_rotate_2=90 dos mods clássicos.
                    leaf.OpenSign = leaf.Info.IsLeft
                        ? (isFrontLeaf ? 1f : -1f)
                        : (isFrontLeaf ? -1f : 1f);

                    Transform container = containers[leaf.Section].transform;
                    var pivotObj = new GameObject($"Porta_{(leaf.Info.IsLeft ? "L" : "R")}{leaf.Info.DoorNumber}x{leaf.Info.Leaf}");
                    Transform pivot = pivotObj.transform;
                    pivot.SetParent(container, false);
                    Vector3 hinge = new(hingeX, hingeY, hingeZ);
                    pivot.localPosition = hinge;
                    pivot.localRotation = Quaternion.identity;
                    pivot.localScale = Vector3.one;
                    foreach (Transform part in leaf.Parts)
                    {
                        if (part == null || part.WasCollected) continue;
                        Vector3 oldPos = part.localPosition;
                        Quaternion oldRot = part.localRotation;
                        Vector3 oldScale = part.localScale;
                        part.SetParent(pivot, worldPositionStays: false);
                        part.localPosition = oldPos - hinge;
                        part.localRotation = oldRot;
                        part.localScale = oldScale;
                    }
                    leaf.Pivot = pivot;
                    leaf.Ready = true;
                }
            }
        }

        internal void Update(float dt, byte doorsOpenMask)
        {
            if (_groups.Count == 0 || dt <= 0f) return;
            float step = dt * OpenSpeedPerSecond;
            foreach (DoorGroup group in _groups)
            {
                if (group.MaskBit < 0) continue;
                float target = (doorsOpenMask & (1 << group.MaskBit)) != 0 ? 1f : 0f;
                if (Math.Abs(group.Progress - target) < 1e-4f) continue;

                group.Progress = target > group.Progress
                    ? Math.Min(target, group.Progress + step)
                    : Math.Max(target, group.Progress - step);
                float eased = group.Progress * group.Progress * (3f - 2f * group.Progress);

                foreach (DoorLeaf leaf in group.Leaves)
                {
                    if (!leaf.Ready || leaf.Pivot == null || leaf.Pivot.WasCollected) continue;
                    leaf.Pivot.localRotation = Quaternion.Euler(0f, leaf.OpenSign * OpenAngleDegrees * eased, 0f);
                }
            }
        }

        static void ComputeBounds(DoorLeaf leaf)
        {
            bool any = false;
            Vector3 min = Vector3.zero, max = Vector3.zero;
            foreach (Transform part in leaf.Parts)
            {
                if (part == null || part.WasCollected) continue;
                MeshFilter? filter = part.GetComponent<MeshFilter>();
                Mesh? mesh = filter != null ? filter.sharedMesh : null;
                if (mesh == null) continue;
                Bounds b = mesh.bounds;
                Matrix4x4 m = Matrix4x4.TRS(part.localPosition, part.localRotation, part.localScale);
                Vector3 bmin = b.min, bmax = b.max;
                foreach (Vector3 c in new[]
                {
                    new Vector3(bmin.x, bmin.y, bmin.z), new Vector3(bmin.x, bmin.y, bmax.z),
                    new Vector3(bmin.x, bmax.y, bmin.z), new Vector3(bmin.x, bmax.y, bmax.z),
                    new Vector3(bmax.x, bmin.y, bmin.z), new Vector3(bmax.x, bmin.y, bmax.z),
                    new Vector3(bmax.x, bmax.y, bmin.z), new Vector3(bmax.x, bmax.y, bmax.z),
                })
                {
                    Vector3 p = m.MultiplyPoint3x4(c);
                    if (!any) { min = max = p; any = true; }
                    else { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
                }
            }
            leaf.HasBounds = any;
            leaf.MinInSection = min;
            leaf.MaxInSection = max;
            leaf.CenterInSection = (min + max) * 0.5f;
        }
    }
}
