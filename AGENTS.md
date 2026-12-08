# AGENTS.md — instruções para agentes de IA

Leia este arquivo inteiro antes de mexer no repositório. Ele vale para qualquer agente (Claude
Code, Codex, Copilot etc.). O `CLAUDE.md` apenas importa este arquivo.

## O projeto em 30 segundos

O Carrier é um mensageiro sem internet sobre LoRa, com:

- **App nativo** por plataforma (Windows/WinUI 3 primeiro), que guarda as chaves e faz toda a criptografia;
- **Dispositivo LoRa** (ESP32/ESP8266 + Ra-01), que é só "modem + repetidor da mesh" e **nunca** tem chaves;
- **Protocolo** especificado em `protocol/PROTOCOL.md`, a fonte da verdade.

Contexto completo: `docs/ARCHITECTURE.md`. Por que as coisas são como são: `docs/DECISIONS.md`.

## Mapa do repositório

| Pasta | Conteúdo | Leia antes |
|---|---|---|
| `protocol/` | Especificação e vetores de teste | `PROTOCOL.md` |
| `apps/windows/` | App WinUI 3 / C# | `apps/windows/README.md`, `docs/design/THEMES.md` |
| `apps/android/`, `apps/apple/` | Futuros apps nativos | `protocol/PROTOCOL.md` |
| `firmware/` | PlatformIO: `common/`, `esp32/`, `esp8266/` | `firmware/README.md`, `hardware/` |
| `hardware/` | Ligações e pinagens | `WIRING.md` |
| `docs/` | Arquitetura, decisões, segurança, design | — |

## Regras de ouro

1. **O protocolo manda.** Uma mudança em formato de quadro, pacote ou criptografia começa pelo
   `protocol/PROTOCOL.md`, atualiza `protocol/test-vectors/` e registra no histórico do protocolo,
   tudo no mesmo commit. Nunca faça um app ou o firmware "divergir um pouquinho".
2. **O dispositivo não tem chaves.** Não adicione ao firmware nada que guarde chaves, decifre ou
   assine conteúdo.
3. **Não invente criptografia.** Use libsodium/NSec (C#), Lazysodium (Kotlin) ou CryptoKit (Swift),
   e só as primitivas de `docs/SECURITY.md`. Nada de chaves, texto claro ou nonce em logs.
4. **O `msg_id` nunca se repete:** ele faz parte do nonce. Salve o contador antes de transmitir.
5. **Temas (Windows):** as views usam só os tokens `Carrier*` via `{ThemeResource}`, nunca cores fixas.
   Toda tela funciona em claro, escuro e alto contraste. O padrão é o Fluent.
6. **Decisões novas** ganham uma entrada em `docs/DECISIONS.md`. Não altere entradas antigas:
   crie uma nova que as substitua.
7. **Idioma:** documentação e textos da interface em **português (pt-BR)**; código, identificadores
   e mensagens de commit em **inglês**.
8. **Limites do rádio:** pacotes de no máximo 255 bytes, com 224 úteis. Pense em bytes, não em JSON.
   Respeite o limite de tempo de ar e não suba a potência padrão sem motivo, por causa das regras
   da Anatel.

## Trabalho em paralelo

Às vezes há mais de uma sessão de agente trabalhando no repositório ao mesmo tempo, cada uma
numa área:

- **Sessão de firmware:** só `firmware/` e arquivos novos em `hardware/`.
- **Sessão de apps/docs:** `apps/`, `docs/`, `protocol/` e os arquivos da raiz.

Não edite a área de outra sessão. Para mudar o protocolo a partir da sessão de firmware, peça à
sessão principal. Não faça commit nem troque de branch sem que o usuário peça.

## Comandos

| Área | Compilar | Testar |
|---|---|---|
| Firmware | `pio run -d firmware` | `pio test -d firmware -e native` |
| Windows | `dotnet build apps/windows/Carrier.sln` | `dotnet test apps/windows/Carrier.sln` |

Atualize esta tabela quando os projetos existirem ou os comandos mudarem.

## Hardware de teste disponível

- WeMos D1 R2 (ESP8266, marcação estilo D1 mini) + Ra-01 (pinagem em `hardware/WIRING.md`);
- ESP32 + Ra-01.
