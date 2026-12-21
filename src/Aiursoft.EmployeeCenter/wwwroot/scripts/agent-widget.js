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
            fullscreenLink,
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
            initialConversationId,
            fullPageBaseUrl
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
        let pollGeneration = 0;
        let lastVersion = -1;

        function getCsrfToken() {
            return csrfInput ? csrfInput.value : '';
        }

        function syncFullscreenHref() {
            if (!fullscreenLink || !fullPageBaseUrl) return;
            if (currentConversationId) {
                const sep = fullPageBaseUrl.includes('?') ? '&' : '?';
                fullscreenLink.setAttribute(
                    'href',
                    `${fullPageBaseUrl}${sep}conversationId=${encodeURIComponent(currentConversationId)}`);
            } else {
                fullscreenLink.setAttribute('href', fullPageBaseUrl);
            }
        }

        function showStatusError(text) {
            if (!statusBanner) return;
            if (!text) {
                statusBanner.hidden = true;
                statusBanner.textContent = '';
            } else {
                statusBanner.textContent = text;
                statusBanner.hidden = false;
            }
        }

        function setLive(visible, text) {
            if (!liveIndicator) return;
            if (!visible) {
                liveIndicator.hidden = true;
                liveIndicator.replaceChildren();
                return;
            }
            const spinner = document.createElement('span');
            spinner.className = 'ec-assistant-spinner';
            const label = document.createElement('span');
            label.textContent = text || ds.thinking || 'Analyzing...';
            liveIndicator.replaceChildren(spinner, label);
            liveIndicator.hidden = false;
        }

        function setBusy(busy) {
            isBusy = busy;
            input.disabled = busy;
            if (sendBtn) sendBtn.disabled = busy;
            if (cancelBtn) cancelBtn.hidden = !busy;
        }

        function scrollToBottom() {
            if (viewport) {
                viewport.scrollTop = viewport.scrollHeight;
            }
        }

        function stopPolling() {
            pollGeneration++;
            if (pollTimer) {
                clearTimeout(pollTimer);
                pollTimer = null;
            }
            if (pollAbortController) {
                pollAbortController.abort();
                pollAbortController = null;
            }
        }

        function startPolling() {
            stopPolling();
            if (!currentConversationId || !ds.status || (isFloating && !isOpen)) {
                return Promise.resolve();
            }
            return pollStatusOnce(currentConversationId, pollGeneration);
        }

        function renderMessages(messages) {
            const list = messages || [];
            if (welcome) {
                welcome.hidden = list.length > 0;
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
                    renderMarkdownSafe(bubble, msg.Content || '');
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

                    const toolNames = Array.from(new Set(
                        (msg.ProcessEvents || [])
                            .filter(e => e && e.ToolName)
                            .map(e => e.ToolName)));
                    if (toolNames.length > 0) {
                        const toolsSpan = document.createElement('span');
                        toolsSpan.className = 'ec-assistant-tools-note';
                        toolsSpan.textContent = `${ds.toolsUsed || 'Tools'}: ${toolNames.join(', ')}`;
                        footer.appendChild(toolsSpan);
                    }

                    row.appendChild(footer);
                }

                chatContainer.appendChild(row);
            }

            scrollToBottom();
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
            writeState({ conversationId: null });
            syncFullscreenHref();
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
            syncFullscreenHref();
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
                    syncFullscreenHref();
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
                if (isStale()) return;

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
                    setLive(true, statusText);
                    if (!isStale()) {
                        pollTimer = setTimeout(() => pollStatusOnce(targetConversationId, expectedGen), 800);
                    }
                } else {
                    stopPolling();
                    setBusy(false);
                    setLive(false);
                    if (snap.State === 'Failed' && snap.ErrorMessage) {
                        showStatusError(snap.ErrorMessage);
                    } else if (snap.State === 'Cancelled') {
                        showStatusError(ds.cancelled || 'Stopped.');
                    } else {
                        showStatusError('');
                    }
                    await loadConversations();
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

            stopPolling();
            const sendGen = pollGeneration;
            const targetConversationId = currentConversationId;

            showStatusError('');
            setBusy(true);
            setLive(true, ds.thinking || 'Analyzing...');
            if (!retriedAfterReset) {
                input.value = '';
                input.style.height = 'auto';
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
                    syncFullscreenHref();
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
                    showStatusError(data.ErrorMessage || ds.error || 'Request failed.');
                    return;
                }

                currentConversationId = data.ConversationId;
                lastVersion = -1;
                writeState({ conversationId: currentConversationId });
                syncFullscreenHref();
                await startPolling();
                await loadConversations();
            } catch {
                if (pollGeneration !== sendGen) return;
                setBusy(false);
                setLive(false);
                showStatusError(ds.error || 'Request failed.');
            }
        }

        form.addEventListener('submit', (ev) => {
            ev.preventDefault();
            sendPrompt(input.value);
        });

        input.addEventListener('input', () => {
            input.style.height = 'auto';
            input.style.height = `${Math.min(130, input.scrollHeight)}px`;
        });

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

        syncFullscreenHref();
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
                fullscreenLink: document.getElementById('employee-assistant-fullscreen'),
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
                initialConversationId: null,
                fullPageBaseUrl: floatingRoot.dataset.fullpageBaseUrl
            });
        }

        const pageRoot = document.getElementById('employee-assistant-page');
        if (pageRoot) {
            attachAssistantController({
                isFloating: false,
                root: pageRoot,
                historyList: document.getElementById('ec-page-history-list'),
                historyEmpty: document.getElementById('ec-page-history-empty'),
                newBtn: document.getElementById('ec-page-new-btn'),
                viewport: document.getElementById('ec-page-viewport'),
                welcome: document.getElementById('ec-page-welcome'),
                chatContainer: document.getElementById('chatMessages'),
                liveIndicator: document.getElementById('ec-page-live'),
                statusBanner: document.getElementById('ec-page-status'),
                form: document.getElementById('chatForm'),
                input: document.getElementById('userInput'),
                sendBtn: document.getElementById('btnSend'),
                cancelBtn: document.getElementById('ec-page-cancel'),
                initialConversationId: pageRoot.dataset.initialConversationId || null,
                fullPageBaseUrl: null
            });
        }
    });
})();
