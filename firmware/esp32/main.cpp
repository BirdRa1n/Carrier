// Carrier no ESP32: link com o app pela serial USB e por BLE.
#include <Arduino.h>
#include <esp_random.h>

#include "ble_transport.h"
#include "node/node.h"
#include "node/serial_transport.h"
#include "pins.h"

using namespace carrier;

namespace {

SerialTransport usb(Serial);
BleTransport ble("Carrier");
HostTransport* const kTransports[] = {&usb, &ble};
CarrierNode node;

uint32_t random32() { return esp_random(); }

uint32_t nodeIdFromMac() {
  // Os 4 bytes finais do MAC de fábrica identificam o nó.
  uint64_t mac = ESP.getEfuseMac();
  return static_cast<uint32_t>(mac >> 16);
}

}  // namespace

void setup() {
  BoardConfig board{};
  board.hwId = hw::kEsp32;
  board.caps = caps::kBle;
  board.pinNss = CARRIER_PIN_NSS;
  board.pinRst = CARRIER_PIN_RST;
  board.pinDio0 = CARRIER_PIN_DIO0;
  board.pinSck = CARRIER_PIN_SCK;
  board.pinMiso = CARRIER_PIN_MISO;
  board.pinMosi = CARRIER_PIN_MOSI;
  board.nodeId = nodeIdFromMac();
  board.random32 = random32;

  // Sem rádio, o nó ainda responde ao app (HELLO etc.), mas TX falha com status 6.
  node.begin(board, kTransports, 2);
}

void loop() {
  node.loop();
  delay(1);
}
