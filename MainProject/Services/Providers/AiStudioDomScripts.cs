using System.Text.Json;

namespace MyCoolHarness.MainProject.Services.Providers;

/// <summary>
/// Holds verified Google AI Studio Angular DOM JavaScript routines for tool-switch locking,
/// function declarations, model selection, generation controls, and attachment chip verification.
/// </summary>
static class AiStudioDomScripts
{
    internal const string AttachmentBusySelector =
        "ms-prompt-box mat-progress-spinner, ms-prompt-box mat-progress-bar, ms-prompt-box .uploading, ms-prompt-box [aria-busy=\"true\"]";

    internal const string CountAttachmentsHelperJs = """
        const countComposerAttachments = () => {
          const box = document.querySelector('ms-prompt-box') || document;
          const selector = 'ms-prompt-media, ms-file-chip, .file-chip, .media-container, [data-test-id*="attachment-chip"]';
          const topLevel = Array.from(box.querySelectorAll(selector)).filter(node => {
            let parent = node.parentElement;
            while (parent && parent !== box) {
              if (parent.matches && parent.matches(selector)) return false;
              parent = parent.parentElement;
            }
            return true;
          });
          const looseImages = Array.from(box.querySelectorAll('img[src^="blob:"], img[src^="data:image/"]'))
            .filter(img => !img.closest(selector));
          return topLevel.length + looseImages.length;
        };
        """;

    internal const string EnsureOnlyFunctionCallingEnabledJs = """
        (async () => {
          const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
          const waitUntil = async (fn, timeoutMs = 8000, stepMs = 50) => {
            const started = performance.now();
            while (performance.now() - started < timeoutMs) {
              const value = fn();
              if (value) return value;
              await sleep(stepMs);
            }
            return null;
          };
          const toolsHeader = await waitUntil(() => document.querySelector('button[data-test-id="toolsGroupHeader"]'));
          if (!toolsHeader) return { ok: false, error: 'toolsGroupHeader_not_found' };
          if (toolsHeader.getAttribute('aria-expanded') !== 'true') { toolsHeader.click(); await sleep(200); }
          for (const sw of Array.from(document.querySelectorAll('ms-run-settings button[role="switch"]'))) {
            if (!sw.closest('[data-test-id="functionCallingTooltip"]') && sw.getAttribute('aria-checked') === 'true') {
              sw.click(); await sleep(150);
            }
          }
          const fcSwitch = await waitUntil(() => {
            const el = document.querySelector('[data-test-id="functionCallingTooltip"] button[role="switch"]');
            return el && !el.disabled && !el.classList.contains('mdc-switch--disabled') && el.getAttribute('aria-disabled') !== 'true' ? el : null;
          }, 6000, 50);
          if (!fcSwitch) return { ok: false, error: 'functionCalling_switch_remained_disabled' };
          if (fcSwitch.getAttribute('aria-checked') !== 'true') { fcSwitch.click(); await sleep(250); }
          const editBtn = await waitUntil(() => {
            const btn = document.querySelector('[data-test-id="functionCallingTooltip"] button.edit-function-declarations-button');
            return btn && !btn.disabled && btn.getAttribute('aria-disabled') !== 'true' ? btn : null;
          }, 5000, 50);
          const bottomTools = Array.from(document.querySelectorAll('ms-prompt-box-tools .enabled-tool .tool-name')).map(el => el.innerText.trim());
          return {
            ok: fcSwitch.getAttribute('aria-checked') === 'true' && !!editBtn && bottomTools.includes('Function calling'),
            functionCallingChecked: fcSwitch.getAttribute('aria-checked') === 'true',
            editButtonEnabled: !!editBtn,
            bottomTools
          };
        })()
        """;

