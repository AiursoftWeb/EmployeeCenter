'use strict';
const assert = require('node:assert/strict');
const { test } = require('node:test');
const fs = require('node:fs');
const path = require('node:path');
const api = require('./expense-item-evidence.js');

// Match the server-supplied rule contract; browser integration verifies the rendered policy too.
const policy = {
    maximumBytes: 20 * 1024 * 1024, invoiceCategory: 6,
    invoiceExtensions: ['.pdf', '.ofd', '.jpg', '.jpeg', '.png'],
    supportingExtensions: ['.pdf', '.ofd', '.jpg', '.jpeg', '.png'],
    categories: [
        { value: 6, label: 'Invoice' }, { value: 0, label: 'Supporting evidence' },
        { value: 10, label: 'Supporting evidence — Trip record' }, { value: 7, label: 'Supporting evidence — Payment record' },
        { value: 12, label: 'Supporting evidence — Receipt' }, { value: 9, label: 'Supporting evidence — Consumption detail' }
    ],
    rules: [
        { category: 6, keywords: ['发票', '發票', 'invoice'] },
        { category: 10, keywords: ['行程报销单', '行程報銷單', '行程单', '行程單', 'itinerary', 'trip record'] },
        { category: 7, keywords: ['流水', '银行回单', '銀行回單', 'bank statement', 'payment record'] },
        { category: 12, keywords: ['收据', '收據', 'receipt'] },
        { category: 9, keywords: ['消费明细', '消費明細', 'consumption detail'] }
    ]
};

test('Chinese and English keyword suggestions are explicit and case insensitive', () => {
    for (const [name, category] of [
        ['滴滴电子发票.pdf', 6], ['電子發票.PDF', 6], ['Invoice_2026.png', 6], ['INVOICE202609.JPG', 6],
        ['滴滴出行行程报销单.pdf', 10], ['行程報銷單.pdf', 10], ['ITINERARY.pdf', 10], ['trip-record.pdf', 10],
        ['银行流水.pdf', 7], ['銀行回單.pdf', 7], ['BANK_statement_09.pdf', 7], ['payment record.png', 7],
        ['receipt.jpg', 12], ['收據.pdf', 12], ['消费明细.pdf', 9]
    ]) assert.equal(api.classifyFilename(name, policy.rules).category, category, name);
    for (const name of ['滴滴.pdf', 'invoiceable.pdf', 'receiption.pdf', 'facture.pdf', '領収書.pdf', '123.pdf', 'unknown.invoice'])
        assert.equal(api.classifyFilename(name, policy.rules).state, 'noMatch', name);
    const conflict = api.classifyFilename('invoice_行程报销单.pdf', policy.rules);
    assert.equal(conflict.category, null); assert.equal(conflict.state, 'conflict');
    assert.deepEqual(conflict.keywords, ['invoice', '行程报销单']);
    assert.equal(api.classifyFilename('发票-invoice.pdf', policy.rules).category, 6);
});

test('per-category extension and 20 MB size checks do not trust MIME or keyword', () => {
    const file = { name: 'invoice.PDF', size: policy.maximumBytes, type: 'text/plain' };
    assert.equal(api.validateFile(file, 6, policy), null);
    assert.equal(api.validateFile(file, null, policy), 'chooseCategory');
    assert.equal(api.validateFile(file, 999, policy), 'chooseCategory');
    for (const name of ['invoice.zip', 'invoice.docx', 'invoice.xlsx', 'invoice.pdf.exe', 'invoice.svg', 'invoice'])
        assert.equal(api.validateFile({ ...file, name }, 6, policy), 'invalidFormat', name);
    assert.equal(api.validateFile({ ...file, name: 'bank-statement.pdf' }, 7, policy), null);
    for (const name of ['bank-statement.docx', 'bank-statement.xlsx', 'bank-statement.zip'])
        assert.equal(api.validateFile({ ...file, name }, 7, policy), 'invalidFormat', name);
    for (const size of [0, -1, policy.maximumBytes + 1]) assert.equal(api.validateFile({ ...file, size }, 6, policy), 'invalidSize');
    assert.equal(api.validateFile({ ...file, name: '../invoice.pdf' }, 6, policy), 'invalidName');
});

