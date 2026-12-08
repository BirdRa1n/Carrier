#include "carrier/cobs.h"

namespace carrier {

size_t cobsEncode(const uint8_t* in, size_t len, uint8_t* out) {
  size_t write = 1;    // próxima posição de dado
  size_t codePos = 0;  // posição do byte de código do bloco atual
  uint8_t code = 1;

  for (size_t i = 0; i < len; ++i) {
    if (in[i] == 0) {
      out[codePos] = code;
      codePos = write++;
      code = 1;
    } else {
      out[write++] = in[i];
      if (++code == 0xFF) {
        out[codePos] = code;
        codePos = write++;
        code = 1;
      }
    }
  }
  out[codePos] = code;
  return write;
}

size_t cobsDecode(const uint8_t* in, size_t len, uint8_t* out) {
  size_t read = 0;
  size_t write = 0;

  while (read < len) {
    uint8_t code = in[read++];
    if (code == 0) return 0;
    for (uint8_t i = 1; i < code; ++i) {
      if (read >= len) return 0;
      uint8_t b = in[read++];
      if (b == 0) return 0;
      out[write++] = b;
    }
    // Um bloco com código < 0xFF termina num zero implícito, exceto no fim.
    if (code != 0xFF && read < len) out[write++] = 0;
  }
  return write;
}

}  // namespace carrier
