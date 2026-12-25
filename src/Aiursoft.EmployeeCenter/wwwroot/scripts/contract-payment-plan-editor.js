(() => {
    'use strict';
    const editor = document.getElementById('stage-editor');
    const helper = document.getElementById('payment-plan-assistant');
    if (!editor || !helper || helper.dataset.bound) return;
    helper.dataset.bound = 'true';
    const rows = document.getElementById('stage-rows');
    const timing = document.getElementById('plan-timing');
    const advanced = document.getElementById('stage-advanced');
    const errors = document.getElementById('payment-plan-errors');
    const summary = document.getElementById('payment-plan-summary');
    const add = document.getElementById('add-stage');
    const template = rows.firstElementChild.cloneNode(true);
    const field = (row, name) => row.querySelector(`[data-field="${name}"]`);
    const allRows = () => Array.from(rows.children);
    let manual = new WeakSet();
    let touched = new WeakSet();
    let submitted = helper.dataset.posted === 'true';
    let pristine = helper.dataset.preserve !== 'true';
    let previousMode = timing.value;
    let pendingMode = false;
    let transition = null;
    const decision = document.getElementById('payment-mode-decision');
    const decisionText = document.getElementById('payment-mode-message');
    const retain = document.getElementById('retain-stage-values');
    let advancedUsed = allRows().length > 2 || allRows().some(row => row.querySelector('.stage-basis').value === 'fixed');
    const number = (value, scale = 4) => {
        const parsed = globalThis.EmployeeCenterMoney?.parse(value, scale);
        if (!parsed?.valid || parsed.empty || /[.,]$/.test(value)) return null;
        const [whole, fraction = ''] = parsed.value.split('.');
        return BigInt(whole + fraction.padEnd(4, '0'));
    };
    const decimal = units => `${units / 10000n}.${(units % 10000n).toString().padStart(4, '0')}`;
    const currency = () => document.getElementById('Currency')?.value || helper.dataset.currency;
    const scale = () => Number(document.getElementById('project-currency-display')?.selectedOptions[0]?.dataset.currencyDecimals ?? helper.dataset.decimals ?? (currency() === 'JPY' ? 0 : 2));
    const money = value => `${currency()} ${globalThis.EmployeeCenterMoney.display(decimal(value).replace(/\.?0+$/, ''), scale(), true)}`;
    const amount = () => document.getElementById('ContractAmount')?.value ?? helper.dataset.amount;
    function reset() {
        transition = null;
        previousMode = timing.value;
        rows.replaceChildren();
        const count = timing.value === 'Staged' ? 2 : 1;
        for (let index = 0; index < count; index++) {
            const row = template.cloneNode(true);
            row.querySelectorAll('input').forEach(input => input.value = '');
            row.querySelector('.stage-basis').value = 'percentage';
            field(row, 'Timing').value = timing.value === 'Staged' ? (index ? 'AfterAcceptance' : 'BeforeDelivery') : timing.value;
            field(row, 'Percentage').value = count === 1 ? '100' : '';
            field(row, 'Currency').value = currency();
            field(row, 'Allocation').value = '';
            field(row, 'RequiresInvoiceBeforePayment').value = '';
            rows.append(row);
        }
        pristine = true;
        touched = new WeakSet();
        submitted = false;
        pendingMode = false;
        advancedUsed = false;
        advanced.open = false;
        update();
    }
    function update() {
        decision.hidden = !transition;
        retain.hidden = !pendingMode;
        rows.inert = pendingMode;
        const list = allRows();
        const staged = timing.value === 'Staged';
        errors.replaceChildren();
        editor.querySelectorAll('.stage-field-error').forEach(error => error.remove());
        const problems = new Map();
        const issue = (input, message) => { if (!problems.has(input)) problems.set(input, message); };
        timing.setCustomValidity('');
        list.forEach((row, index) => {
            row.hidden = false;
            let title = row.querySelector('.stage-title');
            if (!title) { title = document.createElement('h6'); title.className = 'stage-title'; row.prepend(title); }
            title.textContent = `${index + 1}. ${field(row, 'Timing').value === 'BeforeDelivery' ? helper.dataset.advance : helper.dataset.balance}`;
            row.querySelectorAll('[data-field]').forEach(input => {
                input.name = `stages[${index}].${input.dataset.field}`;
                input.id = `payment-stage-${index}-${input.dataset.field}`;
                input.setCustomValidity('');
                input.removeAttribute('aria-invalid');
                input.removeAttribute('aria-describedby');
            });
            const fixed = row.querySelector('.stage-basis').value === 'fixed';
            row.querySelectorAll('.stage-fixed').forEach(input => {
                input.disabled = !fixed;
                input.closest('label')?.classList.toggle('d-none', !fixed);
            });
            const percent = field(row, 'Percentage');
            // Fixed stages post zero without destroying a manually entered percentage retained in the editor.
            percent.disabled = fixed;
            percent.required = !fixed;
            percent.min = '0.0001';
            percent.closest('label').classList.toggle('d-none', fixed);
            field(row, 'FixedAmount').required = fixed;
            row.querySelector('.stage-basis').closest('label').classList.toggle('d-none', !advanced.open && !fixed);
            field(row, 'Timing').closest('label').classList.toggle('d-none', !advanced.open && !advancedUsed && !pendingMode);
            row.querySelector('.remove-stage').classList.toggle('d-none', !advanced.open);
            row.querySelector('.remove-stage').disabled = list.length === 1;
        });
        add.classList.toggle('d-none', !advanced.open);
        add.disabled = pendingMode || list.length >= 20;
        if (pendingMode || (!staged && (list.length !== 1 || list.some(row => field(row, 'Timing').value !== timing.value)))) issue(timing, helper.dataset.modeError);
        list.forEach(row => {
            if (!['BeforeDelivery', 'AfterAcceptance'].includes(field(row, 'Timing').value)) issue(field(row, 'Timing'), helper.dataset.modeError);
        });
        if (staged && (!list.some(row => field(row, 'Timing').value === 'BeforeDelivery') || !list.some(row => field(row, 'Timing').value === 'AfterAcceptance'))) {
            list.forEach(row => issue(field(row, 'Timing'), helper.dataset.timingError));
        }
        const total = number(amount(), scale());
        const fixedTotal = document.getElementById('fixed-contract-total');
        if (fixedTotal) fixedTotal.textContent = total === null ? '—' : money(total);
        const fixed = list[0].querySelector('.stage-basis').value === 'fixed';
        const values = list.map(row => number(field(row, fixed ? 'FixedAmount' : 'Percentage').value, fixed ? scale() : 4));
        const validValues = values.every(value => value !== null && value > 0n);
        const sum = validValues ? values.reduce((a, b) => a + b, 0n) : null;
        const validSum = validValues && sum === (fixed ? total : 1000000n) && list.every(row => (row.querySelector('.stage-basis').value === 'fixed') === fixed);
        list.forEach(row => {
            const input = field(row, row.querySelector('.stage-basis').value === 'fixed' ? 'FixedAmount' : 'Percentage');
            const value = number(input.value, row.querySelector('.stage-basis').value === 'fixed' ? scale() : 4);
            if (value === null || value <= 0n) issue(input, helper.dataset.amountError);
        });
        if (validValues && !validSum) issue(field(list[0], fixed ? 'FixedAmount' : 'Percentage'), helper.dataset.sumError);
        const triggers = list.map(row => field(row, 'Trigger').value.trim().toLowerCase());
        list.forEach((row, index) => {
            for (const name of ['Trigger', 'RequiresInvoiceBeforePayment']) if (!field(row, name).value.trim()) issue(field(row, name), (name === 'Trigger' ? helper.dataset.triggerError : helper.dataset.invoiceError) || helper.dataset.requiredError);
            if (fixed) {
                if (field(row, 'Currency').value !== currency()) issue(field(row, 'FixedAmount'), helper.dataset.fixedError);
                const policy = field(row, 'Allocation');
                if (!policy.value || policy.value !== field(list[0], 'Allocation').value) issue(policy, helper.dataset.fixedError);
                if (triggers.indexOf(triggers[index]) !== index) issue(field(row, 'Trigger'), helper.dataset.fixedError);
            }
        });
        summary.textContent = '';
        if (total !== null && total > 0n && validSum) {
            const quantum = 10n ** BigInt(4 - scale());
            let assigned = 0n, advance = 0n, balance = 0n;
            list.forEach((row, index) => {
                const value = fixed ? values[index] : index === list.length - 1 ? total - assigned : ((total * values[index] + 500000n * quantum) / (1000000n * quantum)) * quantum;
                assigned += value;
                if (value <= 0n) issue(field(row, fixed ? 'FixedAmount' : 'Percentage'), helper.dataset.amountError);
                if (field(row, 'Timing').value === 'BeforeDelivery') advance += value; else balance += value;
            });
            if (advance >= 0n && balance >= 0n) summary.textContent = helper.dataset.summary.replace(/\{(\d+)\}/g, (_, index) => [money(total), money(advance), money(balance)][index]);
        } else {
            summary.textContent = helper.dataset.summary.replace(/\{(\d+)\}/g, (_, index) => index === '0' && total !== null && total > 0n ? money(total) : '—');
        }
        for (const [input, message] of problems) {
            input.setCustomValidity(message);
            if (pendingMode || (!submitted && !touched.has(input) && !(message === helper.dataset.sumError && list.some(row => touched.has(field(row, fixed ? 'FixedAmount' : 'Percentage')))))) continue;
            input.setAttribute('aria-invalid', 'true');
            const feedback = document.createElement('span');
            feedback.id = `${input.id}-error`;
            feedback.className = 'd-block text-danger stage-field-error';
            feedback.textContent = message;
            input.setAttribute('aria-describedby', feedback.id);
            (input.closest('label') || errors).append(feedback);
        }
    }
    function cancelTransition() {
        if (!transition) return;
        rows.replaceChildren(...transition.rows);
        transition.values.forEach(([input, value]) => { input.value = value; });
        ({ manual, touched, submitted, advancedUsed, pristine } = transition);
        advanced.open = transition.open;
        timing.value = previousMode;
        pendingMode = false;
        transition = null;
        update();
    }
    timing.addEventListener('change', () => {
        const requested = timing.value;
        if (transition && pendingMode) cancelTransition();
        else if (transition) {
            previousMode = transition.target;
            transition = null;
        }
        if (requested === previousMode) return;
        timing.value = requested;
        if (pristine && requested) reset();
        else {
            const inputs = Array.from(rows.querySelectorAll('input,select'));
            transition = { target: requested, rows: allRows(), values: inputs.map(input => [input, input.value]),
                manual: new WeakSet(inputs.filter(input => manual.has(input))),
                touched: new WeakSet([...inputs, timing].filter(input => touched.has(input))),
                submitted, advancedUsed, pristine, open: advanced.open };
            pendingMode = true;
            decisionText.textContent = helper.dataset.transition;
            update();
            retain.focus();
        }
    });
    retain.addEventListener('click', () => {
        if (!pendingMode) return;
        const list = allRows();
        const canSplit = timing.value === 'Staged' && previousMode === 'BeforeDelivery' &&
            list.length === 1 && field(list[0], 'Timing').value === 'BeforeDelivery' &&
            list[0].querySelector('.stage-basis').value === 'percentage' && !advancedUsed &&
            helper.dataset.preserve !== 'true';
        pendingMode = false;
        if (canSplit) {
            const row = template.cloneNode(true);
            row.querySelectorAll('input').forEach(input => { input.value = ''; });
            row.querySelector('.stage-basis').value = 'percentage';
            field(row, 'Timing').value = 'AfterAcceptance';
            field(row, 'Currency').value = currency();
            field(row, 'Allocation').value = '';
            field(row, 'RequiresInvoiceBeforePayment').value = '';
            rows.append(row);
            decisionText.textContent = helper.dataset.split;
        } else {
            advancedUsed = true;
            advanced.open = true;
            decisionText.textContent = helper.dataset.manual;
        }
        update();
        (canSplit ? field(list[0], 'Percentage') : field(list[0], 'Timing')).focus();
    });
    document.getElementById('cancel-mode-change').addEventListener('click', () => {
        cancelTransition();
        timing.focus();
    });
    document.getElementById('reset-stage-template').addEventListener('click', () => {
        if (timing.value && window.confirm(helper.dataset.reset)) reset();
    });
    rows.addEventListener('input', event => {
        pristine = false;
        manual.add(event.target);
        if (event.target.value.trim()) touched.add(event.target);
        const list = allRows();
        if (!advancedUsed && timing.value === 'Staged' && list.length === 2 && event.target === field(list[0], 'Percentage') && list.every(row => row.querySelector('.stage-basis').value === 'percentage')) {
            const balance = field(list[1], 'Percentage');
            const value = number(event.target.value);
            if (!manual.has(balance)) balance.value = value !== null && value > 0n && value < 1000000n ? decimal(1000000n - value) : '';
        }
        update();
    });
    rows.addEventListener('change', event => {
        pristine = false;
        manual.add(event.target);
        if (event.target.value.trim()) touched.add(event.target);
        if (event.target.classList.contains('stage-basis')) advancedUsed = true;
        update();
    });
    rows.addEventListener('focusout', event => {
        touched.add(event.target);
        update();
    });
    // Native validation happens before submit (including Enter/requestSubmit).
    editor.addEventListener('invalid', () => { submitted = true; advanced.open = true; update(); }, true);
    document.addEventListener('submit', event => {
        if (event.target !== editor) return;
        submitted = true;
        update();
        if (!editor.checkValidity()) {
            event.preventDefault();
            event.stopImmediatePropagation();
            editor.reportValidity();
        }
    }, true);
    rows.addEventListener('click', event => {
        if (event.target.classList.contains('remove-stage') && rows.children.length > 1) {
            event.target.closest('.stage-row').remove(); pristine = false; advancedUsed = true; update();
        }
    });
    add.addEventListener('click', () => {
        if (rows.children.length >= 20) return;
        const row = template.cloneNode(true);
        row.querySelectorAll('input').forEach(input => input.value = '');
        row.querySelector('.stage-basis').value = 'percentage';
        field(row, 'Timing').value = '';
        field(row, 'Currency').value = currency();
        field(row, 'RequiresInvoiceBeforePayment').value = '';
        field(row, 'Allocation').value = '';
        rows.append(row); pristine = false; advancedUsed = true; update();
    });
    advanced.addEventListener('toggle', update);
    for (const type of ['input', 'change', 'money-input-enhanced']) editor.addEventListener(type, event => {
        if (['ContractAmount', 'Currency', 'project-currency-display'].includes(event.target.id)) update();
    });
    // Restored and saved values are always owned by the user, including blank fields.
    if (!pristine) rows.querySelectorAll('input,select').forEach(input => manual.add(input));
    advanced.open = advancedUsed;
    document.addEventListener('DOMContentLoaded', update, { once: true });
    update();
})();
