// Contabiliza o tempo de ar da última hora, em 60 baldes de 1 minuto, para
// respeitar o limite configurado (PROTOCOL.md §4.3, regra 5).
#pragma once

#include <stdint.h>

namespace carrier {

class AirtimeBudget {
 public:
  explicit AirtimeBudget(uint32_t limitMsPerHour) : limitMs_(limitMsPerHour) {}

  bool canSpend(uint32_t ms, uint32_t nowMs);
  void spend(uint32_t ms, uint32_t nowMs);
  uint32_t usedLastHour(uint32_t nowMs);
  uint32_t limit() const { return limitMs_; }

 private:
  static constexpr uint32_t kBuckets = 60;
  static constexpr uint32_t kBucketMs = 60UL * 1000UL;

  void advance(uint32_t nowMs);

  uint32_t buckets_[kBuckets] = {};
  uint32_t currentMinute_ = 0;
  bool started_ = false;
  uint32_t limitMs_;
};

}  // namespace carrier
