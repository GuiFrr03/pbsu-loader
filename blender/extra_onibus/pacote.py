"""Núcleo do plugin, sem bpy: descrição do ônibus, conferência e o texto do pacote.toml.

A camada do Blender preenche as dataclasses a partir dos papéis dos objetos; aqui só há regras e texto, para os
testes rodarem fora do Blender. As regras repetem as do leitor do Extra (PackageManifestReader) que dá para conferir
antes de exportar; o `extra validar` continua sendo a palavra final.
"""
from __future__ import annotations

import math
import re
from dataclasses import dataclass, field

ID_PATTERN = re.compile(r"^[a-z0-9][a-z0-9-]{1,62}[a-z0-9]$")
VERSION_PATTERN = re.compile(r"^\d+\.\d+\.\d+$")
VALUE_NAME_PATTERN = re.compile(r"^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*)*$")
MAX_DOORS_PER_SIDE = 6

# Valores que o Extra já fornece (BuiltInValues em PBSLoaderCommonExtra.Core/State/ValueDefinition.cs); o teste
# test_embutidos_batem_com_o_extra confere esta lista contra aquele arquivo.
EMBUTIDOS = frozenset({
    "jogo.motor", "jogo.rpm", "jogo.velocidade_kmh", "jogo.marcha", "jogo.re", "jogo.acelerador", "jogo.freio",
    "jogo.freio_de_mao", "jogo.eletrica", "jogo.portas_abertas", "jogo.farol", "jogo.farol_alto", "jogo.seta_esquerda",
    "jogo.seta_direita", "jogo.pisca_aceso", "jogo.parada_solicitada", "jogo.luz_interna_1", "jogo.luz_interna_2",
    "jogo.luz_interna_3", "jogo.limpadores", "clima.chuva", "clima.molhado", "ar.pressao_bar", "ar.alarme",
    "jogo.porta_d1", "jogo.porta_d2", "jogo.porta_d3", "jogo.porta_d4", "jogo.porta_d5", "jogo.porta_d6",
    "jogo.porta_e1", "jogo.porta_e2", "jogo.porta_e3", "jogo.porta_e4", "jogo.porta_e5", "jogo.porta_e6",
    "motor.temperatura_c", "motor.superaquecido", "motor.ventoinha",
    "eletrica.tensao_v", "eletrica.carga", "eletrica.carregando", "combustivel.nivel", "combustivel.litros",
    "combustivel.consumo_l_h", "combustivel.reserva", "onibus.odometro_km",
})

