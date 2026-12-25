"use strict";
const assert = require("node:assert/strict");
const fs = require("node:fs");
const money = require("./money-input.js");

const source = fs.readFileSync(require.resolve("./money-input.js"), "utf8");
assert.match(source, /const api = factory\(root\)/);
assert.match(source, /function \(root\)/);
assert.match(source, /if \(!jqForm\.data\("validator"\)\) return;/);
assert.match(source, /result\.empty && !showEmptyRequired/);
assert.match(source, /sync\(visible, \{ reformat: true, showEmptyRequired: false \}\)/);
assert.match(source, /DOMContentLoaded", \(\) => api\.init\(\)/);
assert.doesNotMatch(source, /DOMContentLoaded", api\.init/);

assert.deepEqual(money.parse("10000", 2), { valid: true, empty: false, value: "10000", fractionLength: 0 });
assert.equal(money.parse("10,000.25", 2).value, "10000.25");
assert.equal(money.parse("１０，０００．２５", 2).value, "10000.25");
assert.equal(money.parse("10 000", 2).value, "10000");
assert.equal(money.parse("1,,2", 2).valid, false);
assert.equal(money.parse("12,34.56", 2).valid, false);
assert.equal(money.parse("0,01", 2).valid, false);
assert.equal(money.parse("1,000", 2).value, "1000");
assert.equal(money.parse("1234,567", 2).valid, false);
assert.equal(money.parseInteractive("1,0000", 2, false, true, true, "1,000").value, "10000");
assert.equal(money.groupInvariant(money.parseInteractive("1,0000", 2, false, true, true, "1,000").value), "10,000");
assert.equal(money.parseInteractive("12,34", 2, false, true, false, "1,234").valid, false);
assert.equal(money.parseInteractive("1,,2", 2, false, true, false, "1,000").valid, false);
assert.equal(money.parse("", 2).empty, true);
assert.equal(money.parse("0", 2).value, "0");
assert.equal(money.parse("-1", 2).valid, false);
assert.equal(money.parse("-1", 2, true).value, "-1");
assert.equal(money.parse("1.2", 0).valid, false);
assert.equal(money.parse("1.234", 2).valid, false);
assert.equal(money.parse("1e4", 2).valid, false);
assert.equal(money.parse("Infinity", 2).valid, false);
assert.equal(money.parse("1.2.3", 4).valid, false);
assert.equal(money.parse("abc", 2).valid, false);
assert.equal(money.parse("999999999999999.9999", 4).value, "999999999999999.9999");
assert.equal(money.display("999999999999999.9999", 4, true), "999,999,999,999,999.9999");
assert.equal(money.parse("100.5", 0).valid, false);
assert.equal(money.parse("100.12", 2).value, "100.12");
assert.equal(money.compareInvariant("10000", "9999.9999"), 1);
assert.equal(money.compareInvariant("-2", "-1"), -1);
assert.equal(money.display("10000", 2, true), "10,000.00");
assert.equal(money.display("10000", 0, true), "10,000");
const zhMessages = { tenThousand: "万", hundredMillion: "亿", million: "百万", billion: "十亿", negative: "不允许负数金额。" };
const enMessages = { tenThousand: "", hundredMillion: "", million: "million", billion: "billion", negative: "Negative amounts are not allowed." };
assert.equal(money.magnitude("10000", zhMessages), "1 万");
assert.equal(money.magnitude("150000000", zhMessages), "1.5 亿");
assert.equal(money.magnitude("10000", enMessages), "");
assert.equal(money.magnitude("150000000", enMessages), "150 million");
assert.equal(money.magnitude("1000000000", enMessages), "1 billion");
assert.equal(money.magnitude("9999", zhMessages), "");
assert.equal(money.previewText("10000", { code: "CNY", symbol: "¥", decimals: 2 }, zhMessages), "CNY ¥10,000.00 · 1 万");
assert.equal(money.previewText("10000", { code: "JPY", symbol: "¥", decimals: 0 }, enMessages), "JPY ¥10,000");
assert.equal(money.parse("-1", 2, false, false, zhMessages).error, "不允许负数金额。");
assert.equal(money.parse("-1", 2, false, false, enMessages).error, "Negative amounts are not allowed.");
assert.doesNotMatch(money.previewText("150000000", { code: "GBP", symbol: "£", decimals: 2 }, enMessages), /[万亿億]/);

const originalDocument = global.document;
global.document = {
    createElement() {
        let text = "";
        return {
            set textContent(value) { text = String(value); },
            get innerHTML() { return text.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/\"/g, "&quot;"); }
        };
    },
    querySelector() { return null; }
};
const staticRow = {
    dataset: { moneyConfirmLabel: "Net <calculated>" },
    querySelector(selector) {
        return selector === "[data-money-confirm-value]" ? { textContent: "CNY ¥3,539.82 <unsafe>" } : null;
    }
};
const form = { elements: [], querySelectorAll(selector) { return selector === "[data-money-confirm-calculated]" ? [staticRow] : []; } };
assert.deepEqual(money.confirmationItems(form), [{ label: "Net <calculated>", value: "CNY ¥3,539.82 <unsafe>" }]);
const rows = money.confirmationRows(form);
assert.match(rows, /Net &lt;calculated&gt;/);
assert.match(rows, /&lt;unsafe&gt;/);
assert.doesNotMatch(rows, /<unsafe>/);
global.document = originalDocument;

console.log("money-input tests passed");
