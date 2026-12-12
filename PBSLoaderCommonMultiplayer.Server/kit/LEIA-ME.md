# mp-servidor — Servidor do PBSLoaderCommonMultiplayer

Servidor dedicado (cliente → servidor → cliente) para o **PBSLoaderCommonMultiplayer** (Proton Bus Simulator Urbano clássico).

---

## 1. Pré-requisitos

- **ASP.NET Core Runtime 8.0** (ou .NET 8 SDK) instalado na máquina do servidor (Windows x64 ou Linux x64).
- Mods originais do mapa e dos ônibus clássicos que o servidor vai oferecer (v1 suporta apenas ônibus de mod clássico; ônibus Extra ficam de fora).
- O jogo com o **PBSLoader** + `PBSLoaderCommonMultiplayer` instalado em alguma máquina para rodar a exportação em lote dos pacotes de visualização (passo único quando você adiciona/atualiza ônibus).

---

## 2. Como configurar e subir pela primeira vez

1. Copie `servidor.exemplo.toml` para `servidor.toml` e preencha:
   - `[servidor]`: `nome`, `porta` (padrão `7777`), `max_jogadores` (até 64; v1 mira 32), `senha` (vazio = aberto).
   - `[mapa]`: `nome` da pasta do mapa.
   - `[conteudo]`: caminhos de `pasta_onibus`, `pasta_mapas` e a lista `onibus` com os nomes dos arquivos `.ini`.
2. Prepare o conteúdo inicial (manifestos, blocos Brotli e `catalogo.json`):
   ```powershell
   .\mp-servidor.exe preparar
   ```
3. Exporte os pacotes de visualização (malhas e texturas DXT) a partir do jogo. Na pasta do jogo:
   ```powershell
   & "Proton Bus Simulator.exe" --pbsloadercommonmultiplayer-exportar="C:\caminho\para\conteudo" --pbsloadercommoninterface-partida --pbsloadercommoninterface-mapa=GraficosLab
   ```
   O jogo carrega cada ônibus da lista, grava `visual-bruto/` dentro da pasta preparada, registra o resumo em `UserData/PBSLoaderCommonMultiplayer/exportacao.txt` e fecha sozinho ao terminar.
4. Rode `preparar` novamente para gerar os níveis **LOD0 / LOD1 / LOD2** e incluí-los no `catalogo.json`:
   ```powershell
   .\mp-servidor.exe preparar
   ```
5. Suba o servidor:
   ```powershell
   .\mp-servidor.exe servir
   ```
   *(Você também pode passar `--config outro.toml` em `preparar` e `servir`.)*

---

## 3. Portas e firewall

O servidor usa **o mesmo número de porta** (padrão `7777`) nos dois protocolos:

- **UDP `7777`**: consultas da Lista de Servidores (`InfoRequest`/`InfoResponse`), descoberta na rede local (broadcast), entrada (`Hello`/`Challenge`/`Join`/`Welcome`) e relé de posições/luzes/passageiros.
- **TCP `7777`**: servidor HTTP embutido (Kestrel, somente leitura) que entrega `catalogo.json`, `manifestos/` e `blocos/`.

Se o servidor for acessível pela internet, libere **UDP e TCP** nessa porta no firewall da máquina e faça o redirecionamento (port forwarding) no roteador.

---

## 4. Tirando a banda pesada com CDN (`url_base`)

Todos os blocos e manifestos gerados pelo `preparar` são endereçados por SHA-256 (imutáveis). Para não consumir o upload da máquina do servidor com downloads de mapas e ônibus:

1. Suba os arquivos de `pasta_preparada` (`catalogo.json`, `manifestos/` e `blocos/`) para qualquer hospedagem estática (Cloudflare R2, S3, GitHub Releases, Nginx, Caddy etc.). **Não** é preciso enviar `visual-bruto/` nem `visual/`.
2. Configure `url_base` no `servidor.toml`:
   ```toml
   [conteudo]
   url_base = "https://cdn.exemplo.com/meu-servidor"
   ```
3. Rode `mp-servidor preparar` e reinicie o servidor. O cliente continua conferindo o SHA-256 do catálogo e de cada bloco pela assinatura do servidor, então a CDN não precisa de confiança extra.

---

## 5. Identidade do servidor (`identidade.key`)

Na primeira execução, o servidor gera uma chave criptográfica própria (**ECDSA P-256**) em `identidade.key` e exibe a impressão digital curta no console (`Identidade: xxxx-xxxx-xxxx-xxxx`).

- O cliente verifica essa assinatura em todas as consultas e entradas (TOFU — confiança no primeiro uso) para impedir servidores falsos ou adulteração de catálogo sem precisar de certificado TLS.
- **Guarde backup** de `identidade.key` fora do servidor e **nunca compartilhe** esse arquivo.
- Nunca coloque `identidade.key` dentro de `pasta_preparada` (o servidor recusa subir nessa configuração).
- Se você apagar ou perder `identidade.key` e gerar outra, os jogadores que já entraram verão um alerta de **"A chave do servidor mudou"** e precisarão confirmar a nova impressão digital manualmente.

---

## 6. Logs e operação

- Logs de sessão ficam em `logs/sessao-AAAAMMDD.jsonl` (JSON Lines, apenas acréscimo, com IP mascarado).
- A cada minuto o console imprime jogadores conectados, banda UDP de entrada/saída e estatísticas do HTTP.
- Acima de 12 jogadores dentro de um raio de 200 m entre si, o servidor reduz automaticamente a taxa de repasse próximo de 20 Hz para 10 Hz para conter picos de upload em terminais lotados.
- `Ctrl+C` (ou `SIGTERM`) desconecta os jogadores com aviso de desligamento e encerra o processo de forma limpa.

---

## 7. Licença e responsabilidade pelo conteúdo

O `mp-servidor` apenas hospeda e distribui os mods de mapas e ônibus que **quem administra o servidor** escolheu preparar. Os créditos e links originais informados nos mods aparecem ao jogador na tela de Conteúdo do Servidor, mas **a responsabilidade por respeitar as licenças e autorizações dos criadores ao redistribuir mods é inteiramente de quem monta e opera o servidor**.
