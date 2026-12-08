// Um canal de bytes entre o app e o dispositivo (serial USB ou BLE).
#pragma once

#include <stddef.h>
#include <stdint.h>

namespace carrier {

class HostTransport {
 public:
  virtual ~HostTransport() = default;
  virtual void begin() {}
  // Lê o próximo byte disponível; retorna -1 se não houver.
  virtual int read() = 0;
  virtual void write(const uint8_t* data, size_t len) = 0;
  // false quando se sabe que não há app do outro lado (ex.: BLE desconectado).
  virtual bool connected() const { return true; }
  // true uma vez depois de cada desconexão (o nó então esquece os endereços).
  virtual bool takeDisconnectEvent() { return false; }
};

}  // namespace carrier
