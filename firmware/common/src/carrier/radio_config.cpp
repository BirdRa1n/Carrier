#include "carrier/radio_config.h"

#include "carrier/bytes.h"

namespace carrier {

void encodeRadioConfig(const RadioConfig& c, uint8_t* out) {
  writeU32(out, c.freqHz);
  writeU32(out + 4, c.bwHz);
  out[8] = c.sf;
  out[9] = c.cr;
  out[10] = static_cast<uint8_t>(c.txPowerDbm);
  out[11] = c.syncWord;
  writeU16(out + 12, c.preamble);
}

bool decodeRadioConfig(const uint8_t* in, size_t len, RadioConfig& out) {
  if (len != kRadioConfigSize) return false;
  RadioConfig c;
  c.freqHz = readU32(in);
  c.bwHz = readU32(in + 4);
  c.sf = in[8];
  c.cr = in[9];
  c.txPowerDbm = static_cast<int8_t>(in[10]);
  c.syncWord = in[11];
  c.preamble = readU16(in + 12);
  if (!isValidRadioConfig(c)) return false;
  out = c;
  return true;
}

bool isValidRadioConfig(const RadioConfig& c) {
  // Larguras de banda aceitas pelo SX1278, em Hz.
  static const uint32_t kBandwidths[] = {7800,  10400, 15600,  20800,  31250,
                                         41700, 62500, 125000, 250000, 500000};
  bool bwOk = false;
  for (uint32_t bw : kBandwidths) bwOk = bwOk || (bw == c.bwHz);

  return bwOk && c.freqHz >= 410000000UL && c.freqHz <= 525000000UL && c.sf >= 7 &&
         c.sf <= 12 && c.cr >= 5 && c.cr <= 8 && c.txPowerDbm >= 2 && c.txPowerDbm <= 17 &&
         c.preamble >= 6;
}

}  // namespace carrier
