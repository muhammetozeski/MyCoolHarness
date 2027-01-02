using System.Text;
using System.Text.Json;
using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Localization;

namespace MyCoolHarness.MainProject.Services.Agent;

/// <summary>
/// Manages built-in and user-persisted prompt templates with placeholder expansion for workspace, date, time, and session metadata.
/// </summary>
public sealed class PromptTemplateService
{
    const bool IsLogEnabled = true;
    const string TemplatesFileName = "PromptTemplates.json";

    /// <summary>Shared process-wide prompt template service instance.</summary>
    public static readonly PromptTemplateService Shared = new();

    static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    readonly object _lock = new();
    List<PromptTemplateItem>? _customTemplates;

    /// <summary>Returns all built-in templates followed by user-authored templates persisted under <see cref="AppPaths.UserData"/>.</summary>
    /// <returns>Ordered list of available prompt templates.</returns>
    public IReadOnlyList<PromptTemplateItem> GetAllTemplates()
    {
        List<PromptTemplateItem> result = [.. BuildBuiltInTemplates()];
        lock (_lock)
        {
            List<PromptTemplateItem> custom = LoadCustomTemplatesLocked();
            result.AddRange(custom.OrderByDescending(static item => item.UpdatedAtUtc).Select(CloneItem));
        }

        return result;
    }

