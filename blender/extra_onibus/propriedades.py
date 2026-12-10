"""Propriedades guardadas no .blend: o papel de cada objeto e os dados do pacote na cena."""
import bpy
from bpy.props import (BoolProperty, CollectionProperty, EnumProperty, FloatProperty, FloatVectorProperty, IntProperty,
                       PointerProperty, StringProperty)

from . import pacote

PAPEIS = [
    ("NENHUM", "Nenhum", "Só aparece no modelo"),
    ("RODA", "Roda", "Uma roda do ônibus"),
    ("VOLANTE", "Volante", "Gira com a direção"),
    ("PORTA", "Folha de porta", "Uma folha de uma porta de passageiros"),
    ("BANCO", "Banco", "Lugar de passageiro sentado"),
    ("AREA_EM_PE", "Área de passageiros (em pé)", "Malha lisa onde os passageiros podem ficar em pé (fica invisível no jogo)"),
    ("JUNTA", "Junta", "Pivô da articulação entre duas partes"),
    ("SANFONA", "Sanfona", "Fole ou aro central da articulação entre duas partes"),
    ("BOTAO", "Botão", "Botão clicável do painel"),
    ("ANIMAR", "Animação", "Ponteiro, alavanca ou luz que segue o estado"),
    ("TELA", "Tela", "Tela do painel desenhada por script Lua"),
    ("MONITOR", "Monitor ao vivo", "Tela no painel que exibe a imagem de uma câmera (ré, portas, salão)"),
    ("LUZ", "Luz real", "Farol (spot) ou luminária do salão/cabine (ponto) que ilumina o ambiente"),
    ("CAMERA", "Câmera / Espelho", "Cabeça do motorista, câmera de passageiro, retrovisor ou câmera de monitor"),
    ("BANCO_MOTORISTA", "Banco do Motorista", "Posição do personagem motorista sentado no banco"),
]
FUNCOES_CAMERA = [
    ("monitor", "Câmera para monitor (ré / portas / salão)", "Usada como fonte de um objeto marcado como Monitor ao vivo"),
    ("motorista", "Motorista (cabeça)", "Posição inicial da câmera do motorista"),
    ("passageiro", "Passageiro (cabine)", "Posição da câmera de passageiro"),
    ("espelho_esquerdo", "Retrovisor esquerdo", "Posição e rotação do espelho esquerdo"),
    ("espelho_direito", "Retrovisor direito", "Posição e rotação do espelho direito"),
    ("espelho_meio", "Retrovisor interno", "Posição e rotação do espelho interno"),
]
# Mantemos os números 0..5 das posições originais para não deslocar .blend salvos antes dos novos eixos.
POSICOES_RODA = [
    ("dianteira_esquerda", "Dianteira esquerda", "1º eixo dianteiro (esquerdo)", "NONE", 0),
    ("dianteira_direita", "Dianteira direita", "1º eixo dianteiro (direito)", "NONE", 1),
    ("dianteira_2_esquerda", "2ª dianteira esquerda", "2º eixo dianteiro esterçante (trucado frontal / trucado duplo)", "NONE", 6),
    ("dianteira_2_direita", "2ª dianteira direita", "2º eixo dianteiro esterçante (trucado frontal / trucado duplo)", "NONE", 7),
    ("traseira_esquerda", "Traseira esquerda", "1º eixo traseiro / tração (esquerdo)", "NONE", 2),
    ("traseira_direita", "Traseira direita", "1º eixo traseiro / tração (direito)", "NONE", 3),
    ("traseira_2_esquerda", "2ª traseira esquerda", "2º eixo traseiro / truck (trucado / trucado duplo)", "NONE", 8),
    ("traseira_2_direita", "2ª traseira direita", "2º eixo traseiro / truck (trucado / trucado duplo)", "NONE", 9),
    ("parte_esquerda", "Parte: esquerda", "1º eixo de uma parte do articulado", "NONE", 4),
    ("parte_direita", "Parte: direita", "1º eixo de uma parte do articulado", "NONE", 5),
    ("parte_2_esquerda", "Parte: 2ª esquerda", "2º eixo da parte traseira (superarticulado)", "NONE", 10),
    ("parte_2_direita", "Parte: 2ª direita", "2º eixo da parte traseira (superarticulado)", "NONE", 11),
]
EIXOS = [(e, e, "") for e in ("x", "y", "z", "-x", "-y", "-z")]
CUSTOM_ID = "__CUSTOM__"
NONE_ID = "__NONE__"

