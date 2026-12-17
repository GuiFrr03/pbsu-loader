using System;
using System.Collections.Generic;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Um pedestre nativo do Proton Bus (<see cref="MEPAI_Traffic_System_Controller.ReturnRandomPeopleNovo"/>) sem IA, colisor
    /// nem som, com um corpo só, para representar outro jogador; sem o modelo do jogo, uma figura simples na cor dele.
    /// </summary>
    internal sealed class PedestrianFigure
    {
        PedestrianFigure(GameObject root, Animator? animator, int walkSpeedId, int seatedId)
        {
            Root = root;
            Animator = animator;
            WalkSpeedId = walkSpeedId;
            SeatedId = seatedId;
        }

        internal GameObject Root { get; }

        internal Animator? Animator { get; }

        internal bool Alive => Root != null && !Root.WasCollected;

        internal int WalkSpeedId { get; }

        internal int SeatedId { get; }

        internal static int Created { get; private set; }

        internal static PedestrianFigure Spawn(string name, ushort playerId)
        {
            Created++;
            GameObject? go = null;
            try
            {
                go = MEPAI_Traffic_System_Controller.ReturnRandomPeopleNovo(MEPAI_Traffic_System_Controller.TipoPessoaASpawn.pedestre);
                if (go != null && !go.WasCollected)
                {
                    go.name = name;
                    PedsMEPSegueWayPointSoPedestre? ped = go.GetComponent<PedsMEPSegueWayPointSoPedestre>();
                    GameObject? animatedBody = null;
                    int walkSpeed = 0, seated = 0;
                    if (ped != null && !ped.WasCollected)
                    {
                        // O Awake do pedestre já monta o modelo ao instanciar; cada Setup3DModel a mais cria outros corpos.
                        if (ped.modelo == null || ped.modelo.WasCollected)
                            ped.Setup3DModel();
                        animatedBody = ped.modelo;
                        walkSpeed = ped.idAnimAnda;
                        seated = ped.idAnimSentado;
                        if (ped.guardaCuva != null && !ped.guardaCuva.WasCollected) ped.guardaCuva.SetActive(false);
                    }
                    Animator? animator = KeepSingleBody(go, animatedBody);
                    StripPedestrianAi(go);
                    go.SetActive(true);
                    return new PedestrianFigure(go, animator, walkSpeed, seated);
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                MelonLogger.Warning($"[Multiplayer] modelo de pedestre nativo indisponível ({e.GetType().Name}); usando substituto.");
                if (go != null && !go.WasCollected) UnityEngine.Object.Destroy(go);
            }
            return new PedestrianFigure(BuildFallbackFigure(name, playerId), null, 0, 0);
        }

        /// <summary>Velocidade da caminhada e postura sentada no Animator do pedestre; sem efeito na figura simples.</summary>
        internal void Animate(float walkSpeed, bool seated)
        {
            Animator? anim = Animator;
            if (anim == null || anim.WasCollected) return;
            try
            {
                if (!anim.enabled) anim.enabled = true;
                if (SeatedId != 0) anim.SetBool(SeatedId, seated);
                if (WalkSpeedId != 0) anim.SetFloat(WalkSpeedId, walkSpeed);
            }
            catch
            {
            }
        }

        internal void Destroy()
        {
            if (Alive) UnityEngine.Object.Destroy(Root);
        }

        // O Setup3DModel do jogo põe dois corpos no pedestre (modelo, com o Animator, e modeloEmPe); o jogo alterna
        // entre eles, mas o avatar sem IA mostraria os dois sobrepostos.
        static Animator? KeepSingleBody(GameObject root, GameObject? preferredBody)
        {
            Animator[] bodies = root.GetComponentsInChildren<Animator>(true);
            Animator? kept = null;
            foreach (Animator body in bodies)
            {
                if (body == null || body.WasCollected) continue;
                if (preferredBody != null && !preferredBody.WasCollected && body.gameObject.Pointer == preferredBody.Pointer) kept = body;
            }
            foreach (Animator body in bodies)
            {
                if (body == null || body.WasCollected) continue;
                kept ??= body;
                GameObject owner = body.gameObject;
                if (owner.Pointer == root.Pointer) continue;
                owner.SetActive(body.Pointer == kept.Pointer);
            }
            if (kept != null) HideMeshesOutside(root, kept.transform);
            return kept;
        }

        // O segundo corpo do pedestre pode não ter Animator próprio; toda malha fora do corpo animado sai de cena.
        static void HideMeshesOutside(GameObject root, Transform body)
        {
            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
                if (renderer != null && !renderer.WasCollected && !renderer.transform.IsChildOf(body)) renderer.enabled = false;
        }

        /// <summary>Filhos diretos do boneco com alguma malha visível; um pedestre inteiro conta como um.</summary>
        internal static int CountVisibleBodies(GameObject root)
        {
            var owners = new HashSet<IntPtr>();
            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(false))
            {
                if (renderer == null || renderer.WasCollected || !renderer.enabled) continue;
                Transform owner = renderer.transform;
                while (owner.parent != null && owner.parent.Pointer != root.transform.Pointer) owner = owner.parent;
                owners.Add(owner.Pointer);
            }
            return owners.Count;
        }

        internal static string DescribeVisibleMeshes(GameObject root)
        {
            var parts = new List<string>();
            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(false))
            {
                if (renderer == null || renderer.WasCollected || !renderer.enabled) continue;
                var path = new List<string>();
                for (Transform t = renderer.transform; t != null && t.Pointer != root.transform.Pointer; t = t.parent) path.Insert(0, t.name);
                parts.Add($"{string.Join("/", path)} ({renderer.GetIl2CppType().Name})");
            }
            return string.Join("; ", parts);
        }

        static void StripPedestrianAi(GameObject go)
        {
            foreach (MonoBehaviour mb in go.GetComponentsInChildren<MonoBehaviour>(true))
                if (mb != null && !mb.WasCollected) mb.enabled = false;
            foreach (Collider col in go.GetComponentsInChildren<Collider>(true))
                if (col != null && !col.WasCollected) col.enabled = false;
            foreach (Rigidbody rb in go.GetComponentsInChildren<Rigidbody>(true))
            {
                if (rb == null || rb.WasCollected) continue;
                rb.isKinematic = true;
                rb.useGravity = false;
            }
            foreach (AudioSource src in go.GetComponentsInChildren<AudioSource>(true))
                if (src != null && !src.WasCollected) { src.Stop(); src.enabled = false; }
        }

        static GameObject BuildFallbackFigure(string name, ushort playerId)
        {
            var root = new GameObject(name);
            Color color = RemotePuppet.ColorOf(playerId);
            Shader shader = Shader.Find("Standard") ?? Shader.Find("Sprites/Default")!;
            var mat = new Material(shader);
            if (mat.HasProperty("_Color")) mat.color = color;

            GameObject body = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            body.transform.SetParent(root.transform, false);
            body.transform.localPosition = new Vector3(0f, 0.85f, 0f);
            body.transform.localScale = new Vector3(0.46f, 0.65f, 0.34f);
            if (body.GetComponent<Collider>() is { } bc) bc.enabled = false;
            if (body.GetComponent<Renderer>() is { } br) br.sharedMaterial = mat;

            GameObject head = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            head.transform.SetParent(root.transform, false);
            head.transform.localPosition = new Vector3(0f, 1.62f, 0f);
            head.transform.localScale = new Vector3(0.26f, 0.28f, 0.26f);
            if (head.GetComponent<Collider>() is { } hc) hc.enabled = false;
            if (head.GetComponent<Renderer>() is { } hr) hr.sharedMaterial = mat;

            return root;
        }
    }
}
