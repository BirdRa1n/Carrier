// COBS (Consistent Overhead Byte Stuffing).
// Remove todos os bytes 0x00 de um bloco, para que 0x00 possa delimitar quadros
// no link serial/BLE entre o app e o dispositivo.
#pragma once

#include <stddef.h>
#include <stdint.h>

namespace carrier {

// Maior tamanho codificado possível para `len` bytes de entrada (sem o 0x00 final).
constexpr size_t cobsMaxEncodedSize(size_t len) { return len + (len / 254) + 1; }

// Codifica `len` bytes de `in` em `out`. `out` precisa ter cobsMaxEncodedSize(len)
// bytes. Não escreve o delimitador 0x00. Retorna o tamanho escrito.
size_t cobsEncode(const uint8_t* in, size_t len, uint8_t* out);

// Decodifica `len` bytes de `in` (sem o delimitador) em `out`, que precisa ter
// pelo menos `len` bytes. Retorna o tamanho decodificado, ou 0 se a entrada
// for inválida (contém 0x00 ou um código aponta além do fim).
size_t cobsDecode(const uint8_t* in, size_t len, uint8_t* out);

}  // namespace carrier
