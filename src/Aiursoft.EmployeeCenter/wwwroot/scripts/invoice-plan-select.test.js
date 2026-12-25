"use strict";
const assert = require("node:assert/strict");
const invoicePlans = require("./invoice-plan-select.js");

const plans = [
    { contractId: "contract-a", planId: 1, label: "A1" },
    { contractId: "contract-b", planId: 2, label: "B1" },
    { contractId: "contract-a", planId: 3, label: "A2" }
];

assert.deepEqual(
    invoicePlans.filterPlans(plans, "contract-a", 3),
    { options: [plans[0], plans[2]], selectedPlanId: "3" });
assert.deepEqual(
    invoicePlans.filterPlans(plans, "contract-b", 3, true),
    { options: [plans[1]], selectedPlanId: "" });
assert.deepEqual(
    invoicePlans.filterPlans(plans, "contract-a", null),
    { options: [plans[0], plans[2]], selectedPlanId: "" });

console.log("invoice-plan-select tests passed");
