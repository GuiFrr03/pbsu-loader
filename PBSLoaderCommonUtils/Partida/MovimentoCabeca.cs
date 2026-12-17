using System;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using PBSLoaderCommonUtils.Veiculos;
using UnityEngine;
using NVector3 = System.Numerics.Vector3;

namespace PBSLoaderCommonUtils.Partida
{
    /// <summary>Movimento da cabeça do motorista na câmera interna.</summary>
    public enum MovimentoDeCabeca
    {
        /// <summary>O do próprio jogo: a cabeça presa ao ônibus por uma junta de física.</summary>
        Proton,
        /// <summary>No estilo do OMSI (<see cref="CabecaOmsi"/>), aplicado pelo core na câmera.</summary>
        Omsi,
        Desligado,
    }

    /// <summary>
    /// Escolha do movimento da cabeça, que substitui o "Movimento da cabeça" do jogo nas configurações. Proton liga a opção
    /// do jogo (<c>cabecaMove</c>); OMSI e Desligado a desligam, e no OMSI o core desloca a câmera do motorista.
    /// </summary>
    public static class MovimentoCabeca
    {
        const string ChaveDoJogo = "cabecaMove";
        const string NaoDefinido = "";

        static MelonPreferences_Entry<string>? _modo;
        static MelonPreferences_Entry<float>? _intensidade;
        static readonly CabecaOmsi _cabeca = new();
        static Rigidbody? _corpo;
        static int _geracaoCorpo = -1;

        // Deslocamento posto na câmera no quadro anterior, no espaço do pai dela: se o jogo não reposicionou a câmera,
        // ele é tirado antes de pôr o novo, para não somar quadro a quadro.
        static Transform? _camAplicada;
        static Vector3 _aplicadoLocal, _localDepois;

        /// <summary>Movimento escolhido. Antes de o jogo abrir as opções, devolve o que a opção dele indica.</summary>
        public static MovimentoDeCabeca Modo
        {
            get => Enum.TryParse(_modo?.Value, out MovimentoDeCabeca m) ? m : DoJogo();
            set
            {
                if (_modo == null) return;
                _modo.Value = value.ToString();
                MelonPreferences.Save();
                SincronizarJogo();
            }
        }

        /// <summary>Muda com a escolha entre Proton e os outros: a junta do jogo só é criada ou desfeita ao carregar o ônibus.</summary>
        public static bool TrocaPedeRecarregar(MovimentoDeCabeca de, MovimentoDeCabeca para) =>
            (de == MovimentoDeCabeca.Proton) != (para == MovimentoDeCabeca.Proton);

        internal static void Iniciar()
        {
            var c = MelonPreferences.CreateCategory("CameraMotorista", "Câmera do motorista");
            _modo = c.CreateEntry("MovimentoDaCabeca", NaoDefinido, "Movimento da cabeça",
                "Proton, Omsi ou Desligado (mude nas configurações do jogo)", is_hidden: true);
            _intensidade = c.CreateEntry("IntensidadeOmsi", 1f, "Intensidade do movimento OMSI",
                "Quanto do balanço chega à câmera (1 = padrão, 0 desliga)", is_hidden: true);
            Sdk.PassoFisico += Passo;
        }

        // Na primeira vez a escolha sai da opção do jogo: quem usava o movimento de cabeça passa para o OMSI.
        internal static void Quadro()
        {
            if (_modo == null || !Opcoes.Disponivel) return;
            if (_modo.Value == NaoDefinido)
            {
                Modo = Opcoes.Ler(ChaveDoJogo, 1) == 1 ? MovimentoDeCabeca.Omsi : MovimentoDeCabeca.Desligado;
                MelonLogger.Msg($"[Camera] movimento da cabeça definido como {Modo} a partir da opção do jogo");
            }
            else if (_jogoConferido != _modo.Value)
            {
                SincronizarJogo();
            }
        }

        static string? _jogoConferido;

        static MovimentoDeCabeca DoJogo() =>
            Opcoes.Ler(ChaveDoJogo, 1) == 1 ? MovimentoDeCabeca.Proton : MovimentoDeCabeca.Desligado;

