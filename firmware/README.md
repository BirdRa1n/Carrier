# Firmware do Carrier

Firmware dos dispositivos LoRa do Carrier: um **modem + repetidor**. O dispositivo recebe pacotes
prontos do app, transmite-os pelo rádio, entrega ao app os pacotes que são dele e retransmite os
demais pela mesh.

**O dispositivo nunca guarda chaves e nunca decifra nada.** Ele só lê o cabeçalho em claro do
pacote (versão/tipo, flags, TTL, origem, destino e msg id) para deduplicar e retransmitir. Toda a
criptografia fica nos apps.

A especificação dos bytes, tanto no link com o app quanto no rádio, está em
[`protocol/PROTOCOL.md`](../protocol/PROTOCOL.md). Ela é a fonte da verdade: se o código e ela
divergirem, o código está errado.

## Placas

| Ambiente | Placa | Link com o app | Pinagem |
|---|---|---|---|
| `esp32` | ESP32 DevKit (`esp32dev`) + Ra-01 | Serial USB e BLE | [`hardware/ESP32-WIRING.md`](../hardware/ESP32-WIRING.md) |
| `d1_r1` | WeMos D1 R1 (ESP8266) + Ra-01 | Só serial USB (o ESP8266 não tem Bluetooth) | [`hardware/WIRING.md`](../hardware/WIRING.md) |
| `native` | Seu PC | — | Só para os testes unitários |

## Ferramentas

