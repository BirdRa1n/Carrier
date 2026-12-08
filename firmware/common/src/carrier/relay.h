// Decisões do repetidor (PROTOCOL.md §4.3), sem nada de hardware, para
// poderem ser testadas no PC.
#pragma once

#include <stddef.h>
#include <stdint.h>

#include "carrier/packet.h"

namespace carrier {

// Endereços do app conectado (comando SET_ADDRESSES).
// Convenção do firmware: o 1º endereço é o do próprio usuário (pacotes para
// ele são entregues e não retransmitidos); os demais são grupos (entregues e
// retransmitidos, porque outros membros podem estar adiante).
class AddressSet {
 public:
  static constexpr size_t kCapacity = 16;

  bool set(const uint32_t* addrs, size_t count);
  void clear() { count_ = 0; }
  bool contains(uint32_t addr) const;
  bool isDirect(uint32_t addr) const { return count_ > 0 && addrs_[0] == addr; }
  size_t count() const { return count_; }
  uint32_t at(size_t i) const { return addrs_[i]; }

 private:
  uint32_t addrs_[kCapacity] = {};
  size_t count_ = 0;
};

struct RxDecision {
  bool duplicate;  // já visto e não é para o usuário conectado: descartar (conta em dup_dropped)
  bool deliver;    // entregar ao app (evento RX)
  bool relay;      // retransmitir depois de um atraso
};

// `isDuplicate` vem do DedupCache. O cabeçalho já precisa ter sido validado.
RxDecision decideRx(const RadioHeader& h, bool isDuplicate, const AddressSet& app,
                    bool appConnected, bool relayEnabled);

// Atraso antes de retransmitir, entre 50 e 499 ms. Sinal mais fraco gera
// atraso menor, para os nós mais distantes repassarem primeiro.
// `random` é qualquer valor aleatório (ex.: esp_random()).
uint32_t relayDelayMs(int16_t rssiDbm, uint32_t random);

}  // namespace carrier
