# WinUI Toolbox

**WinUI Toolbox** is a VS Code-caliber, extensible **WinUI 3** Windows developer workbench built with C# and .NET 8 (`net8.0-windows10.0.19041.0`, `x64`, unpackaged + self-contained Windows App SDK).

Out of the box, `Toolbox.App` is a clean, blank workbench shell with **zero compile-time references to any extension**. At runtime it dynamically discovers extension folders containing `extension.json` manifests, loads them (along with extension-private managed NuGet and native DLLs such as `e_sqlite3.dll`) into collectible `AssemblyLoadContext` instances without locking managed DLLs on disk, and supports **portable `.tbx`/`.zip` packaging & Zip-Slip-safe live hot-installation, live hot-reload & enable/disable, Workspace Profiles, Activity Bar pinning/reordering, Action Console & 500-entry Action History, dynamic cross-extension context menus (`IFileActionRegistry`), side-by-side split panes, Zen/Focus Mode, a searchable Keybindings Reference, a 5-theme Settings Studio (including Classic98), and a built-in Create New Extension Scaffold Wizard**.

---

## Architecture

```text
WinUIToolbox/
├── Directory.Build.props                       # Shared TFM, WindowsAppSDK version & extension deploy root
├── WinUIToolbox.sln                            # 27 projects: Contracts, App, 24 Extensions, Tests
├── artifacts/
│   └── extensions/                             # Dev extension output directory (auto-discovered at runtime)
│       ├── file-explorer/                      # Extension #1:  File Explorer
│       ├── json-schema-builder/                # Extension #2:  JSON Schema Generator & Builder
│       ├── api-client/                         # Extension #3:  REST & HTTP API Studio
│       ├── dev-tools/                          # Extension #4:  DevTools Swiss-Army Knife
│       ├── terminal-runner/                    # Extension #5:  Terminal & System Workbench
│       ├── sqlite-studio/                      # Extension #6:  SQLite & Data Studio (Microsoft.Data.Sqlite + e_sqlite3.dll)
│       ├── git-workbench/                      # Extension #7:  Git Workbench
│       ├── markdown-studio/                    # Extension #8:  Markdown & Notes Studio
│       ├── data-studio/                        # Extension #9:  Universal Data Studio
│       ├── log-inspector/                      # Extension #10: Log & Event Stream Analyzer
│       ├── network-studio/                     # Extension #11: Network, TLS & Local Mock Server Studio
│       ├── diagram-studio/                     # Extension #12: Architecture & Mermaid Diagram Studio
│       ├── snippet-vault/                      # Extension #13: Snippet Vault, Smart Clipboard & Text Pipeline
│       ├── windows-system/                     # Extension #14: Windows System Suite (Registry, Devices, Software, Env)
│       ├── code-workbench/                     # Extension #15: Code Workbench (Editor, Diagnostics, Patch, Tests, Libs)
│       ├── utilities-hub/                      # Extension #16: Utilities Hub (Decimal/Prog Calc, Passwords, Scratch, Web)
│       ├── document-studio/                    # Extension #17: Document Studio (PDF, DOCX, XLSX, Windows OCR)
│       ├── publishing-studio/                  # Extension #18: Publishing Studio (Reports, Transcripts, Design Refs)
│       ├── ai-mcp-studio/                      # Extension #19: AI & Automation Studio (Model Client, Local API, MCP)
│       ├── power-rename/                       # Extension #20: PowerRename & Batch File Toolkit
│       ├── crypto-qr-studio/                   # Extension #21: Crypto, Keys & QR Studio
│       ├── hex-compression/                    # Extension #22: Hex Inspector & Compression Lab
│       ├── realtime-api/                       # Extension #23: WebSocket, SSE & GraphQL Studio
│       └── hosts-services/                     # Extension #24: Hosts File, Windows Services & Scheduled Tasks
├── src/
│   ├── Toolbox.Contracts/                      # Shared contracts (IToolboxExtension, IWorkbenchService, IFileActionRegistry, ...)
│   ├── Toolbox.App/                            # Blank VS Code-style WinUI 3 host shell + live hot-reload & .tbx installer
│   └── Extensions/
│       ├── Toolbox.Extension.FileExplorer/
│       ├── Toolbox.Extension.JsonSchemaBuilder/
│       ├── Toolbox.Extension.ApiClient/
│       ├── Toolbox.Extension.DevTools/
│       ├── Toolbox.Extension.TerminalRunner/
│       ├── Toolbox.Extension.SqliteStudio/
│       ├── Toolbox.Extension.GitWorkbench/
│       ├── Toolbox.Extension.MarkdownStudio/
│       ├── Toolbox.Extension.DataStudio/
│       ├── Toolbox.Extension.LogInspector/
│       ├── Toolbox.Extension.NetworkStudio/
│       ├── Toolbox.Extension.DiagramStudio/
│       ├── Toolbox.Extension.SnippetVault/
│       ├── Toolbox.Extension.WindowsSystem/
│       ├── Toolbox.Extension.CodeWorkbench/
│       ├── Toolbox.Extension.UtilitiesHub/
│       ├── Toolbox.Extension.DocumentStudio/
│       ├── Toolbox.Extension.PublishingStudio/
│       ├── Toolbox.Extension.AiMcpStudio/
│       ├── Toolbox.Extension.PowerRename/
│       ├── Toolbox.Extension.CryptoQrStudio/
│       ├── Toolbox.Extension.HexCompression/
│       ├── Toolbox.Extension.RealtimeApi/
│       └── Toolbox.Extension.HostsServices/
└── tests/
    └── Toolbox.Tests/                          # xUnit automated test suite
```

