#include <unity.h>

#include "carrier/packet.h"

using namespace carrier;

void setUp() {}
void tearDown() {}

// DATA, ACK_REQ|ENCRYPTED, TTL 3 / 0 saltos, src A3F2091C, dst 01020304, msg_id 42.
static const uint8_t kData[] = {
    0x01, 0x05, 0x30,
    0x1C, 0x09, 0xF2, 0xA3,
    0x04, 0x03, 0x02, 0x01,
    0x2A, 0x00, 0x00, 0x00,
    0xDE, 0xAD,  // corpo (cifrado; o firmware não abre)
};

void test_parse_data_header() {
  RadioHeader h;
  TEST_ASSERT_EQUAL(ParseResult::Ok, parseHeader(kData, sizeof(kData), h));
  TEST_ASSERT_EQUAL_UINT8(0, h.version);
  TEST_ASSERT_EQUAL_UINT8(static_cast<uint8_t>(PacketType::Data), h.type);
  TEST_ASSERT_EQUAL_HEX8(flags::kAckReq | flags::kEncrypted, h.flags);
  TEST_ASSERT_EQUAL_UINT8(3, h.ttl);
  TEST_ASSERT_EQUAL_UINT8(0, h.hops);
  TEST_ASSERT_EQUAL_HEX32(0xA3F2091C, h.src);
  TEST_ASSERT_EQUAL_HEX32(0x01020304, h.dst);
  TEST_ASSERT_EQUAL_UINT32(42, h.msgId);
  TEST_ASSERT_FALSE(h.isFragment());
  TEST_ASSERT_EQUAL_UINT8(0, h.fragIdx);
  TEST_ASSERT_EQUAL_UINT8(1, h.fragCount);
  TEST_ASSERT_EQUAL_UINT(kHeaderSize, h.totalHeaderSize());
}

void test_write_matches_parse() {
  RadioHeader h;
  parseHeader(kData, sizeof(kData), h);
  uint8_t out[kHeaderSize + kFragFieldsSize];
  TEST_ASSERT_EQUAL_UINT(kHeaderSize, writeHeader(h, out));
  TEST_ASSERT_EQUAL_HEX8_ARRAY(kData, out, kHeaderSize);
}

void test_fragment_fields() {
  RadioHeader h{};
  h.type = static_cast<uint8_t>(PacketType::Data);
  h.flags = flags::kFrag | flags::kEncrypted;
  h.ttl = 3;
  h.src = 1;
  h.dst = kBroadcast;
  h.msgId = 7;
  h.fragIdx = 4;
  h.fragCount = 15;
  uint8_t buf[kHeaderSize + kFragFieldsSize];
  TEST_ASSERT_EQUAL_UINT(17, writeHeader(h, buf));
  TEST_ASSERT_EQUAL_HEX8(0x04, buf[15]);
  TEST_ASSERT_EQUAL_HEX8(0x0F, buf[16]);

  RadioHeader p;
  TEST_ASSERT_EQUAL(ParseResult::Ok, parseHeader(buf, sizeof(buf), p));
  TEST_ASSERT_TRUE(p.isFragment());
  TEST_ASSERT_EQUAL_UINT8(4, p.fragIdx);
  TEST_ASSERT_EQUAL_UINT8(15, p.fragCount);
  TEST_ASSERT_EQUAL_HEX32(kBroadcast, p.dst);
}

void test_rejects_bad_packets() {
  RadioHeader h;
  TEST_ASSERT_EQUAL(ParseResult::TooShort, parseHeader(kData, kHeaderSize - 1, h));

  uint8_t v1[sizeof(kData)];
  for (size_t i = 0; i < sizeof(kData); ++i) v1[i] = kData[i];
  v1[0] = 0x11;  // versão 1
  TEST_ASSERT_EQUAL(ParseResult::BadVersion, parseHeader(v1, sizeof(v1), h));

  uint8_t frag[kHeaderSize + 1];
  for (size_t i = 0; i < kHeaderSize; ++i) frag[i] = kData[i];
  frag[1] |= flags::kFrag;  // FRAG sem os 2 bytes de fragmentação
  TEST_ASSERT_EQUAL(ParseResult::TooShort, parseHeader(frag, sizeof(frag), h));

  uint8_t badFrag[kHeaderSize + 2];
  for (size_t i = 0; i < kHeaderSize; ++i) badFrag[i] = kData[i];
  badFrag[1] |= flags::kFrag;
  badFrag[15] = 5;
  badFrag[16] = 5;  // idx >= count
  TEST_ASSERT_EQUAL(ParseResult::BadFragment, parseHeader(badFrag, sizeof(badFrag), h));
  badFrag[15] = 0;
  badFrag[16] = 0;  // count = 0
  TEST_ASSERT_EQUAL(ParseResult::BadFragment, parseHeader(badFrag, sizeof(badFrag), h));

  uint8_t big[kMaxRadioPacket + 1] = {};
  TEST_ASSERT_EQUAL(ParseResult::TooLong, parseHeader(big, sizeof(big), h));
}

void test_relay_hop_changes_only_ttl_hops() {
  uint8_t buf[sizeof(kData)];
  for (size_t i = 0; i < sizeof(kData); ++i) buf[i] = kData[i];

  TEST_ASSERT_TRUE(applyRelayHop(buf, sizeof(buf)));
  TEST_ASSERT_EQUAL_HEX8(0x21, buf[2]);  // TTL 2, 1 salto
  for (size_t i = 0; i < sizeof(kData); ++i) {
    if (i != 2) TEST_ASSERT_EQUAL_HEX8(kData[i], buf[i]);
  }
  TEST_ASSERT_TRUE(applyRelayHop(buf, sizeof(buf)));
  TEST_ASSERT_TRUE(applyRelayHop(buf, sizeof(buf)));
  TEST_ASSERT_EQUAL_HEX8(0x03, buf[2]);
  TEST_ASSERT_FALSE(applyRelayHop(buf, sizeof(buf)));  // TTL 0: não muda
  TEST_ASSERT_EQUAL_HEX8(0x03, buf[2]);

  buf[2] = 0x5F;  // saltos já em 15: satura
  TEST_ASSERT_TRUE(applyRelayHop(buf, sizeof(buf)));
  TEST_ASSERT_EQUAL_HEX8(0x4F, buf[2]);
}

int main() {
  UNITY_BEGIN();
  RUN_TEST(test_parse_data_header);
  RUN_TEST(test_write_matches_parse);
  RUN_TEST(test_fragment_fields);
  RUN_TEST(test_rejects_bad_packets);
  RUN_TEST(test_relay_hop_changes_only_ttl_hops);
  return UNITY_END();
}
