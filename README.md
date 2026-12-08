# Carrier

Mensageiro **sem internet** sobre rádio **LoRa**, com criptografia de ponta a ponta e rede **mesh**.

Cada pessoa usa um app (Windows primeiro) ligado por serial USB ou BLE a um pequeno dispositivo
LoRa (ESP32 ou ESP8266 com o módulo Ra-01). As mensagens são cifradas no app. Os dispositivos por
perto repassam as mensagens uns dos outros sem conseguir lê-las.

## Estado

| Parte | Estado |
|---|---|
| Protocolo v0 | Rascunho ([protocol/PROTOCOL.md](protocol/PROTOCOL.md)) |
| Design do app Windows | 3 propostas + tela de Configurações ([canvas](https://claude.ai/artifact/DLbeSNyJvjiRkwxd5PiK7q)). Padrão: Fluent |
| App Windows | Interface Fluent (claro/escuro) em modo demonstração ([apps/windows](apps/windows/README.md)) |
| Firmware ESP32/ESP8266 | Em andamento ([firmware](firmware/)) |
| Apps Android/iOS | Futuro |

## Documentação

| Documento | Conteúdo |
|---|---|
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | Componentes, responsabilidades e fluxos |
| [docs/DECISIONS.md](docs/DECISIONS.md) | Decisões tomadas e motivos |
| [docs/SECURITY.md](docs/SECURITY.md) | Modelo de segurança e limitações |
| [docs/design/THEMES.md](docs/design/THEMES.md) | Temas do app Windows (claro e escuro) |
| [protocol/PROTOCOL.md](protocol/PROTOCOL.md) | Formatos de quadro, pacote e criptografia |
| [hardware/WIRING.md](hardware/WIRING.md) | Ligações do Ra-01 |
| [AGENTS.md](AGENTS.md) | Instruções para agentes de IA que trabalham no repositório |

## Estrutura

```
apps/        apps nativos (windows, android, apple)
firmware/    ESP32 e ESP8266 (PlatformIO)
protocol/    especificação e vetores de teste
hardware/    ligações e pinagens
docs/        arquitetura, decisões, segurança, design
```

## Aviso legal

A faixa de 433 MHz tem regras de potência e de tempo de transmissão. No Brasil, confira as
regras da Anatel antes de usar o projeto com potência alta.