# Ações de botão aceitas em InteractionSectionsReader.cs; test_acoes_batem_com_o_extra confere a lista contra o C#.
ACOES_BOTAO = (
    ("", "Nenhuma", ""),
    ("partida", "Partida", "Aciona o motor de partida enquanto segura"),
    ("eletrica", "Elétrica", "Liga ou desliga a elétrica"),
    ("freio_de_mao", "Freio de mão", "Puxa ou solta o freio de estacionamento"),
    ("porta_d1", "Porta D1", "Abre ou fecha a porta direita 1"),
    ("porta_d2", "Porta D2", "Abre ou fecha a porta direita 2"),
    ("porta_d3", "Porta D3", "Abre ou fecha a porta direita 3"),
    ("porta_d4", "Porta D4", "Abre ou fecha a porta direita 4"),
    ("porta_d5", "Porta D5", "Abre ou fecha a porta direita 5"),
    ("porta_d6", "Porta D6", "Abre ou fecha a porta direita 6"),
    ("porta_e1", "Porta E1", "Abre ou fecha a porta esquerda 1"),
    ("porta_e2", "Porta E2", "Abre ou fecha a porta esquerda 2"),
    ("porta_e3", "Porta E3", "Abre ou fecha a porta esquerda 3"),
    ("porta_e4", "Porta E4", "Abre ou fecha a porta esquerda 4"),
    ("porta_e5", "Porta E5", "Abre ou fecha a porta esquerda 5"),
    ("porta_e6", "Porta E6", "Abre ou fecha a porta esquerda 6"),
    ("todas_as_portas", "Todas as portas", "Abre ou fecha todas as portas"),
    ("farol_baixo", "Farol baixo", "Liga ou desliga o farol baixo"),
    ("farol_alto", "Farol alto", "Liga ou desliga o farol alto"),
    ("seta_esquerda", "Seta esquerda", "Liga ou desliga a seta esquerda"),
    ("seta_direita", "Seta direita", "Liga ou desliga a seta direita"),
    ("pisca_alerta", "Pisca-alerta", "Liga ou desliga o pisca-alerta"),
    ("luz_interna_1", "Luz do salão 1", "Liga ou desliga a luz interna 1"),
    ("luz_interna_2", "Luz do salão 2", "Liga ou desliga a luz interna 2"),
    ("luz_interna_3", "Luz do salão 3", "Liga ou desliga a luz interna 3"),
    ("limpadores", "Limpadores", "Liga ou desliga os limpadores"),
    ("limpadores_rapidos", "Limpadores rápidos", "Liga ou desliga os limpadores rápidos"),
    ("ar_condicionado", "Ar-condicionado", "Liga ou desliga o ar-condicionado"),
    ("ar_ventilador", "Ventilador do ar", "Muda o nível do ventilador do ar-condicionado"),
    ("marcha_r", "Marcha Ré (R)", "Engata ré no câmbio automático"),
    ("marcha_n", "Marcha Neutro (N)", "Engata neutro no câmbio automático"),
    ("marcha_d", "Marcha Drive (D)", "Engata drive no câmbio automático"),
    ("retarder_mais", "Retarder +", "Aumenta o nível do retarder"),
    ("retarder_menos", "Retarder −", "Diminui o nível do retarder"),
    ("retarder_auto", "Retarder automático", "Liga ou desliga o retarder automático"),
    ("piloto_automatico", "Piloto automático", "Liga ou desliga o piloto automático"),
    ("limitador", "Limitador de velocidade", "Liga ou desliga o limitador de velocidade"),
    ("parada_solicitada", "Campainha (parada solicitada)", "Toca ou desliga a parada solicitada"),
    ("buzina", "Buzina", "Toca a buzina enquanto segura"),
    ("seletor_farol", "Seletor de farol (Off/Baixo/Alto)", "Chave giratória 3 posições: desligado, farol baixo, farol alto"),
    ("seletor_limpador", "Seletor de limpador (Off/Normal/Rápido)", "Chave giratória 3 posições para os limpadores"),
    ("seletor_marcha", "Seletor de marcha (R/N/D)", "Chave giratória 3 posições para câmbio automático"),
)
ACOES_BOTAO_VALIDAS = frozenset(item[0] for item in ACOES_BOTAO if item[0])
PALAVRAS_DA_EXPRESSAO = frozenset({"e", "ou", "nao", "não", "verdadeiro", "falso"})
NOME_NA_EXPRESSAO = re.compile(r"[^\W\d][\w.]*")


def nomes_desconhecidos(expressao: str, conhecidos) -> list[str]:
    """Nomes da expressão que não são palavras dela, nem valores do Extra, nem do pacote."""
    nomes = (n for n in NOME_NA_EXPRESSAO.findall(expressao) if n.lower() not in PALAVRAS_DA_EXPRESSAO)
    return sorted({n for n in nomes if n not in conhecidos and n not in EMBUTIDOS})
WHEEL_POSITIONS = ("dianteira_esquerda", "dianteira_direita", "traseira_esquerda", "traseira_direita")
WHEEL_POSITIONS_ALL = (
    "dianteira_esquerda", "dianteira_direita",
    "dianteira_2_esquerda", "dianteira_2_direita",
    "traseira_esquerda", "traseira_direita",
    "traseira_2_esquerda", "traseira_2_direita",
)
WHEEL_POSITIONS_BY_CHASSIS = {
    "rigido": WHEEL_POSITIONS,
    "trucado": ("dianteira_esquerda", "dianteira_direita", "traseira_esquerda", "traseira_direita", "traseira_2_esquerda", "traseira_2_direita"),
    "trucado_frontal": ("dianteira_esquerda", "dianteira_direita", "dianteira_2_esquerda", "dianteira_2_direita", "traseira_esquerda", "traseira_direita"),
    "trucado_duplo": WHEEL_POSITIONS_ALL,
    "articulado": WHEEL_POSITIONS,
    "superarticulado": WHEEL_POSITIONS,
    "biarticulado": WHEEL_POSITIONS,
}
CAMERA_FUNCOES = ("motorista", "passageiro", "espelho_esquerdo", "espelho_direito", "espelho_meio")
PARTS_BY_CHASSIS = {
    "rigido": 0,
    "trucado": 0,
    "trucado_frontal": 0,
    "trucado_duplo": 0,
    "articulado": 1,
    "superarticulado": 1,
    "biarticulado": 2,
}
CHASSIS_COM_DIRECIONAL = frozenset({"trucado", "trucado_duplo"})
CHASSIS_ARTICULADOS = frozenset({"articulado", "superarticulado", "biarticulado"})