- **[PlatformIO](https://platformio.org/)**, como sistema de build. Ele baixa sozinho as toolchains
  e as bibliotecas, compila várias placas a partir de um projeto só e roda testes no PC.
- **Framework Arduino.**
  - No ESP32, pela plataforma [pioarduino](https://github.com/pioarduino/platform-espressif32), que
    traz o Arduino core 3.x. A plataforma oficial `espressif32` do PlatformIO parou no core 2.x.
  - No ESP8266, pela plataforma oficial `espressif8266`.
- **[RadioLib](https://github.com/jgromes/RadioLib)**, para o SX1278 do Ra-01. É mais completa e
  mais mantida que a biblioteca "LoRa" do Sandeep Mistry, e serve para outros rádios (SX126x,
  LR11x0) se o hardware mudar.
- **[NimBLE-Arduino](https://github.com/h2zero/NimBLE-Arduino)**, para o BLE no ESP32. Usa bem
  menos RAM e flash que a pilha Bluedroid padrão.
- **Unity**, para os testes unitários (`pio test`).

### Instalação no Windows

1. Python 3.10 ou mais recente: `winget install Python.Python.3.12`
2. PlatformIO Core: `python -m pip install --user platformio`. O `pio.exe` fica em
   `%APPDATA%\Python\Python312\Scripts`; ponha essa pasta no `PATH`.
3. Para os testes no PC (`native`), um GCC/G++ no `PATH`, por exemplo o MinGW-w64:
   `winget install BrechtSanders.WinLibs.POSIX.UCRT`

Outra opção é a extensão **PlatformIO IDE** do VS Code, que instala tudo isso sozinha. Abra a pasta
`firmware/` como projeto.

## Comandos

Rode dentro de `firmware/`:

```powershell
pio run                       # compila esp32 e d1_r1 (os ambientes padrão)
pio run -e esp32              # compila só o ESP32
pio run -e d1_r1 -t upload    # grava no WeMos D1 R1 (detecta a porta COM)
pio run -e esp32 -t upload --upload-port COM5
pio device monitor -e esp32   # monitor serial a 115200 (mostra quadros binários, não texto)
pio test -e native            # testes unitários no PC
```

No primeiro `pio run`, o PlatformIO baixa as toolchains (algumas centenas de MB), e o build do ESP32
leva uns 7 minutos. Depois disso, cerca de 30 s.

No Windows, se o resumo de memória do build não aparecer ("Firmware metrics can not be shown"),
rode `chcp 65001` no terminal antes.

**Estado verificado (2026-12-08):** `pio run` compila `esp32` e `d1_r1` sem warnings no nosso
código. No ESP32, o firmware usa ~44 KB de RAM (13,6%) e ~660 KB de flash (50%), com o BLE.
`pio test -e native` passa os 30 casos. Falta testar em hardware real.

> O monitor serial mostra bytes binários (quadros COBS), não texto. O dispositivo não imprime logs
> em texto na serial, porque isso misturaria lixo com o protocolo. Os logs saem como eventos `LOG`
> (`0xA1`), que o app exibe.

## Estrutura

```
firmware/
├── platformio.ini          # um projeto, três ambientes (esp32, d1_r1, native)
├── common/                 # biblioteca PlatformIO "carrier-common", usada por todas as placas
│   ├── library.json
│   └── src/
│       ├── carrier/        # núcleo puro em C++17: sem Arduino, testável no PC
│       │   ├── cobs.*          COBS (enquadramento do link do host)
│       │   ├── crc16.*         CRC-16/CCITT-FALSE
│       │   ├── hostlink.*      montar quadros e juntar bytes recebidos em quadros
│       │   ├── packet.*        cabeçalho do pacote de rádio (ler, escrever, salto do repetidor)
│       │   ├── dedup.*         cache de pacotes vistos: (src, msg_id, tipo, frag_idx), 128 entradas, 10 min
│       │   ├── relay.*         regras do repetidor: entregar, retransmitir, atraso por RSSI
│       │   ├── airtime.*       limite de tempo de ar por hora
│       │   ├── neighbors.*     tabela de vizinhos, alimentada pelos BEACONs
│       │   ├── radio_config.*  RadioConfig (14 bytes) e validação para o SX1278
│       │   └── bytes.h         inteiros little-endian
│       └── node/           # runtime Arduino (só compila com ARDUINO definido)
│           ├── node.*          CarrierNode: rádio (RadioLib), fila de TX, comandos do app, BEACON
│           ├── board.h         BoardConfig: pinos, id do nó, capacidades
│           ├── transport.h     interface HostTransport
│           └── serial_transport.h
├── esp32/                  # main.cpp, pins.h e ble_transport.* (NimBLE)
├── esp8266/                # main.cpp e pins.h
└── test/                   # testes Unity do núcleo (rodam no PC)
    ├── test_cobs_crc/
    ├── test_hostlink/
    ├── test_packet/
    ├── test_radio_config/
    └── test_relay/          # deduplicação, regras do repetidor, tempo de ar, vizinhos
```

### Por que um único `platformio.ini`

As duas placas compartilham quase todo o código. Com um projeto só:

- a biblioteca `common/` entra em todas pelo `lib_deps = symlink://common`, sem cópias;
- `pio run` compila tudo de uma vez, e `pio test -e native` testa o núcleo;
- cada ambiente escolhe sua pasta com `build_src_filter` (`+<esp32/>` ou `+<esp8266/>`).

Separar em um projeto por placa duplicaria a configuração e as versões das bibliotecas, sem ganho.

### Regra de ouro do código

Tudo que puder ser testado sem hardware vai para `common/src/carrier/` (C++ puro, sem `Arduino.h`)
e ganha um teste em `test/`. O `node/` só junta as peças com o rádio e os transportes.

## Como o nó funciona

```
           ┌──────────── link do host (COBS + CRC16) ────────────┐
 App ⇄ Serial USB / BLE ⇄ FrameDecoder → handleFrame → fila de TX → SX1278 ~~ ar
                                   ▲                                 │
                    evento RX ─────┘    decideRx ← dedup ← parseHeader ← RxDone
                                              └─ relay: TTL−1, saltos+1, atraso 50–499 ms → fila de TX
```

- **Recepção:** quando o DIO0 sinaliza RxDone, o nó lê o pacote, valida o cabeçalho, consulta o
  cache de duplicados e decide:
  - **entregar ao app** se o `dst` for do app, for broadcast ou for um BEACON;
  - **retransmitir** se o repetidor estiver ligado, o TTL for maior que 0 e o pacote não for só para
    o usuário conectado aqui.
- **Atraso da retransmissão:** de 50 a 499 ms. Quanto mais fraco o sinal recebido, menor o atraso,
  para que o nó mais distante repasse primeiro.
- **Transmissão:** fila de 8 pacotes, um por vez. Antes de transmitir, o nó confere o limite de
  tempo de ar da última hora. O `TX_RESULT` só é enviado ao app depois do TxDone.
- **BEACON:** o primeiro sai de 5 a 30 s depois do boot; os seguintes, a cada 15 min ± 2 min. Vai
  com TTL 0, então só os vizinhos diretos o ouvem e o registram na tabela de vizinhos.
- **App conectado:** o último transporte (serial ou BLE) que enviou um quadro válido vira o app
  ativo, e os eventos (`RX`, `LOG`, `ERROR`) vão para ele. Quando o BLE desconecta, o nó esquece os
  endereços do app.

### Como o firmware aplica a spec, e o que ela ainda não fixa

| Assunto | Comportamento |
|---|---|
| Endereços do `SET_ADDRESSES` (§3.3) | O **1º** é o do usuário: pacotes para ele são entregues e não retransmitidos. Os demais são grupos: entregues **e** retransmitidos. `count = 0` limpa a lista |
| Limite de tempo de ar (§4.3, regra 5) | Constante de build `CARRIER_AIRTIME_LIMIT_MS_PER_HOUR` no `platformio.ini`. Padrão: 360000 ms (10% de uma hora móvel). Ajuste às regras da Anatel |
| BEACON do próprio nó (§4.3, regra 6) | `src = node_id`, `dst = 0xFFFFFFFF`, `msg_id` = contador do nó (começa aleatório), sem ACK e sem cifra. **Escolha do firmware, não fixada na spec:** TTL 0, para só os vizinhos diretos ouvirem |
| `node_id` | ESP32: 4 bytes finais do MAC de fábrica. ESP8266: chip id de 24 bits com `0x8E` no byte alto |
| Potência máxima aceita no `SET_RADIO` | 2 a 17 dBm (saída PA_BOOST do Ra-01). Frequência: 410 a 525 MHz |

## Testes

`pio test -e native` compila e roda no PC os testes de:

- **COBS:** exemplos clássicos, blocos de 254 e 255 bytes, entradas inválidas;
- **CRC-16:** valor de verificação `0x29B1` de "123456789", cálculo incremental;
- **quadros do host:** montagem, leitura em pedaços (como no BLE), CRC errado, lixo e estouro;
- **cabeçalho de rádio:** leitura, escrita, fragmentos, pacotes inválidos, salto do repetidor;
- **RadioConfig:** bytes do padrão e validação;
- **deduplicação:** repetição, chave completa, validade, volta do `millis()`, cache cheio;
- **regras do repetidor:** entregar/retransmitir por destino, TTL, repetidor desligado, sem app;
- **tempo de ar e vizinhos.**

Quando os vetores de `protocol/test-vectors/` existirem (`cobs.json`, `crc16.json`,
`host-frames.json` e `radio-header.json`), os testes devem passar a lê-los também.

## Primeiro teste com hardware

1. Monte duas placas (qualquer combinação), cada uma com seu Ra-01 e antena.
2. Grave o firmware: `pio run -e esp32 -t upload` e/ou `pio run -e d1_r1 -t upload`.
3. Pelo app, ou por um script que fale o protocolo: `HELLO` → `INFO`, depois `SET_ADDRESSES` e
   `TX` com um pacote DATA para o endereço da outra placa. A outra placa deve emitir um evento `RX`.
4. `GET_STATS` mostra `rx`, `tx`, `relayed` e `dup_dropped`. `GET_NEIGHBORS` lista os vizinhos
   depois do primeiro BEACON (até 30 s).

## Pendências

- Script de teste em Python que fale o protocolo pela serial, para testar sem o app.
- Ler os vetores de `protocol/test-vectors/` nos testes, quando existirem.
- *Listen before talk* (CAD do SX1278) antes de transmitir.
- Guardar `RadioConfig` e o estado do repetidor na flash (hoje voltam ao padrão no boot).
- Confirmar frequência, potência e tempo de ar com as regras da Anatel.
