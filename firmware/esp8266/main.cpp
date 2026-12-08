// Carrier no WeMos D1 R1 (ESP8266): link com o app só pela serial USB.
#include <Arduino.h>

#include "node/node.h"
#include "node/serial_transport.h"
#include "pins.h"

using namespace carrier;

namespace {

SerialTransport usb(Serial);
HostTransport* const kTransports[] = {&usb};
CarrierNode node;

uint32_t random32() { return RANDOM_REG32; }  // gerador por hardware do ESP8266

}  // namespace

void setup() {
  BoardConfig board{};
  board.hwId = hw::kEsp8266;
  board.caps = 0;  // sem BLE
  board.pinNss = CARRIER_PIN_NSS;
  board.pinRst = CARRIER_PIN_RST;
  board.pinDio0 = CARRIER_PIN_DIO0;
  board.pinSck = -1;  // SPI de hardware fixo: 14/12/13
  board.pinMiso = -1;
  board.pinMosi = -1;
  // O chip id do ESP8266 tem só 24 bits; o byte alto fixo marca "ESP8266".
  board.nodeId = ESP.getChipId() | (static_cast<uint32_t>(0x8E) << 24);
  board.random32 = random32;

  // Sem rádio, o nó ainda responde ao app (HELLO etc.), mas TX falha com status 6.
  node.begin(board, kTransports, 1);
}

void loop() {
  node.loop();
  yield();
}
