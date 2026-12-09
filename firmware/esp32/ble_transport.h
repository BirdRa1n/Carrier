// Transporte BLE (só ESP32), PROTOCOL.md §3.1: serviço GATT com uma
// característica RX (o app escreve, sem resposta) e uma TX (o dispositivo
// notifica). Trafegam os mesmos quadros COBS da serial, em pedaços.
#pragma once

#include <Arduino.h>
#include <NimBLEDevice.h>
#include <freertos/FreeRTOS.h>
#include <freertos/stream_buffer.h>

#include "node/transport.h"

namespace carrier {

class BleTransport : public HostTransport,
                     public NimBLEServerCallbacks,
                     public NimBLECharacteristicCallbacks {
 public:
  explicit BleTransport(const char* deviceName) : name_(deviceName) {}

  void begin() override;
  int read() override;
  void write(const uint8_t* data, size_t len) override;
  bool connected() const override { return connected_; }
  bool takeDisconnectEvent() override;

  // NimBLE (rodam na tarefa do BLE, não no loop())
  void onConnect(NimBLEServer* server, NimBLEConnInfo& info) override;
  void onDisconnect(NimBLEServer* server, NimBLEConnInfo& info, int reason) override;
  void onMTUChange(uint16_t mtu, NimBLEConnInfo& info) override;
  void onWrite(NimBLECharacteristic* chr, NimBLEConnInfo& info) override;

 private:
  // Sends one notification, retrying while NimBLE has no buffer for it.
  bool notifyWithRetry(const uint8_t* data, size_t len);

  const char* name_;
  NimBLECharacteristic* tx_ = nullptr;
  StreamBufferHandle_t rxBuffer_ = nullptr;
  volatile bool connected_ = false;
  volatile bool disconnectEvent_ = false;
  volatile uint16_t mtu_ = 23;
};

}  // namespace carrier
