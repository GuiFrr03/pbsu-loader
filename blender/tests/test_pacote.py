import os
import re
import sys
import tomllib

sys.path.insert(0, os.path.join(os.path.dirname(__file__), "..", "extra_onibus"))
import pacote  # noqa: E402
from pacote import Animacao, AreaEmPe, Botao, Clipe, Luz, Monitor, Onibus, Parte, Porta, Tela, Valor  # noqa: E402


def onibus(**mudancas) -> Onibus:
    base = Onibus(
        id="painel-e9", nome="Painel E9", autor="Fase Extra", versao="0.1.0", raio_m=0.52,
        rodas={"dianteira_esquerda": "Roda.DE", "dianteira_direita": "Roda.DD", "traseira_esquerda": "Roda.TE", "traseira_direita": "Roda.TD"},
        volante=("Volante", 2.5),
        portas=[Porta("direito", 1, 2, "entrada", "Porta1.B"), Porta("direito", 1, 1, "entrada", "Porta1.A"), Porta("esquerdo", 1, 1, "saida", "PortaE")],
        bancos_prefixo="ExtraBanco",
        valores=[Valor("painel.chave", "estado", salvar=True), Valor("computador.km", "parametro", unidade="km", minimo=0, maximo=1e6, inicial=0.5, salvar=True),
                 Valor("painel.luz", "estado", inicial=True)],
        botoes=[Botao("Chave", "Chave geral", "alternar", estado="painel.chave"),
                Botao("Partida", "Partida", "pressionar", acao="partida", requer="jogo.eletrica", bloqueado='Ligue a "ignição"', curso_mm=4.5)],
        animacoes=[Animacao("Ponteiro", "girar", "jogo.rpm", "y", (0, 3000), (-120, 120)), Animacao("Luz", "mostrar", "painel.chave")],
        telas=[Tela("Tela", 192, 96, "scripts/computador.lua")],
        clipes=[Clipe("AbrirTampa", "painel.chave", 2)],
    )
    for chave, valor in mudancas.items():
        setattr(base, chave, valor)
    return base


def test_valid_bus_has_no_problems_and_round_trips_as_toml():
    bus = onibus()

    assert pacote.problemas(bus) == []
    data = tomllib.loads(pacote.pacote_toml(bus))
    assert data["id"] == "painel-e9" and data["formato"] == 1
    assert data["chassi"] == {"tipo": "rigido", "massa_kg": 11000}
    assert data["rodas"]["raio_m"] == 0.52 and data["rodas"]["traseira_direita"] == "Roda.TD"
    assert data["volante"] == {"no": "Volante", "voltas": 2.5}
    assert data["portas"] == [{"lado": "direito", "folhas": ["Porta1.A", "Porta1.B"], "uso": "entrada"},
                              {"lado": "esquerdo", "folhas": ["PortaE"], "uso": "saida"}]
    assert data["bancos"] == {"prefixo": "ExtraBanco"}
    assert data["estado"] == [{"nome": "painel.chave", "salvar": True}, {"nome": "painel.luz", "inicial": True}]
    assert data["parametro"] == [{"nome": "computador.km", "unidade": "km", "minimo": 0, "maximo": 1000000, "inicial": 0.5, "salvar": True}]
    assert data["botao"][1] == {"no": "Partida", "nome": "Partida", "tipo": "pressionar", "acao": "partida", "requer": "jogo.eletrica",
                                "bloqueado": 'Ligue a "ignição"', "curso_mm": 4.5, "curso_eixo": "-y"}
    assert data["animar"][0]["de"] == [0, 3000] and data["animar"][1] == {"no": "Luz", "tipo": "mostrar", "valor": "painel.chave"}
    assert data["tela"][0]["largura_px"] == 192
    assert data["clipe"] == [{"nome": "AbrirTampa", "quando": "painel.chave", "velocidade": 2}]


