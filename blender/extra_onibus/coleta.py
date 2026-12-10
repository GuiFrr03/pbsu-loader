"""Lê os papéis da cena do Blender e monta o pacote.Onibus, com os nomes que os objetos terão no GLB."""
import dataclasses
import math
import os

import bpy

from . import fisica, pacote

BANCO_PREFIXO = "ExtraBanco"


def prefixo_parte(indice: int) -> str:
    return f"ExtraParte{indice}."


def nomes_de_exportacao(cena) -> dict:
    """Nome de cada objeto no GLB. Bancos, sanfonas e peças das partes ganham nomes do plugin; o resto fica."""
    extra = cena.extra_onibus
    nomes = {}
    bancos = sorted((o for o in cena.objects if o.extra_onibus.papel == "BANCO"), key=lambda o: o.name)
    for numero, objeto in enumerate(bancos, start=1):
        nomes[objeto.name] = f"{BANCO_PREFIXO}.{numero:03d}"
    sanfonas = sorted((o for o in cena.objects if o.extra_onibus.papel == "SANFONA"), key=lambda o: o.name)
    for numero, objeto in enumerate(sanfonas, start=1):
        dados = objeto.extra_onibus
        meio = "middle_" if dados.sanfona_miolo else ""
        nomes[objeto.name] = f"_articulation{dados.parte}_{meio}{numero:03d}_"
    for indice, parte in enumerate(extra.partes, start=1):
        if parte.colecao is None:
            continue
        for objeto in parte.colecao.all_objects:
            if objeto.name not in nomes and not _eh_sanfona_nativa(objeto.name):
                nomes[objeto.name] = prefixo_parte(indice) + objeto.name
    return nomes


def _eh_sanfona_nativa(nome: str) -> bool:
    return "_articulation1_" in nome or "_articulation2_" in nome


def montar(cena) -> pacote.Onibus:
    extra = cena.extra_onibus
    nomes = nomes_de_exportacao(cena)

    def nome(objeto) -> str:
        return nomes.get(objeto.name, objeto.name)

    som_arquivo = som_classico_relativo(cena)[0] if extra.som_modo == "classico" else ""
    onibus = pacote.Onibus(id=extra.id, nome=extra.nome, autor=extra.autor, versao=extra.versao, chassi=extra.chassi,
                           massa_kg=extra.massa_kg, tracao=extra.tracao, chassi_direcional=extra.chassi_direcional,
                           raio_m=extra.raio_m, som_modo=extra.som_modo, som_classico_arquivo=som_arquivo,
                           pasta_skins=extra.pasta_skins.strip())
    onibus.partes = [pacote.Parte(i, p.massa_kg, prefixo_parte(i)) for i, p in enumerate(extra.partes, start=1)]
    for objeto in sorted(cena.objects, key=lambda o: o.name):
        dados = objeto.extra_onibus
        papel = dados.papel
        if papel == "RODA":
            _roda(onibus, dados, nome(objeto))
        elif papel == "VOLANTE":
            onibus.volante = (nome(objeto), dados.voltas)
        elif papel == "PORTA":
            onibus.portas.append(pacote.Porta(
                dados.porta_lado, dados.porta_numero, dados.porta_folha, dados.porta_uso, nome(objeto),
                animacao=dados.porta_animacao,
                angulo=dados.porta_angulo if dados.porta_animacao == "girar" else None,
                deslocamento_m=dados.porta_deslocamento if dados.porta_animacao == "deslizante" else None,
                tempo_s=dados.porta_tempo if dados.porta_animacao != "clipe" else None,
            ))
        elif papel == "BANCO":
            onibus.bancos_prefixo = BANCO_PREFIXO
        elif papel == "AREA_EM_PE":
            no_area = nome(objeto)
            parte_area = dados.area_em_pe_parte if extra.chassi in pacote.CHASSIS_ARTICULADOS else 0
            if parte_area == 0 and extra.chassi in pacote.CHASSIS_ARTICULADOS:
                for idx_parte in range(1, len(onibus.partes) + 1):
                    if no_area.startswith(prefixo_parte(idx_parte)):
                        parte_area = idx_parte
                        break
            onibus.areas_em_pe.append(pacote.AreaEmPe(
                no_area, dados.area_em_pe_espacamento, dados.area_em_pe_antes_catraca, parte_area,
            ))
        elif papel == "JUNTA":
            parte = _parte(onibus, dados.parte)
            if parte:
                parte.junta = nome(objeto)
        elif papel == "BOTAO":
            onibus.botoes.append(pacote.Botao(
                nome(objeto), dados.botao_nome or objeto.name, dados.botao_tipo, dados.botao_estado, dados.botao_acao,
                dados.botao_requer, dados.botao_bloqueado, dados.botao_evento, dados.botao_curso_mm, dados.botao_curso_eixo,
                dados.botao_giro_graus, dados.botao_giro_eixo, dados.botao_posicoes,
            ))
        elif papel == "ANIMAR":
            onibus.animacoes.append(pacote.Animacao(nome(objeto), dados.anim_tipo, dados.anim_valor, dados.anim_eixo,
                                                    tuple(dados.anim_de), tuple(dados.anim_para), dados.anim_suavizar))
        elif papel == "TELA":
            script = "scripts/" + os.path.basename(bpy.path.abspath(dados.tela_script)) if dados.tela_script else ""
            onibus.telas.append(pacote.Tela(nome(objeto), dados.tela_largura, dados.tela_altura, script, dados.tela_hz))
        elif papel == "MONITOR":
            cam_no = nome(dados.monitor_camera) if dados.monitor_camera is not None else ""
            onibus.monitores.append(pacote.Monitor(
                nome(objeto), cam_no, dados.monitor_quando or "jogo.eletrica",
                dados.monitor_largura, dados.monitor_altura, dados.monitor_fov, dados.monitor_hz, dados.monitor_espelhar,
            ))
        elif papel == "LUZ":
            onibus.luzes.append(_luz(objeto, dados, nome(objeto)))
        elif papel == "CAMERA":
            if dados.camera_funcao in pacote.CAMERA_FUNCOES:
                onibus.cameras[dados.camera_funcao] = nome(objeto)
        elif papel == "BANCO_MOTORISTA":
            onibus.banco_motorista = nome(objeto)
    onibus.valores = [pacote.Valor(v.nome, v.tipo, v.salvar, v.inicial_ligado if v.tipo == "estado" else v.inicial, v.unidade) for v in extra.valores]
    onibus.clipes = [pacote.Clipe(c.acao.name, c.quando, c.velocidade) for c in extra.clipes if c.acao is not None]
    return onibus


