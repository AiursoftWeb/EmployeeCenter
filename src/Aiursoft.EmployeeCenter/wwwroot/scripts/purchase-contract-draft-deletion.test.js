'use strict';
const assert = require('node:assert/strict');
const { test } = require('node:test');
const { initialize } = require('./purchase-contract-draft-deletion.js');

function setup() {
    const elements = {};
    for (const suffix of ['modal', 'form', 'number', 'name', 'id', 'version', 'reason', 'confirm']) {
        elements[suffix] = {
            listeners: {}, attributes: {}, value: '', textContent: '', disabled: true, focused: false,
            addEventListener(event, callback) { this.listeners[event] = callback; },
            setAttribute(name, value) { this.attributes[name] = value; },
            removeAttribute(name) { delete this.attributes[name]; },
            reset() {}, focus() { this.focused = true; }
        };
        Object.defineProperty(elements[suffix], 'innerHTML', { set() { throw new Error('Unsafe HTML assignment'); } });
    }
    initialize({ getElementById: id => elements[id.replace('delete-contract-draft-', '')] },
        { href: 'https://example.test/tenant/PurchaseContracts', origin: 'https://example.test' });
    const data = {
        deleteUrl: '/tenant/PurchaseContracts/DeleteDraft/first', contractId: 'first', contractVersion: '9007199254740993',
        contractNumber: 'NO-1', contractName: '<img src=x onerror=alert(1)> " & 合同'
    };
    const show = dataset => {
        const event = { relatedTarget: dataset ? { dataset } : null, prevented: false, preventDefault() { this.prevented = true; } };
        elements.modal.listeners['show.bs.modal'](event);
        return event;
    };
    const submit = () => {
        const event = { prevented: false, preventDefault() { this.prevented = true; } };
        elements.form.listeners.submit(event);
        return event;
    };
    return { elements, data, show, submit };
}

test('uses server-generated path, preserves long version, and inserts contract text literally', () => {
    const { elements: e, data, show } = setup();
    assert.equal(show(data).prevented, false);
    assert.equal(e.form.attributes.action, 'https://example.test/tenant/PurchaseContracts/DeleteDraft/first');
    assert.equal(e.id.value, 'first');
    assert.equal(e.version.value, '9007199254740993');
    assert.equal(e.number.textContent, 'NO-1');
    assert.equal(e.name.textContent, data.contractName);
    assert.equal(e.confirm.disabled, false);
    e.modal.listeners['shown.bs.modal']();
    assert.equal(e.reason.focused, true);
});

test('switching contracts and closing clears stale reason, identity, version and action', () => {
    const { elements: e, data, show, submit } = setup();
    show(data);
    e.reason.value = 'old reason';
    show({ ...data, deleteUrl: '/tenant/PurchaseContracts/DeleteDraft/second', contractId: 'second', contractVersion: '7', contractNumber: 'NO-2' });
    assert.equal(e.reason.value, '');
    assert.equal(e.id.value, 'second');
    assert.equal(e.version.value, '7');
    assert.equal(e.number.textContent, 'NO-2');
    assert(e.form.attributes.action.endsWith('/second'));
    e.modal.listeners['hidden.bs.modal']();
    for (const field of ['id', 'version', 'reason']) assert.equal(e[field].value, '');
    assert.equal(e.name.textContent, '');
    assert.equal(e.form.attributes.action, undefined);
    assert.equal(e.confirm.disabled, true);
    assert.equal(submit().prevented, true);
});

test('rejects empty or whitespace reasons but permits an actual reason', () => {
    const { elements: e, data, show, submit } = setup();
    show(data);
    for (const reason of ['', ' \n\t ']) {
        e.reason.value = reason;
        assert.equal(submit().prevented, true);
        assert.equal(e.reason.focused, true);
    }
    e.reason.value = 'Duplicate draft';
    assert.equal(submit().prevented, false);
});

test('missing trigger, foreign origins, executable URLs and invalid metadata cannot submit', () => {
    const { elements: e, data, show, submit } = setup();
    for (const invalid of [null, {}, { ...data, deleteUrl: 'https://evil.test/delete' },
        { ...data, deleteUrl: '//evil.test/delete' }, { ...data, deleteUrl: 'javascript:alert(1)' },
        { ...data, contractId: '' }, { ...data, contractVersion: '-1' }, { ...data, contractVersion: '1e2' }]) {
        show(data);
        assert.equal(show(invalid).prevented, true);
        assert.equal(e.form.attributes.action, undefined);
        assert.equal(e.confirm.disabled, true);
        assert.equal(submit().prevented, true);
    }
});

test('pages without eligible drafts require no modal', () => {
    assert.doesNotThrow(() => initialize({ getElementById: () => null }, {}));
});
