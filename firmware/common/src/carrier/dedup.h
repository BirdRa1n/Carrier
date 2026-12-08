// Cache de pacotes já vistos, para o flooding não retransmitir o mesmo pacote
// duas vezes (PROTOCOL.md §4.3, regra 2). A chave é (src, msg_id, tipo,
// frag_idx). As entradas valem por `ttlMs`; com o cache cheio, a mais antiga
// é substituída.
#pragma once

#include <stddef.h>
#include <stdint.h>

namespace carrier {

struct DedupKey {
  uint32_t src;
  uint32_t msgId;
  uint8_t type;
  uint8_t fragIdx;

  bool operator==(const DedupKey& o) const {
    return src == o.src && msgId == o.msgId && type == o.type && fragIdx == o.fragIdx;
  }
};

class DedupCache {
 public:
  static constexpr size_t kCapacity = 128;
  static constexpr uint32_t kDefaultTtlMs = 10UL * 60UL * 1000UL;  // 10 min

  explicit DedupCache(uint32_t ttlMs = kDefaultTtlMs) : ttlMs_(ttlMs) {}

  // Retorna true se a chave já foi vista e ainda vale (pacote repetido).
  // Caso contrário, registra a chave e retorna false.
  bool checkAndInsert(const DedupKey& key, uint32_t nowMs);

  // Só consulta, sem registrar.
  bool contains(const DedupKey& key, uint32_t nowMs) const;

  void clear();
  size_t size(uint32_t nowMs) const;

 private:
  struct Entry {
    DedupKey key;
    uint32_t seenAtMs;
    bool used;
  };

  bool expired(const Entry& e, uint32_t nowMs) const {
    // Subtração sem sinal: continua certa quando millis() dá a volta.
    return static_cast<uint32_t>(nowMs - e.seenAtMs) >= ttlMs_;
  }

  Entry entries_[kCapacity] = {};
  uint32_t ttlMs_;
};

}  // namespace carrier
