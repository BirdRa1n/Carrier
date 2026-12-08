# Carrier para Windows

App de mensagens do Carrier para Windows 10 (19041+) e Windows 11.

> **Estado:** primeira versão da interface com o tema Fluent (claro e escuro), em **modo
> demonstração**: ainda não há conexão com o dispositivo, criptografia nem banco de dados.

## Stack

| Item | Escolha |
|---|---|
| UI | WinUI 3 (Windows App SDK 2.7), XAML, app não empacotado |
| Linguagem | C# / .NET 10 (TFM `net10.0-windows10.0.26100.0`, mínimo Windows 10 19041) |
| MVVM | CommunityToolkit.Mvvm |
| Controles extras | CommunityToolkit.WinUI (SettingsControls) |
| Serial | `System.IO.Ports` |
| BLE | `Windows.Devices.Bluetooth` (WinRT) |
| Criptografia | NSec.Cryptography (libsodium) |
| Banco | `Microsoft.Data.Sqlite` |
| Chaves | DPAPI (`ProtectedData`, escopo do usuário) |
| Testes | xUnit, com os vetores de `protocol/test-vectors/` |

## Estrutura

As pastas marcadas com *(planejado)* ainda não existem.

```
apps/windows/
├── Carrier.sln
├── src/
│   ├── Carrier.App/            WinUI 3: Views (XAML), ViewModels, Themes, App.xaml
│   │   ├── Themes/             Fluent.xaml (Radio.xaml e Mesh.xaml: planejado)
│   │   ├── Styles/             estilos comuns, só com tokens Carrier*
│   │   ├── Services/           SettingsStore, ThemeService, DeviceService, SampleData (demonstração)
│   │   ├── ViewModels/         Conversations, Conversation, Message, Settings
│   │   └── Views/              Conversations, Settings, Network, Contacts
│   ├── Carrier.Core/           .NET puro, sem UI: protocolo, cripto, fragmentação, ACKs
│   │   ├── Protocol/           Cobs, Crc16, HostFrame(Reader), HostPayloads, RadioHeader, PacketBudget
│   │   ├── Link/               IByteLink, HostLinkClient (HELLO, comandos, eventos)
│   │   ├── Crypto/             (planejado) Identity, ConversationKey, Aead, SafetyNumber
│   │   └── Messaging/          (planejado) Fragmenter, Reassembler, AckTracker, MsgIdCounter
│   ├── Carrier.Transport/      SerialPortLink, SerialPortCatalog (BleLink: planejado)
│   └── Carrier.Storage/        (planejado) SQLite: contatos, conversas, mensagens
└── tests/
    └── Carrier.Core.Tests/     roda os vetores de teste
```

O `Carrier.Core` não depende do Windows, para poder ser testado em qualquer máquina e servir de
referência ao portar para Kotlin e Swift.

## Telas

1. **Primeira execução:** criar a identidade, escolher o dispositivo (COM/BLE) e testar a conexão (`HELLO`).
2. **Conversas:** lista à esquerda, conversa ao centro e painel "Detalhes" opcional à direita.
3. **Adicionar contato:** QR code ou código em texto, e comparação do número de segurança.
4. **Rede:** vizinhos, estatísticas e pacotes recebidos (atualiza a cada 10 s enquanto aberta).

## Conexão com o dispositivo

- `Configurações → Conexão USB` lista as portas COM pelo nome amigável (WMI); adaptadores
  CH340/CP210x/FTDI aparecem primeiro. A porta escolhida é lembrada e o app tenta reconectar
  sozinho ao abrir.
- A conexão abre a porta a 115200 8N1 com DTR/RTS desligados e faz o `HELLO` com algumas
  tentativas, porque o ESP pode reiniciar e soltar lixo de boot ao abrir a porta.
- Feche monitores seriais (PlatformIO, Arduino IDE) antes: a porta COM só aceita um programa.
5. **Configurações:** ver [docs/design/THEMES.md](../../docs/design/THEMES.md).

## Temas: como implementar

- Cada tema é um `ResourceDictionary` em `Themes/`, com `ThemeDictionaries` contendo as chaves
  `Light`, `Dark` e `HighContrast`. O `HighContrast` aponta para as cores do sistema.
- As views usam só `{ThemeResource CarrierXxx}` (tokens em `docs/design/THEMES.md`), nunca cores fixas.
- **Trocar de tema:** substitua o dicionário em `Application.Resources.MergedDictionaries` e force a
  reavaliação dos `ThemeResource`, alternando o `RequestedTheme` do elemento raiz.
- **Modo Sistema/Claro/Escuro:** `ElementTheme.Default/Light/Dark` no elemento raiz da janela.
- **Barra de título:** `ExtendsContentIntoTitleBar = true`. Atualize as cores dos botões do
  `AppWindow.TitleBar` a cada troca de modo.
- **Fundo:** `MicaBackdrop` no Fluent; cor sólida no Rádio e no Mesh.
- **Persistência:** JSON em `%LOCALAPPDATA%\Carrier\settings.json` (o app roda sem empacotamento
  MSIX, então `ApplicationData` não está disponível).
- **Fontes** (Inter, JetBrains Mono, Manrope): ficam em `Themes/Fonts/` e são referenciadas por
  `ms-appx:///Themes/Fonts/Arquivo.ttf#Nome`.

## Como rodar

Requisitos: .NET SDK 10. O Visual Studio 2022/2026, com a carga de trabalho "Desenvolvimento
de aplicativos do Windows", é opcional e serve para editar o XAML com Hot Reload.

```powershell
dotnet build apps/windows/Carrier.sln
```

```powershell
dotnet test apps/windows/Carrier.sln
```

```powershell
dotnet run --project apps/windows/src/Carrier.App
```

A preferência de aparência fica em `%LOCALAPPDATA%\Carrier\settings.json`. Apague o arquivo
para voltar ao padrão (Fluent, modo Sistema).