### Live Hot-Reload, `.tbx` Packaging & Plugin Isolation (`ExtensionLoadContext`)

- `Toolbox.App.csproj` references **only** `Toolbox.Contracts.csproj`—never any extension project.
- At startup (and on live Reload / Hot-Install), `ExtensionManager` scans extension directories for `*\extension.json`:
  1. `%TOOLBOX_EXTENSIONS_DIR%` (optional environment variable override)
  2. `<AppBaseDir>\extensions\` (standalone drop-in folder next to `Toolbox.App.exe`)
  3. `%LocalAppData%\WinUIToolbox\extensions\` (per-user & `.tbx` hot-installed extensions)
  4. `<RepoRoot>\artifacts\extensions\` (automatically detected during local development)
- **Portable `.tbx` / `.zip` Packaging (`ExtensionPackageService`)**:
  - **Export `.tbx`**: Export any loaded extension (including private NuGet DLLs & `runtimes/`) directly from Extensions Manager into a portable `.tbx` archive.
  - **Live Hot-Install `.tbx` / `.zip`**: Install any `.tbx` / `.zip` package via Extensions Manager or Command Palette (`workbench.installExtensionPackage`). Validates `extension.json` & entry assembly, blocks path traversal (**Zip-Slip protection**), extracts atomically into `%LocalAppData%\WinUIToolbox\extensions\<id>\`, and hot-loads immediately with **zero restart**.
  - **Live Uninstall**: Unloads and deletes user-installed extensions cleanly.
- Each enabled extension loads inside its own **collectible** `ExtensionLoadContext : AssemblyLoadContext`:
  - Delegates `Toolbox.Contracts`, Windows App SDK / WinUI 3, WinRT, and .NET assemblies to `AssemblyLoadContext.Default`, preserving interface and `UIElement` type identity.
  - Resolves extension-private managed NuGet DLLs via unlocked `LoadFromStream` so DLLs are never file-locked on Windows during live rebuild + hot-reload.
  - Resolves extension-private native DLLs (e.g., `e_sqlite3.dll`) via `AssemblyDependencyResolver` plus fallback probing of `<extDir>`, `<extDir>\runtimes\win-x64\native`, `<extDir>\runtimes\win\native`, and `<extDir>\x64`.
  - Wraps host services in per-extension scoped proxies so **disabling or reloading an extension live** cleanly removes all of its Activity Bar items, Commands, File Actions, Status Bar items, EventBus subscriptions, and open Tabs.

---

## Workbench Platform v4 + v5 Features

- **Workspace Profiles & Activity Bar Pinning/Reordering (`WorkspaceProfileService`)**:
  - Instant profile presets via Status Bar, Extensions Manager, Settings Studio, or Command Palette (`workbench.switchProfile`):
    - **All Tools (24)** — every loaded extension visible on the rail.
    - **Full-Stack Dev** — File Explorer, Git Workbench, Terminal & System, Code Workbench, API Studio, Realtime & GraphQL, DevTools, PowerRename, and Markdown.
    - **Data & Backend** — SQLite Studio, Data Studio, JSON Schema Builder, Log Inspector, Network & Mock, Realtime & GraphQL, Crypto & QR, Hex Lab, and AI / MCP.
    - **Windows & Ops** — Windows System Suite, Hosts & Services, Terminal & System, PowerRename, Network & Mock, Log Inspector, Utilities Hub, and File Explorer.
    - **Docs & Architecture** — Diagram Studio, Markdown & Notes, Document Studio, Publishing Studio, Snippets & Pipeline, File Explorer.
  - Per-extension **Pin / Unpin** and **Move Up / Move Down** ordering in Extensions Manager persisted in `settings.json` (commands stay active in Command Palette regardless of rail visibility).
- **Action Console (`workbench.openActionConsole`) & 500-Entry Action History (`workbench.openActionHistory`)**:
  - Browse/search every registered host + extension command (100+ actions), pass optional string or JSON/array payload, click **Invoke Action**, and inspect status, elapsed ms, and diagnostics.
  - 500-entry ring buffer recording command executions across Command Palette, UI clicks, and Action Console with 1-click **Re-Run**.
- **24-Extension Scale Ergonomics**: Smooth vertically scrollable Activity Bar rail, live `"Filter extensions..."` search box + category filter chips on Welcome view, and a horizontally scrollable middle Status Bar lane preventing status collision.
- **Zen / Focus Mode (`Ctrl+K Z` / Title Bar button)**: Cleanly hides Sidebar, Output Panel, and Status Bar, restoring exact prior visibility on `Esc`, `Ctrl+K Z`, or `"Exit Zen"`.
- **Keyboard Shortcuts & Commands Reference (`Ctrl+K S` / `workbench.showKeybindings`)**: Searchable, category-filterable reference of every registered host and extension command with keycap badges and one-click `Run`.
- **Side-by-Side Split Workbench (`Ctrl+\`)**: Toggleable right split `TabView` pane with draggable vertical splitter, `OpenTabInSplit`, and one-click tab migration.
- **Settings & Theme Studio (`Ctrl+,`)**: 5 full themes (**Dark Fluent**, **Light Fluent**, **Midnight Slate**, **High Contrast Dark**, **Classic98**), workspace profiles, monospace font size, **Left / Right Sidebar docking**, session persistence, and per-extension persisted settings viewer.
- **Built-in "Create New Extension" Scaffold Wizard**: Generates, compiles (`dotnet build`), and hot-loads a brand-new pure-C# WinUI 3 plugin live.
- **Upgraded Command Palette (`Ctrl+Shift+P` / `Ctrl+P`) & Multi-Tab Bottom Panel (`Ctrl+J`)**: Fuzzy command search with Recently Run commands at top, `Ctrl+P` open-tab quick switcher, Output log filter, and Activity & Notifications history.

### Keyboard Shortcuts

| Shortcut | Action |
| --- | --- |
| `Ctrl+Shift+P` or `F1` | Command Palette (Commands + Recently Used) |
| `Ctrl+P` | Quick Switch Open Tabs & Commands |
| `Ctrl+\` | Toggle Side-by-Side Split Workbench |
| `Ctrl+K Z` | Toggle Zen / Focus Mode (`Esc` exits) |
| `Ctrl+K S` | Open Keyboard Shortcuts & Commands Reference |
| `Ctrl+,` | Open Settings & Theme Studio |
| `Ctrl+B` | Toggle Sidebar |
| `Ctrl+J` | Toggle Bottom Panel (Output / Activity & Notifications) |
| `Ctrl+Shift+X` | Open Extensions Manager |
| `Ctrl+W` | Close Active Tab |

---

## Included Dynamic Extensions (24 Plugins)

1. **File Explorer (`toolbox.file-explorer`)** — Bookmarks, lazy folder tree, Find-in-Files regex/glob grep, Disk Usage analyzer, Copy/Cut/Paste/Zip/Unzip/Hash utilities, inline Preview/Edit (`Ctrl+S`), and dynamic `IFileActionRegistry` menus.
2. **JSON Schema Generator & Builder (`toolbox.json-schema-builder`)** — Inference (`Draft 2020-12`/`2019-09`/`07`), visual builder (`$defs`/`$ref`), validator, 4-language Codegen (C#, TypeScript, Zod, Pydantic v2), Mock Data generator, and Breaking-Change Schema Differ.
3. **REST & HTTP API Studio (`toolbox.api-client`)** — Environments & `{{var}}` interpolation, saved collections, history, Params/Headers/Body/Auth editors, cURL import/export, `.http` files, and one-click JSON Schema handoff.
4. **DevTools Swiss-Army Knife (`toolbox.dev-tools`)** — Text & Canonical JSON Diff Viewer (2-file multi-select action), ReDoS-safe Regex Lab, JWT Inspector, Encoders & Cryptographic Hashes, UUID/ULID/Timestamps, Color WCAG 2.1 Contrast & Cron Inspector.
5. **Terminal & System Workbench (`toolbox.terminal-runner`)** — Streaming PowerShell & CMD runner, saved task snippets, live System Pulse (RAM/procs/uptime), Processes & Listening Ports inspector, and folder `"Open in Terminal"` action.
6. **SQLite & Data Studio (`toolbox.sqlite-studio`)** — Extension-private `Microsoft.Data.Sqlite` + native `e_sqlite3.dll`, instant Demo DB, schema explorer, multi-statement SQL studio, CSV-to-SQLite importer, JSON/CSV/Markdown exporter.
7. **Git Workbench (`toolbox.git-workbench`)** — Auto-discovered repos, staging/commit sidebar, color-coded unified diff, searchable commit history, branches/stashes manager, contributor stats, and folder `"Open in Git Workbench"` action.
8. **Markdown & Notes Studio (`toolbox.markdown-studio`)** — Zero-WebView2 Split/Editor/Preview studio, clickable GitHub task checkboxes syncing live to source, code block cards with JSON Schema handoff, outline TOC, HTML5 export, and persisted scratchpads.
9. **Data Studio (`toolbox.data-studio`)** — Universal 5-format converter (JSON ↔ YAML ↔ XML ↔ TOML ↔ CSV), pure-C# JSONPath evaluator & interactive tree explorer, tabular column profiler, and SQL `INSERT`/Markdown/CSV/JSON export.
10. **Log & Event Stream Analyzer (`toolbox.log-inspector`)** — JSONL/NDJSON + plain-text + stack trace log parser, visual error-spike histogram, Live Tail file watcher, Windows Event Log viewer, correlation-ID tracing, and JSONL/CSV/Markdown export.
11. **Network, TLS & Local Mock Server Studio (`toolbox.network-studio`)** — Live local `HttpListener` Mock Server (`127.0.0.1`) with CORS & route matching, concurrent TCP port scanner & Ping prober, DNS & live TLS/SSL certificate inspector, and exact IPv4 CIDR subnet calculator.
12. **Architecture & Mermaid Diagram Studio (`toolbox.diagram-studio`)** — Pure-C# Mermaid parser (`flowchart`, `sequenceDiagram`, `erDiagram`), deterministic cycle-safe auto-layout, interactive native WinUI vector Canvas with zoom & node inspector, and standalone SVG 1.1 export.
13. **Snippet Vault, Smart Clipboard & Text Pipeline (`toolbox.snippet-vault`)** — Persisted code snippet library with live `{{placeholder:default}}` expansion, Smart Clipboard history with auto-classification (`JSON`/`JWT`/`URL`/`UUID`/`HEX`/`SQL`/`Base64`) & contextual cross-extension actions, and CyberChef-lite chainable Text Transform Pipeline.
14. **Windows System Suite (`toolbox.windows-system`)** — Registry Explorer (guarded HKCU writes, `.reg` v5.00 export), Device Manager & Hardware Inventory, Installed Software Catalog, Installed Developer Tools Discovery (20 tools), and Environment Variable & PATH Manager.
15. **Code Workbench (`toolbox.code-workbench`)** — Multi-tab Code Editor & Runner (PowerShell/Python/Node) with autocomplete & draft recovery, Static Diagnostics, Guarded Patch Review & Undo, Test Explorer (xUnit/Python unittest), and Multi-Runtime Library Explorer.
16. **Utilities Hub (`toolbox.utilities-hub`)** — Exact Decimal & 64-bit Programmer Calculator + Unit Converter, Cryptographic Password & Diceware Passphrase Generator with entropy meter, Quota-tracked Scratch Disk, and Safe No-JS Lightweight Web Viewer.
17. **Document Studio (`toolbox.document-studio`)** — Native pure-C# PDF 1.4, DOCX, and XLSX generator & text/table extractor, offline `Windows.Media.Ocr` image text extraction, and bounded async Job Queue.
18. **Publishing Studio (`toolbox.publishing-studio`)** — Multi-section Report Composer with `[ref:id]` footnotes & HTML/Markdown export, SRT/WebVTT Transcript Parser & speaker analytics, and Design Reference library.
19. **AI & Automation Studio (`toolbox.ai-mcp-studio`)** — Multi-provider Model Client (OpenAI/Anthropic/Gemini/FakeEcho), token-authenticated loopback Local API (`GET /health`, `Bearer`/`X-Studio-Token`), Streamable HTTP MCP Server (`POST /mcp`, 6 grouped tools), Security Policy & Audit Log, and ordered Workflows.
20. **PowerRename & Batch File Toolkit (`toolbox.power-rename`)** — Plain/Regex batch renaming with `$1`/`$2` capture groups, `${counter}` enumeration, case transforms, Windows collision detection, two-phase atomic rename with rollback, full Undo, and CSV export.
21. **Crypto, Keys & QR Studio (`toolbox.crypto-qr-studio`)** — Pure-C# ISO/IEC 18004 QR Code SVG/PNG generator (URL/Wi-Fi/vCard), RSA/ECDSA PEM keypair, PKCS#10 CSR & self-signed X.509 dev cert generator, AES-256-GCM encryption, HMAC, and PBKDF2 hashing.
22. **Hex Inspector & Compression Lab (`toolbox.hex-compression`)** — Bounded 4 KB paged hex viewer, 30+ magic-byte binary signature detector, Little/Big-Endian data inspector, Hex/ASCII byte search, and GZip/Deflate/ZLib/Brotli compression benchmark.
23. **WebSocket, SSE & GraphQL Studio (`toolbox.realtime-api`)** — Live `ClientWebSocket` frame client, `text/event-stream` SSE parser & streamer, GraphQL query/variables runner with `__schema` introspection explorer, and JSON Schema handoff.
24. **Hosts & Services (`toolbox.hosts-services`)** — Structured `hosts` file editor with profile drafts, IP validation, graceful admin-required handling & `ipconfig /flushdns`, plus Windows Services (`sc.exe`) and Scheduled Tasks (`schtasks.exe`) inspectors.

---

## Building, Testing & Running

### Prerequisites

- Windows 10 (build 19041+) or Windows 11 (`x64`)
- .NET 8 SDK (`8.0.402` or later)

### Build & Test the Entire Solution

```powershell
cd C:\projects\WinUIToolbox
dotnet build WinUIToolbox.sln -p:Platform=x64
dotnet test WinUIToolbox.sln -p:Platform=x64 --no-build
```

Building the solution compiles `Toolbox.Contracts`, `Toolbox.App`, all 24 extensions (deploying each into `artifacts\extensions\<folder>\`), and `Toolbox.Tests`.

### Launch WinUI Toolbox

```powershell
.\src\Toolbox.App\bin\x64\Debug\net8.0-windows10.0.19041.0\Toolbox.App.exe
```

*(Configured with `<WindowsPackageType>None</WindowsPackageType>` and `<WindowsAppSDKSelfContained>true</WindowsAppSDKSelfContained>`, so it launches cleanly with zero MSIX or Windows App Runtime prompts.)*