test('preview stages without uploads; unknown/conflict blocks batch until explicitly chosen', async () => {
    const sent = [];
    const queue = api.createQueue({ policy, upload: async entry => { sent.push([entry.file.name, entry.category]); return entry.file.name; }, register: async () => {} });
    const staged = queue.stage(['invoice.pdf', '行程报销单.pdf', 'bank statement.pdf', '123.pdf', 'invoice-receipt.pdf'].map(name => ({ name, size: 1024 })), 22);
    assert.deepEqual(sent, []);
    assert.deepEqual(staged.map(e => e.category), [6, 10, 7, null, null]);
    assert.equal(await queue.confirm(), false); assert.deepEqual(sent, []);
    queue.choose(staged[3], 0); queue.choose(staged[4], 12);
    // Staff can correct a single matching filename too.
    queue.choose(staged[0], 7);
    await queue.confirm();
    assert.deepEqual(sent.map(e => e[1]), [7, 10, 7, 0, 12]);
    assert(staged.every(e => e.state === 'success'));
    queue.choose(staged[0], 6); assert.equal(staged[0].category, 7);
    await queue.confirm(); assert.equal(sent.length, 5);
});

test('invalid preview can be removed or corrected; registration retries freeze confirmed category', async () => {
    let uploads = 0, registrations = 0;
    const queue = api.createQueue({ policy,
        upload: async () => { uploads++; return 'saved.pdf'; },
        register: async () => { registrations++; if (registrations === 1) throw new Error('lost reply'); }
    });
    const [zip, invalid] = queue.stage([{ name: 'invoice.zip', size: 1 }, { name: 'invoice.exe', size: 1 }], 1);
    assert.equal(zip.error, 'invalidFormat'); assert.equal(invalid.error, 'invalidFormat');
    assert.equal(await queue.confirm(), false); assert.equal(uploads, 0);
    queue.remove(invalid); zip.file.name = 'invoice.pdf'; queue.choose(zip, 0); assert.equal(zip.error, null);
    await queue.confirm(); assert.equal(zip.state, 'failed'); assert.equal(zip.path, 'saved.pdf');
    queue.choose(zip, 6); assert.equal(zip.category, 0);
    await queue.retry(zip); assert.equal(uploads, 1); assert.equal(registrations, 2); assert.equal(zip.state, 'success');
});

test('files appended during upload stay in preview until their own confirmation', async () => {
    let finish;
    const uploads = [];
    const queue = api.createQueue({ policy, upload: entry => {
        uploads.push(entry.file.name);
        return uploads.length === 1 ? new Promise(resolve => { finish = resolve; }) : Promise.resolve('second');
    }, register: async () => {} });
    queue.stage([{ name: 'invoice.pdf', size: 100 }], 1);
    const running = queue.confirm();
    const [second] = queue.stage([{ name: 'itinerary.pdf', size: 100 }], 1);
    await queue.confirm(); assert.equal(second.state, 'review');
    finish('first'); await running; assert.deepEqual(uploads, ['invoice.pdf']);
    await queue.confirm(); assert.deepEqual(uploads, ['invoice.pdf', 'itinerary.pdf']);
});

