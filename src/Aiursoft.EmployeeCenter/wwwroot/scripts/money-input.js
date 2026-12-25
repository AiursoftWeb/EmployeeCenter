(function (root, factory) {
    const api = factory(root);
    if (typeof module === "object" && module.exports) module.exports = api;
    else {
        root.EmployeeCenterMoney = api;
        api.init();
        if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", () => api.init(), { once: true });
    }
})(typeof globalThis !== "undefined" ? globalThis : this, function (root) {
    "use strict";

    const selector = "input[data-money-input]";
    const symbols = { CNY: "¥", JPY: "¥", USD: "$", HKD: "HK$", EUR: "€", GBP: "£" };
    let managedCurrencies = {};
    let dialog;
    let pendingForm;
    let confirmedForm;
    let configuredMessages;
    const defaultMessages = {
        amount: "Amount", required: "This amount is required.", negative: "Negative amounts are not allowed.",
        oneSeparator: "Use only one decimal separator.", decimalOnly: "Enter a decimal amount without letters or scientific notation.",
        commaGroups: "Use commas only as groups of three digits (for example, 10,000).", validAmount: "Enter a valid amount.",
        decimalPlaces: "This currency allows {0} decimal places.", oneDecimalPlace: "This currency allows one decimal place.",
        completeAmount: "Enter a complete amount.", minimumAmount: "Enter an amount of at least {0}.", maximumAmount: "Enter an amount no greater than {0}.",
        confirmTitle: "Confirm financial submission", verifyAmounts: "Verify these amounts before posting.", cancel: "Cancel",
        confirmSubmit: "Confirm submit", submitQuestion: "Submit this financial transaction?", reference: "Reference",
        calculatedAmount: "Calculated amount", tenThousand: "", hundredMillion: "", million: "million", billion: "billion"
    };

    function loadMessages(source) {
        if (source) return Object.assign({}, defaultMessages, source);
        if (configuredMessages) return configuredMessages;
        let parsed = {};
        try { parsed = JSON.parse(document.getElementById("finance-ui-messages")?.textContent || "{}"); }
        catch (_) { parsed = {}; }
        configuredMessages = Object.assign({}, defaultMessages, parsed);
        return configuredMessages;
    }

    function formatMessage(template, ...values) {
        return String(template ?? "").replace(/\{(\d+)\}/g, (_, index) => values[Number(index)] ?? "");
    }

    function normalizeCharacters(value) {
        return String(value ?? "")
            .replace(/[０-９]/g, character => String(character.charCodeAt(0) - 0xFF10))
            .replace(/[，﹐､]/g, ",")
            .replace(/[．。]/g, ".")
            .replace(/[－−]/g, "-")
            .replace(/[\s\u00a0\u3000]/g, "");
    }

    function parse(value, decimals = 2, allowNegative = false, partial = false, messageConfig) {
        const messages = loadMessages(messageConfig);
        const normalized = normalizeCharacters(value);
        if (normalized === "") return { valid: true, empty: true, value: "" };
        if (partial && (normalized === "-" || normalized === "." || normalized === "-.")) {
            return allowNegative || normalized[0] !== "-"
                ? { valid: true, partial: true, value: normalized }
                : { valid: false, error: messages.negative };
        }
        if ((normalized.match(/\./g) || []).length > 1) return { valid: false, error: messages.oneSeparator };
        if (/[eE+]|[A-Za-z]/.test(normalized) || !/^-?[0-9,]+(?:\.[0-9]*)?$/.test(normalized)) {
            return { valid: false, error: messages.decimalOnly };
        }
        if (normalized.startsWith("-") && !allowNegative) return { valid: false, error: messages.negative };
        const unsigned = normalized.startsWith("-") ? normalized.slice(1) : normalized;
        const [rawInteger, fraction = ""] = unsigned.split(".");
        if (!/^\d+$/.test(rawInteger) && !/^\d{1,3}(?:,\d{3})+$/.test(rawInteger)) {
            return { valid: false, error: messages.commaGroups };
        }
        if (!/^\d*$/.test(fraction)) return { valid: false, error: messages.validAmount };
        const scale = Math.max(0, Math.min(4, Number.isInteger(Number(decimals)) ? Number(decimals) : 2));
        if (fraction.length > scale) return { valid: false, error: scale === 1 ? messages.oneDecimalPlace : formatMessage(messages.decimalPlaces, scale) };
        const integer = rawInteger.replace(/,/g, "").replace(/^0+(?=\d)/, "");
        const sign = normalized.startsWith("-") && (integer !== "0" || /[1-9]/.test(fraction)) ? "-" : "";
        return { valid: true, empty: false, value: sign + integer + (fraction ? "." + fraction : ""), fractionLength: fraction.length };
    }

    function groupInvariant(value, keepTrailingDecimal = false) {
        if (value === "" || value === "-" || value === "." || value === "-.") return value;
        const negative = value.startsWith("-");
        const unsigned = negative ? value.slice(1) : value;
        const pieces = unsigned.split(".");
        const grouped = pieces[0].replace(/\B(?=(\d{3})+(?!\d))/g, ",");
        return (negative ? "-" : "") + grouped + (pieces.length > 1 ? "." + pieces[1] : keepTrailingDecimal ? "." : "");
    }

    function display(value, decimals = 2, pad = false) {
        const result = parse(value, decimals, true);
        if (!result.valid || result.empty) return result.empty ? "" : String(value);
        const [integer, fraction = ""] = result.value.split(".");
        const scale = Math.max(0, Math.min(4, Number(decimals) || 0));
        const shownFraction = pad ? fraction.padEnd(scale, "0") : fraction;
        return groupInvariant(integer + (shownFraction ? "." + shownFraction : pad && scale ? "." + "0".repeat(scale) : ""));
    }

    function magnitude(value, messageConfig) {
        const messages = loadMessages(messageConfig);
        const number = Number(value);
        if (!Number.isFinite(number)) return "";
        const absolute = Math.abs(number);
        const useChineseUnits = Boolean(messages.tenThousand && messages.hundredMillion);
        const divisor = useChineseUnits
            ? (absolute >= 100000000 ? 100000000 : absolute >= 10000 ? 10000 : 0)
            : (absolute >= 1000000000 ? 1000000000 : absolute >= 1000000 ? 1000000 : 0);
        const suffix = useChineseUnits
            ? (absolute >= 100000000 ? messages.hundredMillion : absolute >= 10000 ? messages.tenThousand : "")
            : (absolute >= 1000000000 ? messages.billion : absolute >= 1000000 ? messages.million : "");
        if (!divisor || !suffix) return "";
        const magnitudeValue = absolute / divisor;
        return magnitudeValue.toFixed(magnitudeValue < 10 ? 4 : magnitudeValue < 100 ? 3 : 2).replace(/0+$/, "").replace(/\.$/, "") + " " + suffix;
    }

    function managedMetadata(code) {
        const metadata = managedCurrencies[code];
        return metadata ? { code, decimals: numberOr(metadata.decimals, 2), symbol: metadata.symbol || symbols[code] || code } : null;
    }

    function optionMetadata(select) {
        const option = select && select.options && select.selectedIndex >= 0 ? select.options[select.selectedIndex] : null;
        const code = option?.dataset.currencyCode || option?.value || "CNY";
        const managed = managedMetadata(code);
        return option ? {
            code,
            decimals: numberOr(option.dataset.currencyDecimals, managed?.decimals ?? (code === "JPY" ? 0 : 2)),
            symbol: option.dataset.currencySymbol || managed?.symbol || symbols[code] || code
        } : null;
    }

    function numberOr(value, fallback) {
        const number = Number(value);
        return Number.isInteger(number) && number >= 0 && number <= 4 ? number : fallback;
    }

    function resolveCurrency(input) {
        const fixedDecimals = input.dataset.moneyDecimals;
        const fixed = input.dataset.currency;
        if (fixed) {
            const managed = managedMetadata(fixed);
            return {
                code: fixed,
                decimals: numberOr(fixedDecimals, numberOr(input.dataset.currencyDecimals, managed?.decimals ?? (fixed === "JPY" ? 0 : 2))),
                symbol: input.dataset.currencySymbol || managed?.symbol || symbols[fixed] || fixed
            };
        }
        let select = null;
        const source = input.dataset.currencySource;
        if (source) {
            try {
                select = document.getElementById(source) || input.form?.elements.namedItem(source) || document.querySelector(source);
            } catch (_) { select = null; }
        }
        select = select || input.form?.querySelector("select[data-currency-select]") || input.form?.querySelector("select[name='Currency'], select[name='OriginalCurrency']");
        const selected = optionMetadata(select);
        if (selected) return { ...selected, decimals: numberOr(fixedDecimals, selected.decimals) };
        return {
            code: select?.value || "CNY",
            decimals: numberOr(fixedDecimals, numberOr(input.dataset.currencyDecimals, select?.value === "JPY" ? 0 : 2)),
            symbol: input.dataset.currencySymbol || symbols[select?.value] || select?.value || ""
        };
    }

    function labelFor(input) {
        const explicit = input.dataset.moneyLabel;
        if (explicit) return explicit;
        const label = document.querySelector(`label[for="${escapeSelector(input.id)}"]`) || input.closest("td, .form-group, [class*='col-']")?.querySelector("label");
        return (label?.textContent || input.placeholder || input.dataset.moneyOriginalName || loadMessages().amount).trim();
    }

    function escapeSelector(value) {
        if (typeof CSS !== "undefined" && CSS.escape) return CSS.escape(value);
        return String(value).replace(/([ #;?%&,.+*~\\':"!^$[\]()=>|/@])/g, "\\$1");
    }

    function previewText(value, currency, messageConfig) {
        const parsed = parse(value, currency.decimals, true, false, messageConfig);
        if (!parsed.valid || parsed.empty) return "";
        const hint = magnitude(parsed.value, messageConfig);
        return `${currency.code} ${currency.symbol}${display(parsed.value, currency.decimals, true)}${hint ? " · " + hint : ""}`;
    }

    function compareInvariant(left, right) {
        const normalize = value => {
            const negative = value.startsWith("-");
            const unsigned = negative ? value.slice(1) : value;
            let [integer, fraction = ""] = unsigned.split(".");
            integer = integer.replace(/^0+(?=\d)/, "") || "0";
            fraction = fraction.replace(/0+$/, "");
            return { negative: negative && (integer !== "0" || fraction), integer, fraction };
        };
        const a = normalize(left);
        const b = normalize(right);
        if (a.negative !== b.negative) return a.negative ? -1 : 1;
        let result = a.integer.length === b.integer.length
            ? a.integer.localeCompare(b.integer)
            : a.integer.length < b.integer.length ? -1 : 1;
        if (!result) {
            const width = Math.max(a.fraction.length, b.fraction.length);
            result = a.fraction.padEnd(width, "0").localeCompare(b.fraction.padEnd(width, "0"));
        }
        return a.negative ? -result : result;
    }

    function constraintMessage(input, result) {
        const messages = loadMessages();
        if (!result.valid) return result.error;
        if (result.partial) return messages.completeAmount;
        const constraints = input._moneyConstraints || { required: false, min: "", max: "" };
        if (result.empty) return constraints.required ? constraints.requiredMessage : "";
        if (constraints.min && compareInvariant(result.value, constraints.min) < 0) return constraints.rangeMessage || formatMessage(messages.minimumAmount, constraints.min);
        if (constraints.max && compareInvariant(result.value, constraints.max) > 0) return constraints.rangeMessage || formatMessage(messages.maximumAmount, constraints.max);
        return "";
    }

    function validationMessage(input, partial = false) {
        const currency = resolveCurrency(input);
        const result = parse(input.value, currency.decimals, input.dataset.moneyAllowNegative === "true", partial);
        return constraintMessage(input, result);
    }

    function setValidity(input, message) {
        input.setCustomValidity(message);
        input.setAttribute("aria-invalid", message ? "true" : "false");
        const error = input._moneyError;
        if (error) {
            error.textContent = message;
            error.hidden = !message;
        }
    }

    function parseInteractive(value, decimals, allowNegative, partial, repairOwnedGrouping, previousFormatted) {
        const strict = parse(value, decimals, allowNegative, partial);
        if (strict.valid || !repairOwnedGrouping || !previousFormatted?.includes(",")) return strict;
        const normalized = normalizeCharacters(value);
        if (!normalized.includes(",")) return strict;
        return parse(normalized.replace(/,/g, ""), decimals, allowNegative, partial);
    }

    function sync(input, { blur = false, reformat = true, partial = !blur, repairOwnedGrouping = false, showEmptyRequired = true } = {}) {
        const currency = resolveCurrency(input);
        const result = parseInteractive(
            input.value,
            currency.decimals,
            input.dataset.moneyAllowNegative === "true",
            partial,
            repairOwnedGrouping,
            input._moneyLastFormatted);
        const message = result.empty && !showEmptyRequired ? "" : constraintMessage(input, result);
        if (message) {
            input._moneyPreview.textContent = "";
            setValidity(input, message);
            input._moneyHidden.setCustomValidity("");
            return false;
        }
        setValidity(input, "");
        if (result.partial) {
            input._moneyPreview.textContent = "";
            return true;
        }
        input._moneyHidden.value = result.value;
        input._moneyHidden.setCustomValidity("");
        if (!result.empty && reformat) {
            const hadDecimal = /[.．。]/.test(input.value);
            input.value = blur ? display(result.value, currency.decimals, true) : groupInvariant(result.value, hadDecimal && !String(result.value).includes("."));
        }
        input._moneyPreview.textContent = previewText(result.value, currency);
        if (reformat) input._moneyLastFormatted = input.value;
        return true;
    }

    function canRepairOwnedGrouping(event) {
        if (event?.inputType?.startsWith("delete")) return true;
        const inserted = normalizeCharacters(event?.data ?? "");
        return inserted !== "" && /^\d+$/.test(inserted);
    }

    function reformatWithCaret(input, event) {
        const before = input.value;
        const caret = input.selectionStart ?? before.length;
        const meaningfulBeforeCaret = normalizeCharacters(before.slice(0, caret)).replace(/,/g, "").length;
        const repairOwnedGrouping = canRepairOwnedGrouping(event);
        if (!sync(input, { reformat: false, repairOwnedGrouping, showEmptyRequired: false })) return;
        const result = parseInteractive(
            before,
            resolveCurrency(input).decimals,
            input.dataset.moneyAllowNegative === "true",
            true,
            repairOwnedGrouping,
            input._moneyLastFormatted);
        if (!result.valid || result.partial) return;
        input.value = groupInvariant(result.value, /[.．。]/.test(before) && !result.value.includes("."));
        input._moneyLastFormatted = input.value;
        let position = 0;
        let meaningful = 0;
        while (position < input.value.length && meaningful < meaningfulBeforeCaret) {
            if (input.value[position] !== ",") meaningful++;
            position++;
        }
        input.setSelectionRange(position, position);
    }

    function transferAttributes(original, visible) {
        ["class", "form", "required", "autocomplete", "autofocus", "placeholder", "readonly", "disabled", "aria-label", "aria-describedby"].forEach(name => {
            if (original.hasAttribute(name)) visible.setAttribute(name, original.getAttribute(name) || "");
        });
        for (const attribute of [...original.attributes]) {
            if (attribute.name.startsWith("data-money-")) visible.setAttribute(attribute.name, attribute.value);
        }
    }

    function addInvariantMarker(original) {
        if (!original.name || !original.form) return;
        const existing = [...original.form.querySelectorAll("input[type='hidden'][name='__Invariant']")]
            .find(marker => marker.value === original.name);
        if (existing) {
            original._moneyInvariantMarker = existing;
            return;
        }
        const marker = document.createElement("input");
        marker.type = "hidden";
        marker.name = "__Invariant";
        marker.value = original.name;
        marker.dataset.moneyInvariant = "true";
        original.insertAdjacentElement("afterend", marker);
        original._moneyInvariantMarker = marker;
    }

    function addJQueryValidation(visible) {
        if (!root.jQuery?.validator || !visible.form) return;
        const $ = root.jQuery;
        if (!$.validator.methods.moneyvalue) {
            $.validator.addMethod("moneyvalue", function (_, element) {
                return !validationMessage(element);
            }, function (_, element) {
                return validationMessage(element);
            });
        }
        const jqForm = $(visible.form);
        if (!jqForm.data("validator")) $.validator.unobtrusive?.parse(visible.form);
        if (!jqForm.data("validator")) return;
        $(visible).rules("add", { moneyvalue: true });
    }

    function enhance(original) {
        if (original.dataset.moneyEnhanced === "true" || original.type === "hidden") return original._moneyVisible || original;
        const visible = document.createElement("input");
        visible.type = "text";
        visible.inputMode = "decimal";
        visible.id = original.id;
        visible.name = original.name ? `${original.name}__moneyDisplay` : "";
        visible.value = original.value;
        transferAttributes(original, visible);
        visible.dataset.moneyEnhanced = "true";
        visible.dataset.moneyOriginalName = original.name;
        visible._moneyConstraints = {
            required: original.required,
            requiredMessage: original.dataset.valRequired || loadMessages().required,
            min: original.min || original.dataset.valRangeMin || "",
            max: original.max || original.dataset.valRangeMax || "",
            rangeMessage: original.dataset.valRange || ""
        };

        original.type = "hidden";
        original.removeAttribute("id");
        original.removeAttribute("class");
        original.removeAttribute("required");
        original.removeAttribute("min");
        original.removeAttribute("max");
        original.removeAttribute("step");
        for (const attribute of [...original.attributes]) {
            if (attribute.name.startsWith("data-val")) original.removeAttribute(attribute.name);
        }
        original.removeAttribute("data-money-input");
        original.setAttribute("aria-hidden", "true");
        if (visible.disabled) original.disabled = true;
        original.tabIndex = -1;
        original.insertAdjacentElement("beforebegin", visible);
        visible._moneyHidden = original;
        original._moneyVisible = visible;
        addInvariantMarker(original);

        const preview = document.createElement("div");
        preview.id = `${visible.id || "money"}-money-preview-${Math.random().toString(36).slice(2, 8)}`;
        preview.className = "form-text money-input-preview";
        preview.setAttribute("aria-live", "polite");
        visible.insertAdjacentElement("afterend", preview);
        visible._moneyPreview = preview;

        const error = document.createElement("div");
        error.id = `${preview.id}-error`;
        error.className = "text-danger money-input-error";
        error.hidden = true;
        error.setAttribute("role", "alert");
        preview.insertAdjacentElement("afterend", error);
        visible._moneyError = error;
        const serverError = original.name ? visible.form?.querySelector(`[data-valmsg-for="${escapeSelector(original.name)}"]`) : null;
        if (serverError && !serverError.id) serverError.id = `${preview.id}-server-error`;
        visible.setAttribute("aria-describedby", [visible.getAttribute("aria-describedby"), preview.id, error.id, serverError?.id].filter(Boolean).join(" "));

        let composing = false;
        visible.addEventListener("compositionstart", () => { composing = true; });
        visible.addEventListener("compositionend", event => { composing = false; reformatWithCaret(visible, event); });
        visible.addEventListener("input", event => { if (!composing) reformatWithCaret(visible, event); });
        visible.addEventListener("change", () => sync(visible));
        visible.addEventListener("blur", () => sync(visible, { blur: true, partial: false }));
        const form = visible.form;
        addJQueryValidation(visible);
        if (form && !form.dataset.moneySyncBound) {
            form.dataset.moneySyncBound = "true";
            form.addEventListener("submit", event => { if (!syncForm(form)) event.preventDefault(); }, true);
        }
        const currencySelect = visible.form?.querySelector(`[id="${escapeSelector(visible.dataset.currencySource || "")}"]`) || visible.form?.elements.namedItem(visible.dataset.currencySource || "") || visible.form?.querySelector("select[data-currency-select], select[name='Currency'], select[name='OriginalCurrency']");
        if (currencySelect && !currencySelect.dataset.moneyCurrencyBound) {
            currencySelect.dataset.moneyCurrencyBound = "true";
            currencySelect.addEventListener("change", () => {
                moneyControls(currencySelect.form, "input[data-money-enhanced='true']").forEach(item => sync(item, { reformat: false, partial: false, showEmptyRequired: false }));
                moneyControls(currencySelect.form, "input[data-money-input]").forEach(enhance);
            });
        }
        sync(visible, { reformat: true, showEmptyRequired: false });
        if (typeof CustomEvent === "function") {
            visible.dispatchEvent(new CustomEvent("money-input-enhanced", { bubbles: true, detail: { input: visible, hidden: original } }));
        }
        return visible;
    }

    // Order-line inputs use the form attribute and are not descendants of the form.
    function moneyControls(form, selector) {
        return Array.from(form.elements).filter(control => control.matches(selector));
    }

    function syncForm(form) {
        let valid = true;
        moneyControls(form, "input[data-money-enhanced='true']").forEach(input => {
            if (!input.disabled) valid = sync(input, { reformat: false, partial: false }) && valid;
        });
        return valid;
    }

    function isValid(form) {
        if (!syncForm(form)) return false;
        if (root.jQuery && root.jQuery.validator) {
            const jqForm = root.jQuery(form);
            if (!jqForm.data("validator")) root.jQuery.validator.unobtrusive?.parse(form);
            if (jqForm.data("validator") && !jqForm.valid()) return false;
        }
        if (!form.checkValidity()) {
            form.reportValidity();
            return false;
        }
        return true;
    }

    function referenceSummary(form) {
        const configured = form.dataset.moneyConfirmReference;
        let element = null;
        if (configured) {
            try { element = document.getElementById(configured) || form.elements.namedItem(configured) || form.querySelector(configured); }
            catch (_) { element = null; }
        }
        if (!element) return "";
        const value = element.options && element.selectedIndex >= 0 ? element.options[element.selectedIndex].text : element.value;
        return value ? `<p class="mb-2"><strong>${escapeHtml(loadMessages().reference)}:</strong> ${escapeHtml(value)}</p>` : "";
    }

    function confirmationItems(form) {
        const entered = moneyControls(form, "input[data-money-enhanced='true']")
            .filter(input => !input.disabled && input.type !== "hidden")
            .map(input => ({ label: labelFor(input), value: previewText(input._moneyHidden.value, resolveCurrency(input)) || "—" }));
        const calculated = [...form.querySelectorAll("[data-money-confirm-calculated]")]
            .map(row => ({
                label: row.dataset.moneyConfirmLabel || row.querySelector("[data-money-confirm-label]")?.textContent?.trim() || loadMessages().calculatedAmount,
                value: row.dataset.moneyConfirmValue || row.querySelector("[data-money-confirm-value]")?.textContent?.trim() || "—"
            }));
        return entered.concat(calculated);
    }

    function confirmationRows(form) {
        return confirmationItems(form)
            .map(item => `<li class="list-group-item d-flex justify-content-between gap-3"><span>${escapeHtml(item.label)}</span><strong>${escapeHtml(item.value)}</strong></li>`)
            .join("");
    }

    function escapeHtml(value) {
        const node = document.createElement("span");
        node.textContent = String(value ?? "");
        return node.innerHTML;
    }

    function ensureDialog() {
        if (dialog) return dialog;
        const messages = loadMessages();
        const wrapper = document.createElement("div");
        wrapper.innerHTML = `<dialog class="money-confirm-dialog rounded border-0 shadow p-0" aria-labelledby="money-confirm-title">
<div class="card mb-0" style="min-width:min(32rem,90vw)"><div class="card-header"><h2 id="money-confirm-title" class="h4 mb-0">${escapeHtml(messages.confirmTitle)}</h2></div>
<div class="card-body"><p class="money-confirm-action"></p><div class="money-confirm-reference"></div><ul class="money-confirm-list list-group mb-3"></ul><p class="text-muted mb-0">${escapeHtml(messages.verifyAmounts)}</p></div>
<div class="card-footer d-flex justify-content-end gap-2"><button type="button" class="btn btn-secondary money-confirm-cancel">${escapeHtml(messages.cancel)}</button><button type="button" class="btn btn-primary money-confirm-submit">${escapeHtml(messages.confirmSubmit)}</button></div></div></dialog>`;
        dialog = wrapper.firstElementChild;
        document.body.append(dialog);
        if (typeof dialog.showModal !== "function") {
            dialog.showModal = null;
            dialog.close = () => { dialog.removeAttribute("open"); };
        }
        dialog.querySelector(".money-confirm-cancel").addEventListener("click", () => { dialog.close(); pendingForm = null; });
        dialog.addEventListener("cancel", () => { pendingForm = null; });
        dialog.querySelector(".money-confirm-submit").addEventListener("click", () => {
            const form = pendingForm;
            if (!form) return;
            pendingForm = null;
            confirmedForm = form;
            dialog.close();
            if (typeof form.requestSubmit === "function") form.requestSubmit(form._moneySubmitter || undefined);
            else form.submit();
        });
        return dialog;
    }

    function handleSubmit(event) {
        const form = event.target;
        if (!(form instanceof HTMLFormElement) || !form.matches("form[data-money-confirm]")) return;
        if (confirmedForm === form) { confirmedForm = null; return; }
        if (!isValid(form)) { event.preventDefault(); return; }
        event.preventDefault();
        form._moneySubmitter = event.submitter || null;
        pendingForm = form;
        const modal = ensureDialog();
        modal.querySelector(".money-confirm-action").textContent = form.dataset.moneyConfirmTitle || form.getAttribute("aria-label") || loadMessages().submitQuestion;
        modal.querySelector(".money-confirm-reference").innerHTML = referenceSummary(form);
        modal.querySelector(".money-confirm-list").innerHTML = confirmationRows(form);
        if (typeof modal.showModal === "function") modal.showModal();
        else {
            const accepted = root.confirm(`${modal.querySelector(".money-confirm-action").textContent}\n${confirmationItems(form).map(item => `${item.label}: ${item.value}`).join("\n")}`);
            pendingForm = null;
            if (accepted) {
                confirmedForm = form;
                if (typeof form.requestSubmit === "function") form.requestSubmit(form._moneySubmitter || undefined);
                else form.submit();
            }
        }
    }

    function init(scope = document) {
        const metadataElement = document.getElementById("currency-metadata");
        if (metadataElement && !Object.keys(managedCurrencies).length) {
            try { managedCurrencies = JSON.parse(metadataElement.textContent || "{}"); }
            catch (_) { managedCurrencies = {}; }
        }
        scope.querySelectorAll?.(selector).forEach(enhance);
        if (document.documentElement && !document.documentElement.dataset.moneyInputBound) {
            document.documentElement.dataset.moneyInputBound = "true";
            document.addEventListener("submit", handleSubmit, true);
            document.addEventListener("money-input-added", event => event.detail && enhance(event.detail));
            if (typeof MutationObserver === "function") {
                const observer = new MutationObserver(records => records.forEach(record => record.addedNodes.forEach(node => {
                    if (node.nodeType !== 1) return;
                    if (node.matches?.(selector)) enhance(node);
                    node.querySelectorAll?.(selector).forEach(enhance);
                })));
                const observe = () => document.body && observer.observe(document.body, { childList: true, subtree: true });
                if (document.body) observe();
                else document.addEventListener("DOMContentLoaded", observe, { once: true });
            }
        }
    }

    return { parse, parseInteractive, display, groupInvariant, magnitude, previewText, normalizeCharacters, compareInvariant, validationMessage, confirmationItems, confirmationRows, loadMessages, formatMessage, init, enhance, syncForm };
});
