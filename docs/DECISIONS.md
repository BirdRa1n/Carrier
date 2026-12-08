# Registro de decisões

Decisões de arquitetura, em ordem. Para mudar uma, adicione uma nova entrada que a substitua; não
apague as antigas.

---

## D-001 · Apps nativos, um por plataforma
**Data:** 2026-12-08 · **Estado:** aceita

Cada plataforma terá seu próprio app nativo: Windows em WinUI 3/C#, Android em Kotlin/Compose e
Apple em Swift/SwiftUI.

- **Alternativas consideradas:** Tauri 2 (Rust + web) e Flutter, com uma base única.
- **Motivo:** visual e integração nativos (BLE, armazenamento seguro, notificações).
- **Consequência:** o protocolo, a criptografia e a fragmentação serão implementados três vezes. Isso
  é mitigado por D-005.

## D-002 · Windows: WinUI 3 (Windows App SDK) + C# / .NET 10
**Data:** 2026-12-08 · **Estado:** aceita

| Necessidade | Solução |
|---|---|
| Serial USB e Bluetooth SPP | `System.IO.Ports.SerialPort` (o SPP aparece como COM) |
| BLE | `Windows.Devices.Bluetooth` (WinRT) |
| Criptografia | NSec (libsodium) |
| Banco local | `Microsoft.Data.Sqlite` |
| Chaves | DPAPI / Windows Credential Manager |

O WPF foi considerado e preterido: o WinUI 3 entrega Mica e Fluent de fábrica. Limitação aceita:
o WinUI 3 não tem designer visual, só XAML com Hot Reload.

## D-003 · Visual padrão Fluent, com temas trocáveis (só Windows)
**Data:** 2026-12-08 · **Estado:** aceita

O tema padrão é o **Fluent**. Na tela de Configurações, a pessoa pode trocar para **Rádio** ou
**Mesh**. Os três temas funcionam em modo **claro e escuro** (Sistema, Claro ou Escuro). Os
detalhes estão em [design/THEMES.md](design/THEMES.md).

A troca de tema existe só no app Windows. Os apps mobile seguem o visual nativo de cada sistema.

## D-004 · O dispositivo é "modem + repetidor"; a criptografia fica no app
**Data:** 2026-12-08 · **Estado:** aceita

O dispositivo não guarda chaves e só lê o cabeçalho em claro. A mesh roda no firmware, para
funcionar sem app conectado. Detalhes em [ARCHITECTURE.md](ARCHITECTURE.md).

## D-005 · Especificação + vetores de teste como contrato entre plataformas
**Data:** 2026-12-08 · **Estado:** aceita

O `protocol/PROTOCOL.md` é a fonte da verdade, e `protocol/test-vectors/` traz os casos que todo
app e o firmware precisam passar. Toda mudança no protocolo atualiza os dois no mesmo commit.

- **Alternativa adiada:** um núcleo único em Rust com bindings (UniFFI) para C#, Kotlin e Swift.
  Reavaliar se a lógica compartilhada crescer muito.

## D-006 · Criptografia: libsodium e primitivas padrão
**Data:** 2026-12-08 · **Estado:** aceita (v0)

