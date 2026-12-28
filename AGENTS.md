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

The original template is `MyMauiBlazorWebTemplate`. Recover optional modules from that source selectively and adapt namespaces/configuration; never overwrite an existing application wholesale.

## Dokümantasyon

İşe başlamadan önce [giriş fihristini](Docs/İçindekiler.md) oku; görevle ilgili doğrulanmış teknik belgelere fihristten ilerle. Projede emekle öğrenilen, tekrar kullanılabilir ve doğrulanmış bilgiyi işin parçası olarak ilgili `Docs/` belgesine işle ve eskiyen bilgiyi güncelle.

## Walkthrough

Projeyi devralırken [Walkthrough rehberini](Walkthrough/Walkthrough-Rehberi.md) uygula; önce kayıt adlarından seçim yap, en yeni güncel çerçeveyi ve ilgili tecrübeleri oku. Sonraki çalışmayı etkileyen bir sonuç, öğrenilen ders veya durum değişikliği oluştuğunda ayrıca istenmesini beklemeden yeni tarihli kayıt ekle. Eski kayıtları düzenlemeye dayalı bir sistem kurma. En az tokenla okuma ve yazma hedefi yalnızca Walkthrough içindir; diğer işlerde tasarruf yapılması veya yapılmaması konusunda hüküm koymaz.

## MyCoolHarness v2 Build and Architecture Rules

- Strict build verification: `dotnet build MyCoolHarness.slnx -c Release -p:TreatWarningsAsErrors=true -p:GenerateDocumentationFile=true` and `dotnet run --project Verification/Verification.csproj -c Release` must pass with 0 errors, 0 warnings, and 0 static/runtime violations.
- File size limits: `.cs` (except `Strings.cs`) <= 550 lines, method <= 95 lines, `.razor` <= 400 lines, `*Css.razor` <= 350 lines.
- All C# code, comments, technical logs, and XML `<summary>` docs are written in English; only `MainProject/Localization/Strings.cs` holds Turkish default UI text.
- Fix bugs directly without asking permission: When testing or working on an authorized fix/verification task and you discover a concrete bug, fallback warning, layout defect, or file-lock warning, fix it directly end-to-end (build, verify, re-deploy, and re-test) instead of leaving it unfinished with "istersen bunu da düzeltebilirim". Only stop to ask for confirmation when there is no active task/command (pure conversation) or before physically deleting files.
