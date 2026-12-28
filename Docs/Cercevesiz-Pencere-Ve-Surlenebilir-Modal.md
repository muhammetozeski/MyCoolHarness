# Çerçevesiz Pencere Motoru, Şeffaf Kök ve Sürüklenebilir Modallar

Bu belge, `MyMauiBlazorWebTemplate` tasarım sistemi ile `MauiBlazorFramelessWindows` çerçevesiz pencere motorunun `MyCoolHarness` içinde birleşim kurallarını açıklar.

## 1. Şeffaf Kök ve Piksel-Alfa Tıklama Geçişi

- `PixelHitTestEngine` (`MyCoolHarness/Platforms/Windows/PixelHitTestEngine.cs`), Windows Graphics Capture (WGC) + D3D11 4-baytlık okuma ile 100 Hz hızında imlecin altındaki pikselin alfa kanalını okur ve `Alpha < Settings.MinimumClickableAlpha` olduğunda pencereye `WS_EX_TRANSPARENT` uygulayarak tıklamayı arkadaki Windows uygulamalarına geçirir.
- **Kritik Kural:** `MyCoolHarness/wwwroot/app.css` ve `MainProject/UI/Layout/MainLayoutCss.razor` içinde `html`, `body` ve `#app` arka planı **`transparent` (`Alpha == 0`)** kalmalıdır (`!important` kullanmadan). `AppStyles.BuildAuroraBackground()` yalnızca `MainLayout.razor` içindeki tek ana `<DesktopWindow>` yüzeyine uygulanır.
- Etkileşimli başlık çubuğu, ana çalışma yüzeyi, butonlar ve modallarda opak renkler (`Alpha == 255`) kullanılır; yarı saydam katmanlarda `opacity` yerine `rgba(...)` tercih edilir.

## 2. İki `WebView2` Profilinin Kesin İzolasyonu ve Çevrimdışı Kilit

- **Ana Arayüz (`BlazorWebView`):** `MainPage.xaml.cs` içindeki `BlazorWebViewInitializing` olayı ile `AppPaths.BlazorWebViewCacheDirectory` (`AppCache\WebView2`) klasörüne yönlendirilir. Önbellek niteliğindedir ve disk temizliğinde güvenle silinebilir.
- **Sıfır Soket Çevrimdışı İzolasyon:** Ana `BlazorWebView`, `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS` üzerinden ağ/telemetri özelliklerini kapatır ve `--host-resolver-rules="MAP * ~NOTFOUND , EXCLUDE 0.0.0.0, EXCLUDE 0.0.0.1, EXCLUDE 127.0.0.1, EXCLUDE localhost"` kuralını uygular. Gezinme allowlist'i yalnızca yerel gömülü `0.0.0.0` ve `0.0.0.1` (`http`/`https`) sanal sunucuları ile `about:blank` adreslerine izin verir; dış bağlantılar `DesktopWindowBridge.OpenExternalUrl` korumasıyla sistem tarayıcısına yönlendirilir.
- **Google AI Studio (`AiStudioWebViewHost`):** `AppPaths.AiStudioBrowserProfileDirectory` (`UserData\AiStudioBrowserProfile`) klasörünü kullanır. Önbellek temizliği kullanıcının Google hesap oturumunu silmez. `BlazorWebView` başlatıldıktan sonra ortam değişkeni temizliği ayrıntısı için [AiStudio-Otomasyon-Ve-Stealth-WebView2.md](AiStudio-Otomasyon-Ve-Stealth-WebView2.md) belgesine bakılır.

## 3. Paralel Sistem Yerine `CorePopup` / `CoreModal`, `WindowLayerManager` ve `element.js` Ortaklığı