    internal const string DisableFunctionCallingJs = """
        (async () => {
          const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
          const header = document.querySelector('button[data-test-id="toolsGroupHeader"]');
          if (header && header.getAttribute('aria-expanded') !== 'true') { header.click(); await sleep(200); }
          const sw = document.querySelector('[data-test-id="functionCallingTooltip"] button[role="switch"]');
          if (sw && sw.getAttribute('aria-checked') === 'true') { sw.click(); await sleep(200); }
          return { ok: true };
        })()
        """;

    const string SetFunctionDeclarationsFunctionJs = """
        async function setFunctionDeclarations(jsonPayload) {
          const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
          const waitUntil = async (fn, timeoutMs = 6000, stepMs = 50) => {
            const started = performance.now();
            while (performance.now() - started < timeoutMs) {
              const value = fn();
              if (value) return value;
              await sleep(stepMs);
            }
            return null;
          };
          let dialog = document.querySelector('ms-edit-function-declarations-dialog');
          if (!dialog) {
            const editBtn = document.querySelector('[data-test-id="functionCallingTooltip"] button.edit-function-declarations-button');
            if (!editBtn || editBtn.getAttribute('aria-disabled') === 'true') return { ok: false, error: 'edit_button_unavailable' };
            editBtn.click();
            dialog = await waitUntil(() => document.querySelector('ms-edit-function-declarations-dialog'), 5000);
            if (!dialog) return { ok: false, error: 'dialog_did_not_open' };
          }
          const codeTab = await waitUntil(() => Array.from(dialog.querySelectorAll('button[role="tab"]')).find(b => b.innerText.trim() === 'Code Editor'), 5000, 50);
          if (!codeTab) return { ok: false, error: 'code_editor_tab_not_found' };
          if (codeTab.getAttribute('aria-selected') !== 'true') codeTab.click();
          const textarea = await waitUntil(() => dialog.querySelector('ms-tab[label="Code Editor"] ms-text-editor textarea'), 5000, 50);
          if (!textarea) return { ok: false, error: 'schema_textarea_not_found' };
          const setter = Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, 'value').set;
          textarea.focus();
          setter.call(textarea, jsonPayload);
          textarea.dispatchEvent(new Event('input', { bubbles: true }));
          textarea.dispatchEvent(new Event('change', { bubbles: true }));
          await sleep(200);
          const saveBtn = await waitUntil(() => dialog.querySelector('button[data-test-id="save-function-declarations-button"]'), 3000, 50);
          if (!saveBtn) return { ok: false, error: 'save_button_not_found' };
          saveBtn.click();
          const outcome = await waitUntil(() => {
            const current = document.querySelector('ms-edit-function-declarations-dialog');
            if (!current) return { ok: true };
            const err = current.querySelector('.error');
            return err && err.innerText.trim().length > 0 ? { ok: false, error: err.innerText.trim() } : null;
          }, 5000, 50);
          return outcome || { ok: false, error: 'save_timeout_dialog_still_open' };
        }
        """;

    const string SetSystemInstructionsFunctionJs = """
        async function setSystemInstructions(text) {
          const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
          const waitUntil = async (fn, timeoutMs = 5000, stepMs = 50) => {
            const started = performance.now();
            while (performance.now() - started < timeoutMs) {
              const value = fn();
              if (value) return value;
              await sleep(stepMs);
            }
            return null;
          };
          const cardBtn = document.querySelector('ms-system-instructions-panel button[data-test-system-instructions-card]');
          if (!cardBtn) return { ok: false, error: 'system_instructions_card_not_found' };
          cardBtn.click();
          const textarea = await waitUntil(() => document.querySelector('ms-system-instructions textarea[aria-label="System instructions"]'));
          if (!textarea) return { ok: false, error: 'system_instructions_textarea_not_found' };
          const norm = value => String(value ?? '').replace(/\r\n/g, '\n').replace(/\r/g, '\n');
          const expected = text ?? '';
          textarea.focus();
          textarea.select();
          if (expected.length === 0) document.execCommand('delete', false);
          else document.execCommand('insertText', false, expected);
          await sleep(150);
          const readBack = textarea.value;
          const closeBtn = document.querySelector('.cdk-overlay-container button[aria-label="Close panel"]');
          if (closeBtn) { closeBtn.click(); await sleep(200); }
          return { ok: norm(readBack) === norm(expected), value: readBack };
        }
        """;

