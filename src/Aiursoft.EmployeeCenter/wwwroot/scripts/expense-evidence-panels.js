(function (root, factory) {
    const api = factory(root);
    if (typeof module === 'object' && module.exports) module.exports = api;
    else {
        root.ExpenseEvidencePanels = api;
        if (root.document.readyState === 'loading') root.document.addEventListener('DOMContentLoaded', () => api.init());
        else api.init();
    }
}(typeof globalThis !== 'undefined' ? globalThis : this, function (root) {
    'use strict';
    const storagePrefix = 'expense-evidence-panel:v1:';

    function isSafeClaimId(value) {
        // .NET-generated GUIDs are opaque identifiers and do not guarantee an RFC UUID version/variant nibble.
        return /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(String(value || ''));
    }

    function isSafeItemId(value) {
        const text = String(value || '');
        return /^[1-9]\d*$/.test(text) && Number.isSafeInteger(Number(text));
    }

    function storageKey(claimId, itemId) {
        if (!isSafeClaimId(claimId) || !isSafeItemId(itemId)) return null;
        return storagePrefix + String(claimId).toLowerCase() + ':' + String(itemId);
    }

    function readStoredState(storage, key) {
        if (!storage || !key) return null;
        try {
            const value = storage.getItem(key);
            return value === 'true' ? true : value === 'false' ? false : null;
        } catch (_) {
            return null;
        }
    }

    function writeStoredState(storage, key, value) {
        if (!storage || !key) return;
        try { storage.setItem(key, value ? 'true' : 'false'); } catch (_) { }
    }

    function defaultExpanded(candidate, hash, storage) {
        const key = storageKey(candidate.claimId, candidate.itemId);
        if (!key) return false;
        if (hash === '#expense-item-' + candidate.itemId && !candidate.newItemTarget || candidate.activeUpload === true) return true;
        const saved = readStoredState(storage, key);
        // A newly created item stays compact; its primary button explicitly opens the uploader.
        return saved === null ? false : saved;
    }

    function itemIdFromHash(hash) {
        return String(hash || '').match(/^#expense-item-([1-9]\d*)$/)?.[1] || null;
    }

    function createPanelState(candidate, hash, storage) {
        const key = storageKey(candidate.claimId, candidate.itemId);
        let expanded = defaultExpanded(candidate, hash, storage);
        const activeSources = new Set();
        return {
            get expanded() { return expanded; },
            get locked() { return activeSources.size > 0; },
            toggle() {
                if (activeSources.size) return expanded;
                expanded = !expanded;
                writeStoredState(storage, key, expanded);
                return expanded;
            },
            expand() {
                expanded = true;
                return expanded;
            },
            setUploadState(source, active) {
                if (active) {
                    activeSources.add(source);
                    expanded = true;
                } else {
                    activeSources.delete(source);
                }
                return expanded;
            }
        };
    }

    function init(document) {
        document = document || root.document;
        if (!document) return;
        const storage = (() => { try { return root.localStorage; } catch (_) { return null; } })();
        const hash = root.location?.hash || '';
        const panels = new Map();
        const focusTarget = itemIdFromHash(hash);
        document.querySelectorAll('[data-evidence-panel]').forEach(panel => {
            if (panel.dataset.evidencePanelsInitialized) return;
            const candidate = {
                claimId: panel.dataset.claimId,
                itemId: panel.dataset.itemId,
                isNew: panel.dataset.evidenceNew === 'true',
                newItemTarget: panel.dataset.evidenceNew === 'true' && focusTarget === panel.dataset.itemId,
                activeUpload: panel.dataset.evidenceActiveUpload === 'true'
            };
            const key = storageKey(candidate.claimId, candidate.itemId);
            if (!key) return;
            const button = document.querySelector('[data-expense-evidence-toggle][aria-controls="' + panel.id + '"]');
            if (!button) return;
            panel.dataset.evidencePanelsInitialized = 'true';
            const state = createPanelState(candidate, hash, storage);
            // Fragment targets are operational anchors, not a persisted user preference: always reveal the target.
            if (focusTarget === String(candidate.itemId) && !candidate.newItemTarget) state.expand();
            const render = () => {
                panel.hidden = !state.expanded;
                button.setAttribute('aria-expanded', String(state.expanded));
                button.disabled = state.locked;
                if (state.locked) button.setAttribute('aria-label', button.textContent + ' (' + (button.dataset.uploadLabel || 'upload in progress') + ')');
                else button.removeAttribute('aria-label');
            };
            button.addEventListener('click', () => {
                state.toggle();
                render();
                if (state.expanded && button.dataset.evidenceFocusUpload === 'true') {
                    panel.querySelector('[data-evidence-files]')?.focus();
                }
            });
            render();
            panels.set(String(candidate.itemId), { state, render, button });
        });
        const revealHashTarget = () => {
            const itemId = itemIdFromHash(root.location?.hash || '');
            const entry = panels.get(itemId);
            if (!entry) return false;
            const panel = document.querySelector('[data-evidence-panel][data-item-id="' + itemId + '"]');
            const isNewTarget = panel?.dataset.evidenceNew === 'true';
            if (!isNewTarget) entry.state.expand();
            entry.render();
            try { entry.button.focus({ preventScroll: true }); } catch (_) { entry.button.focus(); }
            return true;
        };
        // Firefox can apply a navigation fragment after early scripts are evaluated.
        root.setTimeout(revealHashTarget, 0);
        root.addEventListener?.('hashchange', revealHashTarget);
        document.addEventListener('expense-evidence-upload-state', event => {
            const detail = event.detail || {};
            const entry = panels.get(String(detail.itemId || ''));
            if (!entry || typeof detail.active !== 'boolean') return;
            entry.state.setUploadState(detail.source || event.target, detail.active);
            entry.render();
        });
    }

    return { isSafeClaimId, isSafeItemId, storageKey, readStoredState, itemIdFromHash, defaultExpanded, createPanelState, init };
}));
