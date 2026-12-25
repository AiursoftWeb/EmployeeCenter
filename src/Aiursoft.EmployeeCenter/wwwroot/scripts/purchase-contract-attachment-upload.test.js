const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
const script = fs.readFileSync(`${__dirname}/purchase-contract-attachment-upload.js`, 'utf8');
function harness(responses) {
    const elements = {};
    for (const id of ['form', 'file', 'category', 'path', 'status', 'retry', 'attachments'])
        elements[id] = { value: '', disabled: false, listeners: {}, addEventListener(event, callback) { this.listeners[event] = callback; }, replaceWith() {} };
    elements.form.dataset = { uploadUrl: '/Files/UploadPrivate', attachmentList: 'purchase-contract-attachments' };
    elements.status.rows = [];
    elements.status.append = row => elements.status.rows.push(row);
    elements.form.querySelector = selector => ({ 'input[type=file]': elements.file, 'select[name=category]': elements.category, '[data-upload-status]': elements.status, '[data-upload-retry]': elements.retry })[selector];
    elements.form.action = '/PurchaseContracts/AddAttachment/1';
    elements.category.value = '1';
    const ids = { 'purchase-contract-attachment-form': 'form', 'purchase-contract-attachment-file': 'file', 'purchase-contract-attachment-category': 'category', 'purchase-contract-attachment-path': 'path', 'purchase-contract-attachment-status': 'status', 'purchase-contract-attachment-retry': 'retry', 'purchase-contract-attachments': 'attachments' };
    let loaded;
    const calls = [];
    const document = { readyState: 'loading', getElementById: id => elements[ids[id]], addEventListener: (_, callback) => loaded = callback, querySelectorAll: selector => selector === '[data-multiple-evidence-upload]' ? [elements.form] : [], createElement: () => ({ textContent: '' }) };
    const context = { document, URL, window: { location: { href: 'https://example.test/PurchaseContracts/Details/1' } },
        FormData: class { constructor() { this.values = {}; } append(k, v) { this.values[k] = v; } set(k, v) { this.values[k] = v; } },
        DOMParser: class { parseFromString() { return { getElementById: () => elements.attachments, querySelector: () => null }; } },
        fetch: async (url, options) => { calls.push({ url, body: options.body }); return responses.shift(); } };
    vm.runInNewContext(script, context);
    assert.equal(elements.file.listeners.change, undefined);
    loaded();
    elements.file.files = [{ name: 'signed.pdf' }];
    return { elements, calls, flush: () => new Promise(resolve => setImmediate(resolve)) };
}
const upload = { ok: true, json: async () => ({ Path: 'business-attachments/user/signed.pdf' }) };
const linked = { ok: true, redirected: true, url: 'https://example.test/PurchaseContracts/Details/1', text: async () => '' };
(async () => {
    const success = harness([upload, linked]);
    success.elements.file.listeners.change();
    assert.equal(success.elements.file.disabled, true);
    assert.equal(success.elements.category.disabled, true);
    success.elements.category.value = '2';
    success.elements.file.listeners.change();
    await success.flush();
    assert.equal(success.calls.length, 2);
    assert.equal(success.calls[1].body.values.category, '1');
    assert.match(success.elements.status.rows.map(row => row.textContent).join("\n"), /signed.pdf.*已关联/);
    assert.equal(success.elements.category.disabled, false);
    const retry = harness([upload, { ok: false }, linked]);
    retry.elements.file.listeners.change();
    await retry.flush();
    assert.match(retry.elements.status.rows.map(row => row.textContent).join("\n"), /已上传，关联失败/);
    retry.elements.retry.listeners.click();
    await retry.flush();
    assert.equal(retry.calls.length, 3);
    assert.equal(retry.calls.filter(call => call.url === '/Files/UploadPrivate').length, 1);
    for (const result of [{ Path: 'invalidPath' }, { path: 'wrong-case' }, { Path: '' }]) {
        const failed = harness([{ ok: true, json: async () => result }]);
        failed.elements.file.listeners.change();
        await failed.flush();
        assert.equal(failed.calls.length, 1);
        assert.equal(failed.elements.path.value, '');
        assert.match(failed.elements.status.rows.map(row => row.textContent).join("\n"), /上传失败/);
    }
    const failed = harness([{ ok: false, text: async () => 'Rejected' }, upload, linked]);
    failed.elements.file.listeners.change();
    await failed.flush();
    assert.equal(failed.calls.length, 1);
    failed.elements.retry.listeners.click();
    await failed.flush();
    assert.match(failed.elements.status.rows.map(row => row.textContent).join("\n"), /已关联/);
    const multiple = harness([upload, linked, { ok: false, text: async () => 'Rejected' }, upload, linked]);
    multiple.elements.file.files = [{ name: 'original-1.pdf' }, { name: 'original-2.pdf' }];
    multiple.elements.file.listeners.change();
    await multiple.flush();
    assert.equal(multiple.calls.length, 3);
    assert.match(multiple.elements.status.rows[0].textContent, /original-1.pdf.*已关联/);
    assert.match(multiple.elements.status.rows[1].textContent, /original-2.pdf.*上传失败/);
    multiple.elements.retry.listeners.click();
    await multiple.flush();
    assert.equal(multiple.calls.length, 5);
    assert.match(multiple.elements.status.rows[1].textContent, /original-2.pdf.*已关联/);
    assert.equal(multiple.elements.retry.hidden, true);
    console.log('purchase-contract-attachment-upload tests passed (multi-file success, partial failure, retry without duplicate success)');
})().catch(error => { console.error(error); process.exitCode = 1; });
