// Tabela de nós vizinhos, preenchida pelos BEACONs ouvidos diretamente
// (resposta ao GET_NEIGHBORS, PROTOCOL.md §3.3).
#pragma once

#include <stddef.h>
#include <stdint.h>

namespace carrier {

struct Neighbor {
  uint32_t nodeId;
  int16_t rssi;
  int8_t snrQ;  // SNR × 4
  uint32_t lastSeenMs;
};

class NeighborTable {
 public:
  static constexpr size_t kCapacity = 16;

  // Atualiza ou insere; com a tabela cheia, substitui o visto há mais tempo.
  void update(uint32_t nodeId, int16_t rssi, int8_t snrQ, uint32_t nowMs);
  size_t count() const { return count_; }
  const Neighbor& at(size_t i) const { return items_[i]; }

 private:
  Neighbor items_[kCapacity] = {};
  size_t count_ = 0;
};

}  // namespace carrier