PREDEF_LUZ = [
    ("jogo.farol", "Farol baixo", "jogo.farol"),
    ("jogo.farol_alto", "Farol alto", "jogo.farol_alto"),
    ("jogo.luz_interna_1", "Luz do salão 1", "jogo.luz_interna_1"),
    ("jogo.luz_interna_2", "Luz do salão 2", "jogo.luz_interna_2"),
    ("jogo.luz_interna_3", "Luz do salão 3", "jogo.luz_interna_3"),
    ("jogo.re", "Luz de ré", "jogo.re"),
    ("jogo.freio > 0.05", "Luz de freio", "jogo.freio > 0.05"),
    ("jogo.seta_esquerda e jogo.pisca_aceso", "Seta esquerda (piscando)", "jogo.seta_esquerda e jogo.pisca_aceso"),
    ("jogo.seta_direita e jogo.pisca_aceso", "Seta direita (piscando)", "jogo.seta_direita e jogo.pisca_aceso"),
    ("jogo.porta_d1", "Degrau / Porta D1 aberta", "jogo.porta_d1"),
    ("jogo.portas_abertas", "Qualquer porta aberta", "jogo.portas_abertas"),
    ("jogo.eletrica", "Elétrica ligada", "jogo.eletrica"),
    ("jogo.parada_solicitada", "Parada solicitada", "jogo.parada_solicitada"),
]

PREDEF_MONITOR = [
    ("jogo.eletrica", "Sempre com elétrica ligada", "jogo.eletrica"),
    ("jogo.re", "Câmera de ré (marcha ré)", "jogo.re"),
    ("jogo.portas_abertas", "Qualquer porta aberta", "jogo.portas_abertas"),
    ("jogo.porta_d1", "Porta D1 aberta", "jogo.porta_d1"),
    ("jogo.porta_d2", "Porta D2 aberta", "jogo.porta_d2"),
    ("jogo.porta_d3", "Porta D3 aberta", "jogo.porta_d3"),
    ("jogo.velocidade_kmh < 15 e jogo.eletrica", "Manobra (< 15 km/h)", "jogo.velocidade_kmh < 15 e jogo.eletrica"),
]

PREDEF_ANIMACAO = [
    ("jogo.velocidade_kmh", "Velocímetro (km/h)", "jogo.velocidade_kmh"),
    ("jogo.rpm", "Conta-giros (RPM)", "jogo.rpm"),
    ("combustivel.nivel", "Combustível (0 a 1)", "combustivel.nivel"),
    ("ar.pressao_bar", "Pressão do ar (bar)", "ar.pressao_bar"),
    ("motor.temperatura_c", "Temperatura do motor (°C)", "motor.temperatura_c"),
    ("eletrica.tensao_v", "Tensão da bateria (V)", "eletrica.tensao_v"),
    ("jogo.acelerador", "Pedal do acelerador", "jogo.acelerador"),
    ("jogo.freio", "Pedal do freio", "jogo.freio"),
    ("jogo.freio_de_mao", "Freio de mão (espia/alavanca)", "jogo.freio_de_mao"),
    ("jogo.eletrica", "Elétrica ligada", "jogo.eletrica"),
    ("jogo.motor", "Motor ligado", "jogo.motor"),
    ("jogo.farol", "Farol baixo (espia)", "jogo.farol"),
    ("jogo.farol_alto", "Farol alto (espia)", "jogo.farol_alto"),
    ("jogo.seta_esquerda e jogo.pisca_aceso", "Seta esquerda (espia)", "jogo.seta_esquerda e jogo.pisca_aceso"),
    ("jogo.seta_direita e jogo.pisca_aceso", "Seta direita (espia)", "jogo.seta_direita e jogo.pisca_aceso"),
    ("jogo.portas_abertas", "Portas abertas (espia)", "jogo.portas_abertas"),
    ("jogo.parada_solicitada", "Parada solicitada (espia)", "jogo.parada_solicitada"),
    ("ar.alarme", "Alarme de ar baixo (espia)", "ar.alarme"),
    ("combustivel.reserva", "Reserva de combustível (espia)", "combustivel.reserva"),
    ("motor.superaquecido", "Superaquecimento (espia)", "motor.superaquecido"),
    ("jogo.re", "Marcha ré", "jogo.re"),
    ("jogo.limpadores", "Limpadores (0 / 1 / 2)", "jogo.limpadores"),
    ("clima.chuva", "Chuva (0 a 1)", "clima.chuva"),
]

