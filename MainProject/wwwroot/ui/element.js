// Browser DOM primitives and 120-240 Hz local window drag/resize; policy and z-index live in C#.
const NearBottomThresholdPx = 48;
const InteractiveSelector = 'button,input,select,textarea,a,[role="button"],[role="option"],[role="combobox"],[contenteditable="true"],.dw-header-actions,.title-window-controls';
const clamp = (v, min, max) => Math.max(min, Math.min(max, v));
const containsNode = (node, target) => Boolean(node && target && typeof node.contains === 'function' && node.contains(target));

const readDropFile = (file) => new Promise((resolve) => {
    const reader = new FileReader();
    reader.onload = () => {
        const raw = typeof reader.result === 'string' ? reader.result : '', comma = raw.indexOf(',');
        resolve({ name: file.name || '', mimeType: file.type || '', base64: comma >= 0 ? raw.slice(comma + 1) : '', sizeBytes: file.size || 0 });
    };
    reader.onerror = () => resolve(null);
    reader.readAsDataURL(file);
});

function clampWindowRect(rect, vw, vh, minW, minH) {
    const hasW = Number.isFinite(vw) && vw > 0, hasH = Number.isFinite(vh) && vh > 0;
    const width = hasW ? clamp(rect.width, Math.min(minW, vw), vw) : Math.max(minW, rect.width);
    const height = hasH ? clamp(rect.height, Math.min(minH, vh), vh) : Math.max(minH, rect.height);
    const maxX = hasW ? Math.max(0, vw - width) : Math.max(0, rect.x);
    const maxY = hasH ? Math.max(0, vh - height) : Math.max(0, rect.y);
    return { x: clamp(Number.isFinite(rect.x) ? rect.x : 0, 0, maxX), y: clamp(Number.isFinite(rect.y) ? rect.y : 0, 0, maxY), width, height };
}

function resizeWindowRect(start, edge, dx, dy, vw, vh, minW, minH) {
    let { x, y, width, height } = start;
    const right = x + width, bottom = y + height;
    if (edge === 'e' || edge === 'ne' || edge === 'se') width = clamp(start.width + dx, minW, Math.max(minW, (vw > 0 ? vw : right + Math.max(0, dx)) - x));
    if (edge === 's' || edge === 'se' || edge === 'sw') height = clamp(start.height + dy, minH, Math.max(minH, (vh > 0 ? vh : bottom + Math.max(0, dy)) - y));
    if (edge === 'w' || edge === 'nw' || edge === 'sw') { x = Math.max(0, right - clamp(start.width - dx, minW, Math.max(minW, right))); width = right - x; }
    if (edge === 'n' || edge === 'ne' || edge === 'nw') { y = Math.max(0, bottom - clamp(start.height - dy, minH, Math.max(minH, bottom))); height = bottom - y; }
    return clampWindowRect({ x, y, width, height }, vw, vh, minW, minH);
}

