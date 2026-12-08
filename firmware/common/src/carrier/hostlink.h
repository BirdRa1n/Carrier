// Link do host (app ⇄ dispositivo), PROTOCOL.md §3: quadros COBS terminados
// em 0x00; depois de decodificado: cmd u8, seq u8, payload, crc u16 (LE).
#pragma once

#include <stddef.h>
#include <stdint.h>

#include "carrier/cobs.h"

namespace carrier {

constexpr size_t kMaxFrame = 320;  // quadro decodificado, com cmd, seq e crc
constexpr size_t kFrameOverhead = 4;
constexpr size_t kMaxFramePayload = kMaxFrame - kFrameOverhead;
// Pior caso no fio: COBS do quadro inteiro + o 0x00 final.
constexpr size_t kMaxEncodedFrame = cobsMaxEncodedSize(kMaxFrame) + 1;

namespace cmd {
// App → dispositivo (a resposta é cmd | 0x80)
constexpr uint8_t kHello = 0x01;
constexpr uint8_t kSetAddresses = 0x02;
constexpr uint8_t kSetRadio = 0x03;
constexpr uint8_t kGetRadio = 0x04;
constexpr uint8_t kTx = 0x05;
constexpr uint8_t kGetStats = 0x06;
constexpr uint8_t kSetRelay = 0x07;
constexpr uint8_t kGetNeighbors = 0x08;
constexpr uint8_t kResponseBit = 0x80;
// Eventos espontâneos (seq = 0)
constexpr uint8_t kEvtRx = 0xA0;
constexpr uint8_t kEvtLog = 0xA1;
constexpr uint8_t kEvtError = 0xBF;
}  // namespace cmd

enum class Status : uint8_t {
  Ok = 0,
  BadCrc = 1,
  UnknownCommand = 2,
  InvalidParam = 3,
  QueueFull = 4,
  AirtimeLimit = 5,
  RadioFailure = 6,
};

// Monta um quadro pronto para o fio (COBS + 0x00) em `out`, que precisa ter
// kMaxEncodedFrame bytes. Retorna o tamanho, ou 0 se o payload for grande demais.
size_t encodeFrame(uint8_t command, uint8_t seq, const uint8_t* payload, size_t len,
                   uint8_t* out);

// Junta bytes que chegam aos pedaços (serial ou BLE) e entrega quadros
// completos e válidos.
class FrameDecoder {
 public:
  enum class Result : uint8_t {
    None,      // ainda juntando bytes
    Frame,     // quadro válido disponível em command()/seq()/payload()
    BadCrc,    // quadro descartado: CRC inválido (seq() traz o seq lido, se houver)
    BadFrame,  // quadro descartado: COBS inválido ou curto demais
    Overflow,  // quadro descartado: maior que kMaxFrame
  };

  Result feed(uint8_t byte);
  void reset();

  uint8_t command() const { return frame_[0]; }
  uint8_t seq() const { return frameLen_ >= 2 ? frame_[1] : 0; }
  const uint8_t* payload() const { return frame_ + 2; }
  size_t payloadLen() const { return frameLen_ >= kFrameOverhead ? frameLen_ - kFrameOverhead : 0; }

 private:
  uint8_t raw_[kMaxEncodedFrame] = {};
  size_t rawLen_ = 0;
  bool overflowed_ = false;
  uint8_t frame_[kMaxEncodedFrame] = {};
  size_t frameLen_ = 0;
};

}  // namespace carrier