@dataclass
class Porta:
    lado: str
    numero: int
    folha: int
    uso: str
    no: str
    animacao: str = "girar"
    angulo: float | None = None
    deslocamento_m: float | None = None
    tempo_s: float | None = None


@dataclass
class Luz:
    no: str
    tipo: str
    quando: str
    cor: str = "#FFFFFF"
    intensidade: float = 2.0
    alcance_m: float = 25.0
    angulo: float = 60.0
    direcao: str = ""
    atmosfera: float = 1.0


@dataclass
class AreaEmPe:
    no: str
    espacamento_m: float = 0.50
    antes_da_catraca: bool = False
    parte: int = 0


@dataclass
class Parte:
    indice: int
    massa_kg: float
    prefixo: str
    roda_esquerda: str | None = None
    roda_direita: str | None = None
    junta: str | None = None
    roda_2_esquerda: str | None = None
    roda_2_direita: str | None = None


@dataclass
class Valor:
    nome: str
    tipo: str
    salvar: bool = False
    inicial: float | bool | None = None
    unidade: str = ""
    minimo: float | None = None
    maximo: float | None = None


@dataclass
class Botao:
    no: str
    nome: str
    tipo: str
    estado: str = ""
    acao: str = ""
    requer: str = ""
    bloqueado: str = ""
    evento: str = ""
    curso_mm: float = 3.0
    curso_eixo: str = "-y"
    giro_graus: float = 0.0
    giro_eixo: str = "x"
    posicoes: int = 3


@dataclass
class Animacao:
    no: str
    tipo: str
    valor: str
    eixo: str = "z"
    de: tuple[float, float] = (0.0, 1.0)
    para: tuple[float, float] = (0.0, 1.0)
    suavizar_s: float = 0.2


@dataclass
class Tela:
    no: str
    largura_px: int
    altura_px: int
    script: str
    atualizar_hz: float = 10.0


@dataclass
class Monitor:
    tela: str
    camera: str
    quando: str = "jogo.eletrica"
    largura_px: int = 512
    altura_px: int = 256
    fov: float = 90.0
    atualizar_hz: float = 15.0
    espelhar: bool = False


@dataclass
class Clipe:
    nome: str
    quando: str
    velocidade: float = 1.0


@dataclass
class Onibus:
    id: str
    nome: str
    autor: str
    versao: str
    chassi: str = "rigido"
    massa_kg: float = 11000.0
    tracao: str = "empurrador"
    chassi_direcional: bool = True
    raio_m: float = 0.5
    rodas: dict[str, str] = field(default_factory=dict)
    volante: tuple[str, float] | None = None
    portas: list[Porta] = field(default_factory=list)
    bancos_prefixo: str | None = None
    partes: list[Parte] = field(default_factory=list)
    valores: list[Valor] = field(default_factory=list)
    botoes: list[Botao] = field(default_factory=list)
    animacoes: list[Animacao] = field(default_factory=list)
    telas: list[Tela] = field(default_factory=list)
    monitores: list[Monitor] = field(default_factory=list)
    clipes: list[Clipe] = field(default_factory=list)
    luzes: list[Luz] = field(default_factory=list)
    areas_em_pe: list[AreaEmPe] = field(default_factory=list)
    cameras: dict[str, str] = field(default_factory=dict)
    banco_motorista: str | None = None
    arquivo_modelo: str = "modelo.glb"
    som_modo: str = "classico"
    som_classico_arquivo: str = ""
    pasta_skins: str = ""


def problemas(onibus: Onibus) -> list[str]:
    """O que impede o pacote de ser aceito, em frases para o criador. Lista vazia: pode exportar."""
    erros: list[str] = []
    if not ID_PATTERN.match(onibus.id):
        erros.append(f'O id "{onibus.id}" precisa ter de 3 a 64 letras minúsculas, dígitos ou hífen (ex.: "o500u-1726").')
    if not onibus.nome.strip() or any(ord(c) < 32 for c in onibus.nome):
        erros.append("Dê um nome ao ônibus, em uma linha.")
    if not onibus.autor.strip():
        erros.append("Preencha o autor.")
    if not VERSION_PATTERN.match(onibus.versao):
        erros.append(f'A versão "{onibus.versao}" precisa estar no formato 1.0.0.')
    if not 1000 <= onibus.massa_kg <= 60000:
        erros.append("A massa da frente precisa ficar entre 1.000 e 60.000 kg.")
    erros += _problemas_rodas(onibus)
    erros += _problemas_portas(onibus.portas)
    erros += _problemas_partes(onibus)
    erros += _problemas_valores(onibus.valores)
    erros += _problemas_botoes(onibus)
    for animacao in onibus.animacoes:
        if animacao.tipo != "mostrar" and math.isclose(animacao.de[0], animacao.de[1]):
            erros.append(f'Animação de "{animacao.no}": os dois valores de "de" precisam ser diferentes.')
        if not animacao.valor.strip():
            erros.append(f'Animação de "{animacao.no}": falta a expressão do valor.')
    erros += _problemas_expressoes(onibus)
    for tela in onibus.telas:
        if not tela.script.lower().endswith(".lua"):
            erros.append(f'Tela "{tela.no}": o script precisa ser um arquivo .lua.')
    erros += _problemas_som(onibus)
    erros += _problemas_luzes(onibus)
    erros += _problemas_areas_em_pe(onibus)
    erros += _problemas_cameras_monitores(onibus)
    erros += _problemas_skins(onibus)
    return erros


