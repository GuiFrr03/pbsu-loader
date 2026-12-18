# Changelog

Cada componente tem versão e release próprios no GitHub, com a tag `<componente>-v<versão>`.

## PBSLoaderCommonMultiplayer 0.12.0 / PBSLoaderCommonUtils 2.5.0 / PBSLoaderCommonInterface 0.14.0 (2026-12-18)

Atualize os três juntos: o multiplayer 0.12.0 exige a PBSLoaderCommonUtils 2.5.0 e avisa na tela se ela for mais antiga.

**PBSLoaderCommonUtils 2.5.0**

- **Jogo no Discord:** o perfil mostra o mapa, há quanto tempo você está nele e o ônibus. No menu, aparece "No menu principal". O tempo recomeça a cada mapa novo, não a cada troca de ônibus. Se o Discord estiver fechado, o jogo segue normal e conecta quando ele abrir.
- O jogo se registra como programa do Discord no seu usuário do Windows (só HKCU, sem administrador), para o botão de participar abrir o jogo fechado. Desligar o botão não apaga o registro: a chave é `HKCU\Software\Classes\discord-1554219761548664853`.
- Para os mods: `PresencaDiscord.DefinirSala`, `LimparSala` e `EntradaPedida` informam a sala e recebem o pedido de entrada; `Ativa` e `BotaoDeEntrar` ligam e desligam.

**PBSLoaderCommonMultiplayer 0.12.0**

- **Sala no Discord:** em servidor dedicado, o perfil mostra a sala, os jogadores e o botão "Participar" para os amigos. Servidor com senha e sala privada mostram a sala, mas sem botão.
- **Entrar pelo convite:** o clique abre a tela de servidores com o servidor do amigo selecionado; escolher ônibus e baixar o conteúdo continua com você. O convite só abre no menu principal, fora de uma sessão; fora do menu, o jogo avisa e espera.
- Protocolo sem mudança: funciona com o mp-servidor 0.9.x.

**PBSLoaderCommonInterface 0.14.0**

- **Opções → Avançado → Discord:** liga e desliga "Mostrar o jogo no Discord" e o "Botão de participar".

## PBSLoaderCommonMultiplayer 0.11.0 / PBSLoaderCommonUtils 2.4.0 / PBSLoaderCommonInterface 0.13.0 (2026-12-18)

Atualize os três juntos: o multiplayer 0.11.0 exige a PBSLoaderCommonUtils 2.4.0 e avisa na tela se ela for mais antiga.

**PBSLoaderCommonMultiplayer 0.11.0**

- **Menos travada quando alguém entra perto de você:** a pintura de cada ônibus chega à placa de vídeo comprimida em DXT, preparada numa thread de trabalho. Cada textura ia em RGBA, com 22 MB numa 2048², e custava de 27 a 38 ms de quadro; agora vai com 2,7 MB e leva de 1 a 6 ms. A pintura pode aparecer alguns segundos depois do ônibus.
- **Ônibus próximos não são recarregados o tempo todo:** o visual que deixa de ser usado fica na memória por até 5 minutos, dentro de uma reserva de 512 MB. Antes ele saía depois de 30 s, e num terminal cheio o mesmo ônibus de 100 MB era montado de novo a cada minuto.
- **Letreiros certos nos ônibus dos outros:** cada peça de letreiro segue o mesmo tipo que o jogo usa: LED, capelinha digital, lona de linha, lona de destino, capelinha de PVC, placas e letreiros rolantes. Ônibus de LED não mostram mais a lona, e ônibus de lona não mostram mais o LED. Se a linha não tem a imagem daquele tipo, a peça fica com a textura do próprio ônibus, como no jogo. Nos servidores dedicados, o letreiro de lona visto de média distância só fica certo depois de atualizar o mp-servidor e preparar o conteúdo de novo.
- **Letreiros rolantes sem esticar:** eles mantêm a escala de textura do modelo e deslizam como no jogo.
- **Chat:** o campo de texto ganha foco assim que o chat abre. Enquanto você digita, nenhuma tecla aciona o ônibus: os números não trocam a câmera, e S, espaço, F5 a F8, Shift, Ctrl e o Esc do jogo ficam desligados até enviar ou fechar.
- O log fica mais curto: os quadros lentos que não são do multiplayer saem num resumo a cada 30 s.
- Protocolo sem mudança: funciona com o mp-servidor 0.9.0 e com quem ainda está na 0.10.x na mesma sala.

**PBSLoaderCommonUtils 2.4.0**

- **Movimento da cabeça no estilo OMSI:** na câmera do motorista, a cabeça é jogada para a frente ao frear, para fora nas curvas e para baixo nos buracos, e volta ao centro sozinha. O encosto segura o movimento para trás. Quem tinha o "Movimento da cabeça" do jogo ligado passa para o OMSI; quem tinha desligado continua sem movimento.
- **O andar a pé do PBSLoader manda:** se o mod avulso FreeWalk ainda estiver na pasta Mods, ele é desligado ao abrir o jogo, e o log avisa que dá para apagar o arquivo.
- Para os mods: `Teclado.BloquearTeclasDiretas` corta também as teclas que o jogo lê sem passar pelo Rewired, e `Teclado.TeclaDesceu` lê a tecla mesmo com o bloqueio ligado. `MovimentoCabeca.Modo` diz e muda o movimento da cabeça.

**PBSLoaderCommonInterface 0.13.0**

- **Configurações → Câmera:** "Movimento da cabeça" deixa de ser liga/desliga e passa a ter três opções: Proton (o do jogo), OMSI ou Desligado. Trocar de ou para Proton vale ao recomeçar a viagem.

## PBSLoaderCommonInterface 0.12.5 (2026-12-17)

- **Aviso de projeto da comunidade (`CommunityNoticeScreen`):** depois da abertura do jogo, uma tela cheia avisa que o PBSLoader é um projeto da comunidade feito por fãs, sem ligação ou afiliação com a MEP, e que não existe versão para celular. Embaixo ficam os grupos de suporte (Discord e Facebook). "Continuar", Enter ou Esc fecham; volta a cada vez que o jogo abre. Não aparece nos tours de inspeção.

## PBSLoaderCommonMultiplayer 0.10.2 (2026-12-17)

- **Letreiro personalizado do jogo nas Salas Privadas:** o mod lê a pasta do letreiro personalizado escolhido no jogo (pasta numerada em `dest/` dos mods) e manda as imagens para a sala; antes só procurava o letreiro na pasta `dest/` do mapa e não achava nada. Na sala ele aparece como `personalizado-<código>`; trocar uma imagem com o jogo aberto chega aos outros em poucos segundos.
- O pacote do letreiro aceita também `lona.png` e `placa3.png`. Quem estiver na 0.10.1 ou anterior não vê um letreiro que use esses arquivos: atualize todos da sala.
- Quando o letreiro da linha não é encontrado na pasta do mapa, o log diz onde procurou.
- O complemento "Dest Multiplayer 307" (feito para a 0.8.6, dá erro ao carregar) deixa de ser necessário e pode ser removido. Servidor dedicado sem mudança.

## PBSLoaderCommonMultiplayer 0.10.1 (2026-12-17)

- **Menos travada quando alguém entra na sessão:** as pinturas e os letreiros dos outros jogadores são decodificados, reduzidos a no máximo 2048 px e ganham os mipmaps numa thread de trabalho (`TextureDecoder`, StbImageSharp); a thread principal só envia a textura pronta à placa de vídeo, direto da memória do .NET. Imagem que declara mais de 16,7 MP é ignorada; se a decodificação falhar, volta ao `LoadImage` do Unity.
- **Som dos ônibus dos outros sem travar:** a procura dos arquivos de som do mod roda numa thread de trabalho e os clipes são decodificados em segundo plano pelo carregador do próprio jogo. Clipe com defeito cai no som do tráfego ou no procedural, como antes. A busca do mixer de áudio deixou de rodar a cada quadro.
- **Log de desempenho mais preciso:** a linha `[Multiplayer] [Desempenho] passos lentos` diz qual trabalho passou de 8 ms (pintura, letreiro, montagem de LOD, criação do fantoche, pose e som, troca de LOD) e conta os quadros lentos em que os fantoches quase não gastaram tempo.
- O zip passa a levar `UserLibs/StbImageSharp.dll`. Compatível com qualquer mp-servidor que aceite a 0.10.0 (protocolo sem mudança).

## PBSLoaderCommonMultiplayer 0.10.0 / mp-servidor 0.9.0 (2026-12-17)

- **Carona no ônibus de outro jogador (ADR-MP10):** a pé, perto de um ônibus com a porta aberta, **F** pede carona e senta no banco livre mais próximo; **E** troca para o banco livre para onde se olha; **F** de novo desce. A câmera fica no banco, o seu ônibus fica parado e você volta a ele ao descer ou se o motorista sair. Quem dirige decide: opção "Aceitar caronas" (ligada) e "Tirar do ônibus" na lista de jogadores; quem foi tirado não sobe de novo naquele ônibus. Vale no servidor dedicado (mp-servidor 0.9.0) e nas Salas Privadas. Precisa do modo a pé da PBSLoaderCommonUtils; com o FreeWalk antigo instalado a carona fica indisponível.
- **Bancos e colisores reais (`VehicleLayout`):** o ônibus de cada jogador anuncia os bancos e as caixas de colisão do próprio veículo; o fantoche usa essas caixas (as maiores que o ônibus são ignoradas) e os passageiros genéricos sentam nos bancos de verdade.
- **Letreiro personalizado nas Salas Privadas:** as imagens de um letreiro que não existe na pasta do mapa dos outros viajam pela sala, como o visual do ônibus. Ao trocar de letreiro, a oferta antiga sai da sala.
- **Mesmos objetos sorteados do mapa no servidor dedicado:** carros parados e outros objetos `_rand_` usam a semente do servidor e ficam iguais para todos.
- **Motor do tráfego nos ônibus remotos:** fantoches sem som próprio usam o som de motor dos ônibus do tráfego.
- **Boneco a pé com um corpo só:** o segundo corpo do modelo de pedestre fica escondido.
- Compatível com servidores anteriores (protocolo 3): sem o mp-servidor 0.9.0, carona, bancos, colisores e semente do mapa ficam desligados.

## PBSLoaderCommonUtils 2.3.1 / PBSLoaderCommonInterface 0.12.4 (2026-12-16)

