# Segurança

Resumo do modelo de segurança do Carrier v0. O formato exato está em
[`protocol/PROTOCOL.md`](../protocol/PROTOCOL.md) §5.

## O que é protegido

| Item | Protegido? | Como |
|---|---|---|
| Conteúdo das mensagens e imagens | **Sim** | ChaCha20-Poly1305 com uma chave por conversa |
| Integridade (ninguém altera no caminho) | **Sim** | Tag AEAD, que também cobre o cabeçalho (exceto `ttl_hops`) |
| Quem fala com quem (endereços) | **Não** | O cabeçalho vai em claro para a mesh conseguir rotear |
| Quando e quanto se fala | **Não** | Qualquer um escuta o rádio |
| Presença na área | **Não** | O BEACON anuncia os endereços atendidos |

## Chaves

- A **identidade** é um par Ed25519 + X25519, gerado no app na criação da conta.
- A **chave privada** fica só no app:
  - Windows: protegida com DPAPI (escopo do usuário, com entropia própria) no arquivo
    `identity.json` do perfil;
  - Android: Android Keystore (para envolver a chave);
  - iOS: Keychain.
- **Chave da conversa direta:** X25519 + HKDF, derivada localmente. Nunca é transmitida.
- **Chave de grupo:** aleatória, distribuída por mensagem direta cifrada.
- **O dispositivo LoRa nunca recebe chave nenhuma.**

## Verificação

Os contatos são adicionados por QR code ou código em texto. O app mostra o **número de segurança**
(8 grupos de 5 dígitos), e as duas pessoas comparam pessoalmente. Enquanto não houver
verificação, a conversa aparece como "não verificada". No Windows, o botão "Verificar chave" da
conversa mostra o número e permite marcar o contato como verificado (ou desfazer a marcação).
O estado fica salvo com o contato e aparece também em Contatos.

## Fotos

- O app **recodifica** a foto a partir dos pixels antes de enviar. Assim, saem só os pixels
  reduzidos: nada de EXIF, GPS, data, modelo da câmera ou nome do arquivo.
- A foto recebida é salva com um nome aleatório na pasta `media` do perfil. O nome nunca vem do
  remetente.
- Fotos em HD chegam em AVIF e são decodificadas pelo Magick.NET (ImageMagick + libheif). Os bytes
  vêm de outra pessoa, então o app só os lê como AVIF (sem deixar o ImageMagick adivinhar o
  formato) e recusa dimensões acima de 4096 px antes de decodificar. Manter o pacote atualizado
  faz parte da segurança do app.
- No v0, o histórico (`chats.json`) e as fotos (`media`) ficam **sem cifra no disco**, protegidos
  só pelas permissões da conta do Windows. Só a identidade usa DPAPI.

## Nonces

O nonce vem de `src + msg_id + frag_idx + tipo`. O `msg_id` é um **contador salvo em disco que
nunca se repete**. Repetir um nonce com a mesma chave quebra a ChaCha20-Poly1305, então:

- o contador é gravado **antes** do envio (o Windows reserva blocos de 64 e grava o fim do bloco
  antes de usar o primeiro; depois de fechar ou travar, recomeça no fim do bloco);
- ao restaurar um backup, o contador salta adiante, por exemplo +2³⁰;
- com a mesma identidade em dois aparelhos, cada aparelho usa uma faixa separada do contador
  (a definir).

## Limitações conhecidas do v0

1. **Sem forward secrecy:** se a chave privada vazar, as mensagens antigas capturadas podem ser
   decifradas. Plano: ratchet no v1.
2. **Metadados expostos:** os endereços aparecem em claro.
3. **BEACON sem assinatura:** um nó pode anunciar endereços falsos. O impacto é só no
   roteamento, não no conteúdo.
4. **Endereços de 4 bytes:** colisões são raras, mas possíveis. O app recusa um contato cujo
   endereço já seja o seu ou de outro contato e pede um novo código.
5. **Negação de serviço:** alguém pode transmitir lixo e ocupar o canal. Não há defesa no rádio.

## Regras para quem contribui (humanos e agents)

- Não implementar primitivas criptográficas à mão. Usar libsodium/NSec, Lazysodium ou CryptoKit.
- Não registrar chaves, textos claros ou nonces em logs.
- Toda mudança em §5 do protocolo passa por revisão e ganha vetores de teste novos.