def test_articulated_writes_parts_and_traction():
    bus = onibus(chassi="articulado", tracao="empurrador",
                 partes=[Parte(1, 7000, "ExtraParte1.", "Reboque.E", "Reboque.D", "Junta")])

    assert pacote.problemas(bus) == []
    data = tomllib.loads(pacote.pacote_toml(bus))
    assert data["chassi"]["tracao"] == "empurrador"
    assert data["parte"] == [{"massa_kg": 7000, "prefixo": "ExtraParte1.", "roda_esquerda": "Reboque.E", "roda_direita": "Reboque.D", "junta": "Junta"}]


def test_strings_are_escaped():
    text = pacote.pacote_toml(onibus(nome='Ônibus "C:\\x"\ttab'))

    assert tomllib.loads(text)["nome"] == 'Ônibus "C:\\x"\ttab'


def test_minimal_bus_without_optional_sections():
    bus = onibus(volante=None, portas=[], bancos_prefixo=None, valores=[], botoes=[], animacoes=[], telas=[], clipes=[])

    data = tomllib.loads(pacote.pacote_toml(bus))
    assert "volante" not in data and "portas" not in data and "bancos" not in data


def frases(bus: Onibus) -> str:
    return "\n".join(pacote.problemas(bus))


def test_basic_fields_are_checked():
    texto = frases(onibus(id="X", nome=" ", autor="", versao="1.0", massa_kg=500, raio_m=3))

    for trecho in ('id "X"', "Dê um nome", "autor", "1.0.0", "massa da frente", "raio das rodas"):
        assert trecho in texto


def test_missing_wheel_is_named():
    bus = onibus()
    del bus.rodas["traseira_direita"]

    assert frases(bus) == 'Falta marcar a roda "traseira direita".'


def test_doors_need_sequence_leaves_and_one_use():
    portas = [Porta("direito", 1, 1, "entrada", "A"), Porta("direito", 1, 1, "saida", "B"), Porta("direito", 3, 2, "saida", "C")]
    texto = frases(onibus(portas=portas))

    assert "sem pular (há [1, 3])" in texto
    assert "porta 1 do lado direito precisa da folha 1" in texto
    assert "usos diferentes" in texto
    assert "porta 3 do lado direito precisa da folha 1" in texto


def test_too_many_doors():
    portas = [Porta("esquerdo", n, 1, "ambas", f"P{n}") for n in range(1, 8)]

    assert "no máximo 6 portas do lado esquerdo" in frases(onibus(portas=portas))


def test_parts_must_match_the_chassis_and_be_complete():
    texto = frases(onibus(chassi="biarticulado", tracao="empurrador", partes=[Parte(1, 100, "P1.")]))

    assert "precisa de 2 parte(s)" in texto
    assert "falta marcar roda esquerda, roda direita, junta" in texto
    assert "entre 500 e 40.000 kg" in texto
    assert "biarticulado do jogo é puxador" in texto
    assert "desconhecido" in frases(onibus(chassi="trem"))


def test_values_need_valid_unique_names():
    texto = frases(onibus(valores=[Valor("Painel", "estado"), Valor("a.b", "estado"), Valor("a.b", "parametro")]))

    assert '"Painel" precisa ser minúsculo' in texto
    assert '"a.b" foi declarado duas vezes' in texto


def test_buttons_are_checked():
    botoes = [
        Botao("A", "Vazio", "alternar"),
        Botao("B", "Chave", "alternar", estado="nada"),
        Botao("C", "Partida", "alternar", acao="partida"),
        Botao("D", "Buzina", "pulso", acao="buzina"),
        Botao("E", "Campainha", "pulso", acao="parada_solicitada"),
    ]
    texto = frases(onibus(botoes=botoes))

    assert 'Botão "Vazio": escolha' in texto
    assert 'o estado "nada" não está na lista' in texto
    assert 'Botão "Partida": a partida precisa do tipo "pressionar"' in texto
    assert 'Botão "Buzina": a buzina precisa do tipo "pressionar"' in texto
    assert 'Botão "Campainha"' not in texto


def test_animations_and_screens_are_checked():
    texto = frases(onibus(animacoes=[Animacao("P", "girar", "", "y", (1, 1), (0, 1))], telas=[Tela("T", 64, 32, "a.txt")]))

    assert '"de" precisam ser diferentes' in texto
    assert "falta a expressão" in texto
    assert "precisa ser um arquivo .lua" in texto


