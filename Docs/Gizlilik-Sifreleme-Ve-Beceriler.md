# Gizlilik, Oturum Şifreleme, Beceriler ve Güvenli Çalışma Dizini

Bu belge, geçici (sıfır disk izli) oturumların izolasyon sınırlarını, oturum şifreleme biçimlerini, beceri kataloğu ile dış dosya bağlantılarını, dosya kontrol noktalarını ve portable çalışma dizini korumasını özetler.

## 1. Sıfır Disk İzli Geçici Oturumlar (`IsEphemeral`)

Geçici oturum (`IsEphemeral`) açıkken oturum verileri diske yazılmadan yalnızca bellekte tutulur:

- **Konuşma Kaydı ve Çıktılar:** `TranscriptStore` oturumu yalnızca RAM'de saklar. `ToolOutputGuard` kısaltılmış tam çıktıları `ephemeral://tool-output/` önekiyle, `SessionAttachmentService` ekleri `ephemeral://attachment/` önekiyle ve `FileCheckpointService` anlık görüntülerini `ephemeral://checkpoint/` önekiyle bellekte tutar.
- **Günlük İzolasyonu ve Büyük `pwsh` Komutları:** `Logger.BeginEphemeralScope()` aktifken geçici oturum içeriği disk log dosyalarına yazılmaz. `PwshSessionManager` 22 KB üzerindeki veya geçici oturuma ait büyük komutları geçici `.ps1` dosyası oluşturmak yerine `stdin` üzerinden iletir.
- **Tarayıcı Profili:** İsteğe bağlı olarak AI Studio `WebView2` penceresi InPrivate kipinde açılabilir.

## 2. Oturum Şifreleme (`SessionCryptoService`)

`SessionCryptoService`, kalıcı oturum yüklerini iki biçimde şifreler:

- **`WindowsDpapi` (`MCH1:DPAPI:`):** Windows kullanıcı profiline bağlı DPAPI koruması uygular.
- **`UserPassword` (`MCH1:AESGCM:`):** Taşınabilir AES-256-GCM şifreleme uygular. Anahtar türetimi PBKDF2-SHA512 ile `210_000` iterasyon (`SessionCryptoService.Pbkdf2Iterations`) kullanır.
- **Bellek Hijyeni ve Kilit Açma:** Kilidi açılan parolalar yalnızca sıfırlanabilir bayt dizilerinde tutulur ve işlem sonunda `CryptographicOperations.ZeroMemory` ile temizlenir. Parola girişi ve kasa yönetimi `PasswordVaultModal` üzerinden yürütülür.

## 3. Beceri Kataloğu ve Dış Yol Referansları

- **`SkillCatalogService`:** `UserData\Skills` (`AppPaths.SkillsDirectory`) altındaki klasör tabanlı `SKILL.md` becerilerini ve tek dosyalı `.md`/`.txt` becerilerini tarar; ayrıca `Settings.DirectSkillFilePaths` ile verilen dış dosyaları kopyalamadan doğrudan yerinde okur.
- **Arayüz Entegrasyonu:** Beceriler sohbet girişinde `/` menüsüyle çağrılır ve hızlı oluşturma akışıyla yeni beceri eklenebilir.
- **Diğer Dış Yerinde Yollar:** `Settings.DirectGgufFilePaths` (yerel GGUF model dosyaları) ve `Settings.CustomRulesFilePath` (özel kurallar dosyası) portable `UserData` klasörüne kopyalanmadan doğrudan kullanıcının seçtiği yoldan okunur.

## 4. Dosya Kontrol Noktaları (`FileCheckpointService`)

- `WriteFile`, `EditFile`, `EditLines` ve `DeletePath` araçları değişiklik uygulamadan önce hedefin atomik kontrol noktasını alır.
- Kullanıcı ilgili araç çağrısını arayüzden tek tıkla geri alabilir (`Revert`). Geçici oturumlarda kontrol noktaları disk yerine `ephemeral://checkpoint/` altında RAM'de saklanır.

## 5. Güvenli Varsayılan Çalışma Dizini (`AppPaths.ResolveDefaultWorkingDirectory`)

- Kısayol veya üst süreç uygulamayı `C:\Windows\*`, `System32`, `SysWOW64`, yürütülebilir ikililerin bulunduğu `AppData` (`AppPaths.PayloadDirectory`) veya `AppPaths.Root` dizininde başlattığında `AppPaths.IsUnsafeDefaultWorkingDirectory` bunu reddeder.
- Açık bir `configuredDirectory` veya `Settings.DefaultWorkingDirectory` yoksa ve geçerli dizin güvenli değilse `AppPaths.ResolveDefaultWorkingDirectory()` otomatik olarak `UserData\Workspace` (`AppPaths.DefaultWorkspaceDirectory`) klasörünü oluşturup çalışma dizini olarak döndürür.
