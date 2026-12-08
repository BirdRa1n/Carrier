#include "carrier/relay.h"

namespace carrier {

bool AddressSet::set(const uint32_t* addrs, size_t count) {
  if (count > kCapacity) return false;
  for (size_t i = 0; i < count; ++i) addrs_[i] = addrs[i];
  count_ = count;
  return true;
}

bool AddressSet::contains(uint32_t addr) const {
  for (size_t i = 0; i < count_; ++i) {
    if (addrs_[i] == addr) return true;
  }
  return false;
}

RxDecision decideRx(const RadioHeader& h, bool isDuplicate, const AddressSet& app,
                    bool appConnected, bool relayEnabled) {
  RxDecision d{};
  if (isDuplicate) {
    // PROTOCOL.md §4.3, regra 2: a cópia repetida para o usuário conectado volta ao app (que
    // pode reconfirmar quando o ACK se perdeu), mas nunca é retransmitida.
    if (appConnected && app.isDirect(h.dst)) {
      d.deliver = true;
    } else {
      d.duplicate = true;
    }
    return d;
  }

  const bool isBeacon = h.type == static_cast<uint8_t>(PacketType::Beacon);
  d.deliver = appConnected &&
              (h.dst == kBroadcast || isBeacon || app.contains(h.dst));

  const bool forOnlyThisApp = appConnected && app.isDirect(h.dst);
  d.relay = relayEnabled && h.ttl > 0 && !forOnlyThisApp;
  return d;
}

uint32_t relayDelayMs(int16_t rssiDbm, uint32_t random) {
  // −120 dBm (ou pior) → janela 50–149 ms; −40 dBm (ou melhor) → 400–499 ms.
  int32_t r = rssiDbm;
  if (r < -120) r = -120;
  if (r > -40) r = -40;
  uint32_t base = 50 + static_cast<uint32_t>((r + 120) * 350 / 80);
  return base + (random % 100);
}

}  // namespace carrier
