"use strict";

const assert = require("node:assert/strict");
const combobox = require("./lodging-city-combobox.js");

const state = combobox.createState();
assert.deepEqual(combobox.select(state, { code: "320500", name: "苏州市" }), { code: "320500", city: "苏州市" });
assert.equal(state.selectedCode, "320500");
assert.deepEqual(combobox.edit(state, "苏州新区"), { code: "", city: "苏州新区" });
assert.equal(state.selectedCode, "");

const first = combobox.beginRequest(state);
const second = combobox.beginRequest(state);
assert.equal(combobox.acceptResponse(state, first, [{ code: "stale" }]), false);
assert.equal(combobox.acceptResponse(state, second, [{ code: "320500" }]), true);
assert.deepEqual(state.items, [{ code: "320500" }]);

assert.equal(combobox.nextIndex(-1, 3, 1), 0);
assert.equal(combobox.nextIndex(2, 3, 1), 0);
assert.equal(combobox.nextIndex(0, 3, -1), 2);
assert.equal(combobox.nextIndex(-1, 0, 1), -1);
const zhMessages = combobox.messages({ loadingCities: "正在加载城市…", customCityOption: "将“{0}”作为自定义城市" });
const enMessages = combobox.messages({ loadingCities: "Loading cities…", customCityOption: "Use “{0}” as a custom city" });
assert.equal(zhMessages.loadingCities, "正在加载城市…");
assert.equal(combobox.formatMessage(zhMessages.customCityOption, "苏州"), "将“苏州”作为自定义城市");
assert.equal(combobox.formatMessage(enMessages.customCityOption, "London"), "Use “London” as a custom city");
assert.notEqual(zhMessages.loadingCities, enMessages.loadingCities);

const source = require("node:fs").readFileSync(require("node:path").join(__dirname, "lodging-city-combobox.js"), "utf8");
assert.match(source, /option\.textContent = item\.label/);
assert.doesNotMatch(source, /\.innerHTML\s*=/);
assert.match(source, /AbortController/);
assert.match(source, /DOMContentLoaded", \(\) => api\.init\(\)/);

console.log("lodging-city-combobox tests passed");
