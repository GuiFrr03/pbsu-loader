using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Referencial do mapa. O jogo desloca todos os objetos-raiz das cenas carregadas quando a câmera se afasta da origem
    /// (<c>FloatingOriginMove.MoveSaPorra</c>, ADR-MP5); a âncora é um objeto-raiz vazio criado na origem da cena do mapa,
    /// que anda junto. A rede só leva posição relativa a ela.
    /// </summary>
    internal sealed class MapAnchor
    {
        const string ObjectName = "PBSLoaderCommonMultiplayer.Origem";

        GameObject? _anchor;

        /// <summary>
        /// Cria a âncora na origem da cena ativa quando não há uma viva (a da cena anterior some com ela). Precisa rodar antes
        /// do primeiro deslocamento: o jogo só desloca com o ônibus do jogador carregado, então chamar a cada quadro desde a
        /// troca de cena basta. Uma âncora viva nunca é recriada, porque a origem pode já ter andado.
        /// </summary>
        internal void Ensure()
        {
            if (_anchor != null && !_anchor.WasCollected) return;
            _anchor = new GameObject(ObjectName);
            _anchor.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        }

        internal Vector3 Offset => _anchor != null && !_anchor.WasCollected ? _anchor.transform.position : Vector3.zero;

        internal string SceneName => _anchor != null && !_anchor.WasCollected ? _anchor.scene.name : "";

        internal Vector3 ToMap(Vector3 world) => world - Offset;

        internal Vector3 ToWorld(Vector3 map) => map + Offset;

        internal void Release()
        {
            if (_anchor != null && !_anchor.WasCollected) Object.Destroy(_anchor);
            _anchor = null;
        }
    }
}