FAIXAS_ANIMACAO = {
    "jogo.velocidade_kmh": (0.0, 120.0),
    "jogo.rpm": (0.0, 3000.0),
    "combustivel.nivel": (0.0, 1.0),
    "ar.pressao_bar": (0.0, 10.0),
    "motor.temperatura_c": (40.0, 120.0),
    "eletrica.tensao_v": (18.0, 30.0),
    "jogo.acelerador": (0.0, 1.0),
    "jogo.freio": (0.0, 1.0),
    "jogo.limpadores": (0.0, 2.0),
    "clima.chuva": (0.0, 1.0),
}

PREDEF_TRAVA = [
    (NONE_ID, "Nenhuma (sem trava)", "Botão funciona sempre"),
    ("jogo.eletrica", "Elétrica ligada", "jogo.eletrica"),
    ("jogo.motor", "Motor ligado", "jogo.motor"),
    ("jogo.velocidade_kmh < 5", "Ônibus parado (< 5 km/h)", "jogo.velocidade_kmh < 5"),
    ("jogo.freio_de_mao", "Freio de mão puxado", "jogo.freio_de_mao"),
    ("jogo.marcha == 0", "Ponto morto (Neutro)", "jogo.marcha == 0"),
    ("jogo.eletrica e jogo.marcha == 0", "Elétrica + Neutro (partida)", "jogo.eletrica e jogo.marcha == 0"),
]

PREDEF_CLIPE = [
    ("jogo.portas_abertas", "Qualquer porta aberta", "jogo.portas_abertas"),
    ("jogo.porta_d1", "Porta D1 aberta", "jogo.porta_d1"),
    ("jogo.porta_d2", "Porta D2 aberta", "jogo.porta_d2"),
    ("jogo.porta_d3", "Porta D3 aberta", "jogo.porta_d3"),
    ("jogo.porta_e1", "Porta E1 aberta", "jogo.porta_e1"),
    ("jogo.limpadores > 0", "Limpadores ligados", "jogo.limpadores > 0"),
    ("jogo.freio_de_mao", "Freio de mão puxado", "jogo.freio_de_mao"),
    ("jogo.eletrica", "Elétrica ligada", "jogo.eletrica"),
    ("jogo.farol", "Farol ligado", "jogo.farol"),
]


def _enum_expressao(nome: str, opcoes: list[tuple[str, str, str]], campo_texto: str, campo_custom: str, ao_escolher=None):
    itens = [(chave, rotulo, desc) for chave, rotulo, desc in opcoes] + [
        (CUSTOM_ID, "Personalizado (digitar expressão)...", "Escreva uma expressão livre ou bind personalizada")
    ]
    valores = ["" if chave == NONE_ID else chave for chave, _, _ in opcoes]
    indice_custom = len(valores)

    def _get(self) -> int:
        if getattr(self, campo_custom, False):
            return indice_custom
        atual = getattr(self, campo_texto, "").strip()
        try:
            return valores.index(atual)
        except ValueError:
            return indice_custom

    def _set(self, indice: int) -> None:
        if indice == indice_custom or not (0 <= indice < len(valores)):
            setattr(self, campo_custom, True)
            return
        setattr(self, campo_custom, False)
        valor = valores[indice]
        setattr(self, campo_texto, valor)
        if ao_escolher is not None:
            ao_escolher(self, valor)

    return EnumProperty(name=nome, items=itens, get=_get, set=_set)


def _ao_escolher_anim_valor(self, valor: str):
    if valor in FAIXAS_ANIMACAO:
        self.anim_de = FAIXAS_ANIMACAO[valor]


def _ao_mudar_tipo_botao(self, _context):
    if self.botao_tipo == "giratorio" and self.botao_giro_graus == 0:
        self.botao_giro_graus = 45.0
        self.botao_giro_eixo = "y"
        self.botao_curso_mm = 0.0
    elif self.botao_tipo != "giratorio" and self.botao_curso_mm == 0 and self.botao_giro_graus == 45.0:
        self.botao_curso_mm = 3.0
        self.botao_giro_graus = 0.0
        self.botao_giro_eixo = "x"


