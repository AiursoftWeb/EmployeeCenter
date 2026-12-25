"use strict";
const assert = require("node:assert/strict");
const invoiceSplit = require("./billing-invoice-split.js");

assert.deepEqual(invoiceSplit.splitGross("4000", "0.13", 2), {
    net: "3539.82", tax: "460.18", gross: "4000.00"
});
assert.deepEqual(invoiceSplit.splitGross("6000.00", "0.130000", 2), {
    net: "5309.73", tax: "690.27", gross: "6000.00"
});
assert.deepEqual(invoiceSplit.splitGross("4000", "0", 2), {
    net: "4000.00", tax: "0.00", gross: "4000.00"
});
assert.deepEqual(invoiceSplit.splitGross("100", "0.13", 0), {
    net: "88", tax: "12", gross: "100"
});
assert.deepEqual(invoiceSplit.splitGross("999999999999999.9999", "0.12345678", 4), {
    net: "890109898130660.6204", tax: "109890101869339.3795", gross: "999999999999999.9999"
});
assert.deepEqual(invoiceSplit.splitGross("0.0001", "1", 4), {
    net: "0.0001", tax: "0.0000", gross: "0.0001"
});
assert.equal(invoiceSplit.splitGross("", "0.13", 2), null);
assert.equal(invoiceSplit.splitGross("abc", "0.13", 2), null);
assert.equal(invoiceSplit.splitGross("1.001", "0.13", 2), null);
assert.equal(invoiceSplit.splitGross("-1", "0.13", 2), null);
assert.equal(invoiceSplit.splitGross("0", "0.13", 2), null);
assert.equal(invoiceSplit.splitGross("1", "1.000001", 2), null);
assert.equal(invoiceSplit.group("4000.00", 2), "4,000.00");
assert.equal(invoiceSplit.group("3539.82", 2), "3,539.82");
assert.equal(invoiceSplit.group("460.18", 2), "460.18");

console.log("billing invoice split tests passed");
