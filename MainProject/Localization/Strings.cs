namespace MyCoolHarness.MainProject.Localization;

/// <summary>
/// User-facing UI strings with Turkish defaults.
/// <see cref="LocManager"/> writes these fields to <c>lang.tr.xml</c> and loads matching XML entries when a language is selected.
/// Every public string field must have an identical key and matching format placeholders in <c>lang.en.xml</c>.
/// </summary>
public static class Strings
{
    // Application.
    /// <summary>Application window and header title.</summary>
    public static string AppTitle = "MyCoolHarness";
    /// <summary>Short description of the application.</summary>
    public static string AppDescription = "Yerel ve bulut yapay zekâ çalışma alanı";

    // Language.
    /// <summary>Label for the interface language setting.</summary>
    public static string SettingLanguage = "Dil";
    /// <summary>Option label for following the operating system language.</summary>
    public static string LanguageSystem = "Windows'u izle";

    // Common commands.
    /// <summary>Primary save action label.</summary>
    public static string ButtonSave = "Kaydet";
    /// <summary>Cancel action label.</summary>
    public static string ButtonCancel = "Vazgeç";
    /// <summary>Retry action label.</summary>
    public static string ButtonRetry = "Yeniden dene";
    /// <summary>Close action label.</summary>
    public static string ButtonClose = "Kapat";
    /// <summary>Open folder action label.</summary>
    public static string ButtonOpenFolder = "Klasörü aç";
    /// <summary>Browse filesystem action label.</summary>
    public static string ButtonBrowse = "Gözat";
    /// <summary>Add item action label.</summary>
    public static string ButtonAdd = "Ekle";
    /// <summary>Remove item action label.</summary>
    public static string ButtonRemove = "Kaldır";
    /// <summary>Refresh action label.</summary>
    public static string ButtonRefresh = "Yenile";
    /// <summary>Copy action label.</summary>
    public static string ButtonCopy = "Kopyala";
    /// <summary>Copied confirmation label.</summary>
    public static string LabelCopied = "Kopyalandı";
    /// <summary>Clear action label.</summary>
    public static string ButtonClear = "Temizle";
    /// <summary>Reset action label.</summary>
    public static string ButtonReset = "Sıfırla";
    /// <summary>Apply action label.</summary>
    public static string ButtonApply = "Uygula";
    /// <summary>Expand action label.</summary>
    public static string ButtonExpand = "Genişlet";
    /// <summary>Collapse action label.</summary>
    public static string ButtonCollapse = "Daralt";
    /// <summary>On/enabled short label.</summary>
    public static string LabelEnabled = "Açık";
    /// <summary>Off/disabled short label.</summary>
    public static string LabelDisabled = "Kapalı";
    /// <summary>Search placeholder text.</summary>
    public static string LabelSearch = "Ara";
    /// <summary>Token count format label.</summary>
    public static string LabelTokensCount = "{0} token";
    /// <summary>Character count format label.</summary>
    public static string LabelCharsCount = "{0} karakter";
    /// <summary>Byte size format label.</summary>
    public static string LabelBytesCount = "{0} bayt";

    // Operation status.
    /// <summary>Status text indicating the workspace is idle and ready.</summary>
    public static string StatusReady = "Hazır";
    /// <summary>Status text indicating an operation is running.</summary>
    public static string StatusWorking = "İşlem sürüyor.";
    /// <summary>Status text indicating an operation succeeded.</summary>
    public static string StatusCompleted = "İşlem tamamlandı.";
    /// <summary>Status text indicating an operation was canceled.</summary>
    public static string StatusCanceled = "İşlem iptal edildi.";
    /// <summary>Status text indicating an operation failed.</summary>
    public static string StatusFailed = "İşlem tamamlanamadı.";
    /// <summary>Confirmation message shown after settings are persisted.</summary>
    public static string SettingsSaved = "Ayarlar kaydedildi.";
    /// <summary>Formatted error text shown when settings cannot be loaded.</summary>
    public static string ErrorSettingsLoad = "Ayarlar yüklenemedi: {0}";
    /// <summary>Formatted error text shown when settings cannot be saved.</summary>
    public static string ErrorSettingsSave = "Ayarlar kaydedilemedi: {0}";

    // Header.
    /// <summary>Tooltip and label for switching workspace directory.</summary>
    public static string HeaderChangeWorkspace = "Çalışma klasörü seç";
    /// <summary>Label shown when no working directory is selected.</summary>
    public static string HeaderNoWorkspace = "Klasör seçilmedi";
    /// <summary>Button label opening the rules and skills modal.</summary>
    public static string HeaderRulesAndSkills = "Kurallar ve Beceriler";
    /// <summary>Tooltip for the tool manager button.</summary>
    public static string HeaderToolManager = "Araç Yöneticisi";
    /// <summary>Tooltip for the process monitor button.</summary>
    public static string HeaderProcessMonitor = "Süreç İzleyici";
    /// <summary>Tooltip for the password vault button.</summary>
    public static string HeaderPasswordVault = "Şifre Kasası";
    /// <summary>Tooltip for the settings button.</summary>
    public static string HeaderSettings = "Ayarlar";
    /// <summary>Tooltip for toggling the session sidebar.</summary>
    public static string HeaderToggleSidebar = "Kenar çubuğunu aç/kapat";
    /// <summary>Badge indicating the current session stays in RAM only.</summary>
    public static string HeaderEphemeralBadge = "Geçici (RAM)";
    /// <summary>Tooltip for toggling between dark and light studio themes.</summary>
    public static string HeaderToggleTheme = "Temayı değiştir";
    /// <summary>Window minimize button tooltip.</summary>
    public static string WindowMinimize = "Küçült";
    /// <summary>Window maximize button tooltip.</summary>
    public static string WindowMaximize = "Ekranı kapla";
    /// <summary>Window restore button tooltip.</summary>
    public static string WindowRestore = "Önceki boyut";
    /// <summary>Window close button tooltip.</summary>
    public static string WindowClose = "Pencereyi kapat";

    // Sidebar.
    /// <summary>Sidebar heading listing chat sessions.</summary>
    public static string SidebarSessionsTitle = "Oturumlar";
    /// <summary>Button creating a persisted chat session.</summary>
    public static string SidebarNewSession = "Yeni Sohbet";
    /// <summary>Button creating a zero-disk-trace ephemeral RAM session.</summary>
    public static string SidebarNewEphemeralSession = "Gizli (RAM) Sohbet";
    /// <summary>Placeholder for filtering sessions by title.</summary>
    public static string SidebarSearchPlaceholder = "Oturumlarda ara...";
    /// <summary>Empty state message when no sessions exist.</summary>
    public static string SidebarNoSessions = "Henüz oturum yok.";
    /// <summary>Formatted message count badge inside a session row.</summary>
    public static string SidebarMessageCount = "{0} mesaj";
    /// <summary>Badge marking a session encrypted with a locked password vault.</summary>
    public static string SidebarSessionLocked = "Kilitli";
    /// <summary>Badge marking an ephemeral RAM session row.</summary>
    public static string SidebarSessionEphemeral = "RAM";
    /// <summary>Tooltip for deleting a session entry.</summary>
    public static string SidebarDeleteSession = "Oturumu sil";
    /// <summary>Label above the active working directory path in the sidebar.</summary>
    public static string SidebarWorkspaceLabel = "Aktif Çalışma Dizini";
    /// <summary>Status badge when the vault is locked.</summary>
    public static string SidebarVaultLocked = "Kasa kilitli";
    /// <summary>Status badge when the vault is unlocked.</summary>
    public static string SidebarVaultUnlocked = "Kasa açık";
    /// <summary>Default title for a newly created session.</summary>
    public static string SessionUntitled = "Yeni oturum";

