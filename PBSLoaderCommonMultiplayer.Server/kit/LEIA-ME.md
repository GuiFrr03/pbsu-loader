# mp-servidor — Servidor do PBSLoaderCommonMultiplayer

Servidor dedicado (cliente → servidor → cliente) para o **PBSLoaderCommonMultiplayer** (Proton Bus Simulator Urbano clássico).

---

## 1. Pré-requisitos

- **ASP.NET Core Runtime 8.0** (ou .NET 8 SDK) instalado na máquina do servidor (Windows x64, Linux x64 ou Linux ARM64).
- Mods de mapa e de ônibus clássicos (pode soltar diretamente em **`.zip`** — **não precisa instalar o jogo nem GPU no servidor** para ônibus `.3ds` padrão).

> **Observação sobre mods protegidos (`.c1`/`.c2`):** ônibus cujos modelos são criptografados pelo Proton Bus (`.3ds.protonbus.c1`) não podem ser convertidos sem o jogo; para esses casos específicos, você ainda pode rodar a exportação opcional pelo jogo (veja a seção 4).

---

## 2. Como configurar e subir em 3 passos (modo automático)

1. Copie `servidor.exemplo.toml` para **`servidor.toml`** e ajuste o nome do servidor (e senha, se quiser) em `[servidor]`.
2. Crie (ou deixe o servidor criar) as pastas `mods/mapas` e `mods/onibus` e **solte os arquivos `.zip` dos mods lá dentro**:
   - **1 mapa `.zip`** em `mods/mapas/` (funciona tanto com `.map.txt` na raiz quanto dentro de uma pasta embrulho).
   - **Quantos ônibus `.zip` quiser** em `mods/onibus/` (ônibus clássicos `.ini`).
3. Suba o servidor:
   ```powershell
   .\mp-servidor.exe servir
   ```
   No Linux:
   ```bash
   dotnet mp-servidor.dll servir
   ```

Com `auto_preparar = true` (padrão do `servidor.exemplo.toml`):
- Na subida, o `mp-servidor` extrai automaticamente os `.zip` novos/atualizados, descobre o mapa e todos os ônibus válidos, gera os pacotes visuais (**LOD0 / LOD1 / LOD2** em DXT1/DXT5 direto dos `.3ds` e texturas, sem precisar do jogo), grava `catalogo.json` e já abre o servidor!
- **Enquanto o servidor está rodando**, ele verifica `mods/mapas` e `mods/onibus` a cada 10 segundos: soltou um novo `.zip` de ônibus lá? Ele extrai, prepara os LODs e atualiza o catálogo automaticamente em tempo real!

*(Se preferir preparar manualmente antes de subir, você continua podendo rodar `.\mp-servidor.exe preparar`, ou passar `--config outro.toml` em qualquer comando.)*

---

## 3. Portas e firewall

O servidor usa **o mesmo número de porta** (padrão **`7777`**) nos dois protocolos:

- **UDP `7777`**: consultas da Lista de Servidores (`InfoRequest`/`InfoResponse`), descoberta na rede local (broadcast), entrada (`Hello`/`Challenge`/`Join`/`Welcome`) e relé de posições/luzes/passageiros.
- **TCP `7777`**: servidor HTTP embutido (Kestrel, somente leitura) que entrega `catalogo.json`, `manifestos/` e `blocos/`.

Se o servidor for acessível pela internet, libere **UDP e TCP** nessa porta no firewall da máquina e faça o redirecionamento (port forwarding) no roteador (ou nas regras de entrada da VPS).

---

## 4. Modo avançado: seleção manual e ônibus protegidos (`.c1`)

- Se você tiver mais de um mapa em `mods/mapas`, defina `nome = "NomeDoMapa"` em `[mapa]` no `servidor.toml`.
- Se quiser limitar a apenas alguns ônibus, preencha `onibus = ["OnibusA.ini", "OnibusB.ini"]` em `[conteudo]` (deixar `[]` ou `["*"]` inclui todos).
- Na seção `[trafego]` (opcional), você pode ligar/desligar ou ajustar o tráfego AI simulado pelo servidor (`habilitado = true`, `max_veiculos = 40`, `raio_metros = 220`, `max_por_jogador = 24`).
- Na seção `[estacionados]` (opcional), `habilitado = true` (padrão) faz todos os jogadores verem os mesmos carros parados e outros objetos sorteados do mapa (`_rand_` nos tiles); com `false`, cada jogador sorteia os seus.
- Na seção `[carona]` (opcional), `habilitado = true` (padrão) deixa quem está a pé subir no ônibus de outro jogador com a porta aberta e viajar sentado; cada motorista pode recusar caronas e tirar passageiros no próprio jogo. Com `false`, ninguém pega carona.
- Na seção `[diretorio]` (opcional), defina `publico = true` para aparecer automaticamente na **Lista Pública de Servidores** dentro do jogo (o `mp-servidor` envia heartbeats assinados com `identidade.key` para `https://diretorio.pbs-loader.tech` a cada 45 s). Se tiver domínio próprio, preencha `endereco_publico = "jogar.meuservidor.com"`.
- Se algum ônibus usar modelo protegido (`.3ds.protonbus.c1`), o console avisa que ele ficou sem pacote visual automático. Nesse caso opcional, você pode exportá-lo no seu PC com o jogo:
  ```powershell
  & "Proton Bus Simulator.exe" --pbsloadercommonmultiplayer-exportar="C:\caminho\para\conteudo" --pbsloadercommoninterface-partida --pbsloadercommoninterface-mapa=GraficosLab
  ```
  Depois rode `.\mp-servidor.exe preparar` novamente para incluir os LODs dele.