test('format error identifies filename, suffix, category and only allowed formats', () => {
    const messages = {
        policy: { ...policy, categories: [{ value: 6, label: '发票' }, { value: 0, label: '一般' }] },
        fileFormatError: '文件“{0}”（后缀：{1}）不能作为“{2}”上传。允许格式：{3}。',
        fileError: '文件“{0}”：{1}', noExtension: '无后缀', unspecifiedCategory: '未选择的类别',
        invalidSize: '文件不能为空或超过20MB。'
    };
    const entry = { file: { name: '电子发票.zip', size: 100 }, category: 6, error: 'invalidFormat' };
    const text = api.fileErrorMessage(entry, messages);
    assert.equal(text, '文件“电子发票.zip”（后缀：.zip）不能作为“发票”上传。允许格式：PDF, OFD, JPG, JPEG, PNG。');
    assert.equal(api.validateFile({ name: 'file.exe', size: 100 }, null, policy), 'invalidFormat');
    assert.match(api.fileErrorMessage({ ...entry, file: { name: 'no-extension' }, category: null }, messages), /无后缀/);
    assert.match(api.fileErrorMessage({ ...entry, category: 0 }, messages), /PDF, OFD, JPG, JPEG, PNG/);
    assert.doesNotMatch(api.fileErrorMessage({ ...entry, category: 0 }, messages), /DOCX|XLSX|ZIP/);
    assert.match(api.fileErrorMessage({ ...entry, error: 'invalidSize' }, messages), /电子发票.zip.*20MB/);
    const injected = api.fileErrorMessage({ ...entry, file: { name: '<img src=x>{3}.exe' } }, messages);
    assert.match(injected, /<img src=x>\{3\}\.exe/); // Arguments are never re-interpolated or parsed as HTML.
});

test('blocked confirmation reports all invalid files while preserving the queue', async () => {
    let uploads = 0, invalid;
    const queue = api.createQueue({ policy, upload: async () => { uploads++; return 'p'; }, register: async () => {}, invalid: entries => { invalid = entries; } });
    const files = [{ name: 'invoice.zip', size: 100 }, { name: 'invoice.pdf.exe', size: 100 }, { name: 'invoice.pdf', size: 100 }];
    const entries = queue.stage(files, 1);
    assert.equal(await queue.confirm(), false);
    assert.equal(uploads, 0); assert.equal(invalid.length, 2); assert.equal(queue.entries.length, 3);
    assert.equal(queue.entries[2].file, files[2]);
    queue.remove(entries[0]); queue.remove(entries[1]); await queue.confirm(); assert.equal(uploads, 1);
});

test('registration result exposes a claim version for the expense submit form to refresh', async () => {
    const queue = api.createQueue({ policy, upload: async () => 'path', register: async () => ({ claimVersion: 42 }) });
    const [entry] = queue.stage([{ name: 'invoice.pdf', size: 100 }], 1);
    await queue.confirm();
    assert.equal(entry.state, 'success');
    assert.equal(entry.result.claimVersion, 42);
    const script = fs.readFileSync(path.join(__dirname, 'expense-item-evidence.js'), 'utf8');
    assert.match(script, /data-expense-claim-version/);
    assert.match(script, /updateClaimVersion\(result\)/);
});

test('server validation error codes survive queue handling without rendering server text', async () => {
    for (const code of ['invalidFormat', 'invalidSize', 'invoiceAlreadyInUse', 'untrusted']) {
        const queue = api.createQueue({ policy, upload: async () => 'path', register: async () => { throw Object.assign(new Error('<script>bad</script>'), { code }); } });
        const [entry] = queue.stage([{ name: 'invoice.pdf', size: 100 }], 1);
        await queue.confirm(); assert.equal(entry.state, 'failed');
        assert.equal(entry.error, code === 'untrusted' ? null : code);
        assert.equal(entry.path, 'path');
    }
});

test('serial batches capture each item/category and signal completion once', async () => {
    const observed = [], completions = [];
    const queue = api.createQueue({
        upload: async entry => { observed.push(['upload', entry.file.name, entry.itemId, entry.category]); return entry.file.name; },
        register: async entry => { observed.push(['register', entry.path]); },
        completed: success => completions.push(success)
    });
    const files = [{ name: 'out.pdf' }, { name: 'return.pdf' }];
    const running = queue.add(files, 123, 6);
    files.length = 0;
    await running;
    assert.deepEqual(observed, [['upload', 'out.pdf', '123', 6], ['register', 'out.pdf'], ['upload', 'return.pdf', '123', 6], ['register', 'return.pdf']]);
    assert.deepEqual(completions, [true]);
    await queue.add([{ name: 'support.png' }], 456, 10);
    assert.equal(queue.entries[0].itemId, '123');
    assert.equal(queue.entries[2].itemId, '456');
    assert.equal(queue.entries[2].category, 10);
});

