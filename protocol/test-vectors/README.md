# Vetores de teste

Arquivos JSON com entradas fixas e saídas esperadas. **Todos** os apps (C#, Kotlin, Swift) e o
firmware (onde se aplica) precisam passar neles nos testes automatizados. Se dois apps passam
nos mesmos vetores, eles conversam.

## Arquivos previstos

| Arquivo | Cobre | Quem usa |
|---|---|---|
| `cobs.json` | Codificação e decodificação COBS (§3.2) | Firmware, apps |
| `crc16.json` | CRC-16/CCITT-FALSE (§3.2) | Firmware, apps |
| `host-frames.json` | Quadros completos do link do host (§3.3) | Firmware, apps |
| `radio-header.json` | Cabeçalho do pacote de rádio, com e sem FRAG (§4.1) | Firmware, apps |
| `identity.json` | Chaves fixas → endereço do usuário e número de segurança (§5.1, §5.2) | Apps |
| `dm-key.json` | X25519 + HKDF → chave da conversa (§5.3) | Apps |
| `aead.json` | Nonce, AAD, texto → pacote cifrado (§5.4) | Apps |
| `fragmentation.json` | Texto longo → fragmentos → remontagem (§5.4, §5.5) | Apps |
| `content.json` | Conteúdo decifrado de texto e de imagem, e os fragmentos da imagem (§5.5) | Apps |
| `stream.json` | GF(2⁸), símbolos Reed-Solomon de duas camadas, decodificação, pacotes STREAM cifrados e NACK (§5.7) | Apps |

## Formato

```json
{
  "spec": "PROTOCOL.md §3.2",
  "protocol_version": 0,
  "cases": [
    { "name": "exemplo", "input": { "hex": "..." }, "expected": { "hex": "..." } }
  ]
}
```

Bytes sempre em hexadecimal minúsculo, sem separadores.

## Regras

- Ao mudar o `PROTOCOL.md`, atualize ou crie os vetores afetados **no mesmo commit**.
- Os vetores de criptografia devem ser gerados com uma implementação de referência, como a
  libsodium ou a `cryptography` do Python, nunca à mão.
- *Status:* `identity.json`, `dm-key.json`, `aead.json`, `fragmentation.json`, `content.json` e `stream.json` foram gerados por
  [`tools/generate_crypto_vectors.py`](tools/generate_crypto_vectors.py), com a biblioteca
  `cryptography` do Python, independente da libsodium usada pelos apps. O app Windows os verifica
  em `Carrier.Core.Tests`, exceto o `stream.json`, que entra junto com a implementação do §5.7.
  Os demais arquivos ainda faltam.

## Como regerar

```powershell
python -m venv .venv
.venv\Scripts\pip install cryptography
.venv\Scripts\python protocol\test-vectors\tools\generate_crypto_vectors.py
```

As chaves são fixas, então a saída não muda entre execuções. Não regere os vetores para fazer um
teste passar: se eles mudarem, o protocolo mudou.
