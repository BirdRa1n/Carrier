// Cabeçalho em claro do pacote de rádio (PROTOCOL.md §4.1). O firmware lê só
// isto: o corpo é cifrado pelos apps e nunca é aberto aqui.
#pragma once

#include <stddef.h>
#include <stdint.h>

namespace carrier {

constexpr uint8_t kProtocolVersion = 0;
constexpr size_t kMaxRadioPacket = 255;
constexpr size_t kHeaderSize = 15;
constexpr size_t kFragFieldsSize = 2;
constexpr uint32_t kBroadcast = 0xFFFFFFFFUL;
constexpr uint8_t kDefaultTtl = 3;
constexpr uint8_t kMaxTtl = 15;

enum class PacketType : uint8_t {
  Data = 0x1,
  Ack = 0x2,
  Beacon = 0x3,
};

namespace flags {
constexpr uint8_t kAckReq = 0x01;
constexpr uint8_t kFrag = 0x02;
constexpr uint8_t kEncrypted = 0x04;
}  // namespace flags

struct RadioHeader {
  uint8_t version;
  uint8_t type;  // PacketType, mas guardado cru para aceitar tipos reservados
  uint8_t flags;
  uint8_t ttl;
  uint8_t hops;
  uint32_t src;
  uint32_t dst;
  uint32_t msgId;
  // Só válidos se (flags & kFrag); caso contrário, 0 e 1.
  uint8_t fragIdx;
  uint8_t fragCount;

  bool isFragment() const { return (flags & flags::kFrag) != 0; }
  // Tamanho do cabeçalho mais os campos de fragmentação, se houver.
  size_t totalHeaderSize() const { return kHeaderSize + (isFragment() ? kFragFieldsSize : 0); }
};

enum class ParseResult : uint8_t {
  Ok,
  TooShort,
  TooLong,
  BadVersion,
  BadFragment,  // FRAG ligado, mas frag_count = 0 ou frag_idx >= frag_count
};

// Lê o cabeçalho de `buf`. Só preenche `out` quando retorna Ok.
ParseResult parseHeader(const uint8_t* buf, size_t len, RadioHeader& out);

// Escreve o cabeçalho (e os campos de fragmentação, se FRAG) em `buf`, que
// precisa ter h.totalHeaderSize() bytes. Retorna os bytes escritos.
size_t writeHeader(const RadioHeader& h, uint8_t* buf);

// Prepara um pacote para retransmissão, alterando só o byte ttl_hops:
// TTL − 1 e saltos + 1 (o contador de saltos satura em 15).
// Retorna false (sem alterar nada) se o TTL já for 0.
bool applyRelayHop(uint8_t* buf, size_t len);

}  // namespace carrier
