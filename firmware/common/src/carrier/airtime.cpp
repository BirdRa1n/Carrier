#include "carrier/airtime.h"

namespace carrier {

void AirtimeBudget::advance(uint32_t nowMs) {
  uint32_t minute = nowMs / kBucketMs;
  if (!started_) {
    currentMinute_ = minute;
    started_ = true;
    return;
  }
  uint32_t elapsed = minute - currentMinute_;
  if (elapsed == 0) return;
  if (elapsed >= kBuckets) {
    for (uint32_t& b : buckets_) b = 0;
  } else {
    for (uint32_t i = 1; i <= elapsed; ++i) buckets_[(currentMinute_ + i) % kBuckets] = 0;
  }
  currentMinute_ = minute;
}

uint32_t AirtimeBudget::usedLastHour(uint32_t nowMs) {
  advance(nowMs);
  uint32_t total = 0;
  for (uint32_t b : buckets_) total += b;
  return total;
}

bool AirtimeBudget::canSpend(uint32_t ms, uint32_t nowMs) {
  return usedLastHour(nowMs) + ms <= limitMs_;
}

void AirtimeBudget::spend(uint32_t ms, uint32_t nowMs) {
  advance(nowMs);
  buckets_[currentMinute_ % kBuckets] += ms;
}

}  // namespace carrier
