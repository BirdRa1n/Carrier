# Ra-01 (SX1278) on the ESP32 DevKit

The pinout used by the firmware in the `esp32` environment (`firmware/esp32/pins.h`). The reference
board is the common ESP32 DevKit (ESP-WROOM-32, 30 or 38 pins, `board = esp32dev` in PlatformIO).
The wiring for the WeMos D1 is in [`WIRING.md`](WIRING.md).

> ⚠️ Power the Ra-01 with **3.3 V only**: at 5 V the module burns out. And screw on the antenna
> before powering the board, because transmitting without an antenna can damage the radio.

## Wiring

| Ra-01 | ESP32 (GPIO) | Function |
|---|---|---|
| 3.3V | 3V3 | Power |
| GND | GND | Ground |
| SCK | 18 | VSPI SCK |
| MISO | 19 | VSPI MISO |
| MOSI | 23 | VSPI MOSI |
| NSS | 5 | VSPI SS (chip select) |
| RST | 27 | Radio reset |
| DIO0 | 26 | Interrupt (RxDone/TxDone) |

DIO1 to DIO5 can be left unconnected.

## Why these pins

- **18/19/23/5** are the ESP32's default VSPI bus pins. With them, SPI runs in hardware and the
  community examples match this wiring.
- **GPIO5 (NSS)** is a *strapping* pin. It has an internal pull-up and is high at boot, which is
  exactly NSS's idle state, so it does not interfere with startup.
- **GPIO27 (RST)** and **GPIO26 (DIO0)** have no boot function, and GPIO26 supports interrupts.
- Pins avoided on purpose:
  - 0, 2, 12 and 15: *strapping* pins that affect boot;
  - 6 to 11: connected to the internal flash;
  - 34 to 39: input only, no pull-up.

## Changing the pinout

Edit `firmware/esp32/pins.h` and rebuild (`pio run -e esp32`). SPI accepts any output GPIO on the
ESP32, but the default VSPI pins are the safest.

## Power

The DevKit's 3.3 V regulator can handle the Ra-01, which draws about 120 mA at the transmit peak at
20 dBm, and less at the default 14 dBm. If the board resets while transmitting, add a 100 µF
capacitor between 3V3 and GND, close to the module.
