# Yerel GGUF (`llama-server.exe` Vulkan) ve KV Önbellek Sözleşmesi

Bu belge, `LlamaServerProcessManager` (`MainProject/Services/Providers/LlamaServerProcessManager.cs`) ve `LlamaCppProvider` (`MainProject/Services/Providers/LlamaCppProvider.cs`) sınıflarının canlı Vulkan `llama-server.exe` üzerinde doğrulanmış çalışma sözleşmesini özetler.

## 1. Yol Bağımsızlığı ve Süreç Başlatma

- `llama-server.exe` ve `.gguf` dosya yolları koda asla sabit yazılmaz; kullanıcı `Settings.LlamaServerExecutablePath` ve `Settings.GgufModelsDirectory` üzerinden seçer (`TryDetectExecutableInPath()` yalnızca ortam değişkeni `PATH` tarar).
- Başlatılan her `llama-server.exe` süreci `DesktopWindowBridge.RegisterChildProcess` üzerinden `ProcessJobTracker` Win32 Job Object'ine (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`) bağlanır; ana uygulama kapandığında yetim süreç kalmaz.

## 2. Harici GPU Keşfi, `--fit on` Kısmi VRAM Yükleme ve Çok Aşamalı Kurtarma

- **Açık Port Zorunluluğu:** Güncel `llama-server.exe` derlemelerinde varsayılan port `8080` yerine `9931` olabildiği için `--host 127.0.0.1 --port <Settings.LlamaServerPort>` daima açıkça verilir.
- **Dinamik Motor ve Harici GPU Seçimi (`LlamaServerDeviceProbe`):** Kişisel yol sabitlenmeden sistemdeki `CUDA`, `Vulkan`, `LoyalPatchedVulkan` ve `CPU` `llama-server.exe` ikilileri taranır (`loyal*` modellerinde `LoyalPatchedVulkan`, diğerlerinde `CUDA` önceliklidir). `--list-devices` çıktısı önbellekli okunarak paylaşımlı RAM raporlayan dahili iGPU (`Intel UHD/Iris`) yerine harici GPU (`NVIDIA`/`AMD Radeon RX`/`Arc`) cihaz sırasından (`0` veya `1`) bağımsız seçilir ve Vulkan modunda `GGML_VK_VISIBLE_DEVICES` ile izole edilir.
- **Kısmi VRAM Doldurma (`--fit on`):** `LlamaGpuLayers == "auto"` iken `-ngl auto` **gönderilmez** (çünkü `-ngl` açık verildiğinde `llama-server` katman sayısını VRAM'e göre kırpmaz); bunun yerine `--fit on --fit-ctx 4096 --batch-size 512 --ubatch-size 256 --flash-attn on -ctk q8_0 -ctv q8_0` ve motora uygun `--fit-target` (`CUDA: 384 MiB`, `Vulkan WDDM: 768 MiB`) verilerek 4 GB VRAM sınıfı kartlarda dahi 4.4+ GB modellerin sığan tüm katmanları VRAM'e yüklenir.
- **4 Aşamalı GPU-Öncelikli Kurtarma ve GGUF Doğrulama:** Birincil motor erken çıkarsa (örn. Pascal Vulkan `device lost`) sırasıyla (2) alternatif `CUDA` motoru (yine GPU VRAM üzerinde), (3) geniş marjlı `q4_0` KV önbellekli GPU planı ve (4) son çare `-ngl 0` CPU planı denenir. `IsValidPrimaryGgufFile` 4 bayt `GGUF` sihirli başlığı olmayan/0 bayt dosyaları ve `00002+` çok parçalı devam shard'larını eler. `LlamaCppProvider`, `reasoning_effort` alanını yalnızca `SupportsReasoningEffort == true` iken gönderir ve yetim `</think>` etiketlerini `ThinkTagStreamSanitizer` ile temizler.

## 3. Yetenek Keşfi ve KV Önbellek Yeniden Kullanımı

- Başlangıçta `GET /health` HTTP `200` (`{"status":"ok"}`) beklenir, ardından `GET /props` (`chat_template_caps`, `total_slots`, `n_ctx`) ve `GET /slots` (`params.chat_format`, örn. Gemma 4 için `peg-gemma4`) okunur.
- `POST /v1/chat/completions` isteklerinde `stream: true`, `stream_options: { "include_usage": true }`, **`id_slot: 0`** ve **`cache_prompt: true`** gönderilir.
- Canlı iki turlu araç çağrısı doğrulamasında (Gemma 4 GGUF) 1. turda `delta.reasoning_content` ve `delta.tool_calls` akışı üretilmiş, 2. turda `timings.cache_n: 114 / 119` (**%95.8 KV cache isabeti**) ile önek yeniden kullanılmıştır.
- `SaveSlotStateAsync` ve `RestoreSlotStateAsync` metotları `POST /slots/0?action=save` ve `POST /slots/0?action=restore` uç noktalarını Polly dayanıklılık katmanıyla çağırır.