def test_numbers_are_written_plainly():
    assert pacote._n(3.0) == "3" and pacote._n(0.25) == "0.25" and pacote._n(True) == "true" and pacote._n(False) == "false"


def test_embutidos_batem_com_o_extra():
    import pathlib
    fonte = (pathlib.Path(__file__).parents[2] / "PBSLoaderCommonExtra.Core" / "State" / "ValueDefinition.cs").read_text(encoding="utf-8")
    trecho = fonte[fonte.index("public static class BuiltInValues"):]
    assert set(re.findall(r'"([a-z_]+\.[a-z_0-9]+)"', trecho)) == set(pacote.EMBUTIDOS)


def test_acoes_batem_com_o_extra():
    import pathlib
    fonte = (pathlib.Path(__file__).parents[2] / "PBSLoaderCommonExtra.Core" / "Interaction" / "InteractionSectionsReader.cs").read_text(encoding="utf-8")
    trecho = fonte[fonte.index("GameAction> Actions"):fonte.index("AnimationKind> AnimationKinds")]
    assert set(re.findall(r'\["([a-z0-9_]+)"\]', trecho)) == set(pacote.ACOES_BOTAO_VALIDAS)


def test_expressoes_com_nomes_desconhecidos_sao_explicadas():
    bus = onibus()
    bus.valores.append(pacote.Valor("painel.luz", "estado", True))
    bus.clipes = [pacote.Clipe("PortaD1_Folha", "PortaD1_Folha", 1), pacote.Clipe("Ok", "jogo.portas_abertas e nao painel.luz", 1),
                     pacote.Clipe("Vazio", " ", 1)]
    bus.animacoes = [pacote.Animacao("Ponteiro", "girar", "jogo.rpm / 10 + rpm_errado", "z", (0, 1), (0, 90), 0.2)]
    bus.botoes = [pacote.Botao("Painel.B", "B", "alternar", "painel.luz", requer="eletrica.carga > 0.2 e chave_x")]

    texto = "\n".join(pacote.problemas(bus))

    assert 'Clipe "PortaD1_Folha": "Toca quando" usa PortaD1_Folha' in texto and 'campo "Ação"' in texto
    assert 'Clipe "Ok"' not in texto
    assert 'Clipe "Vazio": falta o "Toca quando"' in texto
    assert "o valor usa rpm_errado" in texto
    assert '"requer" usa chave_x' in texto


def test_sound_mode_round_trips_and_rejects_mixing():
    classic_default = tomllib.loads(pacote.pacote_toml(onibus(som_modo="classico", som_classico_arquivo="")))
    assert classic_default["som"] == {"modo": "classico"}

    classic_file = tomllib.loads(pacote.pacote_toml(onibus(som_modo="classico", som_classico_arquivo="sounds1.txt")))
    assert classic_file["som"] == {"modo": "classico", "arquivo": "sounds1.txt"}

    fmod = tomllib.loads(pacote.pacote_toml(onibus(som_modo="fmod", som_classico_arquivo="")))
    assert fmod["som"] == {"modo": "fmod"}

    assert "não os dois" in frases(onibus(som_modo="fmod", som_classico_arquivo="sounds1.txt"))
    assert "precisa ser um .txt" in frases(onibus(som_modo="classico", som_classico_arquivo="som.wav"))
    assert "dentro da pasta do pacote" in frases(onibus(som_modo="classico", som_classico_arquivo="../sounds1.txt"))
    assert "desconhecido" in frases(onibus(som_modo="hibrido"))


