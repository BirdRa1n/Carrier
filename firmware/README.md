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
| `d1_r1` | WeMos D1 R1 ou R2 (ESP8266) + Ra-01 | Só serial USB (o ESP8266 não tem Bluetooth) | [`esp8266/pins.h`](esp8266/pins.h) (as duas serigrafias) e [`hardware/WIRING.md`](../hardware/WIRING.md) |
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
`pio test -e native` passa os 30 casos. Em hardware real, `tools/carrier_serial.py test` passou
entre um WeMos D1 R2 e um ESP32 DevKit, ambos com Ra-01, na mesma mesa: 6 mensagens em SF9, com
248 ms no ar, RSSI de −39 a −42 dBm, SNR de 10 a 14 dB e a deduplicação confirmada. Nas duas placas,
o DIO0 chega pela interrupção, sem precisar da leitura de reserva via SPI.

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
├── tools/carrier_serial.py # testa as placas pela serial, sem o app
├── diag/dio0_finder/       # diagnóstico: em qual GPIO o DIO0 do Ra-01 está ligado (env d1_r1_dio0_finder)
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

- **Eventos do rádio:** chegam pela interrupção do DIO0 e, como reserva, pela leitura do registrador
  de IRQ do SX1278 via SPI a cada 5 ms. Assim o nó funciona mesmo com o fio do DIO0 solto ou no pino
  errado. Nesse caso, ele avisa uma vez por LOG: "DIO0 sem sinal no GPIOx: usando leitura por SPI".
- **Recepção:** quando o rádio sinaliza RxDone, o nó lê o pacote, valida o cabeçalho, consulta o
  cache de duplicados e decide:
  - **entregar ao app** se o `dst` for do app, for broadcast ou for um BEACON;
  - **retransmitir** se o repetidor estiver ligado, o TTL for maior que 0 e o pacote não for só para
    o usuário conectado aqui;
  - se o pacote for **repetido**, descartar e contar em `dup_dropped`. A exceção é a cópia para o
    usuário conectado (1º endereço de `SET_ADDRESSES`): ela é entregue ao app de novo, para ele
    reconfirmar quando o ACK se perdeu, e nunca é retransmitida.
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

## Testar pela serial, sem o app: `tools/carrier_serial.py`

Um script Python que fala o protocolo do link do host. Só precisa do `pyserial`, que já vem com o
PlatformIO (ou `python -m pip install pyserial`). Rode dentro de `firmware/`:

```powershell
python tools/carrier_serial.py selftest                 # confere o próprio script, sem hardware
python tools/carrier_serial.py ports                    # lista as portas COM
python tools/carrier_serial.py info COM4                # HELLO + configuração do rádio
python tools/carrier_serial.py stats COM4
python tools/carrier_serial.py neighbors COM4
python tools/carrier_serial.py radio COM4 --sf 7        # muda o rádio (volta ao padrão no boot)
python tools/carrier_serial.py relay COM4 off
python tools/carrier_serial.py listen COM5 --addr B0000002
python tools/carrier_serial.py send COM4 --src A0000001 --dst B0000002 "olá"
python tools/carrier_serial.py test COM4 COM5           # teste ponta a ponta entre duas placas
```

- `test` liga as duas placas ao mesmo tempo e faz o seguinte:
  - confere a versão do protocolo e a configuração do rádio;
  - manda 3 mensagens em cada sentido, mostrando o tempo de ar, o RSSI e o SNR;
  - verifica se uma cópia repetida para um grupo é descartada pela deduplicação e se a cópia
    repetida para o endereço do usuário é entregue de novo (PROTOCOL.md §4.3, regra 2).
  
  Termina com `RESULTADO: tudo certo` (código de saída 0) ou com a lista das falhas.
- Abrir a porta reinicia o ESP (DTR/RTS), e o script espera 2 s pelo boot. Use `--no-reset` para
  não reiniciar, e `-v` para ver cada quadro trocado.
- **O texto vai em claro** (flag `ENCRYPTED` desligada), só para testar o rádio. Os apps de verdade
  sempre cifram (PROTOCOL.md §5).
- A porta precisa estar livre: feche monitores seriais (VS Code, Arduino IDE) antes de rodar o
  script ou de gravar o firmware.

## Primeiro teste com hardware

1. Monte duas placas (qualquer combinação), cada uma com seu Ra-01 e antena.
2. Grave o firmware: `pio run -e esp32 -t upload` e/ou `pio run -e d1_r1 -t upload`.
3. Rode `python tools/carrier_serial.py test COMx COMy`.
4. Para ver os vizinhos, espere o primeiro BEACON (até 30 s depois do boot) e rode `neighbors`.

### Problemas comuns

| Sintoma | Causa | Solução |
|---|---|---|
| WeMos não grava ("No serial data received") e, a 74880 baud, mostra `boot mode:(2,6)` + `Fatal exception (0)` | Algo puxa o **GPIO2** para baixo no boot. Normalmente é o DIO0 do Ra-01 ligado no pino errado: na **D1 R2** (marcação `SCL/D1`, `SDA/D2`), o "D4" é o GPIO2; na R1 antiga, o GPIO2 é o D9/TX1 | Ligue o DIO0 no GPIO4: `SDA/D2` na R2, `D4/D14/SDA` na R1. O boot certo mostra `boot mode:(3,6)` ou `(3,7)`. Veja as duas serigrafias em `esp8266/pins.h` |
| `boot mode:(7,x)` | GPIO15 (NSS) em nível alto no boot | Passe o NSS para o GPIO5 e compile com `-D CARRIER_D1_NSS_GPIO5` |
| LOG "DIO0 sem sinal no GPIOx" | O DIO0 não chega ao pino configurado: mau contato, pino errado ou jumper com defeito | O nó segue funcionando pela leitura via SPI. Confira o fio, ou rode o diagnóstico abaixo |

**Diagnóstico do DIO0 no WeMos:** `pio run -e d1_r1_dio0_finder -t upload`. Depois, abra a serial
a 115200 baud logo após o reset. O programa faz o rádio sinalizar no DIO0 (TxDone) e no DIO1
(RxTimeout) e informa qual dos GPIOs 0, 2, 4 e 5 acompanhou cada sinal. Em seguida, grave de novo
o firmware normal (`pio run -e d1_r1 -t upload`).
| "Acesso negado" ao abrir a porta | Outro programa está com a porta aberta (monitor serial ou software que varre portas COM) | Feche o programa. O `carrier_serial.py` tenta de novo por 15 s |

### Drivers USB no Windows

| Chip USB da placa | Placa típica | Driver |
|---|---|---|
| CH340 (`VID_1A86`) | WeMos D1 R1 | Normalmente já vem no Windows |
| CP2102 (`VID_10C4`) | ESP32 DevKit | "CP210x Universal Windows Driver", da Silicon Labs |

Se a placa não aparecer em `ports`, abra o Gerenciador de Dispositivos. Um item com aviso amarelo
(ex.: "CP2102 USB to UART Bridge Controller") indica que falta o driver.

## Pendências

- Ler os vetores de `protocol/test-vectors/` nos testes, quando existirem.
- *Listen before talk* (CAD do SX1278) antes de transmitir.
- Guardar `RadioConfig` e o estado do repetidor na flash (hoje voltam ao padrão no boot).
- Confirmar frequência, potência e tempo de ar com as regras da Anatel.
