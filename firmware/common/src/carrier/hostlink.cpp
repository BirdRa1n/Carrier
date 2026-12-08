#include "carrier/hostlink.h"

#include <string.h>

#include "carrier/bytes.h"
#include "carrier/crc16.h"

namespace carrier {

size_t encodeFrame(uint8_t command, uint8_t seq, const uint8_t* payload, size_t len,
                   uint8_t* out) {
  if (len > kMaxFramePayload) return 0;

  uint8_t plain[kMaxFrame];
  plain[0] = command;
  plain[1] = seq;
  if (len > 0) memcpy(plain + 2, payload, len);
  writeU16(plain + 2 + len, crc16(plain, 2 + len));

  size_t n = cobsEncode(plain, len + kFrameOverhead, out);
  out[n++] = 0x00;
  return n;
}

void FrameDecoder::reset() {
  rawLen_ = 0;
  overflowed_ = false;
  frameLen_ = 0;
}

FrameDecoder::Result FrameDecoder::feed(uint8_t byte) {
  if (byte != 0x00) {
    if (rawLen_ < sizeof(raw_)) {
      raw_[rawLen_++] = byte;
    } else {
      overflowed_ = true;
    }
    return Result::None;
  }

  // Fim de quadro.
  Result result;
  frameLen_ = 0;
  if (overflowed_) {
    result = Result::Overflow;
  } else if (rawLen_ == 0) {
    result = Result::None;  // 0x00 sobrando entre quadros: ignora
  } else {
    frameLen_ = cobsDecode(raw_, rawLen_, frame_);
    if (frameLen_ > kMaxFrame) {
      result = Result::Overflow;
    } else if (frameLen_ < kFrameOverhead) {
      result = Result::BadFrame;
    } else {
      uint16_t expected = readU16(frame_ + frameLen_ - 2);
      result = crc16(frame_, frameLen_ - 2) == expected ? Result::Frame : Result::BadCrc;
    }
  }
  rawLen_ = 0;
  overflowed_ = false;
  return result;
}

}  // namespace carrier