    internal const string ListAvailableModelsJs = """
        (async () => {
          const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
          const waitUntil = async (fn, timeoutMs = 6000, stepMs = 100) => {
            const started = performance.now();
            while (performance.now() - started < timeoutMs) {
              const value = fn();
              if (value) return value;
              await sleep(stepMs);
            }
            return null;
          };
          const openBtn = await waitUntil(() => document.querySelector('ms-model-selector button.model-selector-card-button'), 6000, 150);
          if (!openBtn) return { ok: false, models: [] };
          openBtn.click();
          await waitUntil(() => document.querySelectorAll('ms-model-carousel-row').length > 0, 5000, 100);
          const allChip = Array.from(document.querySelectorAll('.cdk-overlay-container button')).find(b => b.innerText.trim() === 'All');
          if (allChip) {
            allChip.click();
            await sleep(250);
            await waitUntil(() => document.querySelectorAll('ms-model-carousel-row').length > 0, 4000, 100);
          }
          const models = Array.from(document.querySelectorAll('ms-model-carousel-row')).map(row => {
            const idAttr = row.querySelector('button.content-button')?.id || '';
            const idFromAttr = idAttr.startsWith('model-carousel-row-models/') ? idAttr.slice('model-carousel-row-models/'.length) : null;
            const subtitle = row.querySelector('.model-subtitle')?.innerText?.trim() || '';
            const id = idFromAttr || subtitle;
            const title = row.querySelector('.model-title-text')?.innerText?.trim() || id;
            return { id, title, subtitle, selected: row.classList.contains('selected') };
          }).filter(item => item.id);
          const closeBtn = document.querySelector('.cdk-overlay-container button[aria-label="Close panel"], .cdk-overlay-container button[aria-label*="Close"]');
          if (closeBtn) { closeBtn.click(); await sleep(200); }
          return { ok: true, models };
        })()
        """;