def _problemas_areas_em_pe(onibus: Onibus) -> list[str]:
    erros: list[str] = []
    vistos: set[str] = set()
    for area in onibus.areas_em_pe:
        if not area.no.strip():
            erros.append("Área de passageiros (em pé): falta o nome do objeto.")
            continue
        if area.no in vistos:
            erros.append(f'Área de passageiros "{area.no}" aparece mais de uma vez.')
        vistos.add(area.no)
        if not 0.25 <= area.espacamento_m <= 2.0:
            erros.append(f'Área em pé "{area.no}": espaçamento precisa ficar entre 0,25 m e 2,0 m.')
        if not 0 <= area.parte <= len(onibus.partes):
            erros.append(f'Área em pé "{area.no}": parte {area.parte} não existe neste chassi.')
    return erros


HEX_COLOR_PATTERN = re.compile(r"^#[0-9a-fA-F]{6}$")


def _problemas_luzes(onibus: Onibus) -> list[str]:
    erros = []
    for luz in onibus.luzes:
        if luz.tipo not in ("ponto", "spot"):
            erros.append(f'Luz "{luz.no}": tipo "{luz.tipo}" desconhecido (use "ponto" ou "spot").')
        if not luz.quando.strip():
            erros.append(f'Luz "{luz.no}": falta a expressão "Acende quando" (ex.: jogo.farol).')
        if not HEX_COLOR_PATTERN.match(luz.cor):
            erros.append(f'Luz "{luz.no}": cor "{luz.cor}" inválida; use #RRGGBB.')
        if not 0.01 <= luz.intensidade <= 50:
            erros.append(f'Luz "{luz.no}": intensidade precisa ficar entre 0,01 e 50.')
        if not 0.2 <= luz.alcance_m <= 200:
            erros.append(f'Luz "{luz.no}": alcance precisa ficar entre 0,2 e 200 m.')
        if luz.tipo == "spot" and not 5 <= luz.angulo <= 175:
            erros.append(f'Luz "{luz.no}": abertura do spot precisa ficar entre 5° e 175°.')
        if not 0.0 <= luz.atmosfera <= 3.0:
            erros.append(f'Luz "{luz.no}": atmosfera precisa ficar entre 0 e 3.')
    return erros


def _problemas_skins(onibus: Onibus) -> list[str]:
    pasta = onibus.pasta_skins.strip()
    if not pasta:
        return []
    normalizado = pasta.replace("\\", "/")
    partes = normalizado.split("/")
    if normalizado.startswith("/") or ":" in partes[0] or ".." in partes:
        return ["A pasta de skins precisa ser relativa e ficar dentro da pasta do pacote (ex.: \"skins\")."]
    return []


def _problemas_cameras_monitores(onibus: Onibus) -> list[str]:
    erros = []
    for funcao in onibus.cameras:
        if funcao not in CAMERA_FUNCOES:
            erros.append(f'Função de câmera "{funcao}" desconhecida.')
    for mon in onibus.monitores:
        if not mon.camera.strip():
            erros.append(f'Monitor "{mon.tela}": escolha o objeto da câmera que alimenta esta tela.')
        if not mon.quando.strip():
            erros.append(f'Monitor "{mon.tela}": falta a expressão "Liga quando" (ex.: jogo.re ou jogo.eletrica).')
        if not 64 <= mon.largura_px <= 1024 or not 64 <= mon.altura_px <= 1024:
            erros.append(f'Monitor "{mon.tela}": resolução precisa ficar entre 64 e 1024 px.')
        if not 20 <= mon.fov <= 150:
            erros.append(f'Monitor "{mon.tela}": campo de visão (FOV) precisa ficar entre 20° e 150°.')
        if not 1 <= mon.atualizar_hz <= 30:
            erros.append(f'Monitor "{mon.tela}": atualização precisa ficar entre 1 e 30 Hz.')
    return erros


