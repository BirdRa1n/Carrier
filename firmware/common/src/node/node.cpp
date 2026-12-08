#ifdef ARDUINO

#include "node/node.h"

#include <SPI.h>
#include <math.h>
#include <string.h>

#include "carrier/bytes.h"

namespace carrier {

namespace {

// O DIO0 do SX1278 sobe ao terminar uma recepção (RxDone) ou uma transmissão
// (TxDone). A interrupção só marca a flag; o trabalho é feito no loop().
volatile bool gRadioIrq = false;

void IRAM_ATTR onDio0() { gRadioIrq = true; }

constexpr uint32_t kBeaconPeriodMs = 15UL * 60UL * 1000UL;
constexpr uint32_t kBeaconJitterMs = 2UL * 60UL * 1000UL;
constexpr uint32_t kFirstBeaconMinMs = 5000;
constexpr uint32_t kFirstBeaconMaxMs = 30000;

namespace logl {
constexpr uint8_t kInfo = 1;
constexpr uint8_t kWarn = 2;
constexpr uint8_t kError = 3;
}  // namespace logl

}  // namespace

CarrierNode::CarrierNode() : airtime_(CARRIER_AIRTIME_LIMIT_MS_PER_HOUR) {
  for (Pending& p : queue_) p.used = false;
}

bool CarrierNode::begin(const BoardConfig& board, HostTransport* const* transports,
                        size_t count) {
  board_ = board;
  transportCount_ = count > kMaxTransports ? kMaxTransports : count;
  for (size_t i = 0; i < transportCount_; ++i) {
    transports_[i] = transports[i];
    transports_[i]->begin();
  }

  if (board_.pinSck >= 0) {
#if defined(ESP32)
    SPI.begin(board_.pinSck, board_.pinMiso, board_.pinMosi, board_.pinNss);
#else
    SPI.begin();
#endif
  } else {
    SPI.begin();
  }

  module_ = new Module(board_.pinNss, board_.pinDio0, board_.pinRst, RADIOLIB_NC, SPI);
  radio_ = new SX1278(module_);

  const RadioConfig& c = radioConfig_;
  int16_t rc = radio_->begin(c.freqHz / 1e6f, c.bwHz / 1e3f, c.sf, c.cr, c.syncWord,
                             c.txPowerDbm, c.preamble, 0);
  if (rc != RADIOLIB_ERR_NONE) {
    state_ = LinkState::Idle;
    return false;
  }
  radio_->setCRC(true);
  radio_->setDio0Action(onDio0, RISING);

  beaconMsgId_ = board_.random32();
  uint32_t first = kFirstBeaconMinMs + board_.random32() % (kFirstBeaconMaxMs - kFirstBeaconMinMs);
  nextBeaconMs_ = millis() + first;

  startReceive();
  return true;
}

void CarrierNode::loop() {
  for (size_t i = 0; i < transportCount_; ++i) pollTransport(transports_[i]);

  if (state_ == LinkState::Idle) return;  // rádio não iniciou

  // O rádio é atendido pela interrupção do DIO0 e, como reserva, pela leitura
  // do registrador de IRQ via SPI a cada kIrqPollMs. Assim o nó continua
  // funcionando se o fio do DIO0 estiver solto ou no pino errado.
  const bool fromIrq = gRadioIrq;
  if (fromIrq || millis() - lastIrqPollMs_ >= kIrqPollMs) {
    gRadioIrq = false;
    lastIrqPollMs_ = millis();
    handleRadioIrq(fromIrq);
  }

  // Segurança: se o TxDone nunca chegar, volta a escutar.
  if (state_ == LinkState::Transmitting &&
      millis() - txStartedMs_ > txAirtimeMs_ * 2 + 2000) {
    log(logl::kError, "timeout na transmissao");
    finishTx(Status::RadioFailure, 0);
  }

  maybeSendBeacon();
  serviceTxQueue();
}

// ---------------------------------------------------------------- rádio

bool CarrierNode::applyRadioConfig(const RadioConfig& c) {
  bool ok = radio_->setFrequency(c.freqHz / 1e6f) == RADIOLIB_ERR_NONE &&
            radio_->setBandwidth(c.bwHz / 1e3f) == RADIOLIB_ERR_NONE &&
            radio_->setSpreadingFactor(c.sf) == RADIOLIB_ERR_NONE &&
            radio_->setCodingRate(c.cr) == RADIOLIB_ERR_NONE &&
            radio_->setSyncWord(c.syncWord) == RADIOLIB_ERR_NONE &&
            radio_->setOutputPower(c.txPowerDbm) == RADIOLIB_ERR_NONE &&
            radio_->setPreambleLength(c.preamble) == RADIOLIB_ERR_NONE;
  if (ok) radioConfig_ = c;
  return ok;
}

void CarrierNode::startReceive() {
  if (radio_->startReceive() == RADIOLIB_ERR_NONE) {
    state_ = LinkState::Receiving;
  } else {
    log(logl::kError, "falha ao iniciar recepcao");
  }
}

void CarrierNode::handleRadioIrq(bool fromIrq) {
  // Bits do RegIrqFlags do SX127x.
  constexpr uint16_t kRxDone = 0x40;
  constexpr uint16_t kTxDone = 0x08;

  const uint16_t flags = radio_->getIRQFlags();
  bool handled = false;
  if (state_ == LinkState::Transmitting && (flags & kTxDone)) {
    radio_->finishTransmit();
    finishTx(Status::Ok, txAirtimeMs_);
    handled = true;
  } else if (state_ == LinkState::Receiving && (flags & kRxDone)) {
    handleReceived();  // readData() limpa as flags
    handled = true;
  }

  // Evento achado pela leitura, sem a interrupção ter disparado (nem logo
  // depois): o DIO0 não está chegando ao pino configurado.
  if (handled && !fromIrq && !gRadioIrq && !dio0Warned_) {
    if (++dio0Misses_ >= 2) {
      dio0Warned_ = true;
      char msg[96];
      snprintf(msg, sizeof(msg),
               "DIO0 sem sinal no GPIO%d: usando leitura por SPI; confira o fio", board_.pinDio0);
      log(logl::kWarn, msg);
    }
  }
}

void CarrierNode::finishTx(Status status, uint32_t airtimeMs) {
  Pending* p = inFlight_;
  inFlight_ = nullptr;
  if (p != nullptr) {
    if (status == Status::Ok) {
      ++statTx_;
      airtime_.spend(airtimeMs, millis());
      if (p->kind == TxKind::Relay) ++statRelayed_;
    }
    if (p->kind == TxKind::Host && p->replyTo != nullptr) {
      uint8_t out[3] = {static_cast<uint8_t>(status)};
      writeU16(out + 1, static_cast<uint16_t>(airtimeMs > 0xFFFF ? 0xFFFF : airtimeMs));
      send(p->replyTo, cmd::kTx | cmd::kResponseBit, p->seq, out, sizeof(out));
    }
    p->used = false;
  }
  startReceive();
}

void CarrierNode::handleReceived() {
  uint8_t buf[kMaxRadioPacket];
  size_t len = radio_->getPacketLength();
  if (len == 0 || len > sizeof(buf)) return;
  if (radio_->readData(buf, len) != RADIOLIB_ERR_NONE) return;  // CRC do rádio falhou etc.

  const int16_t rssi = static_cast<int16_t>(lroundf(radio_->getRSSI()));
  long snr4 = lroundf(radio_->getSNR() * 4.0f);
  const int8_t snrQ = static_cast<int8_t>(snr4 < -128 ? -128 : (snr4 > 127 ? 127 : snr4));
  const uint32_t now = millis();

  RadioHeader h;
  if (parseHeader(buf, len, h) != ParseResult::Ok) return;
  ++statRx_;

  const bool dup = dedup_.checkAndInsert({h.src, h.msgId, h.type, h.fragIdx}, now);

  const bool isBeacon = h.type == static_cast<uint8_t>(PacketType::Beacon);
  if (isBeacon && !dup && h.hops == 0 && len >= kHeaderSize + 4) {
    neighbors_.update(readU32(buf + kHeaderSize), rssi, snrQ, now);
  }

  RxDecision d = decideRx(h, dup, appAddresses_, appConnected_, relayEnabled_);
  if (d.duplicate) {
    ++statDupDropped_;
    return;
  }

  if (d.deliver) {
    uint8_t evt[3 + kMaxRadioPacket];
    writeU16(evt, static_cast<uint16_t>(rssi));
    evt[2] = static_cast<uint8_t>(snrQ);
    memcpy(evt + 3, buf, len);
    emitEvent(cmd::kEvtRx, evt, 3 + len);
  }

  if (d.relay && applyRelayHop(buf, len)) {
    uint32_t due = now + relayDelayMs(rssi, board_.random32());
    if (!enqueue(buf, len, due, TxKind::Relay, 0, nullptr)) {
      log(logl::kWarn, "fila cheia: retransmissao descartada");
    }
  }
}

bool CarrierNode::enqueue(const uint8_t* data, size_t len, uint32_t dueMs, TxKind kind,
                          uint8_t seq, HostTransport* replyTo) {
  for (Pending& p : queue_) {
    if (p.used) continue;
    memcpy(p.data, data, len);
    p.len = static_cast<uint8_t>(len);
    p.dueMs = dueMs;
    p.kind = kind;
    p.seq = seq;
    p.replyTo = replyTo;
    p.used = true;
    return true;
  }
  return false;
}

void CarrierNode::serviceTxQueue() {
  if (state_ != LinkState::Receiving || inFlight_ != nullptr) return;

  const uint32_t now = millis();
  Pending* next = nullptr;
  for (Pending& p : queue_) {
    if (!p.used || static_cast<int32_t>(now - p.dueMs) < 0) continue;
    if (next == nullptr || static_cast<int32_t>(p.dueMs - next->dueMs) < 0) next = &p;
  }
  if (next == nullptr) return;

  const uint32_t airtimeMs =
      static_cast<uint32_t>(radio_->getTimeOnAir(next->len) / 1000UL) + 1;
  if (!airtime_.canSpend(airtimeMs, now)) {
    log(logl::kWarn, "limite de tempo de ar atingido");
    if (next->kind == TxKind::Host && next->replyTo != nullptr) {
      uint8_t out[3] = {static_cast<uint8_t>(Status::AirtimeLimit), 0, 0};
      send(next->replyTo, cmd::kTx | cmd::kResponseBit, next->seq, out, sizeof(out));
    }
    next->used = false;
    return;
  }

  if (radio_->startTransmit(next->data, next->len) != RADIOLIB_ERR_NONE) {
    inFlight_ = next;
    finishTx(Status::RadioFailure, 0);
    return;
  }
  inFlight_ = next;
  txStartedMs_ = now;
  txAirtimeMs_ = airtimeMs;
  state_ = LinkState::Transmitting;
}

// ---------------------------------------------------------------- BEACON

uint32_t CarrierNode::nextBeaconDelayMs() {
  return kBeaconPeriodMs - kBeaconJitterMs + board_.random32() % (2 * kBeaconJitterMs);
}

void CarrierNode::maybeSendBeacon() {
  const uint32_t now = millis();
  if (static_cast<int32_t>(now - nextBeaconMs_) < 0) return;
  nextBeaconMs_ = now + nextBeaconDelayMs();

  RadioHeader h{};
  h.version = kProtocolVersion;
  h.type = static_cast<uint8_t>(PacketType::Beacon);
  h.flags = 0;
  h.ttl = 0;  // só os vizinhos diretos ouvem
  h.hops = 0;
  h.src = board_.nodeId;
  h.dst = kBroadcast;
  h.msgId = ++beaconMsgId_;
  h.fragCount = 1;

  uint8_t buf[kMaxRadioPacket];
  size_t n = writeHeader(h, buf);
  writeU32(buf + n, board_.nodeId);
  n += 4;
  buf[n++] = board_.caps;
  // Os endereços atendidos são os do app conectado.
  const size_t count = appConnected_ ? appAddresses_.count() : 0;
  buf[n++] = static_cast<uint8_t>(count);
  for (size_t i = 0; i < count; ++i) {
    writeU32(buf + n, appAddresses_.at(i));
    n += 4;
  }

  dedup_.checkAndInsert({h.src, h.msgId, h.type, 0}, now);
  if (!enqueue(buf, n, now, TxKind::Beacon, 0, nullptr)) {
    log(logl::kWarn, "fila cheia: beacon adiado");
  }
}

// ---------------------------------------------------------------- link do host

void CarrierNode::pollTransport(HostTransport* t) {
  size_t idx = 0;
  while (idx < transportCount_ && transports_[idx] != t) ++idx;
  FrameDecoder& dec = decoders_[idx];

  if (t->takeDisconnectEvent() && t == activeHost_) {
    activeHost_ = nullptr;
    appConnected_ = false;
    appAddresses_.clear();
  }

  // Limita o trabalho por volta para o rádio não esperar.
  for (int budget = 0; budget < 512; ++budget) {
    int b = t->read();
    if (b < 0) break;
    switch (dec.feed(static_cast<uint8_t>(b))) {
      case FrameDecoder::Result::Frame:
        handleFrame(t, dec.command(), dec.seq(), dec.payload(), dec.payloadLen());
        break;
      case FrameDecoder::Result::BadCrc:
        sendError(t, Status::BadCrc, dec.seq());
        break;
      default:
        break;  // lixo na serial (ex.: mensagens do boot) é ignorado
    }
  }
}

void CarrierNode::send(HostTransport* t, uint8_t command, uint8_t seq, const uint8_t* payload,
                       size_t len) {
  if (t == nullptr || !t->connected()) return;
  uint8_t wire[kMaxEncodedFrame];
  size_t n = encodeFrame(command, seq, payload, len, wire);
  if (n > 0) t->write(wire, n);
}

void CarrierNode::sendStatus(HostTransport* t, uint8_t command, uint8_t seq, Status s) {
  uint8_t b = static_cast<uint8_t>(s);
  send(t, command | cmd::kResponseBit, seq, &b, 1);
}

void CarrierNode::sendError(HostTransport* t, Status code, uint8_t refSeq) {
  uint8_t out[2] = {static_cast<uint8_t>(code), refSeq};
  send(t, cmd::kEvtError, 0, out, sizeof(out));
}

void CarrierNode::emitEvent(uint8_t command, const uint8_t* payload, size_t len) {
  if (appConnected_) send(activeHost_, command, 0, payload, len);
}

void CarrierNode::log(uint8_t level, const char* text) {
  uint8_t out[1 + 120];
  size_t n = strnlen(text, 120);
  out[0] = level;
  memcpy(out + 1, text, n);
  emitEvent(cmd::kEvtLog, out, 1 + n);
}

void CarrierNode::handleFrame(HostTransport* t, uint8_t command, uint8_t seq,
                              const uint8_t* payload, size_t len) {
  // O último transporte que falou com o dispositivo é o app ativo.
  activeHost_ = t;
  appConnected_ = true;

  switch (command) {
    case cmd::kHello: {
      static const char kFw[] = CARRIER_FW_VERSION;
      uint8_t out[9 + sizeof(kFw)];
      out[0] = kProtocolVersion;
      out[1] = board_.hwId;
      writeU32(out + 2, board_.nodeId);
      out[6] = board_.caps | (relayEnabled_ ? caps::kRelay : 0);
      out[7] = static_cast<uint8_t>(kMaxRadioPacket);
      const size_t fwLen = sizeof(kFw) - 1;
      out[8] = static_cast<uint8_t>(fwLen);
      memcpy(out + 9, kFw, fwLen);
      send(t, cmd::kHello | cmd::kResponseBit, seq, out, 9 + fwLen);
      break;
    }

    case cmd::kSetAddresses: {
      if (len < 1 || len != 1 + 4 * static_cast<size_t>(payload[0]) ||
          payload[0] > AddressSet::kCapacity) {
        sendStatus(t, command, seq, Status::InvalidParam);
        break;
      }
      const size_t count = payload[0];
      uint32_t addrs[AddressSet::kCapacity];
      for (size_t i = 0; i < count; ++i) addrs[i] = readU32(payload + 1 + 4 * i);
      appAddresses_.set(addrs, count);
      sendStatus(t, command, seq, Status::Ok);
      break;
    }

    case cmd::kSetRadio: {
      RadioConfig c;
      if (!decodeRadioConfig(payload, len, c)) {
        sendStatus(t, command, seq, Status::InvalidParam);
      } else if (state_ == LinkState::Idle) {
        sendStatus(t, command, seq, Status::RadioFailure);
      } else if (state_ == LinkState::Transmitting) {
        sendStatus(t, command, seq, Status::QueueFull);  // ocupado: o app tenta de novo
      } else {
        bool ok = applyRadioConfig(c);
        startReceive();
        sendStatus(t, command, seq, ok ? Status::Ok : Status::RadioFailure);
      }
      break;
    }

    case cmd::kGetRadio: {
      uint8_t out[kRadioConfigSize];
      encodeRadioConfig(radioConfig_, out);
      send(t, command | cmd::kResponseBit, seq, out, sizeof(out));
      break;
    }

    case cmd::kTx: {
      RadioHeader h;
      Status s = Status::Ok;
      if (state_ == LinkState::Idle) {
        s = Status::RadioFailure;
      } else if (parseHeader(payload, len, h) != ParseResult::Ok) {
        s = Status::InvalidParam;
      } else if (!enqueue(payload, len, millis(), TxKind::Host, seq, t)) {
        s = Status::QueueFull;
      } else {
        // Marca como visto para descartar o eco que voltar pela mesh.
        dedup_.checkAndInsert({h.src, h.msgId, h.type, h.fragIdx}, millis());
      }
      if (s != Status::Ok) {
        uint8_t out[3] = {static_cast<uint8_t>(s), 0, 0};
        send(t, command | cmd::kResponseBit, seq, out, sizeof(out));
      }
      break;  // no sucesso, o TX_RESULT sai depois da transmissão
    }

    case cmd::kGetStats: {
      uint8_t out[24];
      const uint32_t now = millis();
      writeU32(out, now / 1000);
      writeU32(out + 4, statRx_);
      writeU32(out + 8, statTx_);
      writeU32(out + 12, statRelayed_);
      writeU32(out + 16, statDupDropped_);
      writeU32(out + 20, airtime_.usedLastHour(now));
      send(t, command | cmd::kResponseBit, seq, out, sizeof(out));
      break;
    }

    case cmd::kSetRelay: {
      if (len != 1) {
        sendStatus(t, command, seq, Status::InvalidParam);
        break;
      }
      relayEnabled_ = payload[0] != 0;
      sendStatus(t, command, seq, Status::Ok);
      break;
    }

    case cmd::kGetNeighbors: {
      uint8_t out[1 + NeighborTable::kCapacity * 9];
      const uint32_t now = millis();
      size_t n = 1;
      out[0] = static_cast<uint8_t>(neighbors_.count());
      for (size_t i = 0; i < neighbors_.count(); ++i) {
        const Neighbor& nb = neighbors_.at(i);
        uint32_t ageS = (now - nb.lastSeenMs) / 1000;
        writeU32(out + n, nb.nodeId);
        writeU16(out + n + 4, static_cast<uint16_t>(nb.rssi));
        out[n + 6] = static_cast<uint8_t>(nb.snrQ);
        writeU16(out + n + 7, static_cast<uint16_t>(ageS > 0xFFFF ? 0xFFFF : ageS));
        n += 9;
      }
      send(t, command | cmd::kResponseBit, seq, out, n);
      break;
    }

    default:
      sendError(t, Status::UnknownCommand, seq);
      break;
  }
}

}  // namespace carrier

#endif  // ARDUINO
