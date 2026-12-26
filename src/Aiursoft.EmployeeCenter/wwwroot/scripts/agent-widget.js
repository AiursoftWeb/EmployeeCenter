(() => {
    'use strict';

    const STORAGE_KEY = 'employeecenter.floatingAssistant.v1';

    function resolveSameOriginUrl(rawUrl) {
        if (!rawUrl || typeof rawUrl !== 'string') return null;
        try {
            const parsed = new URL(rawUrl, window.location.origin);
            if (parsed.origin !== window.location.origin) return null;
            if (!['http:', 'https:'].includes(parsed.protocol)) return null;
            return parsed.href;
        } catch {
            return null;
        }
    }

    /**
     * Security post-processor for rendered AI assistant HTML:
     * 1. Strips all non-same-origin <img> and <source> tags (preventing tracking pixels/IP leakage).
     * 2. Hardens same-origin images with referrerpolicy="no-referrer" and lazy loading.
     * 3. Strips non-http(s) links and enforces target="_blank" rel="noopener noreferrer nofollow" on external links.
     */
    function sanitizeRenderedAssistantHtml(fragment) {
        for (const img of Array.from(fragment.querySelectorAll('img'))) {
            img.removeAttribute('srcset');
            img.removeAttribute('sizes');
            img.removeAttribute('ping');
            const safeSrc = resolveSameOriginUrl(img.getAttribute('src'));
            if (!safeSrc) {
                img.remove();
            } else {
                img.setAttribute('src', safeSrc);
                img.setAttribute('referrerpolicy', 'no-referrer');
                img.setAttribute('loading', 'lazy');
            }
        }

        for (const source of Array.from(fragment.querySelectorAll('source'))) {
            source.removeAttribute('srcset');
            const safeSrc = resolveSameOriginUrl(source.getAttribute('src'));
            if (!safeSrc) {
                source.remove();
            } else {
                source.setAttribute('src', safeSrc);
            }
        }

        for (const anchor of Array.from(fragment.querySelectorAll('a'))) {
            const rawHref = anchor.getAttribute('href');
            if (!rawHref) continue;
            try {
                const parsed = new URL(rawHref, window.location.origin);
                if (!['http:', 'https:'].includes(parsed.protocol)) {
                    anchor.removeAttribute('href');
                    anchor.removeAttribute('target');
                    anchor.removeAttribute('rel');
                    continue;
                }
                if (parsed.origin !== window.location.origin) {
                    anchor.setAttribute('href', parsed.href);
                    anchor.setAttribute('target', '_blank');
                    anchor.setAttribute('rel', 'noopener noreferrer nofollow');
                }
            } catch {
                anchor.removeAttribute('href');
                anchor.removeAttribute('target');
                anchor.removeAttribute('rel');
            }
        }
    }

    function renderMarkdownSafe(target, markdownText) {
        try {
            const renderFn = window.AiursoftMarkdownUi?.renderMarkdown;
            if (typeof renderFn !== 'function') throw new Error('Markdown renderer unavailable');
            const template = document.createElement('template');
            template.innerHTML = renderFn(markdownText || '');
            sanitizeRenderedAssistantHtml(template.content);
            target.style.whiteSpace = '';
            target.replaceChildren(template.content);
            if (typeof window.AiursoftMarkdownUi?.initializeMarkdownReader === 'function') {
                const isDark = document.documentElement.getAttribute('data-bs-theme') === 'dark' ||
                    document.body.getAttribute('data-theme') === 'dark';
                window.AiursoftMarkdownUi.initializeMarkdownReader({
                    container: target,
                    mermaidTheme: isDark ? 'dark' : 'default',
                    openLinksInNewTab: false
                }).catch(() => {});
            }
        } catch {
            target.style.whiteSpace = 'pre-wrap';
            target.textContent = markdownText || '';
        }
    }

    window.EmployeeCenterAssistant = {
        sanitizeRenderedAssistantHtml,
        renderMarkdownSafe
    };

    function readState() {
        try {
            return JSON.parse(sessionStorage.getItem(STORAGE_KEY) || '{}') || {};
        } catch {
            return {};
        }
    }

    function writeState(patch) {
        try {
            const current = readState();
            sessionStorage.setItem(STORAGE_KEY, JSON.stringify({ ...current, ...patch }));
        } catch {
            // Ignore storage errors in private browsing mode.
        }
    }

    function attachAssistantController(config) {
        const {
            isFloating,
            root,
            panel,
            backdrop,
            toggleBtn,
            minimizeBtn,
            expandBtn,
            historyBtn,
            historyPopover,
            historyBadge,
            historyList,
            historyEmpty,
            newBtn,
            viewport,
            welcome,
            chatContainer,
            liveIndicator,
            statusBanner,
            form,
            input,
            sendBtn,
            cancelBtn,
            initialConversationId
        } = config;

        if (!form || !input || !chatContainer) return;

        const ds = form.dataset;
        const csrfInput = form.querySelector('input[name="__RequestVerificationToken"]');
        let currentConversationId = initialConversationId || readState().conversationId || null;
        let isOpen = !isFloating;
        let isExpanded = false;
        let isBusy = false;
        let pollTimer = null;
        let pollAbortController = null;
        let activeEventSource = null;
        let streamingEl = null;
        let streamingBubbleEl = null;
        let streamingText = '';
        let streamingRenderScheduled = false;
        let pollGeneration = 0;
        let lastVersion = -1;
        let lastSubmittedPrompt = '';

        function getCsrfToken() {
            return csrfInput ? csrfInput.value : '';
        }

        function createRetryIconSvg() {
            const ns = 'http://www.w3.org/2000/svg';
            const svg = document.createElementNS(ns, 'svg');
            svg.setAttribute('viewBox', '0 0 16 16');
            svg.setAttribute('fill', 'none');
            const path = document.createElementNS(ns, 'path');
            path.setAttribute('d', 'M13.2 8A5.2 5.2 0 1 1 11.7 4.3M13.2 2.8V5.6H10.4');
            path.setAttribute('stroke', 'currentColor');
            path.setAttribute('stroke-width', '1.5');
            path.setAttribute('stroke-linecap', 'round');
            path.setAttribute('stroke-linejoin', 'round');
            svg.append(path);
            return svg;
        }

        function createDownArrowIconSvg() {
            const ns = 'http://www.w3.org/2000/svg';
            const svg = document.createElementNS(ns, 'svg');
            svg.setAttribute('viewBox', '0 0 16 16');
            svg.setAttribute('fill', 'none');
            const path = document.createElementNS(ns, 'path');
            path.setAttribute('d', 'M8 3.2V12.2M4.3 8.8L8 12.5L11.7 8.8');
            path.setAttribute('stroke', 'currentColor');
            path.setAttribute('stroke-width', '1.6');
            path.setAttribute('stroke-linecap', 'round');
            path.setAttribute('stroke-linejoin', 'round');
            svg.append(path);
            return svg;
        }

        let scrollBottomBtn = null;
        if (viewport) {
            scrollBottomBtn = document.createElement('button');
            scrollBottomBtn.type = 'button';
            scrollBottomBtn.className = 'ec-scroll-bottom-btn';
            scrollBottomBtn.hidden = true;
            scrollBottomBtn.setAttribute('aria-label', 'Scroll to bottom');
            scrollBottomBtn.append(createDownArrowIconSvg());
            scrollBottomBtn.addEventListener('click', () => {
                viewport.scrollTo({ top: viewport.scrollHeight, behavior: 'smooth' });
                scrollBottomBtn.hidden = true;
            });
            viewport.insertAdjacentElement('afterend', scrollBottomBtn);
            viewport.addEventListener('scroll', () => syncScrollBottomBtn(), { passive: true });
        }

        function isNearBottom() {
            if (!viewport) return true;
            return viewport.scrollHeight - viewport.scrollTop - viewport.clientHeight < 88;
        }

        function syncScrollBottomBtn() {
            if (!viewport || !scrollBottomBtn) return;
            const dist = viewport.scrollHeight - viewport.scrollTop - viewport.clientHeight;
            scrollBottomBtn.hidden = dist <= 120;
        }

        function showStatusError(text, showRetry = false) {
            if (!statusBanner) return;
            statusBanner.replaceChildren();
            if (!text) {
                statusBanner.hidden = true;
                return;
            }
            const textSpan = document.createElement('span');
            textSpan.className = 'ec-assistant-status-text';
            textSpan.textContent = text;
            statusBanner.append(textSpan);
            if (showRetry && lastSubmittedPrompt && !isBusy) {
                const retryBtn = document.createElement('button');
                retryBtn.type = 'button';
                retryBtn.className = 'ec-assistant-retry-btn';
                retryBtn.setAttribute('aria-label', 'Retry');
                retryBtn.title = 'Retry';
                retryBtn.append(createRetryIconSvg());
                retryBtn.addEventListener('click', () => {
                    const prompt = lastSubmittedPrompt;
                    if (!prompt || isBusy) return;
                    void sendPrompt(prompt);
                });
                statusBanner.append(retryBtn);
            }
            statusBanner.hidden = false;
        }

        function createCheckIconSvg() {
            const ns = 'http://www.w3.org/2000/svg';
            const svg = document.createElementNS(ns, 'svg');
            svg.setAttribute('viewBox', '0 0 16 16');
            svg.setAttribute('fill', 'none');
            const path = document.createElementNS(ns, 'path');
            path.setAttribute('d', 'M3.5 8.4L6.6 11.4L12.5 4.8');
            path.setAttribute('stroke', 'currentColor');
            path.setAttribute('stroke-width', '1.8');
            path.setAttribute('stroke-linecap', 'round');
            path.setAttribute('stroke-linejoin', 'round');
            svg.append(path);
            return svg;
        }

        function createWarnIconSvg() {
            const ns = 'http://www.w3.org/2000/svg';
            const svg = document.createElementNS(ns, 'svg');
            svg.setAttribute('viewBox', '0 0 16 16');
            svg.setAttribute('fill', 'none');
            const line = document.createElementNS(ns, 'path');
            line.setAttribute('d', 'M8 4.4V8.8');
            line.setAttribute('stroke', 'currentColor');
            line.setAttribute('stroke-width', '1.8');
            line.setAttribute('stroke-linecap', 'round');
            const dot = document.createElementNS(ns, 'circle');
            dot.setAttribute('cx', '8');
            dot.setAttribute('cy', '11.4');
            dot.setAttribute('r', '1');
            dot.setAttribute('fill', 'currentColor');
            svg.append(line, dot);
            return svg;
        }

        function extractEcTimelineSteps(events, isLive) {
            const steps = [];
            const byCallId = new Map();
            for (const ev of events || []) {
                if (!ev || !ev.ToolName) continue;
                const callId = typeof ev.ToolCallId === 'string' && ev.ToolCallId ? ev.ToolCallId : null;
                let step = callId ? byCallId.get(callId) : null;
                if (!step && ev.Kind === 'ToolExecution') {
                    for (let i = steps.length - 1; i >= 0; i--) {
                        if (steps[i].status === 'active' && steps[i].toolName === ev.ToolName) {
                            step = steps[i];
                            break;
                        }
                    }
                }
                if (!step) {
                    step = {
                        toolName: ev.ToolName,
                        status: isLive ? 'active' : 'done'
                    };
                    steps.push(step);
                    if (callId) byCallId.set(callId, step);
                }
                if (ev.Status === 'Started' || ev.Status === 'Proposed') {
                    step.status = isLive ? 'active' : 'done';
                } else if (ev.Status === 'Succeeded') {
                    step.status = 'done';
                } else if (ev.Status === 'Failed' || ev.Status === 'Deferred') {
                    step.status = 'warn';
                }
            }
            return steps;
        }

        function renderEcTimelineList(steps, activeTrailingText = null) {
            const list = document.createElement('ol');
            list.className = 'ec-timeline';
            for (const step of steps) {
                const li = document.createElement('li');
                li.className = `ec-timeline-step is-${step.status}`;
                const dot = document.createElement('span');
                dot.className = 'ec-timeline-dot';
                if (step.status === 'done') {
                    dot.append(createCheckIconSvg());
                } else if (step.status === 'warn') {
                    dot.append(createWarnIconSvg());
                } else {
                    const spinner = document.createElement('span');
                    spinner.className = 'ec-timeline-spinner';
                    dot.append(spinner);
                }
                const label = document.createElement('span');
                label.className = 'ec-timeline-text';
                label.textContent = step.toolName.replace(/_/g, ' ');
                li.append(dot, label);
                list.append(li);
            }
            if (activeTrailingText) {
                const li = document.createElement('li');
                li.className = 'ec-timeline-step is-active';
                const dot = document.createElement('span');
                dot.className = 'ec-timeline-dot';
                const spinner = document.createElement('span');
                spinner.className = 'ec-timeline-spinner';
                dot.append(spinner);
                const label = document.createElement('span');
                label.className = 'ec-timeline-text';
                label.textContent = activeTrailingText;
                li.append(dot, label);
                list.append(li);
            }
            return list;
        }

        function createEcCompletedTrail(events) {
            const steps = extractEcTimelineSteps(events, false);
            if (steps.length === 0) return null;

            const details = document.createElement('details');
            details.className = 'ec-trail-details';

            const summary = document.createElement('summary');
            summary.className = 'ec-trail-summary';

            const label = document.createElement('span');
            label.textContent = `${ds.toolsUsed || 'Tools'} (${steps.length})`;

            const ns = 'http://www.w3.org/2000/svg';
            const chevron = document.createElementNS(ns, 'svg');
            chevron.setAttribute('viewBox', '0 0 16 16');
            chevron.setAttribute('fill', 'none');
            chevron.setAttribute('class', 'ec-trail-chevron');
            const chevPath = document.createElementNS(ns, 'path');
            chevPath.setAttribute('d', 'M4.5 6.2L8 9.7L11.5 6.2');
            chevPath.setAttribute('stroke', 'currentColor');
            chevPath.setAttribute('stroke-width', '1.5');
            chevPath.setAttribute('stroke-linecap', 'round');
            chevPath.setAttribute('stroke-linejoin', 'round');
            chevron.append(chevPath);

            summary.append(label, chevron);
            details.append(summary);

            const body = document.createElement('div');
            body.className = 'ec-trail-body';
            body.append(renderEcTimelineList(steps));
            details.append(body);
            return details;
        }

        function setLive(visible, text, activeEvents = null) {
            if (!liveIndicator) return;
            if (!visible) {
                liveIndicator.hidden = true;
                liveIndicator.replaceChildren();
                return;
            }
            const steps = extractEcTimelineSteps(activeEvents, true);
            const headRow = document.createElement('div');
            headRow.className = 'ec-assistant-live-head';
            const spinner = document.createElement('span');
            spinner.className = 'ec-assistant-spinner';
            const label = document.createElement('span');
            label.textContent = text || ds.thinking || 'Analyzing...';
            headRow.append(spinner, label);

            if (steps.length > 0) {
                const hasActiveStep = steps.some(s => s.status === 'active');
                const trailing = !hasActiveStep ? (ds.thinking || 'Analyzing...') : null;
                liveIndicator.replaceChildren(headRow, renderEcTimelineList(steps, trailing));
            } else {
                liveIndicator.replaceChildren(headRow);
            }
            liveIndicator.hidden = false;
        }

        function setBusy(busy) {
            isBusy = busy;
            input.disabled = busy;
            if (sendBtn) sendBtn.disabled = busy;
            if (cancelBtn) cancelBtn.hidden = !busy;
        }

        function scrollToBottom(force = false) {
            if (!viewport) return;
            if (force || isNearBottom()) {
                viewport.scrollTop = viewport.scrollHeight;
            }
            syncScrollBottomBtn();
        }

        function closeStream() {
            if (activeEventSource) {
                activeEventSource.close();
                activeEventSource = null;
            }
        }

        function clearStreamingBubble() {
            streamingText = '';
            streamingRenderScheduled = false;
            if (streamingEl) {
                streamingEl.remove();
                streamingEl = null;
                streamingBubbleEl = null;
            }
        }

        function ensureStreamingBubble() {
            if (streamingEl && streamingEl.isConnected) return streamingBubbleEl;
            const row = document.createElement('div');
            row.className = 'ec-assistant-msg-row is-assistant is-streaming';
            row.dataset.streaming = 'true';
            const bubble = document.createElement('div');
            bubble.className = 'ec-assistant-bubble markdown-content';
            row.appendChild(bubble);
            chatContainer.appendChild(row);
            if (welcome) {
                welcome.hidden = true;
            }
            streamingEl = row;
            streamingBubbleEl = bubble;
            return bubble;
        }

        function flushStreamingRender() {
            streamingRenderScheduled = false;
            if (!streamingText) {
                clearStreamingBubble();
                return;
            }
            const bubble = ensureStreamingBubble();
            renderMarkdownSafe(bubble, streamingText);
            scrollToBottom();
        }

        function applyStreamingDelta(delta, reset) {
            if (reset) {
                if (!delta) {
                    clearStreamingBubble();
                    return;
                }
                streamingText = '';
            }
            if (!delta) return;
            streamingText += delta;
            if (!streamingRenderScheduled) {
                streamingRenderScheduled = true;
                window.requestAnimationFrame(flushStreamingRender);
            }
        }

        function stopPolling() {
            pollGeneration++;
            closeStream();
            clearStreamingBubble();
            if (pollTimer) {
                clearTimeout(pollTimer);
                pollTimer = null;
            }
            if (pollAbortController) {
                pollAbortController.abort();
                pollAbortController = null;
            }
        }

        function applySnapshot(snap, targetConversationId, expectedGen) {
            const isStale = () =>
                expectedGen !== pollGeneration ||
                currentConversationId !== targetConversationId ||
                (isFloating && !isOpen);
            if (isStale()) return false;

            if (snap.Version !== lastVersion) {
                lastVersion = snap.Version;
                renderMessages(snap.Messages || []);
            }

            const activeStates = ['Thinking', 'Working'];
            if (activeStates.includes(snap.State)) {
                setBusy(true);
                const latestTool = (snap.ActiveProcessEvents || [])
                    .slice()
                    .reverse()
                    .find(e => e && e.ToolName);
                const statusText = latestTool
                    ? `${ds.working || 'Querying...'} (${latestTool.ToolName})`
                    : (ds.thinking || 'Analyzing...');
                setLive(true, statusText, snap.ActiveProcessEvents);
                if (typeof snap.StreamingText === 'string' && snap.StreamingText.length > streamingText.length) {
                    streamingText = snap.StreamingText;
                    flushStreamingRender();
                } else if (streamingEl && streamingText && !streamingEl.isConnected) {
                    chatContainer.appendChild(streamingEl);
                }
                return true;
            }

            clearStreamingBubble();
            closeStream();
            setBusy(false);
            setLive(false);
            if (snap.State === 'Failed' && snap.ErrorMessage) {
                showStatusError(snap.ErrorMessage, true);
            } else if (snap.State === 'Cancelled') {
                showStatusError(ds.cancelled || 'Stopped.', true);
            } else {
                showStatusError('');
            }
            void loadConversations();
            return false;
        }

        function openStream(targetConversationId, expectedGen) {
            if (!targetConversationId || !ds.stream || typeof window.EventSource !== 'function') return false;
            if (expectedGen !== pollGeneration || currentConversationId !== targetConversationId || (isFloating && !isOpen)) {
                return false;
            }
            closeStream();
            if (pollTimer) {
                clearTimeout(pollTimer);
                pollTimer = null;
            }

            const es = new window.EventSource(`${ds.stream}?conversationId=${encodeURIComponent(targetConversationId)}`);
            activeEventSource = es;

            es.addEventListener('delta', ev => {
                if (expectedGen !== pollGeneration || activeEventSource !== es) return;
                try {
                    const payload = JSON.parse(ev.data);
                    applyStreamingDelta(payload.Text || '', payload.Reset === true);
                } catch {
                    // Ignore malformed delta frames.
                }
            });

            es.addEventListener('snapshot', ev => {
                if (expectedGen !== pollGeneration || activeEventSource !== es) return;
                try {
                    const snap = JSON.parse(ev.data);
                    const stillRunning = applySnapshot(snap, targetConversationId, expectedGen);
                    if (!stillRunning) {
                        closeStream();
                    }
                } catch {
                    // Ignore malformed snapshot frames.
                }
            });

            es.onerror = () => {
                if (expectedGen !== pollGeneration || activeEventSource !== es) return;
                closeStream();
                if (isBusy) {
                    pollTimer = setTimeout(() => pollStatusOnce(targetConversationId, expectedGen), 900);
                }
            };
            return true;
        }

        function startPolling() {
            stopPolling();
            if (!currentConversationId || !ds.status || (isFloating && !isOpen)) {
                return Promise.resolve();
            }
            if (openStream(currentConversationId, pollGeneration)) {
                return Promise.resolve();
            }
            return pollStatusOnce(currentConversationId, pollGeneration);
        }

        function renderMessages(messages) {
            const list = messages || [];
            const hadStreamingEl = Boolean(streamingEl && streamingEl.parentNode === chatContainer);
            if (hadStreamingEl) {
                streamingEl.remove();
            }
            if (welcome) {
                welcome.hidden = list.length > 0 || Boolean(streamingText);
            }
            chatContainer.replaceChildren();

            for (const msg of list) {
                const isUser = msg.Role === 'user';
                const row = document.createElement('div');
                row.className = `ec-assistant-msg-row ${isUser ? 'is-user' : 'is-assistant'}`;

                const bubble = document.createElement('div');
                bubble.className = isUser ? 'ec-assistant-bubble' : 'ec-assistant-bubble markdown-content';
                if (isUser) {
                    bubble.textContent = msg.Content || '';
                } else {
                    const trail = createEcCompletedTrail(msg.ProcessEvents);
                    if (trail) {
                        bubble.appendChild(trail);
                    }
                    const md = document.createElement('div');
                    renderMarkdownSafe(md, msg.Content || '');
                    bubble.appendChild(md);
                }
                row.appendChild(bubble);

                if (!isUser) {
                    const footer = document.createElement('div');
                    footer.className = 'ec-assistant-msg-footer';

                    const copyBtn = document.createElement('button');
                    copyBtn.type = 'button';
                    copyBtn.className = 'ec-assistant-copy-btn';
                    copyBtn.textContent = ds.copy || 'Copy';
                    copyBtn.addEventListener('click', async () => {
                        try {
                            await navigator.clipboard.writeText(msg.Content || '');
                            copyBtn.textContent = ds.copied || 'Copied';
                            setTimeout(() => {
                                copyBtn.textContent = ds.copy || 'Copy';
                            }, 1800);
                        } catch {
                            // Clipboard permission denied.
                        }
                    });
                    footer.appendChild(copyBtn);

                    row.appendChild(footer);
                }

                chatContainer.appendChild(row);
            }

            for (let i = list.length - 1; i >= 0; i--) {
                if (list[i]?.Role === 'user' && typeof list[i].Content === 'string' && list[i].Content.trim()) {
                    lastSubmittedPrompt = list[i].Content.trim();
                    break;
                }
            }

            if (hadStreamingEl && streamingEl && streamingText) {
                chatContainer.appendChild(streamingEl);
            }

            scrollToBottom(false);
        }

        async function loadConversations() {
            if (!ds.conversations) return;
            try {
                const res = await fetch(ds.conversations, { credentials: 'same-origin' });
                if (!res.ok) return;
                const data = await res.json();
                const items = data.Conversations || [];

                if (historyBadge) {
                    if (items.length > 0) {
                        historyBadge.textContent = String(items.length);
                        historyBadge.hidden = false;
                    } else {
                        historyBadge.hidden = true;
                    }
                }

                if (!historyList) return;
                historyList.replaceChildren();
                if (historyEmpty) {
                    historyEmpty.hidden = items.length > 0;
                }

                for (const item of items) {
                    const row = document.createElement('div');
                    row.className = 'ec-assistant-history-item' +
                        (item.ConversationId === currentConversationId ? ' is-current' : '');

                    const selectBtn = document.createElement('button');
                    selectBtn.type = 'button';
                    selectBtn.className = 'ec-assistant-history-select';

                    const titleSpan = document.createElement('span');
                    titleSpan.className = 'ec-assistant-history-title';
                    titleSpan.textContent = item.Title || 'Conversation';

                    const metaSpan = document.createElement('span');
                    metaSpan.className = 'ec-assistant-history-meta';
                    const suffix = item.Active
                        ? (ds.historyThinking || 'Generating...')
                        : `${item.TurnCount} ${ds.turnsLabel || 'turns'}`;
                    metaSpan.textContent = item.ConversationId === currentConversationId
                        ? `${ds.historyCurrent || 'Current'} · ${suffix}`
                        : suffix;

                    selectBtn.append(titleSpan, metaSpan);
                    selectBtn.addEventListener('click', () => {
                        selectConversation(item.ConversationId);
                        if (historyPopover) {
                            historyPopover.hidden = true;
                            historyBtn?.setAttribute('aria-expanded', 'false');
                        }
                    });

                    const delBtn = document.createElement('button');
                    delBtn.type = 'button';
                    delBtn.className = 'ec-assistant-history-del';
                    delBtn.title = ds.historyDelete || 'Remove conversation';
                    delBtn.setAttribute('aria-label', ds.historyDelete || 'Remove conversation');
                    delBtn.textContent = '×';
                    delBtn.addEventListener('click', async (ev) => {
                        ev.stopPropagation();
                        await deleteConversation(item.ConversationId);
                    });

                    row.append(selectBtn, delBtn);
                    historyList.appendChild(row);
                }
            } catch {
                // Ignore transient history refresh failure.
            }
        }

        async function deleteConversation(id) {
            if (!ds.delete) return;
            try {
                await fetch(`${ds.delete}?conversationId=${encodeURIComponent(id)}`, {
                    method: 'POST',
                    credentials: 'same-origin',
                    headers: { 'RequestVerificationToken': getCsrfToken() }
                });
                if (id === currentConversationId) {
                    startNewConversation();
                }
                await loadConversations();
            } catch {
                // Ignore.
            }
        }

        function startNewConversation() {
            stopPolling();
            currentConversationId = null;
            lastVersion = -1;
            lastSubmittedPrompt = '';
            writeState({ conversationId: null });
            setBusy(false);
            setLive(false);
            showStatusError('');
            renderMessages([]);
            loadConversations();
        }

        async function selectConversation(id) {
            stopPolling();
            currentConversationId = id;
            lastVersion = -1;
            writeState({ conversationId: id });
            showStatusError('');
            await startPolling();
            await loadConversations();
        }

        async function pollStatusOnce(targetConversationId, expectedGen) {
            const isStale = () =>
                expectedGen !== pollGeneration ||
                currentConversationId !== targetConversationId ||
                (isFloating && !isOpen);

            if (!targetConversationId || !ds.status || isStale()) return;

            if (pollTimer) {
                clearTimeout(pollTimer);
                pollTimer = null;
            }
            if (pollAbortController) {
                pollAbortController.abort();
            }
            const controller = new AbortController();
            pollAbortController = controller;

            try {
                const res = await fetch(
                    `${ds.status}?conversationId=${encodeURIComponent(targetConversationId)}`,
                    { credentials: 'same-origin', signal: controller.signal });
                if (isStale()) return;

                if (res.status === 404) {
                    stopPolling();
                    currentConversationId = null;
                    writeState({ conversationId: null });
                    setBusy(false);
                    setLive(false);
                    showStatusError(ds.lost || 'Conversation expired.');
                    return;
                }
                if (!res.ok) {
                    if (!isStale()) {
                        pollTimer = setTimeout(() => pollStatusOnce(targetConversationId, expectedGen), 2000);
                    }
                    return;
                }

                const snap = await res.json();
                const stillRunning = applySnapshot(snap, targetConversationId, expectedGen);
                if (stillRunning && !isStale()) {
                    if (!activeEventSource && !openStream(targetConversationId, expectedGen)) {
                        pollTimer = setTimeout(() => pollStatusOnce(targetConversationId, expectedGen), 800);
                    }
                }
            } catch (err) {
                if (err && err.name === 'AbortError') return;
                if (!isStale()) {
                    pollTimer = setTimeout(() => pollStatusOnce(targetConversationId, expectedGen), 2000);
                }
            } finally {
                if (pollAbortController === controller) {
                    pollAbortController = null;
                }
            }
        }

        async function sendPrompt(text, retriedAfterReset = false) {
            const trimmed = (text || '').trim();
            if (!trimmed || (isBusy && !retriedAfterReset)) return;
            lastSubmittedPrompt = trimmed;

            stopPolling();
            const sendGen = pollGeneration;
            const targetConversationId = currentConversationId;

            showStatusError('');
            setBusy(true);
            setLive(true, ds.thinking || 'Analyzing...');
            if (!retriedAfterReset) {
                input.value = '';
                autoResizeTextarea();
            }

            try {
                const res = await fetch(ds.send, {
                    method: 'POST',
                    credentials: 'same-origin',
                    headers: {
                        'Content-Type': 'application/json',
                        'RequestVerificationToken': getCsrfToken()
                    },
                    body: JSON.stringify({
                        Message: trimmed,
                        ConversationId: targetConversationId,
                        CurrentPath: isFloating ? window.location.pathname : null
                    })
                });

                if (pollGeneration !== sendGen) return;

                if (res.status === 404 && targetConversationId) {
                    stopPolling();
                    currentConversationId = null;
                    lastVersion = -1;
                    writeState({ conversationId: null });
                    if (!retriedAfterReset) {
                        await sendPrompt(trimmed, true);
                        return;
                    }
                    setBusy(false);
                    setLive(false);
                    showStatusError(ds.lost || 'Conversation expired.');
                    await loadConversations();
                    return;
                }

                const data = await res.json().catch(() => ({}));
                if (pollGeneration !== sendGen) return;

                if (!res.ok) {
                    setBusy(false);
                    setLive(false);
                    showStatusError(data.ErrorMessage || ds.error || 'Request failed.', true);
                    return;
                }

                currentConversationId = data.ConversationId;
                lastVersion = -1;
                writeState({ conversationId: currentConversationId });
                await startPolling();
                await loadConversations();
            } catch {
                if (pollGeneration !== sendGen) return;
                setBusy(false);
                setLive(false);
                showStatusError(ds.error || 'Request failed.', true);
            }
        }

        form.addEventListener('submit', (ev) => {
            ev.preventDefault();
            sendPrompt(input.value);
        });

        function autoResizeTextarea() {
            if (!input.value) {
                input.style.height = '';
                input.style.overflowY = 'hidden';
            } else {
                input.style.height = 'auto';
                const nextHeight = Math.min(130, input.scrollHeight);
                input.style.height = `${nextHeight}px`;
                input.style.overflowY = input.scrollHeight > 130 ? 'auto' : 'hidden';
            }
        }

        input.addEventListener('input', autoResizeTextarea);

        input.addEventListener('keydown', (ev) => {
            if (ev.key === 'Enter' && !ev.shiftKey && !ev.ctrlKey) {
                ev.preventDefault();
                sendPrompt(input.value);
            }
        });

        if (cancelBtn) {
            cancelBtn.addEventListener('click', async () => {
                if (!currentConversationId || !ds.cancel) return;
                const cancelTargetId = currentConversationId;
                stopPolling();
                const cancelGen = pollGeneration;
                setLive(true, ds.cancelling || 'Stopping...');
                try {
                    await fetch(`${ds.cancel}?conversationId=${encodeURIComponent(cancelTargetId)}`, {
                        method: 'POST',
                        credentials: 'same-origin',
                        headers: { 'RequestVerificationToken': getCsrfToken() }
                    });
                } catch {
                    // Ignore.
                }
                if (pollGeneration !== cancelGen) return;
                setBusy(false);
                setLive(false);
                showStatusError(ds.cancelled || 'Stopped.');
                await loadConversations();
            });
        }

        if (newBtn) {
            newBtn.addEventListener('click', startNewConversation);
        }

        const starterHost = root || document;
        starterHost.querySelectorAll('[data-starter-prompt]').forEach(btn => {
            btn.addEventListener('click', () => {
                const promptText = btn.getAttribute('data-starter-prompt');
                if (promptText) sendPrompt(promptText);
            });
        });

        if (isFloating && root) {
            function setOpen(nextOpen) {
                isOpen = nextOpen;
                root.classList.toggle('is-open', nextOpen);
                toggleBtn?.setAttribute('aria-expanded', String(nextOpen));
                panel?.setAttribute('aria-hidden', String(!nextOpen));
                writeState({ isOpen: nextOpen });
                if (nextOpen) {
                    loadConversations();
                    if (currentConversationId) {
                        startPolling();
                    }
                    setTimeout(() => input.focus(), 120);
                } else {
                    stopPolling();
                }
            }

            function setExpanded(nextExpanded) {
                isExpanded = nextExpanded;
                root.classList.toggle('is-expanded', nextExpanded);
                expandBtn?.classList.toggle('is-active', nextExpanded);
                expandBtn?.setAttribute('aria-pressed', String(nextExpanded));
                writeState({ isExpanded: nextExpanded });
            }

            toggleBtn?.addEventListener('click', () => setOpen(!isOpen));
            minimizeBtn?.addEventListener('click', () => setOpen(false));
            backdrop?.addEventListener('click', () => setOpen(false));
            expandBtn?.addEventListener('click', () => setExpanded(!isExpanded));

            if (historyBtn && historyPopover) {
                historyBtn.addEventListener('click', () => {
                    const willOpen = historyPopover.hidden;
                    historyPopover.hidden = !willOpen;
                    historyBtn.setAttribute('aria-expanded', String(willOpen));
                    if (willOpen) loadConversations();
                });
            }

            document.addEventListener('keydown', (ev) => {
                if (ev.key === 'Escape' && isOpen) {
                    setOpen(false);
                }
            });

            const saved = readState();
            if (saved.isExpanded) setExpanded(true);
            if (saved.isOpen) setOpen(true);
        } else {
            loadConversations();
            if (currentConversationId) {
                startPolling();
            }
        }

    }

    document.addEventListener('DOMContentLoaded', () => {
        const floatingRoot = document.getElementById('employee-assistant-widget');
        if (floatingRoot) {
            attachAssistantController({
                isFloating: true,
                root: floatingRoot,
                panel: document.getElementById('employee-assistant-panel'),
                backdrop: document.getElementById('employee-assistant-backdrop'),
                toggleBtn: document.getElementById('employee-assistant-toggle'),
                minimizeBtn: document.getElementById('employee-assistant-minimize'),
                expandBtn: document.getElementById('employee-assistant-expand'),
                historyBtn: document.getElementById('employee-assistant-history-btn'),
                historyPopover: document.getElementById('employee-assistant-history-popover'),
                historyBadge: document.getElementById('employee-assistant-history-badge'),
                historyList: document.getElementById('employee-assistant-history-list'),
                historyEmpty: document.getElementById('employee-assistant-history-empty'),
                newBtn: document.getElementById('employee-assistant-new'),
                viewport: document.getElementById('employee-assistant-viewport'),
                welcome: document.getElementById('employee-assistant-welcome'),
                chatContainer: document.getElementById('employee-assistant-chat'),
                liveIndicator: document.getElementById('employee-assistant-live'),
                statusBanner: document.getElementById('employee-assistant-status'),
                form: document.getElementById('employee-assistant-form'),
                input: document.getElementById('employee-assistant-input'),
                sendBtn: document.getElementById('employee-assistant-send'),
                cancelBtn: document.getElementById('employee-assistant-cancel'),
                initialConversationId: null
            });
        }
    });
})();
