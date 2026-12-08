#include "carrier/dedup.h"

namespace carrier {

bool DedupCache::contains(const DedupKey& key, uint32_t nowMs) const {
  for (const Entry& e : entries_) {
    if (e.used && e.key == key && !expired(e, nowMs)) return true;
  }
  return false;
}

bool DedupCache::checkAndInsert(const DedupKey& key, uint32_t nowMs) {
  if (contains(key, nowMs)) return true;

  // Vaga: a primeira livre ou expirada; senão, a entrada mais antiga.
  Entry* slot = nullptr;
  Entry* oldest = &entries_[0];
  for (Entry& e : entries_) {
    if (!e.used || expired(e, nowMs)) {
      slot = &e;
      break;
    }
    if (static_cast<uint32_t>(nowMs - e.seenAtMs) >
        static_cast<uint32_t>(nowMs - oldest->seenAtMs)) {
      oldest = &e;
    }
  }
  if (slot == nullptr) slot = oldest;

  slot->key = key;
  slot->seenAtMs = nowMs;
  slot->used = true;
  return false;
}

void DedupCache::clear() {
  for (Entry& e : entries_) e.used = false;
}

size_t DedupCache::size(uint32_t nowMs) const {
  size_t n = 0;
  for (const Entry& e : entries_) {
    if (e.used && !expired(e, nowMs)) ++n;
  }
  return n;
}

}  // namespace carrier