        static void SincronizarJogo()
        {
            if (_modo == null || !Opcoes.Disponivel) return;
            _jogoConferido = _modo.Value;
            bool proton = Modo == MovimentoDeCabeca.Proton;
            if ((Opcoes.Ler(ChaveDoJogo, 1) == 1) != proton) Opcoes.Gravar(ChaveDoJogo, proton ? 1 : 0);
            try { MepMobileControls.usarMovimentoDaCabeca = proton; } catch { }
            if (Modo != MovimentoDeCabeca.Omsi) _cabeca.Zerar();
        }

        static bool Ativo => Modo == MovimentoDeCabeca.Omsi && Vista.Modo == ModoDaVista.Motorista && !Vista.Assumida && Veiculo.Existe;

        static void Passo()
        {
            Camera? cam = Vista.Camera;
            if (!Ativo || cam == null || Veiculo.Raiz == null)
            {
                _cabeca.Zerar();
                return;
            }
            Rigidbody? corpo = Corpo(cam.transform.position);
            if (corpo == null) { _cabeca.Zerar(); return; }
            Vector3 velocidade = Veiculo.Raiz.InverseTransformDirection(corpo.GetPointVelocity(cam.transform.position));
            _cabeca.Intensidade = _intensidade?.Value ?? 1f;
            _cabeca.Passo(Time.fixedDeltaTime, new NVector3(velocidade.x, velocidade.y, velocidade.z), corpo.velocity.magnitude);
        }

        // Num articulado o motorista vai na seção da frente: o corpo rígido mais perto do olho.
        static Rigidbody? Corpo(Vector3 olho)
        {
            if (_corpo != null && !_corpo.WasCollected && _geracaoCorpo == Veiculo.Geracao) return _corpo;
            _corpo = null;
            _geracaoCorpo = Veiculo.Geracao;
            float melhor = float.MaxValue;
            foreach (Rigidbody rb in Veiculo.Raiz!.GetComponentsInChildren<Rigidbody>())
            {
                if (rb.isKinematic || rb.mass < 100f) continue;
                float d = (rb.worldCenterOfMass - olho).sqrMagnitude;
                if (d < melhor) { melhor = d; _corpo = rb; }
            }
            return _corpo;
        }

        static void Aplicar()
        {
            Camera? cam = Vista.Camera;
            if (!Ativo || cam == null || Veiculo.Raiz == null)
            {
                Retirar();
                return;
            }
            Transform t = cam.transform;
            NVector3 d = _cabeca.DeslocamentoAplicado;
            Vector3 mundo = Veiculo.Raiz.TransformVector(new Vector3(d.X, d.Y, d.Z));
            Transform? pai = t.parent;
            Vector3 local = pai != null ? pai.InverseTransformVector(mundo) : mundo;
            Vector3 atual = pai != null ? t.localPosition : t.position;
            bool semReposicionar = t == _camAplicada && atual == _localDepois;
            Vector3 baseDoJogo = semReposicionar ? atual - _aplicadoLocal : atual;
            Vector3 nova = baseDoJogo + local;
            if (pai != null) t.localPosition = nova; else t.position = nova;
            _camAplicada = t;
            _aplicadoLocal = local;
            _localDepois = nova;
        }

        static void Retirar()
        {
            Transform? t = _camAplicada;
            _camAplicada = null;
            if (t == null || t.WasCollected) return;
            if (t.parent != null && t.localPosition == _localDepois) t.localPosition -= _aplicadoLocal;
            else if (t.parent == null && t.position == _localDepois) t.position -= _aplicadoLocal;
        }

        internal static string Resumo() =>
            $"movimento da cabeça: {Modo}, deslocamento {_cabeca.Deslocamento.X:+0.000;-0.000} {_cabeca.Deslocamento.Y:+0.000;-0.000} {_cabeca.Deslocamento.Z:+0.000;-0.000} m\n";

        [HarmonyPatch(typeof(MouseOrbitCSHARP), nameof(MouseOrbitCSHARP.LateUpdate))]
        static class PatchLateUpdate
        {
            static void Postfix()
            {
                try { Aplicar(); }
                catch (Exception e) { Sdk.Registrar(e, "MovimentoCabeca"); }
            }
        }
    }
}
