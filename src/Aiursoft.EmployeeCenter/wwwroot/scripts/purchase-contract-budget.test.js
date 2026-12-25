'use strict';
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
const money = require('./money-input.js');
// Configure standalone money API messages without a browser document.
money.loadMessages({});
global.document = { getElementById: () => null };
function element(id) {
    return { id, dataset: {}, value: '', listeners: {}, attributes: {},
        addEventListener(type, handler) { (this.listeners[type] ||= []).push(handler); },
        dispatchEvent(event) { event.target ||= this; for (const fn of this.listeners[event.type] || []) fn(event); },
        setAttribute(key, value) { this.attributes[key] = value; },
        setCustomValidity(value) { this.validityMessage = value; }, reportValidity() {} };
}
const ids = ['ProjectId', 'stage-editor', 'ContractAmount', 'contract-budget-error', 'create-prepayment-draft', 'BuyerCompanyEntityId', 'project-buyer-display', 'Currency', 'project-currency-display', 'project-budget-summary'];
const elements = Object.fromEntries(ids.map(id => [id, element(id)]));
const doc = element('document');
doc.documentElement = { lang: 'en-GB' };
doc.getElementById = id => elements[id];
const project = elements.ProjectId;
const amount = elements.ContractAmount;
const form = elements['stage-editor'];
const error = elements['contract-budget-error'];
const button = elements['create-prepayment-draft'];
error.dataset = { unavailable: 'Activate budget before saving', exceeded: 'Available {0}; entered {1}; shortfall {2}; {3}' };
elements['project-budget-summary'].dataset = { summary: '{0} {4}', unavailable: error.dataset.unavailable };
function option(available, controlled = true) { return { dataset: { buyer: '1', currency: 'CNY', available, budget: JSON.stringify({ Controlled: controlled, Budget: 800, Committed: 0, Actual: 500, Available: Number(available) }) } }; }
project.selectedOptions = [option('300')];
amount.value = '2,000.00';
// Currency resolution falls back to the money API's default CNY precision.
amount.form = { querySelector: () => null, elements: { namedItem: () => null } };
const context = vm.createContext({ document: doc, EmployeeCenterMoney: money, Intl, BigInt, Event: function(type) { this.type = type; } });
const source = fs.readFileSync(require.resolve('./purchase-contract-budget.js'), 'utf8');
vm.runInContext(source, context);
assert.equal(button.disabled, true, 'restored POST amount checked immediately');
assert.match(error.textContent, /Available 300; entered 2,000.00; shortfall 1,700.0000/);
function input(value) { amount.value = value; form.dispatchEvent({ type: 'input', target: amount }); }
input('300.00'); assert.equal(button.disabled, false); assert.equal(error.hidden, true);
input('300.01'); assert.equal(button.disabled, true); assert.match(error.textContent, /0.0100/);
input('299.99'); assert.equal(button.disabled, false); assert.equal(amount.validityMessage, '');
input(''); assert.equal(button.disabled, false); assert.equal(error.hidden, true);
input('2,000.00');
project.selectedOptions = [option('2500')]; project.dispatchEvent({ type: 'change' });
assert.equal(button.disabled, false);
project.selectedOptions = [option('300')]; project.dispatchEvent({ type: 'change' });
assert.equal(button.disabled, true);
let prevented = false, stopped = false;
doc.dispatchEvent({ type: 'submit', target: form, preventDefault() { prevented = true; }, stopImmediatePropagation() { stopped = true; } });
assert.equal(prevented && stopped, true);
project.selectedOptions = [option('0', false)]; project.dispatchEvent({ type: 'change' });
assert.equal(button.disabled, true); assert.equal(error.textContent, error.dataset.unavailable);
project.selectedOptions = [option('300')]; project.selectedOptions[0].dataset.budget = '{'; project.dispatchEvent({ type: 'change' });
assert.equal(button.disabled, true); assert.equal(error.textContent, error.dataset.unavailable);
project.selectedOptions = []; project.dispatchEvent({ type: 'change' }); assert.equal(button.disabled, true);
project.selectedOptions = [option('999999999999999.9999')]; input('999999999999999.99');
assert.equal(error.hidden, true, 'exact large decimals never round into overspend');
project.selectedOptions = [option('0.2999')]; input('0.30'); assert.match(error.textContent, /0.0001/);
project.selectedOptions = [option('-0.01')]; input('0.01'); assert.match(error.textContent, /0.0200/);
const count = doc.listeners.submit.length;
vm.runInContext(source, context); assert.equal(doc.listeners.submit.length, count, 'no double binding');
project.selectedOptions = [option('300')]; input('100');
form.dispatchEvent({ type: 'money-input-enhanced', target: amount }); assert.equal(button.disabled, false);
console.log('purchase-contract-budget focused DOM assertions passed');
