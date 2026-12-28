# Yerel GGUF (`llama-server.exe` Vulkan) ve KV Önbellek Sözleşmesi

Bu belge, `LlamaServerProcessManager` (`MainProject/Services/Providers/LlamaServerProcessManager.cs`) ve `LlamaCppProvider` (`MainProject/Services/Providers/LlamaCppProvider.cs`) sınıflarının canlı Vulkan `llama-server.exe` üzerinde doğrulanmış çalışma sözleşmesini özetler.

## 1. Yol Bağımsızlığı ve Süreç Başlatma

- `llama-server.exe` ve `.gguf` dosya yolları koda asla sabit yazılmaz; kullanıcı `Settings.LlamaServerExecutablePath` ve `Settings.GgufModelsDirectory` üzerinden seçer (`TryDetectExecutableInPath()` yalnızca ortam değişkeni `PATH` tarar).
- Başlatılan her `llama-server.exe` süreci `DesktopWindowBridge.RegisterChildProcess` üzerinden `ProcessJobTracker` Win32 Job Object'ine (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`) bağlanır; ana uygulama kapandığında yetim süreç kalmaz.

## 2. Doğrulanmış CLI Bayrakları

- **Açık Port Zorunluluğu:** Güncel `llama-server.exe` derlemelerinde varsayılan port `8080` yerine `9931` olabildiği için `--host 127.0.0.1 --port <Settings.LlamaServerPort>` daima açıkça verilir.
- **Çekirdek Bayraklar:** `-m <modelPath> --host 127.0.0.1 --port <port> -c <ctx> -ngl <gpuLayers> -np 1 --jinja --cache-reuse <tokens> --slots --reasoning-format deepseek`.
- **Düşük VRAM Uyarısı:** 4 GB VRAM GPU'larda model boyutu VRAM'i aştığında `-ngl auto` `ggml_vulkan: device lost` üretebilir; `LlamaServerProcessManager` son `stderr` satırlarını arabellekte tutup erken çıkışta doğrudan teşhis olarak iletir.

## 3. Yetenek Keşfi ve KV Önbellek Yeniden Kullanımı

- Başlangıçta `GET /health` HTTP `200` (`{"status":"ok"}`) beklenir, ardından `GET /props` (`chat_template_caps`, `total_slots`, `n_ctx`) ve `GET /slots` (`params.chat_format`, örn. Gemma 4 için `peg-gemma4`) okunur.
- `POST /v1/chat/completions` isteklerinde `stream: true`, `stream_options: { "include_usage": true }`, **`id_slot: 0`** ve **`cache_prompt: true`** gönderilir.
- Canlı iki turlu araç çağrısı doğrulamasında (Gemma 4 GGUF) 1. turda `delta.reasoning_content` ve `delta.tool_calls` akışı üretilmiş, 2. turda `timings.cache_n: 114 / 119` (**%95.8 KV cache isabeti**) ile önek yeniden kullanılmıştır.
- `SaveSlotStateAsync` ve `RestoreSlotStateAsync` metotları `POST /slots/0?action=save` ve `POST /slots/0?action=restore` uç noktalarını Polly dayanıklılık katmanıyla çağırır.
