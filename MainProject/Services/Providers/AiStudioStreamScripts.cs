using System.Text.Json;

namespace MyCoolHarness.MainProject.Services.Providers;

/// <summary>
/// Holds verified Google AI Studio streaming, prompt submission, Angular <c>FormControl</c>
/// function-response submission, stop, and rerun JavaScript routines.
/// </summary>
static class AiStudioStreamScripts
{
    const string SendPromptFunctionJs = """
        async function sendPrompt(promptText) {
          const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
          const waitUntil = async (predicate, timeoutMs = 5000, stepMs = 40) => {
            const started = performance.now();
            while (performance.now() - started < timeoutMs) {
              const value = predicate();
              if (value) return value;
              await sleep(stepMs);
            }
            return null;
          };

          const promptInput = await waitUntil(() => document.querySelector('ms-prompt-box textarea[formcontrolname="promptText"]'), 8000, 50);
          if (!promptInput) return { ok: false, error: 'prompt_textarea_not_found', turnsCountBefore: 0 };

          const turnsCountBefore = document.querySelectorAll('ms-chat-turn').length;
          promptInput.click();
          promptInput.focus();
          promptInput.select();
          const execOk = document.execCommand('insertText', false, promptText);
          if (!execOk || promptInput.value !== promptText) {
            const setter = Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, 'value')?.set;
            if (setter) setter.call(promptInput, promptText);
            else promptInput.value = promptText;
            promptInput.dispatchEvent(new InputEvent('input', { bubbles: true, inputType: 'insertText', data: promptText }));
            promptInput.dispatchEvent(new Event('change', { bubbles: true }));
          }
          await sleep(200);

          const runButton = await waitUntil(() => {
            const button = document.querySelector('ms-run-button button, button[aria-label="Run"], button[type="submit"][aria-label*="Run" i]');
            return button && !button.disabled && button.getAttribute('aria-disabled') !== 'true' ? button : null;
          }, 5000, 40);

          if (!runButton) {
            const btn = document.querySelector('ms-run-button button, button[aria-label="Run"]');
            const diag = `valLen=${(promptInput.value || '').length},btn=${!!btn},dis=${btn?.disabled},ariaDis=${btn?.getAttribute('aria-disabled')},txt=${(btn?.innerText || '').trim().slice(0, 30)}`;
            return { ok: false, error: `run_button_unavailable (${diag})`, turnsCountBefore };
          }
          runButton.click();
          return { ok: true, turnsCountBefore };
        }
        """;

