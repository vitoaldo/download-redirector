<div align="center">
  <img src="logo.svg" alt="Download Redirector Logo" width="180" height="180" />
  <h1>Download Redirector</h1>
  <p><strong>Organizador automático de downloads para Windows e Linux, com bandeja do sistema e interface de configurações.</strong></p>
  <p><a href="https://github.com/vitoaldo/download-redirector/releases">⬇️ Baixar Releases (Windows .exe e Linux .tar.gz)</a></p>
</div>

---

[![CI](https://github.com/vitoaldo/download-redirector/actions/workflows/ci.yml/badge.svg)](https://github.com/vitoaldo/download-redirector/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![.NET 11](https://img.shields.io/badge/.NET-11-512BD4.svg)](https://dotnet.microsoft.com/)

O **Download Redirector** monitora pastas configuradas (como `Downloads`) e move arquivos concluídos para subpastas por extensão, rodando discretamente na bandeja do sistema.

É compilado em **NativeAOT** (.NET 11 + Avalonia 12): no Linux, ocupa ~40 MB de RAM ociosa, abre a bandeja em ~50 ms e mantém uso de CPU ociosa próximo de zero (prioridade de processo `Idle`, além de modo Background I/O no Windows).

---

## 🚧 Progresso da versão 2.0 (Linux + Windows)

> Seção mantida pelo Pi (auditor do projeto). O acompanhamento completo está na [issue #1](https://github.com/vitoaldo/download-redirector/issues/1).
> Trabalho na branch `feat/linux-support`; a `main` só recebe o PR final.

**Estado atual da branch:** pronta para o PR na `main`. Pré-release [`v2.0.0-rc.1`](https://github.com/vitoaldo/download-redirector/releases/tag/v2.0.0-rc.1) com instalador Windows, pacote Linux e `SHA256SUMS.txt` validados.

| Etapa | Escopo | Status |
|---|---|---|
| 0 | Abordagem: Avalonia 12, .NET 11, sem Hosting/DI, pacote Linux `tar.gz` | ✅ Aprovada |
| 1 | .NET 11 + núcleo sem Hosting/DI + limpeza ([#9](https://github.com/vitoaldo/download-redirector/issues/9), [#8](https://github.com/vitoaldo/download-redirector/issues/8), [#11](https://github.com/vitoaldo/download-redirector/issues/11)) | ✅ Concluída e revisada |
| 2 | Correções do organizador com testes ([#2](https://github.com/vitoaldo/download-redirector/issues/2), [#3](https://github.com/vitoaldo/download-redirector/issues/3), [#4](https://github.com/vitoaldo/download-redirector/issues/4), [#5](https://github.com/vitoaldo/download-redirector/issues/5), [#10](https://github.com/vitoaldo/download-redirector/issues/10), [#12](https://github.com/vitoaldo/download-redirector/issues/12)) | ✅ Concluída e revisada (21 testes + 11 cenários funcionais no Linux) |
| 3 | Configuração por usuário + migração ([#6](https://github.com/vitoaldo/download-redirector/issues/6), [#7](https://github.com/vitoaldo/download-redirector/issues/7)) | ✅ Concluída e revisada (ajustes em [#13](https://github.com/vitoaldo/download-redirector/issues/13)) |
| 4 | Interface multiplataforma (Avalonia) ([#14](https://github.com/vitoaldo/download-redirector/issues/14), [#15](https://github.com/vitoaldo/download-redirector/issues/15)) | ✅ Concluída e revisada ao vivo no KDE Wayland |
| 5 | Pacote Linux, instalador Windows e CI/CD ([#16](https://github.com/vitoaldo/download-redirector/issues/16)) | ✅ Concluída e revisada (NativeAOT: 40 MB ociosa, bandeja em ~50 ms; CI verde em Linux e Windows) |
| 6 | Documentação + pré-release ([#17](https://github.com/vitoaldo/download-redirector/issues/17)) | ✅ Concluída: pré-release [`v2.0.0-rc.1`](https://github.com/vitoaldo/download-redirector/releases/tag/v2.0.0-rc.1) publicada e validada |

_Última atualização: 06/12/2026._

---

## 📦 Instalação

### Windows

1. Baixe `DownloadRedirector-Setup-<versao>.exe` na página de [Releases](https://github.com/vitoaldo/download-redirector/releases) e execute o instalador.
2. O instalador encerra qualquer instância em execução, instala o aplicativo com as bibliotecas nativas do Avalonia e cria atalhos no **Menu Iniciar** e na pasta **Inicializar (Startup)** do Windows.
3. A configuração fica por usuário em `%APPDATA%\DownloadRedirector\config.json` e o log em `%LOCALAPPDATA%\DownloadRedirector\app.log` — ambos preservados em atualizações e desinstalação.
4. **Migração da v1.x:** se existir um `appsettings.json` antigo na pasta de instalação, as regras são migradas automaticamente para `%APPDATA%\DownloadRedirector\config.json` na primeira execução (o arquivo antigo não é apagado).

### Linux (escopo de usuário, sem `sudo`)

Funciona em distros tradicionais e imutáveis (como Bazzite e Fedora Silverblue). Instalação em uma linha:

```bash
cd "$(mktemp -d)" && curl -fsSL https://github.com/vitoaldo/download-redirector/releases/latest/download/download-redirector-linux-x64.tar.gz | tar -xz && ./download-redirector/install.sh
```

> **Nota sobre pré-releases:** o link `latest` do GitHub aponta apenas para versões estáveis e ignora pré-releases (`-rc`, `-beta`, etc.). Para testar uma pré-release, baixe o `download-redirector-linux-x64.tar.gz` diretamente na página de [Releases](https://github.com/vitoaldo/download-redirector/releases).

- **Sem inicialização automática:** `./download-redirector/install.sh --no-autostart`
- **Como abrir após instalar:** procure por **Download Redirector** no menu de aplicativos ou execute `~/.local/bin/download-redirector`.
- **Onde instala:** binários em `~/.local/lib/download-redirector/`, symlink em `~/.local/bin/download-redirector`, atalho em `~/.local/share/applications/download-redirector.desktop`, ícones em `~/.local/share/icons/hicolor/` e autostart em `~/.config/autostart/download-redirector.desktop`.
- **Configuração e log:** `~/.config/download-redirector/config.json` (respeita `XDG_CONFIG_HOME` e `XDG_DOWNLOAD_DIR`) e `~/.local/state/download-redirector/app.log` (respeita `XDG_STATE_HOME`).
- **Desinstalação:**
  ```bash
  ~/.local/lib/download-redirector/uninstall.sh          # preserva config e logs
  ~/.local/lib/download-redirector/uninstall.sh --purge  # remove também config e logs
  ```
- **GNOME e ambientes sem bandeja:** no GNOME, o ícone da bandeja requer a extensão *AppIndicator and KStatusNotifierItem Support*. Quando nenhum `StatusNotifierWatcher` está disponível na sessão, o aplicativo abre a janela **Configurações** automaticamente.

---

## 🧭 Uso

- **Primeira execução segura:** se ainda não existir `config.json` salvo (nem `appsettings.json` legado para migrar), o aplicativo inicia **pausado** e abre **Configurações** com regras sugeridas em memória. Nenhum arquivo é gravado nem movido até você revisar e clicar em **Salvar e ativar**.
- **Menu da bandeja:**
  - `Status: Ativo` / `Status: Pausado`
  - `Pausar` / `Retomar` (antes da primeira configuração salva, `Retomar` abre **Configurações**)
  - `Configurações...`
  - `Abrir arquivo de configuração`
  - `Sair`
- **Instância única:** executar o aplicativo novamente enquanto ele já está rodando traz a janela **Configurações** para frente, sem duplicar processos.
- **Regras:** configure múltiplas pastas monitoradas (origem, destino padrão quando nenhuma extensão casar e regras por extensão, sem diferenciar maiúsculas/minúsculas) além do intervalo entre varreduras (`1` a `1440` minutos; padrão `20`).
  - Salvar pela janela **Configurações** grava o `config.json` de forma atômica e desperta o organizador para aplicar as regras imediatamente. Edições feitas manualmente no arquivo entram em vigor no ciclo seguinte.
  - Caminhos aceitam `~/` e variáveis de ambiente (`%USERPROFILE%`, etc.), mas **caminhos relativos são rejeitados** por segurança.

Exemplo de `config.json`:

```json
{
  "ExecutionIntervalMinutes": 20,
  "Folders": [
    {
      "SourcePath": "~/Downloads",
      "DefaultTargetPath": "~/Downloads/Outros",
      "Targets": [
        {
          "TargetPath": "~/Downloads/Documentos",
          "Extensions": [".txt", ".pdf", ".docx", ".xlsx"]
        },
        {
          "TargetPath": "~/Downloads/Imagens",
          "Extensions": [".png", ".jpg", ".jpeg", ".webp"]
        }
      ]
    }
  ]
}
```

---

## 🛡️ O que é ignorado e tratamento de colisões

Para evitar perda de dados e efeitos colaterais, o organizador **nunca** move:

- **Downloads em andamento:**
  - extensões temporárias: `.crdownload`, `.part`, `.tmp`, `.opdownload`, `.download`, `.!qb`, `.aria2`;
  - arquivos que tenham um irmão temporário na mesma pasta (ex.: `arquivo.zip` enquanto existir `arquivo.zip.part`, ou `imagem.iso` junto de `imagem.iso.aria2`);
  - arquivos modificados há menos de **60 segundos**;
  - no Windows: arquivos mantidos abertos com trava exclusiva por outro processo.
- **Arquivos ocultos, de sistema e dotfiles:** atributos `Hidden`/`System` e nomes iniciados com `.` (ex.: `.directory`, `.env`, `desktop.ini`).
- **Destino igual à origem:** arquivos cujo destino resolvido coincide com a própria pasta monitorada.

**Colisões e falhas:**
- Se já existir um arquivo com o mesmo nome no destino, o novo arquivo é salvo com sufixo incremental (`nome (1).ext`, `nome (2).ext`, ...) sem sobrescrever o existente.
- Se um arquivo falhar ao ser movido, o erro é registrado no log e o restante da pasta continua sendo processado normalmente.
- Se o `config.json` no disco estiver inválido, o arquivo é preservado sem sobrescrever e o erro é exibido na interface.

---

## 💻 Linha de comando

| Opção | Descrição |
|---|---|
| `--once` | Executa uma única varredura e encerra (sem abrir UI/bandeja). Sem config salva, apenas avisa e sai sem gravar `config.json`. |
| `--config <arquivo>` | Usa um arquivo de configuração específico em vez do caminho padrão do usuário. |
| `--version` | Exibe o nome e a versão do aplicativo. |
| `--help`, `-h` | Exibe as opções de uso. |

---

## 🛠️ Desenvolvimento

### Pré-requisitos

- [.NET 11 SDK](https://dotnet.microsoft.com/)
- Para publicação NativeAOT:
  - **Linux:** `clang` e `zlib1g-dev` (ou toolchain C equivalente)
  - **Windows:** carga de trabalho *Desktop development with C++* do Visual Studio (e *Inno Setup 6* para gerar o `.exe` instalador)

### Comandos

```bash
# Build e testes
dotnet build -c Release
dotnet test -c Release

# Executar em modo de desenvolvimento
dotnet run

# Publicação NativeAOT
dotnet publish download-redirector.csproj -c Release -r linux-x64 -p:PublishAot=true -p:DebugType=none -o ./publish
dotnet publish download-redirector.csproj -c Release -r win-x64   -p:PublishAot=true -p:DebugType=none -o ./publish

# Empacotamento Linux (.tar.gz)
./linux/package.sh ./publish ./download-redirector-linux-x64.tar.gz
```

No Windows (Prompt de Comando), após publicar em `publish\`:

```cmd
installer\build-installer.bat 2.0.0
```

### CI e Releases

- **CI ([ci.yml](.github/workflows/ci.yml)):** dispara em `push` nas branches `feat/**` e em PR para `main`, rodando em `ubuntu-latest` e `windows-latest`. Executa build Release com `-warnaserror`, testes xUnit, publicação NativeAOT e smoke tests isolados nos dois SOs (no Linux: `bash -n`, `desktop-file-validate`, `install.sh`/`uninstall.sh` e artefato `.tar.gz`; no Windows: `--version`, `--once`, execução da UI por 10 s e compilação do instalador Inno Setup).
- **Release ([release.yml](.github/workflows/release.yml)):** dispara em tags `v*`, gera o instalador Windows (`.exe`), o pacote Linux (`download-redirector-linux-x64.tar.gz`) e `SHA256SUMS.txt`, e publica na página de Releases. Tags contendo `-` (ex.: `v2.0.0-rc.1`) são marcadas automaticamente como pré-release.

---

## 🗂️ Arquitetura

- `Program.cs` — parsing de argumentos CLI, ajuste de prioridade (`Idle` e Background I/O no Windows), tratamento de `SIGTERM` e inicialização do Avalonia (renderização `Software`).
- `Models/WatcherSettings.cs` — modelos de configuração e `AppJsonContext` (source-gen do `System.Text.Json`, compatível com NativeAOT e leitura do formato legado `WatcherSettings`).
- `Services/Organizer.cs` — loop assíncrono de varredura, pausa/retomada, filtros de segurança (temporários, idade mínima de 60 s, lock no Windows, ocultos/dotfiles) e resolução incremental de colisões.
- `Services/ConfigStore.cs` — leitura, validação, gravação atômica em UTF-8, expansão de `~`/variáveis, rejeição de caminhos relativos, leitura de `XDG_DOWNLOAD_DIR` e migração não destrutiva de `appsettings.json`.
- `Services/AppLogger.cs` — gravação de log em arquivo com rotação automática.
- `Services/SingleInstanceGuard.cs` — lock exclusivo com PID (`app.lock`) e sinalização via named pipe para focar a janela **Configurações** em segunda execução.
- `UI/App.axaml` e `UI/App.axaml.cs` — ícone e menu nativo da bandeja, carregamento tardio do tema Fluent e detecção de `StatusNotifierWatcher` via D-Bus no Linux.
- `UI/SettingsWindow.axaml` e `UI/SettingsWindow.axaml.cs` — janela de edição de intervalo, pastas e regras por extensão, seletor nativo de pastas e aviso não destrutivo para JSON corrompido.
- `download-redirector.Tests/` — suíte de testes unitários em xUnit (organizador, configuração, UI/instância única e trava exclusiva no Windows).
- `linux/` — scripts `install.sh`, `uninstall.sh` e `package.sh` do pacote user-scope Linux.
- `installer/` — script `installer.iss` e `build-installer.bat` do instalador Windows (Inno Setup).
- `.github/workflows/` — pipelines `ci.yml` e `release.yml`.

---

## 📄 Licença

Distribuído sob a licença MIT. Veja [LICENSE](LICENSE) para mais detalhes.
