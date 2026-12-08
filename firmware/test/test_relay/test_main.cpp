#include <unity.h>

#include "carrier/airtime.h"
#include "carrier/dedup.h"
#include "carrier/neighbors.h"
#include "carrier/relay.h"

using namespace carrier;

void setUp() {}
void tearDown() {}

// ---------- Deduplicação ----------

void test_dedup_detects_repeat() {
  DedupCache c;
  DedupKey k{0xA3F2091C, 42, 1, 0};
  TEST_ASSERT_FALSE(c.checkAndInsert(k, 1000));
  TEST_ASSERT_TRUE(c.checkAndInsert(k, 2000));
  TEST_ASSERT_EQUAL_UINT(1, c.size(2000));
}

void test_dedup_key_includes_type_and_fragment() {
  DedupCache c;
  TEST_ASSERT_FALSE(c.checkAndInsert({1, 42, 1, 0}, 0));
  TEST_ASSERT_FALSE(c.checkAndInsert({1, 42, 1, 1}, 0));  // outro fragmento
  TEST_ASSERT_FALSE(c.checkAndInsert({1, 42, 2, 0}, 0));  // outro tipo (ACK)
  TEST_ASSERT_FALSE(c.checkAndInsert({2, 42, 1, 0}, 0));  // outra origem
  TEST_ASSERT_TRUE(c.checkAndInsert({1, 42, 1, 1}, 0));
}

void test_dedup_expires_after_ttl() {
  DedupCache c(1000);
  DedupKey k{1, 1, 1, 0};
  c.checkAndInsert(k, 0);
  TEST_ASSERT_TRUE(c.contains(k, 999));
  TEST_ASSERT_FALSE(c.contains(k, 1000));
  TEST_ASSERT_FALSE(c.checkAndInsert(k, 1500));  // vale de novo como novo
}

void test_dedup_survives_millis_wraparound() {
  DedupCache c(1000);
  DedupKey k{1, 1, 1, 0};
  c.checkAndInsert(k, 0xFFFFFF00UL);
  TEST_ASSERT_TRUE(c.contains(k, 0x00000100UL));  // 512 ms depois, já com a volta
}

void test_dedup_full_cache_evicts_oldest() {
  DedupCache c;
  for (uint32_t i = 0; i < DedupCache::kCapacity; ++i) c.checkAndInsert({i, 0, 1, 0}, i);
  TEST_ASSERT_EQUAL_UINT(DedupCache::kCapacity, c.size(DedupCache::kCapacity));
  c.checkAndInsert({999, 0, 1, 0}, 500);
  TEST_ASSERT_FALSE(c.contains({0, 0, 1, 0}, 500));  // o mais antigo saiu
  TEST_ASSERT_TRUE(c.contains({1, 0, 1, 0}, 500));
  TEST_ASSERT_TRUE(c.contains({999, 0, 1, 0}, 500));
}

// ---------- Regras do repetidor ----------

static RadioHeader header(uint8_t type, uint32_t dst, uint8_t ttl) {
  RadioHeader h{};
  h.type = type;
  h.ttl = ttl;
  h.src = 0x11111111;
  h.dst = dst;
  h.msgId = 1;
  h.fragCount = 1;
  return h;
}

void test_relay_rules() {
  AddressSet app;
  const uint32_t addrs[] = {0xAAAA0001, 0x6A0B0002};  // usuário, grupo
  TEST_ASSERT_TRUE(app.set(addrs, 2));

  // Para o usuário do app: entrega e não retransmite.
  RxDecision d = decideRx(header(1, 0xAAAA0001, 3), false, app, true, true);
  TEST_ASSERT_TRUE(d.deliver);
  TEST_ASSERT_FALSE(d.relay);

  // Para um grupo do app: entrega e retransmite.
  d = decideRx(header(1, 0x6A0B0002, 3), false, app, true, true);
  TEST_ASSERT_TRUE(d.deliver);
  TEST_ASSERT_TRUE(d.relay);

  // Para outra pessoa: não entrega, retransmite.
  d = decideRx(header(1, 0x12345678, 3), false, app, true, true);
  TEST_ASSERT_FALSE(d.deliver);
  TEST_ASSERT_TRUE(d.relay);

  // Broadcast e BEACON: entrega.
  TEST_ASSERT_TRUE(decideRx(header(1, kBroadcast, 3), false, app, true, true).deliver);
  TEST_ASSERT_TRUE(decideRx(header(3, 0x12345678, 0), false, app, true, true).deliver);

  // TTL 0: não retransmite.
  TEST_ASSERT_FALSE(decideRx(header(1, 0x12345678, 0), false, app, true, true).relay);

  // Repetidor desligado.
  TEST_ASSERT_FALSE(decideRx(header(1, 0x12345678, 3), false, app, true, false).relay);

  // Sem app conectado: nada é entregue e tudo com TTL é retransmitido.
  d = decideRx(header(1, 0xAAAA0001, 3), false, app, false, true);
  TEST_ASSERT_FALSE(d.deliver);
  TEST_ASSERT_TRUE(d.relay);
}

