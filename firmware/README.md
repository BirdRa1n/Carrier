# Carrier firmware

Firmware for Carrier's LoRa devices: a **modem + relay**. The device receives ready-made packets
from the app, transmits them over the radio, delivers to the app the packets addressed to it, and
relays the rest across the mesh.

**The device never stores keys and never decrypts anything.** It reads only the packet's cleartext
header (version/type, flags, TTL, source, destination and msg id) to deduplicate and relay. All
cryptography lives in the apps.

The byte-level specification, for both the app link and the radio, is in
[`protocol/PROTOCOL.md`](../protocol/PROTOCOL.md). It is the source of truth: if the code and the
spec disagree, the code is wrong.

> **Getting the firmware.** Prebuilt firmware images will be published on the project website.
> <!-- TODO: add the project website URL once it exists. --> Until then, build and flash it from
> source with the commands below.

## Boards

| Environment | Board | Link to the app | Pinout |
|---|---|---|---|
| `esp32` | ESP32 DevKit (`esp32dev`) + Ra-01 | USB serial and BLE | [`hardware/ESP32-WIRING.md`](../hardware/ESP32-WIRING.md) |
| `d1_r1` | WeMos D1 R1 or R2 (ESP8266) + Ra-01 | USB serial only (the ESP8266 has no Bluetooth) | [`esp8266/pins.h`](esp8266/pins.h) (both silkscreens) and [`hardware/WIRING.md`](../hardware/WIRING.md) |
| `native` | Your PC | — | Unit tests only |

## Tools

