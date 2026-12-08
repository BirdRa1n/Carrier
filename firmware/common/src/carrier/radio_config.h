// Parâmetros do rádio (PROTOCOL.md §3.5), com codificação em 14 bytes e
// validação para o SX1278 (módulo Ra-01, 410–525 MHz).
#pragma once

#include <stddef.h>
#include <stdint.h>

namespace carrier {

struct RadioConfig {
  uint32_t freqHz = 433000000UL;
  uint32_t bwHz = 125000UL;
  uint8_t sf = 9;
  uint8_t cr = 5;  // 4/5
  int8_t txPowerDbm = 14;
  uint8_t syncWord = 0x12;
  uint16_t preamble = 8;
};

constexpr size_t kRadioConfigSize = 14;

void encodeRadioConfig(const RadioConfig& c, uint8_t* out);
bool decodeRadioConfig(const uint8_t* in, size_t len, RadioConfig& out);
bool isValidRadioConfig(const RadioConfig& c);

}  // namespace carrier
