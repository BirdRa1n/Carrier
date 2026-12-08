// Ra-01 (SX1278) no ESP32 DevKit (esp32dev), no barramento VSPI.
// Veja hardware/ESP32-WIRING.md.
//
// | Ra-01 | ESP32 GPIO | Observação |
// |-------|------------|------------|
// | SCK   | 18         | VSPI SCK |
// | MISO  | 19         | VSPI MISO |
// | MOSI  | 23         | VSPI MOSI |
// | NSS   | 5          | VSPI SS (pino de strapping; tem pull-up e fica alto no boot, o que é o certo para o NSS) |
// | RST   | 27         | sem função no boot |
// | DIO0  | 26         | aceita interrupção |
#pragma once

#define CARRIER_PIN_SCK 18
#define CARRIER_PIN_MISO 19
#define CARRIER_PIN_MOSI 23
#define CARRIER_PIN_NSS 5
#define CARRIER_PIN_RST 27
#define CARRIER_PIN_DIO0 26
