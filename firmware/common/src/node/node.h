// O nó Carrier: modem LoRa + repetidor. Recebe comandos do app pelo link do
// host, transmite pacotes, entrega ao app os que são dele e retransmite os
// demais (flooding gerenciado). Nunca decifra nada: só lê o cabeçalho.
#pragma once

#ifdef ARDUINO

#include <Arduino.h>
#include <RadioLib.h>

#include "carrier/airtime.h"
#include "carrier/dedup.h"
#include "carrier/hostlink.h"
#include "carrier/neighbors.h"
#include "carrier/packet.h"
#include "carrier/radio_config.h"
#include "carrier/relay.h"
#include "node/board.h"
#include "node/transport.h"

#ifndef CARRIER_FW_VERSION
#define CARRIER_FW_VERSION "0.1.0"
#endif

#ifndef CARRIER_AIRTIME_LIMIT_MS_PER_HOUR
#define CARRIER_AIRTIME_LIMIT_MS_PER_HOUR 360000UL
#endif

namespace carrier {

class CarrierNode {
 public:
  static constexpr size_t kMaxTransports = 2;
  static constexpr size_t kTxQueueSize = 8;

  CarrierNode();

  // Chame no setup(). Retorna false se o rádio não respondeu.
  bool begin(const BoardConfig& board, HostTransport* const* transports, size_t count);
  // Chame em todo loop().
  void loop();

 private:
  enum class LinkState : uint8_t { Idle, Receiving, Transmitting };

  enum class TxKind : uint8_t {
    Host,    // pedido pelo app: responde TX_RESULT depois da transmissão
    Relay,   // retransmissão da mesh
    Beacon,  // BEACON do próprio nó
  };

  struct Pending {
    uint8_t data[kMaxRadioPacket];
    uint8_t len;
    uint32_t dueMs;
    bool used;
    TxKind kind;
    uint8_t seq;
    HostTransport* replyTo;
  };

  // Rádio
  bool applyRadioConfig(const RadioConfig& c);
  void startReceive();
  void handleRadioIrq(bool fromIrq);
  void handleReceived();
  void serviceTxQueue();
  bool enqueue(const uint8_t* data, size_t len, uint32_t dueMs, TxKind kind, uint8_t seq,
               HostTransport* replyTo);
  void finishTx(Status status, uint32_t airtimeMs);

  // Link do host
  void pollTransport(HostTransport* t);
  void handleFrame(HostTransport* t, uint8_t command, uint8_t seq, const uint8_t* payload,
                   size_t len);
  void send(HostTransport* t, uint8_t command, uint8_t seq, const uint8_t* payload, size_t len);
  void sendStatus(HostTransport* t, uint8_t command, uint8_t seq, Status s);
  void sendError(HostTransport* t, Status code, uint8_t refSeq);
  void emitEvent(uint8_t command, const uint8_t* payload, size_t len);
  void log(uint8_t level, const char* text);

  // BEACON
  void maybeSendBeacon();
  uint32_t nextBeaconDelayMs();

  BoardConfig board_{};
  HostTransport* transports_[kMaxTransports] = {};
  FrameDecoder decoders_[kMaxTransports];
  size_t transportCount_ = 0;
  HostTransport* activeHost_ = nullptr;

  Module* module_ = nullptr;
  SX1278* radio_ = nullptr;
  RadioConfig radioConfig_;
  LinkState state_ = LinkState::Idle;
  Pending* inFlight_ = nullptr;
  uint32_t txStartedMs_ = 0;
  uint32_t txAirtimeMs_ = 0;

  static constexpr uint32_t kIrqPollMs = 5;
  uint32_t lastIrqPollMs_ = 0;
  uint8_t dio0Misses_ = 0;
  bool dio0Warned_ = false;
  Pending queue_[kTxQueueSize];

  DedupCache dedup_;
  AddressSet appAddresses_;
  NeighborTable neighbors_;
  AirtimeBudget airtime_;
  bool relayEnabled_ = true;
  bool appConnected_ = false;

  uint32_t beaconMsgId_ = 0;
  uint32_t nextBeaconMs_ = 0;

  // Estatísticas (GET_STATS)
  uint32_t statRx_ = 0;
  uint32_t statTx_ = 0;
  uint32_t statRelayed_ = 0;
  uint32_t statDupDropped_ = 0;
};

}  // namespace carrier

#endif  // ARDUINO
