#include "ble_transport.h"

namespace carrier {

namespace {
// UUIDs definidos em protocol/PROTOCOL.md §3.1.
constexpr const char* kServiceUuid = "264f7996-024e-435b-8627-302907c86e2a";
constexpr const char* kRxUuid = "cf05f6f3-8890-4985-b400-c980ed9f8ffb";
constexpr const char* kTxUuid = "32ca8eb7-5f9c-4e0f-bd21-2814293b4520";
constexpr size_t kRxBufferSize = 1024;
}  // namespace

void BleTransport::begin() {
  rxBuffer_ = xStreamBufferCreate(kRxBufferSize, 1);

  NimBLEDevice::init(name_);
  NimBLEDevice::setMTU(247);

  NimBLEServer* server = NimBLEDevice::createServer();
  server->setCallbacks(this, false);

  NimBLEService* service = server->createService(kServiceUuid);
  NimBLECharacteristic* rx = service->createCharacteristic(
      kRxUuid, NIMBLE_PROPERTY::WRITE | NIMBLE_PROPERTY::WRITE_NR);
  rx->setCallbacks(this);
  tx_ = service->createCharacteristic(kTxUuid, NIMBLE_PROPERTY::NOTIFY);
  // No NimBLE 2.x o serviço é iniciado junto com o servidor (sem service->start()).

  NimBLEAdvertising* adv = NimBLEDevice::getAdvertising();
  adv->setName(name_);
  adv->addServiceUUID(kServiceUuid);
  adv->enableScanResponse(true);
  adv->start();
}

int BleTransport::read() {
  uint8_t b;
  if (rxBuffer_ != nullptr && xStreamBufferReceive(rxBuffer_, &b, 1, 0) == 1) return b;
  return -1;
}

void BleTransport::write(const uint8_t* data, size_t len) {
  if (!connected_ || tx_ == nullptr) return;
  // Cada notificação leva no máximo MTU − 3 bytes.
  const size_t chunk = mtu_ > 3 ? mtu_ - 3 : 20;
  for (size_t off = 0; off < len; off += chunk) {
    size_t n = (len - off) < chunk ? (len - off) : chunk;
    tx_->setValue(data + off, n);
    tx_->notify();
  }
}

bool BleTransport::takeDisconnectEvent() {
  if (!disconnectEvent_) return false;
  disconnectEvent_ = false;
  return true;
}

void BleTransport::onConnect(NimBLEServer* server, NimBLEConnInfo& info) {
  (void)server;
  mtu_ = info.getMTU();
  connected_ = true;
}

void BleTransport::onDisconnect(NimBLEServer* server, NimBLEConnInfo& info, int reason) {
  (void)server;
  (void)info;
  (void)reason;
  connected_ = false;
  disconnectEvent_ = true;
  mtu_ = 23;
  if (rxBuffer_ != nullptr) xStreamBufferReset(rxBuffer_);
  NimBLEDevice::startAdvertising();
}

void BleTransport::onMTUChange(uint16_t mtu, NimBLEConnInfo& info) {
  (void)info;
  mtu_ = mtu;
}

void BleTransport::onWrite(NimBLECharacteristic* chr, NimBLEConnInfo& info) {
  (void)info;
  NimBLEAttValue v = chr->getValue();
  if (rxBuffer_ != nullptr && v.size() > 0) {
    // Se o buffer encher, o excesso se perde e o quadro falha no CRC/COBS.
    xStreamBufferSend(rxBuffer_, v.data(), v.size(), 0);
  }
}

}  // namespace carrier
