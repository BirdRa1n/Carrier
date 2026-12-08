// O que cada placa informa ao nó: pinos do Ra-01, identificação e funções
// que dependem do chip.
#pragma once

#include <stdint.h>

namespace carrier {

namespace hw {
constexpr uint8_t kEsp32 = 1;
constexpr uint8_t kEsp8266 = 2;
}  // namespace hw

namespace caps {
constexpr uint8_t kBle = 0x01;
constexpr uint8_t kRelay = 0x02;
}  // namespace caps

struct BoardConfig {
  uint8_t hwId;
  uint8_t caps;
  // Pinos do Ra-01 (GPIO). SCK/MISO/MOSI < 0 = SPI padrão da placa.
  int8_t pinNss;
  int8_t pinRst;
  int8_t pinDio0;
  int8_t pinSck;
  int8_t pinMiso;
  int8_t pinMosi;
  uint32_t nodeId;
  uint32_t (*random32)();
};

}  // namespace carrier
