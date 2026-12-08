# Ra-01 wiring (SX1278, 433 MHz)

> ⚠️ The Ra-01 takes **3.3 V only**. Connecting it to the 5 V pin destroys the module.
>
> ⚠️ Screw on the **antenna before powering up**. Transmitting without an antenna can damage the radio.

## WeMos D1 (ESP8266, Arduino Uno form factor)

There are two silkscreens of the Uno-shaped WeMos D1, and **the same "Dx" name maps to different
GPIOs** on each one. Find out which one you have before wiring:

- **D1 R2** (the most common today, including the "lonely binary" boards): D1 mini-style labels,
  with `SCL/D1`, `SDA/D2`, `SS/D8`, `SCK/D5`.
- **D1 R1** (older): Arduino-style labels, with `D10/SS`, `D13/SCK`, `D3/D15/SCL`.

| Ra-01 | GPIO | D1 R2 (board label) | Older D1 R1 (board label) |
|---|---|---|---|
| 3.3V | — | 3V3 | 3V3 |
| GND | — | GND | GND |
| SCK | 14 | SCK/D5 | D13/SCK |
| MISO | 12 | MISO/D6 | D12/MISO |
| MOSI | 13 | MOSI/D7 | D11/MOSI |
| NSS | 15 | SS/D8 | D10/SS |
| RST | 16 | D0 | D2 |
| DIO0 | 4 | SDA/D2 | D4/D14/SDA |

DIO1 to DIO5 can be left unconnected. The firmware uses the same GPIOs on both boards
(`firmware/esp8266/pins.h`).

**Notes:**

- In code, always use the **GPIO** number, never the "Dx" name.
- On the R2, `D4` is GPIO2 and `D3` is GPIO0, the pins that decide the boot mode. Following the R1
  table on an R2 wires DIO0 to GPIO2, and the board hangs at boot with `boot mode:(2,6)` (or `(1,6)`).
- If the board does not start with the module connected, the culprit is GPIO15 (NSS), which must be
  low at boot. Move NSS to **GPIO5** (R2: `SCL/D1`; R1: `D3/D15/SCL`) and build the firmware with
  `-D CARRIER_D1_NSS_GPIO5`.
- The ESP8266 **has no Bluetooth**: the link to the app is USB serial only.

## ESP32

See [`ESP32-WIRING.md`](ESP32-WIRING.md).

## Common rules

- Both devices must use the same frequency and the same radio parameters
  (`protocol/PROTOCOL.md` §3.5).
- Check the Anatel rules (or your local regulator's) on power and airtime in the 433 MHz band.