- **Fim da travada depois de cada coleta de lixo do .NET (`FinalizerHandleRelease`, `DeferredHandleRelease`):** o finalizador dos wrappers do Il2CppInterop deixa de liberar o GC handle na thread de finalização e o entrega a uma fila que a thread principal esvazia no começo de cada quadro (até 8192 por quadro). Ler e liberar handle disputam a mesma trava do libil2cpp, e a disputa deixava um quadro de 100 a 250 ms a cada GC, em todos os mods. Desliga com a preferência `LiberarHandlesNaThreadPrincipal` (vale ao reabrir o jogo). O `sdk.txt` ganha a seção `[handles do Il2Cpp]`.
- **Interface mais leve por quadro (`Tela`, `Kit`, `Orig`, `ArrayIl2Cpp`):** a cobertura da tela original, os componentes e o pai de cada Transform ficam em cache; raízes da cena e Canvas são lidos por ponteiro, sem criar wrapper para o que já é conhecido; os rótulos dos botões espelhados são relidos a cada 0,25 s (na hora, depois de um clique). A alocação da interface caiu de cerca de 38 KB para menos de 5 KB por quadro, e o GC do .NET passou a rodar menos de metade das vezes. Com `--pbsloadercommoninterface-desempenho`, o log mostra os KB por trecho a cada 10 s.

## PBSLoaderCommonInterface 0.12.3 (2026-12-16)

- **Aviso de atualização dos mods (`ModUpdateNotifier`, `ModUpdateCheck`):** ao abrir o jogo, a interface lê o catálogo do instalador e as releases do GitHub uma vez e, no menu principal, lista os mods instalados que têm versão nova (instalada → nova), com botão para a página da release. "Não avisar destas versões" vale até sair outra versão. Desliga com a preferência `AvisarAtualizacoes`. Sem rede, o jogo segue normal e o log registra uma linha.

## PBSLoaderCommonMultiplayer 0.9.0 / PBSLoaderCommonInterface 0.12.2 / mp-servidor 0.8.0 (2026-12-16)

FPS em sessões com muitos ônibus juntos e atualização automática do servidor:

- **Sombra só onde aparece (`PuppetShadowPolicy`, `PuppetDirector`):** apenas os `MaximoLod0` ônibus visíveis mais próximos projetam sombra, e só nas peças com 0,8 m ou mais. Vale também nas Salas Privadas P2P.
- **Teto de LOD1 (`LodSettings.MaxLod1`, preferência `MaximoLod1`, padrão 8):** os ônibus que passam do teto vão para o LOD2. O `MaximoLod0` padrão cai de 6 para 3, com migração única de quem estava no padrão antigo.
- **LOD1 mesclado no servidor (`VisualLodBuilder`):** as peças do LOD1 são juntadas por material, como no LOD2, e as minúsculas são descartadas. Rodas, portas e letreiros continuam avulsos nos dois níveis e seguem animando.
- **Diagnóstico:** a cada 10 s, o log ganha uma linha `[Multiplayer] [Desempenho]` com ônibus por nível, peças, sombras, FPS e pior quadro.
- **Correções:** prévia recusada ("preview too large") não é mais pedida a cada 10 s; os painéis de detalhe do ônibus e da pintura não lançam mais `NullReferenceException`. Na Interface, o registro `[Desempenho]` vem desligado por padrão (preferência `RegistrarDesempenho` ou `--pbsloadercommoninterface-desempenho`).
- **mp-servidor atualiza sozinho (ADR-MP9):** usa releases `mp-servidor-v*` assinadas com ECDSA P-256 e troca de versão com o servidor vazio ou na subida. Volta atrás sozinho e configura-se em `[atualizacao]`. Quem está na 0.7.1 ou antes atualiza à mão uma última vez.
## PBSLoaderCommonMultiplayer 0.8.5 (2026-12-14)

Desativa automaticamente as opções nativas de otimização de árvores por grid e por distância/proximidade durante sessões multiplayer para evitar erros visuais (árvores flutuando / sumindo no mapa):

- **Desativação automática na entrada da partida (`GameSelection`, `GameRedirect`, `JoinFlow`):**
  - Grava `ativarGridPrasArvores = 0` e `usarTriggerPrasArvores = 0` tanto em servidores dedicados (`Create`) quanto em salas privadas P2P (`CreateLocal`), e reforça imediatamente antes do carregamento do mapa (`EnsureSessionPrefs`) e na troca de ônibus em partida.
  - Faz backup dos valores originais do jogador respeitando o padrão nativo (`1` / ligado) e restaura automaticamente ao sair do multiplayer ou ao recuperar de fechamento inesperado.

## PBSLoaderCommonMultiplayer 0.8.4 (2026-12-14)

Correção do bug em que o ônibus de outro jogador voltava aleatoriamente para o esqueleto/holograma de carregamento (especialmente em Salas Privadas P2P quando alguém abria a tela de opções):

- **Holograma nunca mais fica travado após reutilização ou troca de assets (`RemotePuppet`):**
  - `ApplyLod` agora sempre chama `_hologram.FadeOut()` ao voltar a exibir um `_activeModel` válido.
  - `ModelSlot` guarda a referência exata dos `PuppetAssets` usados na montagem; se os assets forem substituídos, o slot antigo é descartado e remontado com segurança em vez de reexibir malhas destruídas por baixo do holograma.
- **Reofertas P2P idempotentes (`LocalVisualProvider`, `VisualLibrary`):**
  - Ignora `VisualOffer` e `InjectP2pVisual` quando o mesmo SHA-256 já está `Ready` ou `Building` para aquele jogador, evitando destruir malhas/texturas vivas e derrubar o ônibus de volta para o holograma.
- **Fim dos reanúncios desnecessários ao abrir telas internas (`SessionClient`, `LocalVisualProvider`, `RemoteRoster`, `PuppetDirector`):**
  - Telas internas do jogo (como `TelaOpcoes`) incrementam `Veiculo.Geracao` sem trocar de ônibus; `SessionClient` e `LocalVisualProvider` não reenviam `ChangeVehicle` nem `VisualOffer` duplicados quando o veículo/pintura/seções continuam iguais.
  - `RemoteRoster.ApplyVehicle` ignora `VehicleChanged` idênticos (mesmo vindo de clientes mais antigos) sem zerar o interpolador nem disparar `PlayerVehicleChanged`.
  - `PuppetDirector.OnVehicleChanged` preserva os assets P2P quando apenas o `SectionCount` é atualizado no mesmo ônibus/pintura.

## PBSLoaderCommonMultiplayer 0.8.3 / mp-servidor 0.7.1 (2026-12-14)

Correções de estabilidade em servidores dedicados, articulados, modo a pé e carregamento de mapas:

- **Fim do boneco duplicado ao andar a pé (`RemoteWalkerManager`):**
  - `PedsMEPSegueWayPointSoPedestre.Awake()` já instancia o modelo 3D ao criar o pedestre; `SpawnAvatar()` agora só chama `Setup3DModel()` quando `modeloEmPe` ainda não existe, eliminando os dois bonecos sobrepostos na mesma posição.
  - A criação de avatares remotos também aguarda `Sdk.Fase == Fase.Dirigindo` e o término de `Mapa.CarregandoTiles`.
- **Proteção contra triggers/pontos de tráfego roxos ao carregar o mapa (`SessionClient`, `TrafficPuppetManager`):**
  - `SessionClient` e `TrafficPuppetManager` agora aguardam `Mapa.CarregandoTiles` (`GerenciaTiles.contadorCenasCarregando == 0`) antes de sincronizar semáforos, zerar `maxCars`/`maxBuses` ou remover veículos AI nativos — evitando interferir em `GerenciaModMapa1.CarregaTile` enquanto o jogo oculta os meshes de triggers e waypoints.
  - Silencia `playOnAwake` e `mute` nos `AudioSource` de clones de tráfego AI para eliminar spam de `"Can not play a disabled audio source"` no log.
- **Pinturas 8K de articulados não ficavam aplicadas / ônibus branco (`VehicleSkin`, `VisualSkinLibrary`):**
  - Aumentado o teto de dimensão das pinturas de `4096 px` (herdado de `VehiclePreview`) para `VehicleSkin.MaxSide = 16384` (e `MaxImageBytes = 32 MiB`), permitindo pinturas reais de articulados como `8192×4500`, `7884×2677` e `7680×4320`.
  - Se um slot secundário de uma pintura `.txt` for rejeitado, `VehicleSkin.GetAsync` segue aplicando os demais slots válidos em vez de abortar a pintura inteira.
- **Último eixo de articulados/biarticulados em servidores (`ClassicBusParts`, `HeadlessBusExporter`, `RemotePuppet`):**
  - `HeadlessBusExporter` passa a ler `[posJoint1]` / `[posJoint2]` do `.ini` (com fallback pelos limites Z das carrocerias e pelo número do eixo) e associar peças de roda/suspensão/pinça sem prefixo `_t1_`/`_t2_` (como `_wheel_rl2_`, `_wheel_rr2_`, `_wheel_rr3_`) ao vagão traseiro correto em todos os LODs.
  - `RemotePuppet` inclui um ajuste automático no cliente para pacotes *headless* já existentes nos servidores, corrigindo o último eixo imediatamente sem exigir reexportação manual.
- **Correção defensiva na tela de conteúdo (`ContentScreens`):** `StateOf(ContentRow?)` agora tolera linha nula durante avaliações de UI.

## PBSLoaderCommonMultiplayer 0.8.2 (2026-12-13)

Correção das rodas girando com cambagem e peças soltas/deslocadas nas Salas Privadas P2P:

- **Alinhamento das rodas na captura P2P (`BusCapture`, `LocalVisualProvider`):**
  - Alinha automaticamente o eixo geométrico de cada grupo de roda (pneu + aro + calota) para `±X` em torno do cubo durante a captura ao vivo, eliminando esterço ou cambagem gravados no pacote quando o jogador já mexeu no volante ou nasceu em terreno inclinado.
  - Reduz o atraso de captura pós-anúncio (`1,8 s` → `0,5 s`) e atualiza a chave de cache (`v2|...`) para regerar automaticamente pacotes P2P antigos já salvos em disco.
