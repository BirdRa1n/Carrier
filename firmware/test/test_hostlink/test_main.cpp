#include <unity.h>

#include "carrier/hostlink.h"

using namespace carrier;

void setUp() {}
void tearDown() {}

static FrameDecoder::Result feedAll(FrameDecoder& d, const uint8_t* data, size_t len) {
  FrameDecoder::Result last = FrameDecoder::Result::None;
  for (size_t i = 0; i < len; ++i) {
    FrameDecoder::Result r = d.feed(data[i]);
    if (r != FrameDecoder::Result::None) last = r;
  }
  return last;
}

void test_hello_frame_bytes() {
  // HELLO, seq 7, proto_version 0 → 01 07 00 + crc16(01 07 00) em LE.
  uint8_t wire[kMaxEncodedFrame];
  const uint8_t payload[] = {0x00};
  size_t n = encodeFrame(cmd::kHello, 7, payload, 1, wire);
  TEST_ASSERT_EQUAL_UINT8(0x00, wire[n - 1]);
  for (size_t i = 0; i + 1 < n; ++i) TEST_ASSERT_NOT_EQUAL(0, wire[i]);

  FrameDecoder d;
  TEST_ASSERT_EQUAL(FrameDecoder::Result::Frame, feedAll(d, wire, n));
  TEST_ASSERT_EQUAL_HEX8(cmd::kHello, d.command());
  TEST_ASSERT_EQUAL_UINT8(7, d.seq());
  TEST_ASSERT_EQUAL_UINT(1, d.payloadLen());
  TEST_ASSERT_EQUAL_HEX8(0x00, d.payload()[0]);
}

void test_round_trip_max_payload_split_across_chunks() {
  uint8_t payload[kMaxFramePayload];
  for (size_t i = 0; i < sizeof(payload); ++i) payload[i] = static_cast<uint8_t>(i % 7);  // muitos zeros
  uint8_t wire[kMaxEncodedFrame];
  size_t n = encodeFrame(cmd::kTx, 200, payload, sizeof(payload), wire);
  TEST_ASSERT_TRUE(n > 0);

  // Chega em pedaços de 20 bytes, como notificações BLE.
  FrameDecoder d;
  FrameDecoder::Result r = FrameDecoder::Result::None;
  for (size_t off = 0; off < n; off += 20) {
    size_t chunk = (n - off) < 20 ? (n - off) : 20;
    FrameDecoder::Result rr = feedAll(d, wire + off, chunk);
    if (rr != FrameDecoder::Result::None) r = rr;
  }
  TEST_ASSERT_EQUAL(FrameDecoder::Result::Frame, r);
  TEST_ASSERT_EQUAL_UINT(sizeof(payload), d.payloadLen());
  TEST_ASSERT_EQUAL_HEX8_ARRAY(payload, d.payload(), sizeof(payload));
}

void test_payload_too_large_is_refused() {
  uint8_t payload[kMaxFramePayload + 1] = {};
  uint8_t wire[kMaxEncodedFrame];
  TEST_ASSERT_EQUAL_UINT(0, encodeFrame(cmd::kTx, 1, payload, sizeof(payload), wire));
}

void test_bad_crc_detected_and_seq_kept() {
  uint8_t wire[kMaxEncodedFrame];
  const uint8_t payload[] = {0x11, 0x22, 0x33};
  size_t n = encodeFrame(cmd::kGetStats, 9, payload, sizeof(payload), wire);
  wire[3] ^= 0x01;  // corrompe um byte de dado (nunca vira 0x00 aqui)
  FrameDecoder d;
  TEST_ASSERT_EQUAL(FrameDecoder::Result::BadCrc, feedAll(d, wire, n));
  TEST_ASSERT_EQUAL_UINT8(9, d.seq());
}

void test_recovers_after_garbage_and_overflow() {
  FrameDecoder d;
  // Lixo longo sem delimitador → Overflow no primeiro 0x00.
  for (size_t i = 0; i < kMaxEncodedFrame + 50; ++i) d.feed(0x55);
  TEST_ASSERT_EQUAL(FrameDecoder::Result::Overflow, d.feed(0x00));
  // Zeros soltos são ignorados.
  TEST_ASSERT_EQUAL(FrameDecoder::Result::None, d.feed(0x00));
  // Um quadro curto demais (só 2 bytes decodificados) é BadFrame.
  const uint8_t tiny[] = {0x03, 0x01, 0x02, 0x00};
  TEST_ASSERT_EQUAL(FrameDecoder::Result::BadFrame, feedAll(d, tiny, sizeof(tiny)));
  // E o próximo quadro válido passa.
  uint8_t wire[kMaxEncodedFrame];
  size_t n = encodeFrame(cmd::kGetRadio, 3, nullptr, 0, wire);
  TEST_ASSERT_EQUAL(FrameDecoder::Result::Frame, feedAll(d, wire, n));
  TEST_ASSERT_EQUAL_HEX8(cmd::kGetRadio, d.command());
  TEST_ASSERT_EQUAL_UINT(0, d.payloadLen());
}

int main() {
  UNITY_BEGIN();
  RUN_TEST(test_hello_frame_bytes);
  RUN_TEST(test_round_trip_max_payload_split_across_chunks);
  RUN_TEST(test_payload_too_large_is_refused);
  RUN_TEST(test_bad_crc_detected_and_seq_kept);
  RUN_TEST(test_recovers_after_garbage_and_overflow);
  return UNITY_END();
}