    // Onboarding.
    /// <summary>Title displayed on the empty workspace welcome screen.</summary>
    public static string OnboardingTitle = "MyCoolHarness çalışma alanına hoş geldiniz";
    /// <summary>Subtitle explaining how to begin a session.</summary>
    public static string OnboardingSubtitle = "Bir çalışma klasörü seçin, sağlayıcıyı ayarlayın ve ilk görevinizi başlatın.";
    /// <summary>Step title for selecting a working directory.</summary>
    public static string OnboardingStepWorkspace = "1. Çalışma klasörünü seçin";
    /// <summary>Step description for workspace selection.</summary>
    public static string OnboardingStepWorkspaceDesc = "AGENTS.md kuralları, beceriler ve dosya araçları bu klasörü temel alır.";
    /// <summary>Step title for picking an AI backend.</summary>
    public static string OnboardingStepProvider = "2. Model sağlayıcısını seçin";
    /// <summary>Step description for provider configuration.</summary>
    public static string OnboardingStepProviderDesc = "AI Studio WebView2, Gemini API veya yerel llama.cpp GGUF kullanabilirsiniz.";
    /// <summary>Step title for starting the first turn.</summary>
    public static string OnboardingStepStart = "3. Sohbete başlayın";
    /// <summary>Step description for launching the first prompt.</summary>
    public static string OnboardingStepStartDesc = "Mesaj yazın, dosya sürükleyin veya ekran görüntüsü ekleyin.";
    /// <summary>Primary button creating the first chat session.</summary>
    public static string OnboardingStartButton = "İlk Sohbeti Başlat";
    /// <summary>Button opening provider settings from onboarding.</summary>
    public static string OnboardingConfigureProviders = "Sağlayıcı Ayarları";
    /// <summary>Step title for the AGENTS.md rules card on onboarding.</summary>
    public static string OnboardingStepRules = "3. AGENTS.md Kuralları";
    /// <summary>First localized quick-start prompt chip shown on onboarding.</summary>
    public static string OnboardingQuickPrompt1 = "Proje yapısını analiz et ve temel modülleri özetle";
    /// <summary>Second localized quick-start prompt chip shown on onboarding.</summary>
    public static string OnboardingQuickPrompt2 = "Git durumunu kontrol et ve kaydedilmemiş değişiklikleri incele";
    /// <summary>Third localized quick-start prompt chip shown on onboarding.</summary>
    public static string OnboardingQuickPrompt3 = "Derlemeyi çalıştır ve uyarı veya hataları düzelt";

    // Provider selector.
    /// <summary>Label for the LLM provider selector.</summary>
    public static string ProviderLabel = "Sağlayıcı";
    /// <summary>Display name for the AI Studio WebView2 provider.</summary>
    public static string ProviderAiStudioWeb = "AI Studio Web";
    /// <summary>Display name for the Gemini REST API provider.</summary>
    public static string ProviderGeminiApi = "Gemini API";
    /// <summary>Display name for the local llama.cpp server provider.</summary>
    public static string ProviderLlamaCpp = "Yerel (llama.cpp)";
    /// <summary>Label for the model selector dropdown.</summary>
    public static string ModelLabel = "Model";
    /// <summary>Label for the reasoning effort selector.</summary>
    public static string ThinkingLevelLabel = "Düşünme Düzeyi";
    /// <summary>Label for thinking effort Off.</summary>
    public static string ThinkingOff = "Kapalı";
    /// <summary>Label for thinking effort Low.</summary>
    public static string ThinkingLow = "Düşük";
    /// <summary>Label for thinking effort Medium.</summary>
    public static string ThinkingMedium = "Orta";
    /// <summary>Label for thinking effort High.</summary>
    public static string ThinkingHigh = "Yüksek";
    /// <summary>Label for thinking effort XHigh.</summary>
    public static string ThinkingXHigh = "Çok Yüksek";
    /// <summary>Button opening or focusing the isolated AI Studio WebView2 window.</summary>
    public static string ProviderOpenAiStudio = "AI Studio Penceresi";
    /// <summary>Badge showing vision support.</summary>
    public static string ProviderVisionSupported = "Görsel destekli";
    /// <summary>Badge showing no vision support.</summary>
    public static string ProviderVisionUnsupported = "Yalnız metin";
    /// <summary>Placeholder shown when no models are discovered yet.</summary>
    public static string ProviderNoModels = "Model bulunamadı";

    // Composer.
    /// <summary>Placeholder inside the multiline message composer.</summary>
    public static string ComposerPlaceholder = "Bir görev veya soru yazın... (Gönder: Enter, Yeni satır: Shift+Enter)";
    /// <summary>Send button label.</summary>
    public static string ComposerSend = "Gönder";
    /// <summary>Stop generation button label.</summary>
    public static string ComposerStop = "Durdur";
    /// <summary>Attach files button tooltip.</summary>
    public static string ComposerAttachFile = "Dosya ekle";
    /// <summary>Paste clipboard image button tooltip.</summary>
    public static string ComposerPasteImage = "Panodan görsel yapıştır";
    /// <summary>Capture screen screenshot button tooltip.</summary>
    public static string ComposerCaptureScreen = "Ekran görüntüsü ekle";
    /// <summary>Overlay text displayed while dragging files over the composer.</summary>
    public static string ComposerDropOverlay = "Dosyaları eklemek için bırakın";
    /// <summary>Shortcut hint displayed under the composer.</summary>
    public static string ComposerShortcutHint = "Enter: Gönder · Shift+Enter: Yeni satır";
    /// <summary>Banner warning when composing in ephemeral RAM mode.</summary>
    public static string ComposerEphemeralNotice = "Geçici oturum: Ekler ve kayıtlar diske yazılmaz.";
    /// <summary>Error shown when sending without an active session.</summary>
    public static string ComposerNoActiveSession = "Önce bir oturum seçin veya oluşturun.";
    /// <summary>Error shown when pasting finds no image on the clipboard.</summary>
    public static string ComposerNoClipboardImage = "Panoda görsel bulunamadı.";
    /// <summary>Error shown when screen capture fails.</summary>
    public static string ComposerScreenCaptureFailed = "Ekran görüntüsü alınamadı.";
    /// <summary>Warning when attaching an image to a text-only model.</summary>
    public static string ComposerVisionWarning = "Seçili model görsel girişini desteklemiyor.";
    /// <summary>Error shown when an attachment cannot be loaded.</summary>
    public static string ComposerAttachmentFailed = "Dosya eklenemedi: {0}";

    // Attachment.
    /// <summary>Section header for queued message attachments.</summary>
    public static string AttachmentTitle = "Ekler";
    /// <summary>Formatted attachment count label.</summary>
    public static string AttachmentCount = "{0} ek";
    /// <summary>Tooltip for removing an attachment chip.</summary>
    public static string AttachmentRemove = "Eki kaldır";
    /// <summary>Tooltip or badge for an image attachment.</summary>
    public static string AttachmentKindImage = "Görsel";
    /// <summary>Tooltip or badge for a text/code attachment.</summary>
    public static string AttachmentKindFile = "Dosya";
    /// <summary>Tooltip indicating an attachment lives strictly in RAM.</summary>
    public static string AttachmentEphemeralBadge = "RAM eki";

    // Message card.
    /// <summary>Speaker label for system messages.</summary>
    public static string RoleSystem = "Sistem";
    /// <summary>Speaker label for user messages.</summary>
    public static string RoleUser = "Kullanıcı";
    /// <summary>Speaker label for assistant messages.</summary>
    public static string RoleAssistant = "Asistan";
    /// <summary>Speaker label for tool messages.</summary>
    public static string RoleTool = "Araç";
    /// <summary>Status label shown while streaming response deltas.</summary>
    public static string MessageStreaming = "Yanıt yazılıyor...";
    /// <summary>Button copying message text to clipboard.</summary>
    public static string MessageCopy = "Metni kopyala";
    /// <summary>Button regenerating or retrying the turn.</summary>
    public static string MessageRegenerate = "Yeniden üret";
    /// <summary>Formatted token usage metadata below a message.</summary>
    public static string MessageUsageFormat = "Giriş: {0} · Çıkış: {1} token";
    /// <summary>Button jumping back to the bottom of the transcript.</summary>
    public static string TranscriptScrollToBottom = "En alta git";
    /// <summary>Empty state message inside an empty chat session.</summary>
    public static string TranscriptEmptyHint = "Mesaj yazarak veya dosya bırakarak konuşmayı başlatın.";
    /// <summary>Badge noting that context compaction occurred.</summary>
    public static string TranscriptCompactedBadge = "Bağlam sıkıştırıldı";
    /// <summary>Action triggering manual context compaction.</summary>
    public static string TranscriptCompactButton = "Bağlamı sıkıştır";

