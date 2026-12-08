// Ra-01 (SX1278) na WeMos D1 (ESP8266). Veja hardware/WIRING.md.
//
// Existem duas serigrafias de WeMos D1 no formato Arduino Uno, e os mesmos
// nomes "Dx" levam a GPIOs DIFERENTES. Confira qual é a sua placa:
//
// | Ra-01 | GPIO | D1 R2 (marcação estilo D1 mini: SCL/D1, SDA/D2, SS/D8) | D1 R1 antiga (D10/SS, D13/SCK...) |
// |-------|------|---------------------------------------------------------|-----------------------------------|
// | SCK   | 14   | SCK/D5                                                  | D13/SCK                           |
// | MISO  | 12   | MISO/D6                                                 | D12/MISO                          |
// | MOSI  | 13   | MOSI/D7                                                 | D11/MOSI                          |
// | NSS   | 15   | SS/D8                                                   | D10/SS                            |
// | RST   | 16   | D0                                                      | D2                                |
// | DIO0  | 4    | SDA/D2                                                  | D4/D14/SDA                        |
//
// Na R2, "D4" é o GPIO2 e "D3" é o GPIO0: ligar o DIO0 ali impede o boot
// (o bootloader mostra boot mode:(2,6) ou (1,6)).
//
// O GPIO15 precisa estar em nível baixo no boot. Se a placa não iniciar com o
// módulo ligado, passe o NSS para o GPIO5 (R2: SCL/D1; R1: D3/D15/SCL) e
// compile com -D CARRIER_D1_NSS_GPIO5.
#pragma once

#ifdef CARRIER_D1_NSS_GPIO5
#define CARRIER_PIN_NSS 5
#else
#define CARRIER_PIN_NSS 15
#endif
#define CARRIER_PIN_RST 16
#define CARRIER_PIN_DIO0 4
