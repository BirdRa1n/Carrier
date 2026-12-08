# Ligações do Ra-01 (SX1278, 433 MHz)

> ⚠️ O Ra-01 aceita **só 3,3 V**. Ligá-lo ao pino de 5 V queima o módulo.
> ⚠️ Rosqueie a **antena antes de ligar**. Transmitir sem antena pode danificar o rádio.

## WeMos D1 (ESP8266, formato Arduino Uno)

Existem duas serigrafias de WeMos D1 no formato Uno, e **o mesmo nome "Dx" leva a GPIOs
diferentes** em cada uma. Descubra qual é a sua antes de ligar:

- **D1 R2** (a mais comum hoje, inclusive as "lonely binary"): marcação no estilo D1 mini, com
  `SCL/D1`, `SDA/D2`, `SS/D8`, `SCK/D5`.
- **D1 R1** (antiga): marcação no estilo Arduino, com `D10/SS`, `D13/SCK`, `D3/D15/SCL`.

| Ra-01 | GPIO | D1 R2 (marcação na placa) | D1 R1 antiga (marcação na placa) |
|---|---|---|---|
| 3.3V | — | 3V3 | 3V3 |
| GND | — | GND | GND |
| SCK | 14 | SCK/D5 | D13/SCK |
| MISO | 12 | MISO/D6 | D12/MISO |
| MOSI | 13 | MOSI/D7 | D11/MOSI |
| NSS | 15 | SS/D8 | D10/SS |
| RST | 16 | D0 | D2 |
| DIO0 | 4 | SDA/D2 | D4/D14/SDA |

DIO1 a DIO5 podem ficar desligados. O firmware usa os mesmos GPIOs nas duas placas
(`firmware/esp8266/pins.h`).

**Observações:**

- No código, use sempre o número do **GPIO**, nunca o nome "Dx".
- Na R2, `D4` é o GPIO2 e `D3` é o GPIO0, pinos que decidem o modo de boot. Seguir a tabela da
  R1 numa R2 liga o DIO0 no GPIO2 e a placa trava no boot com `boot mode:(2,6)` (ou `(1,6)`).
- Se a placa não iniciar com o módulo ligado, o culpado é o GPIO15 (NSS), que precisa estar em
  nível baixo no boot. Passe o NSS para o **GPIO5** (R2: `SCL/D1`; R1: `D3/D15/SCL`) e compile o
  firmware com `-D CARRIER_D1_NSS_GPIO5`.
- O ESP8266 **não tem Bluetooth**: a ligação com o app é só pela serial USB.

## ESP32

Veja [`ESP32-WIRING.md`](ESP32-WIRING.md).

## Regras comuns

- Os dois aparelhos precisam usar a mesma frequência e os mesmos parâmetros de rádio
  (`protocol/PROTOCOL.md` §3.5).
- Confira as regras da Anatel de potência e tempo de ar na faixa de 433 MHz.