def _ao_mudar_papel(self, _context):
    if self.papel != "LUZ":
        return
    obj = getattr(self, "id_data", None)
    is_point = (obj is not None and obj.type == "LIGHT" and obj.data is not None and obj.data.type != "SPOT") or self.luz_tipo == "ponto"
    if is_point and abs(self.luz_alcance_m - 25.0) < 0.01:
        self.luz_alcance_m = 4.0
        if abs(self.luz_intensidade - 1.0) < 0.01:
            self.luz_intensidade = 0.65
        if abs(self.luz_atmosfera - 0.65) < 0.01:
            self.luz_atmosfera = 0.45


def _ao_mudar_tipo_luz(self, _context):
    if self.luz_tipo == "ponto" and abs(self.luz_alcance_m - 25.0) < 0.01:
        self.luz_alcance_m = 4.0
        if abs(self.luz_intensidade - 1.0) < 0.01:
            self.luz_intensidade = 0.65
        if abs(self.luz_atmosfera - 0.65) < 0.01:
            self.luz_atmosfera = 0.45
    elif self.luz_tipo == "spot" and abs(self.luz_alcance_m - 4.0) < 0.01:
        self.luz_alcance_m = 25.0
        if abs(self.luz_intensidade - 0.65) < 0.01:
            self.luz_intensidade = 1.0
        if abs(self.luz_atmosfera - 0.45) < 0.01:
            self.luz_atmosfera = 0.65


def _ao_escolher_luz_quando(self, valor: str):
    if "luz_interna" in valor or "porta" in valor:
        if abs(self.luz_intensidade - 1.0) < 0.01:
            self.luz_intensidade = 0.65
        if abs(self.luz_alcance_m - 25.0) < 0.01:
            self.luz_alcance_m = 4.0
        if abs(self.luz_atmosfera - 0.65) < 0.01:
            self.luz_atmosfera = 0.45
    elif valor in ("jogo.re", "jogo.freio > 0.05") or "seta_" in valor:
        if abs(self.luz_alcance_m - 25.0) < 0.01:
            self.luz_alcance_m = 5.0


