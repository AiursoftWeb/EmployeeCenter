'use strict';
const assert = require('node:assert/strict');
const { test } = require('node:test');
const api = require('./expense-evidence-panels.js');

const claimId = '7b9d41f3-1a28-4bce-9da5-0793ac421ed7';
const candidate = { claimId, itemId: '73', isNew: false };

test('storage keys accept only opaque claim GUIDs and positive safe item IDs', () => {
    assert.equal(api.storageKey(claimId, 73), 'expense-evidence-panel:v1:' + claimId + ':73');
    const dotNetGuid = '30911836-0dae-4b5c-a5ee-3b1034a77fff';
    assert.equal(api.storageKey(dotNetGuid, 8), 'expense-evidence-panel:v1:' + dotNetGuid + ':8');
    assert.equal(api.defaultExpanded({ claimId: dotNetGuid, itemId: '8', isNew: false }, '#expense-item-8', null), true);
    for (const [claim, item] of [['not-a-guid', 73], [claimId, '0'], [claimId, '-73'], [claimId, '73<script>'], [claimId, '9007199254740992']])
        assert.equal(api.storageKey(claim, item), null);
});

test('initial selection uses hash and manual state; new items stay compact until primary action', () => {
    const storage = new Map();
    const adapter = { getItem: key => storage.get(key) ?? null, setItem: (key, value) => storage.set(key, value) };
    assert.equal(api.defaultExpanded(candidate, '#expense-item-73', adapter), true);
    adapter.setItem(api.storageKey(claimId, 73), 'true');
    assert.equal(api.defaultExpanded(candidate, '', adapter), true);
    adapter.setItem(api.storageKey(claimId, 73), 'false');
    assert.equal(api.defaultExpanded({ ...candidate, isNew: true }, '', adapter), false);
    assert.equal(api.defaultExpanded({ ...candidate, itemId: '74', isNew: true }, '', adapter), false);
    assert.equal(api.defaultExpanded({ ...candidate, itemId: '74', isNew: true, newItemTarget: true }, '#expense-item-74', adapter), false);
    assert.equal(api.defaultExpanded({ ...candidate, itemId: '75', activeUpload: true }, '', adapter), true);
    assert.equal(api.defaultExpanded({ ...candidate, itemId: '76' }, '', adapter), false);
});

test('manual choice persists but storage failures fall back without interrupting interaction', () => {
    const storage = { getItem() { throw new Error('privacy'); }, setItem() { throw new Error('privacy'); } };
    const state = api.createPanelState(candidate, '', storage);
    assert.equal(state.expanded, false);
    assert.equal(state.toggle(), true);
    assert.equal(state.expanded, true);
});

test('hash parser accepts only operational expense item anchors', () => {
    assert.equal(api.itemIdFromHash('#expense-item-8'), '8');
    for (const hash of ['', '#expense-item-0', '#expense-item--8', '#expense-item-8<script>', '#other-8'])
        assert.equal(api.itemIdFromHash(hash), null);
});

test('hash target wins even if the .NET GUID panel was manually collapsed', () => {
    const dotNetGuid = '30911836-0dae-4b5c-a5ee-3b1034a77fff';
    const storage = new Map();
    const adapter = { getItem: key => storage.get(key) ?? null, setItem: (key, value) => storage.set(key, value) };
    adapter.setItem(api.storageKey(dotNetGuid, 8), 'false');
    const state = api.createPanelState({ claimId: dotNetGuid, itemId: '8', isNew: false }, '#expense-item-8', adapter);
    assert.equal(state.expanded, true);
});

test('fragment parser expands opaque .NET GUID item targets independent of UUID validation', () => {
    const state = api.createPanelState({ claimId: '30911836-0dae-4b5c-a5ee-3b1034a77fff', itemId: '8', isNew: false }, '', null);
    assert.equal(state.expanded, false);
    state.expand();
    assert.equal(state.expanded, true);
});

test('new-item panels expose an explicit primary upload focus contract', () => {
    const script = require('node:fs').readFileSync(require('node:path').join(__dirname, 'expense-evidence-panels.js'), 'utf8');
    assert.match(script, /dataset\.evidenceFocusUpload === 'true'/);
    assert.match(script, /querySelector\('\[data-evidence-files\]'\)\?\.focus/);
});

test('two upload sources lock a panel until both finish and never collapse it', () => {
    const storage = new Map();
    const adapter = { getItem: key => storage.get(key) ?? null, setItem: (key, value) => storage.set(key, value) };
    const state = api.createPanelState(candidate, '', adapter);
    const first = {}, second = {};
    state.setUploadState(first, true);
    state.setUploadState(second, true);
    assert.equal(state.expanded, true); assert.equal(state.locked, true);
    assert.equal(state.toggle(), true);
    state.setUploadState(first, false);
    assert.equal(state.locked, true); assert.equal(state.expanded, true);
    state.setUploadState(second, false);
    assert.equal(state.locked, false); assert.equal(state.expanded, true);
    assert.equal(state.toggle(), false);
});
