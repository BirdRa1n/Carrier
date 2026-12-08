# Ligações do Ra-01 (SX1278, 433 MHz)

> ⚠️ O Ra-01 aceita **só 3,3 V**. Ligá-lo ao pino de 5 V queima o módulo.
> ⚠️ Rosqueie a **antena antes de ligar**. Transmitir sem antena pode danificar o rádio.

## WeMos D1 R1 (ESP8266)

| Ra-01 | WeMos D1 R1 (marcação na placa) | GPIO |
|---|---|---|
| 3.3V | 3V3 | — |
| GND | GND | — |
| SCK | D13/SCK (D5) | 14 |
| MISO | D12/MISO (D6) | 12 |
| MOSI | D11/MOSI (D7) | 13 |
| NSS | D10/SS (D8) | 15 |
| RST | D2 | 16 |
| DIO0 | D4/D14/SDA | 4 |

DIO1 a DIO5 podem ficar desligados.

**Observações:**

- Na D1 R1, cada pino tem dois nomes impressos. No código, use sempre o número do **GPIO**.
- Se a placa não iniciar com o módulo ligado, o culpado é o GPIO15 (NSS), que precisa estar em
  nível baixo no boot. Passe o NSS para o **GPIO5** (D3/D15/SCL) e ajuste o firmware.
- O ESP8266 **não tem Bluetooth**: a ligação com o app é só pela serial USB.

## ESP32

A pinagem do ESP32 será documentada pela parte de firmware, num arquivo próprio nesta pasta.

## Regras comuns

- Os dois aparelhos precisam usar a mesma frequência e os mesmos parâmetros de rádio
  (`protocol/PROTOCOL.md` §3.5).
- Confira as regras da Anatel de potência e tempo de ar na faixa de 433 MHz.