class ExtraObjeto(bpy.types.PropertyGroup):
    papel: EnumProperty(name="Papel no Extra", items=PAPEIS, default="NENHUM", update=_ao_mudar_papel)
    roda_posicao: EnumProperty(name="Posição", items=POSICOES_RODA)
    parte: IntProperty(name="Parte", description="1 = primeira parte depois da frente", min=1, max=2, default=1)
    area_em_pe_espacamento: FloatProperty(name="Espaçamento (m)", min=0.25, max=2.0, default=0.50,
                                          description="Distância mínima entre passageiros em pé na área")
    area_em_pe_antes_catraca: BoolProperty(name="Antes da catraca", default=False,
                                           description="Marca os lugares desta área como antes da catraca")
    area_em_pe_parte: IntProperty(name="Parte (0 = frente)", min=0, max=2, default=0,
                                  description="0 = frente/rígido, 1 = 1º reboque, 2 = 2º reboque")
    sanfona_miolo: BoolProperty(name="Aro central (miolo)", description="Fica no meio da junta (50% de cada parte) sem esticar como o fole")
    voltas: FloatProperty(name="Voltas de batente a batente", min=0.5, max=8, default=2.5)
    porta_lado: EnumProperty(name="Lado", items=[("direito", "Direito", ""), ("esquerdo", "Esquerdo", "")])
    porta_numero: IntProperty(name="Porta nº", description="Ordem da porta no lado, da frente para trás", min=1, max=6, default=1)
    porta_folha: IntProperty(name="Folha", min=1, max=2, default=1)
    porta_uso: EnumProperty(name="Uso", items=[("entrada", "Entrada", ""), ("saida", "Saída", ""), ("ambas", "Ambas", "")])
    porta_animacao: EnumProperty(
        name="Animação",
        items=[
            ("girar", "Girar (dobrável / pivotante)", "Gira a folha em torno do pivô"),
            ("deslizante", "Deslizante (BRT / correr)", "Desliza a folha ao longo da lateral do ônibus"),
            ("clipe", "Clipe do Blender", "O jogo não move a folha; você anima com [[clipe]] ligado a jogo.porta_d1..."),
        ],
        default="girar",
    )
    porta_angulo: FloatProperty(name="Ângulo (°)", min=-180, max=180, default=-90,
                                description="Graus que esta folha gira ao abrir (modo girar)")
    porta_deslocamento: FloatProperty(name="Deslocamento (m)", min=-3, max=3, default=-0.65,
                                      description="Metros ao longo do ônibus ao abrir (+ frente, − trás; modo deslizante)")
    porta_tempo: FloatProperty(name="Tempo (s)", min=0.1, max=10, default=1.2,
                               description="Duração da abertura/fechamento desta folha em segundos")
    botao_nome: StringProperty(name="Nome na dica")
    botao_tipo: EnumProperty(
        name="Tipo",
        items=[
            ("alternar", "Alternar (interruptor / switch)", "Trava acionado enquanto ligado e volta ao desligar"),
            ("pulso", "Pulso (campainha)", "Aciona e volta sozinho a cada clique"),
            ("pressionar", "Pressionar (segurar)", "Ativo e acionado enquanto segura"),
            ("giratorio", "Giratório (seletor segmentado)", "Gira por estágios a cada clique (esquerdo avança, direito volta)"),
        ],
        update=_ao_mudar_tipo_botao,
    )
    botao_estado: StringProperty(name="Estado / Parâmetro", description="Estado sim/não (ou parâmetro numérico no tipo giratório)")
    botao_acao: EnumProperty(name="Ação do jogo", items=list(pacote.ACOES_BOTAO))
    botao_requer_custom: BoolProperty(default=False)
    botao_requer_predef: _enum_expressao("Trava (requer)", PREDEF_TRAVA, "botao_requer", "botao_requer_custom")
    botao_requer: StringProperty(name="Expressão da trava", description="Expressão; o botão só funciona com ela verdadeira")
    botao_bloqueado: StringProperty(name="Texto da trava")
    botao_evento: StringProperty(name="Evento", description="Entregue a ao_evento() dos scripts das telas")
    botao_posicoes: IntProperty(name="Posições", min=2, max=12, default=3,
                                description="Quantos estágios o seletor giratório tem (ex.: 3 = Off/Baixo/Alto)")
    botao_curso_mm: FloatProperty(name="Afunda (mm)", min=0, max=50, default=3)
    botao_curso_eixo: EnumProperty(name="Afunda no eixo", items=EIXOS, default="-y")
    botao_giro_graus: FloatProperty(name="Gira (°)", min=-360, max=360, default=0,
                                    description="Graus que a peça gira ao acionar (switch/gangorra) ou por posição (giratório); 0 = não gira")
    botao_giro_eixo: EnumProperty(name="Gira no eixo", items=EIXOS, default="x")
    anim_tipo: EnumProperty(name="Tipo", items=[("girar", "Girar", ""), ("mover", "Mover", ""), ("mostrar", "Mostrar", "")])
    anim_eixo: EnumProperty(name="Eixo local", items=EIXOS, default="y")
    anim_valor_custom: BoolProperty(default=False)
    anim_valor_predef: _enum_expressao("Valor", PREDEF_ANIMACAO, "anim_valor", "anim_valor_custom", _ao_escolher_anim_valor)
    anim_valor: StringProperty(name="Expressão do valor", default="jogo.velocidade_kmh", description="Expressão do estado, ex.: jogo.rpm")
    anim_de: FloatVectorProperty(name="Entrada de/até", size=2, default=(0.0, 120.0))
    anim_para: FloatVectorProperty(name="Saída de/até", size=2, default=(0.0, 1.0), description="Graus (girar) ou mm (mover)")
    anim_suavizar: FloatProperty(name="Suavizar (s)", min=0, max=10, default=0.2)
    tela_largura: IntProperty(name="Largura (px)", min=16, max=1024, default=256)
    tela_altura: IntProperty(name="Altura (px)", min=16, max=1024, default=128)
    tela_script: StringProperty(name="Script", subtype="FILE_PATH", description="Arquivo .lua da tela; a exportação o copia para scripts/ do pacote")
    tela_hz: FloatProperty(name="Atualizações por segundo", min=1, max=30, default=10)
    luz_tipo: EnumProperty(
        name="Tipo de luz",
        items=[("spot", "Spot (farol / foco)", ""), ("ponto", "Ponto (salão / cabine)", "")],
        default="spot",
        update=_ao_mudar_tipo_luz,
    )
    luz_quando_custom: BoolProperty(default=False)
    luz_quando_predef: _enum_expressao("Acende quando", PREDEF_LUZ, "luz_quando", "luz_quando_custom", _ao_escolher_luz_quando)
    luz_quando: StringProperty(name="Expressão", default="jogo.farol",
                               description="Expressão do Extra (ex.: jogo.farol, jogo.farol_alto, jogo.luz_interna_1, jogo.re)")
    luz_cor: FloatVectorProperty(name="Cor", subtype="COLOR", size=3, min=0.0, max=1.0, default=(1.0, 0.96, 0.85))
    luz_intensidade: FloatProperty(name="Intensidade", min=0.01, max=50, default=1.0)
    luz_alcance_m: FloatProperty(name="Alcance (m)", min=0.2, max=200, default=25.0)
    luz_atmosfera: FloatProperty(name="Atmosfera / feixe", min=0.0, max=3.0, default=0.65,
                                 description="Feixe/halo volumétrico no ar (0 = desligado, 0.65 = suave, até 3 = mais forte)")
    luz_angulo: FloatProperty(name="Abertura (°)", min=5, max=175, default=60.0)
    luz_direcao: EnumProperty(name="Direção (se não for Light)", items=[("", "Nativa da Light do Blender", "")] + EIXOS, default="")
    camera_funcao: EnumProperty(name="Função", items=FUNCOES_CAMERA, default="monitor")
    monitor_camera: PointerProperty(name="Câmera", type=bpy.types.Object, description="Objeto (Camera ou Empty) de onde o monitor filma")
    monitor_quando_custom: BoolProperty(default=False)
    monitor_quando_predef: _enum_expressao("Liga quando", PREDEF_MONITOR, "monitor_quando", "monitor_quando_custom")
    monitor_quando: StringProperty(name="Expressão", default="jogo.eletrica",
                                   description="Expressão do Extra (ex.: jogo.re, jogo.eletrica, jogo.portas_abertas)")
    monitor_largura: IntProperty(name="Largura (px)", min=64, max=1024, default=512)
    monitor_altura: IntProperty(name="Altura (px)", min=64, max=1024, default=256)
    monitor_fov: FloatProperty(name="Campo de visão (°)", min=20, max=150, default=90.0)
    monitor_hz: FloatProperty(name="Quadros por segundo", min=1, max=30, default=15.0)
    monitor_espelhar: BoolProperty(name="Espelhar horizontal", default=False,
                                   description="Inverte esquerda/direita (útil para câmera de ré)")