- **[PlatformIO](https://platformio.org/)** as the build system. It downloads the toolchains and
  libraries on its own, builds several boards from a single project and runs tests on the PC.
- **Arduino framework.**
  - On the ESP32, through the [pioarduino](https://github.com/pioarduino/platform-espressif32)
    platform, which ships Arduino core 3.x. PlatformIO's official `espressif32` platform stopped at
    core 2.x.
  - On the ESP8266, through the official `espressif8266` platform.
- **[RadioLib](https://github.com/jgromes/RadioLib)** for the Ra-01's SX1278. It is more complete
  and better maintained than Sandeep Mistry's "LoRa" library, and it supports other radios (SX126x,
  LR11x0) if the hardware changes.
- **[NimBLE-Arduino](https://github.com/h2zero/NimBLE-Arduino)** for BLE on the ESP32. It uses much
  less RAM and flash than the default Bluedroid stack.
- **Unity** for the unit tests (`pio test`).

### Installing on Windows

1. Python 3.10 or newer: `winget install Python.Python.3.12`
2. PlatformIO Core: `python -m pip install --user platformio`. `pio.exe` ends up in
   `%APPDATA%\Python\Python312\Scripts`; add that folder to your `PATH`.
3. For the tests on the PC (`native`), a GCC/G++ on the `PATH`, for example MinGW-w64:
   `winget install BrechtSanders.WinLibs.POSIX.UCRT`

Alternatively, the **PlatformIO IDE** extension for VS Code installs all of this for you. Open the
`firmware/` folder as the project.

## Commands

Run them inside `firmware/`:

```powershell
pio run                       # builds esp32 and d1_r1 (the default environments)
pio run -e esp32              # builds the ESP32 only
pio run -e d1_r1 -t upload    # flashes the WeMos D1 R1 (detects the COM port)
pio run -e esp32 -t upload --upload-port COM5
pio device monitor -e esp32   # serial monitor at 115200 (shows binary frames, not text)
pio test -e native            # unit tests on the PC
```

On the first `pio run`, PlatformIO downloads the toolchains (a few hundred MB), and the ESP32 build
takes about 7 minutes. After that, about 30 s.

On Windows, if the build's memory summary does not show up ("Firmware metrics can not be shown"),
run `chcp 65001` in the terminal first.

**Verified state (2026-12-08):** `pio run` builds `esp32` and `d1_r1` with no warnings in our code.
On the ESP32, the firmware uses ~44 KB of RAM (13.6%) and ~660 KB of flash (50%), including BLE.
`pio test -e native` passes all 30 cases. On real hardware, `tools/carrier_serial.py test` passed
between a WeMos D1 R2 and an ESP32 DevKit, both with a Ra-01, on the same desk: 6 messages at SF9,
248 ms on air, RSSI from −39 to −42 dBm, SNR from 10 to 14 dB, and deduplication confirmed. On both
boards, DIO0 arrives through the interrupt, without needing the SPI polling fallback.

> The serial monitor shows binary bytes (COBS frames), not text. The device does not print text
> logs on the serial port, because that would mix garbage into the protocol. Logs are sent as `LOG`
> events (`0xA1`), which the app displays.

## Layout

```
firmware/
├── platformio.ini          # one project, three environments (esp32, d1_r1, native)
├── common/                 # "carrier-common" PlatformIO library, used by every board
│   ├── library.json
│   └── src/
│       ├── carrier/        # pure C++17 core: no Arduino, testable on the PC
│       │   ├── cobs.*          COBS (host link framing)
│       │   ├── crc16.*         CRC-16/CCITT-FALSE
│       │   ├── hostlink.*      build frames and assemble received bytes into frames
│       │   ├── packet.*        radio packet header (read, write, relay hop)
│       │   ├── dedup.*         cache of seen packets: (src, msg_id, type, frag_idx), 128 entries, 10 min
│       │   ├── relay.*         relay rules: deliver, relay, RSSI-based delay
│       │   ├── airtime.*       hourly airtime limit
│       │   ├── neighbors.*     neighbour table, fed by BEACONs
│       │   ├── radio_config.*  RadioConfig (14 bytes) and validation for the SX1278
│       │   └── bytes.h         little-endian integers
│       └── node/           # Arduino runtime (only builds with ARDUINO defined)
│           ├── node.*          CarrierNode: radio (RadioLib), TX queue, app commands, BEACON
│           ├── board.h         BoardConfig: pins, node id, capabilities
│           ├── transport.h     HostTransport interface
│           └── serial_transport.h
├── esp32/                  # main.cpp, pins.h and ble_transport.* (NimBLE)
├── esp8266/                # main.cpp and pins.h
├── tools/carrier_serial.py # tests the boards over serial, without the app
├── diag/dio0_finder/       # diagnostic: which GPIO the Ra-01's DIO0 is wired to (env d1_r1_dio0_finder)
└── test/                   # Unity tests for the core (run on the PC)
    ├── test_cobs_crc/
    ├── test_hostlink/
    ├── test_packet/
    ├── test_radio_config/
    └── test_relay/          # deduplication, relay rules, airtime, neighbours
```

### Why a single `platformio.ini`

The two boards share almost all of their code. With a single project:

- the `common/` library is pulled into every board through `lib_deps = symlink://common`, with no
  copies;
- `pio run` builds everything at once, and `pio test -e native` tests the core;
- each environment picks its folder with `build_src_filter` (`+<esp32/>` or `+<esp8266/>`).

Splitting into one project per board would duplicate the configuration and library versions, with
no benefit.

### Golden rule for the code

Everything that can be tested without hardware goes into `common/src/carrier/` (pure C++, no
`Arduino.h`) and gets a test in `test/`. `node/` only wires the pieces to the radio and the
transports.

## How the node works

```
           ┌────────────── host link (COBS + CRC16) ──────────────┐
 App ⇄ USB serial / BLE ⇄ FrameDecoder → handleFrame → TX queue → SX1278 ~~ air
                                   ▲                                 │
                       RX event ───┘    decideRx ← dedup ← parseHeader ← RxDone
                                              └─ relay: TTL−1, hops+1, 50–499 ms delay → TX queue
```

- **Radio events:** they arrive through the DIO0 interrupt and, as a fallback, by polling the
  SX1278's IRQ register over SPI every 5 ms. This way the node works even if the DIO0 wire is loose
  or on the wrong pin. In that case it warns once with a LOG event: "DIO0 sem sinal no GPIOx: usando
  leitura por SPI" (*no signal on DIO0 at GPIOx: using SPI polling*).
- **Receiving:** when the radio signals RxDone, the node reads the packet, validates the header,
  checks the duplicate cache and decides:
  - **deliver to the app** if `dst` belongs to the app, is broadcast or is a BEACON;
  - **relay** if relaying is on, the TTL is greater than 0, and the packet is not solely for the
    user connected here;
  - if the packet is a **duplicate**, discard it and count it in `dup_dropped`. The exception is a
    copy for the connected user (the 1st address in `SET_ADDRESSES`): it is delivered to the app
    again, so the app can re-acknowledge when the ACK was lost, and it is never relayed.
- **Relay delay:** from 50 to 499 ms. The weaker the received signal, the shorter the delay, so the
  most distant node forwards first.
- **Transmitting:** a queue of 8 packets, one at a time. Before transmitting, the node checks the
  airtime limit for the last hour. `TX_RESULT` is sent to the app only after TxDone.
- **BEACON:** the first one goes out 5 to 30 s after boot; the following ones every 15 min ± 2 min.
  It is sent with TTL 0, so only direct neighbours hear it and record it in their neighbour table.
- **Connected app:** the last transport (serial or BLE) that sent a valid frame becomes the active
  app, and events (`RX`, `LOG`, `ERROR`) go to it. When BLE disconnects, the node forgets the app's
  addresses.

### How the firmware applies the spec, and what the spec does not pin down yet

| Topic | Behaviour |
|---|---|
| `SET_ADDRESSES` addresses (§3.3) | The **1st** is the user's: packets for it are delivered and not relayed. The others are groups: delivered **and** relayed. `count = 0` clears the list |
| Airtime limit (§4.3, rule 5) | Build-time constant `CARRIER_AIRTIME_LIMIT_MS_PER_HOUR` in `platformio.ini`. Default: 360000 ms (10% of a rolling hour). Adjust it to the Anatel rules (or your local regulator's) |
| The node's own BEACON (§4.3, rule 6) | `src = node_id`, `dst = 0xFFFFFFFF`, `msg_id` = node counter (starts at a random value), no ACK and no encryption. **Firmware choice, not fixed by the spec:** TTL 0, so only direct neighbours hear it |
| `node_id` | ESP32: last 4 bytes of the factory MAC. ESP8266: 24-bit chip id with `0x8E` in the high byte |
| Maximum power accepted by `SET_RADIO` | 2 to 17 dBm (the Ra-01's PA_BOOST output). Frequency: 410 to 525 MHz |

## Tests

`pio test -e native` builds and runs on the PC the tests for:

- **COBS:** classic examples, 254- and 255-byte blocks, invalid inputs;
- **CRC-16:** check value `0x29B1` for "123456789", incremental computation;
- **host frames:** building, reading in chunks (as over BLE), bad CRC, garbage and overflow;
- **radio header:** reading, writing, fragments, invalid packets, relay hop;
- **RadioConfig:** default bytes and validation;
- **deduplication:** repetition, full key, expiry, `millis()` wrap-around, full cache;
- **relay rules:** deliver/relay by destination, TTL, relay off, no app;
- **airtime and neighbours.**

Once the vectors in `protocol/test-vectors/` exist (`cobs.json`, `crc16.json`, `host-frames.json`
and `radio-header.json`), the tests should read them too.

## Testing over serial without the app: `tools/carrier_serial.py`

A Python script that speaks the host link protocol. It needs only `pyserial`, which ships with
PlatformIO (or `python -m pip install pyserial`). Run it inside `firmware/`:

```powershell
python tools/carrier_serial.py selftest                 # checks the script itself, no hardware
python tools/carrier_serial.py ports                    # lists the COM ports
python tools/carrier_serial.py info COM4                # HELLO + radio configuration
python tools/carrier_serial.py stats COM4
python tools/carrier_serial.py neighbors COM4
python tools/carrier_serial.py radio COM4 --sf 7        # changes the radio (back to default on boot)
python tools/carrier_serial.py relay COM4 off
python tools/carrier_serial.py listen COM5 --addr B0000002
python tools/carrier_serial.py send COM4 --src A0000001 --dst B0000002 "olá"
python tools/carrier_serial.py test COM4 COM5           # end-to-end test between two boards
```

- `test` opens both boards at the same time and:
  - checks the protocol version and the radio configuration;
  - sends 3 messages in each direction, showing the airtime, RSSI and SNR;
  - checks that a duplicate for a group is discarded by deduplication, and that a duplicate for the
    user's address is delivered again (PROTOCOL.md §4.3, rule 2).

  It ends with `RESULTADO: tudo certo` (*RESULT: all good*, exit code 0) or with the list of
  failures.
- Opening the port resets the ESP (DTR/RTS), and the script waits 2 s for it to boot. Use
  `--no-reset` to avoid the reset, and `-v` to see every frame exchanged.
- **The text is sent in cleartext** (`ENCRYPTED` flag off), only to test the radio. The real apps
  always encrypt (PROTOCOL.md §5).
- The port must be free: close serial monitors (VS Code, Arduino IDE) before running the script or
  flashing the firmware.

## First hardware test

1. Assemble two boards (any combination), each with its own Ra-01 and antenna.
2. Flash the firmware: `pio run -e esp32 -t upload` and/or `pio run -e d1_r1 -t upload`.
3. Run `python tools/carrier_serial.py test COMx COMy`.
4. To see the neighbours, wait for the first BEACON (up to 30 s after boot) and run `neighbors`.

### Troubleshooting

| Symptom | Cause | Fix |
|---|---|---|
| The WeMos won't flash ("No serial data received") and, at 74880 baud, shows `boot mode:(2,6)` + `Fatal exception (0)` | Something pulls **GPIO2** low at boot. Usually it is the Ra-01's DIO0 wired to the wrong pin: on the **D1 R2** (labelled `SCL/D1`, `SDA/D2`), "D4" is GPIO2; on the older R1, GPIO2 is D9/TX1 | Wire DIO0 to GPIO4: `SDA/D2` on the R2, `D4/D14/SDA` on the R1. A correct boot shows `boot mode:(3,6)` or `(3,7)`. Both silkscreens are listed in `esp8266/pins.h` |
| `boot mode:(7,x)` | GPIO15 (NSS) high at boot | Move NSS to GPIO5 and build with `-D CARRIER_D1_NSS_GPIO5` |
| LOG "DIO0 sem sinal no GPIOx" (*no signal on DIO0*) | DIO0 does not reach the configured pin: bad contact, wrong pin or faulty jumper | The node keeps working through SPI polling. Check the wire, or run the diagnostic below |
| "Acesso negado" (*Access is denied*) when opening the port | Another program has the port open (a serial monitor or software that scans COM ports) | Close that program. `carrier_serial.py` retries for 15 s |

**DIO0 diagnostic on the WeMos:** `pio run -e d1_r1_dio0_finder -t upload`. Then open the serial
port at 115200 baud right after the reset. The program makes the radio signal on DIO0 (TxDone) and
on DIO1 (RxTimeout), and reports which of GPIOs 0, 2, 4 and 5 followed each signal. Afterwards,
flash the normal firmware again (`pio run -e d1_r1 -t upload`).

### USB drivers on Windows

| Board's USB chip | Typical board | Driver |
|---|---|---|
| CH340 (`VID_1A86`) | WeMos D1 R1 | Usually already included in Windows |
| CP2102 (`VID_10C4`) | ESP32 DevKit | "CP210x Universal Windows Driver", from Silicon Labs |

If the board does not show up in `ports`, open Device Manager. An entry with a yellow warning (e.g.
"CP2102 USB to UART Bridge Controller") means the driver is missing.

## To do

- Read the vectors in `protocol/test-vectors/` in the tests, once they exist.
- *Listen before talk* (SX1278 CAD) before transmitting.
- Store `RadioConfig` and the relay state in flash (today they go back to the defaults on boot).
- Confirm frequency, power and airtime against the Anatel rules.
