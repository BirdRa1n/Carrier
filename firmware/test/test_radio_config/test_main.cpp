#include <unity.h>

#include "carrier/radio_config.h"

using namespace carrier;

void setUp() {}
void tearDown() {}

void test_default_encoding() {
  RadioConfig c;
  uint8_t buf[kRadioConfigSize];
  encodeRadioConfig(c, buf);
  // 433000000 = 0x19CF0E40; 125000 = 0x0001E848 (little-endian)
  const uint8_t expected[] = {0x40, 0x0E, 0xCF, 0x19, 0x48, 0xE8, 0x01, 0x00,
                              0x09, 0x05, 0x0E, 0x12, 0x08, 0x00};
  TEST_ASSERT_EQUAL_HEX8_ARRAY(expected, buf, kRadioConfigSize);

  RadioConfig d;
  d.sf = 0;
  TEST_ASSERT_TRUE(decodeRadioConfig(buf, sizeof(buf), d));
  TEST_ASSERT_EQUAL_UINT32(433000000UL, d.freqHz);
  TEST_ASSERT_EQUAL_UINT8(9, d.sf);
}

void test_rejects_invalid() {
  RadioConfig c;
  uint8_t buf[kRadioConfigSize];

  c.sf = 13;
  encodeRadioConfig(c, buf);
  RadioConfig out;
  TEST_ASSERT_FALSE(decodeRadioConfig(buf, sizeof(buf), out));

  c = RadioConfig();
  c.freqHz = 915000000UL;  // fora da faixa do Ra-01
  encodeRadioConfig(c, buf);
  TEST_ASSERT_FALSE(decodeRadioConfig(buf, sizeof(buf), out));

  c = RadioConfig();
  c.bwHz = 100000;
  TEST_ASSERT_FALSE(isValidRadioConfig(c));

  c = RadioConfig();
  c.txPowerDbm = 20;
  TEST_ASSERT_FALSE(isValidRadioConfig(c));

  c = RadioConfig();
  encodeRadioConfig(c, buf);
  TEST_ASSERT_FALSE(decodeRadioConfig(buf, sizeof(buf) - 1, out));  // tamanho errado
}

int main() {
  UNITY_BEGIN();
  RUN_TEST(test_default_encoding);
  RUN_TEST(test_rejects_invalid);
  return UNITY_END();
}
