using System;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace PBSLoaderCommonUtils.Partida
{
    /// <summary>
    /// Câmera livre 360° nativa do core: corrige o travamento da rotação nas bordas da tela
    /// (<c>MouseOrbitCSHARP.ProcessaCameraLivre</c> no PC usava o delta de <c>Input.mousePosition</c>, que zera ao
    /// encostar na borda). Usa <c>Input.GetAxisRaw</c> e coordena o cursor com <see cref="Entrada.Mouse"/>.
    /// </summary>
    public static class CameraLivre
    {
        /// <summary>Identificador da categoria de preferências e atalhos (compatível com o antigo mod avulso).</summary>
        public const string Categoria = "CameraLivre360";

        internal static MelonPreferences_Entry<bool> Ativo;
        internal static MelonPreferences_Entry<float> Sensibilidade;
        internal static MelonPreferences_Entry<bool> InverterY;
        internal static MelonPreferences_Entry<bool> TravarCursor;
        internal static MelonPreferences_Entry<float> LimitePitch;
        internal static Atalho TeclaLiberarCursor;

        /// <summary>Verdadeiro quando o antigo mod avulso <c>CameraLivre360</c> está instalado e assumiu o controle.</summary>
        public static bool DesativadoPorLegado { get; private set; }

        /// <summary>A correção nativa da câmera livre 360° está habilitada.</summary>
        public static bool Ativa => !DesativadoPorLegado && Ativo != null && Ativo.Value;

        internal static void Iniciar()
        {
            if (ModLegadoPresente())
            {
                DesativadoPorLegado = true;
                MelonLogger.Warning("[CameraLivre] Mod avulso 'CameraLivre360' detectado; mantendo o avulso ativo para evitar conflito. Você pode removê-lo da pasta Mods — a câmera livre 360° agora é nativa do core.");
                return;
            }

            var cat = MelonPreferences.CreateCategory(Categoria, "Câmera livre 360°");
            Ativo = cat.CreateEntry("Ativo", true, "Câmera livre 360° ativa", "Corrige o travamento da câmera livre nas bordas da tela");
            Sensibilidade = cat.CreateEntry("Sensibilidade", 2.5f, "Sensibilidade", "Graus por unidade de Mouse X/Y");
            InverterY = cat.CreateEntry("InverterY", false, "Inverter eixo vertical", "Inverte o movimento vertical do mouse na câmera livre");
            TravarCursor = cat.CreateEntry("TravarCursor", true, "Prender cursor na câmera livre", "Prende e esconde o cursor no centro enquanto a câmera livre estiver ativa");
            LimitePitch = cat.CreateEntry("LimitePitch", 89f, "Ângulo máximo vertical", "Ângulo máximo para cima/baixo (evita virar de ponta-cabeça)");
            TeclaLiberarCursor = Atalhos.Registrar(Categoria, "LiberarCursor", "Soltar o cursor na câmera livre", "LeftAlt",
                descricao: "Segure para soltar o cursor e usar a interface (a câmera para de girar)", deSegurar: true);
        }

        static bool ModLegadoPresente()
        {
            foreach (var m in MelonBase.RegisteredMelons)
            {
                var nome = m?.Info?.Name;
                if (nome != null && nome.Equals("CameraLivre360", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        internal static string Resumo() =>
            DesativadoPorLegado
                ? "câmera livre 360°: delegada ao mod avulso CameraLivre360\n"
                : $"câmera livre 360°: {(Ativa ? "ativa" : "desligada")} (sensibilidade {Sensibilidade?.Value ?? 0f:0.##}, travar cursor {TravarCursor?.Value ?? false})\n";

        [HarmonyPatch(typeof(MouseOrbitCSHARP), nameof(MouseOrbitCSHARP.ProcessaCameraLivre))]
        internal static class PatchCameraLivre
        {
            static int _ultimoFrame = -10;
            static float _yaw, _pitch;

            // Mesma condição que o código original usa para escolher o ramo do mouse (PC).
            // O outro ramo (joystick na tela, mobile) já acumula yaw sem limite e não precisa de correção.
            static bool RamoDoMouse()
            {
                if (MepMobileControls.esconderControlesMobile) return true;
                var mmc = MepMobileControls.instance;
                return mmc != null && mmc.tahNoModoFoto;
            }

            static void Prefix(MouseOrbitCSHARP __instance, out bool __state)
            {
                __state = !DesativadoPorLegado && Ativo != null && Ativo.Value && !Vista.Assumida && !Sdk.ModoSeguro && RamoDoMouse();
                if (!__state) return;

                // Zera o delta do FlyCam original: ele vai reaplicar o ângulo atual sem mudança.
                __instance.lastMouse = Input.mousePosition;

                // Câmera livre acabou de ser ativada: parte da orientação atual.
                if (Time.frameCount - _ultimoFrame > 1)
                {
                    var e = __instance.transform.eulerAngles;
                    _yaw = e.y;
                    _pitch = e.x > 180f ? e.x - 360f : e.x;
                }
                _ultimoFrame = Time.frameCount;
            }

            static void Postfix(MouseOrbitCSHARP __instance, bool __state)
            {
                if (!__state) return;

                // Painel de algum mod aberto (cursor pedido solto), pausa ou tecla de liberar param o giro:
                // mexer o mouse na interface não pode girar a câmera atrás dela.
                bool liberar = (TeclaLiberarCursor != null && TeclaLiberarCursor.Segurando) || Mouse.Solto || Sessao.Pausado;
                // Pedido renovado a cada frame: quando a câmera livre para de ser processada, o cursor volta sozinho.
                Mouse.Prender(Categoria, !liberar && TravarCursor.Value);

                if (liberar || __instance.IgnoraMouseNoTopoDaTela())
                {
                    __instance.lastMouse = Input.mousePosition;
                    return;
                }

                float sens = Sensibilidade.Value;
                float dx = Input.GetAxisRaw("Mouse X") * sens;
                float dy = Input.GetAxisRaw("Mouse Y") * sens;
                if (InverterY.Value) dy = -dy;

                float lim = Mathf.Clamp(LimitePitch.Value, 10f, 89f);
                _yaw = Mathf.Repeat(_yaw + dx, 360f); // gira para sempre, sem acumular erro de float
                _pitch = Mathf.Clamp(_pitch - dy, -lim, lim);

                __instance.transform.rotation = Quaternion.Euler(_pitch, _yaw, 0f);
                __instance.lastMouse = Input.mousePosition;
            }
        }
    }
}