def _problemas_som(onibus: Onibus) -> list[str]:
    if onibus.som_modo not in ("classico", "fmod"):
        return [f'Modo de som "{onibus.som_modo}" desconhecido; use "classico" ou "fmod".']
    arquivo = onibus.som_classico_arquivo.strip()
    if not arquivo:
        return []
    if onibus.som_modo == "fmod":
        return ["Som em modo FMOD não aceita arquivo de som clássico; escolha FMOD ou clássico, não os dois."]
    erros = []
    if not arquivo.lower().endswith(".txt"):
        erros.append("O arquivo de som clássico precisa ser um .txt (ex.: sounds1.txt).")
    normalizado = arquivo.replace("\\", "/")
    partes = normalizado.split("/")
    if normalizado.startswith("/") or ":" in partes[0] or ".." in partes:
        erros.append("O arquivo de som clássico precisa ser relativo e ficar dentro da pasta do pacote.")
    return erros


def _problemas_expressoes(onibus: Onibus) -> list[str]:
    conhecidos = {v.nome for v in onibus.valores}
    erros = []
    for clipe in onibus.clipes:
        if not clipe.quando.strip():
            erros.append(f'Clipe "{clipe.nome}": falta o "Toca quando" (ex.: jogo.portas_abertas).')
        elif desconhecidos := nomes_desconhecidos(clipe.quando, conhecidos):
            erros.append(f'Clipe "{clipe.nome}": "Toca quando" usa {", ".join(desconhecidos)}, que não é estado do Extra nem do '
                         'pacote. Ali vai a condição (ex.: jogo.portas_abertas); a animação se escolhe no campo "Ação".')
    for animacao in onibus.animacoes:
        if desconhecidos := nomes_desconhecidos(animacao.valor, conhecidos):
            erros.append(f'Animação de "{animacao.no}": o valor usa {", ".join(desconhecidos)}, que não é estado do Extra nem do pacote.')
    for botao in onibus.botoes:
        if desconhecidos := nomes_desconhecidos(botao.requer, conhecidos):
            erros.append(f'Botão "{botao.nome}": "requer" usa {", ".join(desconhecidos)}, que não é estado do Extra nem do pacote.')
    for luz in onibus.luzes:
        if desconhecidos := nomes_desconhecidos(luz.quando, conhecidos):
            erros.append(f'Luz "{luz.no}": "Acende quando" usa {", ".join(desconhecidos)}, que não é estado do Extra nem do pacote.')
    for mon in onibus.monitores:
        if desconhecidos := nomes_desconhecidos(mon.quando, conhecidos):
            erros.append(f'Monitor "{mon.tela}": "Liga quando" usa {", ".join(desconhecidos)}, que não é estado do Extra nem do pacote.')
    return erros


def _problemas_rodas(onibus: Onibus) -> list[str]:
    esperadas = WHEEL_POSITIONS_BY_CHASSIS.get(onibus.chassi, WHEEL_POSITIONS)
    erros = [f'Falta marcar a roda "{p.replace("_", " ")}".' for p in esperadas if p not in onibus.rodas]
    if not 0.2 <= onibus.raio_m <= 1.5:
        erros.append("O raio das rodas precisa ficar entre 0,2 e 1,5 m.")
    return erros


def _problemas_portas(portas: list[Porta]) -> list[str]:
    erros: list[str] = []
    for lado in ("direito", "esquerdo"):
        numeros = sorted({p.numero for p in portas if p.lado == lado})
        if len(numeros) > MAX_DOORS_PER_SIDE:
            erros.append(f"O jogo aceita no máximo {MAX_DOORS_PER_SIDE} portas do lado {lado}.")
        if numeros and numeros != list(range(1, len(numeros) + 1)):
            erros.append(f"As portas do lado {lado} precisam ser numeradas 1, 2, 3... sem pular (há {numeros}).")
        for numero in numeros:
            folhas = sorted(p.folha for p in portas if p.lado == lado and p.numero == numero)
            usos = {p.uso for p in portas if p.lado == lado and p.numero == numero}
            if folhas not in ([1], [1, 2]):
                erros.append(f"A porta {numero} do lado {lado} precisa da folha 1 (e, se tiver, da 2), uma de cada (há {folhas}).")
            if len(usos) > 1:
                erros.append(f"As folhas da porta {numero} do lado {lado} têm usos diferentes.")
    return erros


