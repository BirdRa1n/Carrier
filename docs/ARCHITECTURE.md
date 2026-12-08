# Arquitetura do Carrier

## Objetivo

Um mensageiro **sem internet** que funciona por rádio LoRa. Cada pessoa tem:

- um **app** (Windows primeiro; Android e iOS depois), onde estão as conversas, as chaves e a interface;
- um **dispositivo LoRa** (ESP32 ou ESP8266 com módulo Ra-01/SX1278 em 433 MHz), ligado ao app por
  serial USB ou BLE.

As mensagens são **cifradas de ponta a ponta**. Os dispositivos formam uma **mesh**: quem está
perto ajuda a levar a mensagem dos outros, sem conseguir lê-la.

## Componentes

```
┌──────────────────────┐   serial / BLE   ┌───────────────────────┐   LoRa   ┌───────────────┐
│ App (nativo)         │ ◄──────────────► │ Dispositivo LoRa      │ ◄──────► │ Outros nós     │
│ • interface de chat  │  link do host    │ • modem de rádio      │   mesh   │ (repetidores)  │
│ • identidade, chaves │  (PROTOCOL §3)   │ • repetidor da mesh   │ (§4)     └───────────────┘
│ • cifra E2E (§5)     │                  │ • sem chaves          │
│ • histórico (SQLite) │                  │ • fila e tempo de ar  │
│ • fragmentação, ACKs │                  │                       │
└──────────────────────┘                  └───────────────────────┘
```

### App (o "cérebro")

- Cria e guarda a identidade (Ed25519 + X25519) e os contatos.
- Deriva a chave de cada conversa, cifra e decifra.
- Divide imagens e textos longos em fragmentos, controla os ACKs e reenvia o que faltar.
- Guarda o histórico localmente.
- Configura o rádio do dispositivo e mostra o estado da rede.

### Dispositivo (o "modem + repetidor")

- Transmite os pacotes que o app manda, e entrega ao app os que forem para ele.
- Retransmite os pacotes dos outros (flooding gerenciado com TTL e deduplicação).
- **Nunca** tem chaves e **nunca** decifra. Só lê o cabeçalho em claro.
- Funciona como repetidor mesmo sem nenhum app conectado.

### Por que essa divisão

| Decisão | Motivo |
|---|---|
| Criptografia no app | Se o dispositivo for perdido ou roubado, não há nada a extrair. As chaves ficam no armazenamento seguro do sistema |
| Mesh no firmware | A rede continua funcionando com o celular desligado. Um ESP sozinho num ponto alto vira repetidor |
| Cabeçalho em claro | Os repetidores precisam do destino, do ID e do TTL para rotear. O custo é que metadados ficam visíveis (ver [SECURITY.md](SECURITY.md)) |

## Repositório

```
carrier/
├── apps/
│   ├── windows/        WinUI 3 / C# (.NET): primeiro app
│   ├── android/        Kotlin / Jetpack Compose (futuro)
│   └── apple/          Swift / SwiftUI (futuro)
├── firmware/
│   ├── common/         biblioteca PlatformIO compartilhada (enquadramento, cabeçalho, mesh)
│   ├── esp32/          serial + BLE
│   └── esp8266/        só serial (WeMos D1 R1 ou R2)
├── protocol/
│   ├── PROTOCOL.md     fonte da verdade dos formatos
│   └── test-vectors/   vetores que todos os apps e o firmware precisam passar
├── hardware/           ligações, pinagens, fotos
└── docs/               arquitetura, decisões, segurança, design
```

## Fluxos principais

**Enviar texto:**

1. O app cifra o texto com a chave da conversa e monta o pacote (§4 e §5).
2. O app manda `TX` ao dispositivo, que transmite.
3. Os repetidores retransmitem até o TTL acabar.
4. O dispositivo de destino entrega ao app com `RX`, e esse app decifra.
5. O app de destino responde com um ACK cifrado, e o remetente marca a mensagem como "Entregue".

**Enviar foto:**

1. O app reduz a foto (lado maior de até 192 px, JPEG recodificado sem metadados, alvo de 3 KB) e
   mostra o custo (pacotes e segundos de rádio) antes de enviar.
2. Divide em fragmentos de até 222 bytes, todos com o mesmo `msg_id`, e cifra cada um.
3. O destino confirma com um bitmap dos fragmentos recebidos.
4. O remetente reenvia só os que faltaram.
5. A interface mostra o progresso dos dois lados ("Enviando pedaço 8 de 15…", "Recebendo de Ana:
   pedaço 5 de 15…").

**Primeiro contato:**

1. As duas pessoas trocam as chaves públicas por QR code ou código em texto, pessoalmente ou por
   outro canal.
2. As duas comparam o número de segurança.
3. A chave da conversa é derivada localmente. Nada disso passa pelo rádio.

## Limites físicos (para calibrar expectativas)

| Configuração | Alcance típico | Foto de ~3 KB |
|---|---|---|
| SF7 | centenas de metros | ~10 s |
| SF9 (padrão) | médio | ~30 s |
| SF12 | quilômetros | 2 a 3 min |

O texto chega praticamente na hora. A faixa de 433 MHz tem limites de potência e de tempo de
ar. Confira as regras da Anatel.