- **Fim das peças soltas, quebradas ou fora do lugar (`BusCapture`, `PuppetWheels`, `PuppetDoors`):**
  - Herda marcações funcionais de ancestrais (`_wheel_`, `_rdoor_`, `_articulation`, `_tex_`, limpadores e chuva) para que calotas, vidros de porta e acessórios acompanhem o pivô principal sem ficar flutuando.
  - Filtra passageiros, cobrador, motorista e objetos auxiliares invisíveis/dinâmicos na captura P2P.
  - Aplica *bake* direto nos vértices quando uma peça tem matriz cisalhada (escala não uniforme num ancestral + rotação num filho), evitando distorções no `ApplyMatrix`.
  - Troca o reparentamento de rodas e portas para espaço local (`worldPositionStays: false`), evitando corrupção de rotação/escala em peças espelhadas (`scale.x = -1`).

## PBSLoaderCommonMultiplayer 0.8.1 (2026-12-13)

Correção do tráfego AI virando cubos brancos e causando lag intenso após trocar de ônibus dentro do servidor:

- **Restauração dos limites de tráfego antes do recarregamento (`TrafficPuppetManager`):** `ResetScene()` agora restaura `MEPAI_Traffic_System_Controller.maxCars/maxBuses` antes de `CarregaMapaAgora()` e só volta a pausar o spawner nativo depois que `MEPAI_VehicleSlots` e `MEPAI_BusesSlots` terminam de carregar os prefabs na cena nova (protegendo também `rootDosObjRuntimeDisabled` contra destruição acidental).
- **Fim dos cubos brancos permanentes:** o tráfego agora aguarda os prefabs reais do mapa carregarem antes de instanciar veículos (e, caso algum placeholder seja criado após 8 s, ele é substituído automaticamente pelo modelo real assim que os prefabs ficam prontos).
- **Fim do lag pós-troca (`TrafficPuppetManager`, `SessionClient`, `JoinFlow`):**
  - Pausa a recriação de âncora, fantoches e tráfego enquanto a cena antiga ainda não saiu do ar (`_awaitingSceneReload`).
  - Limita a criação de veículos de tráfego a no máximo 3 por quadro, aplica *throttle* em `EnsurePrefabs` (0,5 s) e distribui os raycasts de altura do solo no tempo (`0,35 s` escalonado por ID).
  - Remove a dupla chamada manual de `GC.Collect` + `Resources.UnloadUnusedAssets` antes de `CarregaMapaAgora()` (que conflita com a descarga nativa da Unity durante a troca de cena).

## PBSLoaderCommonMultiplayer 0.8.0 / mp-servidor 0.7.0 (2026-12-13)

Adicionado **Chat Multiplayer** e **Feed de Eventos** em tempo real durante a partida (tanto em servidores dedicados quanto em Salas Privadas P2P):

- **Protocolo e relé de chat (`ChatMessages` / `GameSession` / `PrivateRoomEngine`):**
  - Novas mensagens confiáveis `ChatSend` (22) e `ChatMessage` (23) com normalização de texto (`TextRules.NormalizeChatMessage`, até 160 caracteres) e *rate limit* anti-spam sem desconectar o jogador.
  - Suporte a mensagens de sistema (`ChatKind.System`), incluindo aviso automático na sala privada quando o Host expulsa um jogador.
- **Chat HUD ao lado direito do radar (`ChatHud`):**
  - Posicionado em `272..692 x 24..286` (alinhado com o radar no canto inferior esquerdo, sem sobrepor o dock lateral nem a HUD de condução).
  - Em repouso exibe apenas mensagens recentes com *fade-out* automático e sem roubar cliques; ao apertar **`T`** (atalho configurável em Atalhos), abre o histórico rolável e a caixa de texto suspendendo todos os controles de teclado do ônibus até enviar (`Enter`) ou fechar (`Esc`).
- **Feed de eventos no canto superior direito (`EventFeedHud`):**
  - Cartões discretos com faixa colorida e animação suave mostrando entradas, saídas, trocas de ônibus e avisos da sessão (sem interceptar cliques).
- **Controles na Central da Sessão (`PlayersPanel`):** novas opções **Mostrar chat na tela** e **Mostrar feed de eventos** diretamente na aba **Opções** (`Ctrl+Alt+J`).

## PBSLoaderCommonMultiplayer 0.7.1 (2026-12-13)

- **Convite da comunidade atualizado para o grupo oficial no Facebook (`CommunityPrompt`):** substitui o aviso anterior do Discord pelo novo grupo no Facebook (com link ofuscado no código-fonte) e reseta a chave de "Não mostrar novamente" (`avisoGrupoFacebookOculto`, limpando também a flag antiga `avisoSuporteOculto`) para que todos vejam o novo convite.

## PBSLoaderCommonInterface 0.12.0 / PBSLoaderCommonMultiplayer 0.7.0 (2026-12-13)

Revisão geral de UI/UX, reorganização de fluxos e avisos contextuais na interface comum e em todas as telas do multiplayer:

- **Novos componentes na `PBSLoaderCommonInterface 0.12.0` (`Paineis`, `TelaCheia`, `TelaCheiaVista`):**
  - Caixas de alerta inline (`Painel.Alerta` + `NivelAlerta.Info / Aviso / Perigo`) com faixa lateral colorida, ícone e ocultação automática quando o texto está vazio.
  - Barra de filtros por chips integrada na coluna esquerda da `TelaCheia` (`TelaCheia.Filtros`) e texto vazio dinâmico (`TelaCheia.TextoVazio`), além de busca abrangendo título e metadados da linha.
  - Botões de ação estilizados (`Painel.BotaoAcao` e `Painel.BotaoPerigo`), seções recolhíveis com título dinâmico (`Painel.SecaoRecolhivel(Func<string>, ...)`) e novos ícones públicos em `Icones`.
  - Correção da chave de atalho registrada em `Paineis.Criar` (`Painel_<id>` em vez de `Painel.<id>`), eliminando o erro de chave com ponto no Tomlet.
- **Hub `Servidores` redesenhado (`ServerScreen`):**
  - Filtros (`Todos / Públicos / Favoritos / LAN`) movidos para a coluna da lista com mensagens de estado vazio específicas por filtro.
  - Cartão central de boas-vindas quando nenhum servidor está selecionado explicando os modos Dedicado e Sala Privada (P2P).
  - Coluna direita limpa sem duplicação do cartão central: perfil compacto com modal **Alterar nome**, validação preventiva de nome e senha obrigatória antes de avançar, alertas destacados para lista pública indisponível / chave TOFU alterada e confirmação ao remover favoritos.
- **`Criar sala privada` guiada e com alerta inteligente de rede (`PrivateRoomScreens`):**
  - Rótulo explícito para **Limite de jogadores** (`4 / 8 / 12 / 16`), opções de porta UDP e IP secundário organizadas em seção recolhível **Opções avançadas** (fechada por padrão), e alerta automático indicando se há VPN (Radmin/Hamachi) ou somente rede local (LAN).
- **Seleção de Ônibus, Pintura e Troca em Partida (`ContentScreens`, `PrivateRoomScreens`):**
  - Terminologia unificada (`Ônibus`), remoção de campos duplicados, alertas destacados de mapa obrigatório e espaço livre insuficiente antes de downloads grandes.
  - **Opções de condução** recolhíveis (com resumo dinâmico no título, ex.: `Automático` / `Manual · Cobrador`) disponíveis tanto na tela de ônibus quanto na de pintura.
  - Modo **Troca de ônibus** durante a partida esconde a barra de 4 etapas, exibe aviso de recarregamento do mapa e pede confirmação antes de trocar (tranquilizando o Host de que a sala continua aberta).
- **Central `Sessão Multiplayer` (`PlayersPanel`, `MultiplayerDock`, `JoinFlow`):**
  - Reorganizado em 2 abas (**Jogadores** e **Opções**): lista limpa com status natural (incluindo `a pé`), controles do Host com aviso sobre encerramento da sala, botão **Sair da sessão** / **Encerrar sala** com confirmação, slider direto de **Volume dos outros jogadores (%)** na aba Opções e diagnóstico técnico em seção recolhível.
  - Tooltip do dock lateral atualizado ao vivo com a contagem de jogadores e indicador de Host.

## PBSLoaderCommonMultiplayer 0.6.3 / mp-servidor 0.6.4 (2026-12-13)

Suporte a jogadores andando a pé (**FreeWalk**) visíveis no multiplayer (tanto em Salas Privadas P2P quanto em servidores dedicados):

- **Protocolo e relé de pedestre (`WalkerMessages` / `PrivateRoomEngine` / `GameSession`):** nova mensagem compacta `WalkerState` (19 bytes andando / 4 bytes ao voltar para o ônibus), encaminhada a 12 Hz tanto pela Sala Privada P2P quanto pelo `mp-servidor 0.6.4`, inclusive reenviando jogadores já a pé para quem entra na sala.
- **Boneco real do jogo com animação nativa (`RemoteWalkerManager` / `PuppetNameplates`):**
  - Detecta automaticamente quando o jogador desce do ônibus com o mod `FreeWalk` (`AndarAPe_Jogador`, sem dependência obrigatória entre DLLs).
  - Renderiza nos outros jogadores um **pedestre real do Proton Bus** (`MEPAI_Traffic_System_Controller.ReturnRandomPeopleNovo`), com animação nativa de caminhada/parado via `Animator`, interpolação suave, agachamento e o nick do jogador flutuando acima da cabeça do boneco (`· a pé`) enquanto fora do volante.

## PBSLoaderCommonMultiplayer 0.6.2 (2026-12-13)

Correção no carregamento do veículo de convidados na Sala Privada P2P e estabilidade no Radmin VPN:

- **Ordem de anúncio e preservação do visual P2P (`SessionClient` / `PrivateRoomEngine` / `LocalVisualProvider`):**
  - Garante que `Announce(sections)` (`ChangeVehicle`) sempre seja enviado **antes** da captura/oferta do visual P2P (`VisualOffer`).
  - `PrivateRoomEngine` ignora `ChangeVehicle` idêntico (ônibus de 1 seção reanunciando o mesmo veículo pós-spawn) sem destruir o fantoche nem descartar o visual.
  - `LocalVisualProvider` preserva o mapeamento do visual quando só o número de seções muda e reinjeta automaticamente do cache em disco se o fantoche for recriado — corrigindo o caso em que o host recebia o pacote do amigo mas o modelo ficava no holograma.