def _problemas_partes(onibus: Onibus) -> list[str]:
    esperado = PARTS_BY_CHASSIS.get(onibus.chassi)
    if esperado is None:
        return [f'Chassi "{onibus.chassi}" desconhecido.']
    erros: list[str] = []
    if len(onibus.partes) != esperado:
        erros.append(f'O chassi "{onibus.chassi}" precisa de {esperado} parte(s) depois da frente; há {len(onibus.partes)}.')
    for parte in onibus.partes:
        obrigatorias = [
            ("roda esquerda", parte.roda_esquerda),
            ("roda direita", parte.roda_direita),
            ("junta", parte.junta),
        ]
        if onibus.chassi == "superarticulado":
            obrigatorias += [
                ("2ª roda esquerda", parte.roda_2_esquerda),
                ("2ª roda direita", parte.roda_2_direita),
            ]
        faltam = [nome for nome, valor in obrigatorias if not valor]
        if faltam:
            erros.append(f"Parte {parte.indice}: falta marcar {', '.join(faltam)}.")
        if not 500 <= parte.massa_kg <= 40000:
            erros.append(f"Parte {parte.indice}: a massa precisa ficar entre 500 e 40.000 kg.")
    if onibus.chassi == "biarticulado" and onibus.tracao != "puxador":
        erros.append("O biarticulado do jogo é puxador.")
    if onibus.chassi == "superarticulado" and onibus.tracao != "empurrador":
        erros.append("O superarticulado do jogo é empurrador.")
    return erros


def _problemas_valores(valores: list[Valor]) -> list[str]:
    erros: list[str] = []
    vistos: set[str] = set()
    for valor in valores:
        if not VALUE_NAME_PATTERN.match(valor.nome):
            erros.append(f'O nome "{valor.nome}" precisa ser minúsculo, com partes separadas por ponto (ex.: "painel.chave").')
        elif valor.nome in vistos:
            erros.append(f'"{valor.nome}" foi declarado duas vezes.')
        vistos.add(valor.nome)
    return erros


ACOES_SELETOR = frozenset({"seletor_farol", "seletor_limpador", "seletor_marcha"})


def _problemas_botoes(onibus: Onibus) -> list[str]:
    estados = {v.nome for v in onibus.valores if v.tipo == "estado"}
    parametros = {v.nome for v in onibus.valores if v.tipo == "parametro"}
    erros: list[str] = []
    for botao in onibus.botoes:
        if not (botao.estado or botao.acao or botao.evento):
            erros.append(f'Botão "{botao.nome}": escolha um estado, uma ação do jogo ou um evento.')
        if botao.tipo == "giratorio":
            if botao.estado and botao.estado not in parametros:
                erros.append(f'Botão "{botao.nome}": no tipo giratório, "{botao.estado}" precisa ser um parâmetro numérico do ônibus.')
            if not 2 <= botao.posicoes <= 12:
                erros.append(f'Botão "{botao.nome}": o número de posições precisa ficar entre 2 e 12.')
        else:
            if botao.estado and botao.estado not in estados:
                erros.append(f'Botão "{botao.nome}": o estado "{botao.estado}" não está na lista de estados do ônibus.')
            if botao.acao in ACOES_SELETOR:
                erros.append(f'Botão "{botao.nome}": a ação "{botao.acao}" precisa do tipo "giratorio".')
        if botao.acao and botao.acao not in ACOES_BOTAO_VALIDAS:
            erros.append(f'Botão "{botao.nome}": ação "{botao.acao}" desconhecida.')
        if botao.acao == "partida" and botao.tipo != "pressionar":
            erros.append(f'Botão "{botao.nome}": a partida precisa do tipo "pressionar".')
        if botao.acao == "buzina" and botao.tipo != "pressionar":
            erros.append(f'Botão "{botao.nome}": a buzina precisa do tipo "pressionar".')
        if not -360 <= botao.giro_graus <= 360:
            erros.append(f'Botão "{botao.nome}": o giro precisa ficar entre -360° e 360°.')
    return erros