    // Thinking block.
    /// <summary>Header label for collapsible model reasoning traces.</summary>
    public static string ThinkingBlockTitle = "Düşünme Süreci";
    /// <summary>Header label while model reasoning is actively streaming.</summary>
    public static string ThinkingBlockStreaming = "Düşünülüyor...";
    /// <summary>Button expanding reasoning text.</summary>
    public static string ThinkingShow = "Düşünmeyi göster";
    /// <summary>Button hiding reasoning text.</summary>
    public static string ThinkingHide = "Düşünmeyi gizle";
    /// <summary>Empty state notice when reasoning text is empty.</summary>
    public static string ThinkingEmpty = "Düşünme çıktısı yok.";

    // Tool card.
    /// <summary>Tool status awaiting user confirmation.</summary>
    public static string ToolStatusPendingApproval = "Onay bekleniyor";
    /// <summary>Tool status currently executing.</summary>
    public static string ToolStatusRunning = "Çalışıyor";
    /// <summary>Tool status completed without error.</summary>
    public static string ToolStatusSucceeded = "Tamamlandı";
    /// <summary>Tool status ended with error.</summary>
    public static string ToolStatusFailed = "Hata";
    /// <summary>Tool status rejected by user.</summary>
    public static string ToolStatusDenied = "Reddedildi";
    /// <summary>Tool status canceled.</summary>
    public static string ToolStatusCanceled = "İptal edildi";
    /// <summary>Tool status restored from checkpoint.</summary>
    public static string ToolStatusReverted = "Geri alındı";
    /// <summary>Button approving a pending tool execution.</summary>
    public static string ToolApprove = "Onayla";
    /// <summary>Button approving and remembering automatic execution for a tool.</summary>
    public static string ToolApproveAlways = "Her zaman onayla";
    /// <summary>Button denying a pending tool execution.</summary>
    public static string ToolDeny = "Reddet";
    /// <summary>Button reverting a file mutation using its checkpoint.</summary>
    public static string ToolRevert = "Değişikliği geri al";
    /// <summary>Label for tool input arguments section.</summary>
    public static string ToolArgumentsLabel = "Parametreler";
    /// <summary>Label for tool output section.</summary>
    public static string ToolOutputLabel = "Çıktı";
    /// <summary>Button copying tool output text.</summary>
    public static string ToolCopyOutput = "Çıktıyı kopyala";
    /// <summary>Badge noting that tool output was truncated.</summary>
    public static string ToolOutputTruncated = "Çıktı kısaltıldı";
    /// <summary>Formatted duration label in milliseconds.</summary>
    public static string ToolDurationMs = "{0} ms";
    /// <summary>Banner shown when a tool change is reverted.</summary>
    public static string ToolRevertedNotice = "Dosya kontrol noktasından geri yüklendi.";

    // Diff viewer.
    /// <summary>Section header for unified diff previews.</summary>
    public static string DiffTitle = "Dosya Farkı";
    /// <summary>Formatted count of added lines.</summary>
    public static string DiffAddedCount = "+{0} eklendi";
    /// <summary>Formatted count of removed lines.</summary>
    public static string DiffRemovedCount = "-{0} silindi";
    /// <summary>Empty state message when diff has no changes.</summary>
    public static string DiffNoChanges = "Değişiklik yok.";
    /// <summary>Button copying raw unified diff text.</summary>
    public static string DiffCopy = "Farkı kopyala";
    /// <summary>Label shown when diff preview is skipped for binary files.</summary>
    public static string DiffBinarySkipped = "İkili dosya için metin farkı gösterilmiyor.";

    // Rules and skills modal.
    /// <summary>Title of the rules, skills, and system prompt modal.</summary>
    public static string RulesAndSkillsTitle = "Kurallar, Beceriler ve Sistem İstemi";
    /// <summary>Sub-tab title for multiple AGENTS.md rule files.</summary>
    public static string TabMultiAgentsMd = "AGENTS.md Kuralları";
    /// <summary>Sub-tab title for the skill catalog.</summary>
    public static string TabSkillCatalog = "Beceri Kataloğu";
    /// <summary>Sub-tab title for the compiled system prompt preview.</summary>
    public static string TabSystemPromptPreview = "Sistem İstemi Önizleme";

    // Multi AGENTS.md tab.
    /// <summary>Badge showing the number of active AGENTS.md rule files.</summary>
    public static string AgentsMdActiveBadge = "{0} AGENTS.md aktif";
    /// <summary>Badge shown when no AGENTS.md rule files are active.</summary>
    public static string AgentsMdNoneBadge = "AGENTS.md yok";
    /// <summary>Toggle label for automatic discovery of workspace AGENTS.md files.</summary>
    public static string AgentsMdAutoLoadLabel = "Çalışma klasöründeki AGENTS.md dosyalarını otomatik yükle";
    /// <summary>Toggle description for automatic AGENTS.md discovery.</summary>
    public static string AgentsMdAutoLoadDesc = "Aktif çalışma dizininden yukarı doğru bulunan AGENTS.md dosyalarını sistem istemine ekler.";
    /// <summary>Button adding an external rule file manually.</summary>
    public static string AgentsMdAddFile = "Kural Dosyası Ekle";
    /// <summary>Empty state message when no rule files are loaded.</summary>
    public static string AgentsMdEmpty = "Etkin veya kayıtlı AGENTS.md dosyası bulunamadı.";
    /// <summary>Source badge for auto-discovered workspace rules.</summary>
    public static string AgentsMdSourceWorkspace = "Çalışma Alanı";
    /// <summary>Source badge for manually added rule files.</summary>
    public static string AgentsMdSourceManual = "Manuel";
    /// <summary>Warning badge when a configured rule file is missing on disk.</summary>
    public static string AgentsMdFileMissing = "Dosya bulunamadı";
    /// <summary>Helper line explaining load order priority.</summary>
    public static string AgentsMdOrderHint = "Dosyalar listelendikleri sırayla sistem istemine eklenir.";

    // Skill catalog tab.
    /// <summary>Badge showing the number of excluded skills.</summary>
    public static string SkillsExcludedCount = "{0} dışlandı";
    /// <summary>Badge showing the number of active skills.</summary>
    public static string SkillsActiveCount = "{0} beceri aktif";
    /// <summary>Button adding a directory to scan for skills.</summary>
    public static string SkillsAddDirectory = "Beceri Klasörü Ekle";
    /// <summary>Button adding an individual SKILL.md file.</summary>
    public static string SkillsAddFile = "Beceri Dosyası Ekle";
    /// <summary>Label for configured skill directories section.</summary>
    public static string SkillsDirectoriesHeading = "Taranan Klasörler";
    /// <summary>Label for direct skill file registrations.</summary>
    public static string SkillsDirectFilesHeading = "Doğrudan Eklenen Dosyalar";
    /// <summary>Placeholder for searching the skill catalog.</summary>
    public static string SkillsSearchPlaceholder = "Beceri ara...";
    /// <summary>Empty state message when no skills are discovered.</summary>
    public static string SkillsEmpty = "Katalogda eşleşen beceri bulunamadı.";
    /// <summary>Button excluding a skill from prompt injection.</summary>
    public static string SkillsExclude = "Dışla";
    /// <summary>Button re-including a previously excluded skill.</summary>
    public static string SkillsInclude = "Dahil et";
    /// <summary>Badge indicating a skill is excluded.</summary>
    public static string SkillsExcludedBadge = "Dışlandı";
    /// <summary>Warning badge when a skill directory does not exist.</summary>
    public static string SkillsDirectoryMissing = "Klasör bulunamadı";

    // System prompt preview tab.
    /// <summary>Heading of the assembled system prompt preview.</summary>
    public static string PromptPreviewTitle = "Derlenmiş Sistem İstemi";
    /// <summary>Toggle label for showing token estimates in the preview.</summary>
    public static string PromptPreviewShowTokens = "Tahmini token sayısını göster";
    /// <summary>Formatted summary line for prompt size and tokens.</summary>
    public static string PromptPreviewSummary = "Toplam: {0} token · {1} karakter";
    /// <summary>Button copying the full system prompt text.</summary>
    public static string PromptPreviewCopy = "İstemi kopyala";
    /// <summary>Empty state message when no system prompt content is active.</summary>
    public static string PromptPreviewEmpty = "Önizlenecek sistem istemi içeriği yok.";