    const string SelectModelFunctionJs = """
        async function selectModel(modelId) {
          const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
          const waitUntil = async (fn, timeoutMs = 5000, stepMs = 100) => {
            const started = performance.now();
            while (performance.now() - started < timeoutMs) {
              const value = fn();
              if (value) return value;
              await sleep(stepMs);
            }
            return null;
          };
          const cleanId = String(modelId || '').replace(/^models\//i, '').trim();
          const norm = s => String(s || '').toLowerCase().replace(/^models\//, '').replace(/[^a-z0-9]+/g, ' ').trim();
          const tokens = s => norm(s).split(' ').filter(t => t && t !== '4');
          const tokensMatch = (a, b) => {
            const ta = tokens(a), tb = tokens(b);
            return ta.length > 0 && ta.length === tb.length && ta.every((t, i) => t === tb[i]);
          };
          const readUrlModel = () => {
            try { return (new URL(location.href).searchParams.get('model') || '').replace(/^models\//i, '').trim(); }
            catch { return ''; }
          };
          const readActiveName = () => document.querySelector('ms-model-selector [data-test-id="model-name"]')?.innerText?.trim() || '';
          const closeOverlay = async () => {
            const closeBtn = document.querySelector('.cdk-overlay-container button[aria-label="Close panel"], .cdk-overlay-container button[aria-label*="Close"]');
            if (closeBtn) { closeBtn.click(); await sleep(150); }
          };
          const urlModel = readUrlModel();
          const currentName = readActiveName();
          const cardText = document.querySelector('ms-model-selector button.model-selector-card-button')?.innerText?.trim() || '';
          const exactCardLine = cardText.split(/\r?\n/).some(line => line.trim().toLowerCase() === cleanId.toLowerCase());
          if ((urlModel && urlModel.toLowerCase() === cleanId.toLowerCase()) ||
              (currentName && currentName.toLowerCase() === cleanId.toLowerCase()) || exactCardLine) {
            return { ok: true, activeId: currentName || urlModel || cleanId, changed: false };
          }
          const openBtn = document.querySelector('ms-model-selector button.model-selector-card-button');
          if (!openBtn) return { ok: false, error: 'model_selector_button_not_found', activeId: currentName };
          openBtn.click();
          await waitUntil(() => document.querySelectorAll('ms-model-carousel-row').length > 0, 5000, 100);
          const findRow = () => {
            const exactBtn = document.querySelector(`button[id="model-carousel-row-models/${CSS.escape(cleanId)}"]`);
            if (exactBtn) return exactBtn.closest('ms-model-carousel-row');
            const rows = Array.from(document.querySelectorAll('ms-model-carousel-row'));
            const targetNorm = norm(cleanId);
            const extract = row => {
              const btn = row.querySelector('button.content-button');
              const rowId = (btn?.id || '').replace(/^model-carousel-row-models\//i, '').trim();
              const sub = row.querySelector('.model-subtitle')?.innerText?.trim() || '';
              const title = row.querySelector('.model-title-text')?.innerText?.trim() || '';
              return { row, rowId, sub, title };
            };
            const items = rows.map(extract);
            const exactNorm = items.find(i => norm(i.rowId) === targetNorm || norm(i.sub) === targetNorm || norm(i.title) === targetNorm);
            if (exactNorm) return exactNorm.row;
            const tokMatch = items.find(i => tokensMatch(i.rowId, cleanId) || tokensMatch(i.sub, cleanId) || tokensMatch(i.title, cleanId));
            return tokMatch ? tokMatch.row : null;
          };
          let row = findRow();
          if (!row) {
            const allChip = Array.from(document.querySelectorAll('.cdk-overlay-container button')).find(b => b.innerText.trim() === 'All');
            if (allChip) { allChip.click(); await sleep(400); row = findRow(); }
          }
          const rowBtn = row?.querySelector('button.content-button') || row;
          if (!row || !rowBtn) {
            await closeOverlay();
            return { ok: false, error: 'model_not_found', activeId: currentName || urlModel };
          }
          const expectedTitle = row.querySelector('.model-title-text')?.innerText?.trim() || '';
          const expectedSub = row.querySelector('.model-subtitle')?.innerText?.trim() || '';
          const expectedRowId = (rowBtn.id || '').replace(/^model-carousel-row-models\//i, '').trim();
          const expectedList = [expectedTitle, expectedSub, expectedRowId, cleanId].filter(Boolean);
          rowBtn.click();
          const matched = await waitUntil(() => {
            const activeText = readActiveName();
            const curUrl = readUrlModel();
            const nameMatch = activeText && expectedList.some(exp =>
              activeText.toLowerCase() === exp.toLowerCase() || norm(activeText) === norm(exp) || tokensMatch(activeText, exp));
            const urlMatch = curUrl && ((expectedRowId && curUrl.toLowerCase() === expectedRowId.toLowerCase()) || curUrl.toLowerCase() === cleanId.toLowerCase());
            return (nameMatch || urlMatch) ? { activeText, curUrl } : null;
          }, 4000, 100);
          await closeOverlay();
          if (matched) await sleep(350);
          const finalActive = matched?.activeText || readActiveName() || expectedRowId;
          return {
            ok: !!matched,
            activeId: finalActive,
            changed: true,
            error: matched ? null : 'selection_did_not_stick:' + finalActive
          };
        }
        """;