    const string SubmitFunctionResponsesFunctionJs = """
        async function submitFunctionResponses(responsesByTurnIdOrOrder) {
          const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
          const waitUntil = async (predicate, timeoutMs = 5000, stepMs = 30) => {
            const started = performance.now();
            while (performance.now() - started < timeoutMs) {
              const value = predicate();
              if (value) return value;
              await sleep(stepMs);
            }
            return null;
          };

          const pendingTurns = Array.from(document.querySelectorAll('ms-chat-turn'))
            .filter(turn =>
              turn.dataset.mchSubmitted !== '1' &&
              !!turn.querySelector('ms-function-call-chunk form.input-form button[type="submit"]'));

          if (pendingTurns.length === 0) {
            return { ok: false, error: 'no_pending_function_calls' };
          }

          for (let index = 0; index < pendingTurns.length; index++) {
            const turn = pendingTurns[index];
            const chunk = turn.querySelector('ms-function-call-chunk');
            const input = chunk.querySelector('form.input-form input');
            const sendButton = chunk.querySelector('form.input-form button[type="submit"]');

            const payload = Array.isArray(responsesByTurnIdOrOrder)
              ? responsesByTurnIdOrOrder[index]
              : (responsesByTurnIdOrOrder[turn.id] ?? responsesByTurnIdOrOrder[String(index)]);
            const serialized = typeof payload === 'string' ? payload : JSON.stringify(payload ?? {});

            input.scrollIntoView({ block: 'center' });
            input.click();
            input.focus();
            input.select();
            const execOk = document.execCommand('insertText', false, serialized);
            if (!execOk || input.value !== serialized) {
              const setter = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')?.set;
              if (setter) setter.call(input, serialized);
              else input.value = serialized;
              input.dispatchEvent(new InputEvent('input', { bubbles: true, inputType: 'insertText', data: serialized }));
              input.dispatchEvent(new Event('change', { bubbles: true }));
            }

            const enabled = await waitUntil(
              () => sendButton.getAttribute('aria-disabled') === 'false' && !sendButton.classList.contains('invalid'),
              5000,
              30);
            if (!enabled) {
              return { ok: false, error: 'send_button_did_not_enable', index, turnId: turn.id || '' };
            }
          }

          for (let index = 0; index < pendingTurns.length - 1; index++) {
            const stopEditingButton = pendingTurns[index].querySelector('button[aria-label="Stop editing"]');
            if (stopEditingButton && stopEditingButton.getAttribute('aria-disabled') !== 'true') {
              stopEditingButton.click();
              await sleep(250);
            }
          }

          const lastPendingTurn = pendingTurns[pendingTurns.length - 1];
          const lastSend = lastPendingTurn.querySelector('ms-function-call-chunk form.input-form button[type="submit"]');
          const turnsCountBeforeSubmit = document.querySelectorAll('ms-chat-turn').length;
          for (const submittedTurn of pendingTurns) {
            submittedTurn.dataset.mchSubmitted = '1';
            for (const submittedChunk of submittedTurn.querySelectorAll('ms-function-call-chunk')) {
              submittedChunk.dataset.mchSubmitted = '1';
            }
          }

          lastSend.click();

          await waitUntil(() => {
            if (!lastSend.isConnected
              || !lastPendingTurn.querySelector('ms-function-call-chunk form.input-form button[type="submit"]')
              || lastSend.disabled
              || lastSend.getAttribute('aria-disabled') === 'true') {
              return true;
            }
            const runButton = document.querySelector('ms-run-button button');
            const runButtonText = (runButton?.innerText || '').trim();
            if (runButtonText.includes('Stop') || runButtonText.includes('progress_activity')) {
              return true;
            }
            return document.querySelectorAll('ms-chat-turn').length > turnsCountBeforeSubmit;
          }, 2500, 40);

          return { ok: true, submittedCount: pendingTurns.length, turnsCountBeforeSubmit };
        }
        """;