    // Settings modal.
    /// <summary>Title of the settings modal.</summary>
    public static string SettingsTitle = "Ayarlar";
    /// <summary>Sub-tab for cloud and browser LLM providers.</summary>
    public static string TabSettingsProviders = "Sağlayıcılar";
    /// <summary>Sub-tab for local llama.cpp and GGUF configuration.</summary>
    public static string TabSettingsLocalGguf = "Yerel GGUF";
    /// <summary>Sub-tab for privacy, compaction, and vault encryption.</summary>
    public static string TabSettingsPrivacyVault = "Gizlilik ve Kasa";
    /// <summary>Sub-tab for theme, language, and frameless window options.</summary>
    public static string TabSettingsAppearanceWindow = "Görünüm ve Pencere";
    /// <summary>Confirmation prompt button resetting settings to defaults.</summary>
    public static string SettingsResetDefaults = "Varsayılanlara dön";

    // Providers settings tab.
    /// <summary>Section title for AI Studio WebView2 settings.</summary>
    public static string SettingsAiStudioSection = "AI Studio WebView2";
    /// <summary>Label for the browser identity profile dropdown.</summary>
    public static string SettingsBrowserIdentity = "Tarayıcı Kimliği";
    /// <summary>Toggle label for InPrivate WebView2 mode.</summary>
    public static string SettingsAiStudioInPrivate = "Gizli (InPrivate) Profil";
    /// <summary>Toggle description for InPrivate mode.</summary>
    public static string SettingsAiStudioInPrivateDesc = "AI Studio oturumunu kalıcı çerez kaydetmeden açar.";
    /// <summary>Toggle label for showing the AI Studio window automatically.</summary>
    public static string SettingsAiStudioShowWindow = "Başlangıçta pencereyi göster";
    /// <summary>Toggle description for showing the AI Studio window automatically.</summary>
    public static string SettingsAiStudioShowWindowDesc = "Otomasyon penceresini varsayılan olarak görünür başlatır.";
    /// <summary>Section title for Gemini API settings.</summary>
    public static string SettingsGeminiApiSection = "Gemini REST API";
    /// <summary>Label for the Gemini API key input.</summary>
    public static string SettingsGeminiApiKey = "API Anahtarı";
    /// <summary>Placeholder for the Gemini API key input.</summary>
    public static string SettingsGeminiApiKeyPlaceholder = "Yeni API anahtarı girin...";
    /// <summary>Status text confirming an encrypted API key is saved.</summary>
    public static string SettingsGeminiApiKeySaved = "Anahtar DPAPI ile şifreli olarak kayıtlı.";
    /// <summary>Status text indicating no API key is saved.</summary>
    public static string SettingsGeminiApiKeyMissing = "Kayıtlı API anahtarı yok.";
    /// <summary>Label for optional custom Gemini API base URL.</summary>
    public static string SettingsGeminiBaseUrl = "Özel API Temel Adresi";
    /// <summary>Label for sampling temperature input.</summary>
    public static string SettingsTemperature = "Sıcaklık (Temperature)";
    /// <summary>Label for max output token limit.</summary>
    public static string SettingsMaxOutputTokens = "Maksimum Çıktı Token";
    /// <summary>Label for user-defined extra system prompt instructions.</summary>
    public static string SettingsCustomSystemPrompt = "Özel Sistem Talimatı";
    /// <summary>Placeholder for custom system prompt textarea.</summary>
    public static string SettingsCustomSystemPromptPlaceholder = "Her oturuma eklenecek ek talimatlar...";

    // Local GGUF settings tab.
    /// <summary>Label for the llama-server executable path.</summary>
    public static string SettingsLlamaExecutable = "llama-server.exe Yolu";
    /// <summary>Label for the local llama-server HTTP port.</summary>
    public static string SettingsLlamaPort = "Sunucu Portu";
    /// <summary>Label for the scanned GGUF models folder.</summary>
    public static string SettingsGgufDirectory = "GGUF Modeller Klasörü";
    /// <summary>Label for directly registered GGUF file paths.</summary>
    public static string SettingsGgufDirectFiles = "Doğrudan GGUF Dosyaları";
    /// <summary>Button adding an individual GGUF file.</summary>
    public static string SettingsGgufAddFile = "GGUF Dosyası Ekle";
    /// <summary>Label for optional multimodal projector mmproj path.</summary>
    public static string SettingsLlamaMmproj = "Görsel Projektör (mmproj)";
    /// <summary>Label for context window length.</summary>
    public static string SettingsLlamaContextLength = "Bağlam Uzunluğu (Context)";
    /// <summary>Label for GPU offload layer count.</summary>
    public static string SettingsLlamaGpuLayers = "GPU Katman Sayısı";
    /// <summary>Label for KV cache reuse token threshold.</summary>
    public static string SettingsLlamaCacheReuse = "KV Önbellek Yeniden Kullanım Token";
    /// <summary>Button starting the local llama-server process.</summary>
    public static string SettingsLlamaStartServer = "Sunucuyu Başlat";
    /// <summary>Button stopping the local llama-server process.</summary>
    public static string SettingsLlamaStopServer = "Sunucuyu Durdur";
    /// <summary>Status badge when llama-server is running.</summary>
    public static string SettingsLlamaRunning = "Çalışıyor";
    /// <summary>Status badge when llama-server is stopped.</summary>
    public static string SettingsLlamaStopped = "Durduruldu";
    /// <summary>Empty state message when no GGUF files are discovered.</summary>
    public static string SettingsGgufEmpty = "Henüz GGUF model dosyası bulunamadı.";

    // Privacy and vault tab.
    /// <summary>Label for session encryption mode selector.</summary>
    public static string SettingsEncryptionMode = "Oturum Şifreleme Modu";
    /// <summary>Option label for Windows DPAPI encryption mode.</summary>
    public static string EncryptionModeDpapi = "Windows DPAPI (Otomatik)";
    /// <summary>Option label for user-password AES-GCM vault mode.</summary>
    public static string EncryptionModePassword = "Kullanıcı Şifresi (AES-GCM)";
    /// <summary>Button opening the password vault modal.</summary>
    public static string SettingsOpenVaultModal = "Şifre Kasasını Yönet";
    /// <summary>Label for maximum context token budget.</summary>
    public static string SettingsMaxContextTokens = "Maksimum Bağlam Token";
    /// <summary>Label for automatic compaction trigger ratio.</summary>
    public static string SettingsCompactionRatio = "Otomatik Sıkıştırma Eşiği (0-1)";
    /// <summary>Help note explaining zero-disk-trace ephemeral sessions.</summary>
    public static string SettingsEphemeralNote = "Gizli (RAM) oturumlar diske sohbet, ek, araç çıktısı veya kontrol noktası yazmaz.";

    // Appearance and window tab.
    /// <summary>Label for theme selector.</summary>
    public static string SettingsTheme = "Tema";
    /// <summary>Display name for the dark StudioObsidian theme.</summary>
    public static string ThemeStudioObsidian = "Studio Obsidian (Koyu)";
    /// <summary>Display name for the light StudioAlabaster theme.</summary>
    public static string ThemeStudioAlabaster = "Studio Alabaster (Açık)";
    /// <summary>Label for frameless pixel hit-test minimum alpha threshold.</summary>
    public static string SettingsMinimumAlpha = "Tıklanabilir Minimum Alfa (0-255)";
    /// <summary>Description explaining why interactive surfaces stay opaque.</summary>
    public static string SettingsMinimumAlphaDesc = "255 değerinde yalnızca tam opak pikseller tıklama alır; şeffaf alanlar arkaya geçer.";
    /// <summary>Label for the default workspace directory setting.</summary>
    public static string SettingsDefaultWorkingDir = "Varsayılan Çalışma Dizini";
    /// <summary>Toggle label for diagnostic logging.</summary>
    public static string SettingsEnableLogging = "Tanılama Günlüğünü Etkinleştir";
    /// <summary>Button clearing saved main window bounds.</summary>
    public static string SettingsResetWindowBounds = "Pencere Konumunu Sıfırla";

    // Tool manager modal.
    /// <summary>Title of the tool permissions manager modal.</summary>
    public static string ToolManagerTitle = "Araç Yöneticisi";
    /// <summary>Toggle label for global automatic tool execution.</summary>
    public static string ToolManagerAutoExecute = "Kısıtsız araçları otomatik çalıştır";
    /// <summary>Toggle description for automatic tool execution.</summary>
    public static string ToolManagerAutoExecuteDesc = "Kapalıyken tüm araç çağrıları çalıştırmadan önce kullanıcı onayı ister.";
    /// <summary>Placeholder for searching tools by name.</summary>
    public static string ToolManagerSearchPlaceholder = "Araç ara...";
    /// <summary>Permission policy option allowing automatic execution.</summary>
    public static string ToolPolicyAllow = "Otomatik";
    /// <summary>Permission policy option requiring confirmation before execution.</summary>
    public static string ToolPolicyConfirm = "Sor";
    /// <summary>Permission policy option disabling the tool.</summary>
    public static string ToolPolicyDisable = "Devre dışı";
    /// <summary>Empty state message when search finds no tools.</summary>
    public static string ToolManagerEmpty = "Eşleşen araç bulunamadı.";
    /// <summary>Button restoring default permissions for all tools.</summary>
    public static string ToolManagerResetPolicies = "İzinleri sıfırla";