def test_lights_configurable_doors_and_skins_round_trip():
    bus = onibus(
        portas=[
            Porta("direito", 1, 1, "entrada", "Porta1.A", animacao="deslizante", deslocamento_m=-0.75, tempo_s=1.1),
            Porta("direito", 1, 2, "entrada", "Porta1.B", animacao="deslizante", deslocamento_m=0.75, tempo_s=1.1),
            Porta("esquerdo", 1, 1, "saida", "PortaE", animacao="clipe"),
        ],
        luzes=[
            Luz("FarolEsq", "spot", "jogo.farol", "#FFF4D6", 3.0, 35.0, 55.0, atmosfera=1.5),
            Luz("LuzSalao", "ponto", "jogo.luz_interna_1 ou jogo.porta_d1", "#FFFFFF", 1.5, 5.0),
        ],
        pasta_skins="skins",
    )
    assert pacote.problemas(bus) == []
    data = tomllib.loads(pacote.pacote_toml(bus))
    assert data["skins"] == {"pasta": "skins"}
    assert data["portas"][0]["animacao"] == "deslizante"
    assert data["portas"][0]["deslocamento_1"] == -0.75 and data["portas"][0]["deslocamento_2"] == 0.75
    assert data["portas"][1]["animacao"] == "clipe"
    assert len(data["luz"]) == 2
    assert data["luz"][0]["cor"] == "#FFF4D6" and data["luz"][0]["angulo"] == 55 and data["luz"][0]["atmosfera"] == 1.5
    assert "angulo" not in data["luz"][1] and "atmosfera" not in data["luz"][1]

    bad = frases(onibus(luzes=[Luz("L", "spot", "nao_existe", "azul", 0, 500, 200)], pasta_skins="../fora"))
    assert "nao_existe" in bad and "inválida" in bad and "pasta de skins" in bad


def test_cameras_monitors_and_weather_states_round_trip():
    bus = onibus(
        cameras={
            "motorista": "CamMotorista",
            "passageiro": "CamPassageiro",
            "espelho_esquerdo": "EspelhoEsq",
            "espelho_direito": "EspelhoDir",
            "espelho_meio": "EspelhoMeio",
        },
        monitores=[
            Monitor("TelaRe", "CamRe", "jogo.re ou clima.chuva > 0", 512, 256, 110.0, 20.0, True),
            Monitor("TelaPortas", "CamPorta", "jogo.limpadores > 0 ou clima.molhado > 0.1"),
        ],
    )
    assert pacote.problemas(bus) == []
    data = tomllib.loads(pacote.pacote_toml(bus))
    assert data["cameras"] == {
        "motorista": "CamMotorista",
        "passageiro": "CamPassageiro",
        "espelho_esquerdo": "EspelhoEsq",
        "espelho_direito": "EspelhoDir",
        "espelho_meio": "EspelhoMeio",
    }
    assert "banco_motorista" not in data

    bus_driver_seat = onibus(banco_motorista="BancoMotorista")
    assert pacote.problemas(bus_driver_seat) == []
    assert tomllib.loads(pacote.pacote_toml(bus_driver_seat))["banco_motorista"] == {"no": "BancoMotorista"}
    assert len(data["monitor"]) == 2
    assert data["monitor"][0]["espelhar"] is True
    assert data["monitor"][0]["fov"] == 110
    assert "espelhar" not in data["monitor"][1]

    bad = frases(onibus(monitores=[Monitor("Tela", "", "estado_ruim", 32, 32, 180, 60)]))
    assert "câmera" in bad and "estado_ruim" in bad and "resolução" in bad and "FOV" in bad and "Hz" in bad


def test_rotary_and_rocker_switch_buttons_round_trip():
    bus = onibus(
        botoes=[
            Botao("SeletorFarol", "Farol", "giratorio", acao="seletor_farol", curso_mm=0, giro_graus=45, giro_eixo="y", posicoes=3),
            Botao("SeletorCustom", "Custom", "giratorio", estado="computador.km", curso_mm=0, giro_graus=30, giro_eixo="z", posicoes=4),
            Botao("SwitchLuz", "Luz", "alternar", acao="luz_interna_1", curso_mm=2, curso_eixo="-y", giro_graus=16, giro_eixo="x"),
        ],
    )
    assert pacote.problemas(bus) == []
    data = tomllib.loads(pacote.pacote_toml(bus))
    assert data["botao"][0]["tipo"] == "giratorio" and data["botao"][0]["posicoes"] == 3 and data["botao"][0]["giro_graus"] == 45
    assert data["botao"][2]["giro_graus"] == 16 and data["botao"][2]["giro_eixo"] == "x" and "posicoes" not in data["botao"][2]

    bad = frases(onibus(botoes=[
        Botao("A", "A", "alternar", acao="seletor_farol"),
        Botao("B", "B", "giratorio", estado="painel.chave", posicoes=20),
    ]))
    assert "giratorio" in bad and "parâmetro" in bad and "posições" in bad