    const string ReadStreamSnapshotFunctionJs = """
        function readStreamSnapshot(baselineTurnCount, expandThoughts) {
          function readPendingFunctionCalls() {
            const turns = Array.from(document.querySelectorAll('ms-chat-turn'));
            const pending = [];
            for (let index = Math.max(0, baselineTurnCount); index < turns.length; index++) {
              const turn = turns[index];
              if (turn.dataset.mchSubmitted === '1') continue;
              const chunk = turn.querySelector('ms-function-call-chunk');
              if (!chunk || chunk.dataset.mchSubmitted === '1') continue;
              const submitButton = chunk.querySelector('form.input-form button[type="submit"]');
              if (!submitButton) continue;

              const name = chunk.querySelector('mat-panel-title .title-text')?.textContent?.trim() || '';
              const rawArgsText = chunk.querySelector('pre code')?.textContent || '{}';
              let parseError = null;
              try {
                JSON.parse(rawArgsText);
              } catch (error) {
                parseError = String(error);
              }
              pending.push({ turnIndex: index, turnId: turn.id || null, name, rawArgsText, parseError });
            }
            return pending;
          }

          function extractCleanTurnMarkdown(turnElement) {
            const roots = Array.from(turnElement.querySelectorAll('ms-text-chunk ms-cmark-node'))
              .filter(node => !node.parentElement?.closest('ms-cmark-node'));
            if (roots.length === 0) return '';

            function collectDirectListItems(listNode) {
              const items = [];
              for (const child of Array.from(listNode.children)) {
                const childTag = child.tagName?.toLowerCase() || '';
                if (childTag === 'li') {
                  items.push(child);
                } else if (childTag === 'ms-cmark-node') {
                  for (const nested of Array.from(child.children)) {
                    if (nested.tagName?.toLowerCase() === 'li') items.push(nested);
                  }
                }
              }
              return items;
            }

            const stripDash = text => text.trim().replace(/^-\s+/, '');

            function walk(node) {
              if (node.nodeType === Node.TEXT_NODE) return node.nodeValue || '';
              if (node.nodeType !== Node.ELEMENT_NODE) return '';

              const tag = node.tagName.toLowerCase();
              if (tag === 'ms-code-block') {
                const rawLang = node.getAttribute('data-test-language')
                  || node.querySelector('.language-label, .code-block-header span, .mat-mdc-chip')?.textContent?.trim()
                  || '';
                const lang = rawLang.trim().split(/\s+/)[0] || '';
                const code = node.querySelector('pre code')?.textContent || node.querySelector('pre')?.textContent || '';
                return '\n```' + lang + '\n' + code.replace(/\n$/, '') + '\n```\n';
              }
              if (tag === 'pre') {
                const codeEl = node.querySelector('code');
                const codeText = codeEl?.textContent || node.textContent || '';
                const match = (codeEl?.className || '').match(/(?:language|lang)-([^\s]+)/i);
                return '\n```' + (match ? match[1] : '') + '\n' + codeText.replace(/\n$/, '') + '\n```\n';
              }
              if (tag === 'ms-katex') {
                return node.querySelector('annotation[encoding="application/x-tex"]')?.textContent
                  || node.querySelector('.katex-html')?.textContent
                  || node.textContent || '';
              }
              if (tag === 'br') return '\n';

              if (tag === 'ol' || tag === 'ul') {
                const items = collectDirectListItems(node);
                if (items.length === 0) return Array.from(node.childNodes).map(walk).join('') + '\n';
                const parsedStart = Number.parseInt(node.getAttribute('start') || '1', 10);
                let itemIndex = Number.isFinite(parsedStart) ? parsedStart : 1;
                const lines = [];
                for (const item of items) {
                  const content = stripDash(Array.from(item.childNodes).map(walk).join(''));
                  if (content.length > 0) {
                    lines.push(tag === 'ol' ? (itemIndex++ + '. ' + content) : ('- ' + content));
                  }
                }
                return lines.length > 0 ? lines.join('\n') + '\n\n' : '';
              }

              const inner = Array.from(node.childNodes).map(walk).join('');
              if (tag === 'span' && node.classList.contains('inline-code')) return '`' + inner + '`';
              if (tag === 'code' && !node.closest('pre') && !node.closest('span.inline-code')) return '`' + inner + '`';
              if (tag === 'strong' || tag === 'b') return '**' + inner + '**';
              if (tag === 'em' || tag === 'i') return '*' + inner + '*';
              if (tag === 'p') return inner + '\n\n';
              if (tag === 'li') {
                const parentList = node.parentElement?.tagName?.toLowerCase() === 'ms-cmark-node'
                  ? node.parentElement.parentElement?.tagName?.toLowerCase() || ''
                  : node.parentElement?.tagName?.toLowerCase() || '';
                return (parentList === 'ol' || parentList === 'ul') ? inner.trim() + '\n' : '- ' + stripDash(inner) + '\n';
              }
              if (/^h[1-6]$/.test(tag)) return '#'.repeat(Number(tag[1])) + ' ' + inner + '\n\n';
              return inner;
            }

            return roots.map(walk).join('\n\n').replace(/\n{3,}/g, '\n\n').trim();
          }

          const runButton = document.querySelector('ms-run-button button');
          const runButtonText = (runButton?.innerText || '').trim();
          const isRunningButton = runButtonText.includes('Stop')
            || runButtonText.includes('progress_activity')
            || !!runButton?.classList?.contains('stoppable')
            || (runButton?.getAttribute('aria-label') || '').includes('Stop');
          const hasThinkingMark = !!document.querySelector('ms-thinking-mark');
          const hasGeneratingCode = !!document.querySelector('ms-code-block .container.generating');

          const turns = Array.from(document.querySelectorAll('ms-chat-turn'));
          const pendingCalls = readPendingFunctionCalls();
          const newTurns = turns.slice(Math.max(0, baselineTurnCount));
          const thoughtTexts = [];
          let latestAnswerTurn = null;
          let errorText = null;

          for (const turn of newTurns) {
            const errorEl = turn.querySelector('.model-error');
            if (errorEl && errorEl.innerText.trim()) errorText = errorEl.innerText.trim();

            if (turn.classList.contains('thought-activity-host')) {
              const steps = turn.querySelector('ms-agent-activity-steps');
              if (steps) {
                if (expandThoughts) {
                  const header = steps.querySelector('button.steps-header');
                  if (header && header.getAttribute('aria-expanded') !== 'true') header.click();
                }
                const items = Array.from(steps.querySelectorAll('.step-item')).map(item => {
                  const title = item.querySelector('.tool-primary')?.innerText?.trim() || '';
                  const detail = item.querySelector('ms-conversation-markdown.thought-detail-text')?.innerText?.trim() || '';
                  return title && detail ? `${title}\n${detail}` : (title || detail);
                }).filter(Boolean);
                if (items.length > 0) thoughtTexts.push(items.join('\n\n'));
              }
              continue;
            }

            if (turn.querySelector('[data-turn-role="Model"]') && turn.querySelector('ms-text-chunk')) {
              latestAnswerTurn = turn;
            }
          }

          const hasTurnStreamingChrome = !!latestAnswerTurn?.querySelector('.streaming, .generating, mat-progress-spinner, ms-thinking-mark');
          if (!errorText && !isRunningButton && !hasThinkingMark && !hasGeneratingCode && !hasTurnStreamingChrome && pendingCalls.length === 0) {
            const toastText = document.querySelector('mat-snack-bar-container')?.innerText?.trim() || '';
            if (toastText.length > 0 && /(error|fail|quota|limit|exceed|thought_signature|missing|invalid|denied|block|unavailable|timeout|wrong|unable)/i.test(toastText)) {
              errorText = toastText;
            }
          }

          const answerMarkdown = latestAnswerTurn ? extractCleanTurnMarkdown(latestAnswerTurn) : '';
          const hasFinishedChrome = !!latestAnswerTurn?.querySelector('.turn-action-strip-timer, button.copy-turn-button');
          const rawTokenText = document.querySelector('ms-token-count')?.innerText?.trim() || '';
          const tokenMatch = rawTokenText.match(/([\d,.]+)\s*tokens/i);
          const tokenCount = tokenMatch ? Number(tokenMatch[1].replace(/[,.]/g, '')) : null;

          let status = 'idle';
          if (isRunningButton || hasThinkingMark || hasGeneratingCode || hasTurnStreamingChrome) {
            status = 'streaming';
          } else if (pendingCalls.length > 0) {
            status = 'waiting_function_call';
          } else if (errorText) {
            status = 'error';
          } else if (latestAnswerTurn && hasFinishedChrome) {
            status = 'completed';
          } else if (newTurns.length > 0) {
            status = 'streaming';
          }

          return {
            status,
            turnsCount: turns.length,
            thoughtText: thoughtTexts.join('\n\n'),
            answerMarkdown,
            tokenCount,
            rawTokenText,
            pendingCalls,
            errorText
          };
        }
        """;

