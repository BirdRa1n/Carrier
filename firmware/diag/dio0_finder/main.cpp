// Diagnóstico: descobre em qual GPIO do ESP8266 o DIO0 do Ra-01 está ligado.
//
// O DIO0 sobe para nível alto quando a transmissão termina (TxDone) e só
// desce quando as flags de IRQ são limpas. O programa lê os GPIOs candidatos
// antes de transmitir e logo depois do TxDone: o pino que passa de 0 para 1
// é o DIO0. Saída em texto na serial, 115200 baud.
//
// Grave com: pio run -e d1_r1_dio0_finder -t upload
#include <Arduino.h>
#include <RadioLib.h>
#include <SPI.h>

#include "../../esp8266/pins.h"

namespace {

// GPIOs livres que um fio solto poderia estar usando (fora SPI, NSS, RST e a serial).
const uint8_t kCandidates[] = {0, 2, 4, 5};
constexpr size_t kN = sizeof(kCandidates);
constexpr uint16_t kTxDone = 0x08;

Module* mod = new Module(CARRIER_PIN_NSS, RADIOLIB_NC, CARRIER_PIN_RST, RADIOLIB_NC);
SX1278 radio(mod);

void readAll(uint8_t* out) {
  for (size_t i = 0; i < kN; ++i) out[i] = digitalRead(kCandidates[i]);
}

void printLevels(const char* label, const uint8_t* v) {
  Serial.printf("  %-14s", label);
  for (size_t i = 0; i < kN; ++i) Serial.printf(" GPIO%u=%u", kCandidates[i], v[i]);
  Serial.println();
}

}  // namespace

void setup() {
  Serial.begin(115200);
  delay(300);
  Serial.println();
  Serial.println("=== DIO0_FINDER ===");

  for (uint8_t p : kCandidates) pinMode(p, INPUT);

  SPI.begin();
  int16_t rc = radio.begin(433.0, 125.0, 9, 5, 0x12, 2, 8, 0);
  if (rc != RADIOLIB_ERR_NONE) {
    Serial.printf("RESULTADO: radio nao respondeu (codigo %d)\n", rc);
    return;
  }

  uint8_t hits[kN] = {};
  const int kRounds = 5;
  int txDoneSeen = 0;

  for (int r = 1; r <= kRounds; ++r) {
    uint8_t before[kN], after[kN], cleared[kN];
    radio.standby();
    delay(20);
    readAll(before);

    uint8_t payload[8] = {'d', 'i', 'a', 'g', static_cast<uint8_t>('0' + r)};
    radio.startTransmit(payload, sizeof(payload));
    uint32_t t0 = millis();
    while (!(radio.getIRQFlags() & kTxDone) && millis() - t0 < 3000) delay(1);
    bool done = radio.getIRQFlags() & kTxDone;
    readAll(after);
    radio.finishTransmit();  // limpa as flags: o DIO0 volta a 0
    delay(5);
    readAll(cleared);

    Serial.printf("Rodada %d: TxDone %s\n", r, done ? "ok" : "NAO veio");
    printLevels("antes:", before);
    printLevels("no TxDone:", after);
    printLevels("depois:", cleared);
    if (done) ++txDoneSeen;
    for (size_t i = 0; i < kN; ++i) {
      if (done && before[i] == 0 && after[i] == 1 && cleared[i] == 0) ++hits[i];
    }
    delay(300);
  }

  // Etapa 2: DIO1. Numa recepção única com timeout curto, o DIO1 (mapeamento
  // 00 = RxTimeout) sobe quando o tempo acaba. Registradores do SX127x:
  // 0x01 RegOpMode, 0x12 RegIrqFlags, 0x1F RegSymbTimeoutLsb, 0x40 RegDioMapping1.
  uint8_t dio1Hits[kN] = {};
  int timeoutsSeen = 0;
  for (int r = 1; r <= 3; ++r) {
    uint8_t before[kN], after[kN], cleared[kN];
    radio.standby();
    mod->SPIwriteRegister(0x40, 0x00);  // DIO0 = RxDone, DIO1 = RxTimeout
    mod->SPIwriteRegister(0x1F, 0x20);  // timeout de 32 símbolos (~130 ms em SF9)
    mod->SPIwriteRegister(0x12, 0xFF);  // limpa as flags
    delay(5);
    readAll(before);
    mod->SPIsetRegValue(0x01, 0x06, 2, 0);  // modo RXSINGLE
    uint32_t t0 = millis();
    while (!(radio.getIRQFlags() & 0x80) && millis() - t0 < 2000) delay(1);
    bool timedOut = radio.getIRQFlags() & 0x80;
    readAll(after);
    mod->SPIwriteRegister(0x12, 0xFF);
    delay(5);
    readAll(cleared);
    Serial.printf("DIO1 rodada %d: RxTimeout %s\n", r, timedOut ? "ok" : "NAO veio");
    printLevels("antes:", before);
    printLevels("no timeout:", after);
    printLevels("depois:", cleared);
    if (timedOut) ++timeoutsSeen;
    for (size_t i = 0; i < kN; ++i) {
      if (timedOut && before[i] == 0 && after[i] == 1 && cleared[i] == 0) ++dio1Hits[i];
    }
  }

  Serial.print("RESULTADO: ");
  bool found = false;
  for (size_t i = 0; i < kN; ++i) {
    if (hits[i] == txDoneSeen && txDoneSeen > 0) {
      Serial.printf("DIO0 esta ligado no GPIO%u. ", kCandidates[i]);
      found = true;
    }
    if (dio1Hits[i] == timeoutsSeen && timeoutsSeen > 0) {
      Serial.printf("O fio no GPIO%u esta no DIO1 do modulo, nao no DIO0. ", kCandidates[i]);
      found = true;
    }
  }
  if (!found) {
    Serial.printf("nenhum GPIO candidato acompanhou o DIO0 (%d TxDone) nem o DIO1 (%d timeouts). "
                  "O fio deve estar solto ou num pino fora da lista.",
                  txDoneSeen, timeoutsSeen);
  }
  Serial.println();
  Serial.println("=== FIM ===");
}

void loop() {}
