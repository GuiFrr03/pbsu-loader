using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppMep;
using UnityEngine;
using VPVehicleController = Il2Cpp.VPVehicleController;

namespace PBSLoaderCommonMultiplayer.Export
{
    /// <summary>Preparo de um ônibus carregado pelo jogo para virar fantoche: seções, pose de repouso e nada que se mexa.</summary>
    internal static class PuppetRig
    {
        // Corpos pesados ligados por junta à cabine; peças de massa pequena (cabeça do motorista, portas) não são seção.
        const float MinSectionMass = 500f;

        static bool IsSectionBody(Rigidbody? body) => body != null && body.mass >= MinSectionMass;

        static List<Joint> SectionJoints(GameObject root) =>
            root.GetComponentsInChildren<Joint>(true).Where(j => IsSectionBody(j.GetComponent<Rigidbody>()) && IsSectionBody(j.connectedBody)).ToList();

        /// <summary>Seções na ordem da corrente de juntas, a partir da raiz (índice 0).</summary>
        internal static List<Transform> FindSections(GameObject root)
        {
            var result = new List<Transform> { root.transform };
            var visited = new HashSet<IntPtr> { root.transform.Pointer };
            List<Joint> joints = SectionJoints(root);
            for (int i = 0; i < result.Count; i++)
            {
                Transform current = result[i];
                foreach (Joint joint in joints)
                {
                    Transform a = joint.transform, b = joint.connectedBody.transform;
                    Transform? next = a == current ? b : b == current ? a : null;
                    if (next != null && visited.Add(next.Pointer)) result.Add(next);
                }
            }
            return result;
        }

        internal static int SectionOf(Transform t, List<Transform> sections)
        {
            for (Transform c = t; c != null; c = c.parent)
            {
                int index = sections.FindIndex(s => s == c);
                if (index >= 0) return index;
            }
            return 0;
        }

        // O jogo cria o ônibus na origem do mundo e a física o derruba antes de qualquer mod agir: as seções chegam fora do
        // lugar. Casa a âncora de cada junta, com a seção seguinte alinhada à anterior.
        internal static int StraightenSections(GameObject root)
        {
            var placed = new HashSet<IntPtr> { root.transform.Pointer };
            List<Joint> joints = SectionJoints(root);
            int moved = 0;
            bool progress = true;
            while (progress)
            {
                progress = false;
                foreach (Joint joint in joints)
                {
                    Transform owner = joint.transform, connected = joint.connectedBody.transform;
                    bool ownerPlaced = placed.Contains(owner.Pointer), connectedPlaced = placed.Contains(connected.Pointer);
                    if (ownerPlaced == connectedPlaced) continue;
                    if (ownerPlaced)
                    {
                        connected.rotation = owner.rotation;
                        connected.position += owner.TransformPoint(joint.anchor) - connected.TransformPoint(joint.connectedAnchor);
                        placed.Add(connected.Pointer);
                    }
                    else
                    {
                        owner.rotation = connected.rotation;
                        owner.position += connected.TransformPoint(joint.connectedAnchor) - owner.TransformPoint(joint.anchor);
                        placed.Add(owner.Pointer);
                    }
                    moved++;
                    progress = true;
                }
            }
            return moved;
        }

        /// <summary>Desliga física, som, câmera e controle do ônibus carregado: só a malha e os materiais importam.</summary>
        internal static void Neutralize(GameObject root)
        {
            foreach (MEPControlesBus c in root.GetComponentsInChildren<MEPControlesBus>(true)) c.enabled = false;
            foreach (VPVehicleController v in root.GetComponentsInChildren<VPVehicleController>(true)) v.enabled = false;
            foreach (Rigidbody r in root.GetComponentsInChildren<Rigidbody>(true))
            {
                r.isKinematic = true;
                r.detectCollisions = false;
            }
            foreach (AudioSource a in root.GetComponentsInChildren<AudioSource>(true))
            {
                a.Stop();
                a.enabled = false;
            }
            foreach (Camera cam in root.GetComponentsInChildren<Camera>(true)) cam.enabled = false;
            foreach (AudioListener l in root.GetComponentsInChildren<AudioListener>(true)) l.enabled = false;
        }

        // O jogo tem componentes que desligam objetos longe da câmera (AtivaDesativaObjetoLonge) e peça desligada fica fora
        // do pacote; a sonda da MP0 sempre exportou com o ônibus diante da câmera.
        internal static void PlaceNearCamera(GameObject root)
        {
            Camera? main = Camera.main;
            if (main == null) return;
            Transform cam = main.transform;
            Vector3 forward = Vector3.ProjectOnPlane(cam.forward, Vector3.up).normalized;
            if (forward == Vector3.zero) forward = Vector3.forward;
            root.transform.position = cam.position + forward * 30f;
        }
    }
}