def test_multiaxle_and_superarticulated_chassis_round_trip():
    base_rodas = {
        "dianteira_esquerda": "Roda.DE", "dianteira_direita": "Roda.DD",
        "traseira_esquerda": "Roda.TE", "traseira_direita": "Roda.TD",
    }

    trucado = onibus(
        chassi="trucado", chassi_direcional=False,
        rodas={**base_rodas, "traseira_2_esquerda": "Roda.T2E", "traseira_2_direita": "Roda.T2D"},
    )
    assert pacote.problemas(trucado) == []
    d_trucado = tomllib.loads(pacote.pacote_toml(trucado))
    assert d_trucado["chassi"] == {"tipo": "trucado", "massa_kg": 11000, "direcional": False}
    assert d_trucado["rodas"]["traseira_2_esquerda"] == "Roda.T2E"

    frontal = onibus(
        chassi="trucado_frontal",
        rodas={**base_rodas, "dianteira_2_esquerda": "Roda.D2E", "dianteira_2_direita": "Roda.D2D"},
    )
    assert pacote.problemas(frontal) == []
    d_frontal = tomllib.loads(pacote.pacote_toml(frontal))
    assert d_frontal["chassi"] == {"tipo": "trucado_frontal", "massa_kg": 11000}
    assert d_frontal["rodas"]["dianteira_2_direita"] == "Roda.D2D"

    duplo = onibus(
        chassi="trucado_duplo",
        rodas={
            **base_rodas,
            "dianteira_2_esquerda": "Roda.D2E", "dianteira_2_direita": "Roda.D2D",
            "traseira_2_esquerda": "Roda.T2E", "traseira_2_direita": "Roda.T2D",
        },
    )
    assert pacote.problemas(duplo) == []
    d_duplo = tomllib.loads(pacote.pacote_toml(duplo))
    assert d_duplo["chassi"] == {"tipo": "trucado_duplo", "massa_kg": 11000}
    assert d_duplo["rodas"]["dianteira_2_esquerda"] == "Roda.D2E"
    assert d_duplo["rodas"]["traseira_2_direita"] == "Roda.T2D"

    super_art = onibus(
        chassi="superarticulado", tracao="empurrador",
        partes=[Parte(1, 8500, "ExtraParte1.", "Reboque.E", "Reboque.D", "Junta", "Reboque.E2", "Reboque.D2")],
    )
    assert pacote.problemas(super_art) == []
    d_super = tomllib.loads(pacote.pacote_toml(super_art))
    assert d_super["parte"][0]["roda_2_esquerda"] == "Reboque.E2"
    assert d_super["parte"][0]["roda_2_direita"] == "Reboque.D2"

    # Validação quando faltam as rodas extras
    assert "traseira 2 esquerda" in frases(onibus(chassi="trucado"))
    assert "dianteira 2 esquerda" in frases(onibus(chassi="trucado_frontal"))


def test_standing_areas_round_trip_and_validation():
    bus = onibus(
        areas_em_pe=[
            AreaEmPe("Area.Frente", espacamento_m=0.45, antes_da_catraca=True, parte=0),
            AreaEmPe("Area.Salao", espacamento_m=0.55, antes_da_catraca=False, parte=0),
        ],
    )
    assert pacote.problemas(bus) == []
    data = tomllib.loads(pacote.pacote_toml(bus))
    assert data["area_em_pe"] == [
        {"no": "Area.Frente", "espacamento_m": 0.45, "antes_da_catraca": True},
        {"no": "Area.Salao", "espacamento_m": 0.55},
    ]

    bad = frases(onibus(areas_em_pe=[AreaEmPe("A", espacamento_m=0.1, parte=1), AreaEmPe("A")]))
    assert "espaçamento" in bad and "parte" in bad and "mais de uma vez" in bad
    assert "2ª roda esquerda" in frases(onibus(
        chassi="superarticulado",
        partes=[Parte(1, 8500, "ExtraParte1.", "Reboque.E", "Reboque.D", "Junta")],
    ))