---

## 5. Tirando a banda pesada com CDN (`url_base`)

Todos os blocos e manifestos gerados pelo `preparar` são endereçados por SHA-256 (imutáveis). Para não consumir o upload da máquina do servidor com downloads de mapas e ônibus:

1. Suba os arquivos de `pasta_preparada` (`catalogo.json`, `manifestos/` e `blocos/`) para qualquer hospedagem estática (Cloudflare R2, S3, GitHub Releases, Nginx, Caddy etc.). **Não** é preciso enviar `visual-bruto/` nem `visual/`.
2. Configure `url_base` no `servidor.toml`:
   ```toml
   [conteudo]
   url_base = "https://cdn.exemplo.com/meu-servidor"
   ```
3. Rode `mp-servidor preparar` e reinicie o servidor. O cliente continua conferindo o SHA-256 do catálogo e de cada bloco pela assinatura do servidor, então a CDN não precisa de confiança extra.

---

## 6. Identidade do servidor (`identidade.key`)

Na primeira execução, o servidor gera uma chave criptográfica própria (**ECDSA P-256**) em `identidade.key` e exibe a impressão digital curta no console (`Identidade: xxxx-xxxx-xxxx-xxxx`).

- O cliente verifica essa assinatura em todas as consultas e entradas (TOFU — confiança no primeiro uso) para impedir servidores falsos ou adulteração de catálogo sem precisar de certificado TLS.
- **Guarde backup** de `identidade.key` fora do servidor e **nunca compartilhe** esse arquivo.
- Nunca coloque `identidade.key` dentro de `pasta_preparada` (o servidor recusa subir nessa configuração).
- Se você apagar ou perder `identidade.key` e gerar outra, os jogadores que já entraram verão um alerta de **"A chave do servidor mudou"** e precisarão confirmar a nova impressão digital manualmente.

---

## 7. Logs e operação

- Logs de sessão ficam em `logs/sessao-AAAAMMDD.jsonl` (JSON Lines, apenas acréscimo, com IP mascarado).
- A cada minuto o console imprime jogadores conectados, banda UDP de entrada/saída e estatísticas do HTTP.
- Acima de 12 jogadores dentro de um raio de 200 m entre si, o servidor reduz automaticamente a taxa de repasse próximo de 20 Hz para 10 Hz para conter picos de upload em terminais lotados.
- `Ctrl+C` (ou `SIGTERM`) desconecta os jogadores com aviso de desligamento e encerra o processo de forma limpa.

---

## 8. Atualização automática

A partir da versão 0.8.0, o servidor se atualiza sozinho pelas releases do projeto no GitHub. Quem está na 0.7.1 ou antes precisa baixar esta versão à mão uma última vez.

- A cada 6 horas ele procura uma versão nova. Só aceita o pacote se ele vier com a assinatura do projeto e se o SHA-256 bater; pacote sem assinatura válida é ignorado e aparece no console.
- A troca acontece quando o servidor fica **10 minutos sem ninguém conectado nem baixando conteúdo**, ou na próxima vez que você subir o servidor. Os arquivos da versão anterior ficam em `anterior/`.
- Se a versão nova não chegar a abrir a porta, o servidor volta sozinho para a anterior e não tenta mais aquela versão.
- Cada troca fica registrada em `atualizacao/historico.jsonl`.
- `servidor.toml`, `identidade.key`, `mods/`, `conteudo/` e `logs/` nunca são tocados.

Configure na seção `[atualizacao]` do `servidor.toml`: `habilitado = false` desliga, `verificar_a_cada_horas` e `minutos_vazio` ajustam os tempos, e `reinicio` diz como o servidor volta depois da troca:

- **Rodando à mão (`servir` no terminal):** ele mesmo relança a versão nova, no mesmo console.
- **systemd:** ele sai com o código 75 para o systemd relançar. A unit precisa de `Restart=on-failure` (ou `always`), senão o servidor fica parado depois de atualizar. Exemplo:
  ```ini
  [Service]
  WorkingDirectory=/opt/mp-servidor
  ExecStart=/usr/bin/dotnet /opt/mp-servidor/mp-servidor.dll servir
  Restart=on-failure
  RestartSec=5
  ```
  Sob systemd, uma versão que nem chega a iniciar o .NET não volta sozinha; nesse caso, copie de volta os arquivos de `anterior/`.
- **Docker:** fica desligado, porque a versão nova vem pela imagem.
- **Painéis de hospedagem que relançam o processo quando ele sai:** use `reinicio = "sair"`.

O usuário que roda o servidor precisa poder gravar na pasta de instalação.

---

## 9. Licença e responsabilidade pelo conteúdo

O `mp-servidor` apenas hospeda e distribui os mods de mapas e ônibus que **quem administra o servidor** escolheu preparar. Os créditos e links originais informados nos mods aparecem ao jogador na tela de Conteúdo do Servidor, mas **a responsabilidade por respeitar as licenças e autorizações dos criadores ao redistribuir mods é inteiramente de quem monta e opera o servidor**.