- **Transferência mais estável em VPN (`VisualBlobCodec` / `PrivateRoomEngine` / `LocalVisualProvider` / `ServerConnection` / `PrivateRoomHost`):** compressão `Brotli` em `CompressionLevel.Optimal` (pacotes menores em background), blocos de `8 KB` (2 por tick, fila confiável limitada a 8 pacotes) para não saturar a janela confiável do LiteNetLib no Radmin/Hamachi, e logs claros de conclusão de envio/recebimento.
- **Proteção contra nulo no `PlayersPanel`:** evita `NullReferenceException` no painel `Ctrl+Alt+J` no instante em que o host fecha a sala privada.

## mp-servidor 0.6.3 (2026-12-13)

Correção no tráfego AI quando o semáforo abre para o verde (sem necessidade de atualizar o cliente):

- **Separação entre espera de semáforo e deadlock (`TrafficSimulator`):** corrige o bug onde veículos que aguardavam mais de 15 s no sinal vermelho desapareciam exatamente no primeiro tick em que o semáforo ficava verde (porque a velocidade recém-iniciada a 20 Hz ainda era `0,16 m/s < 0,4 m/s` e o temporizador acumulado do vermelho disparava o timeout de deadlock de 15 s). Agora `RedLightWaitSeconds` e `DeadlockSeconds` são contadores independentes, e toda a fila volta a acelerar normalmente com o mesmo ID assim que o sinal abre.

## PBSLoaderCommonMultiplayer 0.6.1 (2026-12-13)

Correção na seleção de pinturas e prévias do modo Sala Privada P2P:

- **Leitura correta do `.ini` de ônibus locais (`LocalModCatalog`):** lê `[config] baseDir` (em vez de apenas `[mod] baseDir`), `[mod] preview` e `[folders] skins` (com fallback para pastas padrão e imagens soltas de pintura), corrigindo o bug em que a tela de criar/entrar em sala privada não encontrava as pinturas do ônibus e pulava direto para a escolha de linha sem mostrar a etapa de pintura nem a prévia.

## PBSLoaderCommonMultiplayer 0.6.0 (2026-12-13)

Novo modo **Sala Privada P2P (LAN / Radmin VPN / Hamachi)** totalmente integrado ao mod, sem precisar subir `mp-servidor` nem configurar lista estática de mods:

- **Host embutido no jogo (`PrivateRoomEngine` / `PrivateRoomHost`):**
  - Novo botão **Criar sala** na tela de Servidores abre um assistente para escolher qualquer mapa mod instalado localmente, definir nome da sala, senha opcional, limite de jogadores (4/8/12/16) e porta UDP (padrão `7777`), exibindo automaticamente os endereços detectados (Radmin VPN, Hamachi, Tailscale e Rede Local) com botão **Copiar endereço**.
  - A sala roda dentro do próprio jogo do host (compatível com o protocolo v3 via sentinela `CatalogDigest.PrivateRoomSentinel`, descoberta automática em LAN/Radmin e relógio de semáforos sincronizado), encerrando automaticamente ao voltar ao menu.
- **Sem lista estática de mods e sem LOD (`LocalModCatalog` / `LocalVisualProvider` / `VisualBlobCodec`):**
  - Host e amigos escolhem livremente **qualquer ônibus e pintura** da própria pasta de mods do jogo (exigindo apenas que ambos tenham o mesmo mapa instalado), incluindo opções do veículo e troca de ônibus no meio da partida sem fechar a sala.
  - O jogo captura automaticamente o ônibus real do jogador após o spawn (LOD0 completo já com a pintura escolhida aplicada, sem LOD1/LOD2), empacota em Brotli com verificação SHA-256 + cache local em disco (`p2p_visuais/`) e transfere sob demanda pelo próprio canal UDP confiável do LiteNetLib com controle de fila — permitindo ver o ônibus exato do amigo mesmo sem ter o mod instalado (incluindo mods `.c1`).
- **Controles de Host no painel de jogadores (`PlayersPanel`, `Ctrl+Alt+J`):** exibe o endereço da sala privada com botão **Copiar endereço**, status do visual P2P e opção de **Expulsar** jogador clicando no nome dele.

## mp-servidor 0.6.2 (2026-12-13)

Correção na detecção de semáforos e destravamento do tráfego AI no servidor (sem necessidade de atualizar o cliente):

- **Vínculo de semáforos por faixa (`MapTrafficLoader.BindSignalsToLanes`):** projeta cada gatilho `_trigger` diretamente sobre a faixa que ele intercepta (até 2,2 m perpendicular) e elimina conflitos entre vias transversais complementares (`path1` vs `path2` do mesmo cruzamento dentro de 18 m, mantendo apenas o gatilho mais próximo do eixo da faixa). Corrige o travamento permanente onde veículos paravam para sempre nos cruzamentos por enxergar simultaneamente o vermelho da via transversal.
- **Filtro de semáforos decorativos/piscantes (`MapTrafficLoader.ParseTrafficLight`):** obedece explicitamente às chaves `pathN_trigger` quando presentes (fallback `pathN_red`) e descarta sinais sem alternância real entre aberto e fechado (ex.: amarelo piscante).
- **Fila de semáforo e recuperação de deadlock (`TrafficSimulator`):** reduz o corredor lateral de detecção para evitar bloqueio por faixas paralelas, propaga estado de espera em fila atrás de veículos parados no vermelho (para a fila aguardar o ciclo inteiro sem sumir) e remove veículos travados por mais de 15 s fora de semáforo (ou 120 s no absoluto).

## PBSLoaderCommonMultiplayer 0.5.3 (2026-12-13)

Correção visual nos botões laterais do multiplayer e nos nicks:

- **Fontes e ícones no IL2CPP (`UiFonts` / `MultiplayerDock` / `PuppetNameplates`):** usa a icall nativa `UnityEngine.Font::Internal_CreateDynamicFont` (mesma técnica do `PBSLoaderCommonInterface`) com `DontDestroyOnLoad` + rebuild automático ao reexibir o dock, corrigindo os botões de **Trocar ônibus / pintura** e **Jogadores no servidor** que podiam ficar em branco após trocas de cena e passando a exibir os ícones reais de ônibus e globo da `Segoe Fluent Icons` / `Segoe MDL2 Assets`.

## mp-servidor 0.6.1 (2026-12-13)

Suporte a mapas pesados com tiles `.3ds` acima de 512 MB na importação automática de `.zip`:

- **Limites ampliados no `ModArchiveImporter`:** eleva o limite por arquivo único no `.zip` de 512 MB para **2 GB**, o total descomprimido por `.zip` de 4 GB para **16 GB** e o máximo de entradas para **100.000** (alinhado ao `ContentManifest`), permitindo importar mapas extensos com tiles `.3ds` de 550+ MB sem rejeitar o `.zip`.
- **Leitura de centróides em streaming (`ThreeDsReader.ReadObjectCentroids`):** amplia o limite de leitura em streaming (zero carga em RAM) de 256 MB para **2 GB** para extrair faixas de tráfego AI e semáforos também em tiles grandes.

## PBSLoaderCommonMultiplayer 0.5.2 (2026-12-13)

Atalhos rápidos em tela durante a partida multiplayer:

- **Dock lateral do multiplayer (`MultiplayerDock`):** dois botões discretos no meio da borda esquerda (no mesmo visual semi-opaco do chevron da carroceria na direita, com dica ao passar o mouse):
  - **Ônibus (`Trocar ônibus / pintura`):** abre em 1 clique a seleção de ônibus/pintura do servidor sem desconectar.
  - **Globo (`Jogadores no servidor`):** abre/fecha o painel de jogadores (`Ctrl+Alt+J`).
- **Menu Mods (`PainelMods`):** registra **Trocar ônibus / pintura** e **Jogadores no servidor** também em **Menu da viagem → Mods → Multiplayer**.

## PBSLoaderCommonMultiplayer 0.5.1 (2026-12-13)

Troca de veículo sem desconectar do servidor, higiene de memória em sessões longas e proteção anti-colisão em spawn e câmera livre (compatível com servidores `mp-servidor` já publicados):

- **Trocar ônibus / pintura sem sair do servidor (`PlayersPanel` / `ContentScreens` / `JoinFlow` / `GameRedirect`):**
  - Novo botão **Trocar ônibus / pintura** no painel de jogadores (`Ctrl+Alt+J`) abre a lista de veículos e pinturas do servidor por cima da partida (inclusive permitindo baixar outro ônibus na hora e ajustar câmbio/embreagem/cobrador) e recarrega o mapa com o novo ônibus preservando a linha atual e mantendo a conexão UDP viva.
- **Higiene completa de memória (`VisualLibrary` / `VisualSkinLibrary` / `VisualSignLibrary` / `PuppetAudioLibrary` / `ContentSession` / `TrafficPuppetManager`):**
  - Libera automaticamente texturas de pinturas 4K (`VisualSkinLibrary`), letreiros (`VisualSignLibrary`), malhas/texturas LOD0–LOD2 (`VisualLibrary`) e clipes de som (`PuppetAudioLibrary`) de veículos sem nenhum jogador ativo, limpa prévias da UI ao entrar/voltar para a partida, destrói clones/prefabs da cena anterior e roda `GC.Collect` + `Resources.UnloadUnusedAssets` na transição de cena — sem deixar lixo em RAM/VRAM após múltiplas trocas.
- **Proteção anti-colisão em spawn, respawn e câmera livre (`SpawnProtection` / `SpawnProtectionHooks` / `RemotePuppet` / `TrafficPuppetManager`):**
  - Intercepta em Prefix o reposicionamento pela câmera livre (`MouseOrbitCSHARP.ReposicionaOBusNoMeioDaTela`), troca de linha (`MepGridManager.PrepararColisoresPraReposicionarOBusao`) e mapa contínuo (`MoveOBusaoNoMapaContinuo`), desligando todos os colisores de outros jogadores e do tráfego AI **antes** do raycast e do movimento do ônibus (evitando tanto colisões quanto pousar sobre o teto de outro ônibus).
  - Detecta automaticamente spawn, troca de ônibus e saltos repentinos em coordenadas de mapa (tanto locais quanto de outros jogadores), mantendo proteção por pelo menos 5 s (local) / 4 s (remoto) e só religando os colisores quando houver folga real de 1,5 m livre de qualquer ônibus. Exibe indicador discreto `· sem colisão` no nick e no painel de jogadores enquanto ativo.

