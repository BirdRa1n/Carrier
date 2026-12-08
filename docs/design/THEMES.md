# Temas do app Windows

As propostas visuais estão no canvas
[Carrier — Propostas de design](https://claude.ai/artifact/DLbeSNyJvjiRkwxd5PiK7q):

- **A · Fluent nativo** (padrão)
- **B · Rádio**
- **C · Mesh visível**
- **Configurações**: a tela de troca de tema, em modo escuro
- **Contatos**: meu código, adicionar contato e números de segurança (Fluent, com ajuste claro/escuro)
- **Fotos**: balões de foto, progresso do envio e do recebimento e o diálogo de custo (Fluent, com
  ajustes de claro/escuro, enviando e diálogo)
- **Conversas · estados**: sem dispositivo, legendas de entrega, verificação da chave e telas
  vazias (Fluent, com ajustes de claro/escuro, estado, verificado e diálogo)

## Regras

1. **O padrão é o Fluent.** Na primeira execução, o app usa Fluent no modo "Sistema".
2. Em **Configurações › Aparência**, a pessoa escolhe:
   - **Tema visual:** Fluent, Rádio ou Mesh;
   - **Modo:** Sistema (segue o Windows), Claro ou Escuro.
3. **Todo tema tem variante clara e escura.** Nenhuma tela pode ficar presa a um modo só.
4. **Alto contraste:** quando o Windows está em alto contraste, o app ignora o tema e usa as cores
   do sistema.
5. A troca vale **na hora**, sem reiniciar o app, e é salva nas preferências locais.
6. A troca de tema existe **só no Windows**. Os apps mobile seguem o visual nativo de cada sistema.

## O que um tema muda e o que não muda

| Muda | Não muda |
|---|---|
| Cores, fontes, raios dos cantos, densidade | Estrutura das páginas e navegação |
| Fundo da janela (Mica ou sólido) | Funcionalidades disponíveis |
| Estado inicial dos painéis opcionais | Textos e ordem dos controles |

Os painéis vistos nas propostas existem em **todos** os temas, apenas abertos ou fechados por
padrão:

| Painel / opção | Fluent | Rádio | Mesh |
|---|---|---|---|
| Painel "Detalhes" à direita (caminho, segurança, rede) | Fechado | Aberto, seção Rede | Aberto, seções Caminho e Segurança |
| Métricas de rádio sob cada mensagem (RSSI, SNR, rota) | Não | Sim | Não |
| Progresso de imagem | Barra | Grade de pedaços | Anel |

## Tokens

Cada tema define estes tokens nas variantes `Light` e `Dark`. O código da interface usa **só os
tokens**, nunca cores fixas.

| Token | Uso |
|---|---|
| `CarrierBackground` | Fundo da janela ou do painel principal |
| `CarrierSurface` | Cartões, área de conversa |
| `CarrierSurfaceAlt` | Lista lateral, campos de busca e de mensagem |
| `CarrierBorder` | Divisórias e contornos |
| `CarrierTextPrimary` / `CarrierTextSecondary` | Texto principal / secundário |
| `CarrierAccent` / `CarrierOnAccent` | Destaque / texto sobre o destaque |
| `CarrierBubbleOut` / `CarrierBubbleOutText` | Balão enviado |
| `CarrierBubbleIn` / `CarrierBubbleInText` | Balão recebido |
| `CarrierSuccess` / `CarrierWarning` / `CarrierDanger` | Estados (conectado, sinal fraco, erro) |
| `CarrierScrim` / `CarrierOnScrim` | Fundo do visualizador de foto / texto e ícones sobre ele |

### Fluent (padrão)

Usa os recursos do próprio WinUI, que já trazem as variantes clara e escura e seguem a cor de
destaque do Windows.

| Token | Mapeia para |
|---|---|
| Background | `Mica` (backdrop) + `SolidBackgroundFillColorBaseBrush` |
| Surface | `LayerFillColorDefaultBrush` |
| SurfaceAlt | `CardBackgroundFillColorDefaultBrush` |
| Border | `CardStrokeColorDefaultBrush` |
| TextPrimary / Secondary | `TextFillColorPrimaryBrush` / `TextFillColorSecondaryBrush` |
| Accent / OnAccent | `AccentFillColorDefaultBrush` / `TextOnAccentFillColorPrimaryBrush` |
| BubbleOut | `AccentFillColorDefaultBrush` |
| BubbleIn | `CardBackgroundFillColorDefaultBrush` |
| Success / Warning / Danger | `SystemFillColorSuccessBrush` / `…CautionBrush` / `…CriticalBrush` |
| Scrim / OnScrim | `#0A0A0A` / `#FFFFFF` nas duas variantes (alto contraste: `SystemColorWindowColor` / `…WindowTextColor`) |

- **Fonte:** Segoe UI Variable.
- **Cantos:** 4 px nos controles e 8 px nos painéis (os padrões do WinUI).
- **Opção:** "Usar a cor de destaque do Windows", ligada por padrão. Desligada, usa `#005FB8`.

### Rádio

- **Fontes:** Inter (texto) e JetBrains Mono (métricas e IDs). Ambas OFL, empacotadas com o app.
- **Cantos:** 4–6 px.
- **Fundo:** sólido, sem Mica.

| Token | Dark (original) | Light |
|---|---|---|
| Background | `#0D1012` | `#F4F5F4` |
| Surface | `#12171A` | `#FFFFFF` |
| SurfaceAlt | `#161B1E` | `#EBEDEC` |
| Border | `#2A3034` | `#CDD2D4` |
| TextPrimary | `#E7E9E8` | `#111518` |
| TextSecondary | `#8D9599` | `#545C60` |
| Accent | `#F5A524` | `#9A5B00` |
| OnAccent | `#1A1204` | `#FFFFFF` |
| BubbleOut / Text | `#1E2529` / `#E7E9E8` | `#E3E7E6` / `#111518` |
| BubbleIn / Text | transparente com borda / `#E7E9E8` | `#FFFFFF` com borda / `#111518` |
| Success | `#5FD08A` | `#1E7A45` |
| Warning | `#F5A524` | `#9A5B00` |
| Danger | `#FF7A59` | `#B3361A` |
| Scrim / OnScrim | `#0A0A0A` / `#FFFFFF` | `#0A0A0A` / `#FFFFFF` |

### Mesh

- **Fonte:** Manrope (OFL), empacotada com o app.
- **Cantos:** 14 px nos cartões e 18 px nos balões.
- **Fundo:** sólido. A variante escura pode usar Mica Alt.

| Token | Light (original) | Dark |
|---|---|---|
| Background | `#FFFFFF` | `#0F1716` |
| Surface | `#FAFBFB` | `#131D1C` |
| SurfaceAlt | `#F2F5F4` | `#1C2A28` |
| Border | `#E6EAEC` | `#2A3B38` |
| TextPrimary | `#17202A` | `#E8F0EE` |
| TextSecondary | `#56616B` | `#9DB0AC` |
| Accent | `#0E7C72` | `#2BB3A3` |
| OnAccent | `#FFFFFF` | `#06201D` |
| AccentSoft (seleção, selo "Protegida") | `#E3F4F1` | `#173B37` |
| BubbleOut / Text | `#0E7C72` / `#FFFFFF` | `#2BB3A3` / `#06201D` |
| BubbleIn / Text | `#FFFFFF` com borda / `#17202A` | `#1C2A28` / `#E8F0EE` |
| Success | `#1E9E5A` | `#4CC38A` |
| Warning | `#B45309` | `#F0A04B` |
| Danger | `#C62828` | `#FF7B72` |
| Scrim / OnScrim | `#0A0A0A` / `#FFFFFF` | `#0A0A0A` / `#FFFFFF` |

> Todas as combinações de texto sobre fundo precisam de contraste ≥ 4,5:1 (≥ 3:1 para texto
> de 24 px ou mais). Ao criar ou alterar um token, confira o contraste nas duas variantes.

## Tela de Configurações (resumo)

| Seção | Itens |
|---|---|
| **Aparência** | Tema visual (cartões com miniatura: Fluent · Rádio · Mesh), Modo (Sistema/Claro/Escuro), Usar a cor de destaque do Windows (só Fluent), Mostrar métricas de rádio nas mensagens |
| **Dispositivo** | Conexão (porta COM ou BLE), parâmetros de rádio (frequência, SF, BW, potência, com o aviso "todos os nós precisam usar a mesma configuração"), Repetidor ligado/desligado, limite de tempo de ar |
| **Conta e segurança** | Meu ID e QR code, exportar backup da identidade, apagar identidade |
| **Sobre** | Versões do app, do firmware e do protocolo |

## Tela de Contatos (resumo)

| Seção | Itens |
|---|---|
| Introdução | Explica que os códigos são trocados por um canal de confiança e que o número de segurança precisa ser igual nos dois aparelhos |
| **Meu código** | Sem identidade: cartão com "Criar identidade" (botão de destaque). Com identidade: endereço (8 dígitos hex, fonte monoespaçada), código `carrier:v0:…` somente leitura e botão "Copiar" |
| **Adicionar contato** | Campos Nome e Código, botão "Adicionar" (desativados sem identidade) e uma linha de resultado (sucesso ou erro) |
| **Meus contatos** | Um cartão por contato: avatar com iniciais, nome, endereço, número de segurança (8 grupos de 5 dígitos, monoespaçado) e o estado da verificação. Lista vazia: "Nenhum contato ainda." |

## Estados da tela de Conversas

- **Sem dispositivo:** uma InfoBar de aviso ("Nenhum dispositivo conectado") fica no topo da
  conversa, e o cartão do dispositivo na lista mostra "Nenhum dispositivo" com um ponto de aviso.
- **Verificação:** o cabeçalho da conversa mostra um cadeado (`CarrierSuccess`) e "Criptografado de
  ponta a ponta" quando o contato foi verificado; senão, um aviso (`CarrierWarning`) e "Chave não
  verificada". O botão "Verificar chave" abre um diálogo com o número de segurança em duas linhas
  de 4 grupos, monoespaçado, e o botão "Os números são iguais" (ou "Remover verificação").
- **Telas vazias:** com nenhuma conversa aberta, a área da direita mostra ícone, título e uma
  frase, conforme o caso: "Crie sua identidade", "Nenhum contato ainda" ou "Escolha uma conversa".
- **Legenda sob cada balão** (`CarrierTextSecondary`; falha em `CarrierDanger`):

| Balão | Legenda |
|---|---|
| Recebido | `HH:mm · direto` ou `via N saltos`, mais `· −NN dBm` quando há RSSI |
| Enviando | `Enviando…`; numa retransmissão, `Reenviando (tentativa N)…` |
| Enviado ao rádio | `Enviada · aguardando confirmação` |
| Confirmado | `Entregue` |
| Sem ACK após todas as tentativas | `Sem confirmação de entrega` |
| Falha local | `Não enviada: <motivo>` |

## Fotos na conversa

- **Balão de foto:** a imagem ocupa o balão (fundo `CarrierBubbleIn` ou `CarrierBubbleOut`, com
  4 px de margem), mostrada em até 2× o tamanho real e no máximo 288 px de largura. A legenda
  inclui o tamanho: `14:02 · 2,6 KB · via 2 saltos · −108 dBm`.
- **Enviando:** uma barra de progresso fina dentro do balão enviado, na cor `CarrierBubbleOutText`,
  e a legenda `Enviando pedaço 8 de 14…` (`Reenviando pedaço 1 de 2…` quando faltam fragmentos).
  Ao terminar, volta à legenda de entrega.
- **Recebendo:** abaixo do campo de mensagem, à esquerda, aparece `Recebendo de Ana: pedaço 5 de
  14…` (`CarrierTextSecondary`) enquanto uma mensagem longa chega.
- **Confirmação:** o botão de clipe abre o seletor de arquivos e, depois, um diálogo "Enviar foto
  para Ana?" com a prévia reduzida, as dimensões, o tamanho, os pacotes e os segundos de rádio, e os
  botões Enviar (destaque) e Cancelar. A escolha "Qualidade" oferece Garantida (JPEG pequeno, entrega confirmada),
  HD 720p e Full HD (AVIF em camadas, com prévia), cada uma com tamanho, pacotes e tempo de rádio;
  as opções HD ficam desativadas em SF12.
- **Prévia chegando:** numa foto HD, o balão recebido mostra primeiro a prévia, com a legenda
  `prévia, a foto em HD ainda está chegando`, e troca pela foto completa quando ela termina.

### Visualizador de foto

Clicar numa foto (ou Enter/Espaço com ela focada; nome acessível "Foto de 1280 × 800 pixels,
18,8 KB") abre a foto por cima da tela de Conversas:

- **Fundo:** `CarrierScrim`, opaco e escuro nos dois modos, porque fotos se julgam melhor sobre
  fundo escuro. Texto e ícones em `CarrierOnScrim`. Em alto contraste, as cores do sistema.
- **Barra superior:** à esquerda, quem enviou ("Você" ou o nome do contato) e a posição
  (`3 de 4`), com a data, as dimensões e o tamanho abaixo (`08/12 20:27 · 1280 × 800 · 18,8 KB`).
  À direita, botões só de ícone, com dica: Diminuir zoom, a porcentagem, Aumentar zoom,
  Salvar como… e Fechar.
- **Imagem:** abre inteira na janela, nunca acima de 100 % (fotos pequenas não ficam borradas).
  Roda do mouse com Ctrl, pinça e os botões dão zoom de 10 % a 800 %; clique duplo alterna entre
  caber na janela e 100 % no ponto clicado.
- **Navegação:** setas laterais (Foto anterior / Próxima foto) percorrem as fotos da conversa e
  somem nas pontas.
- **Teclado:** Esc fecha, ← → trocam de foto, Ctrl + + / Ctrl + − dão zoom, Ctrl + 0 volta a
  caber na janela e Ctrl + S salva. O foco começa em Fechar e volta ao campo de mensagem.