    /// <summary>Creates a new custom template or updates an existing custom template and persists it atomically.</summary>
    /// <param name="title">Display title for the template.</param>
    /// <param name="category">Category grouping label.</param>
    /// <param name="content">Prompt body text.</param>
    /// <param name="existingId">Optional existing custom template identifier to update in place.</param>
    /// <returns>The saved <see cref="PromptTemplateItem"/>.</returns>
    public PromptTemplateItem SaveCustomTemplate(string title, string category, string content, string? existingId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(content);

        string trimmedTitle = title.Trim();
        string trimmedCategory = string.IsNullOrWhiteSpace(category) ? "Custom" : category.Trim();
        string trimmedContent = content.Trim();
        DateTimeOffset now = DateTimeOffset.UtcNow;

        lock (_lock)
        {
            List<PromptTemplateItem> custom = LoadCustomTemplatesLocked();
            PromptTemplateItem? target = string.IsNullOrWhiteSpace(existingId)
                ? null
                : custom.FirstOrDefault(item => string.Equals(item.Id, existingId.Trim(), StringComparison.Ordinal));

            if (target is null)
            {
                target = new PromptTemplateItem
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Title = trimmedTitle,
                    Category = trimmedCategory,
                    Content = trimmedContent,
                    IsBuiltIn = false,
                    UpdatedAtUtc = now
                };
                custom.Add(target);
            }
            else
            {
                target.Title = trimmedTitle;
                target.Category = trimmedCategory;
                target.Content = trimmedContent;
                target.IsBuiltIn = false;
                target.UpdatedAtUtc = now;
            }

            PersistCustomTemplatesLocked(custom);
            Log($"[INFO] Saved custom prompt template '{target.Title}' ({target.Id}).", isRun: IsLogEnabled);
            return CloneItem(target);
        }
    }

    /// <summary>Deletes a user-authored custom prompt template by identifier.</summary>
    /// <param name="id">Target custom template identifier.</param>
    /// <returns>True when a matching custom template was deleted; false if missing or built-in.</returns>
    public bool DeleteCustomTemplate(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        string trimmedId = id.Trim();
        lock (_lock)
        {
            List<PromptTemplateItem> custom = LoadCustomTemplatesLocked();
            int removed = custom.RemoveAll(item => !item.IsBuiltIn && string.Equals(item.Id, trimmedId, StringComparison.Ordinal));
            if (removed == 0)
            {
                return false;
            }

            PersistCustomTemplatesLocked(custom);
            Log($"[INFO] Deleted custom prompt template '{trimmedId}'.", isRun: IsLogEnabled);
            return true;
        }
    }

    /// <summary>Expands <c>{workspace}</c>, <c>{date}</c>, <c>{time}</c>, and <c>{session}</c> placeholders inside <paramref name="templateContent"/>.</summary>
    /// <param name="templateContent">Raw template prompt string.</param>
    /// <param name="workingDirectory">Active workspace path for <c>{workspace}</c>.</param>
    /// <param name="sessionTitle">Optional active session title for <c>{session}</c>.</param>
    /// <returns>Expanded prompt text ready for the composer.</returns>
    public static string ExpandTemplate(string templateContent, string workingDirectory, string? sessionTitle = null)
    {
        if (string.IsNullOrEmpty(templateContent))
        {
            return string.Empty;
        }

        DateTimeOffset now = DateTimeOffset.Now;
        string workspace = string.IsNullOrWhiteSpace(workingDirectory) ? AppPaths.ResolveDefaultWorkingDirectory() : workingDirectory.Trim();
        string session = string.IsNullOrWhiteSpace(sessionTitle) ? Strings.SessionUntitled : sessionTitle.Trim();

        return templateContent
            .Replace("{workspace}", workspace, StringComparison.OrdinalIgnoreCase)
            .Replace("{date}", now.ToString("yyyy-MM-dd"), StringComparison.OrdinalIgnoreCase)
            .Replace("{time}", now.ToString("HH:mm"), StringComparison.OrdinalIgnoreCase)
            .Replace("{session}", session, StringComparison.OrdinalIgnoreCase);
    }

    List<PromptTemplateItem> LoadCustomTemplatesLocked()
    {
        if (_customTemplates is not null)
        {
            return _customTemplates;
        }

        string path = GetTemplatesFilePath();
        if (!File.Exists(path))
        {
            _customTemplates = [];
            return _customTemplates;
        }

        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            List<PromptTemplateItem>? loaded = JsonSerializer.Deserialize<List<PromptTemplateItem>>(json, JsonOptions);
            _customTemplates = loaded is null ? [] : [.. loaded.Where(static item => !string.IsNullOrWhiteSpace(item.Title))];
            foreach (PromptTemplateItem item in _customTemplates)
            {
                if (string.IsNullOrWhiteSpace(item.Id)) item.Id = Guid.NewGuid().ToString("N");
                item.IsBuiltIn = false;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Log($"[WARN] Could not load custom prompt templates from '{path}': {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            _customTemplates = [];
        }

        return _customTemplates;
    }

    static void PersistCustomTemplatesLocked(List<PromptTemplateItem> custom)
    {
        string path = GetTemplatesFilePath();
        Directory.CreateDirectory(AppPaths.UserData);
        string json = JsonSerializer.Serialize(custom, JsonOptions);
        SessionCryptoService.WriteTextAtomic(path, json);
    }

    static IReadOnlyList<PromptTemplateItem> BuildBuiltInTemplates()
    {
        bool isTurkish = string.Equals(LocManager.Current, "tr", StringComparison.OrdinalIgnoreCase);
        DateTimeOffset baseline = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        if (isTurkish)
        {
            return
            [
                MakeBuiltIn("builtin-arch", "Mimari Analiz", "Mimari", "'{workspace}' çalışma alanındaki mimari yapıyı, katman sorumluluklarını, bağımlılık akışını ve olası riskleri somut dosya yollarıyla analiz et.", baseline),
                MakeBuiltIn("builtin-bug", "Derin Hata Avı", "Hata Ayıklama", "'{workspace}' içindeki bu sorunun kök nedenini bul. Varsayım yapmadan ilgili çağrı zincirini, kenar durumlarını ve kalıcı düzeltme planını çıkar.", baseline),
                MakeBuiltIn("builtin-review", "Kod ve Güvenlik İncelemesi", "İnceleme", "Son değişiklikleri doğruluk, güvenlik, bellek/kaynak sızıntısı, hata yönetimi ve yarış koşulları açısından incele. Bulguları önem sırasına göre listele.", baseline),
                MakeBuiltIn("builtin-refactor", "Sözleşme Kırmadan Refactor", "Geliştirme", "Mevcut public API ve dış davranış sözleşmelerini bozmadan bu bileşeni daha modüler, okunabilir ve bakımı kolay hale getirecek refactor uygula.", baseline),
                MakeBuiltIn("builtin-tests", "Birim ve Kenar Durum Testleri", "Test", "Bu modül için kritik akışları, hata yollarını, null/boş girişleri ve eşzamanlılık kenar durumlarını kapsayan deterministik testler yaz.", baseline),
                MakeBuiltIn("builtin-plan", "Özet ve Eylem Planı", "Planlama", "'{session}' oturumundaki mevcut durumu ({date} {time}) kısaca özetle ve önceliklendirilmiş, doğrulanabilir adım adım eylem planı çıkar.", baseline),
                MakeBuiltIn("builtin-pwsh", "PowerShell Tanı Betiği", "Otomasyon", "'{workspace}' için güvenli, salt okunur, UTF-8 uyumlu bir pwsh tanı betiği hazırla ve beklenen çıktıyı açıkla.", baseline),
                MakeBuiltIn("builtin-perf", "Performans ve Bellek İyileştirme", "Performans", "Bu akıştaki CPU darboğazlarını, gereksiz tahsisleri (allocation) ve I/O gecikmelerini tespit et; ölçülebilir iyileştirme önerileri sun.", baseline)
            ];
        }

        return
        [
            MakeBuiltIn("builtin-arch", "Architecture Analysis", "Architecture", "Analyze the architecture, module boundaries, dependency flow, and structural risks in '{workspace}' with concrete file references.", baseline),
            MakeBuiltIn("builtin-bug", "Deep Bug Hunt", "Debugging", "Find the root cause of this defect in '{workspace}'. Trace the exact call path, identify edge cases without guessing, and propose a clean fix.", baseline),
            MakeBuiltIn("builtin-review", "Code Review & Security Audit", "Review", "Review the recent changes for correctness, security vulnerabilities, resource leaks, error handling, and concurrency hazards ordered by severity.", baseline),
            MakeBuiltIn("builtin-refactor", "Refactor Without Breaking Contracts", "Engineering", "Refactor this component for clarity and maintainability while strictly preserving existing public signatures and observable behavior.", baseline),
            MakeBuiltIn("builtin-tests", "Write Unit & Edge-Case Tests", "Testing", "Write deterministic unit and edge-case tests covering normal flows, error paths, boundary inputs, and concurrency invariants.", baseline),
            MakeBuiltIn("builtin-plan", "Summarize & Action Plan", "Planning", "Summarize the current state of session '{session}' ({date} {time}) and produce a prioritized, verifiable step-by-step action plan.", baseline),
            MakeBuiltIn("builtin-pwsh", "PowerShell Diagnostic Script", "Automation", "Write a safe, read-only, UTF-8 pwsh diagnostic script for '{workspace}' and explain what each check verifies.", baseline),
            MakeBuiltIn("builtin-perf", "Performance & Memory Optimization", "Performance", "Identify CPU hot paths, avoidable allocations, and I/O bottlenecks in this code path and recommend measurable optimizations.", baseline)
        ];
    }

    static PromptTemplateItem MakeBuiltIn(string id, string title, string category, string content, DateTimeOffset updatedAt) =>
        new()
        {
            Id = id,
            Title = title,
            Category = category,
            Content = content,
            IsBuiltIn = true,
            UpdatedAtUtc = updatedAt
        };

    static PromptTemplateItem CloneItem(PromptTemplateItem source) =>
        new()
        {
            Id = source.Id,
            Title = source.Title,
            Category = source.Category,
            Content = source.Content,
            IsBuiltIn = source.IsBuiltIn,
            UpdatedAtUtc = source.UpdatedAtUtc
        };

    static string GetTemplatesFilePath() => Path.Combine(AppPaths.UserData, TemplatesFileName);
}