## PBSLoaderCommonMultiplayer 0.5.0 / mp-servidor 0.6.0 (2026-12-13)

Lista Pública de Servidores (MP8) integrada ao diretório oficial (`https://diretorio.pbs-loader.tech`, backend em [`Sebola3461/pbs-loader-diretorio`](https://github.com/Sebola3461/pbs-loader-diretorio)):

- **Contrato assinado em ECDSA P-256 (`DirectoryProtocol` / `DirectoryClient` / `ServerList`):**
  - Servidores assinam os anúncios (`POST /v1/announce`) e a remoção limpa (`DELETE /v1/announce`) usando a própria chave `identidade.key` (IEEE P1363 64 B, compatível bit a bit com o backend Node.js/Fastify), sem necessidade de contas ou chaves extras.
  - `ServerList.ApplyDirectory` adiciona a nova origem `ServerOrigin.Public`, remove servidores que saíram do ar, deduplica automaticamente contra Favoritos e Rede Local (tanto por endereço quanto por chave pública + porta) e dispara ping UDP direto para latência real e verificação de identidade.
- **Anúncio automático no servidor (`mp-servidor 0.6.0`, seção `[diretorio]` / `DirectoryAnnouncer`):**
  - Nova seção `[diretorio]` no `servidor.toml` (`publico = false`, `endereco_publico = ""`, `url = "https://diretorio.pbs-loader.tech"`).
  - Quando `publico = true`, envia heartbeat assinado a cada 45 s (com contagem real de jogadores, mapa, senha e hash do catálogo) e envia remoção assinada ao encerrar (`Ctrl+C`/`SIGTERM`). Falhas no diretório nunca derrubam a sala.
- **Lista Pública na tela de Servidores (`PBSLoaderCommonMultiplayer 0.5.0`, `ServerScreen` / `MultiplayerFlow`):**
  - Consulta assíncrona ao diretório ao abrir/atualizar a tela de Servidores (sem bloquear Favoritos ou Rede Local caso o diretório esteja fora do ar), com URL configurável em `MelonPreferences` (`UrlDiretorio`).
  - Novas abas de filtro na tela (`Todos`, `Públicos`, `Favoritos`, `LAN`) com contadores ao vivo, prévia imediata dos servidores públicos enquanto o ping UDP responde e botão **Salvar favorito** em 1 clique para qualquer servidor público ou LAN.

## PBSLoaderCommonMultiplayer 0.4.0 / mp-servidor 0.5.0 (2026-12-12)

Tráfego AI sincronizado pelo servidor (trilhos 1D leves) e correção definitiva dos semáforos:

- **Semáforos em sincronia real pelo relógio do servidor (`ServerClock` / `TrafficLightSync` / `TrafficLightClock`):** o servidor envia pulsos de 5 bytes com o relógio monotônico da sala (`ServerClock`, independente do relógio do Windows de cada PC) e o cliente deriva o seed do prefixo real das luzes controladas (`farol1`, `sem1`..) em vez da posição `(0,0,0)` do controlador do tile, corrigindo `MEPAI_TrafficLights2` fora de fase entre jogadores.
- **Tráfego AI leve simulado no servidor (`MapTrafficLoader` / `TrafficSimulator` / `TrafficBatch` / `TrafficPuppetManager`):**
  - O servidor lê automaticamente os caminhos de `aivehicles/*.txt` + centróides dos `.3ds` e gatilhos de `trafficlights/*.txt` do mapa, simulando carros, caminhões e ônibus AI em 1D ao redor dos jogadores (freando atrás de jogadores e parando nos mesmos semáforos vermelhos).
  - Envia lotes compactos de 17 bytes por veículo a 4 Hz só para os veículos no raio de cada jogador (`~1 KB/s` por jogador, configurável na seção `[trafego]` do `servidor.toml`).
  - No cliente, pausa o spawner aleatório nativo durante a partida e usa os próprios prefabs AI nativos do jogo (`MEPAI_VehicleSlots` / `MEPAI_BusesSlots`, zero download extra) com interpolação suave, giro de rodas e ajuste ao relevo.
- **Estabilidade (`LocalVehicleCapture`):** limita picos de velocidade derivados em trocas de origem flutuante para evitar expulsões falsas por `Flooding`.

## PBSLoaderCommonMultiplayer 0.3.2 (2026-12-12)

Correções de animação de portas e sons 3D dos outros jogadores (compatível com servidores já publicados):

- **Portas abrindo para fora (`PuppetDoors`):** inverte o sentido de giro das folhas (`-85°` na dianteira e `+85°` na traseira nas portas direitas, espelhado nas esquerdas), acompanhando a convenção `anim_rotate_1=-90 / anim_rotate_2=90` dos ônibus clássicos.
- **Sons reais do motor, buzina e prioridade FMOD (`ClassicBusSounds` / `PuppetAudio` / `LocalVehicleCapture`):**
  - Sincroniza o sinal da buzina (`VehicleExtras.Horn`, compatível na rede sem atualizar o servidor) e reproduz buzina contínua em 3D enquanto o outro jogador buzinar.
  - Carrega automaticamente os áudios reais do mod (`sounds1`: motor externo em marcha lenta + aceleração, `[horn]`, `[rightDoor1Open]`, `[parkingBrakeOn]`) quando o ônibus está presente no disco, com fallback procedural mais audível (motor diesel em 85 Hz + harmônicos e buzina pneumática dupla 349/440 Hz).
  - Define prioridade alta (`20..40`) e o `AudioMixerGroup` do jogo nas fontes 3D para que as ~40 camadas de som do ônibus local não silenciem os veículos remotos no limite de vozes do Unity.

## PBSLoaderCommonMultiplayer 0.3.1 / mp-servidor 0.4.1 (2026-12-12)

Correção para mapas e ônibus com nomes longos ou texturas acima do limite `MAX_PATH` do Windows:

- **Pasta de download compacta (`ContentRoots.ItemRoot`):** nomes de mapas/ônibus acima de 20 caracteres são compactados com hash curto na pasta `conteudo/` do cliente, liberando espaço extra para suportar pastas de mapa + texturas de 64+ caracteres sem estourar o limite de 259 caracteres do Windows.
- **Ignora arquivos internos longos sem abortar (`ContentPaths` / `FetchPlanner` / `ContentInstaller` / `ManifestBuilder` / `ModArchiveImporter`):** no cliente, qualquer arquivo interno cujo caminho absoluto ainda passe de 259 caracteres é ignorado com aviso no log em vez de falhar o download do mapa inteiro; no servidor, `ManifestBuilder` e `ModArchiveImporter` pulam arquivos aninhados acima do limite portátil (`140` chars relativos) avisando no console.

## mp-servidor 0.4.0 (2026-12-12)

Fluxo automático de mods por `.zip` e exportação visual sem precisar do jogo:

- **Importação automática de `.zip` (`ModArchiveImporter`):** basta soltar os arquivos `.zip` dos mods de mapa em `pasta_mapas` e de ônibus em `pasta_onibus`. Remove automaticamente pasta embrulho ao redor do `.ini`/`.map.txt`, pula arquivos já extraídos via `.zips-importados.json`, reextrai se o `.zip` mudar e aplica proteções contra Zip Slip, extensões bloqueadas e bombas de descompressão.
- **Exportação visual direta do `.3ds` sem Unity/GPU (`ThreeDsReader` / `DxtEncoder` / `HeadlessBusExporter`):** gera automaticamente o pacote visual (`pacote.json`, `.pbsmesh`, `.pbstex` DXT1/DXT5 com mips completos) e os três níveis **LOD0 / LOD1 / LOD2** direto dos arquivos `.3ds` e texturas dos ônibus clássicos — sem precisar abrir o Proton Bus Simulator. Filtra peças auxiliares ocultas (colisores, pontos de passageiros, camadas de chuva, quadros extras de limpador e estados `_on_` desligados), preserva seções articuladas/biarticuladas e texturas de luzes (`[specialTextures]`), e pula com aviso claro modelos protegidos (`.c1`/`.c2`).
- **Configuração zero e atualização em tempo real (`ServerConfig` / `ContentPreparer` / `Program`):** nova opção `conteudo.auto_preparar = true` (padrão no `servidor.exemplo.toml`) permite deixar `mapa.nome = ""` e `conteudo.onibus = []` (ou `["*"]`), prepara automaticamente ao subir o servidor e monitora novos `.zip` a cada 10 segundos para preparar e atualizar o `catalogo.json` sem derrubar a sala.

## PBSLoaderCommonMultiplayer 0.3.0 (2026-12-12)

Seis recursos de realismo e sincronia nos ônibus remotos e no mapa (compatíveis com servidores já publicados, sem precisar reexportar):

- **Rodas girando e esterçando (`PuppetWheels` / `ClassicBusParts`):** agrupa as peças de cada roda (`_wheel_fl_`, `_wheel_fr_`, `_wheel_rl_`, `_wheel_rr_`, `_wheel_rl2_`..) no centro geométrico do pneu, gira conforme a velocidade real de cada seção e esterça o eixo dianteiro acompanhando o volante do jogador remoto.
- **Suspensão animada (`PuppetWheels`):** faz sondagem do terreno abaixo de cada roda (ignorando os próprios colisores) para manter pneus e braços de suspensão (`_wheel_suspension_*`) acompanhando lombadas, rampas e a inclinação da carroceria.
- **Animação das portas (`PuppetDoors` / `ClassicBusParts`):** agrupa cada folha de porta (`_rdoor_1x1_`, `_ldoor_2x2_`..) na dobradiça externa e anima abertura/fechamento suave para dentro conforme a máscara `DoorsOpenMask` (preservando pinturas nas folhas das portas).
- **Letreiros / itinerários dos outros jogadores (`LocalSignReader` / `VisualSignLibrary` / `SessionClient` / `RemotePuppet`):** anuncia automaticamente a linha/itinerário ativo do jogador (incluindo trocas durante a viagem) via `SetSign` e renderiza nos displays dos fantoches (`_display_front_`, `_scroll_panel*`, `_display_back_`, `_plate_side_`, `Letreiros`) os PNGs reais da pasta `dest/<linha>/` do mapa instalado, alternando quadros `1.png → 2.png → 3.png` em material emissivo.
- **Sons 3D dos outros jogadores (`PuppetAudio` / `PuppetAudioLibrary`):** áudio espacial 3D para motor diesel (com simulação de marchas conforme a velocidade), chiado pneumático ao abrir/fechar portas ou mexer no freio de estacionamento e bip de ré, com atenuação dentro da cabine e controle de volume em preferências (`VolumeOutrosJogadores`).
- **Semáforos do mapa sincronizados (`TrafficLightClock` / `TrafficLightSync`):** sincroniza os controladores `MEPAI_TrafficLights2`, `MEPAI_TrafficLights` e `MEPAI_TrafficLightsV3_4fases` (incluindo tiles carregados sob demanda e origem flutuante) usando relógio UTC + seed determinístico da posição de mapa de cada cruzamento.

## PBSLoaderCommonMultiplayer 0.2.2 (2026-12-12)

Correções de articulação (sanfona) e luzes/setas nos fantoches remotos (compatíveis com servidores já publicados, sem precisar reexportar):

- **Sanfona articulada e biarticulada em tempo real (`ClassicBusParts` / `PuppetAssets` / `RemotePuppet`):** peças marcadas com `_articulation1_` (entre seções 0 e 1) e `_articulation2_` (entre seções 1 e 2), incluindo o anel central (`middle`), agora viram `SkinnedMeshRenderer` de 2 ossos presos às seções adjacentes do fantoche, com pesos suaves ao longo do eixo Z (e 50%/50% no miolo). A sanfona acompanha a curva suavemente sem ficar travada reta nem abrir fresta com o reboque. `VisualLodBuilder` também passa a preservar grupos de sanfona separados no LOD2.
- **Setas, freio, ré, faróis e luzes internas (`PuppetAssets` / `RemotePuppet`):** corrige as luzes que não acendiam nos mods clássicos cujo shader é `Piglet/MetallicRoughnessOpaque` (que ignorava `_MainTex` via `MaterialPropertyBlock`). Cada material com textura acesa agora ganha uma variante emissiva compartilhada (`Unlit/Texture` com fallback) trocada instantaneamente quando cada luz ou seta liga/desliga, brilhando de dia e de noite.

## PBSLoaderCommonMultiplayer 0.2.1 (2026-12-12)

Correções visuais nos fantoches remotos (compatíveis com servidores já publicados, sem exigir reexportação):

- **Pintura (skin) dos outros jogadores (`VisualSkinLibrary` / `VehicleSkin` / `RemotePuppet`):** aplica automaticamente nos fantoches remotos as texturas da pintura escolhida por cada jogador (`skin001`..`skin010`), lendo da pasta local quando o ônibus já está instalado ou baixando sob demanda só o `.txt` e as imagens da skin a partir do manifesto do servidor (com validação de hash, tamanho e dimensões). Cada jogador exibe sua própria pintura via `MaterialPropertyBlock`, preservando luzes e sem duplicar materiais/malhas.
- **Filtro de vidro molhado e limpadores duplicados (`ClassicBusParts`):** oculta nos fantoches camadas de chuva (`windows_wet`, `_wet_window_`, `_windows_wetorclear1_`/`2_`, `_ztwn`, `_ztwc`) e quadros excedentes de animação dos limpadores (`_wipers1_`/`_wipers2_`/`_awip` acima do quadro de repouso, preservando botões de painel como `_btwipers*` e `mwiper`). O filtro roda tanto em tempo real no cliente quanto na exportação (`BusCapture`) e na geração de LOD1/LOD2 (`VisualLodBuilder`, que também preserva os slots `_skinNNN_` ao mesclar LOD2).
- **Prévia de pinturas em pastas customizadas (`ContentSession`):** a tela de seleção de pintura agora respeita `[folders] skins=` do `.ini` (ex.: `Pinturas`, `textures/skins`).
- **Desligamento do servidor (`GameSession`):** evita exceção `ObjectDisposedException` se uma consulta de lista chegar durante o encerramento do servidor.

## PBSLoaderCommonMultiplayer 0.2.0 (2026-12-12)

Novidades de jogabilidade e qualidade de vida (requer `PBSLoaderCommonInterface 0.11.0`):

- **Opções do veículo no multiplayer:** a tela **Escolha o ônibus** agora inclui seletor direto de câmbio (**Automático / Manual**) e chaves para **Pedal de embreagem**, **Iniciar com motor ligado**, **Freio de estacionamento**, **Exibir cobrador** e **Placas personalizadas**.
- **Nicks sobre os veículos (`PuppetNameplates`):** exibe o nome de cada jogador remoto acima do teto do ônibus (com barra na cor do jogador e distância acima de 30 m), acompanhando automaticamente qualquer câmera ativa e esmaecendo suavemente à distância.
- **Jogadores no mapa / radar GPS (`PuppetMapMarker`):** cada jogador remoto aparece como uma seta direcional colorida na camada exclusiva do GPS, visível no radar/minimapa sem interferir na câmera 3D.
- **Convite de suporte no menu principal (`CommunityPrompt`):** popup discreto exibido aleatoriamente no menu principal para o servidor oficial de suporte no Discord, com opção persistida **"Não mostrar novamente"**.

## PBSLoaderCommonInterface 0.11.0 (2026-12-12)

- **`Telas.Aviso(...)`:** janela modal informativa com ação principal, botão de fechar agora e opção opcional de não mostrar novamente.
- **`Telas.AlgumaAberta`:** propriedade pública indicando se há uma tela cheia ou modal aberto.

## PBSLoaderCommonMultiplayer 0.1.1 (2026-12-11)

Correções encontradas no primeiro teste real entre dois jogadores:

- **Fluxo de telas e seleção de pintura (skin):** unifica o fluxo em 4 etapas sem repetir a lista de ônibus (`01 Servidor → 02 Veículo → 03 Pintura → 04 Linha`), adiciona a tela **Escolha a pintura** com prévia local da skin e passa a pintura selecionada para `skinDoMod` e para o anúncio na rede.
- **Shaders e texturas nos fantoches remotos (`PuppetAssets` / `Hologram`):**
  - Corrige falha `ArgumentNullException: Parameter name: shader` que impedia os três níveis de LOD de montarem após voltar ao menu e entrar numa segunda partida (cache estático guardava shaders descarregados pelo Unity).
  - Adiciona suporte aos shaders `Piglet/MetallicRoughnessOpaque`, `Piglet/MetallicRoughnessBlend`, `Piglet/MetallicRoughnessMask`, `Glass Reflective` e `Mobile/Particles/Additive`, além de fallback automático de `_baseColorTexture` → `_MainTex` e `_baseColorFactor` → `_Color`.
- **Exportação visual em lote (`VisualExportRun`):** deixa de destruir texturas em cache do `BetterLoading` entre variantes da mesma pasta, evitando que a segunda variante do mesmo ônibus (ex.: `SUL`, `Letreiro Original`) fosse exportada sem texturas.

## PBSLoaderCommonMultiplayer 0.1.0 (2026-12-11)

Primeira versão pública (v1) do **Multiplayer** dedicado para o Proton Bus Simulator (versão 307 + MelonLoader 0.7.3):

- **Fluxo completo no menu principal (`Multiplayer`):**
  - **Servidores:** favoritos, descoberta na rede local (com deduplicação de interfaces), modal para adicionar endereço com validação ao digitar, cartão central de resumo (situação, jogadores, ping, acesso e identidade TOFU) e gerenciamento de favoritos e nome do jogador.
  - **Conteúdo do servidor e escolha do ônibus:** download isolado em `UserData` (sem alterar os mods do jogador), reaproveitamento de arquivos locais, conferência por SHA-256, progresso com cancelar/retomar, confirmação acima de 100 MB, prévia de imagem dos ônibus e entrada direta na tela de linha.
- **Sincronização em tempo real e fantoches com LOD progressivo:**
  - Sincronização de posições (incluindo articulados/biarticulados e origem flutuante do jogo), direção, portas, luzes e lotação.
  - Troca progressiva sem piscar (`Holograma → LOD2 → LOD1 → LOD0 + passageiros genéricos → Oculto`) com orçamento por quadro, cache visual LRU (`CacheVisualMB`, `MaximoLod0`) e painel de jogadores (`Ctrl+Alt+J`).
- **Segurança (Protocolo v3 + TOFU):** identidade criptográfica do servidor em ECDSA P-256 assinando consultas e entradas, com alerta e confirmação explícita em caso de troca de chave.
- **Servidor dedicado (`mp-servidor`):** incluso como pacote `mp-servidor-0.1.0.zip` com `preparar`, HTTP estático (ou CDN via `url_base`), redução automática de taxa em multidões (10 Hz acima de 12 jogadores próximos) e guia `LEIA-ME.md`.

## PBSLoaderCommonInterface 0.10.0 (2026-12-11)

Extensões aditivas na API de telas cheias para o redesign de UI/UX do multiplayer:

- **`Telas.PedirTexto(...)` e `Telas.FecharModal()`:** janela modal com campo de texto focado automaticamente, ícone opcional, validação ao digitar, botão de confirmar desabilitado enquanto inválido e suporte a `Enter`/`Esc`.
- **`ResumoCentral` e `TelaCheia.Resumo(...)`:** cartão estruturado no centro do visor (trilha, título, subtítulo, indicadores e faixa de destaque/alerta) exibido quando não há imagem de prévia.
- **`TelaCheia.AcaoDaLista(...)` e `Icones`:** barra horizontal de botões com ícones e destaque primário/secundário abaixo da lista.

## PBSLoaderCommonUtils 2.2.1 (2026-12-11)

- **`Sdk.Fase`:** o menu principal (cena `cenaCARREGA0`) passa a dar `Menu`. Antes ele dava `Carregando`, e `FaseMudou(Menu)` nunca disparava no jogo 307.

## PBSLoaderCommonInterface 0.9.0 (2026-12-11)

API nova para mods com fluxo próprio de telas (usada pelo multiplayer):

- **`Menu.AcaoPrincipal` / `Menu.Remover`:** ação numerada na coluna "Jogar" do menu principal, depois das três do jogo e no mesmo estilo.
- **`Telas.Criar` → `TelaCheia`:** tela cheia no visual das telas de seleção, sem depender de cena do jogo. Tem cabeçalho com etapas; lista com busca, setas, Enter e Esc, e estados de carregando, erro (com "Tentar de novo") e vazio; prévia de imagem ajustada sem distorcer; coluna de detalhes montada com os itens do `Painel`; ação principal com rótulo e habilitação dinâmicos; status no rodapé.
- **`Telas.Confirmar`:** janela de confirmação (Enter confirma, Esc cancela).
- **`Telas.NaThreadPrincipal`:** fila para rodar uma ação na thread principal a partir de qualquer thread.
- **`Selecao.FluxoDaLinha` / `EncerrarFluxoDaLinha`:** outro mod troca o "Iniciar viagem" e o "Voltar" da tela de linha e responde se o jogo segue (`true`) ou fica (`false`). Até a resposta, o botão fica desabilitado.
- Uma tecla Enter ou Esc que abre ou fecha uma tela cheia ou confirmação não chega também à tela de seleção do jogo por baixo.
- Botão principal desabilitado agora aparece apagado (antes só o texto ficava mais claro).
- O teste da API (`--pbsloadercommoninterface-teste-sdk`) cobre as peças novas.

## PBSLoaderCommonExtra 0.1.3 (2026-12-03)

- **Luzes reais (`[[luz]]`) e add-on do Blender (`extra_onibus` 0.1.3):** modera o halo e o feixe aditivos de `Extra/VolumetricLight` para evitar clarão excessivo dentro do salão/cabine e reduz os padrões iniciais no Blender (`luz_intensidade = 1.0`, `luz_atmosfera = 0.65`, com calibração automática em `0.65 / 4 m` para luzes pontuais e predefinições internas/de porta).

## PBSLoaderCommonInterface 0.8.1 (2026-12-03)

- **Opções avançadas do veículo (`TelaOnibus`):** corrige o layout da lista rolável dentro da janela (que ficava presa em `100×100` px por faltar grupo de layout em `AreaScroll`), ajusta a altura da janela dinamicamente para os itens visíveis, oculta cabeçalhos de seções sem itens ativos (como `Depuração` fora do modo desenvolvedor) e fecha a janela ao clicar fora dela.

## PBSLoaderCommonExtra 0.1.2 (2026-12-03)

- **Área de passageiros em pé (`[[area_em_pe]]`):** novo papel **Área de passageiros (em pé)** no plugin do Blender (`extra_onibus` 0.1.2) e suporte completo no conversor/runtime para distribuir lugares em pé sobre os triângulos de uma malha 3D lisa (respeitando espaçamento, altura de piso, `antes_da_catraca` e reboques em articulados), ocultando a malha no jogo.

## PBSLoaderCommonExtra 0.1.1 (2026-12-03)

Correções na sincronização dos botões e seletores do painel 3D:

- **Sincronização bidirecional entre UI, teclado e painel 3D:** botões `alternar` e `giratorio` agora acompanham alterações feitas pela interface do jogo (`TelaAltCarroceria`) ou atalhos de teclado mesmo quando também possuem `estado` associado, atualizando corretamente a trava interna e o `StateRegistry`.
- **Botões giratórios com ações liga/desliga (`farol_baixo`, etc.):** passaram a sincronizar com o estado real do ônibus e respeitam o estado alvo por posição sem alternar indevidamente entre estágios ligados.
- **Seletor giratório de farol (`seletor_farol`):** passa a ler o estado ao vivo do jogo, garante farol baixo aceso ao selecionar farol alto diretamente, aplica clamp ao número de posições e evita que a leitura do frame anterior desfaça o clique no mesmo frame.

## PBSLoaderCommonInterface 0.8.0 (2026-12-02)

Grande revisão de fluxo, clareza e usabilidade em toda a interface dos menus e da partida:

- **Seleção de veículo, pintura, mapa, linha e carga:**
  - Nomes limpos (sem prefixos `MOD ` nem sufixos `.extra.ini`, `.map.txt`, `.ini` ou `.txt`), lendo nome real, autor, versão, chassi, massa, portas, comandos do painel e contagem de pinturas diretamente de `pacote.toml` (Fase Extra) e `.ini`.
  - Remoção das métricas genéricas (`Origem` / `Formato`), exibindo selo de categoria (`FASE EXTRA`, `MOD CLÁSSICO`, `PADRÃO`) e dados reais do item, além de ficha central dedicada para pacotes Fase Extra (`.glb`) sem prévia 3D `.3ds`.
  - Chips de filtro por categoria (`Todos`, `Extra`, `Mods`, `Padrão`), botão limpar na busca (`×`), navegação por teclado (`↑`/`↓`, `PageUp`/`PageDown`, `Enter`, `Esc`), duplo clique para avançar e ações da lista rotuladas (`Atualizar`, `Instalar`, `Otimizar`, `Remover`).
  - Seletor direto de transmissão (`Automático` / `Manual`), pedal de embreagem, motor ligado na partida e freio de estacionamento na seleção de ônibus, com modais de opções agrupados e explicados em português simples.
- **Configurações e menu principal (`TelaOpcoes`, `TelaMenu`):**
  - Perfis e opções exclusivos de celular ocultados no PC, descrições explicativas adicionadas aos ajustes técnicos (`XFrame`, `Radiant GI`, `GC`, shaders, física, assistências), correção de corte no cabeçalho `CONFIGURAÇÕES` e agrupamento em `Condições da viagem` com fechamento por `Esc`.
- **Dentro da partida (`F4`, Clima, Sidebars, Radar/GPS e Espelhos):**
  - **Radar / GPS e espelhos virtuais estilizados (`HudRadar`):** quadros alinhados que desviam automaticamente das sidebars esquerda/direita e respeitam o atalho `Ctrl+Alt+F2`.
  - **Menu rápido `F4` (`TelaMaisOpcoes`):** reorganizado em duas colunas com controles de HUD (`Radar / GPS`, `FPS`, `Info`), sliders de áudio/FOV, velocidade do tempo (`×2`, `×5`, céu) e grade de atalhos dos sub-painéis.
  - **Hora e clima (`TelaClima`):** traduzido e reorganizado em dois cartões (`Horário e ciclo do dia` e `Condições climáticas e nuvens`).
  - **Sub-painéis dedicados e explicados:** `TelaEspelhos`, `TelaLuzDia`, `TelaEfeitos` e `TelaTerreno`, além de suporte global a `Esc` para fechar painéis modais.
  - **Sidebar esquerda (`TelaAlt`):** nova faixa de acesso rápido no topo (`Clima`, `Menu F4`, `Radar`, `Painel HUD`) e `Neblina` reorganizada em `Ambiente e interface`.

## Instalador 0.3.0 (2026-12-02)

- **Novo visual escuro (tema moderno):** cabeçalho unificado com chips de status do jogo e do MelonLoader, tabela customizada de alto contraste, cartão de detalhes do mod selecionado, barra de rodapé fixa com contagem de ações pendentes no botão **Aplicar** e botão **▶ Jogar** em destaque.
- **Busca e filtros rápidos:** campo de busca instantânea e filtros por abas (**Todos**, **Instalados**, **Atualizações** e **Comunidade**) com contadores em tempo real, mantendo as marcações ao filtrar.
- **Novo sistema de avisos de atualização:**
  - Banner dedicado no topo quando há nova versão do **PBSLoader**, com ação direta **Atualizar launcher** e opção **Mais tarde** (que mantém um atalho discreto no cabeçalho).
  - Banner dedicado quando há atualizações de mods marcados ou do MelonLoader, com botão **Atualizar tudo** em 1 clique.
  - Banner de alerta contextual quando a pasta do jogo não é encontrada ou a versão do jogo é desconhecida.
- **Log recolhível:** fica oculto por padrão (acessível em **▸ Log**) com resumo em tempo real no rodapé, e abre automaticamente se ocorrer algum erro.
- **Catálogo oficial:** inclui o **PBSLoaderCommonExtra** (Fase Extra de ônibus) como mod oficial padrão do catálogo.

## PBSLoaderCommonExtra 0.1.0 (2026-12-02)

Primeira versão pública da **Fase Extra** de ônibus para Proton Bus Simulator (versão 307 + MelonLoader 0.7.3).

- **Pacote de ônibus Extra (`pacote.toml` + `modelo.glb`):** carregamento direto de ônibus feitos no Blender com geração automática de casca (`.extra.ini`, `rodas.txt`, portas, bancos, câmeras, espelhos e materiais PBR).
- **7 tipos de chassi suportados:**
  - `rigido` (4x2), `trucado` (6x2, com opção `direcional` no último eixo), `trucado_frontal` (6x2 com 2 eixos dianteiros esterçantes no VPP, estilo VW 26.280), `trucado_duplo` (8x2 com opção `direcional`), `articulado` (6x2 empurrador ou puxador), `superarticulado` (8x2 `articulated_pusher_double` com 2 eixos no reboque) e `biarticulado` (8x2 puxador).
- **Física customizada (`fisica.toml`):** curva de torque do motor, câmbio automático (com conversor de torque, kickdown e histerese) ou manual, retarder multi-nível, diferencial, freios, suspensão a ar (com nivelamento, ajoelhar e elevar) ou mola, amortecimento e limite da articulação, arrefecimento, sistema elétrico (12 V / 24 V) e combustível.
- **Painel interativo e animações:** botões clicáveis em qualquer câmera (alternar, pressionar, pulso e chaves giratórias multi-posição com curso e giro), ponteiros e peças animadas por expressões (`jogo.*`, `ar.*`, `motor.*`, `eletrica.*`, `combustivel.*`, `clima.*` e estados/parâmetros próprios), clipes do Blender, portas giratórias/deslizantes/clipe e estado persistido entre sessões.
- **Telas Lua, monitores ao vivo e luzes reais:** telas desenhadas por scripts Lua (MoonSharp), monitores de câmera ao vivo (ré, portas, salão) com espelhamento horizontal, luzes reais (ponto e spot) com feixe volumétrico configurável e shader de chuva/vidro/pintura com suporte a skins (`.png`/`.dds`).
- **Som FMOD e som clássico:** suporte a bancos do FMOD Studio 2.04 (inclusive projetos no padrão SCS com `GUIDs.txt` / `.bank.guids`) e som clássico (`sounds1.txt` ou padrão do jogo).
- **Plugin oficial do Blender (`extra_onibus` 0.1.0):** disponível como extensão para Blender 4.2+ e add-on para Blender 4.1, com verificação integrada via `extra.exe` e exportação direta para `mods/buses`.

## PBSLoaderCommonInterface 0.7.2 (2026-12-02)

- Opção "Continuar rodando fora de foco" (`RodarForaDeFoco`, ligada por padrão): o jogo não pausa ao trocar de janela
  com Alt+Tab. Teclado e volante só respondem com o jogo em foco.

## PBSLoaderCommonUtils 2.2.0 (2026-12-02)

- `Sdk.Atende(instalada, minima)`: compara versões ("2", "2.1", "2.1.3") sem mostrar aviso. `Sdk.Requer` e o
  carregador de scripts de conteúdo passam a usá-la; um `sdkMinimo` ilegível num pacote de script agora conta como
  não atendido.
- Corrige o volante desenhado parado quando um mod dirige por `Conducao.Direcao`: as rodas esterçavam e o volante não.
- `Midia.Carregar.Modelo(caminho, pronto)`: abre `.glb`/`.gltf` pelo Piglet do jogo (o mesmo das peças `part{N}_gltf` e dos tiles), em vários quadros, com callback. Também aceita `.3ds`/`.c1`.
- `Ganchos.ModeloGlbPedido`: troca o arquivo glTF que o jogo vai abrir.
- `Ganchos.ModeloGlbCarregou`: o modelo glTF importado e o caminho, antes de o jogo usá-lo.
- Script de conteúdo: `Modelo(relativo, pronto)`.
- Ajustes na simulação de ar comprimido (`Simulacao.Ar`) para compatibilidade com a Fase Extra.

## PBSLoaderCommonInterface 0.7.1 (2026-11-10)

- Corrige os painéis de mod abrindo só com o título desde a 0.6.1: o corpo com rolagem ficava com altura zero.
- Uma atualização por quadro que falha agora deixa um aviso no log em vez de parar sem registro.

## PBSLoaderCommonInterface 0.7.0 (2026-11-10)

- `Painel.Abas(ativa, escolher, rotulos...)`: abas numa fileira, com a ativa destacada. Os rótulos são lidos a cada quadro e podem levar contadores ("Tráfego 18 •").
- `Painel.SecaoRecolhivel(titulo, aberta, mudar)`: título de seção que abre e fecha com um clique. Os itens dela vão num `Se` com a mesma condição.

## PBSLoaderCommonInterface 0.6.1 (2026-11-10)

- O corpo do painel rola quando o conteúdo passa do pé da tela. O cabeçalho fica fixo.

## PBSLoaderCommonInterface 0.6.0 (2026-11-09)

- `Painel.Botoes(("Salvar", salvar), ("Desfazer", desfazer))`: uma fileira de botões de mesma largura numa linha só, para a barra de ações de uma ferramenta.
- `Painel.Busca(dica, mudar)`: campo que avisa a cada letra, para filtrar uma lista enquanto se digita.
- `Lista(..., compacta: true)`: linhas de 40 px para listas longas.

## PBSLoaderCommonInterface 0.5.1 (2026-11-09)

- `Painel.Direita`: o painel abre no canto superior direito, abaixo dos cartões de HUD. Dá para usar uma janela de ferramenta e um inspetor lado a lado.

## PBSLoaderCommonInterface 0.5.0 (2026-11-09)

- Painéis de mod ganham `Campo` e `CampoNumero`. O valor só é aplicado ao confirmar com Enter ou ao clicar fora, e só quando mudou. Um número inválido ou fora da faixa não é aplicado: a mensagem aparece junto do campo.
- `Lista<T>`: lista rolável relida a cada 0,1 s, com destaque da linha selecionada, segunda linha de detalhe e um aviso quando está vazia. As linhas entram e saem sem remontar o painel.
- `Se(condição)` e `FimSe()` mostram um bloco de itens só enquanto a condição for verdadeira, para montar inspetores que acompanham a seleção.
- Mudar o título do painel com ele aberto já aparece na janela.

## Instalador 0.2.2 (2026-11-01)

- Mods obrigatórios instalam junto ao loader mesmo quando o autor só publicou pré-lançamento: a base do sistema não pode ficar de fora por causa do flag de release.

## Instalador 0.2.1 (2026-10-31)

- Uma instância só: abrir de novo (inclusive pelo link do site) encaminha o pedido para a janela que já está aberta, em vez de abrir outra brigando por consultas do GitHub e pelos arquivos do jogo.
- O link `pbsloader://mod/<id>` não atrapalha mais a detecção do jogo: a URL não é mais tratada como pasta do jogo.

## Instalador 0.2.0 (2026-10-31)

- Lê também o catálogo da comunidade (`pbs-loader-catalogo`, publicado no GitHub Pages). Entram todos os tipos: plugin como `.dll` pelo GitHub; ônibus, mapa e outros como `.zip` — release do GitHub ou origem externa por https. `PBSU_CATALOGO_COMUNIDADE` troca a fonte para testes.
- Um mod da comunidade nunca é obrigatório nem vem marcado, não pode usar o id nem o nome de arquivo de outro mod, e sai da lista se faltar alguma dependência.
- Antes de instalar pela primeira vez um mod da comunidade de autor não confiável, a confirmação avisa que ninguém revisou o mod.
- Mod da comunidade de release do GitHub sem SHA-256 não é baixado. Origem externa não publica SHA-256: o hash calculado na primeira instalação passa a ser a referência, e o instalador avisa se o arquivo mudar fora dele.
- Registra o protocolo `pbsloader://` (HKCU, sem administração) a cada abertura: o link `pbsloader://mod/<id>` do site abre o instalador com o mod — e as dependências — marcado.
- Sem rede para o catálogo base, não tenta baixar o da comunidade.

## Instalador 0.1.0 (2026-10-30)

Primeira versão de teste.

- Instala o MelonLoader 0.7.3 a partir do release oficial e confere o SHA-256 do zip.
- Instala e atualiza a PBSLoaderCommonUtils, a PBSLoaderCommonInterface e os mods do catálogo a partir dos releases no GitHub. O SHA-256 de cada arquivo é conferido com o que o GitHub publica.
- Desinstala só o que ele mesmo instalou. A lista fica em `UserData/pbsu-loader/instalado.json`, e um arquivo trocado à mão aparece como _Diferente do release_.
- A opção _Incluir versões de teste_ mostra os pré-lançamentos dos mods.
- Roda sem janela com `PbsuLoader.exe --silencioso ["pasta do jogo"] [--beta] [--dev]`, com log em `UserData/pbsu-loader/instalador.log`.
- O modo desenvolvedor usa os builds dos seus repositórios no lugar dos releases.
- Grava os hashes dos scripts de ônibus e mapa revisados pela comunidade (`scriptsConfiaveis` do catálogo) em `%LOCALAPPDATA%\PBSLoaderCommonUtils\confiaveis.txt`, fora da pasta do jogo.
- Os caminhos lidos do `instalado.json` e os nomes de arquivo do catálogo precisam ficar dentro da pasta do jogo; o que sair dela é ignorado.

O `PbsuLoader.exe` não tem assinatura digital, então o SmartScreen pode avisar na primeira vez. Ainda não foram testados numa instalação real a autoatualização do instalador e a detecção do jogo pela Steam.

## PBSLoaderCommonUtils 2.0.0 (2026-10-30)

Primeira versão publicada. Testada no jogo versão 307 com o MelonLoader 0.7.3.

- SDK dos mods, com uma área por namespace: `Veiculos`, `Mapas`, `Linhas`, `Mundo`, `Partida`, `Midia`, `Simulacao`, `Entrada`, `Interface` e `Conteudo`.
- Leitura do veículo do jogador (motor, câmbio, pedais, luzes, portas, rodas, espelhos e suspensão), do mapa e das paradas, da linha e dos passageiros, da hora, do clima e do tráfego, com os semáforos.
- `Comandos` aciona a carroceria pelos mesmos métodos dos botões do jogo, e `Conducao` deixa um mod dirigir.
- Ganchos no jogo sem patch Harmony próprio: `DepoisDaFisica`, `AntesDosFreios`, `DepoisDaRodaVisual`, `DepoisDoSomDoMotor` e `PortaPedida`.
- `Dados` troca valores entre mods na memória, e `Salvos` guarda dados entre sessões, por mod, ônibus ou mapa.
- `Opcoes` lê e grava as opções do jogo, e `ControlesDoJogo` lê os controles com o mapeamento do jogador.
- Scripts de conteúdo: um ônibus ou mapa pode trazer uma DLL própria, que só roda com a permissão do jogador, gravada por SHA-256.
- Numa versão do jogo que não foi testada, o SDK entra em modo seguro: continua lendo o jogo, mas não escreve nele.
- Simulação de ar comprimido com compressor, governador e purga, freio a ar e freio de molas. Abaixo de 4 bar as portas não abrem.
- Atalhos de teclado com detecção de conflito, um dono só para o cursor e suspensão do teclado do jogo enquanto um painel precisa das teclas.
- O release traz o `PBSLoaderCommonUtils.api.json`, de onde sai a referência da API no site da documentação.

Esta biblioteca se chamava ProtonComum nas versões internas. Se ainda houver um `ProtonComum.dll` na pasta `Mods`, apague: com os dois, os patches rodam em dobro.

## PBSLoaderCommonInterface 0.4.0 (2026-10-30)

Primeira versão publicada.

- Menus, telas de seleção e formulários redesenhados. Cada botão continua chamando o original do jogo, e Ctrl+Alt+F2 volta para a interface original.
- Prévia 3D do ônibus nas telas de veículo e de pintura, já com a pintura aplicada.
- Menu lateral na partida, aberto com a tecla crase.
- Menu **Mods** com as opções de todos os mods, a página **Atalhos**, onde dá para trocar as teclas, e a página **Scripts de ônibus e mapa**.
- Painel de condução no canto inferior direito: velocidade, marcha, rotação e as luzes do painel.
- Painel da carroceria na borda direita, só com o que o ônibus tem: luzes, portas, suspensão, ar-condicionado, retarder, janelas e limpadores.
- Avisos e falhas do veículo na tela.
- Para outros mods: `PainelMods`, `Paineis` e `Hud`.
- O release traz o `PBSLoaderCommonInterface.api.json` para a referência da API.