    const string ApplyGenerationControlsFunctionJs = """
        async function applyGenerationControls(settings) {
          const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
          const result = { ok: true, thinkingLevel: null, maxOutputTokens: null, temperature: null, warnings: [] };
          if (!document.querySelector('ms-run-settings')) {
            const toggleBtn = document.querySelector('button[aria-label*="Run settings" i], button[aria-label*="Toggle run settings" i]');
            if (toggleBtn) { toggleBtn.click(); await sleep(300); }
          }
          if (settings && settings.thinkingLevel) {
            const selector = document.querySelector('ms-thinking-level-setting mat-select');
            if (selector) {
              selector.click(); await sleep(300);
              const options = Array.from(document.querySelectorAll('.mat-mdc-select-panel mat-option'));
              const req = String(settings.thinkingLevel).trim().toLowerCase();
              const fallbackMap = {
                xhigh: ['xhigh', 'high', 'medium', 'low'],
                high: ['high', 'medium', 'low'],
                medium: ['medium', 'high', 'low'],
                low: ['low', 'minimal', 'medium'],
                minimal: ['minimal', 'low', 'off'],
                off: ['off', 'minimal', 'low']
              };
              const candidates = fallbackMap[req] || [req, 'high', 'medium', 'low'];
              let opt = null;
              for (const cand of candidates) {
                opt = options.find(i => i.innerText.trim().toLowerCase() === cand) || options.find(i => i.innerText.trim().toLowerCase().startsWith(cand));
                if (opt) break;
              }
              if (opt) {
                const chosen = opt.innerText.trim();
                opt.click(); await sleep(250);
                result.thinkingLevel = document.querySelector('ms-thinking-level-setting mat-select .mat-mdc-select-min-line')?.innerText?.trim() || chosen;
                if (chosen.toLowerCase() !== req) result.warnings.push('thinking_fallback:' + settings.thinkingLevel + '->' + chosen);
              } else {
                document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', code: 'Escape', keyCode: 27, bubbles: true }));
                document.body.click(); await sleep(150);
                result.warnings.push('thinking_option_not_found:' + settings.thinkingLevel);
              }
            } else { result.warnings.push('thinking_selector_not_present'); }
          }
          if (settings && settings.maxOutputTokens != null) {
            const adv = document.querySelector('button[data-test-id="advancedGroupHeader"]');
            if (adv && adv.getAttribute('aria-expanded') !== 'true') { adv.click(); await sleep(300); }
            const input = document.querySelector('ms-run-settings input[name="maxOutputTokens"]');
            if (input) {
              const requested = Number(settings.maxOutputTokens);
              const minAttr = Number(input.min);
              const maxAttr = Number(input.max);
              const minBound = Number.isFinite(minAttr) && minAttr > 0 ? minAttr : 1;
              const maxBound = Number.isFinite(maxAttr) && maxAttr > 0 ? maxAttr : requested;
              const clamped = Math.min(Math.max(requested, minBound), maxBound);
              if (clamped !== requested) result.warnings.push('max_output_tokens_clamped:' + requested + '->' + clamped);
              input.focus(); input.select(); document.execCommand('insertText', false, String(clamped));
              input.dispatchEvent(new Event('change', { bubbles: true })); input.blur(); await sleep(150); result.maxOutputTokens = input.value;
            } else { result.warnings.push('max_output_tokens_not_present'); }
          }
          if (settings && settings.temperature != null) {
            const slider = document.querySelector('[data-test-id="temperatureSliderContainer"] input[type="range"], [data-test-id="temperatureSliderContainer"] input[type="number"], ms-run-settings input[aria-label*="Temperature" i], input[aria-label="Temperature"]');
            if (slider) {
              Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(slider, String(settings.temperature));
              slider.dispatchEvent(new Event('input', { bubbles: true })); slider.dispatchEvent(new Event('change', { bubbles: true }));
              await sleep(150); result.temperature = slider.value;
            } else { result.warnings.push('temperature_control_not_present'); }
          }
          return result;
        }
        """;

    internal const string CountPromptAttachmentsJs = $$"""
        (() => {
          {{CountAttachmentsHelperJs}}
          return { count: countComposerAttachments(), spinnerCleared: !document.querySelector('{{AttachmentBusySelector}}') };
        })()
        """;

