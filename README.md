<div align="center">
  <img src="docs/assets/resxtranslator-mark.svg" width="112" alt="ResXTranslator localization prism logo">

  # ResXTranslator

  **Translate RESX, CSV, and Excel localization files with cloud or local language models.**

  [![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
  [![.NET MAUI](https://img.shields.io/badge/.NET_MAUI-native_apps-512BD4)](https://learn.microsoft.com/dotnet/maui/)
  [![Microsoft.Extensions.AI](https://img.shields.io/badge/Microsoft.Extensions.AI-provider_neutral-6467F2)](https://learn.microsoft.com/dotnet/ai/microsoft-extensions-ai)
  [![Desktop](https://img.shields.io/badge/Desktop-macOS_%7C_Windows-000000)](#platform-status)
  [![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

  Select a file or a RESX folder. Connect a provider. Select a model. Select a target language. Translate the content into separate output files.
</div>

> [!IMPORTANT]
> Build this personal project from source. The repository has no signed installers.
> The default translation instructions cover sports fan engagement and ticketing.
> Review all machine translations before you release them.

## Contents

- [What the app does](#what-the-app-does)
- [Build and run](#build-and-run)
- [LLM provider setup](#llm-provider-setup)
- [The macOS window](#the-macos-window)
- [Translate files](#translate-files)
- [Translation settings](#translation-settings)
- [Supported inputs and outputs](#supported-inputs-and-outputs)
- [Spreadsheet format](#spreadsheet-format)
- [Translation pipeline](#translation-pipeline)
- [Data, credentials, and diagnostics](#data-credentials-and-diagnostics)
- [Troubleshooting](#troubleshooting)
- [Platform status](#platform-status)
- [Project structure](#project-structure)
- [Dependencies](#dependencies)
- [Known limitations](#known-limitations)
- [Contributing](#contributing)
- [Inspiration](#inspiration)
- [License](#license)

## What the app does

ResXTranslator is a native .NET MAUI desktop app for macOS and Windows. It uses a large language model (LLM) to translate localization strings.

- Translate one `.resx`, `.csv`, or `.xlsx` file.
- Translate source RESX files in a folder and all its subfolders.
- Select one target language for each translation job.
- Search languages by English name, native name, country, region, or language code.
- Use neutral languages, regional variants, or script variants from the platform's culture catalog.
- Export a single file to Excel or CSV.
- Monitor request progress, elapsed time, retries, and token usage.
- On macOS, see the source strings and their translations in one live table.

The language catalog uses BCP-47 codes to identify languages and their variants. Examples include `fr-CA`, `en-SG`, and `sr-Latn`.

The app supports light and dark themes. Progress animations respect the platform's Reduce Motion setting. macOS also supports Finder drag and drop for files and folders.

The two platforms have different windows. The step-by-step procedures in this document use the Windows labels. [The macOS window](#the-macos-window) lists the matching place on the Mac.

## Build and run

### Prerequisites

| Requirement | macOS | Windows |
|---|---|---|
| SDK | [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) | [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) |
| Development tools | Full Xcode installation and Xcode command-line tools | Visual Studio with the .NET MAUI workload, or the MAUI command-line workload |
| MAUI workload | `maui-maccatalyst` | The MAUI workload for Windows |
| Translation provider | A supported cloud account or a separate local server | A supported cloud account or a separate local server |

The repository has no `global.json`. Your .NET installation determines which SDK the build uses.

Cloud providers require credentials. Local translation requires a running Ollama, LM Studio, or Unsloth Studio server and a compatible model. Unsloth also requires a Studio API key.

### Install the platform workload

On macOS, run:

```bash
dotnet workload install maui-maccatalyst
```

If your SDK installation requires administrator access, use `sudo` for this command.

On Windows, select **.NET Multi-platform App UI development** in Visual Studio Installer. Alternatively, run:

```powershell
dotnet workload install maui
```

Check the installed workloads:

```bash
dotnet workload list
```

### Clone and restore the project

1. Clone the repository:

   ```bash
   git clone https://github.com/mikoman/ResXTranlsator.git
   ```

2. Change to the repository directory:

   ```bash
   cd ResXTranlsator
   ```

3. Restore the project dependencies:

   ```bash
   dotnet restore ResXTranslator/ResXTranslator.csproj
   ```

### Build for macOS

Run this command from the repository directory:

```bash
dotnet build ResXTranslator/ResXTranslator.csproj \
  -f net10.0-maccatalyst
```

To build and start the app, run:

```bash
dotnet build ResXTranslator/ResXTranslator.csproj \
  -f net10.0-maccatalyst \
  -t:Run
```

The build can stop with an error that contains “requires Xcode”. Your Xcode version then differs from the version that the workload expects. Update the workload, or add this switch:

```bash
dotnet build ResXTranslator/ResXTranslator.csproj \
  -f net10.0-maccatalyst \
  -p:ValidateXcodeVersion=false
```

Debug builds use the current Mac's architecture by default. For example, Apple silicon uses `maccatalyst-arm64`. The build writes the app bundle below this path:

```text
ResXTranslator/bin/Debug/net10.0-maccatalyst/<runtime-identifier>/ResXTranslator.app
```

### Build for Windows

Run this command on Windows from the repository directory:

```powershell
dotnet build ResXTranslator/ResXTranslator.csproj `
  -f net10.0-windows10.0.19041.0
```

The project selects the target framework for the host platform. Mac Catalyst uses `CreatePackage=false`. Windows uses an unpackaged build. The project does not configure distribution signing or installers.

## LLM provider setup

A provider is the service or local server that runs the model. An endpoint is the API address that the app uses to contact that provider.

The app stores one configuration for each provider preset and one custom configuration.

### Select a provider

| Provider | Account or server setup | App connection details |
|---|---|---|
| OpenRouter | [API keys](https://openrouter.ai/keys) | Requires an API key. Supplies catalog pricing and recovery through different OpenRouter routes. |
| OpenAI | [API keys](https://platform.openai.com/api-keys) | Requires an API key. Uses chat completions with strict JSON Schema. |
| Anthropic | [Anthropic Console](https://console.anthropic.com/settings/keys) | Requires an API key. Uses native Messages streaming and structured outputs. |
| Google Gemini | [Google AI Studio](https://aistudio.google.com/app/apikey) | Requires an API key. Uses native model discovery and streaming. |
| DeepSeek | [API keys](https://platform.deepseek.com/api_keys) | Requires an API key. Uses the Responses format for strict structured output. |
| Ollama | [Ollama documentation](https://docs.ollama.com/) | Default endpoint: `http://localhost:11434/v1/`. |
| LM Studio | [Local server documentation](https://lmstudio.ai/docs/developer/core/server) | Default endpoint: `http://localhost:1234/v1/`. |
| Unsloth | [Studio API documentation](https://unsloth.ai/docs/basics/api) | Default endpoint: `http://localhost:8888/v1/`. Requires a Studio API key. |
| Custom OpenAI-compatible | Use your provider's connection details. | Accepts HTTPS endpoints. HTTP requires a loopback or private-network host. The bearer key is optional. |

For cloud providers or an existing server, use these steps:

1. Under **LLM Provider**, select **Choose…** beside **Provider**.
2. Select the provider.
3. Select **Manage…** beside **Connection**.
4. Enter the endpoint if the provider requires an editable address.
5. Enter the API key if the provider requires one.
6. Select **Connect**.

### Prepare a local server

ResXTranslator does not discover, install, start, stop, or manage local servers. Ollama, LM Studio, and Unsloth are available in both desktop targets.

1. Install the server separately.
2. Load a compatible model in the server.
3. Start the server's API service.
4. For Unsloth, create an API key in **Settings → API**.
5. Connect the provider with the procedure above.

`localhost` refers to the computer that runs ResXTranslator. You can change a local endpoint to use a private LAN host or a different port. For Unsloth, use the port in Studio's API settings. Retain the `/v1/` suffix.

### Select and test a model

The app requires strict JSON Schema support. A JSON Schema defines the exact response structure that the app accepts.

To use the provider's model catalog, if available:

1. Select **Choose…** beside **Model**.
2. Search the catalog by model name or ID.
3. Select a catalog entry.
4. Wait for the compatibility test to finish.

To enter a model ID manually:

1. Select **Choose…** beside **Model**.
2. Enter the ID in **Exact model ID**.
3. Select **Test & Use**.
4. Wait for the compatibility test to finish.

The test sends a small request to the selected endpoint. Cloud providers may charge for this request. Translation remains unavailable until the model passes the test.

The test checks the response structure and several non-sequential IDs. The app stores successful results for the provider, endpoint, model, and schema-contract version. A change to any of these values requires another test.

Each provider retains its endpoint, selected model, compatibility result, and concurrency setting. Concurrency is the maximum number of requests that can run at the same time.

## The macOS window

![The macOS window during a translation. The table shows each string, and the glass capsule shows the progress.](docs/design/images/running-dark.jpg)

| Task | Where it is on the Mac | Keys |
|---|---|---|
| Open a file or a folder | Drop it on the window, or use **+** in the toolbar | ⌘O, ⇧⌘O |
| Connect a provider and select a model | Select the **Engine** card in the inspector | ⌘, |
| Enter an exact model ID | Enter it in the model search field of the engine panel | |
| Select the target language | Select the name on the right of the light scene | ⌘L |
| Change the domain and tone | Edit the text in the inspector, then select **Save** | |
| Generate draft instructions | Enter a description in the inspector, then select **Draft** | |
| Set concurrency | Use **Parallel requests** in the inspector | |
| Start and stop | Use the glass capsule at the bottom | ⌘R, ⌘. |
| Export | Use the share menu in the toolbar | ⌘E, ⇧⌘E |
| Show a saved file | Select it in the sidebar, or select **Show in Finder** | |
| Open the diagnostics log | Select **Help → Open Diagnostics Log** | |
| Show or hide the sidebar | Select **View → Show or Hide Sidebar** | ⌃⌘S |
| Show or hide the inspector | Select **View → Show or Hide Inspector** | ⌥⌘I |

The capsule always shows the next step that the translation needs. After a run, the translations stay in the table until you change the source or the language, or start another run.

The design plan is in [docs/design/macos-prism-workbench.md](docs/design/macos-prism-workbench.md).

## Translate files

### Select the source

For a single file:

1. Select **Choose File…** under **Source**.
2. Select a `.resx`, `.csv`, or `.xlsx` file.

On macOS, you can also drag a file or a folder from Finder into the window. The output goes beside the original.

For a folder:

1. Select **Choose Folder…** under **Source**.
2. Select the folder that contains the source RESX files.

The app searches the selected folder and all its subfolders. It skips empty RESX files and files with a known culture suffix. Folder selection does not process CSV or Excel files.

### Start translation

Before you start, connect a provider and select a model that passes the compatibility test.

1. Select **Choose…** beside **Translate into**.
2. Search for the target language by name, region, or BCP-47 code.
3. Select the target language.
4. If needed, edit the [translation settings](#translation-settings).
5. Select **Translate**.
6. Wait for the success result.
7. Select an output link to reveal the file in the platform file manager.
8. Review the translated content before you use it.

Select **Cancel Translation** to stop the whole job. Select **Open Diagnostics Log** to reveal the local diagnostics log.

The app checks all batch responses before it starts to write output files. A batch failure stops the job before that write stage.

### Export a single file

1. Select the file to export.
2. Select **Export to Excel** or **Export to CSV**.
3. Select the output link to reveal the exported file.

After a spreadsheet translation, export uses the translated document. Export is unavailable for folder selections.

## Translation settings

### Edit the domain and tone

Domain instructions describe the product, audience, terminology, and tone. The default instructions cover sports fan engagement and ticketing.

1. Select **Edit…** beside **Translation settings**.
2. Edit the text under **Domain and tone**.
3. Select **Save** to apply the instructions.

Select **Restore Default** to restore the default text in the editor. Select **Save** to apply that text. Select **Cancel** to discard changes in the settings window.

Saved domain instructions persist across sessions. The app always adds fixed rules for these items:

- The exact target locale.
- Placeholders and interpolation tokens.
- Markup and URLs.
- Whitespace and line breaks.
- Proper nouns.
- Source text as untrusted data.
- The response structure and exact translation IDs.

These fixed rules are not editable.

### Generate draft instructions

The **AI prompt helper** uses the selected model. It sends one request that may incur provider charges.

1. Connect a provider.
2. Select a model that passes the compatibility test.
3. Open **Translation settings**.
4. Enter a short product description under **AI prompt helper**.
5. Select **Generate**.
6. Review the draft in **Domain and tone**.
7. Edit the draft if needed.
8. Select **Save** to apply the draft.

Generation replaces only the draft in the settings window. The helper's own system instruction is part of the app and is not editable.

### Set concurrency

1. Open **Translation settings**.
2. Use **−** or **+** beside **Maximum concurrency** to set the provider's request limit.
3. Select **Save**.

| Provider or model type | Default concurrency | Available setting |
|---|---:|---|
| Cloud providers | 4 | 1–10 |
| Local providers | 1 | 1–10 |
| OpenRouter models with fixed paid pricing | 4 | 1–10 |
| OpenRouter models with free, unknown, or variable pricing | 2 | Fixed at 2 |

The app stores concurrency separately for each provider. On Windows, the progress area shows up to four active requests and a count of the others. On macOS, the activity list shows every active request.

## Supported inputs and outputs

### Translation files

| Source | Content the app translates | Output filename |
|---|---|---|
| Single `.resx` | Plain string `<data>` entries with a name, a `<value>`, and no `type` attribute | `<SourceName>.<culture>.resx` |
| RESX folder | Eligible strings in each source RESX file | `<SourceName>.<culture>.resx` beside each source |
| `.xlsx` | Non-empty `Default` cells, or `en-US` cells when `Default` is blank | `<SourceName>.translated.xlsx` |
| `.csv` | The same source cells as Excel | `<SourceName>.translated.csv` |

The app writes translations to separate filenames instead of replacing the source.

> [!NOTE]
> RESX output contains translated string entries only. The app skips typed and binary resources.
> It creates a minimal RESX file without the source comments, metadata, or non-string resources.
> It does not guarantee the original entry order.

### Export files

| Loaded source | Excel export | CSV export |
|---|---|---|
| `.resx` | `<SourceName>.xlsx` | `<SourceName>.csv` |
| Spreadsheet before translation | `<SourceName>.exported.xlsx` | `<SourceName>.exported.csv` |
| Spreadsheet after translation | `<SourceName>.translated.xlsx` | `<SourceName>.translated.csv` |

### Output locations

For a single file, the app selects the first available location in this order:

1. The source directory, if writable.
2. `Documents/ResXTranslator`.
3. A `ResXTranslator` subfolder in the app-data directory.

Folder jobs write beside each source file. Every source directory must allow writes.

## Spreadsheet format

CSV and Excel inputs must use the translation-audit structure below. An arbitrary spreadsheet with two columns does not meet this requirement.

### Required structure

- Include a header row with a `Default` column.
- Include at least one adjacent language/status pair, such as `en-US` and `en-US Status`.
- In CSV files, use the same column count in every row as in the header.

For Excel, the app uses the first worksheet that matches this structure. CSV supports quoted commas, escaped quotes, and multiline values.

### Optional columns

| Column or condition | App behavior |
|---|---|
| A blank `Default` cell | Uses the row's `en-US` value, if available. |
| `DefaultFile` | Searches for language/status pairs after this column. |
| `Missing` | Stops the language-column region at this column. |

Example input:

| Key | Default | DefaultFile | en-US | en-US Status | Missing |
|---|---|---|---|---|---|
| `WelcomeTitle` | Welcome | `AppResources.resx` | Welcome | Approved |  |
| `BuyTickets` | Buy tickets | `AppResources.resx` | Buy tickets | Approved |  |

For a translation to `fr-CA`, the app inserts `fr-CA` and `fr-CA Status` after the last language/status pair. It fills the translation cells and leaves the status cells blank for review. The app cannot add a target language that already exists in the document.

## Translation pipeline

![The app divides source files into batches, sends them to the selected provider, checks the responses, and writes localized output.](docs/assets/translation-pipeline.svg)

A batch is a group of source strings in one translation request. The app uses batches of up to 40 strings with a 10,000-character source budget.

Each job follows this sequence:

1. The app reads eligible source strings.
2. It divides the strings into batches.
3. It adds the batches to one shared queue.
4. It sends requests to the selected provider and model.
5. It receives streamed responses in memory.
6. It checks every response against the required structure and IDs.
7. It writes output files after every batch passes these checks.

For folder jobs, the queue takes batches from each file in turn. One large file can use available request capacity.

### Response checks

Every request requires strict JSON Schema. Each batch schema lists the exact requested IDs. The app rejects missing, duplicate, unexpected, or malformed translation IDs.

The app uses `Microsoft.Extensions.AI.IChatClient` as a shared interface for provider requests. OpenAI-compatible providers use chat completions. Anthropic and Gemini use their native formats. DeepSeek uses Responses. OpenRouter uses its separate translation implementation.

The app disables optional reasoning and excludes reasoning from responses. If a model requires reasoning, the app excludes that content and reports it in usage.

### Retries and cancellation

Direct-provider batches allow up to five total attempts for these failures:

- Connection failures and timeouts.
- HTTP `408`, `429`, and `5xx` responses.
- Empty, oversized, or malformed output.

Each attempt starts with an empty response buffer. Its output-token allowance depends on the batch size. Each batch attempt has a 15-minute timeout. Cancellation and permanent errors, such as invalid credentials, stop retries immediately.

After five unsuccessful attempts, a local batch with oversized or incomplete output can divide once into two smaller batches. Each smaller batch has its own five-attempt limit.

OpenRouter uses recovery through up to five distinct routes within OpenRouter. The app never switches to another configured provider during recovery.

If the queue fails, the app reports the original batch failure. It does not replace that failure with a cancellation error from another request.

### Progress and pricing

The app shows request sending, provider connection, streaming, response checks, and file writing. It reports job duration, request duration, response size, attempt counts, and token usage.

OpenRouter models show input and output prices per million tokens when the catalog supplies fixed pricing. Other providers show **Pricing managed by provider**. Catalog prices do not guarantee the final cost.

## Data, credentials, and diagnostics

### Data sent to providers

Translation sends source strings, the target locale, the model ID, and translation instructions to the selected endpoint. OpenRouter may also route the request to the model provider.

Provider terms, privacy policies, rate limits, retention rules, and charges apply. Local inference depends on the separate server and model. A local endpoint alone does not guarantee that all processing stays on the computer.

### Local storage

| Data | Storage and behavior |
|---|---|
| API keys | Separate storage for each provider. Local Mac Catalyst builds use the macOS login Keychain. Windows uses .NET MAUI `SecureStorage`. |
| Preferences | The active provider, endpoints, model IDs, compatibility fingerprints, concurrency, and domain instructions use ordinary app preferences. |
| Translation content | The app holds responses in memory until all batches pass the response checks. It then writes the output files. |
| Diagnostics | Logs stay in the app-data `Logs` directory. |

API keys do not enter ordinary app preferences. The app does not show a saved key again after the connection window closes.

During upgrade, the app migrates existing OpenRouter model and concurrency settings. Repeating the migration does not duplicate its effects. OpenRouter remains active after that upgrade.

### Diagnostics log

Select **Open Diagnostics Log** to reveal the log. It records timestamps, short request/session IDs, model and locale metadata, counts, request stages, token totals, response sizes, durations, and exception messages.

The logging design aims to exclude credentials, headers, prompts, source strings, and translated strings.

At approximately 1 MB, `resxtranslator.log` rotates to `resxtranslator.previous.log`. The app retains one previous log.

## Troubleshooting

### The Mac Catalyst workload is missing

1. Run `dotnet workload list`.
2. Check for Mac Catalyst support.
3. If support is missing, run `dotnet workload install maui-maccatalyst` with the SDK installation that runs the build.

### A provider rejects the API key

1. Check that the key is active.
2. Check that the account has any credit the selected model requires.
3. Select **Manage…** beside **Connection**.
4. Replace the key.
5. Select **Connect**.

### A selected model disappears

A provider can remove a model from its catalog.

1. Select **Choose…** beside **Model**.
2. Select **Refresh**.
3. Select another text model with strict structured-output support.
4. Wait for the compatibility test to finish.

### A spreadsheet does not open

1. Check for the `Default` header.
2. Check for an adjacent `<language>` and `<language> Status` pair.
3. For CSV, check that every row has the same column count as the header.
4. For CSV, check that every quoted value has a closing quote.

### Translation times out or reaches a rate limit

Each batch attempt has a 15-minute timeout. The app shows recovery guidance for rate limits and common provider availability errors.

- If the provider is unavailable, retry after it recovers.
- If the model is too slow, select a faster model.
- If an individual source string is unusually large, shorten it where possible.

### Output is not beside the source file

The source directory might not allow writes.

1. Check the output link in the success result.
2. For a single file, check `Documents/ResXTranslator`.
3. If Documents is unavailable, check the `ResXTranslator` subfolder in the app-data directory.

Folder jobs require write access beside every source file.

## Platform status

| Platform | Target framework | Configured minimum | Status |
|---|---|---|---|
| macOS through Mac Catalyst | `net10.0-maccatalyst` | Mac Catalyst 15.0 | Primary development and runtime target. |
| Windows | `net10.0-windows10.0.19041.0` | Windows 10 build 17763 | Desktop target. Build and runtime checks require Windows. |

The macOS window uses the system glass effect on macOS 26 and later. Earlier versions use standard system materials instead. Runtime checks for this window cover macOS 27.2 only.

Folder selection uses the native document picker on Mac Catalyst and the WinRT folder picker on Windows.

## Project structure

| Path | Purpose |
|---|---|
| `ResXTranslator/TranslationWorkspace.cs` | Controls source loading, batches, the queue, progress, output, and exports for both interfaces. |
| `ResXTranslator/MainPage.xaml(.cs)` | Shows the main page of the Windows interface. |
| `ResXTranslator/Platforms/MacCatalyst/Workbench/` | Shows the macOS interface. |
| `ResXTranslator/LlmProviderRegistry.cs` | Defines providers, endpoint rules, model discovery, and connection checks. |
| `ResXTranslator/ProtocolLlmChatClient.cs` | Adapts provider protocols and reads streamed responses and usage. Handles direct-provider request retries. |
| `ResXTranslator/LlmClient.cs` | Tests model compatibility, generates domain instructions, checks translations, and delegates OpenRouter requests. |
| `ResXTranslator/OpenRouterClient.cs` | Handles the OpenRouter catalog, streaming, pricing, and recovery through five routes. |
| `ResXTranslator/LlmProviderPage`, `LlmConnectionPage`, `LlmModelPage`, `LanguageSelectionPage` | Select the provider, connection, model, and language on Windows. |
| `ResXTranslator/TranslationSettingsPage.xaml(.cs)` | Edits domain instructions and concurrency on Windows. Provides the AI prompt helper. |
| `ResXTranslator/LlmCredentialStore.cs` | Stores provider keys in Keychain or SecureStorage. Migrates legacy credentials. |
| `ResXTranslator/LanguageCatalog.cs` | Builds the searchable culture catalog and BCP-47 language metadata. |
| `ResXTranslator/ResXParser.cs` | Reads plain RESX strings and writes localized RESX files. |
| `ResXTranslator/TranslationSpreadsheetDocument.cs` | Checks spreadsheet structure, inserts language columns, and preserves workbook format during export. |
| `ResXTranslator/CsvFile.cs` | Reads and writes UTF-8 CSV, including quoted and multiline fields. |
| `ResXTranslator/ExcelGenerator.cs` | Exports RESX strings to Excel or CSV audit files. |
| `ResXTranslator/AppDiagnostics.cs` | Writes and rotates local diagnostics logs. |
| `ResXTranslator/Platforms/` | Contains manifests, startup code, privacy declarations, and native integrations. |
| `ResXTranslator/Resources/` | Contains the app icon, splash screen, fonts, images, and theme styles. |
| [`DESIGN.md`](DESIGN.md) | Defines the interface and required behavior. |
| [`docs/design/`](docs/design/) | Contains the macOS design plan, an interactive prototype, and pictures of the app. |

## Dependencies

| Package | Version | Purpose |
|---|---|---|
| `Microsoft.Maui.Controls` | MAUI workload value: `$(MauiVersion)` | Native controls across platforms. |
| `Microsoft.Extensions.Logging.Debug` | `10.0.11` | Debug logging. |
| `Microsoft.Extensions.AI` | `10.9.0` | Shared `IChatClient` request and response interfaces. |
| [`ClosedXML`](https://github.com/ClosedXML/ClosedXML) | `0.105.1` | Reads and writes `.xlsx` workbooks. |

Other provider, RESX, storage, HTTP, JSON, and CSV operations use .NET and platform APIs.

## Known limitations

- Each job translates into one target language.
- The same input can produce different translations in separate jobs.
- Offline translation requires a separate local server and a compatible local model.
- Models must pass the strict JSON Schema test. JSON-only or prompt-only support is insufficient.
- The app stores one profile per preset and one custom endpoint. It does not support multiple named profiles or automatic fallback between providers.
- Only domain and tone instructions are editable. The app's locale and response rules remain fixed.
- RESX output contains plain strings only. It does not preserve comments, typed resources, or other source metadata.
- Spreadsheet input must follow the [translation-audit structure](#spreadsheet-format).
- Model prices in the app do not guarantee the final cost.
- The repository has no automated test project, packaged release pipeline, or distribution signing configuration.

## Contributing

Follow the existing .NET MAUI architecture and the interface contract in [`DESIGN.md`](DESIGN.md).

Before you open a pull request:

1. Build the narrowest affected target.
2. Test file selection and folder selection where relevant.
3. Test provider, model, and language selection where relevant.
4. Test translation, cancellation, and output where relevant.
5. For interface changes, check both light and dark themes.
6. Exclude API keys, credentials, source localization content, logs, signing assets, and generated build output.

## Inspiration

These localization tools inspired ResXTranslator:

- [resxtranslator by HakanL](https://github.com/HakanL/resxtranslator)
- [ResxTranslator by stevencohn](https://github.com/stevencohn/ResxTranslator)
- [Resx-Translator by DamienDoumer](https://github.com/DamienDoumer/Resx-Translator)

ResXTranslator uses .NET MAUI for this repository's desktop translation needs. macOS is its primary development platform.

## License

ResXTranslator is available under the [MIT License](LICENSE).
