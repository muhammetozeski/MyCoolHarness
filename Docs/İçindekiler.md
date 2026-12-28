# MyCoolHarness v2 Belgeleri — İçindekiler

Bu fihrist, `MyCoolHarness` v2 mimarisinin doğrulanmış teknik sözleşmelerine giriş noktasıdır.

- [Architecture.md](Architecture.md) — `MyMauiBlazorWebTemplate` tabanlı ortak `MainProject` + Windows host katman düzeni, tema/ölçü merkezleri ve `Css.razor` kuralları.
- [Project-Start.md](Project-Start.md) — Şablon başlangıç ilkeleri ve mimari sınırlar.
- [Cercevesiz-Pencere-Ve-Surlenebilir-Modal.md](Cercevesiz-Pencere-Ve-Surlenebilir-Modal.md) — Şeffaf kök, `PixelHitTestEngine` (`MinimumClickableAlpha = 255`), `element.js` yüksek frekanslı pencere sürükleme/boyutlandırma, `WindowLayerManager`, `HarnessWorkspaceStore` ve `--debug-api` (`DebugApiServer`).
- [AiStudio-Otomasyon-Ve-Stealth-WebView2.md](AiStudio-Otomasyon-Ve-Stealth-WebView2.md) — Google AI Studio Stealth `WebView2` profil izolasyonu, DOM/CDP otomasyonu, araç bildirimleri ve akış uzlaştırması.
- [LlamaCpp-Vulkan-Ve-KVCache.md](LlamaCpp-Vulkan-Ve-KVCache.md) — Yerel GGUF `llama-server.exe` süreç yönetimi, Vulkan/CPU katman ayarı, `mmproj` keşfi, `/props` yetenekleri ve KV önbellek yeniden kullanımı.
- [Gizlilik-Sifreleme-Ve-Beceriler.md](Gizlilik-Sifreleme-Ve-Beceriler.md) — Sıfır disk izli geçici oturumlar (`IsEphemeral`), DPAPI/AES-256-GCM şifreleme, çoklu `AGENTS.md` (`RuleCatalogService`), klasör taramalı beceri dışlama (`SkillCatalogService`, `ExcludedSkillPaths`), `AttachmentMimeDetector` ve atomik dosya kontrol noktaları.
