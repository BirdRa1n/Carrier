# image-lab — laboratório de fotos em HD

Protótipo **offline** que apoia a proposta de fotos em HD/Full HD pelo rádio (D-015 em
`docs/DECISIONS.md`). Nada daqui vai para o app. Ele responde a duas perguntas:

1. **Qual formato dá a melhor imagem em poucos bytes?** Compara JPEG, JPEG 2000, JPEG XL e
   AVIF nos orçamentos dos modos (Garantida ≈ 3 KB, HD 720p ≈ 17 KB, Full HD ≈ 31 KB) e mede a
   qualidade percebida com o SSIMULACRA2.
2. **Como mandar sem depender de cada pacote?** Simula, com o mesmo tempo de ar, três formas de
   transmitir sob 10, 20 e 30% de perda aleatória:
   - **ARQ (hoje):** um arquivo, confirmação por bitmap e reenvio dos pedaços que faltam;
   - **FEC único:** um arquivo mais 25% de símbolos de reparo, enviado uma vez (tudo ou nada);
   - **Camadas (proposta):** prévia garantida (≈ 2 KB, 50% de reparo) mais a camada HD num único
     bloco com código fountain (25% de reparo). O que faltar da camada HD é pedido uma vez no
     fim (NACK), e qualquer símbolo novo serve.

## Como rodar

```powershell
python -m venv .venv
.venv\Scripts\python -m pip install -r requirements.txt
.venv\Scripts\python lab.py --out results
```

Sem `--images`, o script usa quatro papéis de parede 4K que vêm com o Windows
(`C:\Windows\Web\Wallpaper\...`), que são imagens públicas. Para testar com fotos de câmera de
verdade, que têm ruído e textura e comprimem pior, passe `--images foto1.jpg foto2.jpg ...`.
`--skip-sweep` pula a varredura de resolução, que é a parte mais lenta.

Saídas em `results/`:

- `results.json`: todas as medições (`compare`, `sweep` e `loss`);
- `crop_<modo>_<codec>.png`: recortes 1:1 da primeira imagem, para comparar lado a lado;
- `layered_<modo>_<codec>_{preview,hd}.png`: a prévia ampliada e a camada HD.

## Como ler o SSIMULACRA2

| Nota | Leitura |
|---|---|
| 90 | Indistinguível do original |
| 70 | Alta qualidade |
| 50 | Média: artefatos visíveis, mas a foto é boa |
| 30 | Baixa: borrada ou em blocos, mas dá para entender a cena |
| < 10 | Muito ruim |

Notas negativas existem e indicam que a imagem está muito distante do original.

## Limites do protótipo

- A perda é aleatória e independente. No rádio ela costuma vir em rajadas, e o entrelaçamento
  dos símbolos é o que aproxima uma coisa da outra.
- O código fountain é tratado como ideal: com `k` símbolos quaisquer, decodifica. O RaptorQ real
  precisa de `k` + 1 ou 2 símbolos na maior parte das vezes.
- A libjxl do `imagecodecs` não decodifica arquivo truncado, então a “prévia” é uma imagem à
  parte, e não o começo progressivo do arquivo HD. Isso custa cerca de 2 KB a mais por foto.
