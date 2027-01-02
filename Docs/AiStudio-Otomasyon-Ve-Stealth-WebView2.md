# Google AI Studio Otomasyonu ve Stealth `WebView2` Mimarisi

Bu belge, `AiStudioWebViewHost` (`MyCoolHarness/Platforms/Windows/AiStudioWebViewHost.cs`) ve `AiStudioWebProvider` (`MainProject/Services/Providers/AiStudioWebProvider.cs`) sınıflarının canlı `https://aistudio.google.com/prompts/new_chat` üzerinde doğrulanmış kurallarını ve tekrar düşülmemesi gereken tuzakları özetler.

## 1. Sağ Panel Araç Anahtarı Kilidi

Canlı testte yeni AI Studio sohbeti açıldığında **`Grounding with Google Search`** varsayılan olarak açık (`aria-checked="true"`) gelir ve bu açıkken **`Function calling`** anahtarı devre dışıdır (`mdc-switch--disabled`).

- **Doğrulanmış Sıra:** Önce `button[data-test-id="toolsGroupHeader"]` açılır; `[data-test-id="functionCallingTooltip"]` dışındaki tüm açık `ms-run-settings button[role="switch"]` anahtarları kapatılır; ardından `Function calling` anahtarının etkinleşmesi beklenip açılır ve `ms-prompt-box-tools .enabled-tool .tool-name` içinde `"Function calling"` doğrulanır.

## 2. `Function declarations` Şema Kuralları

- Modal kökü `ms-edit-function-declarations-dialog` bileşenidir ve `Code Editor` sekmesi Monaco değil doğrudan `ms-tab[label="Code Editor"] ms-text-editor textarea` elemanıdır.
- Doğrulama yazarken değil `button[data-test-id="save-function-declarations-button"]` tıklandığında çalışır; hata varsa modal kapanmaz ve `.error` elemanı dolar.
- **`additionalProperties` kesinlikle reddedilir** (`Unknown key "additionalProperties"`). Kanonsal JSON Schema tür adları küçük harftir (`object`, `string`, `integer`, `number`, `boolean`, `array`).

## 3. Angular `FormControl` ve `Function response` Gönderimi

- Bekleyen araç çağrıları `ms-chat-turn` içinde `ms-function-call-chunk form.input-form button[type="submit"]` bulunan düğümlerdir. Ham JSON argümanlar highlight.js `<span>` kirliliğinden kaçınmak için mutlaka `pre code.textContent` ile okunur (`innerText` değil).
- `form.input-form input` üzerinde `HTMLInputElement.prototype.value` setter + `new Event('input')` göndermek Angular `FormControl` dahili değerini güncellemez.
- **Zorunlu Yöntem:** `input.scrollIntoView({ block: 'center' }); input.focus(); input.select(); document.execCommand('insertText', false, jsonString);` ardından ~300 ms Angular doğrulaması sonrası `sendBtn.getAttribute('aria-disabled') === 'false'` beklenip `sendBtn.click()` çağrılır.
- **Asenkron JS Dönüşü:** `CoreWebView2.ExecuteScriptAsync` JavaScript `Promise` nesnesini beklemeyip `"{}"` döner. `AiStudioWebViewHost`, `ExecuteScriptAsync` köprüsünü Chrome DevTools Protocol `Runtime.evaluate` (`awaitPromise: true`, `returnByValue: true`, `userGesture: true`) üzerinden çalıştırır.

## 4. `thought_signature` ve Paralel Çağrı Sınırı

- Gemini 4 düşünme modellerinde AI Studio Web arayüzü tek turda birden fazla paralel araç çağrısını ayrı `ms-chat-turn` kartlarına böldüğünde arka uç `Function call is missing a thought_signature in functionCall parts` hatası üretebilir.
- Bu nedenle `AiStudioWebProvider`, yalnızca AI Studio Web kanalındaki sistem talimatına `"Invoke at most one tool call per response turn."` kuralını ekler.
- Resmi API kanalında (`GeminiApiProvider` + `TranscriptCompiler.CompileForGeminiApi`) her `ToolCallRecord.ThoughtSignature` alanı korunup sonraki `model` turundaki `functionCall` parçasına aynen geri gönderilir.

