"use strict";

const assert = require("node:assert/strict");
const form = require("./expense-category-form.js");

assert.deepEqual(form.fieldsForCategory("PrivateCar"), ["PrivateCarOrigin", "PrivateCarDestination", "PrivateCarDistanceKm", "RatePerKm", "VehiclePlate"]);
assert.deepEqual(form.fieldsForCategory("Fuel"), ["FuelOrigin", "FuelDestination", "FuelDistanceKm"]);
assert.deepEqual(form.fieldsForCategory("Toll"), ["TollOrigin", "TollDestination"]);
assert.deepEqual(form.fieldsForCategory("Meal"), ["MealType", "AttendeeCount", "DiningLocation", "BusinessPurpose"]);
assert.deepEqual(form.fieldsForCategory("RideHailing"), ["PickupLocation", "DropoffLocation"]);
assert.deepEqual(form.fieldsForCategory("Lodging"), ["CheckInDate", "CheckOutDate", "City", "LodgingCityCode", "HotelName"]);
assert.deepEqual(form.fieldsForCategory("Transport"), ["TransportOrigin", "TransportDestination", "TransportMode"]);
assert.deepEqual(form.fieldsForCategory("Other"), []);

assert.equal(form.multiplyMoney("150", "2", 2), "300.00");
assert.equal(form.multiplyMoney("1.005", "1", 2), "1.01");
assert.equal(form.multiplyMoney("999999999999.9999", "9999.9999", 4), "9999999899999999.0000");
assert.equal(form.multiplyMoney("1.2345", "2.3456", 0), "3");
assert.equal(form.multiplyMoney("bad", "2", 2), "");
assert.equal(form.groupMoney("1234567.5", 2), "1,234,567.50");
assert.equal(form.taxPercentDisplay("0.13"), "13.00%");
assert.equal(form.taxPercentDisplay("0.123456"), "12.35%");
assert.equal(form.paymentSourceHint("EmployeePersonalAdvance"), "Paid personally by the claim submitter; included in employee reimbursement.");
assert.equal(form.paymentSourceHint("CompanyBankTransfer"), "Already paid by the company; recorded as project cost and excluded from employee reimbursement.");
assert.equal(form.paymentSourceHint(""), "Select who funded this expense.");
const zhMessages = { employeeAdvanceHint: "由申请人个人垫付。", companyTransferHint: "已由公司付款。", paymentSourceHint: "请选择付款方。" };
assert.equal(form.paymentSourceHint("EmployeePersonalAdvance", zhMessages), "由申请人个人垫付。");
assert.equal(form.paymentSourceHint("CompanyBankTransfer", zhMessages), "已由公司付款。");
assert.equal(form.paymentSourceHint("", zhMessages), "请选择付款方。");
assert.notEqual(form.paymentSourceHint("EmployeePersonalAdvance", zhMessages), form.paymentSourceHint("EmployeePersonalAdvance"));

function fakeControl(name) {
    return { name, value: "", disabled: false, listeners: {}, addEventListener(type, action) { this.listeners[type] = action; }, setAttribute() {} };
}
const controls = Object.fromEntries(["CategoryCode", "OriginalAmount", "PaymentSource", "TransportOrigin", "TransportDestination", "TransportMode", "MealType", "AttendeeCount", "City"].map(name => [name, fakeControl(name)]));
const sections = ["Transport", "Meal", "Lodging"].map(category => ({
    dataset: { expenseCategorySection: category }, hidden: true,
    querySelectorAll() { return form.fieldsForCategory(category).map(name => controls[name]).filter(Boolean); }
}));
const fakeForm = {
    dataset: {}, elements: { namedItem(name) { return controls[name]; } },
    matches() { return true; }, addEventListener() {}, querySelector() { return null; },
    querySelectorAll(selector) { return selector === "[data-expense-category-section]" ? sections : []; }
};
form.init(fakeForm);
assert.equal(sections[0].hidden, true);
assert.equal(controls.TransportMode.disabled, true);
assert.equal(controls.TransportMode.value, "");
function selectCategory(category) { controls.CategoryCode.value = category; controls.CategoryCode.listeners.change(); }
for (const nextCategory of ["Meal", "Lodging"]) {
    selectCategory("Transport");
    assert.equal(sections[0].hidden, false);
    for (const name of form.fieldsForCategory("Transport")) assert.equal(controls[name].disabled, false);
    controls.TransportOrigin.value = "苏州"; controls.TransportDestination.value = "上海"; controls.TransportMode.value = "1";
    controls.OriginalAmount.value = "60";
    form.init(fakeForm);
    assert.equal(controls.TransportOrigin.value, "苏州", "reinitialization preserves the active route");
    selectCategory(nextCategory);
    assert.equal(sections[0].hidden, true);
    for (const name of form.fieldsForCategory("Transport")) { assert.equal(controls[name].disabled, true); assert.equal(controls[name].value, ""); }
    selectCategory("Transport");
    assert.equal(controls.TransportMode.value, "");
    assert.equal(controls.OriginalAmount.value, "60", "transport must not calculate or clear the ticket total");
}
console.log("expense-category-form tests passed");