def pacote_toml(onibus: Onibus) -> str:
    """Texto do pacote.toml (chame depois de problemas() vazio)."""
    linhas = [
        "# Gerado pelo plugin do Blender (Extra). Edite pelo Blender; mudanças à mão somem na próxima exportação.",
        "formato = 1",
        f"id = {_s(onibus.id)}",
        f"nome = {_s(onibus.nome)}",
        f"autor = {_s(onibus.autor)}",
        f"versao = {_s(onibus.versao)}",
        "",
        "[modelo]",
        f"arquivo = {_s(onibus.arquivo_modelo)}",
        "",
        "[chassi]",
        f"tipo = {_s(onibus.chassi)}",
        f"massa_kg = {_n(onibus.massa_kg)}",
    ]
    if onibus.chassi == "articulado":
        linhas.append(f"tracao = {_s(onibus.tracao)}")
    elif onibus.chassi in CHASSIS_COM_DIRECIONAL and not onibus.chassi_direcional:
        linhas.append("direcional = false")
    linhas += ["", "[rodas]", f"raio_m = {_n(onibus.raio_m)}"]
    posicoes_roda = WHEEL_POSITIONS_BY_CHASSIS.get(onibus.chassi, WHEEL_POSITIONS)
    linhas += [f"{posicao} = {_s(onibus.rodas[posicao])}" for posicao in posicoes_roda if posicao in onibus.rodas]
    if onibus.volante:
        linhas += ["", "[volante]", f"no = {_s(onibus.volante[0])}", f"voltas = {_n(onibus.volante[1])}"]
    for lado in ("direito", "esquerdo"):
        for numero in sorted({p.numero for p in onibus.portas if p.lado == lado}):
            folhas = sorted((p for p in onibus.portas if p.lado == lado and p.numero == numero), key=lambda p: p.folha)
            linhas += ["", "[[portas]]", f"lado = {_s(lado)}", f"folhas = [{', '.join(_s(p.no) for p in folhas)}]", f"uso = {_s(folhas[0].uso)}"]
            anim = folhas[0].animacao or "girar"
            if anim != "girar":
                linhas.append(f"animacao = {_s(anim)}")
            if anim == "girar":
                if folhas[0].angulo is not None:
                    linhas.append(f"angulo_1 = {_n(folhas[0].angulo)}")
                if len(folhas) > 1 and folhas[1].angulo is not None:
                    linhas.append(f"angulo_2 = {_n(folhas[1].angulo)}")
            elif anim == "deslizante":
                if folhas[0].deslocamento_m is not None:
                    linhas.append(f"deslocamento_1 = {_n(folhas[0].deslocamento_m)}")
                if len(folhas) > 1 and folhas[1].deslocamento_m is not None:
                    linhas.append(f"deslocamento_2 = {_n(folhas[1].deslocamento_m)}")
            if anim != "clipe":
                if folhas[0].tempo_s is not None:
                    linhas.append(f"tempo_1 = {_n(folhas[0].tempo_s)}")
                if len(folhas) > 1 and folhas[1].tempo_s is not None:
                    linhas.append(f"tempo_2 = {_n(folhas[1].tempo_s)}")
    if onibus.bancos_prefixo:
        linhas += ["", "[bancos]", f"prefixo = {_s(onibus.bancos_prefixo)}"]
    linhas += ["", "[som]", f"modo = {_s(onibus.som_modo)}"]
    if onibus.som_modo == "classico" and onibus.som_classico_arquivo.strip():
        linhas.append(f"arquivo = {_s(onibus.som_classico_arquivo.strip())}")
    if onibus.pasta_skins.strip():
        linhas += ["", "[skins]", f"pasta = {_s(onibus.pasta_skins.strip())}"]
    if onibus.cameras:
        linhas += ["", "[cameras]"]
        for funcao in CAMERA_FUNCOES:
            if funcao in onibus.cameras:
                linhas.append(f"{funcao} = {_s(onibus.cameras[funcao])}")
    if onibus.banco_motorista:
        linhas += ["", "[banco_motorista]", f"no = {_s(onibus.banco_motorista)}"]
    for parte in sorted(onibus.partes, key=lambda p: p.indice):
        linhas += ["", "[[parte]]", f"massa_kg = {_n(parte.massa_kg)}", f"prefixo = {_s(parte.prefixo)}",
                   f"roda_esquerda = {_s(parte.roda_esquerda or '')}", f"roda_direita = {_s(parte.roda_direita or '')}"]
        if onibus.chassi == "superarticulado":
            linhas += [f"roda_2_esquerda = {_s(parte.roda_2_esquerda or '')}", f"roda_2_direita = {_s(parte.roda_2_direita or '')}"]
        linhas.append(f"junta = {_s(parte.junta or '')}")
    for valor in onibus.valores:
        linhas += _valor(valor)
    for botao in onibus.botoes:
        linhas += _botao(botao)
    for animacao in onibus.animacoes:
        linhas += ["", "[[animar]]", f"no = {_s(animacao.no)}", f"tipo = {_s(animacao.tipo)}", f"valor = {_s(animacao.valor)}"]
        if animacao.tipo != "mostrar":
            linhas += [f"eixo = {_s(animacao.eixo)}", f"de = [{_n(animacao.de[0])}, {_n(animacao.de[1])}]",
                       f"para = [{_n(animacao.para[0])}, {_n(animacao.para[1])}]", f"suavizar_s = {_n(animacao.suavizar_s)}"]
    for tela in onibus.telas:
        linhas += ["", "[[tela]]", f"no = {_s(tela.no)}", f"largura_px = {tela.largura_px}", f"altura_px = {tela.altura_px}",
                   f"script = {_s(tela.script)}", f"atualizar_hz = {_n(tela.atualizar_hz)}"]
    for mon in onibus.monitores:
        linhas += ["", "[[monitor]]", f"tela = {_s(mon.tela)}", f"camera = {_s(mon.camera)}",
                   f"quando = {_s(mon.quando)}", f"largura_px = {mon.largura_px}", f"altura_px = {mon.altura_px}",
                   f"fov = {_n(mon.fov)}", f"atualizar_hz = {_n(mon.atualizar_hz)}"]
        if mon.espelhar:
            linhas.append("espelhar = true")
    for clipe in onibus.clipes:
        linhas += ["", "[[clipe]]", f"nome = {_s(clipe.nome)}", f"quando = {_s(clipe.quando)}", f"velocidade = {_n(clipe.velocidade)}"]
    for luz in onibus.luzes:
        linhas += ["", "[[luz]]", f"no = {_s(luz.no)}", f"tipo = {_s(luz.tipo)}", f"quando = {_s(luz.quando)}",
                   f"cor = {_s(luz.cor)}", f"intensidade = {_n(luz.intensidade)}", f"alcance_m = {_n(luz.alcance_m)}"]
        if luz.tipo == "spot":
            linhas.append(f"angulo = {_n(luz.angulo)}")
            if luz.direcao:
                linhas.append(f"direcao = {_s(luz.direcao)}")
        if not math.isclose(luz.atmosfera, 1.0, abs_tol=1e-4):
            linhas.append(f"atmosfera = {_n(luz.atmosfera)}")
    for area in onibus.areas_em_pe:
        linhas += ["", "[[area_em_pe]]", f"no = {_s(area.no)}", f"espacamento_m = {_n(area.espacamento_m)}"]
        if area.antes_da_catraca:
            linhas.append("antes_da_catraca = true")
        if area.parte > 0:
            linhas.append(f"parte = {int(area.parte)}")
    return "\n".join(linhas) + "\n"


