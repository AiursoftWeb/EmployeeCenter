(() => {
    'use strict';
    const project = document.getElementById('ProjectId');
    if (!project || project.dataset.budgetBound) return;
    project.dataset.budgetBound = 'true';
    const form = document.getElementById('stage-editor');
    const error = document.getElementById('contract-budget-error');
    const save = document.getElementById('create-prepayment-draft');
    function units(value) {
        const negative = value.startsWith('-');
        const [whole, fraction = ''] = value.replace(/^-/, '').split('.');
        return BigInt(whole + fraction.padEnd(4, '0')) * (negative ? -1n : 1n);
    }
    function validate() {
        const money = globalThis.EmployeeCenterMoney;
        const amount = document.getElementById('ContractAmount');
        if (!error || !save || !amount) return true;
        const option = project.selectedOptions[0];
        let message = error.dataset.unavailable;
        let blocked = true;
        if (money && option) {
            try {
                const budget = JSON.parse(option.dataset.budget);
                const available = money.parse(option.dataset.available, 4, true);
                const entered = money.parse(amount.value, 4);
                if (budget.Controlled && available.valid && !available.empty) {
                    message = '';
                    blocked = !entered.valid || entered.empty || Boolean(money.validationMessage(amount));
                    if (entered.valid && !entered.empty && units(entered.value) > units(available.value)) {
                        const difference = (units(entered.value) - units(available.value)).toString().padStart(5, '0');
                        const shortfall = difference.slice(0, -4) + '.' + difference.slice(-4);
                        const values = [available.value, entered.value, shortfall].map(value => money.display(value, 4));
                        message = money.formatMessage(error.dataset.exceeded, ...values, option.dataset.currency);
                        blocked = true;
                    }
                }
            } catch (_) { /* Missing or malformed budget data must not enable saving. */ }
        }
        error.textContent = message;
        error.hidden = !message;
        amount.setCustomValidity(message || (money ? money.validationMessage(amount) : ''));
        amount.setAttribute('aria-invalid', message || (amount.value && blocked) ? 'true' : 'false');
        // Incomplete fields must still allow a native validation attempt.
        save.disabled = Boolean(message);
        return !blocked;
    }
    function update() {
        const option = project.selectedOptions[0];
        if (!option) {
            document.getElementById('project-budget-summary').textContent = error.dataset.unavailable;
            validate();
            return;
        }
        const currency = option.dataset.currency;
        document.getElementById('BuyerCompanyEntityId').value = option.dataset.buyer;
        document.getElementById('project-buyer-display').value = option.dataset.buyer;
        document.getElementById('Currency').value = currency;
        document.getElementById('project-currency-display').value = currency;
        document.getElementById('project-currency-display').dispatchEvent(new Event('change', { bubbles: true }));
        document.getElementById('Currency').dispatchEvent(new Event('change', { bubbles: true }));
        let budget;
        try {
            budget = JSON.parse(option.dataset.budget);
            if (!budget || typeof budget.Controlled !== 'boolean') throw new Error('Invalid budget');
        }
        catch (_) {
            document.getElementById('project-budget-summary').textContent = error.dataset.unavailable;
            validate();
            return;
        }
        const display = new Intl.NumberFormat(document.documentElement.lang || 'zh-CN', { maximumFractionDigits: 4 });
        const summary = document.getElementById('project-budget-summary');
        const values = [currency, ...[budget.Budget, budget.Committed, budget.Actual, budget.Available].map(value => display.format(value))];
        summary.textContent = budget.Controlled
            ? summary.dataset.summary.replace(/\{(\d+)\}/g, (_, index) => values[Number(index)])
            : summary.dataset.unavailable;
        validate();
    }
    // Delegation survives the money helper replacing the original amount input.
    for (const eventName of ['input', 'change', 'compositionend', 'focusout', 'money-input-enhanced']) {
        form.addEventListener(eventName, event => {
            if (event.target.id === 'ContractAmount') validate();
        });
    }
    // Registered before the layout's money confirmation handler; also guards Enter.
    document.addEventListener('submit', event => {
        if (event.target === form && !validate()) {
            event.preventDefault();
            event.stopImmediatePropagation();
            document.getElementById('ContractAmount').reportValidity();
        }
    }, true);
    project.addEventListener('change', update);
    document.addEventListener('DOMContentLoaded', update, { once: true });
    update();
})();