    // Process monitor modal.
    /// <summary>Title of the tracked child process monitor modal.</summary>
    public static string ProcessMonitorTitle = "Süreç İzleyici";
    /// <summary>Display label for a persistent pwsh process.</summary>
    public static string ProcessKindPwsh = "Kalıcı pwsh";
    /// <summary>Display label for a local llama-server process.</summary>
    public static string ProcessKindLlamaServer = "llama-server";
    /// <summary>Display label for a tool child process.</summary>
    public static string ProcessKindChild = "Alt Komut";
    /// <summary>Column label for operating system PID.</summary>
    public static string ProcessColumnPid = "PID";
    /// <summary>Column label for process type.</summary>
    public static string ProcessColumnKind = "Tür";
    /// <summary>Column label for process status.</summary>
    public static string ProcessColumnStatus = "Durum";
    /// <summary>Button terminating a tracked process.</summary>
    public static string ProcessTerminate = "Sonlandır";
    /// <summary>Empty state message when no child processes are active.</summary>
    public static string ProcessMonitorEmpty = "İzlenen aktif alt süreç yok.";
    /// <summary>Badge noting that processes are bound to a Windows Job Object.</summary>
    public static string ProcessJobBoundBadge = "Windows Job ile korumalı";

    // Password vault modal.
    /// <summary>Title of the password vault modal.</summary>
    public static string VaultModalTitle = "Şifre Kasası";
    /// <summary>Description shown when unlocking an existing vault.</summary>
    public static string VaultUnlockDescription = "Şifreli oturumlara erişmek için kasa parolanızı girin.";
    /// <summary>Description shown when configuring password encryption.</summary>
    public static string VaultSetupDescription = "Oturumlarınızı AES-GCM ile şifrelemek için güçlü bir kasa parolası belirleyin.";
    /// <summary>Label for password input.</summary>
    public static string VaultPasswordLabel = "Parola";
    /// <summary>Placeholder for password input.</summary>
    public static string VaultPasswordPlaceholder = "Kasa parolası...";
    /// <summary>Label for password confirmation input.</summary>
    public static string VaultConfirmPasswordLabel = "Parola (Tekrar)";
    /// <summary>Placeholder for password confirmation input.</summary>
    public static string VaultConfirmPasswordPlaceholder = "Parolayı tekrar girin...";
    /// <summary>Button unlocking the vault.</summary>
    public static string VaultUnlockButton = "Kilidi Aç";
    /// <summary>Button locking the vault and clearing RAM keys.</summary>
    public static string VaultLockButton = "Kasayı Kilitle";
    /// <summary>Button setting or replacing the vault password.</summary>
    public static string VaultSavePasswordButton = "Parolayı Ayarla";
    /// <summary>Error shown when password field is empty.</summary>
    public static string VaultPasswordEmpty = "Parola boş olamaz.";
    /// <summary>Error shown when confirmation password differs.</summary>
    public static string VaultPasswordMismatch = "Parolalar birbiriyle eşleşmiyor.";
    /// <summary>Error shown when entered password fails decryption.</summary>
    public static string VaultInvalidPassword = "Parola yanlış veya kasa açılamadı.";
    /// <summary>Confirmation shown after unlocking the vault.</summary>
    public static string VaultUnlockedNotice = "Şifre kasası açıldı.";
    /// <summary>Confirmation shown after locking the vault.</summary>
    public static string VaultLockedNotice = "Şifre kasası kilitlendi.";
    /// <summary>Helper note shown while using automatic Windows DPAPI mode.</summary>
    public static string VaultDpapiNote = "Şu anda Windows DPAPI modu etkin. Kullanıcı şifresi moduna Gizlilik ve Kasa sekmesinden geçebilirsiniz.";

    // Provider and runtime errors.
    /// <summary>Error message for unauthenticated provider sessions.</summary>
    public static string ErrorNotAuthenticated = "Sağlayıcı oturumu açık değil. Lütfen giriş yapın.";
    /// <summary>Error message for missing Gemini API key.</summary>
    public static string ErrorMissingApiKey = "Gemini API anahtarı yapılandırılmamış.";
    /// <summary>Error message when local llama-server is not running.</summary>
    public static string ErrorServerNotRunning = "Yerel llama-server çalışmıyor veya ulaşılamıyor.";
    /// <summary>Error message when provider throttles requests.</summary>
    public static string ErrorRateLimited = "İstek sınırı aşıldı. Kısa bir süre sonra yeniden deneyin.";
    /// <summary>Error message when uploading attachments fails.</summary>
    public static string ErrorAttachmentUpload = "Ekler sağlayıcıya yüklenemedi.";
    /// <summary>Error message when model lacks image input support.</summary>
    public static string ErrorVisionNotSupported = "Seçili model görselleri desteklemiyor.";
    /// <summary>Error message for network transport failures.</summary>
    public static string ErrorNetwork = "Ağ bağlantısı hatası oluştu.";
    /// <summary>Error message for unexpected protocol or DOM responses.</summary>
    public static string ErrorProtocol = "Beklenmeyen sağlayıcı yanıtı alındı.";
    /// <summary>Error message when a request times out.</summary>
    public static string ErrorTimeout = "İstek zaman aşımına uğradı.";
    /// <summary>Error message when an action fails with details.</summary>
    public static string ErrorUnexpected = "Beklenmeyen hata: {0}";
    /// <summary>Error message when a selected directory does not exist.</summary>
    public static string ErrorDirectoryNotFound = "Seçilen klasör bulunamadı.";
    /// <summary>Error message when opening a session fails.</summary>
    public static string ErrorSessionOpen = "Oturum açılamadı. Şifreliyse kasayı açın.";

    // Shared modal helper labels.
    /// <summary>Generic filter label matching all categories.</summary>
    public static string LabelAll = "Tümü";
    /// <summary>Generic name input label.</summary>
    public static string LabelName = "Ad";
    /// <summary>Generic description input label.</summary>
    public static string LabelDescription = "Açıklama";
    /// <summary>Generic content input label.</summary>
    public static string LabelContent = "İçerik";
    /// <summary>Formatted action label for showing a target element.</summary>
    public static string LabelShowTarget = "{0} Göster";
    /// <summary>Formatted action label for hiding a target element.</summary>
    public static string LabelHideTarget = "{0} Gizle";

    // Skill catalog quick-create and actions.
    /// <summary>Toggle button label for quick-creating a SKILL.md entry.</summary>
    public static string SkillsQuickCreateButton = "+ Hızlı SKILL.md";
    /// <summary>Section title for the quick SKILL.md creation form.</summary>
    public static string SkillsQuickCreateTitle = "Yeni Hızlı SKILL.md";
    /// <summary>Placeholder for the quick skill description field.</summary>
    public static string SkillsQuickCreateDescPlaceholder = "Bu becerinin ne zaman ve nasıl kullanılacağı";
    /// <summary>Placeholder for the quick skill markdown body field.</summary>
    public static string SkillsQuickCreateContentPlaceholder = "Markdown talimatları...";
    /// <summary>Button excluding every skill in a directory.</summary>
    public static string SkillsExcludeAll = "Tümünü Dışla";
    /// <summary>Button enabling every skill in a directory.</summary>
    public static string SkillsEnableAll = "Tümünü Etkinleştir";
    /// <summary>Status confirmation after adding a skill directory.</summary>
    public static string SkillsAddedDirectory = "Klasör eklendi: {0}";
    /// <summary>Status confirmation after adding direct skill files.</summary>
    public static string SkillsAddedFiles = "{0} beceri dosyası eklendi.";
    /// <summary>Validation error when quick skill name is blank.</summary>
    public static string SkillsNameRequired = "Beceri adı boş olamaz.";
    /// <summary>Status confirmation after creating a quick skill.</summary>
    public static string SkillsCreatedNotice = "Beceri oluşturuldu: {0}";

