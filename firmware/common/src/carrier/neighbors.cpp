#include "carrier/neighbors.h"

namespace carrier {

void NeighborTable::update(uint32_t nodeId, int16_t rssi, int8_t snrQ, uint32_t nowMs) {
  Neighbor* slot = nullptr;
  for (size_t i = 0; i < count_; ++i) {
    if (items_[i].nodeId == nodeId) {
      slot = &items_[i];
      break;
    }
  }
  if (slot == nullptr) {
    if (count_ < kCapacity) {
      slot = &items_[count_++];
    } else {
      slot = &items_[0];
      for (size_t i = 1; i < count_; ++i) {
        if (static_cast<uint32_t>(nowMs - items_[i].lastSeenMs) >
            static_cast<uint32_t>(nowMs - slot->lastSeenMs)) {
          slot = &items_[i];
        }
      }
    }
  }
  slot->nodeId = nodeId;
  slot->rssi = rssi;
  slot->snrQ = snrQ;
  slot->lastSeenMs = nowMs;
}

}  // namespace carrier
