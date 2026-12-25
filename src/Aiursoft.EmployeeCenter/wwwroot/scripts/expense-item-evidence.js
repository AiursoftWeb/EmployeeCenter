(function (root, factory) {
    const api = factory(root);
    if (typeof module === 'object' && module.exports) module.exports = api;
    else {
        root.ExpenseItemEvidence = api;
        if (root.document.readyState === 'loading') root.document.addEventListener('DOMContentLoaded', () => api.init());
        else api.init();
    }
}(typeof globalThis !== 'undefined' ? globalThis : this, function (root) {
    'use strict';
    const pageQueues = new Set();
    function canRefresh(queues) { return !Array.from(queues).some(queue => queue.running); }
    function classifyFilename(name, rules) {
        const text = String(name || '').normalize('NFKC').toLowerCase().replace(/\.[^.]*$/, '').replace(/[_-]+/g, ' ');
        const matches = [];
        for (const rule of rules) {
            for (const keyword of rule.keywords) {
                const normalized = keyword.normalize('NFKC').toLowerCase();
                const escaped = normalized.replace(/[.*+?^${}()|[\]\\]/g, '\\$&').replace(/\s+/g, '\\s+');
                const hit = /[a-z]/.test(normalized)
                    ? new RegExp('(^|[^a-z])' + escaped + '(?=$|[^a-z])', 'u').test(text)
                    : text.includes(normalized);
                if (hit) matches.push({ category: Number(rule.category), keyword });
            }
        }
        const categories = [...new Set(matches.map(match => match.category))];
        return { category: categories.length === 1 ? categories[0] : null,
            state: categories.length === 0 ? 'noMatch' : categories.length > 1 ? 'conflict' : 'suggested',
            keywords: [...new Set(matches.map(match => match.keyword))] };
    }
    function fileExtension(name) {
        const index = String(name).lastIndexOf('.');
        return index < 0 || index === name.length - 1 ? '' : name.slice(index).toLowerCase();
    }
    function allowedExtensions(category, policy) {
        return Number(category) === policy.invoiceCategory ? policy.invoiceExtensions : policy.supportingExtensions;
    }
    function formatMessage(template, values) {
        return template.replace(/\{(\d+)\}/g, (match, index) => values[index] === undefined ? match : String(values[index]));
    }
    function fileErrorMessage(entry, messages) {
        if (!entry.error) return '';
        const category = entry.category === null || entry.category === undefined || entry.category === '' ? null :
            messages.policy.categories.find(option => option.value === Number(entry.category));
        if (entry.error === 'invalidFormat') {
            return formatMessage(messages.fileFormatError, [entry.file.name,
                fileExtension(entry.file.name) || messages.noExtension,
                category?.label || messages.unspecifiedCategory,
                allowedExtensions(entry.category, messages.policy).map(value => value.slice(1).toUpperCase()).join(', ')]);
        }
        return formatMessage(messages.fileError, [entry.file.name, messages[entry.error] || messages.failed]);
    }
    function validateFile(file, category, policy) {
        const name = file.name || '';
        if (!name.trim() || name.length > 255 || /[\u0000-\u001f\u007f/\\]/.test(name)) return 'invalidName';
        if (!allowedExtensions(category, policy).includes(fileExtension(name))) return 'invalidFormat';
        if (category === null || category === undefined || category === '' ||
            !policy.categories.some(option => option.value === Number(category))) return 'chooseCategory';
        if (!Number.isSafeInteger(file.size) || file.size <= 0 || file.size > policy.maximumBytes) return 'invalidSize';
        return null;
    }
    function createQueue(options) {
        const entries = [];
        let running = false;
        function notify(entry) { if (options.changed) options.changed(entry, entries); }
        function notifyActivity() { if (options.activityChanged) options.activityChanged(running, entries); }
        async function run() {
            if (running) return;
            running = true;
            notifyActivity();
            try {
                for (const entry of entries) {
                    if (entry.state !== 'pending') continue;
                    try {
                        entry.error = null;
                        if (!entry.path) {
                            entry.state = 'uploading'; notify(entry);
                            entry.path = await options.upload(entry, percent => { entry.progress = percent; notify(entry); });
                            if (!entry.path || typeof entry.path !== 'string') throw new Error('upload');
                        }
                        entry.state = 'registering'; notify(entry);
                        entry.result = await options.register(entry);
                        entry.state = 'success';
                    } catch (error) {
                        entry.state = 'failed';
                        entry.error = ['invalidFormat', 'invalidSize', 'invoiceAlreadyInUse'].includes(error?.code) ? error.code : null;
                    }
                    notify(entry);
                }
            } finally {
                running = false;
                notifyActivity();
                if (options.completed) options.completed(entries.length > 0 && entries.every(entry => entry.state === 'success'), entries);
            }
        }
        function append(file, itemId, category, state, classification) {
            const entry = { file, itemId: String(itemId), category, state, path: null, progress: 0, classification,
                error: state === 'review' ? validateFile(file, category, options.policy) : null };
            entries.push(entry); notify(entry);
            return entry;
        }
        return {
            entries,
            add(files, itemId, category) {
                for (const file of Array.from(files)) append(file, itemId, Number(category), 'pending');
                return run();
            },
            stage(files, itemId) {
                return Array.from(files).map(file => {
                    const classification = classifyFilename(file.name, options.policy.rules);
                    return append(file, itemId, classification.category, 'review', classification);
                });
            },
            choose(entry, category) {
                if (!entries.includes(entry) || entry.state !== 'review') return;
                entry.category = category === '' ? null : Number(category);
                entry.error = validateFile(entry.file, entry.category, options.policy); notify(entry);
            },
            remove(entry) {
                if (entry.state !== 'review') return;
                const index = entries.indexOf(entry);
                if (index >= 0) { entries.splice(index, 1); entry.state = 'removed'; notify(entry); }
            },
            confirm() {
                if (running) return Promise.resolve(false);
                const staged = entries.filter(entry => entry.state === 'review');
                for (const entry of staged) { entry.error = validateFile(entry.file, entry.category, options.policy); notify(entry); }
                const invalid = staged.filter(entry => entry.error);
                if (invalid.length) {
                    options.invalid?.(invalid);
                    return Promise.resolve(false);
                }
                if (!staged.length) return Promise.resolve(false);
                for (const entry of staged) { entry.state = 'pending'; notify(entry); }
                return run();
            },
            retry(entry) {
                if (running) return Promise.resolve();
                for (const candidate of entries) if (candidate.state === 'failed' && (!entry || candidate === entry)) candidate.state = 'pending';
                return run();
            },
            get running() { return running; }
        };
    }
    function upload(url, entry, progress) {
        return new Promise((resolve, reject) => {
            const xhr = new root.XMLHttpRequest();
            xhr.open('POST', url);
            xhr.timeout = 180000;
            xhr.upload.onprogress = event => { if (event.lengthComputable) progress(Math.round(event.loaded * 100 / event.total)); };
            xhr.onerror = xhr.ontimeout = () => reject(new Error('upload'));
            xhr.onload = () => {
                try {
                    if (xhr.status === 413) throw Object.assign(new Error('upload'), { code: 'invalidSize' });
                    if (xhr.status < 200 || xhr.status >= 300) throw new Error('upload');
                    const response = JSON.parse(xhr.responseText);
                    resolve(response.Path || response.path);
                } catch (error) { reject(error); }
            };
            const data = new root.FormData(); data.append('file', entry.file); xhr.send(data);
        });
    }
    function init(document) {
        document = document || root.document;
        if (!document) return;
        const config = document.getElementById('expense-evidence-messages');
        if (!config) return;
        const messages = JSON.parse(config.textContent);
        document.querySelectorAll('[data-existing-evidence-picker]').forEach(picker => {
            if (picker.dataset.initialized) return;
            picker.dataset.initialized = 'true';
            const select = picker.querySelector('[data-existing-evidence-files]');
            const setMode = mode => {
                picker.querySelectorAll('[data-existing-evidence-candidate]').forEach(option => {
                    const active = option.dataset.existingEvidenceCandidate === mode;
                    option.hidden = !active;
                    option.disabled = !active;
                    if (!active) option.selected = false;
                });
                picker.querySelectorAll('[data-existing-evidence-help]').forEach(help => {
                    help.hidden = help.dataset.existingEvidenceHelp !== mode;
                });
                select.selectedIndex = -1;
            };
            picker.querySelectorAll('[data-existing-evidence-mode]').forEach(radio => {
                radio.addEventListener('change', () => { if (radio.checked) setMode(radio.dataset.existingEvidenceMode); });
            });
            setMode(picker.querySelector('[data-existing-evidence-mode]:checked').dataset.existingEvidenceMode);
        });
        document.querySelectorAll('[data-evidence-picker]').forEach(picker => {
            if (picker.dataset.initialized) return;
            picker.dataset.initialized = 'true';
            const find = name => picker.querySelector('[data-evidence-' + name + ']');
            const updateClaimVersion = result => {
                const version = result?.claimVersion;
                if (!Number.isSafeInteger(version) || version < 0) return;
                document.querySelectorAll('[data-expense-claim-version]').forEach(input => { input.value = String(version); });
            };
            const rows = new Map();
            const queue = createQueue({
                policy: messages.policy,
                upload: (entry, progress) => upload(picker.dataset.uploadUrl, entry, progress),
                async register(entry) {
                    const response = await root.fetch(picker.dataset.registerUrl, {
                        method: 'POST', credentials: 'same-origin',
                        headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': picker.querySelector('[name="__RequestVerificationToken"]').value },
                        body: JSON.stringify({ expenseItemId: entry.itemId, category: entry.category, storagePath: entry.path, originalFileName: entry.file.name })
                    });
                    if (!response.ok) {
                        const body = await response.json().catch(() => null);
                        const error = new Error('register');
                        if (['invalidFormat', 'invalidSize', 'invoiceAlreadyInUse'].includes(body?.code)) error.code = body.code;
                        if (response.status === 413) error.code = 'invalidSize';
                        throw error;
                    }
                    const result = await response.json();
                    updateClaimVersion(result);
                    return result;
                },
                changed(entry, entries) {
                    let row = rows.get(entry);
                    if (entry.state === 'removed') {
                        row?.li.remove(); rows.delete(entry);
                        find('confirm').hidden = !entries.some(value => value.state === 'review');
                        return;
                    }
                    if (!row) {
                        const li = document.createElement('li'); li.className = 'border rounded p-2 mb-2'; li.tabIndex = -1;
                        const status = document.createElement('div');
                        const keywords = document.createElement('div'); keywords.className = 'small text-muted';
                        const label = document.createElement('label'); label.textContent = messages.category;
                        const category = document.createElement('select'); category.className = 'form-select form-select-sm my-1';
                        const placeholder = document.createElement('option'); placeholder.value = ''; placeholder.textContent = messages.chooseCategory; category.appendChild(placeholder);
                        for (const option of messages.policy.categories) {
                            const node = document.createElement('option'); node.value = String(option.value); node.textContent = option.label; category.appendChild(node);
                        }
                        label.appendChild(category); category.addEventListener('change', () => queue.choose(entry, category.value));
                        const error = document.createElement('div'); error.className = 'text-danger small'; error.setAttribute('role', 'status');
                        const retry = document.createElement('button');
                        retry.type = 'button'; retry.className = 'btn btn-sm btn-outline-secondary ms-2'; retry.textContent = messages.retry;
                        retry.addEventListener('click', () => queue.retry(entry));
                        const remove = document.createElement('button');
                        remove.type = 'button'; remove.className = 'btn btn-sm btn-outline-secondary'; remove.textContent = messages.remove;
                        remove.addEventListener('click', () => queue.remove(entry));
                        li.append(status, keywords, label, error, remove, retry); find('queue').appendChild(li);
                        row = { li, status, keywords, category, error, retry, remove }; rows.set(entry, row);
                    }
                    row.status.textContent = entry.file.name + ' — ' + messages[entry.state] + (entry.state === 'uploading' ? ' ' + entry.progress + '%' : '');
                    row.keywords.textContent = messages[entry.classification?.state || 'noMatch'] +
                        (entry.classification?.keywords.length ? ' ' + entry.classification.keywords.join(', ') : '');
                    row.category.value = entry.category === null ? '' : String(entry.category);
                    row.category.disabled = entry.state !== 'review';
                    row.error.textContent = fileErrorMessage(entry, messages);
                    row.li.classList.toggle('border-danger', !!entry.error);
                    row.retry.hidden = entry.state !== 'failed';
                    row.remove.hidden = entry.state !== 'review';
                    find('confirm').hidden = !entries.some(value => value.state === 'review');
                    find('confirm').disabled = entries.some(value => ['pending', 'uploading', 'registering'].includes(value.state));
                    find('summary').textContent = entries.some(value => value.state === 'review') ? messages.reviewHint : '';
                    find('refresh').hidden = true;
                },
                invalid(entries) {
                    find('summary').textContent = formatMessage(messages.validationSummary, [entries.length]);
                    rows.get(entries[0])?.li.focus();
                },
                activityChanged(active) {
                    picker.dispatchEvent(new root.CustomEvent('expense-evidence-upload-state', {
                        bubbles: true,
                        detail: { itemId: picker.dataset.itemId, active, source: picker }
                    }));
                },
                completed(allSucceeded, entries) {
                    find('summary').textContent = entries.some(entry => entry.state === 'review') ? messages.reviewHint : allSucceeded ? messages.complete : messages.partial;
                    find('confirm').disabled = false;
                    find('retry').hidden = !entries.some(entry => entry.state === 'failed');
                    find('refresh').hidden = !entries.some(entry => entry.state === 'success');
                }
            });
            pageQueues.add(queue);
            find('upload').hidden = false;
            find('files').addEventListener('change', () => {
                const files = Array.from(find('files').files);
                if (!files.length) return;
                queue.stage(files, picker.dataset.itemId);
                // Selection only stages a preview; no bytes are uploaded before explicit confirmation.
                find('files').value = '';
            });
            find('confirm').addEventListener('click', () => queue.confirm());
            find('retry').addEventListener('click', () => queue.retry());
            find('refresh').addEventListener('click', () => {
                if (canRefresh(pageQueues) && root.confirm(messages.refresh)) root.location.reload();
            });
        });
    }
    return { classifyFilename, validateFile, fileErrorMessage, createQueue, canRefresh, init };
}));
