# Template architecture

Read Docs/Architecture.md and Docs/Project-Start.md before application code. This is an architectural starting point, not a folder collection to leave beside a second application.

- Shared UI and services belong in MainProject. Hosts provide platform startup and native integration.
- Follow Routes → MainLayout/MainLayoutCss → PageBase-backed pages → existing Elements/Components/Panels.
- Keep colors in AppTheme/AppThemes via AppColors, measures in AppMeasures and common effects in AppStyles.
- Reuse the theme architecture, not necessarily its sample palette. Choose product colors and visual density from context. An architectural migration preserves an existing approved appearance unless a visual change is requested.
- Render paired NameCss.razor components explicitly. Do not replace them with .razor.css or a parallel CSS palette.
- Preserve root theme subscriptions and shared lifecycle ownership. Optional navigation is controlled centrally, not by replacing MainLayout with only Body.
- Before a new feature, map its responsibilities to existing components and services. Extend a suitable existing contract before creating an equivalent second system.
- Firebase and account/profile modules are optional. Remove them at project start when unnecessary. Reuse their existing contracts when needed; inspect scaffolds before claiming working authentication or persistence.
- Build only the requested platform. Unrequested Web/mobile targets are not missing deliverables.
- File presence, imports and successful compilation do not prove architectural use. Trace the rendered component and C# style-value path.
- Run scripts/Inspect-Architecture.ps1 when changing root/style/identity wiring. It is a limited source check; verify affected behavior separately.

The original template is C:\E\KodlamaProjeleri\Templates\MyMauiBlazorWebTemplate. Recover optional modules from that source selectively and adapt namespaces/configuration; never overwrite an existing application wholesale.

## MyCoolHarness v2 Rules and Docs

- Read the verified technical docs under `Docs/`:
  - `Docs/Cercevesiz-Pencere-Ve-Surlenebilir-Modal.md`
  - `Docs/AiStudio-Otomasyon-Ve-Stealth-WebView2.md`
  - `Docs/LlamaCpp-Vulkan-Ve-KVCache.md`
  - `Docs/Gizlilik-Sifreleme-Ve-Beceriler.md`
- Strict build verification: `dotnet build MyCoolHarness.slnx -c Debug -p:TreatWarningsAsErrors=true -p:GenerateDocumentationFile=true` must pass with 0 errors and 0 warnings.
- File size limits: `.cs` (except `Strings.cs`) <= 550 lines, method <= 95 lines, `.razor` <= 400 lines, `*Css.razor` <= 350 lines.
- All C# code, comments, technical logs, and XML `<summary>` docs are written in English; only `MainProject/Localization/Strings.cs` holds Turkish default UI text.