    // System prompt preview table columns.
    /// <summary>Column header for section name in system prompt preview.</summary>
    public static string PromptPreviewColSection = "Bölüm";
    /// <summary>Column header for character count in system prompt preview.</summary>
    public static string PromptPreviewColChars = "Karakter";
    /// <summary>Column header for token count in system prompt preview.</summary>
    public static string PromptPreviewColTokens = "Token";

    // Provider and local GGUF helper labels.
    /// <summary>Button testing connectivity to the Gemini API endpoint.</summary>
    public static string SettingsTestConnection = "Bağlantıyı Sına";
    /// <summary>Placeholder for optional mmproj file selection.</summary>
    public static string SettingsLlamaMmprojPlaceholder = "Eşleşen *mmproj*.gguf dosyasını otomatik bul";
    /// <summary>Hint explaining automatic sibling mmproj detection.</summary>
    public static string SettingsLlamaMmprojHint = "Modelin yanındaki *mmproj*.gguf görsel projektörlerini otomatik bulmak için boş bırakın.";
    /// <summary>Heading for the llama-server /props capability status card.</summary>
    public static string SettingsLlamaPropsStatus = "/props Durumu";
    /// <summary>Capability label for context size.</summary>
    public static string SettingsLlamaCapContext = "Bağlam";
    /// <summary>Capability label for concurrent slots.</summary>
    public static string SettingsLlamaCapSlots = "Yuvalar";
    /// <summary>Capability label for vision support.</summary>
    public static string SettingsLlamaCapVision = "Görsel";
    /// <summary>Capability label for tool calling support.</summary>
    public static string SettingsLlamaCapTools = "Araçlar";
    /// <summary>Capability label for chat template format.</summary>
    public static string SettingsLlamaCapChatFormat = "Sohbet Biçimi";

    // Tool manager, process monitor, and vault helper labels.
    /// <summary>Badge marking a tool that mutates files or system state.</summary>
    public static string ToolMutatesBadge = "Değiştirir";
    /// <summary>Formatted tool parameter count label.</summary>
    public static string ToolParamsCount = "{0} parametre";
    /// <summary>Column header for command preview and session id.</summary>
    public static string ProcessColumnCommandSession = "Komut / Oturum";
    /// <summary>Status confirmation after terminating a tracked process.</summary>
    public static string ProcessTerminatedNotice = "PID {0} sonlandırıldı.";
    /// <summary>Status error when terminating a tracked process fails.</summary>
    public static string ProcessTerminateFailed = "PID {0} sonlandırılamadı.";
    /// <summary>Status confirmation after migrating session encryption mode.</summary>
    public static string VaultMigratedNotice = "{0} oturum {1} moduna taşındı.";

    // Modal validation errors.
    /// <summary>Validation error for hit-test minimum alpha range.</summary>
    public static string ValidationAlphaRange = "Tıklanabilir minimum alfa değeri 0 ile 255 arasında olmalıdır.";
    /// <summary>Validation error for llama-server port range.</summary>
    public static string ValidationPortRange = "Port 1024 ile 65535 arasında olmalıdır.";
    /// <summary>Validation error for llama-server minimum context size.</summary>
    public static string ValidationContextMin = "Bağlam uzunluğu en az 512 olmalıdır.";
    /// <summary>Validation error for negative KV cache reuse token threshold.</summary>
    public static string ValidationCacheReuseMin = "Önbellek yeniden kullanım token sayısı 0 veya daha büyük olmalıdır.";
    /// <summary>Validation error for sampling temperature range.</summary>
    public static string ValidationTemperatureRange = "Sıcaklık değeri 0.0 ile 2.0 arasında olmalıdır.";
    /// <summary>Validation error for non-positive max output tokens.</summary>
    public static string ValidationMaxOutputTokensPositive = "Maksimum çıktı token sayısı pozitif bir tam sayı olmalıdır.";
    /// <summary>Validation error for minimum max context token budget.</summary>
    public static string ValidationMaxContextMin = "Maksimum bağlam token sayısı en az 1024 olmalıdır.";
    /// <summary>Validation error for compaction trigger ratio range.</summary>
    public static string ValidationCompactionRatioRange = "Sıkıştırma tetikleme eşiği 0.01 ile 1.0 arasında olmalıdır.";
    /// <summary>Neutral badge shown when the built-in UserData Skills folder has not been created yet.</summary>
    public static string SkillsBuiltInEmpty = "Yerleşik klasör (boş)";
    /// <summary>Button label restarting an already running local llama-server instance.</summary>
    public static string SettingsLlamaRestartServer = "Yeniden Başlat";
    /// <summary>Short onboarding status shown when AI Studio Web requires user sign-in.</summary>
    public static string OnboardingSignInRequired = "Oturum gerekli";

    // Header command palette and prompt library buttons.
    /// <summary>Tooltip and accessible label for the Command Palette &amp; Session Inspector button.</summary>
    public static string HeaderCommandPalette = "Komut Paleti ve Oturum İnceleyici";
    /// <summary>Tooltip and accessible label for the Prompt Templates Library button.</summary>
    public static string HeaderPromptLibrary = "İstem Şablonları Kütüphanesi";

    // Session sidebar filters, sorting, bulk actions, and row controls.
    /// <summary>Sidebar filter tab showing active non-archived sessions.</summary>
    public static string SidebarFilterActive = "Aktif";
    /// <summary>Sidebar filter tab showing pinned or favorited sessions.</summary>
    public static string SidebarFilterPinnedFav = "Sabit/Fav";
    /// <summary>Sidebar filter tab showing archived sessions.</summary>
    public static string SidebarFilterArchived = "Arşiv";
    /// <summary>Sidebar filter tab showing RAM-only ephemeral sessions.</summary>
    public static string SidebarFilterEphemeral = "RAM";
    /// <summary>Sidebar filter tab showing all sessions.</summary>
    public static string SidebarFilterAll = "Tümü";
    /// <summary>Sort option ordering sessions by most recently updated first.</summary>
    public static string SidebarSortUpdatedDesc = "Son Güncellenen";
    /// <summary>Sort option ordering sessions by most recently created first.</summary>
    public static string SidebarSortCreatedDesc = "Yeni Oluşturulan";
    /// <summary>Sort option ordering sessions alphabetically by title.</summary>
    public static string SidebarSortTitleAsc = "Başlık (A-Z)";
    /// <summary>Sort option ordering sessions by message count descending.</summary>
    public static string SidebarSortMessageCountDesc = "Mesaj Sayısı";
    /// <summary>Sort option ordering sessions by total token count descending.</summary>
    public static string SidebarSortTokensDesc = "Token Sayısı";
    /// <summary>Toggle button tooltip filtering sidebar sessions to the active workspace folder.</summary>
    public static string SidebarFilterCurrentWorkspace = "Yalnızca mevcut çalışma alanı";
    /// <summary>Sidebar bulk button importing a JSON or Markdown transcript.</summary>
    public static string SidebarImportSession = "İçe Aktar";
    /// <summary>Sidebar bulk button deleting unlocked empty sessions.</summary>
    public static string SidebarCleanEmpty = "Boşları Temizle";
    /// <summary>Sidebar bulk button deleting unlocked archived sessions.</summary>
    public static string SidebarPurgeArchive = "Arşivi Temizle";
    /// <summary>Row button tooltip toggling session pin state.</summary>
    public static string SidebarPinTooltip = "Sabitle / Kaldır";
    /// <summary>Row button tooltip toggling session favorite state.</summary>
    public static string SidebarFavoriteTooltip = "Favori / Kaldır";
    /// <summary>Row button tooltip forking or duplicating a session.</summary>
    public static string SidebarForkTooltip = "Çatalla / Kopyala";
    /// <summary>Row button tooltip archiving or restoring a session.</summary>
    public static string SidebarArchiveTooltip = "Arşivle / Çıkar";
    /// <summary>Row button tooltip renaming a session.</summary>
    public static string SidebarRenameTooltip = "Yeniden Adlandır";
    /// <summary>Row button tooltip deleting a session.</summary>
    public static string SidebarDeleteTooltip = "Oturumu Sil";
    /// <summary>Inline confirmation button label confirming session deletion.</summary>
    public static string SidebarConfirmDelete = "Sil";
    /// <summary>Tooltip indicating a session was forked from a parent session.</summary>
    public static string SidebarForkedIndicator = "Çatallanmış oturum";
    /// <summary>Tooltip indicating a session is locked as read-only.</summary>
    public static string SidebarReadOnlyIndicator = "Salt okunur oturum";
    /// <summary>Compact token total badge format for sidebar sessions.</summary>
    public static string SidebarTokenBadge = "{0} tok";

