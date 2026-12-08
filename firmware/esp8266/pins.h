// Ra-01 (SX1278) no WeMos D1 R1 (ESP8266). Veja hardware/WIRING.md.
//
// | Ra-01 | Marcação na D1 R1 | GPIO |
// |-------|-------------------|------|
// | SCK   | D13/SCK (D5)      | 14   |
// | MISO  | D12/MISO (D6)     | 12   |
// | MOSI  | D11/MOSI (D7)     | 13   |
// | NSS   | D10/SS (D8)       | 15   |
// | RST   | D2                | 16   |
// | DIO0  | D4/D14/SDA        | 4    |
//
// O GPIO15 precisa estar em nível baixo no boot. Se a placa não iniciar com o
// módulo ligado, passe o NSS para o GPIO5 (D3/D15/SCL) e compile com
// -D CARRIER_D1_NSS_GPIO5.
#pragma once

#ifdef CARRIER_D1_NSS_GPIO5
#define CARRIER_PIN_NSS 5
#else
#define CARRIER_PIN_NSS 15
#endif
#define CARRIER_PIN_RST 16
#define CARRIER_PIN_DIO0 4