class ExtraValor(bpy.types.PropertyGroup):
    nome: StringProperty(name="Nome", default="painel.estado")
    tipo: EnumProperty(name="Tipo", items=[("estado", "Estado (sim/não)", ""), ("parametro", "Parâmetro (número)", "")])
    salvar: BoolProperty(name="Salvar entre sessões")
    inicial_ligado: BoolProperty(name="Começa ligado")
    inicial: FloatProperty(name="Inicial")
    unidade: StringProperty(name="Unidade")


class ExtraParte(bpy.types.PropertyGroup):
    massa_kg: FloatProperty(name="Massa (kg)", min=500, max=40000, default=7000)
    colecao: PointerProperty(name="Coleção", type=bpy.types.Collection, description="Tudo que se move com esta parte")


class ExtraClipe(bpy.types.PropertyGroup):
    acao: PointerProperty(name="Ação", type=bpy.types.Action)
    quando_custom: BoolProperty(default=False)
    quando_predef: _enum_expressao("Toca quando", PREDEF_CLIPE, "quando", "quando_custom")
    quando: StringProperty(name="Expressão", default="jogo.portas_abertas", description="Expressão; para a frente quando fica verdadeira, volta quando fica falsa")
    velocidade: FloatProperty(name="Velocidade", min=0.05, max=20, default=1)