As primitivas são X25519, Ed25519, HKDF-SHA256, ChaCha20-Poly1305 (IETF) e SHA-256/512.
**Nenhuma criptografia própria.** As bibliotecas por plataforma são NSec (C#), Lazysodium
(Kotlin) e CryptoKit (Swift). Limitação do v0: não há *forward secrecy*. Ver [SECURITY.md](SECURITY.md).

## D-007 · Firmware: PlatformIO + Arduino + RadioLib
**Data:** 2026-12-08 · **Estado:** aceita

- O **PlatformIO** cuida do build, das várias placas num projeto só, dos testes unitários no PC
  (`pio test -e native`), da CLI e da integração contínua. É o padrão profissional para projetos
  com mais de uma placa.
- No ESP32, a plataforma **pioarduino**, um fork da comunidade com o Arduino core 3.x, porque a
  plataforma oficial do PlatformIO parou no core 2.x.
- A **RadioLib** é mais completa e mantida que a biblioteca "LoRa" do Sandeep Mistry. Ela suporta
  o SX127x e também os rádios mais novos (SX126x) para o futuro.
- **Alternativa:** ESP-IDF puro. É o mais "profissional" no ESP32, mas não atende o ESP8266.
  Reavaliar se o ESP8266 sair do projeto.
- **Observação:** o ESP8266 não tem Bluetooth, então só faz serial. Para dispositivos novos,
  prefira o ESP32.

## D-008 · Ligação app ⇄ dispositivo por serial/BLE (não por Wi-Fi)
**Data:** 2026-12-08 · **Estado:** aceita

Substitui a ideia inicial de o ESP servir uma página web pelo Wi-Fi. Serial e BLE permitem um app
nativo de verdade, mantêm as chaves no app e economizam energia.

## D-009 · Documentação em português; código em inglês
**Data:** 2026-12-08 · **Estado:** aceita

Os documentos, comentários de alto nível e textos da interface ficam em pt-BR. Identificadores,
nomes de arquivos de código e mensagens de commit ficam em inglês.

## D-010 · App Windows sem empacotamento MSIX, por enquanto
**Data:** 2026-12-08 · **Estado:** aceita

O app roda como executável comum (`WindowsPackageType=None`, Windows App SDK autocontido). Isso
permite compilar e rodar só com o .NET SDK, sem certificado nem instalação. O TFM é
`net10.0-windows10.0.26100.0`, exigido pelo CommunityToolkit.WinUI, mas o mínimo continua sendo
o Windows 10 19041. Reavaliar o MSIX quando houver distribuição (loja, atualização automática).

## D-011 · Histórico em JSON e perfis no app Windows (v0)
**Data:** 2026-12-08 · **Estado:** aceita

Contatos e mensagens ficam em `chats.json`, reescrito a cada mudança, até existir o
`Carrier.Storage` com SQLite; com poucas conversas, isso basta e evita uma dependência agora. A
identidade fica em `identity.json`, protegida com DPAPI, e não no Credential Manager, que limita o
tamanho e complica cópias de segurança. A opção `--profile <nome>` separa os dados de cada
instância, para testar duas identidades com duas placas no mesmo PC.
- **Reavaliar** quando o histórico passar de alguns milhares de mensagens ou quando entrarem imagens.

## D-012 · Leitura serial em thread dedicada
**Data:** 2026-12-08 · **Estado:** aceita

`SerialStream.ReadAsync` não funciona com o driver do CH340 (cada leitura volta abortada), então o
`SerialPortLink` lê com chamadas bloqueantes numa thread própria e entrega os bytes por um canal.
Vale para todos os adaptadores, para ter um caminho só.

## D-013 · Reenvio depois de ACK perdido: o dispositivo entrega cópias repetidas ao app
**Data:** 2026-12-08 · **Estado:** aceita

Com a deduplicação do §4.3, o dispositivo do destino descartava os fragmentos reenviados quando o
ACK se perdia. Assim, o app nunca reconfirmava e o remetente terminava com "sem confirmação".
Agora, uma cópia repetida endereçada ao usuário conectado é entregue ao app (nunca retransmitida).
O app já ignora cópias na exibição e limita o ACK repetido a um por mensagem a cada tempo de ar
de um pacote de 255 bytes + 1 s.
- **Alternativas descartadas:** um campo `retry` no cabeçalho (muda o formato do pacote e o
  nonce) e um pedido de reconfirmação (um tipo de pacote a mais para o mesmo efeito).
- **Custo:** cópias que chegam por vários caminhos também sobem pela serial; com mensagens de
  até 255 bytes e poucos saltos, isso é desprezível.

## D-014 · Fotos: JPEG pequeno, recodificado no app e com confirmação de custo
**Data:** 2026-12-08 · **Estado:** aceita

O Windows reduz a foto com o Windows Imaging Component, testando do maior para o menor: lado de
192, 160, 128 e 96 px, com qualidade JPEG de 60% a 20%. Ele usa o primeiro resultado de até 3 KB
(cerca de 14 pacotes, uns 18 s de rádio em SF9). O envio é sempre JPEG, porque o Windows não
codifica WebP sem extensões e todo app consegue exibir JPEG. Antes de enviar, um diálogo mostra a
prévia, o tamanho, os pacotes e os segundos de rádio, já que uma foto ocupa o canal de todos os nós
por perto.
- **Alternativas descartadas:** enviar o arquivo original (dezenas de KB, minutos de tempo de ar e
  metadados expostos) e WebP (melhor compressão, mas sem codificador nativo no Windows).

## D-015 · Fotos HD (proposta): AVIF, prévia garantida e camada HD com código fountain
**Data:** 2026-12-08 · **Estado:** proposta (protótipo em `tools/image-lab`, nada no app ainda)

O protótipo comparou JPEG, JPEG 2000, JPEG XL e AVIF com o mesmo número de bytes de cada modo e
mediu a qualidade com o SSIMULACRA2 (média de 4 imagens):

| Formato | Garantida (3 KB, 320 px) | HD 720p (17 KB) | Full HD (31 KB) |
|---|---|---|---|
| JPEG | 37 | −5 | −10 |
| JPEG 2000 | 49 | 46 | 44 |
| JPEG XL | 46 | 51 | 49 |
| **AVIF** | **57** | **62** | **63** |

- **Formato:** AVIF (libavif com dav1d para decodificar, licenças BSD), no lugar do JPEG XL que
  tinha sido pensado antes. Nesses tamanhos, o AVIF ganha de 11 a 13 pontos. O JPEG não serve
  para HD.
- **Transporte:** uma prévia de ~2 KB com 50% de símbolos de reparo vai primeiro. Depois vem a
  camada HD como um único bloco com código fountain (RaptorQ) e 25% de reparo, sem ACK por
  pacote. No fim, o destino pede de uma vez os símbolos que faltam (NACK), e qualquer símbolo
  novo serve.
  - Com 20% de perda, a prévia chega em 94% das vezes e o HD completa sem pedido em 85%.
  - Com 30% de perda, o HD custa ~160 pacotes, contra 208 pacotes e 5 rodadas de ACK no esquema
    de hoje.
- **Custo da prévia:** ~10% do tempo de ar, e a nota do HD cai de 63 para 54.
- **Alternativas descartadas:**
  - Dividir o HD em faixas, cada uma com seu reparo: blocos pequenos precisam de mais folga, e a
    nota caiu.
  - Um bloco FEC sem pedido no fim: falha em 99% das vezes com 30% de perda.
  - JPEG XL progressivo truncado: a libjxl disponível não decodifica arquivo cortado, e o AVIF
    ganhou mesmo assim.
- **Antes de implementar:**
  - Repetir o teste com fotos de câmera, que comprimem pior.
  - Definir o tipo de pacote STREAM e o NACK no `protocol/PROTOCOL.md`.
  - Medir a perda real em rajadas nas placas.

## D-016 · STREAM: Reed-Solomon de Cauchy, rajadas com `msg_id` próprio e NACK por quantidade
**Data:** 2026-12-08 · **Estado:** aceita (especificada no `PROTOCOL.md` §5.7; ainda sem implementação)

Detalha o transporte da D-015.
- **Código:** Reed-Solomon sistemático com matriz de Cauchy sobre GF(2⁸), e não RaptorQ. Com até
  256 símbolos por camada (~54 KB), ele cabe nas fotos dos modos e é ótimo: decodifica com
  exatamente `K` símbolos quaisquer. É simples de implementar igual em C#, Kotlin e Swift, e de
  conferir por vetores. O RaptorQ (RFC 6330) só compensaria com blocos muito maiores, e não há
  biblioteca madura para .NET.
- **Rajadas:** cada rajada usa um `msg_id` novo, e os campos `frag_idx`/`frag_count` numeram os
  pacotes dela. Assim o nonce nunca se repete, e o firmware deduplica e repassa sem mudança.
- **NACK:** um ACK com `status = 2` e só a quantidade de símbolos que falta por camada. Como
  qualquer símbolo novo serve, não é preciso dizer quais se perderam. Pela mesma razão, a ordem
  de envio não importa, e o entrelaçamento proposto antes deixou de ser necessário.
- **Alternativas descartadas:**
  - RaptorQ: mais complexo, e sem ganho nesse tamanho.
  - Um tipo de pacote NACK separado: o ACK já tem o campo `status`.
  - `esi` de 16 bits: o limite de 256 símbolos por camada basta para os modos.
