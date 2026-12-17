using System.Collections.Generic;
using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using PBSLoaderCommonUtils;
using UnityEngine;
using static PBSLoaderCommonMultiplayer.Client.LocalVehicleCapture;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Bancos e colisores reais do ônibus do jogador, em coordenadas de cada seção (<see cref="SectionSpace"/>), para o
    /// <see cref="VehicleLayout"/>. Os bancos são os marcadores de assento do modelo; os colisores, os sólidos da
    /// carroceria (caixas <c>collision1..3</c> do <c>.ini</c> ou malha de colisão).
    /// </summary>
    internal static class VehicleLayoutReader
    {
        /// <summary>Rodas, botões e alças têm colisores pequenos e não fazem parte da carroceria.</summary>
        const float MinColliderDiagonal = 1f;

        internal readonly record struct Summary(int Seats, int BoxColliders, int MeshColliders, int Skipped);

        internal static VehicleLayout? Read(IReadOnlyList<Transform> sections, out Summary summary)
        {
            summary = default;
            if (sections.Count == 0 || sections.Any(s => s == null || s.WasCollected)) return null;
            List<SeatPlace> seats = ReadSeats(sections);
            List<ColliderBox> boxes = ReadColliders(sections, out int box, out int mesh, out int skipped);
            summary = new Summary(seats.Count, box, mesh, skipped);
            return VehicleLayout.Create(seats, boxes);
        }

        /// <summary>
        /// Os objetos <c>_sit_</c> com que o modelo marca os bancos (o carregador do jogo os junta em <c>posSentados</c>)
        /// e os marcadores <c>pedsSentados</c> do controle de portas, que nem todo ônibus monta. As duas fontes entram
        /// juntas e <see cref="VehicleLayout.Create"/> ordena, então o índice de um banco não depende de qual fonte o achou.
        /// </summary>
        static List<SeatPlace> ReadSeats(IReadOnlyList<Transform> sections)
        {
            var seats = new List<SeatPlace>();
            foreach (Transform t in SeatMarkers(sections))
            {
                int section = OwnerSection(t, sections);
                if (section < 0) continue;
                Transform owner = sections[section];
                seats.Add(SectionSpace.Seat((byte)section, ToNumerics(t.position), ToNumerics(t.forward),
                    ToNumerics(owner.position), ToNumerics(owner.rotation)));
            }
            return seats;
        }

        const string SeatMarkerTag = "_sit_";

        static List<Transform> SeatMarkers(IReadOnlyList<Transform> sections)
        {
            var found = new List<Transform>();
            var seen = new HashSet<System.IntPtr>();
            var markers = Avancado.Controles?.scritptPortas?.pedsSentados;
            if (markers != null)
                for (int i = 0; i < markers.Length; i++)
                    if (markers[i] != null && !markers[i].WasCollected && seen.Add(markers[i].Pointer)) found.Add(markers[i]);
            foreach (Transform section in sections)
                foreach (Transform t in section.GetComponentsInChildren<Transform>(true))
                    if (IsSeatMarker(t) && seen.Add(t.Pointer)) found.Add(t);
            return found;
        }

        /// <summary>Objeto <c>_sit_</c> do modelo ou filho direto do grupo <c>posSentados</c> que o carregador do jogo cria.</summary>
        static bool IsSeatMarker(Transform t) =>
            t.name.Contains(SeatMarkerTag, System.StringComparison.OrdinalIgnoreCase)
            || (t.parent != null && string.Equals(t.parent.name, SeatGroupName, System.StringComparison.OrdinalIgnoreCase));

        const string SeatGroupName = "posSentados";

        static List<ColliderBox> ReadColliders(IReadOnlyList<Transform> sections, out int box, out int mesh, out int skipped)
        {
            box = mesh = skipped = 0;
            var result = new List<ColliderBox>();
            for (int s = 0; s < sections.Count; s++)
            {
                Transform owner = sections[s];
                foreach (Collider collider in owner.GetComponentsInChildren<Collider>())
                {
                    if (collider.isTrigger || !collider.enabled || OwnerSection(collider.transform, sections) != s) continue;
                    if (!LocalBounds(collider, out Bounds local, out bool isMesh))
                    {
                        skipped++;
                        continue;
                    }
                    System.Numerics.Vector3[] corners = SectionSpace.Corners(ToNumerics(local.center), ToNumerics(local.size))
                        .Select(c => ToNumerics(collider.transform.TransformPoint(ToUnity(c))))
                        .ToArray();
                    ColliderBox found = SectionSpace.Box((byte)s, corners, ToNumerics(owner.position), ToNumerics(owner.rotation));
                    if (found.Size.Length() < MinColliderDiagonal)
                    {
                        skipped++;
                        continue;
                    }
                    if (isMesh) mesh++;
                    else box++;
                    result.Add(found);
                }
            }
            return result;
        }

        static bool LocalBounds(Collider collider, out Bounds local, out bool isMesh)
        {
            isMesh = false;
            BoxCollider? asBox = collider.TryCast<BoxCollider>();
            if (asBox != null)
            {
                local = new Bounds(asBox.center, asBox.size);
                return true;
            }
            MeshCollider? asMesh = collider.TryCast<MeshCollider>();
            if (asMesh != null && asMesh.sharedMesh != null)
            {
                isMesh = true;
                local = asMesh.sharedMesh.bounds;
                return true;
            }
            local = default;
            return false;
        }

        /// <summary>De onde os bancos poderiam vir, para o autoteste explicar uma leitura vazia.</summary>
        internal static string DescribeSeatSources(IReadOnlyList<Transform> sections)
        {
            var controls = Avancado.Controles;
            var doors = controls?.scritptPortas;
            var markers = doors?.pedsSentados;
            int owned = 0;
            if (markers != null)
                for (int i = 0; i < markers.Length; i++)
                    if (markers[i] != null && OwnerSection(markers[i], sections) >= 0) owned++;
            int inBus = sections.Count == 0 ? -1
                : sections[0].root.GetComponentsInChildren(Il2CppInterop.Runtime.Il2CppType.Of<Il2Cpp.lugarNoBusao>(), true).Length;
            int inScene = UnityEngine.Object.FindObjectsOfType<Il2Cpp.lugarNoBusao>().Length;
            string firstMarker = markers != null && markers.Length > 0 && markers[0] != null ? HierarchyPath(markers[0]) : "-";
            Transform? group = sections.Count == 0 ? null : FindDescendant(sections[0].root, SeatGroupName);
            string groupInfo = group == null ? "sem posSentados" : $"posSentados com {group.childCount} filho(s)";
            for (int i = 0; group != null && i < System.Math.Min(4, group.childCount); i++) groupInfo += " | " + group.GetChild(i).name;
            firstMarker += "; " + groupInfo;
            return $"controles {(controls != null ? "ok" : "null")}, portas {(doors != null ? doors.gameObject.name : "null")}, "
                + $"pedsSentados {markers?.Length.ToString() ?? "null"} ({owned} dentro das seções), listaLugaresSentados {doors?.listaLugaresSentados?.Count.ToString() ?? "null"}, "
                + $"lugarNoBusao no ônibus {inBus}, na cena {inScene}; primeiro marcador: {firstMarker}; seção 0: {(sections.Count > 0 ? HierarchyPath(sections[0]) : "-")}";
        }

        static Transform? FindDescendant(Transform root, string name)
        {
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
                if (string.Equals(t.name, name, System.StringComparison.OrdinalIgnoreCase)) return t;
            return null;
        }

        static string HierarchyPath(Transform t)
        {
            var names = new List<string>();
            for (Transform? current = t; current != null && names.Count < 6; current = current.parent) names.Add(current.name);
            names.Reverse();
            return string.Join("/", names);
        }

        /// <summary>Seção mais próxima acima do objeto na hierarquia, ou -1 se ele não é do ônibus.</summary>
        static int OwnerSection(Transform t, IReadOnlyList<Transform> sections)
        {
            for (Transform? current = t; current != null; current = current.parent)
            {
                for (int s = 0; s < sections.Count; s++)
                    if (sections[s].Pointer == current.Pointer) return s;
            }
            return -1;
        }
    }
}
