#include <string.h>
#include <unity.h>

#include "carrier/cobs.h"
#include "carrier/crc16.h"

using namespace carrier;

void setUp() {}
void tearDown() {}

static void checkRoundTrip(const uint8_t* in, size_t len, const uint8_t* expected, size_t expectedLen) {
  uint8_t enc[600];
  uint8_t dec[600];
  size_t n = cobsEncode(in, len, enc);
  TEST_ASSERT_EQUAL_UINT(expectedLen, n);
  TEST_ASSERT_EQUAL_HEX8_ARRAY(expected, enc, expectedLen);
  TEST_ASSERT_TRUE(n <= cobsMaxEncodedSize(len));
  for (size_t i = 0; i < n; ++i) TEST_ASSERT_NOT_EQUAL(0, enc[i]);
  size_t m = cobsDecode(enc, n, dec);
  TEST_ASSERT_EQUAL_UINT(len, m);
  if (len > 0) TEST_ASSERT_EQUAL_HEX8_ARRAY(in, dec, len);
}

// Exemplos clássicos do artigo de Cheshire e Baker / Wikipedia.
void test_cobs_examples() {
  { const uint8_t in[] = {0x00}; const uint8_t ex[] = {0x01, 0x01}; checkRoundTrip(in, 1, ex, 2); }
  { const uint8_t in[] = {0x00, 0x00}; const uint8_t ex[] = {0x01, 0x01, 0x01}; checkRoundTrip(in, 2, ex, 3); }
  { const uint8_t in[] = {0x00, 0x11, 0x00}; const uint8_t ex[] = {0x01, 0x02, 0x11, 0x01}; checkRoundTrip(in, 3, ex, 4); }
  { const uint8_t in[] = {0x11, 0x22, 0x00, 0x33}; const uint8_t ex[] = {0x03, 0x11, 0x22, 0x02, 0x33}; checkRoundTrip(in, 4, ex, 5); }
  { const uint8_t in[] = {0x11, 0x22, 0x33, 0x44}; const uint8_t ex[] = {0x05, 0x11, 0x22, 0x33, 0x44}; checkRoundTrip(in, 4, ex, 5); }
  { const uint8_t in[] = {0x11, 0x00, 0x00, 0x00}; const uint8_t ex[] = {0x02, 0x11, 0x01, 0x01, 0x01}; checkRoundTrip(in, 4, ex, 5); }
}

void test_cobs_empty() {
  const uint8_t ex[] = {0x01};
  checkRoundTrip(nullptr, 0, ex, 1);
}

void test_cobs_254_nonzero_bytes() {
  uint8_t in[254];
  for (size_t i = 0; i < sizeof(in); ++i) in[i] = static_cast<uint8_t>(i + 1);
  uint8_t ex[256];
  ex[0] = 0xFF;
  memcpy(ex + 1, in, 254);
  ex[255] = 0x01;
  checkRoundTrip(in, sizeof(in), ex, sizeof(ex));
}

void test_cobs_255_bytes_with_leading_zero() {
  uint8_t in[255];
  for (size_t i = 0; i < sizeof(in); ++i) in[i] = static_cast<uint8_t>(i);  // 0x00..0xFE
  uint8_t ex[257];
  ex[0] = 0x01;
  ex[1] = 0xFF;
  memcpy(ex + 2, in + 1, 254);
  ex[256] = 0x01;
  checkRoundTrip(in, sizeof(in), ex, sizeof(ex));
}

void test_cobs_rejects_invalid() {
  uint8_t out[16];
  const uint8_t hasZero[] = {0x03, 0x11, 0x00};
  TEST_ASSERT_EQUAL_UINT(0, cobsDecode(hasZero, sizeof(hasZero), out));
  const uint8_t overrun[] = {0x05, 0x11, 0x22};
  TEST_ASSERT_EQUAL_UINT(0, cobsDecode(overrun, sizeof(overrun), out));
}

void test_crc16_check_value() {
  const char* s = "123456789";
  TEST_ASSERT_EQUAL_HEX16(0x29B1, crc16(reinterpret_cast<const uint8_t*>(s), 9));
}

void test_crc16_empty_is_init() {
  TEST_ASSERT_EQUAL_HEX16(0xFFFF, crc16(nullptr, 0));
}

void test_crc16_incremental() {
  const uint8_t* s = reinterpret_cast<const uint8_t*>("123456789");
  uint16_t part = crc16(s, 4);
  TEST_ASSERT_EQUAL_HEX16(0x29B1, crc16(s + 4, 5, part));
}

int main() {
  UNITY_BEGIN();
  RUN_TEST(test_cobs_examples);
  RUN_TEST(test_cobs_empty);
  RUN_TEST(test_cobs_254_nonzero_bytes);
  RUN_TEST(test_cobs_255_bytes_with_leading_zero);
  RUN_TEST(test_cobs_rejects_invalid);
  RUN_TEST(test_crc16_check_value);
  RUN_TEST(test_crc16_empty_is_init);
  RUN_TEST(test_crc16_incremental);
  return UNITY_END();
}