def _roda(onibus, dados, no):
    if dados.roda_posicao in pacote.WHEEL_POSITIONS_ALL:
        onibus.rodas[dados.roda_posicao] = no
        return
    parte = _parte(onibus, dados.parte)
    if parte is None:
        return
    if dados.roda_posicao == "parte_esquerda":
        parte.roda_esquerda = no
    elif dados.roda_posicao == "parte_direita":
        parte.roda_direita = no
    elif dados.roda_posicao == "parte_2_esquerda":
        parte.roda_2_esquerda = no
    elif dados.roda_posicao == "parte_2_direita":
        parte.roda_2_direita = no


def _parte(onibus, indice):
    return next((p for p in onibus.partes if p.indice == indice), None)


def _cor_hex(rgb) -> str:
    r, g, b = (max(0, min(255, round(float(c) * 255))) for c in rgb[:3])
    return f"#{r:02X}{g:02X}{b:02X}"


def _luz(objeto, dados, no: str) -> pacote.Luz:
    if objeto.type == "LIGHT" and objeto.data is not None:
        tipo = "spot" if objeto.data.type == "SPOT" else "ponto"
        cor = _cor_hex(objeto.data.color)
        angulo = min(175.0, max(5.0, math.degrees(objeto.data.spot_size))) if tipo == "spot" else 60.0
        return pacote.Luz(no, tipo, dados.luz_quando, cor, dados.luz_intensidade, dados.luz_alcance_m, angulo, "", dados.luz_atmosfera)
    direcao = (dados.luz_direcao or "-y") if dados.luz_tipo == "spot" else ""
    return pacote.Luz(no, dados.luz_tipo, dados.luz_quando, _cor_hex(dados.luz_cor), dados.luz_intensidade, dados.luz_alcance_m, dados.luz_angulo, direcao, dados.luz_atmosfera)


def objetos_da_acao(acao) -> list:
    """Nomes dos objetos que tocam a ação (o nome da ação nem sempre diz de quem ela é)."""
    return sorted(o.name for o in bpy.data.objects if o.animation_data and o.animation_data.action == acao)


def fisica_da_cena(cena) -> fisica.Fisica:
    """Formulário da cena como fisica.Fisica (os campos têm os mesmos nomes)."""
    origem = cena.extra_onibus.fisica
    valores = {}
    for campo in dataclasses.fields(fisica.Fisica):
        valor = getattr(origem, campo.name)
        valores[campo.name] = int(valor) if campo.name == "tensao_v" else valor
    return fisica.Fisica(**valores)


def scripts_da_cena(cena) -> tuple[dict, list]:
    """Arquivos .lua das telas por nome em scripts/, e os erros (arquivo que não existe, dois arquivos com o mesmo nome)."""
    arquivos, erros = {}, []
    pasta = bpy.path.abspath(cena.extra_onibus.pasta)
    for objeto in cena.objects:
        dados = objeto.extra_onibus
        if dados.papel != "TELA" or not dados.tela_script:
            continue
        caminho = bpy.path.abspath(dados.tela_script)
        if not os.path.isfile(caminho) and pasta and os.path.isfile(os.path.join(pasta, dados.tela_script)):
            caminho = os.path.join(pasta, dados.tela_script)
        if not os.path.isfile(caminho):
            erros.append(f'Tela "{objeto.name}": o script "{dados.tela_script}" não foi encontrado.')
            continue
        nome = os.path.basename(caminho)
        if nome in arquivos and os.path.normcase(os.path.abspath(arquivos[nome])) != os.path.normcase(os.path.abspath(caminho)):
            erros.append(f'Duas telas usam scripts diferentes com o mesmo nome "{nome}"; renomeie um deles.')
        arquivos[nome] = caminho
    return arquivos, erros