- Sürüklenebilir ve boyutlandırılabilir pencere/modal davranışı ikinci bir diyalog sistemi yazılmadan mevcut `CorePopup` ve `CoreModal` bileşenlerine (`IsDraggable`, `IsResizable`, `Title`, `ShowBackdrop`, `InitialX`, `InitialY`, `Width`, `Height`) eklenmiştir.
- **Yüksek Frekanslı Sürükleme/Boyutlandırma ve C# Katman Yönetimi:** `120-240 Hz` `pointermove` piksel sürükleme, 8 yönlü boyutlandırma ve görünüm alanı kenetlenmesi sıfır çerçeve-başı Blazor IPC turuyla doğrudan `MainProject/wwwroot/ui/element.js` içinde çalışır; hareket bitiminde (`pointerup`/`pointercancel`) C# tarafına tek bir `OnGestureCompleted(x, y, width, height)` geri çağrısı gönderilir. İki katmanlı `z-index` sıkıştırması (`WindowLayerManager`), kısayollar, `/` beceri menüsü ve Win32 pano erişimi tamamen C# tarafında kalır.
- **DPI Bağımsız Tam-Alan Kaplama (`IsMaximized`):** `FramelessWindowHost` `.desktop-stage` kökünü zaten çalışma alanına oturttuğu için `DesktopWindow.ApplyMaximizedBoundsAsync()` fiziksel `WorkAreaBounds` yerine `element.js` `getViewportSize()` üzerinden CSS `(0, 0, innerWidth, innerHeight)` değerlerini kullanır; `window` `resize` olayında `data-maximized="1"` pencereler otomatik yeniden boyutlanır.
- **`MinimumClickableAlpha = 255` ve `opacity` Kuralı:** Etkileşimli kart, açılır liste ve düğme kapsayıcılarında (`ToolManagerModalCss`, `ProviderModelSelectorCss`, `CoreButtonCss`, `AppBottomNavCss`) pasif/sönük durum için kapsayıcı `opacity < 1` **kullanılmaz** (piksel alfası `255` altına düşüp tıklamayı arkadaki masaüstüne kaçırır); bunun yerine tam opak arka plan (`AppColors.SurfaceSubtle`) ve `AppColors.TextMuted` renkleri kullanılır. `CoreButton.razor` standart butonlarda pasif durumu doğrudan satır içi stil hesaplamasında uygular ki aktif gradyanlar pasif görünümü ezmesin.
- **Tek Reaktif Durum Merkezi (`HarnessWorkspaceStore.Shared`):** `HarnessWorkspaceStore.Shared`, `SettingsManager.SettingsSaved` olayına abone olup yalnızca değişen ayarları uygular (ilgisiz ayar kaydı aktif oturum sağlayıcısını/modelini ezmez), `RuleCatalogSnapshot` ile `SkillCatalogSnapshot` anlık görüntülerini tazeler ve `HarnessComponentBase` türevlerini `StateChanged` ile yeniler.
- `IJSRuntime` erişimi yalnızca `MainProject/UI/Elements/Core/` sınırında (`WindowStageInterop`, `PopupViewport`, `DesktopWindow`, `ElementHandle`) tutulur; hiçbir sayfa veya `UI/Components/` bileşeni doğrudan `IJSRuntime` çağırmaz.

## 4. Yerel Döngü Hata Ayıklama Köprüsü (`--debug-api` / `DebugApiServer`)

- `DebugApiServer` (`MyCoolHarness/Platforms/Windows/DebugApiServer.cs`) yalnızca açıkça `--debug-api <port>` argümanı verildiğinde `127.0.0.1:<port>` üzerinde açılır; normal başlatmada hiç soket dinlemez.
- `--no-activate` bayrağıyla birlikte kullanıldığında ana pencereyi odak çalmadan `HWND_BOTTOM` konumunda tutar ve CDP + `CapturePreviewAsync` üzerinden `/health`, `/dom/rect`, `/input/click`, `/input/key`, `/dom/scroll` ve `/capture` uç noktalarıyla tam arka plan arayüz doğrulaması sağlar.

## 5. Kalıcı `pwsh` Oturumu, Çalışma Dizini ve `CsWin32` Geçişi

- `PwshSessionManager.ExecuteAsync` kalıcı oturumu ilk oluştururken `workingDirectory` değerini başlangıç dizini olarak uygular; mevcut oturumdaki sonraki çağrılarda `forceWorkingDirectory == false` olduğu sürece `Set-Location` göndermez, böylece modelin `cd` değişiklikleri ve kabuk değişkenleri turlar arasında korunur.
- `ToolRegistry`, yalnızca model `RunPwsh` çağrısında açıkça `workingDirectory` parametresi verdiğinde `forceWorkingDirectory: true` geçirir.
- Windows yerel API çağrıları elle yazılmış `DllImport` bildirimleri yerine `MyCoolHarness/NativeMethods.txt` üzerinden `CsWin32` kaynak üreticisiyle oluşturulur.