def _valor(valor: Valor) -> list[str]:
    if valor.tipo == "estado":
        linhas = ["", "[[estado]]", f"nome = {_s(valor.nome)}"]
        if valor.inicial:
            linhas.append("inicial = true")
    else:
        linhas = ["", "[[parametro]]", f"nome = {_s(valor.nome)}"]
        if valor.unidade:
            linhas.append(f"unidade = {_s(valor.unidade)}")
        linhas += [f"{chave} = {_n(numero)}" for chave, numero in (("minimo", valor.minimo), ("maximo", valor.maximo), ("inicial", valor.inicial))
                   if numero is not None]
    if valor.salvar:
        linhas.append("salvar = true")
    return linhas


def _botao(botao: Botao) -> list[str]:
    linhas = ["", "[[botao]]", f"no = {_s(botao.no)}", f"nome = {_s(botao.nome)}", f"tipo = {_s(botao.tipo)}"]
    for chave in ("estado", "acao", "requer", "bloqueado", "evento"):
        if getattr(botao, chave):
            linhas.append(f"{chave} = {_s(getattr(botao, chave))}")
    linhas += [f"curso_mm = {_n(botao.curso_mm)}", f"curso_eixo = {_s(botao.curso_eixo)}"]
    if botao.tipo == "giratorio" or botao.giro_graus != 0:
        linhas += [f"giro_graus = {_n(botao.giro_graus)}", f"giro_eixo = {_s(botao.giro_eixo)}"]
    if botao.tipo == "giratorio":
        linhas.append(f"posicoes = {int(botao.posicoes)}")
    return linhas


def _s(texto: str) -> str:
    """String básica do TOML, com escapes."""
    saida = []
    for c in texto:
        if c == "\\":
            saida.append("\\\\")
        elif c == '"':
            saida.append('\\"')
        elif ord(c) < 32 or ord(c) == 127:
            saida.append(f"\\u{ord(c):04X}")
        else:
            saida.append(c)
    return '"' + "".join(saida) + '"'


def _n(numero: float | bool) -> str:
    """Número do TOML: inteiro sem casas, decimal com ponto; booleano em minúsculas."""
    if isinstance(numero, bool):
        return "true" if numero else "false"
    # O Blender guarda float de 32 bits (0.52 vira 0.5199999809); seis casas bastam para metros, graus e quilos.
    numero = round(float(numero), 6)
    if numero.is_integer():
        return str(int(numero))
    return repr(numero)