## 5. Akış Durum Makinesi ve `Stop` Tuzağı

- Küresel `button[aria-label*="Stop"]` seçicisi **asla kullanılmaz**; bekleyen fonksiyon kartındaki `button[aria-label="Stop editing"]` ile çakışarak sonsuz akış algısı yaratır.
- Çalışma durumu yalnızca `ms-run-button button`, `ms-thinking-mark` ve `ms-code-block .container.generating` üzerinden okunur.
- Düşünme adımları `ms-chat-turn.thought-activity-host` içindeki `ms-agent-activity-steps` bileşeninde yer alır.

## 6. `SW_HIDE` Sanal Kaydırma Tuzağı ve Stealth Pencere

- Native pencereye `ShowWindow(hwnd, SW_HIDE)` uygulandığında `document.visibilityState === "hidden"` olur; Chromium zamanlayıcı bayrakları verilse bile AI Studio'nun `virtual-scroll-container` bileşeni `.turn-content` içeriğini hiç oluşturmaz.
- **Doğrulanmış Çözüm:** Gizleme sırasında `SW_HIDE` yerine pencere `1440x960` boyutunda bırakılır; `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_LAYERED` eklenir; `SetLayeredWindowAttributes(hwnd, 0, 0, LWA_ALPHA)` uygulanır; pencere `(-32000, -32000)` konumuna taşınır ve `ShowWindow(hwnd, SW_SHOWNOACTIVATE)` ile `visible` tutulur.
- **Tarayıcı Kimliği ve Profil:** Profil kesinlikle `UserData\AiStudioBrowserProfile` altındadır. `BrowserIdentityCatalog.BuildCdpOverrideJson` ile `Emulation.setUserAgentOverride` uygulanır; `User-Agent` ve `Sec-CH-UA*` markalarında `"WebView"` veya `"MyCoolHarness"` asla geçmez.
- **Giriş Öncesi Model Seçimi ve Otomatik Yenileme:** `AiStudioWebProvider.ListModelsAsync()` oturum henüz açılmamışken boş liste yerine Faz 1'de doğrulanan yerleşik varsayılan model listesini (`DefaultModels`) döndürür; `ProviderModelSelector` `AiStudioBrowserBridge.StatusChanged` üzerinden `IsAuthenticated` `false → true` geçişini gördüğünde canlı model listesini otomatik yeniler.

## 7. Çoklu Oturum, Ortak `CoreWebView2Environment` ve Ortam Değişkeni Temizliği

- **Tembel (Lazy) Oturum Pencereleri:** Açılışta sıfır AI Studio penceresi oluşturulur. Her konuşma oturumu yalnızca gerektiğinde kendi `AiStudioWebViewHost` penceresini açar ve tüm pencereler profil kilidi çakışmasını önlemek için `UserData\AiStudioBrowserProfile` üzerinde tek paylaşılan `CoreWebView2Environment` (`SharedEnvironment`) örneğini kullanır. Her oturum kendi AI Studio sohbet URL'sini kalıcı olarak saklar ve yeniden başlatma sonrasında kaldığı sohbetten devam eder.
- **Ortam Değişkeni Temizliği (`0x8007139F` Koruması):** Ana `BlazorWebView` başlatıldıktan sonra ve paylaşılan `CoreWebView2Environment` oluşturulmadan önce üç süreç ortam değişkeni (`WEBVIEW2_USER_DATA_FOLDER`, `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS`, `WEBVIEW2_DEFAULT_BACKGROUND_COLOR`) `EnvironmentVariableTarget.Process` kapsamında `null` değerine çekilir; aksi halde `AiStudioWebViewHost` uyumsuz seçeneklerle `0x8007139F` hatası fırlatır.
- **UI İş Parçacığı Güvenliği (`RPC_E_WRONG_THREAD` Koruması):** `SessionWindowEntry` üzerindeki `HasCoreWebView` (`volatile bool`) ve `HostDispatcherQueue` (`DispatcherQueue?`) alanları düz CLR alanları olarak tutulur; arka plan iş parçacıklarından WinRT özellik erişimi yapılmadan ilgili pencerenin `DispatcherQueue` kuyruğuna yönlendirme sağlanır.

