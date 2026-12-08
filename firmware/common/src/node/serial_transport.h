// Transporte pela serial USB (as duas placas).
#pragma once

#ifdef ARDUINO

#include <Arduino.h>

#include "node/transport.h"

namespace carrier {

class SerialTransport : public HostTransport {
 public:
  explicit SerialTransport(HardwareSerial& serial, uint32_t baud = 115200)
      : serial_(serial), baud_(baud) {}

  void begin() override { serial_.begin(baud_); }
  int read() override { return serial_.available() > 0 ? serial_.read() : -1; }
  void write(const uint8_t* data, size_t len) override { serial_.write(data, len); }

 private:
  HardwareSerial& serial_;
  uint32_t baud_;
};

}  // namespace carrier

#endif  // ARDUINO