export function bind(element) {
    if (!element?.isConnected) throw new Error('The component element is not attached.');
    return {
        bounds() {
            const rect = element.getBoundingClientRect();
            return { x: rect.x, y: rect.y, width: rect.width, height: rect.height, viewportWidth: innerWidth, viewportHeight: innerHeight };
        },
        position(x, y, mode) { element.style.position = mode; element.style.left = `${x}px`; element.style.top = `${y}px`; },
        focus(preventScroll) { element.focus?.({ preventScroll: Boolean(preventScroll) }); },
        setPointerCapture(pointerId) { try { element.setPointerCapture?.(pointerId); } catch { /* Ignore inactive pointer. */ } },
        releasePointerCapture(pointerId) { try { if (element.hasPointerCapture?.(pointerId)) element.releasePointerCapture(pointerId); } catch { /* Ignore inactive pointer. */ } },
        scrollState() {
            const distanceFromBottom = Math.max(0, element.scrollHeight - element.scrollTop - element.clientHeight);
            return { scrollTop: element.scrollTop, scrollHeight: element.scrollHeight, clientHeight: element.clientHeight, distanceFromBottom, isNearBottom: distanceFromBottom <= NearBottomThresholdPx };
        },
        scrollToBottom(smooth) { element.scrollTo({ top: element.scrollHeight, behavior: smooth ? 'smooth' : 'auto' }); },
        syncTextareaHeight(maxHeight) {
            element.style.height = 'auto';
            const rawHeight = element.scrollHeight, capped = maxHeight > 0 && rawHeight > maxHeight;
            const height = capped ? maxHeight : rawHeight;
            element.style.height = `${height}px`;
            element.style.overflowY = capped ? 'auto' : 'hidden';
            return height;
        },
        attachWindowGestures(dotNetRef) {
            let active = null;
            const applyRect = (r) => {
                element.style.transform = 'none';
                element.style.left = `${r.x}px`;
                element.style.top = `${r.y}px`;
                element.style.width = `${r.width}px`;
                element.style.height = `${r.height}px`;
            };
            const onPointerDown = (event) => {
                if (event.button !== 0 || active || element.dataset.dwMaximized === 'true') return;
                const target = event.target instanceof Element ? event.target : null;
                if (!target) return;
                const resizeEl = target.closest('[data-resize-handle]');
                let edge = '';
                if (resizeEl && resizeEl.closest('[data-dw-frame="true"]') === element && element.dataset.dwResizable === 'true') {
                    edge = resizeEl.dataset.resizeHandle || '';
                } else {
                    const dragEl = target.closest('[data-drag-handle="true"]');
                    if (!dragEl || dragEl.closest('[data-dw-frame="true"]') !== element || element.dataset.dwDraggable !== 'true' || target.closest(InteractiveSelector)) return;
                }
                event.preventDefault();
                const rect = element.getBoundingClientRect();
                const start = { x: rect.left, y: rect.top, width: rect.width, height: rect.height };
                active = { pointerId: event.pointerId, startX: event.clientX, startY: event.clientY, start, current: start, edge };
                element.classList.add('dw-interacting');
                applyRect(start);
                try { element.setPointerCapture?.(event.pointerId); } catch { /* Ignore inactive pointer. */ }
            };
            const onPointerMove = (event) => {
                if (!active || event.pointerId !== active.pointerId) return;
                const dx = event.clientX - active.startX, dy = event.clientY - active.startY;
                const minW = Number(element.dataset.dwMinW) || 120, minH = Number(element.dataset.dwMinH) || 80;
                active.current = active.edge
                    ? resizeWindowRect(active.start, active.edge, dx, dy, innerWidth, innerHeight, minW, minH)
                    : clampWindowRect({ ...active.start, x: active.start.x + dx, y: active.start.y + dy }, innerWidth, innerHeight, minW, minH);
                applyRect(active.current);
            };
            const finish = (event) => {
                if (!active || event.pointerId !== active.pointerId) return;
                const done = active;
                active = null;
                element.classList.remove('dw-interacting');
                try { if (element.hasPointerCapture?.(done.pointerId)) element.releasePointerCapture(done.pointerId); } catch { /* Ignore inactive pointer. */ }
                dotNetRef.invokeMethodAsync('OnWindowGestureCompleted', done.current.x, done.current.y, done.current.width, done.current.height).catch(() => {});
            };
            const events = [['pointerdown', onPointerDown], ['pointermove', onPointerMove], ['pointerup', finish], ['pointercancel', finish]];
            for (const [name, fn] of events) element.addEventListener(name, fn);
            return { dispose() { for (const [name, fn] of events) element.removeEventListener(name, fn); } };
        },
        attachFileDrop(dotNetRef) {
            const onDragOver = (event) => { event.preventDefault(); if (event.dataTransfer) event.dataTransfer.dropEffect = 'copy'; };
            const onDrop = async (event) => {
                event.preventDefault();
                const files = Array.from(event.dataTransfer?.files ?? []);
                if (files.length === 0) return;
                const payloads = (await Promise.all(files.map(readDropFile))).filter(Boolean);
                if (payloads.length > 0) dotNetRef.invokeMethodAsync('OnFilesDropped', payloads).catch(() => {});
            };
            element.addEventListener('dragover', onDragOver);
            element.addEventListener('drop', onDrop);
            return { dispose() { element.removeEventListener('dragover', onDragOver); element.removeEventListener('drop', onDrop); } };
        },
        preventDefaultKeys(keys, allowShift) {
            const blocked = new Set(keys ?? []);
            const onKeyDown = (event) => {
                if (blocked.has(event.key) && !(allowShift && event.shiftKey) && !event.isComposing) event.preventDefault();
            };
            element.addEventListener('keydown', onKeyDown);
            return { dispose() { element.removeEventListener('keydown', onKeyDown); } };
        }
    };
}

export function observeViewport(dotNetRef) {
    let active = true, scheduled = false;
    const events = ['resize', 'scroll', 'blur'];
    const changed = () => {
        if (!active || scheduled) return;
        scheduled = true;
        requestAnimationFrame(() => { scheduled = false; if (active) dotNetRef.invokeMethodAsync('ViewportChanged').catch(() => {}); });
    };
    for (const event of events) window.addEventListener(event, changed);
    return { dispose() { active = false; for (const event of events) window.removeEventListener(event, changed); } };
}

export function observeOutsidePointerDown(surface, anchor, dotNetRef) {
    let active = true;
    const onPointerDown = (event) => {
        if (!active || containsNode(surface, event.target) || containsNode(anchor, event.target)) return;
        dotNetRef.invokeMethodAsync('OutsidePointerDown').catch(() => {});
    };
    document.addEventListener('pointerdown', onPointerDown, true);
    return { dispose() { active = false; document.removeEventListener('pointerdown', onPointerDown, true); } };
}