## 8. Yarış Koşulu Korumaları ve Hız Sınırı Yeniden Denemesi

- **Bildirim Kaydı ve Yanıt Korumaları:** `SetFunctionDeclarationsFunctionJs` kayıt sonrası araç durumunu `waitUntil` ile bekler. `SubmitFunctionResponsesFunctionJs` gönderilen tur ve chunk düğümlerine `dataset.mchSubmitted = '1'` işareti koyar; `readStreamSnapshot(baselineTurnCount, expandThoughts)` bu işaretli düğümleri ve `baselineTurnCount` öncesindeki turları atlayarak aynı araç çağrısının ikinci kez tetiklenmesini engeller.
- **Tamamlanma Kararlılığı ve Tam Snapshot Uzlaştırması:** Akışın `"completed"` sayılması için 3 ardışık yoklama (poll) kararlılık koruması uygulanır. AI Studio akış sırasında ham Markdown (`##`, `**`, ```` ``` ````) metnini canlı `<h2/strong/ms-code-block>` DOM düğümlerine çevirdiğinde veya düşünme özetindeki adım başlıklarını yerinde güncellediğinde (`Navigating` → `Navigated`) metin öneki değişebildiği için `AiStudioWebProvider` ofset ekleme yerine her değişiklikte, araç çağrısı öncesinde ve `Completed` anında `ProviderStreamEvent.FullContentSnapshot` ve `FullThinkingSnapshot` üzerinden tam tur metinlerini gönderir; `AgentLoopService` bu snapshot'ları doğrudan aktif asistan düğümüne uygular (`GeminiApiProvider` ve `LlamaCppProvider` token-delta akışını korur). DOM çıkarıcısı `<ol>` ve `<ul>` listelerini ayrı yürütür (`<ol>` `start` özniteliğiyle numaralanır) ve yalnızca en üst düzey `ms-text-chunk ms-cmark-node` düğümlerini okur. Disk veya RAM eki yüklendiğinde (`uploadedAttachmentCount > 0`) `WaitForPromptAttachmentsReadyAsync`, `sendPrompt` çalışmadan önce `ms-prompt-box` içindeki ek yükleme göstergesinin bitmesini bekler.
- **Giriş Sonrası Model Önbelleği, DOM Kilidi ve Helium Eşleşmesi:** `AiStudioWebProvider`, oturum bazlı `DomLock` (`SemaphoreSlim`) ile `ListModelsAsync`, `PrepareTurnSurfaceAsync`, `SyncToolDeclarationsCoreAsync` ve `SubmitTurnInputAsync` çağrılarını serileştirerek `.cdk-overlay-container` yarışlarını önler; canlı model listesini önbellekte tutar (`InvalidateModelCache` yalnızca manuel `↻` yenilemesinde çağrılır) ve `ProviderModelSelector` `<option @key="model.Id">` anahtarıyla 8 varsayılan modelden 51 canlı modele geçişte `<select>` seçiminin kaymasını engeller. `SelectModelFunctionJs` `"4"` etiketi taşımayan `"Gemini Helium"` başlığı ile `gemini-helium` kimliğini eşleştirir ve seçim sonrası `350 ms` DOM yerleşme payı bırakır; `ApplyGenerationControlsFunctionJs` `maxOutputTokens` değerini DOM `[min, max]` sınırına kırpar ve yakın düşünme düzeyi yedeği uygular. `ephemeral://attachment/` ön ekli RAM ekleri `SessionAttachmentService.TryReadBase64Payload` ile okunup `DataTransfer` + `File` üzerinden diske 0 bayt yazarak doğrudan AI Studio'ya yüklenir.
- **Otomatik Hız Sınırı ve Soğuk Sekme Geri Çekilmesi:** `ProviderErrorCode.RateLimited` (ve yeni sekme OAuth/proje hidrasyonu sırasında ilk anda oluşabilen geçici `Permission denied`) algılandığında `AiStudioWebProvider` otomatik geri çekilme (backoff) ile yeniden deneme yapar; önce varsa yeniden çalıştırma/deneme düğmesini tıklar, yoksa istemi yeniden gönderir ve `currentBaselineTurnCount` değerini güncelleyerek yeni turu izler.