    internal const string StopGenerationJs = """
        (() => {
          const runButton = document.querySelector('ms-run-button button');
          const runButtonText = (runButton?.innerText || '').trim();
          const isRunning = runButtonText.includes('Stop')
            || runButtonText.includes('progress_activity')
            || !!runButton?.classList?.contains('stoppable');
          if (runButton && isRunning) {
            runButton.click();
            return { ok: true, clicked: true };
          }
          return { ok: true, clicked: false };
        })()
        """;

    internal const string ReadTurnsCountJs = "() => document.querySelectorAll('ms-chat-turn').length";

    internal const string RerunLastModelTurnJs = """
        (async () => {
          const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
          const turns = Array.from(document.querySelectorAll('ms-chat-turn'));
          const lastTurn = turns.length > 0 ? turns[turns.length - 1] : null;
          const hasModelError = !!lastTurn?.querySelector('.model-error');
          const turnsCountBefore = hasModelError ? Math.max(0, turns.length - 1) : turns.length;
          const selector = 'button[aria-label*="Rerun"], button[aria-label*="Retry"], button[mattooltip*="Rerun"]';
          const rerunButton = lastTurn?.querySelector(selector) || document.querySelector(`mat-snack-bar-container ${selector}`);
          if (!rerunButton || rerunButton.disabled || rerunButton.getAttribute('aria-disabled') === 'true') {
            return { ok: false, turnsCountBefore };
          }

          rerunButton.click();
          const started = performance.now();
          while (performance.now() - started < 2000) {
            const runButton = document.querySelector('ms-run-button button');
            const runButtonText = (runButton?.innerText || '').trim();
            const isRunning = runButtonText.includes('Stop')
              || runButtonText.includes('progress_activity')
              || !!runButton?.classList?.contains('stoppable');
            const stillHasError = !!lastTurn?.isConnected && !!lastTurn.querySelector('.model-error');
            if (isRunning || (hasModelError && !stillHasError)) break;
            await sleep(40);
          }

          return { ok: true, turnsCountBefore };
        })()
        """;

