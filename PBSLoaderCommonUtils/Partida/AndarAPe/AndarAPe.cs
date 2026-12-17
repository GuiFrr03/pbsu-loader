using System;
using System.Linq;
using MelonLoader;
using UnityEngine;

namespace PBSLoaderCommonUtils.Partida
{
    /// <summary>
    /// Modo andar a pé nativo do core: permite descer do banco do motorista, caminhar dentro do salão, abrir/fechar
    /// portas de perto e explorar o mapa em primeira pessoa, com sincronia automática no multiplayer.
    /// </summary>
    public static class AndarAPe
    {
        /// <summary>Identificador da categoria de preferências e atalhos (compatível com o antigo mod avulso FreeWalk).</summary>
        public const string Categoria = "FreeWalk";

        // Descer/subir é global. As teclas de andar só valem a pé, com os controles do jogo suspensos,
        // por isso são registradas como "de painel": não conflitam com W/A/S/D do jogo.
        internal static Atalho TeclaDescer, Interagir, Frente, Tras, Esquerda, Direita, Correr, Pular, Agachar;
        internal static MelonPreferences_Entry<float> VelocidadeAndar, VelocidadeCorrer, VelocidadeAgachado, AlturaOlhos,
            ForcaPulo, Sensibilidade, CampoDeVisao, DistanciaParaEntrar, VelocidadeMaximaParaDescer, Balanco;
        internal static MelonPreferences_Entry<bool> InverterY;

        /// <summary>
        /// Sempre falso: o andar a pé do core manda, e o antigo mod avulso <c>FreeWalk</c> é tirado do ar ao abrir o jogo.
        /// Continua público para os mods que já o consultam.
        /// </summary>
        public static bool DesativadoPorLegado => false;

        /// <summary>O jogador está andando a pé neste momento.</summary>
        public static bool Andando => Pedestre.Andando;

        /// <summary>O jogador está andando dentro do salão do ônibus.</summary>
        public static bool DentroDoOnibus => Pedestre.Andando && Pedestre.Dentro;

        /// <summary>O jogador está agachado enquanto anda a pé.</summary>
        public static bool Agachado => Pedestre.Andando && Pedestre.Agachado;

        /// <summary>Posição atual dos pés do jogador no mundo (ou <see cref="Vector3.zero"/> quando não está a pé).</summary>
        public static Vector3 PosicaoPe => Pedestre.Andando ? Pedestre.Pe : Vector3.zero;

        /// <summary>Alterna entre dirigir e andar a pé (mesma ação do atalho configurado).</summary>
        public static void Alternar()
        {
            Pedestre.Alternar();
        }

        /// <summary>Desce do banco do motorista para andar a pé (devolve false se recusado, ex.: ônibus em movimento).</summary>
        public static bool Descer() => Pedestre.Descer();

        /// <summary>Volta ao banco do motorista (com <paramref name="forcar"/> = true, sobe de qualquer distância).</summary>
        public static bool Subir(bool forcar = false) => Pedestre.Subir(forcar);