    // Chat stream toolbar controls and diagnostics.
    /// <summary>Chip button jumping to the parent branch of a forked session.</summary>
    public static string ToolbarParentBranch = "Üst Dal";
    /// <summary>Button promoting an ephemeral RAM session to persistent encrypted storage.</summary>
    public static string ToolbarPersistSession = "Oturumu Kalıcı Yap";
    /// <summary>Tooltip for the read-only lock toggle button.</summary>
    public static string ToolbarReadOnlyToggle = "Salt okunur kilidini aç/kapat";
    /// <summary>Formatted live context token, utilization percentage, and KV cache hit summary.</summary>
    public static string ToolbarContextStats = "{0} tok (%{1}) · KV: {2}";
    /// <summary>Placeholder for the in-chat message search box.</summary>
    public static string ToolbarSearchInChat = "Sohbette ara...";
    /// <summary>Tooltip for toggling the in-chat search bar.</summary>
    public static string ToolbarSearchToggle = "Sohbette Ara";
    /// <summary>In-chat filter pill showing all roles.</summary>
    public static string ToolbarFilterAll = "Tümü";
    /// <summary>In-chat filter pill showing user messages.</summary>
    public static string ToolbarFilterUser = "Kullanıcı";
    /// <summary>In-chat filter pill showing assistant messages.</summary>
    public static string ToolbarFilterAssistant = "Asistan";
    /// <summary>In-chat filter pill showing tool messages.</summary>
    public static string ToolbarFilterTools = "Araçlar";
    /// <summary>In-chat filter pill showing bookmarked messages.</summary>
    public static string ToolbarFilterBookmarked = "Yer İmli";
    /// <summary>Toolbar button forking the active session.</summary>
    public static string ToolbarFork = "Çatalla";
    /// <summary>Toolbar button compacting the active session context.</summary>
    public static string ToolbarCompact = "Sıkıştır";
    /// <summary>Toolbar button exporting or copying the active session.</summary>
    public static string ToolbarExport = "Dışa Aktar";
    /// <summary>Toolbar button opening session notes and prompt override.</summary>
    public static string ToolbarNotes = "Notlar";
    /// <summary>Toolbar button clearing the active transcript.</summary>
    public static string ToolbarClear = "Temizle";
    /// <summary>Second-click confirmation label before clearing the active transcript.</summary>
    public static string ToolbarConfirmClear = "Temizlemeyi Onayla";
    /// <summary>Empty state message when in-chat search or role filter hides all messages.</summary>
    public static string ToolbarNoMatches = "Filtreyle eşleşen mesaj yok.";
    /// <summary>Status banner confirming Clean Markdown copy to clipboard.</summary>
    public static string ToolbarExportCopied = "Temiz Markdown panoya kopyalandı.";

    // Message card metadata and actions.
    /// <summary>Small badge indicating a message was edited.</summary>
    public static string MessageEditedBadge = "(düzenlendi)";
    /// <summary>Tooltip toggling bookmark state on a message.</summary>
    public static string MessageBookmarkTooltip = "Yer İmi Ekle / Kaldır";
    /// <summary>Tooltip toggling collapsed state on a message card.</summary>
    public static string MessageCollapseTooltip = "Daralt / Genişlet";
    /// <summary>Button copying the reasoning trace of a message.</summary>
    public static string MessageCopyThought = "Düşünceyi Kopyala";
    /// <summary>Button pushing message text into the composer.</summary>
    public static string MessageQuoteToComposer = "Alıntıla";
    /// <summary>Button entering inline edit mode for a message.</summary>
    public static string MessageEdit = "Düzenle";
    /// <summary>Button saving edited user message and regenerating in place.</summary>
    public static string MessageSaveAndSend = "Kaydet ve Gönder";
    /// <summary>Button forking the session at the edited message and regenerating.</summary>
    public static string MessageForkAndSend = "Çatalla ve Gönder";
    /// <summary>Button saving edited message text without re-sending to the model.</summary>
    public static string MessageSaveTextOnly = "Yalnızca Metni Kaydet";
    /// <summary>Button asking the assistant to continue its last response.</summary>
    public static string MessageContinue = "Devam Et";
    /// <summary>Button forking the session up to this message.</summary>
    public static string MessageForkHere = "Buradan Çatalla";
    /// <summary>Button deleting this message and all subsequent messages.</summary>
    public static string MessageTrimBelow = "Altını Kes";
    /// <summary>Button deleting only this message.</summary>
    public static string MessageDelete = "Mesajı Sil";
    /// <summary>Fallback single-line preview for collapsed messages with empty text.</summary>
    public static string MessageCollapsedEmpty = "(Daraltılmış mesaj)";

    // Composer and Local GGUF additions.
    /// <summary>Composer toolbar button opening the Prompt Templates Library.</summary>
    public static string ComposerTemplates = "Şablonlar";
    /// <summary>Status notice after running the /export slash command.</summary>
    public static string ComposerSlashExportNotice = "Oturum Temiz Markdown olarak panoya kopyalandı.";
    /// <summary>Label for the discovered llama-server engine selector.</summary>
    public static string SettingsLlamaDetectedEngines = "Algılanan Motorlar";
    /// <summary>Fallback select option for manually entered llama-server path.</summary>
    public static string SettingsLlamaEngineCustom = "Özel / Manuel Yol";

    // Prompt Library modal.
    /// <summary>Title of the Prompt Templates Library modal.</summary>
    public static string PromptLibTitle = "İstem Şablonları Kütüphanesi";
    /// <summary>Search placeholder inside the Prompt Templates Library modal.</summary>
    public static string PromptLibSearchPlaceholder = "Şablonlarda ara...";
    /// <summary>Category filter option displaying all template categories.</summary>
    public static string PromptLibAllCategories = "Tüm Kategoriler";
    /// <summary>Button opening the new custom prompt template editor.</summary>
    public static string PromptLibNewTemplate = "Yeni Özel Şablon";
    /// <summary>Heading when editing an existing custom prompt template.</summary>
    public static string PromptLibEditTemplate = "Özel Şablonu Düzenle";
    /// <summary>Field label for custom template title.</summary>
    public static string PromptLibFieldTitle = "Başlık";
    /// <summary>Field label for custom template category.</summary>
    public static string PromptLibFieldCategory = "Kategori";
    /// <summary>Field label for custom template content and supported placeholders.</summary>
    public static string PromptLibFieldContent = "İstem İçeriği ({workspace}, {date}, {time}, {session})";
    /// <summary>Button expanding a template and inserting it into the composer.</summary>
    public static string PromptLibInsertComposer = "Yazıcıya Ekle";
    /// <summary>Chip label marking built-in templates.</summary>
    public static string PromptLibBuiltInBadge = "Yerleşik";
    /// <summary>Chip label marking user-authored custom templates.</summary>
    public static string PromptLibCustomBadge = "Özel";
    /// <summary>Empty state message when no templates match the filter.</summary>
    public static string PromptLibEmpty = "Eşleşen şablon bulunamadı.";
    /// <summary>Confirmation notice after saving a custom prompt template.</summary>
    public static string PromptLibSavedNotice = "Şablon kaydedildi: {0}";
    /// <summary>Confirmation notice after deleting a custom prompt template.</summary>
    public static string PromptLibDeletedNotice = "Şablon silindi.";
    /// <summary>Validation error when template title or content is empty.</summary>
    public static string PromptLibRequiredError = "Başlık ve içerik boş bırakılamaz.";