    internal const string DismissBlockingOverlaysJs = """
        (async () => {
          const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
          let dismissedCount = 0;
          document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', code: 'Escape', keyCode: 27, bubbles: true }));
          await sleep(100);
          const dialog = document.querySelector('ms-edit-function-declarations-dialog');
          if (dialog) {
            const closeBtn = Array.from(dialog.querySelectorAll('button')).find(b => /cancel|close/i.test((b.innerText || '') + ' ' + (b.getAttribute('aria-label') || '')));
            if (closeBtn) { closeBtn.click(); dismissedCount++; await sleep(150); }
          }
          for (const btn of Array.from(document.querySelectorAll('.cdk-overlay-container button[aria-label*="Close"]'))) { btn.click(); dismissedCount++; await sleep(100); }
          for (const backdrop of Array.from(document.querySelectorAll('.cdk-overlay-backdrop'))) { backdrop.click(); dismissedCount++; await sleep(100); }
          await sleep(200);
          return { ok: true, dismissedCount };
        })()
        """;

    /// <summary>Builds a JavaScript call that writes JSON function declarations into AI Studio's Code Editor modal and saves them.</summary>
    /// <param name="jsonPayload">Sanitized Gemini function declarations JSON array string.</param>
    /// <returns>Self-invoking async JS expression returning <c>{ ok, error }</c>.</returns>
    internal static string BuildSetFunctionDeclarationsScript(string jsonPayload) => $$"""
        (async () => { {{SetFunctionDeclarationsFunctionJs}} return await setFunctionDeclarations({{JsonSerializer.Serialize(jsonPayload)}}); })()
        """;

    /// <summary>Builds a JavaScript call that sets and reads back AI Studio's system instructions textarea.</summary>
    /// <param name="systemPrompt">Compiled system prompt text.</param>
    /// <returns>Self-invoking async JS expression returning <c>{ ok, value }</c>.</returns>
    internal static string BuildSetSystemInstructionsScript(string systemPrompt) => $$"""
        (async () => { {{SetSystemInstructionsFunctionJs}} return await setSystemInstructions({{JsonSerializer.Serialize(systemPrompt)}}); })()
        """;

    /// <summary>Builds a JavaScript call that selects a model inside AI Studio's model carousel.</summary>
    /// <param name="modelId">Canonical model identifier.</param>
    /// <returns>Self-invoking async JS expression returning <c>{ ok, activeId, changed, error }</c>.</returns>
    internal static string BuildSelectModelScript(string modelId) => $$"""
        (async () => { {{SelectModelFunctionJs}} return await selectModel({{JsonSerializer.Serialize(modelId)}}); })()
        """;

    /// <summary>Builds a JavaScript call that applies thinking level, max output tokens, and temperature in the right panel.</summary>
    /// <param name="settingsJson">JSON object describing generation settings.</param>
    /// <returns>Self-invoking async JS expression returning applied values.</returns>
    internal static string BuildApplyGenerationControlsScript(string settingsJson) => $$"""
        (async () => { {{ApplyGenerationControlsFunctionJs}} return await applyGenerationControls({{settingsJson}}); })()
        """;

