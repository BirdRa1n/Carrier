#include "carrier/packet.h"

#include "carrier/bytes.h"

namespace carrier {

ParseResult parseHeader(const uint8_t* buf, size_t len, RadioHeader& out) {
  if (len < kHeaderSize) return ParseResult::TooShort;
  if (len > kMaxRadioPacket) return ParseResult::TooLong;

  RadioHeader h;
  h.version = buf[0] >> 4;
  h.type = buf[0] & 0x0F;
  if (h.version != kProtocolVersion) return ParseResult::BadVersion;
  h.flags = buf[1];
  h.ttl = buf[2] >> 4;
  h.hops = buf[2] & 0x0F;
  h.src = readU32(buf + 3);
  h.dst = readU32(buf + 7);
  h.msgId = readU32(buf + 11);
  h.fragIdx = 0;
  h.fragCount = 1;

  if (h.isFragment()) {
    if (len < kHeaderSize + kFragFieldsSize) return ParseResult::TooShort;
    h.fragIdx = buf[kHeaderSize];
    h.fragCount = buf[kHeaderSize + 1];
    if (h.fragCount == 0 || h.fragIdx >= h.fragCount) return ParseResult::BadFragment;
  }

  out = h;
  return ParseResult::Ok;
}

size_t writeHeader(const RadioHeader& h, uint8_t* buf) {
  buf[0] = static_cast<uint8_t>(((h.version & 0x0F) << 4) | (h.type & 0x0F));
  buf[1] = h.flags;
  buf[2] = static_cast<uint8_t>(((h.ttl & 0x0F) << 4) | (h.hops & 0x0F));
  writeU32(buf + 3, h.src);
  writeU32(buf + 7, h.dst);
  writeU32(buf + 11, h.msgId);
  if (h.isFragment()) {
    buf[kHeaderSize] = h.fragIdx;
    buf[kHeaderSize + 1] = h.fragCount;
    return kHeaderSize + kFragFieldsSize;
  }
  return kHeaderSize;
}

bool applyRelayHop(uint8_t* buf, size_t len) {
  if (len < kHeaderSize) return false;
  uint8_t ttl = buf[2] >> 4;
  uint8_t hops = buf[2] & 0x0F;
  if (ttl == 0) return false;
  ttl -= 1;
  if (hops < 0x0F) hops += 1;
  buf[2] = static_cast<uint8_t>((ttl << 4) | hops);
  return true;
}

}  // namespace carrier