class ExtraFisica(bpy.types.PropertyGroup):
    """Espelha fisica.Fisica (mesmos nomes); os padrões são os do O-500U de teste."""
    marcha_lenta_rpm: FloatProperty(name="Marcha lenta (rpm)", min=300, max=1500, default=600)
    corte_rpm: FloatProperty(name="Corte (rpm)", min=800, max=8000, default=2450)
    inercia_kgm2: FloatProperty(name="Inércia (kg·m²)", min=0.1, max=50, default=2.2)
    torque: StringProperty(name="Curva de torque", description='Pares "rpm:N·m" separados por espaço',
                           default="600:420 800:580 1000:810 1200:950 1600:950 1800:915 2000:875 2200:830 2400:740 2500:650")
    cambio: EnumProperty(name="Câmbio", items=[("automatico", "Automático", ""), ("manual", "Manual", "")])
    relacoes: StringProperty(name="Relações", description="Da 1ª à última, separadas por espaço", default="3.43 2.01 1.42 1.00 0.83 0.59")
    re: FloatProperty(name="Ré", min=0.1, max=20, default=4.84)
    troca_s: FloatProperty(name="Tempo de troca (s)", min=0, max=3, default=0.4)
    sobe_leve_kmh: StringProperty(name="Sobe com pé leve (km/h)", description="Uma velocidade por troca", default="13 22 32 45 55")
    sobe_fundo_kmh: StringProperty(name="Sobe com pé no fundo (km/h)", description="Uma velocidade por troca", default="18 33 48 68 84")
    histerese: FloatProperty(name="Histerese", min=0.3, max=0.95, default=0.7)
    kickdown: BoolProperty(name="Kickdown", default=True)
    multiplicacao_estol: FloatProperty(name="Multiplicação no estol", min=1, max=4, default=2.4)
    rpm_estol: FloatProperty(name="Rotação de estol", min=500, max=8000, default=1750)
    acoplamento: FloatProperty(name="Acoplamento", min=0.5, max=0.98, default=0.85)
    trava_desde_marcha: IntProperty(name="Trava do conversor desde a marcha", min=1, max=16, default=2)
    embreagem_torque_nm: FloatProperty(name="Embreagem (N·m)", min=100, max=20000, default=1400)
    retarder: BoolProperty(name="Retarder", default=True)
    retarder_niveis: IntProperty(name="Níveis", min=1, max=8, default=4)
    retarder_torque_nm: FloatProperty(name="Torque máximo (N·m)", min=100, max=20000, default=2500)
    diferencial: FloatProperty(name="Diferencial", min=1, max=20, default=5.857)
    freio_torque_nm: FloatProperty(name="Freio por roda (N·m, 0 = do jogo)", min=0, max=200000, default=0)
    freio_de_mao_nm: FloatProperty(name="Freio de mão (N·m, 0 = do jogo)", min=0, max=200000, default=0)
    suspensao: EnumProperty(name="Suspensão", items=[("ar", "A ar", ""), ("mola", "Mola", ""), ("jogo", "A do jogo", "")])
    mola_rigidez_kn_m: FloatProperty(name="Rigidez (kN/m)", min=10, max=2000, default=250)
    mola_amortecedor_kns_m: FloatProperty(name="Amortecedor (kN·s/m)", min=0.5, max=500, default=25)
    ar_frequencia_hz: FloatProperty(name="Frequência (Hz)", min=0.6, max=3, default=1.2)
    ar_amortecimento: FloatProperty(name="Amortecimento", min=0.05, max=1, default=0.3)
    ar_nivelamento_mm_s: FloatProperty(name="Nivelamento (mm/s)", min=1, max=200, default=15)
    ajoelhar_mm: FloatProperty(name="Ajoelhar (mm)", min=0, max=200, default=70)
    ajoelhar_lado: EnumProperty(name="Lado que ajoelha", items=[("direito", "Direito", ""), ("esquerdo", "Esquerdo", "")])
    ajoelhar_eixos: EnumProperty(name="Eixos que ajoelham", items=[("dianteiro", "Dianteiro", ""), ("todos", "Todos", "")])
    elevar_mm: FloatProperty(name="Elevar (mm)", min=0, max=200, default=60)
    articulacao_amortecimento_knms_rad: FloatProperty(name="Amortecimento da junta", min=0, max=300, default=40)
    articulacao_limite_graus: FloatProperty(name="Limite da junta (°)", min=5, max=55, default=45)
    arrefecimento: BoolProperty(name="Arrefecimento", default=True)
    radiador_kw_c: FloatProperty(name="Radiador (kW/°C)", min=0.1, max=20, default=2.8)
    ambiente_c: FloatProperty(name="Ambiente (°C)", min=-30, max=50, default=25)
    eletrico: BoolProperty(name="Elétrico", default=True)
    tensao_v: EnumProperty(name="Tensão", items=[("24", "24 V", ""), ("12", "12 V", "")])
    bateria_ah: FloatProperty(name="Bateria (Ah)", min=20, max=1000, default=170)
    alternador_a: FloatProperty(name="Alternador (A)", min=20, max=1000, default=150)
    combustivel: BoolProperty(name="Combustível", default=True)
    tanque_l: FloatProperty(name="Tanque (L)", min=20, max=2000, default=275)
    consumo_g_kwh: FloatProperty(name="Consumo específico (g/kWh)", min=150, max=400, default=205)


