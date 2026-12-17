using System;
using System.Numerics;

namespace PBSLoaderCommonUtils.Partida
{
    /// <summary>
    /// Cabeça do motorista como uma massa presa numa mola, no estilo do movimento de cabeça do OMSI: atrasa um pouco em
    /// relação ao ônibus e é jogada para o lado contrário da aceleração (para a frente ao frear, para fora na curva, para
    /// baixo no buraco), voltando ao centro sozinha. Eixos no espaço do ônibus: X para a direita, Y para cima, Z para a frente.
    /// Implementação própria; só o comportamento e a ordem de grandeza das molas seguem o simulador.
    /// </summary>
    public sealed class CabecaOmsi
    {
        // Mola e amortecimento por kg de cabeça (1/s² e 1/s). Com 30 de mola, uma freada de 3 m/s² leva a cabeça ~10 cm.
        const float MolaHorizontal = 30f, AmortecimentoHorizontal = 20f;
        const float MolaVertical = 20f, AmortecimentoVertical = 13f;

        // Batentes (m): o encosto segura a cabeça para trás, o corpo sentado alcança pouco para os lados e para a frente.
        public const float LimiteLado = 0.12f, LimiteTras = 0.05f, LimiteFrente = 0.15f, LimiteVertical = 0.08f;

        // Uma batida ou um teleporte gera um pico absurdo de aceleração; acima disto ele é cortado (m/s²).
        const float AceleracaoMaxima = 25f;

        Vector3 _posicao, _velocidade;
        Vector3? _velocidadeOlhoAntes;

        /// <summary>Deslocamento atual da cabeça (m), no espaço do ônibus.</summary>
        public Vector3 Deslocamento => _posicao;

        /// <summary>Quanto do deslocamento vai para a câmera (0 desliga, 1 é o padrão).</summary>
        public float Intensidade { get; set; } = 1f;

        public Vector3 DeslocamentoAplicado => _posicao * Math.Clamp(Intensidade, 0f, 2f);

        public void Zerar()
        {
            _posicao = _velocidade = Vector3.Zero;
            _velocidadeOlhoAntes = null;
        }

        /// <summary>
        /// Um passo de física. <paramref name="velocidadeOlho"/> é a velocidade do ônibus no ponto do olho, já no espaço do
        /// ônibus (inclui o giro da carroceria); <paramref name="rapidezMs"/>, a rapidez do ônibus, que libera o balanço para
        /// os lados e para a frente só depois que ele anda.
        /// </summary>
        public void Passo(float dt, Vector3 velocidadeOlho, float rapidezMs)
        {
            if (!(dt > 0f) || dt > 0.2f || !Finito(velocidadeOlho))
            {
                _velocidadeOlhoAntes = Finito(velocidadeOlho) ? velocidadeOlho : null;
                return;
            }
            Vector3 aceleracao = _velocidadeOlhoAntes is { } antes ? (velocidadeOlho - antes) / dt : Vector3.Zero;
            _velocidadeOlhoAntes = velocidadeOlho;
            if (aceleracao.Length() > AceleracaoMaxima) aceleracao = Vector3.Normalize(aceleracao) * AceleracaoMaxima;

            float andando = Math.Clamp(rapidezMs, 0f, 1f);
            _posicao.X = Mola(ref _velocidade.X, _posicao.X, -aceleracao.X * andando, MolaHorizontal, AmortecimentoHorizontal, dt);
            _posicao.Z = Mola(ref _velocidade.Z, _posicao.Z, -aceleracao.Z * andando, MolaHorizontal, AmortecimentoHorizontal, dt);
            _posicao.Y = Mola(ref _velocidade.Y, _posicao.Y, -aceleracao.Y, MolaVertical, AmortecimentoVertical, dt);

            _posicao.X = Batente(_posicao.X, ref _velocidade.X, -LimiteLado, LimiteLado);
            _posicao.Z = Batente(_posicao.Z, ref _velocidade.Z, -LimiteTras, LimiteFrente);
            _posicao.Y = Batente(_posicao.Y, ref _velocidade.Y, -LimiteVertical, LimiteVertical);
        }

        // Euler semi-implícito: a velocidade nova entra na posição, o que mantém a mola estável no passo da física.
        static float Mola(ref float velocidade, float posicao, float empurrao, float mola, float amortecimento, float dt)
        {
            velocidade += (empurrao - mola * posicao - amortecimento * velocidade) * dt;
            return posicao + velocidade * dt;
        }

        static float Batente(float posicao, ref float velocidade, float minimo, float maximo)
        {
            if (posicao < minimo) { velocidade = Math.Max(0f, velocidade); return minimo; }
            if (posicao > maximo) { velocidade = Math.Min(0f, velocidade); return maximo; }
            return posicao;
        }

        static bool Finito(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    }
}