    /// <summary>Builds a JavaScript call that types prompt text via <c>execCommand('insertText')</c> and clicks AI Studio's run button.</summary>
    /// <param name="promptText">Prompt body to submit.</param>
    /// <returns>Self-invoking async JS expression returning <c>{ ok, error, turnsCountBefore }</c>.</returns>
    internal static string BuildSendPromptScript(string promptText) => $$"""
        (async () => {
          {{SendPromptFunctionJs}}
          return await sendPrompt({{JsonSerializer.Serialize(promptText)}});
        })()
        """;

    /// <summary>Builds a JavaScript call that inserts function responses via <c>execCommand('insertText')</c> and marks submitted nodes with <c>dataset.mchSubmitted</c>.</summary>
    /// <param name="responsesJson">JSON object or array mapping pending turns to serialized tool results.</param>
    /// <returns>Self-invoking async JS expression returning <c>{ ok, submittedCount, turnsCountBeforeSubmit, error }</c>.</returns>
    internal static string BuildSubmitFunctionResponsesScript(string responsesJson) => $$"""
        (async () => {
          {{SubmitFunctionResponsesFunctionJs}}
          return await submitFunctionResponses({{responsesJson}});
        })()
        """;

    /// <summary>Builds a JavaScript call that reads the live turn snapshot without matching global <c>Stop editing</c> buttons.</summary>
    /// <param name="baselineTurnCount">Number of <c>ms-chat-turn</c> elements present prior to submission.</param>
    /// <param name="expandThoughts">True to expand <c>ms-agent-activity-steps</c> headers while polling.</param>
    /// <returns>Self-invoking JS expression returning the structured stream snapshot object.</returns>
    internal static string BuildReadStreamSnapshotScript(int baselineTurnCount, bool expandThoughts) => $$"""
        (() => {
          {{ReadStreamSnapshotFunctionJs}}
          return readStreamSnapshot({{Math.Max(0, baselineTurnCount)}}, {{(expandThoughts ? "true" : "false")}});
        })()
        """;
}