def som_classico_relativo(cena) -> tuple[str, list[str]]:
    """Caminho do arquivo de som clássico relativo à pasta do pacote, e os erros quando fora da pasta ou ausente."""
    extra = cena.extra_onibus
    bruto = extra.som_classico_arquivo.strip()
    if extra.som_modo != "classico" or not bruto:
        return "", []
    pasta = bpy.path.abspath(extra.pasta)
    if not pasta:
        return bruto.replace("\\", "/"), []
    caminho = bpy.path.abspath(bruto)
    if not os.path.isfile(caminho) and os.path.isfile(os.path.join(pasta, bruto)):
        caminho = os.path.join(pasta, bruto)
    if not os.path.isfile(caminho):
        return "", [f'O arquivo de som clássico "{bruto}" não foi encontrado.']
    abs_pasta = os.path.abspath(pasta)
    abs_caminho = os.path.abspath(caminho)
    try:
        dentro = os.path.commonpath([os.path.normcase(abs_pasta), os.path.normcase(abs_caminho)]) == os.path.normcase(abs_pasta)
    except ValueError:
        dentro = False
    if not dentro:
        return "", ["O arquivo de som clássico precisa estar dentro da pasta do pacote (junto com os áudios dele)."]
    return os.path.relpath(abs_caminho, abs_pasta).replace("\\", "/"), []


def problemas_da_cena(cena) -> list:
    """Regras do pacote mais as que só a cena vê (duas rodas na mesma posição, peça de parte fora da coleção)."""
    erros = []
    posicoes = {}
    cameras_por_funcao = {}
    for objeto in cena.objects:
        dados = objeto.extra_onibus
        if dados.papel == "RODA" and dados.roda_posicao in pacote.WHEEL_POSITIONS_ALL:
            posicoes.setdefault(dados.roda_posicao, []).append(objeto.name)
        if dados.papel == "CAMERA" and dados.camera_funcao in pacote.CAMERA_FUNCOES:
            cameras_por_funcao.setdefault(dados.camera_funcao, []).append(objeto.name)
        if objeto.name.startswith(BANCO_PREFIXO) or objeto.name.startswith("ExtraParte"):
            erros.append(f'Renomeie "{objeto.name}": nomes começando com {BANCO_PREFIXO} ou ExtraParte são do plugin.')
    for objeto in cena.objects:
        if objeto.extra_onibus.papel in ("RODA", "VOLANTE") and objeto.type == "MESH" and origem_fora_da_peca(objeto):
            erros.append(f'A origem de "{objeto.name}" está longe do centro da peça; o jogo gira a peça em torno dela. '
                         "Use Objeto > Definir origem > Origem para geometria.")
    for posicao, objetos in posicoes.items():
        if len(objetos) > 1:
            erros.append(f'Há {len(objetos)} rodas marcadas como "{posicao.replace("_", " ")}": {", ".join(objetos)}.')
    for funcao, objetos in cameras_por_funcao.items():
        if len(objetos) > 1:
            erros.append(f'Há {len(objetos)} câmeras marcadas como "{funcao.replace("_", " ")}": {", ".join(objetos)}.')
    bancos_motorista = sorted(o.name for o in cena.objects if o.extra_onibus.papel == "BANCO_MOTORISTA")
    if len(bancos_motorista) > 1:
        erros.append(f'Há {len(bancos_motorista)} objetos marcados como "Banco do Motorista": {", ".join(bancos_motorista)}.')
    for indice, parte in enumerate(cena.extra_onibus.partes, start=1):
        if parte.colecao is None:
            erros.append(f"Parte {indice}: escolha a coleção com as peças dela.")
    erros += scripts_da_cena(cena)[1]
    erros += som_classico_relativo(cena)[1]
    if cena.extra_onibus.gerar_fisica:
        erros += fisica.problemas(fisica_da_cena(cena), cena.extra_onibus.chassi)
    return erros + pacote.problemas(montar(cena))


def origem_fora_da_peca(objeto) -> bool:
    """A origem do objeto fica fora da caixa da malha (típico depois de aplicar a posição na malha)."""
    pontos = [v.co for v in objeto.data.vertices]
    if not pontos:
        return False
    for eixo in range(3):
        menor, maior = min(p[eixo] for p in pontos), max(p[eixo] for p in pontos)
        folga = max((maior - menor) * 0.25, 1e-4)
        if not menor - folga <= 0 <= maior + folga:
            return True
    return False