        internal static void Iniciar()
        {
            DesligarModLegado();

            var c = MelonPreferences.CreateCategory(Categoria, "Andar a pé (explorar ônibus e mapa)");
            TeclaDescer = Atalhos.Registrar(Categoria, "Descer", "Descer / subir no ônibus", "G", Pedestre.Alternar,
                "Sai do banco do motorista para o salão (ônibus parado), ou volta a dirigir no posto do motorista");
            Interagir = Atalhos.Registrar(Categoria, "Interagir", "Abrir / fechar a porta", "E",
                descricao: "Olhando para uma porta do ônibus, de perto", soComPainel: true);
            Frente = Atalhos.Registrar(Categoria, "Frente", "Andar para frente", "W", deSegurar: true, soComPainel: true);
            Tras = Atalhos.Registrar(Categoria, "Tras", "Andar para trás", "S", deSegurar: true, soComPainel: true);
            Esquerda = Atalhos.Registrar(Categoria, "Esquerda", "Passo para a esquerda", "A", deSegurar: true, soComPainel: true);
            Direita = Atalhos.Registrar(Categoria, "Direita", "Passo para a direita", "D", deSegurar: true, soComPainel: true);
            Correr = Atalhos.Registrar(Categoria, "Correr", "Correr (segurar)", "LeftShift", deSegurar: true, soComPainel: true);
            Pular = Atalhos.Registrar(Categoria, "Pular", "Pular", "Space", deSegurar: true, soComPainel: true);
            Agachar = Atalhos.Registrar(Categoria, "Agachar", "Agachar (segurar)", "LeftControl", deSegurar: true, soComPainel: true);

            VelocidadeAndar = c.CreateEntry("VelocidadeAndar", 1.5f, "Velocidade andando (m/s)", "Velocidade andando (m/s)");
            VelocidadeCorrer = c.CreateEntry("VelocidadeCorrer", 4.5f, "Velocidade correndo (m/s)", "Velocidade correndo (m/s)");
            VelocidadeAgachado = c.CreateEntry("VelocidadeAgachado", 0.8f, "Velocidade agachado (m/s)", "Velocidade agachado (m/s)");
            AlturaOlhos = c.CreateEntry("AlturaOlhos", 1.55f, "Altura dos olhos (m)", "Altura dos olhos em pé (m). 1,55 = pessoa de ~1,67 m");
            if (Mathf.Abs(AlturaOlhos.Value - 1.65f) < 0.001f) AlturaOlhos.Value = 1.55f;
            ForcaPulo = c.CreateEntry("ForcaPulo", 0.45f, "Altura do pulo (m)", "Altura do pulo (m)");
            Sensibilidade = c.CreateEntry("Sensibilidade", 2f, "Sensibilidade do mouse", "Graus por unidade de Mouse X/Y");
            InverterY = c.CreateEntry("InverterY", false, "Inverter eixo vertical", "Inverte o eixo vertical do mouse");
            CampoDeVisao = c.CreateEntry("CampoDeVisao", 70f, "Campo de visão (graus)", "Campo de visão vertical a pé (graus). 0 = o da câmera do jogo");
            Balanco = c.CreateEntry("Balanco", 1f, "Balanço da cabeça", "Balanço da cabeça ao andar (0 = desligado)");
            DistanciaParaEntrar = c.CreateEntry("DistanciaParaEntrar", 2.5f, "Distância máxima da porta (m)", "Só em ônibus sem caminhos de passageiros: distância máxima de uma porta para G levar ao banco (m)");
            VelocidadeMaximaParaDescer = c.CreateEntry("VelocidadeMaximaParaDescer", 2f, "Velocidade máxima para descer (km/h)", "Só desce com o ônibus abaixo desta velocidade (km/h)");
        }

        internal static void CenaMudou()
        {
            Pedestre.CenaMudou();
        }

        internal static void Quadro()
        {
            Pedestre.Quadro();
            // A pé, o MouseOrbitCSHARP fica parado (ele move a câmera e, na câmera livre, lê W/A/S/D direto do
            // Input); quem posiciona a câmera é o Pedestre.
            Vista.Assumir(Categoria, Pedestre.Andando);
        }

        internal static void QuadroTardio()
        {
            Pedestre.PosicionarCamera();
        }

        internal static void Desenhar()
        {
            Interacao.Desenhar();
        }

        // Os dois disputariam a câmera, o W/A/S/D e o banco do motorista, e o avulso não deixa a carona do multiplayer
        // encerrar o modo a pé. A Utils inicia antes (MelonPriority -1000), então o avulso sai antes de criar qualquer coisa;
        // os patches Harmony dele, aplicados no registro, são desfeitos aqui.
        static readonly System.Collections.Generic.HashSet<MelonBase> _legados = new();

        static void DesligarModLegado()
        {
            foreach (var m in MelonBase.RegisteredMelons.ToArray())
            {
                var nome = m?.Info?.Name;
                if (nome == null || !(nome.Equals("FreeWalk", StringComparison.OrdinalIgnoreCase)
                    || nome.Equals("AndarAPe", StringComparison.OrdinalIgnoreCase)))
                    continue;
                try
                {
                    _legados.Add(m);
                    m.HarmonyInstance?.UnpatchSelf();
                    m.Unregister("o andar a pé do PBSLoader substitui o mod avulso", false);
                    MelonLogger.Warning($"[AndarAPe] Mod avulso '{nome}' desligado: o andar a pé do PBSLoader faz o mesmo. Pode apagar o .dll dele da pasta Mods.");
                }
                catch (Exception e)
                {
                    MelonLogger.Warning($"[AndarAPe] não consegui desligar o mod avulso '{nome}': {e.Message}");
                }
            }
        }

        // O MelonLoader inicializa os mods numa cópia da lista: mesmo desregistrado, o avulso ainda passa pela
        // inicialização, que reaplica os patches Harmony dele. Depois que todos inicializaram, eles saem de vez.
        internal static void DepoisDeTodosIniciarem()
        {
            foreach (var m in _legados)
            {
                try
                {
                    var h = m.HarmonyInstance;
                    if (h == null) continue;
                    int metodos = h.GetPatchedMethods().Count();
                    h.UnpatchSelf();
                    MelonLogger.Msg($"[AndarAPe] {metodos} método(s) com patch do mod avulso '{m.Info?.Name}' desfeitos");
                }
                catch (Exception e) { MelonLogger.Warning($"[AndarAPe] patches do mod avulso '{m.Info?.Name}' ficaram: {e.Message}"); }
            }
        }

        internal static string Resumo() => $"andar a pé: {Pedestre.Estado()}\n";
    }
}
