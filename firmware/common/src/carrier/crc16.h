// CRC-16/CCITT-FALSE: polinômio 0x1021, valor inicial 0xFFFF, sem reflexão,
// sem XOR final. Valor de verificação de "123456789" = 0x29B1.
#pragma once

#include <stddef.h>
#include <stdint.h>

namespace carrier {

uint16_t crc16(const uint8_t* data, size_t len, uint16_t crc = 0xFFFF);

}  // namespace carrier
