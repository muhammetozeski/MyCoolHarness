# MyCoolHarness

Windows masaüstü için taşınabilir (portable), çerçevesiz çoklu sağlayıcı yapay zekâ kodlama ajanı çalışma alanı (`.NET 11` / MAUI Blazor Hybrid).

## Özellikler

- **Üç LLM Sağlayıcı Kanalı:**
  - **Google AI Studio Web:** Stealth `WebView2` profili (`UserData\AiStudioBrowserProfile`), araç bildirimleri ve çoklu oturum desteği.
  - **Gemini REST API:** DPAPI korumalı API anahtarı, düşünme seviyesi, araç çağırma ve görsel ek desteği.
  - **Yerel GGUF (`llama.cpp`):** Yönetilen loopback `llama-server.exe` (Vulkan/CPU), otomatik `*mmproj*.gguf` keşfi, `/props` yetenek okuması ve `id_slot: 0` + `cache_prompt: true` KV önbellek yeniden kullanımı.
- **Çoklu `AGENTS.md` ve Beceri Kataloğu:** Çalışma alanından otomatik ve manuel çoklu kural dosyası yönetimi, klasör taramalı `SKILL.md` / `.md` becerileri, tekil beceri dışlama (`ExcludedSkillPaths`) ve `/` hızlı beceri menüsü.
- **Araçlar ve Kontrol Noktaları:** Çalışma alanı dosya okuma/yazma/düzenleme, kalıcı `pwsh` oturumu (`RunPwsh`), birleşik fark (diff) görünümü ve tek tıkla atomik dosya geri alma (`Revert`).
- **Gizlilik ve Taşınabilirlik:** Sıfır disk izli geçici oturumlar (`IsEphemeral`), `Windows DPAPI` veya `AES-256-GCM` parola kasası oturum şifrelemesi, Türkçe/İngilizce arayüz ve koyu/açık stüdyo temaları.

## Gereksinimler

- Windows 10 (19041+) veya Windows 11 (x64)
- [.NET 11 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/11.0)
- Microsoft Edge WebView2 Runtime (Windows 11'de yerleşiktir)

## Taşınabilir Klasör Düzeni

Arşivi istediğiniz klasöre çıkarıp kök dizindeki `MyCoolHarness.exe` dosyasını çalıştırın:

- `MyCoolHarness.exe` — Kök başlatıcı (tüm CLI argümanlarını `AppData\MyCoolHarness.exe`'ye iletir).
- `AppData\` — Uygulama ikilileri.
- `UserData\` — Ayarlar (`config.txt`), şifreli oturumlar, yerleşik beceriler ve AI Studio tarayıcı profili.
- `AppCache\` / `UserCache\` — Yeniden üretilebilir önbellek ve günlükler.

## Dijital İmza

The executables are digitally signed. To let Windows verify the signature, run Install-Certificate.cmd from SignatureTrust.zip once. The programs run without it; only the signature stays unverified.

## Teknik Belgeler

Mimari ve modül belgeleri için [Docs/İçindekiler.md](Docs/İçindekiler.md) fihristine bakın.