void test_relay_duplicates() {
  AddressSet app;
  const uint32_t addrs[] = {0xAAAA0001, 0x6A0B0002};  // usuário, grupo
  TEST_ASSERT_TRUE(app.set(addrs, 2));

  // Repetido para o usuário conectado: entrega de novo, não retransmite, não conta como repetido.
  RxDecision d = decideRx(header(1, 0xAAAA0001, 3), true, app, true, true);
  TEST_ASSERT_FALSE(d.duplicate);
  TEST_ASSERT_TRUE(d.deliver);
  TEST_ASSERT_FALSE(d.relay);

  // Repetido para um grupo do app, para outra pessoa ou broadcast: só descarta.
  const uint32_t others[] = {0x6A0B0002, 0x12345678, kBroadcast};
  for (uint32_t dst : others) {
    d = decideRx(header(1, dst, 3), true, app, true, true);
    TEST_ASSERT_TRUE(d.duplicate);
    TEST_ASSERT_FALSE(d.deliver);
    TEST_ASSERT_FALSE(d.relay);
  }

  // Repetido para o usuário sem app conectado: descarta.
  d = decideRx(header(1, 0xAAAA0001, 3), true, app, false, true);
  TEST_ASSERT_TRUE(d.duplicate);
  TEST_ASSERT_FALSE(d.deliver);
  TEST_ASSERT_FALSE(d.relay);
}

void test_address_set_capacity() {
  AddressSet s;
  uint32_t many[AddressSet::kCapacity + 1] = {};
  TEST_ASSERT_FALSE(s.set(many, AddressSet::kCapacity + 1));
  TEST_ASSERT_TRUE(s.set(many, AddressSet::kCapacity));
}

void test_relay_delay_range_and_order() {
  for (uint32_t r = 0; r < 1000; r += 37) {
    for (int16_t rssi = -140; rssi <= 0; rssi += 10) {
      uint32_t d = relayDelayMs(rssi, r);
      TEST_ASSERT_TRUE(d >= 50 && d < 500);
    }
  }
  // Mesmo aleatório: sinal fraco espera menos que sinal forte.
  TEST_ASSERT_TRUE(relayDelayMs(-118, 5) < relayDelayMs(-60, 5));
}

// ---------- Tempo de ar ----------

void test_airtime_budget() {
  AirtimeBudget b(1000);
  TEST_ASSERT_TRUE(b.canSpend(600, 0));
  b.spend(600, 0);
  TEST_ASSERT_FALSE(b.canSpend(500, 30UL * 1000UL));
  TEST_ASSERT_TRUE(b.canSpend(400, 30UL * 1000UL));
  b.spend(400, 30UL * 60UL * 1000UL);  // 30 min depois
  TEST_ASSERT_EQUAL_UINT32(1000, b.usedLastHour(30UL * 60UL * 1000UL));
  // 61 min depois do primeiro gasto, ele saiu da janela.
  TEST_ASSERT_EQUAL_UINT32(400, b.usedLastHour(61UL * 60UL * 1000UL));
  // 3 h depois, tudo zerado.
  TEST_ASSERT_EQUAL_UINT32(0, b.usedLastHour(3UL * 60UL * 60UL * 1000UL));
}

// ---------- Vizinhos ----------

void test_neighbors_update_and_evict() {
  NeighborTable t;
  t.update(1, -90, 8, 0);
  t.update(1, -80, 12, 100);
  TEST_ASSERT_EQUAL_UINT(1, t.count());
  TEST_ASSERT_EQUAL_INT16(-80, t.at(0).rssi);
  for (uint32_t i = 2; i <= NeighborTable::kCapacity; ++i) t.update(i, -100, 0, 100 + i);
  TEST_ASSERT_EQUAL_UINT(NeighborTable::kCapacity, t.count());
  t.update(500, -70, 0, 1000);  // cheia: substitui o nó 1, visto há mais tempo
  bool has1 = false, has500 = false;
  for (size_t i = 0; i < t.count(); ++i) {
    if (t.at(i).nodeId == 1) has1 = true;
    if (t.at(i).nodeId == 500) has500 = true;
  }
  TEST_ASSERT_FALSE(has1);
  TEST_ASSERT_TRUE(has500);
}

int main() {
  UNITY_BEGIN();
  RUN_TEST(test_dedup_detects_repeat);
  RUN_TEST(test_dedup_key_includes_type_and_fragment);
  RUN_TEST(test_dedup_expires_after_ttl);
  RUN_TEST(test_dedup_survives_millis_wraparound);
  RUN_TEST(test_dedup_full_cache_evicts_oldest);
  RUN_TEST(test_relay_rules);
  RUN_TEST(test_relay_duplicates);
  RUN_TEST(test_address_set_capacity);
  RUN_TEST(test_relay_delay_range_and_order);
  RUN_TEST(test_airtime_budget);
  RUN_TEST(test_neighbors_update_and_evict);
  return UNITY_END();
}