test('upload failure retries bytes; metadata failure retries only registration', async () => {
    const uploadCalls = {}, registerCalls = {}, completions = [];
    const queue = api.createQueue({
        upload: async entry => {
            const name = entry.file.name; uploadCalls[name] = (uploadCalls[name] || 0) + 1;
            if (name === 'upload-failure.pdf' && uploadCalls[name] === 1) throw new Error('network');
            return 'stored-' + name;
        },
        register: async entry => {
            const name = entry.file.name; registerCalls[name] = (registerCalls[name] || 0) + 1;
            if (name === 'metadata-failure.pdf' && registerCalls[name] === 1) throw new Error('lost reply');
        },
        completed: success => completions.push(success)
    });
    await queue.add(['success.pdf', 'upload-failure.pdf', 'metadata-failure.pdf'].map(name => ({ name })), 88, 6);
    assert.deepEqual(queue.entries.map(entry => entry.state), ['success', 'failed', 'failed']);
    assert.equal(queue.entries[1].path, null);
    assert.equal(queue.entries[2].path, 'stored-metadata-failure.pdf');
    assert.deepEqual(completions, [false]);
    await queue.retry(queue.entries[1]);
    assert.deepEqual(completions, [false, false]);
    await queue.retry();
    assert.deepEqual(completions, [false, false, true]);
    assert.deepEqual(uploadCalls, { 'success.pdf': 1, 'upload-failure.pdf': 2, 'metadata-failure.pdf': 1 });
    assert.deepEqual(registerCalls, { 'success.pdf': 1, 'metadata-failure.pdf': 2, 'upload-failure.pdf': 1 });
    await queue.retry(queue.entries[0]);
    assert.equal(registerCalls['success.pdf'], 1);
});

test('append while busy is serial and double retry cannot repeat work', async () => {
    let resolveUpload;
    const calls = [];
    const queue = api.createQueue({
        upload: entry => { calls.push(entry.file.name); return entry.file.name === 'one.pdf' ? new Promise(resolve => { resolveUpload = resolve; }) : Promise.resolve('two'); },
        register: async () => {}
    });
    const first = queue.add([{ name: 'one.pdf' }], 1, 6);
    await queue.add([{ name: 'two.pdf' }], 2, 0);
    await queue.retry();
    assert.equal(queue.running, true); assert.deepEqual(calls, ['one.pdf']);
    resolveUpload('one'); await first;
    assert.deepEqual(calls, ['one.pdf', 'two.pdf']);
    assert.equal(queue.entries[1].itemId, '2');
    assert.deepEqual(queue.entries.map(entry => entry.state), ['success', 'success']);
});

test('refresh cannot interrupt another item upload queue', async () => {
    let finish;
    const completed = api.createQueue({ upload: async () => 'first', register: async () => {} });
    const active = api.createQueue({ upload: () => new Promise(resolve => { finish = resolve; }), register: async () => {} });
    await completed.add([{ name: 'done.pdf' }], 1, 6);
    const running = active.add([{ name: 'still-uploading.pdf' }], 2, 6);
    assert.equal(api.canRefresh([completed, active]), false);
    finish('second');
    await running;
    assert.equal(api.canRefresh([completed, active]), true);
});

test('safe UMD initialization, text labels, per-item IDs and no nested forms', () => {
    const script = fs.readFileSync(path.join(__dirname, 'expense-item-evidence.js'), 'utf8');
    assert.match(script, /factory\(root\)/);
    assert.match(script, /DOMContentLoaded', \(\) => api.init\(\)/);
    assert.match(script, /if \(picker.dataset.initialized\) return/);
    assert.doesNotMatch(script, /innerHTML|response\.text\(|alert\(/);
    assert.match(script, /row.status.textContent/);
    assert.match(script, /root.confirm\(messages.refresh\)/);
    assert.match(script, /expense-evidence-upload-state/);
    assert.match(script, /data-existing-evidence-picker/);
    assert.match(script, /data-existing-evidence-candidate/);
    assert.match(script, /activityChanged\(active\)/);
    assert.equal((script.match(/root.location.reload/g) || []).length, 1);
});