    /// <summary>Builds a JavaScript call that injects in-memory files through <c>DataTransfer</c> and verifies real prompt chip growth.</summary>
    /// <param name="payloadJson">JSON array of objects containing <c>name</c>, <c>mimeType</c>, and <c>base64</c>.</param>
    /// <param name="usePasteDropFallback">When true, dispatches clipboard paste and drag-drop events instead of assigning <c>input[type=file].files</c>.</param>
    /// <returns>Self-invoking async JS expression returning chip count before/after and spinner status.</returns>
    internal static string BuildInMemoryUploadScript(string payloadJson, bool usePasteDropFallback) => $$"""
        (async () => {
          {{CountAttachmentsHelperJs}}
          const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
          const items = {{payloadJson}};
          const beforeCount = countComposerAttachments();
          const transfer = new DataTransfer();
          for (const item of items) {
            const binary = atob(item.base64);
            const bytes = new Uint8Array(binary.length);
            for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
            transfer.items.add(new File([bytes], item.name, { type: item.mimeType || 'application/octet-stream' }));
          }
          let method = 'file_input';
          const fileInput = {{(usePasteDropFallback ? "null" : "document.querySelector('ms-prompt-box input[type=\"file\"], input[type=\"file\"]')")}};
          if (fileInput) { fileInput.files = transfer.files; fileInput.dispatchEvent(new Event('change', { bubbles: true })); }
          else {
            method = 'paste';
            const target = document.querySelector('ms-prompt-box textarea[formcontrolname="promptText"]') || document.querySelector('textarea');
            if (!target) return { ok: false, method, beforeCount, afterCount: beforeCount, spinnerCleared: false, error: 'composer_textarea_not_found' };
            target.dispatchEvent(new ClipboardEvent('paste', { clipboardData: transfer, bubbles: true, cancelable: true }));
            await sleep(250);
            if (countComposerAttachments() <= beforeCount) {
              method = 'drop';
              target.dispatchEvent(new DragEvent('drop', { dataTransfer: transfer, bubbles: true, cancelable: true }));
            }
          }
          const started = performance.now();
          const targetCount = beforeCount + items.length;
          let afterCount = beforeCount;
          let spinnerCleared = false;
          while (performance.now() - started < 6000) {
            afterCount = countComposerAttachments();
            spinnerCleared = !document.querySelector('{{AttachmentBusySelector}}');
            if (afterCount >= targetCount && spinnerCleared) return { ok: true, method, beforeCount, afterCount, spinnerCleared, error: null };
            await sleep(100);
          }
          return {
            ok: afterCount >= targetCount && spinnerCleared,
            method, beforeCount, afterCount, spinnerCleared,
            error: afterCount < targetCount ? 'attachment_chip_count_did_not_increase' : 'attachment_upload_spinner_active'
          };
        })()
        """;

    /// <summary>Builds a JavaScript routine that waits until <c>ms-prompt-box</c> renders at least <paramref name="beforeCount"/> + <paramref name="expectedCount"/> attachment chips with no upload spinner.</summary>
    /// <param name="beforeCount">Chip count recorded immediately before upload started.</param>
    /// <param name="expectedCount">Number of new attachments expected to render.</param>
    /// <param name="timeoutMs">Maximum wait window in milliseconds.</param>
    /// <returns>Self-invoking async JS expression returning verification counts and spinner state.</returns>
    internal static string BuildVerifyAttachmentsScript(int beforeCount, int expectedCount, int timeoutMs = 12_000) => $$"""
        (async () => {
          {{CountAttachmentsHelperJs}}
          const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
          const targetCount = {{beforeCount}} + {{expectedCount}};
          const started = performance.now();
          let stablePolls = 0;
          let afterCount = countComposerAttachments();
          let spinnerCleared = !document.querySelector('{{AttachmentBusySelector}}');
          while (performance.now() - started < {{timeoutMs}}) {
            afterCount = countComposerAttachments();
            spinnerCleared = !document.querySelector('{{AttachmentBusySelector}}');
            const runBtn = document.querySelector('ms-run-button button');
            const runReady = !runBtn || (!runBtn.disabled && runBtn.getAttribute('aria-disabled') !== 'true');
            if (afterCount >= targetCount && spinnerCleared && runReady) {
              if (++stablePolls >= 2) return { ok: true, beforeCount: {{beforeCount}}, afterCount, spinnerCleared: true, error: null };
            } else { stablePolls = 0; }
            await sleep(100);
          }
          return {
            ok: false, beforeCount: {{beforeCount}}, afterCount, spinnerCleared,
            error: afterCount < targetCount ? 'attachment_chip_missing' : 'attachment_spinner_timeout'
          };
        })()
        """;
}