class ExtraCena(bpy.types.PropertyGroup):
    id: StringProperty(name="Id", default="meu-onibus")
    nome: StringProperty(name="Nome", default="Meu ônibus")
    autor: StringProperty(name="Autor")
    versao: StringProperty(name="Versão", default="1.0.0")
    # Números 0..2 preservados para compatibilidade com .blend antigos (rigido=0, articulado=1, biarticulado=2).
    chassi: EnumProperty(
        name="Chassi",
        items=[
            ("rigido", "Rígido (4x2)", "2 eixos: 1 dianteiro + 1 traseiro", "NONE", 0),
            ("trucado", "Trucado (6x2)", "3 eixos: 1 dianteiro + 2 traseiros (ex.: O-500RS/RSD)", "NONE", 3),
            ("trucado_frontal", "Trucado frontal (6x2)", "3 eixos: 2 dianteiros esterçantes + 1 traseiro (ex.: VW 26.280)", "NONE", 4),
            ("trucado_duplo", "Trucado duplo (8x2)", "4 eixos: 2 dianteiros esterçantes + 2 traseiros (ex.: DD)", "NONE", 5),
            ("articulado", "Articulado (6x2)", "2 partes, 3 eixos (1 eixo no reboque)", "NONE", 1),
            ("superarticulado", "Superarticulado (8x2)", "2 partes, 4 eixos (2 eixos no reboque)", "NONE", 6),
            ("biarticulado", "Biarticulado (8x2)", "3 partes, 4 eixos (puxador)", "NONE", 2),
        ],
    )
    chassi_direcional: BoolProperty(
        name="Eixo traseiro direcional",
        default=True,
        description="No trucado (6x2) e trucado duplo (8x2), esterça o último eixo traseiro",
    )
    massa_kg: FloatProperty(name="Massa da frente (kg)", min=1000, max=60000, default=11000)
    tracao: EnumProperty(name="Tração", items=[("empurrador", "Empurrador", ""), ("puxador", "Puxador", "")])
    raio_m: FloatProperty(name="Raio das rodas (m)", min=0.2, max=1.5, default=0.5)
    pasta: StringProperty(name="Pasta do pacote", subtype="DIR_PATH", description="Pasta do ônibus em mods/buses")
    pasta_skins: StringProperty(name="Pasta de skins", default="skins",
                                description="Pasta dentro do pacote com os .txt e .png das skins (ex.: skins); vazio para não usar")
    gerar_fisica: BoolProperty(name="Gerar o fisica.toml pelo plugin", default=True,
                               description="Desligado, o plugin não mexe no fisica.toml que estiver na pasta")
    fisica: PointerProperty(type=ExtraFisica)
    som_modo: EnumProperty(
        name="Sistema de som",
        items=[
            ("classico", "Clássico", "Sons padrão do jogo ou um sounds1.txt clássico (sem FMOD)"),
            ("fmod", "FMOD", "Bancos do FMOD Studio em som/ (sons clássicos do ônibus ficam mudos)"),
        ],
        default="classico",
    )
    som_classico_arquivo: StringProperty(
        name="Arquivo de som clássico",
        subtype="FILE_PATH",
        description="Opcional: arquivo sounds1.txt dentro da pasta do pacote; vazio usa os sons padrão do jogo",
    )
    som_guids: BoolProperty(name="Levar os arquivos de GUIDs", default=True,
                            description="Copia GUIDs.txt e .bank.guids junto com os bancos; dão nome aos eventos quando falta o Master.strings.bank")
    pasta_som: StringProperty(name="Bancos do FMOD", subtype="DIR_PATH",
                              description="Pasta de build do FMOD Studio (Build/Desktop); os .bank são copiados para som/ do pacote")
    valores: CollectionProperty(type=ExtraValor)
    valor_ativo: IntProperty()
    partes: CollectionProperty(type=ExtraParte)
    parte_ativa: IntProperty()
    clipes: CollectionProperty(type=ExtraClipe)
    clipe_ativo: IntProperty()


CLASSES = (ExtraObjeto, ExtraValor, ExtraParte, ExtraClipe, ExtraFisica, ExtraCena)


def registrar():
    for classe in CLASSES:
        bpy.utils.register_class(classe)
    bpy.types.Object.extra_onibus = PointerProperty(type=ExtraObjeto)
    bpy.types.Scene.extra_onibus = PointerProperty(type=ExtraCena)


def desregistrar():
    del bpy.types.Scene.extra_onibus
    del bpy.types.Object.extra_onibus
    for classe in reversed(CLASSES):
        bpy.utils.unregister_class(classe)
