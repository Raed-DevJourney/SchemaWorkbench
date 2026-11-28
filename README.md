# Schema Workbench

Schema Workbench is a Windows desktop app that generates JSON Schema Draft 2020-12 from a JSON sample or a standalone C# model file. It displays the input and generated schema side by side, with syntax highlighting, folding, line numbers, search, and word wrap.

The application is built with WPF, .NET 11, and C# 15. JSON inference and C# analysis run locally. [JSON Schema Draft 2020-12](https://json-schema.org/draft/2020-12)

## Install and run

**[Download Schema Workbench v1.0.3 for Windows x64 (.msi)](https://github.com/Raed-DevJourney/SchemaWorkbench/releases/download/v1.0.3/SchemaWorkbench-Setup-1.0.3-win-x64.msi)**

Use the self-contained x64 MSI on an x64 Windows version supported by .NET 11. Double-click the MSI or run the following from the directory containing it. [Supported operating systems for .NET 11](https://github.com/dotnet/core/blob/main/release-notes/11.0/supported-os.md)

```powershell
msiexec.exe /i .\SchemaWorkbench-Setup-1.0.3-win-x64.msi
```

The MSI installs for the current Windows user under `%LOCALAPPDATA%\Schema Workbench` and creates **Schema Workbench** shortcuts in the Start menu and on the desktop. It bundles the .NET Desktop Runtime and is unsigned. To remove the app, find **Schema Workbench** under **Settings → Apps**.

If an earlier installer displayed a Windows version requirement on a supported PC, use v1.0.3. This release checks the actual Windows build number in the registry. [WiX launch conditions](https://docs.firegiant.com/wix/tools/launch-conditions/)

## Generate a schema

1. Select **Open file** or press **Ctrl+O**. Choose a `.json` sample or a `.cs` file. Try [orders.json](examples/orders.json) or [InvoiceModels.cs](examples/InvoiceModels.cs).
2. For C# input, select the declaration you want to use in **Root type**. The first eligible declaration is selected automatically. The selected type can reference other declarations in the same file.
3. Select **Generate schema** or press **Ctrl+Enter**. Inspect the source and schema side by side. **Diagnostics** displays source errors and schema mapping warnings when present.
4. Select **Copy** to put the schema on the clipboard, or use **Save** (**Ctrl+S**) to export it as UTF-8 JSON.

The viewers support read-only selection, search with **Ctrl+F** in the active pane, line and column indicators, collapsible multiline blocks, and independent word wrap. Drag the divider to resize the panes. **Format** switches valid JSON between an indented preview and the original text. C# preserves the original source layout. The schema viewer separately highlights JSON Schema keywords.

Selecting a new source file immediately clears the previous schema and disables export while the file loads. Canceling the picker keeps the current input and schema. Opening or generation failures appear in **Diagnostics**. If a selected file cannot be opened, the source pane keeps the last successfully opened file and the schema pane stays clear.

The app reads files up to 4 MiB. Input can be UTF-8, with or without a byte-order mark, or UTF-16 or UTF-32 with a byte-order mark.

## Schema generation rules

### JSON samples

- The generator infers primitive types, object properties, and array items from one input document. It accepts strict JSON with a maximum nesting depth of 64 and rejects duplicate object keys.
- It merges observations at the same position. For example, if every object within an array contains an `id` property, the item schema marks `id` as required. A property seen on only some of those objects stays optional.
- A value that can take different types produces a type union. An array of whole and fractional numbers uses `number` for its items. Whole values such as `1.0` and `1e3` are inferred as integers.
- Empty arrays leave their item type unconstrained, and additional object properties are allowed. Observed strings remain strings. Add domain-specific formats, ranges, or allowed values when they are part of the contract.

### C# models

The C# engine analyzes a single file with Roslyn using the .NET host's managed assemblies. It inspects symbols and attributes and generates a schema for the selected declaration. Its default context provides common SDK-style implicit usings and enables nullable annotations.

| Model element | How it appears in the schema |
| --- | --- |
| Classes, records, structs, and interfaces | Objects with eligible public accessors and fields explicitly marked with `JsonInclude`. Nested and recursive declarations use local references. |
| Enums | Numeric or string representations based on supported converter metadata, including explicit string names via `JsonStringEnumMemberName`. |
| Arrays, collections, dictionaries, and sets | Array item schemas, dictionary value schemas, or uniqueness constraints for sets. |
| CLR types and nullable annotations | JSON types, integer bounds, known formats such as UUID or date-time, and nullable unions. |
| Presence and naming | C# `required`, `JsonRequired`, `Required`, `JsonPropertyName`, and supported built-in `JsonNamingPolicy` attributes. |
| Other System.Text.Json metadata | Supported inclusion, ignoring, extension data, unmapped-member handling, property ordering, and number handling. |
| DataAnnotations | Length constraints, numeric ranges, regular expressions, and common formats, where the member's schema type supports them. |
| Descriptions | XML `summary` comments or supported `Description` and `Display` metadata. |

Review **Diagnostics** when models reference other project files or packages, depend on build symbols, use custom converters or validation code, or depend on application-wide serializer options. Those inputs can produce less specific schemas or require manual schema changes. Polymorphic discriminator variants and .NET-specific regular expressions can also require manual changes. JSON Schema format enforcement depends on the consuming validator.

### Customer example

Open [CustomerCommerceModels.cs](examples/CustomerCommerceModels.cs), select **SchemaWorkbench.Examples.Customer**, and generate the schema. The example defines these relationships.

- **Customer → orders → orderItems** models an order history with quantities, prices, timestamps, and a string status.
- **Customer → shippingAddresses** models the saved destinations referenced by orders.
- **Customer → paymentInfo** models a saved payment method through an opaque provider reference and optional display digits.

The model uses XML summaries throughout. The generated [Customer.schema.json](examples/Customer.schema.json) includes descriptions, required properties, numeric and collection bounds, string enum names, formats, and references in `$defs`.

## Build from source

Install the x64 [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0) on Windows. The repository specifies SDK 11.0.100 in [global.json](global.json), with feature-band roll-forward. Run these commands in the solution directory.

```powershell
dotnet restore .\SchemaWorkbench.slnx --locked-mode
dotnet build .\SchemaWorkbench.slnx -c Release --no-restore -warnaserror
dotnet run --project .\src\SchemaWorkbench.App -c Release --no-build --no-restore
```

## Test the app

Build the solution first, then run the unit tests and the desktop workflow harness.

```powershell
dotnet test .\tests\SchemaWorkbench.Tests -c Release --no-build --no-restore
dotnet run --project .\tests\SchemaWorkbench.DesktopSmoke -c Release --no-build --no-restore
```

The unit tests cover JSON shape inference, C# mapping, recursive references, and representative valid and invalid instances. They also use JsonSchema.Net to evaluate generated schemas against the Draft 2020-12 metaschema.

The desktop smoke test opens the real WPF window in an STA session and uses test file-picker and clipboard implementations. It exercises source formatting, root selection, highlighting and folding, diagnostics, copy, and save. The file-switch regression folds a displayed JSON source and schema, opens a C# file, checks that the schema clears as loading begins, and generates from the default C# root. A separate check exercises a superseded highlighting request.

## Build and verify the MSI

The [WiX setup project](installer/SchemaWorkbench.Setup.wixproj) packages the self-contained x64 publish folder. Start with a fresh publish folder when creating a release so that only current application files are packaged.

```powershell
dotnet publish .\src\SchemaWorkbench.App -c Release -r win-x64 --self-contained -o .\build\publish\win-x64
dotnet build .\installer\SchemaWorkbench.Setup.wixproj -c Release
```

The default MSI path is `installer\bin\Release\SchemaWorkbench-Setup-1.0.3-win-x64.msi`. The [payload script](installer/Write-SetupPayload.ps1) generates the WiX manifest from the publish directory, and [Package.wxs](installer/Package.wxs) defines the Windows build check, install location, shortcuts, and upgrade policy.

To compare the packaged files against the publish folder, install the pinned WiX 5.0.2 CLI and run the [package verification script](scripts/Test-SetupPackage.ps1). The roll-forward setting lets the CLI run on a machine with the .NET 11 runtime.

```powershell
dotnet tool install wix --version 5.0.2 --tool-path .\build\tools

$previousRollForward = $env:DOTNET_ROLL_FORWARD
try {
    $env:DOTNET_ROLL_FORWARD = 'Major'
    .\scripts\Test-SetupPackage.ps1 -WixPath (Resolve-Path .\build\tools\wix.exe).Path
}
finally {
    $env:DOTNET_ROLL_FORWARD = $previousRollForward
}
```

The script checks the Windows build requirement, package scope, component architecture, install location, and both shortcut destinations and targets. It extracts the payload and checks each file's SHA-256 against the corresponding published file. Installation, upgrade, and removal require separate Windows Installer testing on a test machine.

### Release 1.0.2 verification

- Offline verification confirmed the Start menu and desktop shortcuts target the installed application. Each shortcut belongs to a separate per-user installer component.
- All 520 packaged files matched the self-contained publish by SHA-256. The setup retains the 1.0.1 upgrade identifier and uses a new product identifier.
- The Release build, all 33 schema tests, and the WPF workflow smoke test passed.

### Release 1.0.1 verification

- The Release build completed with warnings treated as errors. The 33 schema tests and the WPF workflow smoke test passed.
- The self-contained publish was exercised with the JSON-to-C# switch and with the documented customer model. The customer schema passed the Draft 2020-12 metaschema, accepted three valid instances, and rejected 17 invalid variants covering required fields, formats, nested items, address rules, and payment fields.
- The MSI passed offline metadata and payload hash verification. Native Windows Installer service checks and install, upgrade, and removal remain to be verified on a test machine.

## Architecture

| Component | Responsibility |
| --- | --- |
| [Core](src/SchemaWorkbench.Core) | Converts JSON observations or Roslyn symbols into JSON schema trees. |
| [WPF app](src/SchemaWorkbench.App) | Manages file selection, root selection, diagnostics, rendering, and export. |
| [Tests](tests) | Check schema behavior and drive the real desktop window with controlled operating-system services. |
| [Installer](installer) | Builds the MSI independently from a published Windows x64 application. |

The WPF shell uses routed commands through [MainWindow.xaml.cs](src/SchemaWorkbench.App/MainWindow.xaml.cs). [WorkbenchViewModel.cs](src/SchemaWorkbench.App/Presentation/WorkbenchViewModel.cs) owns the selected file, available roots, generated schema, and diagnostics. Picker and clipboard interfaces isolate Windows services and let the smoke test use reproducible inputs and verify export behavior.

[CodeViewer.xaml.cs](src/SchemaWorkbench.App/Viewers/CodeViewer.xaml.cs) applies one immutable text-and-language snapshot to a viewer. [CodePresentation.cs](src/SchemaWorkbench.App/Viewers/CodePresentation.cs) computes highlighting and fold spans off the UI thread. A newer snapshot supersedes pending work. The viewer checks the active request again before applying its result.

[JsonSampleSchemaGenerator.cs](src/SchemaWorkbench.Core/JsonSamples/JsonSampleSchemaGenerator.cs) owns sample inference. [CSharpSchemaSource.cs](src/SchemaWorkbench.Core/CSharp/CSharpSchemaSource.cs) analyzes the C# syntax and symbols. [CSharpSchemaBuilder.cs](src/SchemaWorkbench.Core/CSharp/CSharpSchemaBuilder.cs) maps those symbols to JSON Schema, with separate helpers for CLR shapes, serialization attributes, and validation annotations.

AvalonEdit supplies native WPF text rendering, selection, search, and folding. Monaco was evaluated as a browser-hosted alternative. Hosting Monaco in WPF would add WebView2 as a runtime dependency. [AvalonEdit](https://github.com/icsharpcode/AvalonEdit) · [Monaco Editor](https://github.com/microsoft/monaco-editor) · [WebView2 distribution](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution)

## License

Schema Workbench is released under the [MIT License](LICENSE). Third-party license notices are included in [Licenses](src/SchemaWorkbench.App/Licenses) and packaged with the published app.
