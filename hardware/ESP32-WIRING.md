# Ra-01 (SX1278) no ESP32 DevKit

Pinagem usada pelo firmware no ambiente `esp32` (`firmware/esp32/pins.h`). A placa de referência é
o ESP32 DevKit comum (ESP-WROOM-32, 30 ou 38 pinos, `board = esp32dev` no PlatformIO). A ligação no
WeMos D1 R1 está em [`WIRING.md`](WIRING.md).

> ⚠️ Alimente o Ra-01 **só com 3,3 V**: no 5 V o módulo queima. E rosqueie a antena antes de ligar a
> placa, porque transmitir sem antena pode danificar o rádio.

## Ligações

| Ra-01 | ESP32 (GPIO) | Função |
|---|---|---|
| 3.3V | 3V3 | Alimentação |
| GND | GND | Terra |
| SCK | 18 | VSPI SCK |
| MISO | 19 | VSPI MISO |
| MOSI | 23 | VSPI MOSI |
| NSS | 5 | VSPI SS (seleção do chip) |
| RST | 27 | Reset do rádio |
| DIO0 | 26 | Interrupção (RxDone/TxDone) |

DIO1 a DIO5 podem ficar desligados.

## Por que esses pinos

- **18/19/23/5** são os pinos padrão do barramento VSPI do ESP32. Com eles, o SPI funciona por
  hardware e os exemplos da comunidade batem com esta ligação.
- **GPIO5 (NSS)** é um pino de *strapping*. Ele tem pull-up interno e fica em nível alto no boot,
  que é exatamente o estado de repouso do NSS. Por isso não atrapalha a inicialização.
- **GPIO27 (RST)** e **GPIO26 (DIO0)** não têm função no boot, e o 26 aceita interrupção.
- Pinos evitados de propósito:
  - 0, 2, 12 e 15: *strapping* com efeito no boot;
  - 6 a 11: ligados à flash interna;
  - 34 a 39: só entrada, sem pull-up.

## Mudar a pinagem

Edite `firmware/esp32/pins.h` e recompile (`pio run -e esp32`). O SPI aceita qualquer GPIO de
saída no ESP32, mas os pinos VSPI padrão são os mais seguros.

## Alimentação

O regulador de 3,3 V do DevKit aguenta o Ra-01, que consome cerca de 120 mA no pico de transmissão
a 20 dBm, e menos nos 14 dBm padrão. Se a placa reiniciar ao transmitir, ponha um capacitor de
100 µF entre o 3V3 e o GND, perto do módulo.