    // Command Palette and Session Inspector modal.
    /// <summary>Title of the Command Palette &amp; Session Inspector modal.</summary>
    public static string PaletteModalTitle = "Komut Paleti ve Oturum İnceleyici";
    /// <summary>First tab label for instant workspace commands.</summary>
    public static string PaletteTabCommands = "Komut Paleti";
    /// <summary>Second tab label for session notes, tags, and prompt override.</summary>
    public static string PaletteTabNotesPrompt = "Notlar, Etiketler ve İstem";
    /// <summary>Third tab label for session statistics, export, and import.</summary>
    public static string PaletteTabStatsExport = "İstatistik ve Dışa/İçe Aktar";
    /// <summary>Search placeholder inside the Command Palette tab.</summary>
    public static string PaletteSearchPlaceholder = "Komut ara...";
    /// <summary>Empty state when no command matches the search text.</summary>
    public static string PaletteNoCommands = "Eşleşen komut bulunamadı.";
    /// <summary>Button executing a command palette entry.</summary>
    public static string PaletteRunCommand = "Çalıştır";
    /// <summary>Command label creating a new standard session.</summary>
    public static string PaletteCmdNewChat = "Yeni Sohbet Oluştur";
    /// <summary>Command label creating a new RAM-only ephemeral session.</summary>
    public static string PaletteCmdNewRamChat = "Yeni Geçici (RAM) Sohbet Oluştur";
    /// <summary>Command label forking the active session.</summary>
    public static string PaletteCmdForkChat = "Aktif Sohbeti Çatalla";
    /// <summary>Command label compacting the active session context immediately.</summary>
    public static string PaletteCmdCompactContext = "Bağlamı Şimdi Sıkıştır";
    /// <summary>Command label toggling pin state on the active session.</summary>
    public static string PaletteCmdTogglePin = "Oturum Sabitlemeyi Aç/Kapat";
    /// <summary>Command label toggling favorite state on the active session.</summary>
    public static string PaletteCmdToggleFavorite = "Oturum Favorisini Aç/Kapat";
    /// <summary>Command label toggling archive state on the active session.</summary>
    public static string PaletteCmdToggleArchive = "Oturum Arşivini Aç/Kapat";
    /// <summary>Command label toggling read-only lock on the active session.</summary>
    public static string PaletteCmdToggleReadOnly = "Salt Okunur Kilidini Aç/Kapat";
    /// <summary>Command label promoting an active RAM session to persistent encrypted storage.</summary>
    public static string PaletteCmdPromoteRam = "RAM Oturumunu Kalıcı Yap";
    /// <summary>Command label deleting unlocked empty sessions.</summary>
    public static string PaletteCmdCleanEmpty = "Boş Oturumları Temizle";
    /// <summary>Command label switching theme to Studio Obsidian (dark).</summary>
    public static string PaletteCmdThemeDark = "Tema: Studio Obsidian (Koyu)";
    /// <summary>Command label switching theme to Studio Alabaster (light).</summary>
    public static string PaletteCmdThemeLight = "Tema: Studio Alabaster (Açık)";
    /// <summary>Command label switching UI language to Turkish.</summary>
    public static string PaletteCmdLangTr = "Dil: Türkçe";
    /// <summary>Command label switching UI language to English.</summary>
    public static string PaletteCmdLangEn = "Dil: İngilizce";
    /// <summary>Command label switching provider to AI Studio Web.</summary>
    public static string PaletteCmdProviderAiStudio = "Sağlayıcı: AI Studio Web";
    /// <summary>Command label switching provider to Gemini API.</summary>
    public static string PaletteCmdProviderGeminiApi = "Sağlayıcı: Gemini API";
    /// <summary>Command label switching provider to Local GGUF.</summary>
    public static string PaletteCmdProviderLlamaCpp = "Sağlayıcı: Yerel GGUF (llama.cpp)";
    /// <summary>Command label opening the Rules &amp; Skills modal.</summary>
    public static string PaletteCmdOpenRules = "Kurallar ve Yetenekler Penceresini Aç";
    /// <summary>Command label opening the Skill Catalog tab.</summary>
    public static string PaletteCmdOpenSkills = "Yetenek Kataloğunu Aç";
    /// <summary>Command label opening the Tool Manager modal.</summary>
    public static string PaletteCmdOpenTools = "Araç Yöneticisini Aç";
    /// <summary>Command label opening the Process Monitor modal.</summary>
    public static string PaletteCmdOpenProcesses = "İşlem İzleyiciyi Aç";
    /// <summary>Command label opening the Prompt Templates Library modal.</summary>
    public static string PaletteCmdOpenTemplates = "İstem Şablonları Kütüphanesini Aç";
    /// <summary>Command label copying the active session as Clean Markdown.</summary>
    public static string PaletteCmdCopyCleanMd = "Aktif Oturumu Temiz Markdown Kopyala";
    /// <summary>Empty state message when no active session exists in the Session Inspector.</summary>
    public static string InspectorNoActiveSession = "İncelenecek aktif oturum yok.";
    /// <summary>Field label for session organizational tags.</summary>
    public static string InspectorTagsLabel = "Etiketler (virgül veya | ile ayırın)";
    /// <summary>Placeholder for session tags input.</summary>
    public static string InspectorTagsPlaceholder = "ör. mimari, hata-ayiklama, oncelikli";
    /// <summary>Field label for session scratchpad notes.</summary>
    public static string InspectorNotesLabel = "Oturum Notları (canlı bağlama enjekte edilir)";
    /// <summary>Placeholder for session scratchpad notes.</summary>
    public static string InspectorNotesPlaceholder = "Bu oturuma özel kararları ve notları buraya yazın...";
    /// <summary>Field label for per-session custom system prompt override.</summary>
    public static string InspectorCustomPromptLabel = "Oturuma Özel Sistem İstemi Eki";
    /// <summary>Placeholder for per-session custom system prompt override.</summary>
    public static string InspectorCustomPromptPlaceholder = "Genel sistem istemine bu oturum için eklenecek ek talimatlar...";
    /// <summary>Confirmation message after saving session notes, tags, and prompt override.</summary>
    public static string InspectorSavedNotice = "Oturum notları, etiketleri ve istem ayarları kaydedildi.";
    /// <summary>Statistic card label for user turn count.</summary>
    public static string InspectorStatUserTurns = "Kullanıcı Turu";
    /// <summary>Statistic card label for assistant turn count.</summary>
    public static string InspectorStatAssistantTurns = "Asistan Turu";
    /// <summary>Statistic card label for tool call counts.</summary>
    public static string InspectorStatToolCalls = "Araç Çağrısı";
    /// <summary>Statistic card label for bookmarked message count.</summary>
    public static string InspectorStatBookmarks = "Yer İmli Mesaj";
    /// <summary>Statistic card label for total input tokens.</summary>
    public static string InspectorStatInputTokens = "Girdi Tokenı";
    /// <summary>Statistic card label for total output tokens.</summary>
    public static string InspectorStatOutputTokens = "Çıktı Tokenı";
    /// <summary>Statistic card label for total KV cache hit tokens.</summary>
    public static string InspectorStatCacheTokens = "KV Önbellek";
    /// <summary>Statistic card label for estimated context window utilization.</summary>
    public static string InspectorStatContextUsage = "Bağlam Kullanımı";
    /// <summary>Statistic card label for total generation latency.</summary>
    public static string InspectorStatElapsed = "Toplam Süre";
    /// <summary>Section title for session export and import controls.</summary>
    public static string InspectorExportTitle = "Dışa Aktar ve İçe Aktar";
    /// <summary>Export format label for Full Markdown.</summary>
    public static string InspectorFormatFullMd = "Tam Markdown (.md)";
    /// <summary>Export format label for Clean Markdown.</summary>
    public static string InspectorFormatCleanMd = "Temiz Markdown (.md)";
    /// <summary>Export format label for JSON.</summary>
    public static string InspectorFormatJson = "Tam JSON (.json)";
    /// <summary>Export format label for standalone HTML.</summary>
    public static string InspectorFormatHtml = "Bağımsız HTML (.html)";
    /// <summary>Button copying exported format text to clipboard.</summary>
    public static string InspectorCopyAction = "Panoya Kopyala";
    /// <summary>Button writing exported format text to a file.</summary>
    public static string InspectorExportFileAction = "Dosyaya Kaydet";
    /// <summary>Confirmation notice after exporting a session to disk.</summary>
    public static string InspectorExportedNotice = "Dışa aktarıldı: {0}";
    /// <summary>Confirmation notice after copying an exported format to the clipboard.</summary>
    public static string InspectorCopiedNotice = "{0} panoya kopyalandı.";
    /// <summary>Button importing a JSON or Markdown session transcript.</summary>
    public static string InspectorImportBtn = "Oturum İçe Aktar (.json / .md)";
    /// <summary>Confirmation notice after importing a session file.</summary>
    public static string InspectorImportedNotice = "Oturum içe aktarıldı: {0}";
    /// <summary>Fallback error message when export or import fails without an exception message.</summary>
    public static string InspectorOperationFailed = "İşlem başarısız oldu.";
}
