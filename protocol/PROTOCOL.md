# Protocolo Carrier — v0 (rascunho)

> **Estado:** rascunho v0. Ainda pode mudar sem compatibilidade. Toda mudança neste arquivo
> precisa atualizar também `protocol/test-vectors/` e o histórico no fim do documento.
>
> Este documento é a **fonte da verdade**. O firmware (C++) e cada app nativo
> (C#, Kotlin, Swift) implementam exatamente o que está aqui.

## 1. Visão geral

```
[App Windows/Android/iOS] ⇄ link do host ⇄ [Dispositivo LoRa] ~~ rádio LoRa (mesh) ~~ [Dispositivo] ⇄ [App]
         (serial USB ou BLE)                (ESP32/ESP8266 + Ra-01)
```

São duas camadas independentes:

| Camada | Entre | Seção |
|---|---|---|
| **Link do host** | App ⇄ dispositivo | §3 |
| **Pacote de rádio** | Dispositivo ⇄ dispositivo (pela mesh) | §4 |
| **Conteúdo cifrado** | App ⇄ app (de ponta a ponta) | §5 |

Princípio central: **o dispositivo nunca tem chaves e nunca decifra nada.** Ele só lê o
cabeçalho em claro do pacote de rádio para rotear. Toda a criptografia acontece nos apps.

## 2. Convenções

- Inteiros multibyte em **little-endian**.
- `u8/u16/u32` = sem sinal; `i8/i16` = com sinal.
- Endereços têm 4 bytes (`u32`). Na interface, aparecem em hexadecimal maiúsculo (`A3F2091C`);
  a forma curta (`A3F2`) é só visual.
- Tamanho máximo de um pacote de rádio: **255 bytes** (limite do SX127x).

## 3. Link do host (app ⇄ dispositivo)

### 3.1 Transporte

| Transporte | Placas | Detalhes |
|---|---|---|
| Serial USB | ESP32 e ESP8266 | 115200 baud, 8N1 |
| Bluetooth clássico SPP | — | Reservado. No Windows aparece como porta COM; usa o mesmo enquadramento serial |
| BLE | Só ESP32 (o ESP8266 não tem Bluetooth) | Serviço GATT abaixo |

**BLE (GATT):**

| Item | UUID |
|---|---|
| Serviço Carrier | `264f7996-024e-435b-8627-302907c86e2a` |
| RX (app escreve, *write without response*) | `cf05f6f3-8890-4985-b400-c980ed9f8ffb` |
| TX (dispositivo notifica) | `32ca8eb7-5f9c-4e0f-bd21-2814293b4520` |

Pelo BLE trafegam os mesmos bytes do serial (quadros COBS terminados em `0x00`). Um quadro pode
chegar dividido em várias escritas ou notificações: o receptor junta os bytes até achar o `0x00`.

### 3.2 Enquadramento

Cada quadro é codificado em **COBS** e terminado com o byte `0x00`. Depois de decodificado:

| Offset | Tamanho | Campo |
|---|---|---|
| 0 | 1 | `cmd`: código do comando ou evento |
| 1 | 1 | `seq`: número de sequência escolhido pelo app; a resposta repete o mesmo `seq`. Eventos espontâneos usam `seq = 0` |
| 2 | n | `payload` |
| 2+n | 2 | `crc`: CRC-16/CCITT-FALSE (poly `0x1021`, init `0xFFFF`, sem reflexão, xorout `0x0000`) sobre `cmd..payload`, em little-endian |

Quadro decodificado com no máximo **320 bytes**. Quadro com CRC inválido é descartado, e o
dispositivo responde `ERROR` com o código `1`.

### 3.3 Comandos e respostas

App → dispositivo usa `0x01–0x3F`. A resposta usa `cmd | 0x80` com o mesmo `seq`.

| Cmd | Nome | Payload do app | Resposta | Payload da resposta |
|---|---|---|---|---|
| `0x01` | HELLO | `proto_version u8` | `0x81` INFO | `proto_version u8`, `hw u8` (1 = ESP32, 2 = ESP8266), `node_id u32`, `caps u8` (bit0 = BLE, bit1 = repetidor), `max_packet u8`, `fw_version` (u8 com o tamanho + UTF-8) |
| `0x02` | SET_ADDRESSES | `count u8`, `count × u32` | `0x82` OK | `status u8` |
| `0x03` | SET_RADIO | struct `RadioConfig` (§3.5) | `0x83` OK | `status u8` |
| `0x04` | GET_RADIO | — | `0x84` RADIO | `RadioConfig` |
| `0x05` | TX | pacote de rádio completo (§4), ≤ 255 bytes | `0x85` TX_RESULT | `status u8`, `airtime_ms u16`. Enviada **depois** da transmissão |
| `0x06` | GET_STATS | — | `0x86` STATS | `uptime_s u32`, `rx u32`, `tx u32`, `relayed u32`, `dup_dropped u32`, `airtime_ms_1h u32` |
| `0x07` | SET_RELAY | `enabled u8` | `0x87` OK | `status u8` |
| `0x08` | GET_NEIGHBORS | — | `0x88` NEIGHBORS | `count u8`, `count ×` {`node_id u32`, `rssi i16`, `snr_q i8`, `last_seen_s u16`} |

`SET_ADDRESSES` diz ao dispositivo quais endereços pertencem ao app conectado. Os pacotes
destinados a esses endereços são entregues ao app. A lista é perdida quando o app desconecta.

- O **1º endereço** é sempre o **endereço do próprio usuário**. Um pacote para ele é entregue e
  **não** é retransmitido.
- Os **demais** são **endereços de grupo**. Um pacote para eles é entregue **e** retransmitido,
  porque outros membros podem estar adiante.
- `count = 0` limpa a lista.

### 3.4 Eventos espontâneos (dispositivo → app, `seq = 0`)

| Cmd | Nome | Payload |
|---|---|---|
| `0xA0` | RX | `rssi i16` (dBm), `snr_q i8` (SNR × 4), pacote de rádio completo |
| `0xA1` | LOG | `level u8` (0 = debug, 1 = info, 2 = aviso, 3 = erro), texto UTF-8 |
| `0xBF` | ERROR | `code u8`, `ref_seq u8` |

Códigos de `status` e de `ERROR`: `0` ok, `1` CRC inválido, `2` comando desconhecido,
`3` parâmetro inválido, `4` fila cheia, `5` limite de tempo de ar atingido, `6` falha no rádio.

### 3.5 `RadioConfig`

| Campo | Tipo | Padrão v0 |
|---|---|---|
| `freq_hz` | u32 | 433000000 *(conferir as regras da Anatel)* |
| `bw_hz` | u32 | 125000 |
| `sf` | u8 | 9 (7–12) |
| `cr` | u8 | 5 (4/5; vai de 5 a 8) |
| `tx_power_dbm` | i8 | 14 |
| `sync_word` | u8 | `0x12` (rede privada) |
| `preamble` | u16 | 8 |

Todos os nós de uma mesh precisam usar a mesma `RadioConfig`.

## 4. Pacote de rádio (dispositivo ⇄ dispositivo)

### 4.1 Cabeçalho (sempre em claro, 15 bytes)

| Offset | Tamanho | Campo |
|---|---|---|
| 0 | 1 | `ver_type`: nibble alto = versão (`0`); nibble baixo = tipo (§4.2) |
| 1 | 1 | `flags`: bit0 `ACK_REQ`, bit1 `FRAG`, bit2 `ENCRYPTED`, bits 3–7 reservados (0) |
| 2 | 1 | `ttl_hops`: nibble alto = TTL restante; nibble baixo = saltos já feitos |
| 3 | 4 | `src`: endereço de origem (usuário) |
| 7 | 4 | `dst`: endereço de destino (usuário ou grupo); `0xFFFFFFFF` = broadcast |
| 11 | 4 | `msg_id`: contador crescente do remetente (§5.4) |

Se `FRAG` estiver ligado, logo depois do cabeçalho vêm `frag_idx u8` (começa em 0) e
`frag_count u8` (1–255). Em seguida vem o corpo.

**Só os repetidores alteram o `ttl_hops`.** Nenhum outro byte do pacote muda no caminho.

### 4.2 Tipos

| Tipo | Nome | Corpo |
|---|---|---|
| `0x1` | DATA | Cifrado (§5). Mensagem de texto, imagem etc. |
| `0x2` | ACK | Cifrado (§5). Confirmação de ponta a ponta |
| `0x3` | BEACON | Em claro: `node_id u32`, `caps u8`, `count u8`, `count × u32` com os endereços atendidos |
| `0x4` | STREAM | Cifrado (§5). Um símbolo de uma imagem em camadas (§5.7) |
| `0x5–0xF` | — | Reservados |

### 4.3 Regras do repetidor (firmware)

1. Descartar se a versão ≠ 0 ou se o pacote for menor que o cabeçalho.
2. **Deduplicar** pela chave `(src, msg_id, tipo, frag_idx)`, com cache de ao menos 128 entradas e
   validade de 10 min. Pacote repetido conta em `dup_dropped` e é descartado, com uma exceção: se
   o `dst` for o endereço do usuário conectado (o 1º de `SET_ADDRESSES`, §3.3), a cópia repetida é
   **entregue ao app de novo** (e nunca retransmitida). Assim o app do destino vê o reenvio de um
   remetente cujo ACK se perdeu e pode confirmar outra vez (§5.6). A cópia entregue não conta em
   `dup_dropped`.
3. **Entregar ao app** (evento `RX`) se o `dst` estiver nos endereços do app, se for broadcast
   ou se o tipo for BEACON.
4. **Retransmitir** se o repetidor estiver ligado, o TTL for maior que 0 e o `dst` não for o
   endereço do usuário conectado (o 1º endereço de `SET_ADDRESSES`, §3.3): TTL − 1, saltos + 1, e transmissão depois
   de um atraso aleatório. No v0, o atraso fica entre 50 e 500 ms; quanto mais fraco o sinal
   recebido, menor o atraso, para que os nós mais distantes repassem primeiro.
5. Respeitar o limite de tempo de ar. Se não couber, descartar e registrar. No v0, o limite é
   uma **constante de build**, com padrão de 10% (360 s por hora móvel). Um comando para
   configurá-lo fica para uma versão futura.
6. Enviar um BEACON a cada 15 min, com variação aleatória de ±2 min. No BEACON do próprio nó,
   `src = node_id`, `dst = 0xFFFFFFFF` e `msg_id` vem de um contador do nó. Um BEACON não pede ACK
   e não é cifrado.

O TTL padrão usado pelos apps é **3**, e o máximo é 15.

## 5. Conteúdo cifrado (app ⇄ app)

### 5.1 Identidade

- Cada usuário gera um par **Ed25519** (assinatura) e um par **X25519** (troca de chaves).
- **Endereço do usuário** = os 4 primeiros bytes de `SHA-256("carrier/v0/addr" || ed25519_pub || x25519_pub)`,
  lidos como `u32` little-endian.
- As chaves privadas nunca saem do app e ficam no armazenamento seguro do sistema (§ SECURITY).

### 5.2 Troca de contato

Fora do rádio: por QR code, ou por texto `carrier:v0:<base32(ed25519_pub || x25519_pub)>`.
O base32 é o da RFC 4648 (alfabeto `A–Z2–7`), escrito em maiúsculas e **sem** `=` de
preenchimento (103 caracteres). Quem lê aceita minúsculas e ignora espaços e quebras de linha.
O **número de segurança** é calculado assim:

1. Monte, para cada pessoa, `ed25519_pub || x25519_pub`, e junte os dois em ordem lexicográfica.
2. Calcule `SHA-512("carrier/v0/safety" || juntos)` e pegue os primeiros 40 bytes.
3. Divida em 8 blocos de 5 bytes. Cada bloco, lido como inteiro big-endian, `mod 100000`, vira
   um grupo de 5 dígitos.
4. Resultado: 8 grupos de 5 dígitos, igual nos dois aparelhos.

### 5.3 Chave da conversa

- **Conversa direta:** `k = HKDF-SHA256(ikm = X25519(meu_priv, pub_dele), salt = SHA-256(pubA || pubB), info = "carrier/v0/dm", L = 32)`,
  em que `pubA` e `pubB` são as chaves X25519 em ordem lexicográfica.
- **Grupo:** uma chave aleatória de 32 bytes, distribuída por mensagens diretas cifradas. O
  endereço do grupo é formado pelos 4 primeiros bytes de `SHA-256("carrier/v0/group" || group_key_id)`.

### 5.4 Cifra

- **AEAD:** ChaCha20-Poly1305 (IETF), com tag de 16 bytes.
- **Nonce (12 bytes):** `src u32 || msg_id u32 || frag_idx u8 || tipo u8 || 0x00 0x00`.
  O app mantém `msg_id` como um **contador por identidade, salvo em disco**, que nunca se repete.
  Todos os fragmentos de uma mensagem compartilham o mesmo `msg_id`.
- **AAD:** o cabeçalho (§4.1), mais `frag_idx` e `frag_count` se houver, **com o byte
  `ttl_hops` zerado**, já que os repetidores o alteram.
- Corpo no ar = `ciphertext || tag`.

Espaço útil por pacote: 255 − 15 (cabeçalho) − 16 (tag) = **224 bytes**, ou **222 bytes** com fragmentação.

**Montagem dos pacotes de um DATA:** se o conteúdo decifrado (§5.5) couber em 224 bytes, vai num
pacote só, com `flags = ACK_REQ | ENCRYPTED` e sem os campos de fragmento. Caso contrário, é cortado
em pedaços de 222 bytes (o último pode ser menor), com `flags = ACK_REQ | FRAG | ENCRYPTED` e
`frag_count = ceil(tamanho / 222)`.

Pacotes STREAM (§5.7) também usam `FRAG`, mas com outro sentido: o par `frag_idx`/`frag_count`
numera os pacotes de uma **rajada**, e cada rajada tem um `msg_id` próprio. Assim o nonce nunca se
repete e a deduplicação do §4.3 funciona sem mudar o firmware.

### 5.5 Conteúdo decifrado de um DATA

Os fragmentos são decifrados um a um e concatenados em ordem. O resultado é:

| Campo | Tipo |
|---|---|
| `content_type` | u8: `0x01` texto, `0x02` imagem, `0x03` convite de grupo, `0x04` recibo de leitura |
| dados | depende do tipo |

- **Texto:** UTF-8.
- **Imagem:** `mime u8` (1 = JPEG, 2 = WebP, 3 = AVIF), `width u16`, `height u16` e os bytes do arquivo da
  imagem, até o fim do conteúdo.
  - `width` e `height` são as dimensões em pixels da imagem enviada, de 1 a 4096. O destino
    descarta a mensagem se forem 0 ou maiores que 4096, ou se o `mime` for desconhecido.
  - No v0, o remetente **envia JPEG** (baseline). Todo app precisa saber exibir JPEG; WebP é
    opcional na recepção.
  - O remetente **reduz a imagem antes do envio**: alvo de até 3 KB (cerca de 14 pacotes) e lado
    maior de no máximo 192 px. O conteúdo inteiro cabe em 255 fragmentos (56.610 bytes), mas
    imagens grandes custam minutos de tempo de ar; o app deve mostrar o custo antes de enviar.
  - Fotos maiores que isso vão em camadas por STREAM (§5.7), em **AVIF** (`mime = 3`). Quem
    implementa o §5.7 precisa saber exibir AVIF.
  - A imagem é **recodificada** a partir dos pixels, sem metadados (EXIF, GPS, nome do arquivo).

### 5.6 ACK

Conteúdo decifrado: `acked_msg_id u32`, `status u8` (0 = completo, 1 = faltam fragmentos,
2 = pedido de símbolos de um STREAM, §5.7), e, se `status = 1`, um bitmap de `ceil(frag_count / 8)` bytes com os fragmentos recebidos: o fragmento `i`
é o bit `1 << (i % 8)` do byte `i / 8`.

**Cabeçalho do ACK:** tipo `ACK`, `flags = ENCRYPTED` (sem `ACK_REQ` nem `FRAG`), `src` = quem
confirma, `dst` = quem mandou o DATA e `msg_id` tirado do **contador de quem confirma** (§5.4). É
cifrado com a mesma chave da conversa.

**Quando confirmar:**

- ao completar a mensagem, um ACK com `status = 0`;
- se a mensagem já estava completa (o remetente repetiu porque o ACK se perdeu), outro ACK com
  `status = 0`. O app recebe cada cópia que chega pela mesh (§4.3, regra 2), então manda **no
  máximo um ACK repetido por mensagem a cada tempo de ar de um pacote de 255 bytes + 1 s**;
- se chegou parte dos fragmentos e o canal ficou em silêncio por um tempo (o Windows usa
  2 × tempo de ar de um pacote de 255 bytes + 2 s), um ACK com `status = 1` e o bitmap.

O remetente reenvia só os fragmentos ausentes. O tempo de espera pelo ACK é proporcional ao tempo
de ar estimado × (TTL + 1). Para grupos, ACK não é pedido no v0.

Um app que recebe um `status` desconhecido ignora o ACK.

### 5.7 STREAM: imagem em camadas com correção de erros

Para fotos maiores que a do §5.5, o conteúdo vai em **camadas**: a camada 0 é uma prévia pequena
que chega quase sempre, e a camada 1 é a imagem em alta resolução. Cada camada é protegida por
um código de apagamento: o destino reconstrói a camada com **quaisquer** `K` símbolos recebidos,
sem importar quais se perderam. Não há ACK por pacote: o remetente manda uma rajada, e o destino
pede no fim só a **quantidade** de símbolos que ainda faltam.

**Dados de uma camada.** Cada camada é um conteúdo completo do §5.5 (`content_type = 0x02`,
`mime`, `width`, `height` e o arquivo), com no máximo 54.570 bytes (255 × 214). O destino mostra a
maior camada que conseguiu decodificar. Recomendação para o v0:

| Camada | Conteúdo | Reparo |
|---|---|---|
| 0 · prévia | AVIF de até ~2 KB, lado maior de 320 px | 50% de `K` |
| 1 · HD | AVIF no tamanho do modo (HD 720p ≈ 17 KB, Full HD ≈ 31 KB) | 25% de `K` |

O app pode ajustar o reparo conforme a perda que medir no enlace. Os modos em HD não devem ser
oferecidos em SF12, por causa do tempo de ar.

**Símbolos.** `T = 214` bytes. A camada é dividida em `K = ceil(layer_len / 214)` símbolos de
origem, e o último é completado com zeros. O código é **Reed-Solomon sistemático com matriz de
Cauchy sobre GF(2⁸)** (polinômio `x⁸ + x⁴ + x³ + x² + 1`, `0x11D`):

- o símbolo com `esi < K` é o próprio símbolo de origem `S[esi]`;
- o símbolo de reparo com `esi = e`, em que `K ≤ e ≤ 255`, é `R[e] = Σ_{j<K} inv(e ⊕ j) · S[j]`,
  byte a byte, com soma = XOR e produto e inverso em GF(2⁸).

Como `e ≥ K > j`, o termo `e ⊕ j` nunca é zero. Qualquer conjunto de `K` símbolos distintos forma
uma matriz inversível (Cauchy sistemática), então o destino decodifica resolvendo o sistema por
eliminação de Gauss. Limite: `K + reparo ≤ 256` por camada.

**Pacote STREAM.** Cabeçalho (§4.1) com tipo `STREAM`, `flags = FRAG | ENCRYPTED` (sem `ACK_REQ`),
`msg_id` novo do contador do remetente para cada rajada, `frag_idx` = posição na rajada e
`frag_count` = tamanho da rajada (1–255). Nonce e AAD seguem o §5.4. Conteúdo decifrado, sempre
com 222 bytes:

| Campo | Tipo |
|---|---|
| `stream_id` | u32: o `msg_id` da primeira rajada, que identifica a foto |
| `layer` | u8: nibble baixo = índice da camada; nibble alto = número de camadas − 1 |
| `esi` | u8: índice do símbolo na camada (0–255) |
| `layer_len` | u16: tamanho em bytes dos dados da camada |
| símbolo | 214 bytes |

Todo pacote se descreve sozinho: o destino não precisa receber um pacote específico para começar.

**Envio.** A primeira rajada leva, em ordem, todos os símbolos da camada 0 (`esi` de 0 a
`K₀ + R₀ − 1`) e depois os da camada 1. Uma rajada tem no máximo 255 pacotes; uma foto maior
continua em outra rajada, com outro `msg_id`. Entre pacotes vale o mesmo intervalo de um DATA
fragmentado, e o limite de tempo de ar do §4.3 continua valendo para todos os nós.

**Pedido de símbolos (NACK).** Quando o canal fica em silêncio pelo mesmo tempo da regra do
`status = 1` (§5.6), o destino responde com um ACK com `status = 2`:

| Campo | Tipo |
|---|---|
| `acked_msg_id` | u32: o `stream_id` |
| `status` | u8: `2` |
| `need` | `camadas × u8`: quantos símbolos ainda faltam em cada camada (0 = decodificada) |

O remetente responde com uma rajada nova (novo `msg_id`) que leva, para cada camada com
`need > 0`, `need + 2` símbolos de reparo que ainda não enviou. Se os `esi` livres acabarem, ele
recomeça do 0, e o destino ignora símbolos que já tem. Quando todas as camadas estão
decodificadas, o destino manda um ACK com `status = 0` e `acked_msg_id = stream_id`.

O destino só confirma ou pede símbolos **com o canal livre**: logo depois do último pacote de uma
rajada (`frag_idx = frag_count − 1`) ou depois do silêncio da regra do `status = 1`. Ele costuma
decodificar antes do fim da rajada, mas o remetente ainda está transmitindo e não ouve nada nesse
meio-tempo. Cópias que chegam depois da foto completa são confirmadas de novo do mesmo jeito,
no máximo uma vez a cada tempo de ar de um pacote de 255 bytes + 1 s.

Se o remetente não recebe nem NACK nem ACK no tempo de espera do §5.6, ele manda uma rajada de 2
símbolos de reparo da última camada, para provocar a resposta. Ele desiste depois de 4 tentativas
seguidas sem resposta. A prévia já exibida continua valendo, mesmo que a camada HD não complete.

## 6. Questões em aberto

- Sem *forward secrecy* no v0: a chave da conversa é estática. Avaliar um ratchet (como o Double Ratchet) no v1.
- Os endereços em claro mostram **quem conversa com quem** para quem escuta o rádio. Avaliar endereços rotativos.
- Colisão de endereços de 4 bytes: rara, mas possível. O app deve detectar a colisão e avisar.
- O BEACON não é assinado no v0 e revela quem está presente na área.
- Ainda falta confirmar a frequência e a potência permitidas pela Anatel na faixa de 433 MHz.

## Histórico

| Versão | Data | Mudança |
|---|---|---|
| v0-rascunho | 2026-12-08 | Primeira versão |
| v0-rascunho | 2026-12-08 | §3.3: 1º endereço de `SET_ADDRESSES` = usuário (não retransmite); os demais = grupos. §4.3: limite de tempo de ar como constante de build (10%); campos do BEACON do nó |
| v0-rascunho | 2026-12-08 | §5.2: base32 da RFC 4648, maiúsculo e sem preenchimento. §5.4: quando fragmentar. §5.6: ordem dos bits do bitmap, cabeçalho do ACK e quando confirmar. §6: deduplicação × reenvio. Vetores `identity`, `dm-key`, `aead` e `fragmentation` |
| v0-rascunho | 2026-12-08 | §4.3: cópia repetida para o endereço do usuário é entregue ao app (resolve o reenvio após ACK perdido). §5.6: limite de ACKs repetidos |
| v0-rascunho | 2026-12-08 | §5.5: detalhes da imagem (dimensões válidas, JPEG obrigatório, alvo de 3 KB e 192 px, sem metadados). Vetor `content` |
| v0-rascunho | 2026-12-08 | §4.2, §5.7: tipo STREAM para fotos em camadas (prévia + HD), com Reed-Solomon de Cauchy e pedido de símbolos (ACK `status = 2`). §5.5: `mime = 3` (AVIF). Vetor `stream` |
| v0-rascunho | 2026-12-08 | §5.7: o destino confirma o STREAM só com o canal livre (fim da rajada ou silêncio), porque o remetente não ouve enquanto transmite |
