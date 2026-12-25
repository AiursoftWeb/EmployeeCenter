(function (root, factory) {
    const api = factory();
    if (typeof module === "object" && module.exports) module.exports = api;
    else {
        root.EmployeeCenterInvoiceSplit = api;
        api.init();
        if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", api.init, { once: true });
    }
})(typeof globalThis !== "undefined" ? globalThis : this, function () {
    "use strict";

    const formSelector = "form[data-billing-invoice-split]";
    const decimalPattern = /^\d+(?:\.\d+)?$/;

    function decimalParts(value, maximumScale) {
        const text = String(value ?? "").trim();
        if (!decimalPattern.test(text)) return null;
        const [integer, fraction = ""] = text.split(".");
        if (fraction.length > maximumScale) return null;
        const normalizedInteger = integer.replace(/^0+(?=\d)/, "") || "0";
        return {
            coefficient: BigInt(normalizedInteger + fraction),
            scale: fraction.length
        };
    }

    function power10(exponent) {
        return 10n ** BigInt(exponent);
    }

    function scaled(parts, scale) {
        return parts.coefficient * power10(scale - parts.scale);
    }

    function invariant(coefficient, scale) {
        const digits = coefficient.toString().padStart(scale + 1, "0");
        if (scale === 0) return digits;
        return `${digits.slice(0, -scale)}.${digits.slice(-scale)}`;
    }

    function splitGross(grossValue, taxRateValue, decimalPlaces) {
        const places = Number(decimalPlaces);
        if (!Number.isInteger(places) || places < 0 || places > 4) return null;
        const gross = decimalParts(grossValue, places);
        const taxRate = decimalParts(taxRateValue, 8);
        if (!gross || !taxRate || gross.coefficient <= 0n || taxRate.coefficient > power10(taxRate.scale)) return null;

        const grossMinor = scaled(gross, places);
        if (taxRate.coefficient === 0n) {
            return { net: invariant(grossMinor, places), tax: invariant(0n, places), gross: invariant(grossMinor, places) };
        }

        const rateScale = power10(taxRate.scale);
        const denominator = rateScale + taxRate.coefficient;
        const numerator = grossMinor * rateScale;
        let netMinor = numerator / denominator;
        const remainder = numerator % denominator;
        if (remainder * 2n >= denominator) netMinor += 1n;
        const taxMinor = grossMinor - netMinor;
        if (netMinor < 0n || taxMinor < 0n) return null;
        return {
            net: invariant(netMinor, places),
            tax: invariant(taxMinor, places),
            gross: invariant(grossMinor, places)
        };
    }

    function group(value, places) {
        const [integer, fraction = ""] = value.split(".");
        const grouped = integer.replace(/\B(?=(\d{3})+(?!\d))/g, ",");
        return places > 0 ? `${grouped}.${fraction.padEnd(places, "0")}` : grouped;
    }

    function currencyText(value, metadata) {
        return `${metadata.code} ${metadata.symbol}${group(value, metadata.places)}`;
    }

    function grossInput(form) {
        return form.querySelector("input[data-money-enhanced='true'][data-money-original-name='GrossAmount']")
            || form.querySelector("input[name='GrossAmount'][data-money-input]")
            || form.querySelector("input[name='GrossAmount']")?._moneyVisible
            || null;
    }

    function grossValue(form, input) {
        const money = typeof globalThis !== "undefined" ? globalThis.EmployeeCenterMoney : null;
        if (input?.dataset.moneyEnhanced === "true" && money?.parse) {
            const parsed = money.parse(input.value, Number(form.dataset.currencyDecimals), false, true);
            return parsed.valid && !parsed.empty && !parsed.partial ? parsed.value : "";
        }
        return input?._moneyHidden?.value
            ?? form.querySelector("input[name='GrossAmount']")?.value
            ?? input?.value
            ?? "";
    }

    function update(form) {
        const input = grossInput(form);
        const metadata = {
            code: form.dataset.currency || "",
            symbol: form.dataset.currencySymbol || "",
            places: Number(form.dataset.currencyDecimals)
        };
        const result = splitGross(grossValue(form, input), form.dataset.taxRate, metadata.places);
        for (const [key, selector] of [["net", "[data-invoice-split-net]"], ["tax", "[data-invoice-split-tax]"]]) {
            const output = form.querySelector(selector);
            if (!output) continue;
            const shown = result ? currencyText(result[key], metadata) : "—";
            output.textContent = shown;
            const row = output.closest("[data-money-confirm-calculated]");
            if (row) row.dataset.moneyConfirmValue = shown;
        }
    }

    function bind(form) {
        if (form.dataset.billingInvoiceSplitBound === "true") return;
        form.dataset.billingInvoiceSplitBound = "true";
        const refresh = () => update(form);
        form.addEventListener("input", refresh);
        form.addEventListener("change", refresh);
        form.addEventListener("focusout", refresh);
        form.addEventListener("money-input-enhanced", refresh);
        update(form);
    }

    function init(scope = document) {
        if (scope.matches?.(formSelector)) bind(scope);
        scope.querySelectorAll?.(formSelector).forEach(bind);
        if (document.documentElement && !document.documentElement.dataset.billingInvoiceSplitObserver) {
            document.documentElement.dataset.billingInvoiceSplitObserver = "true";
            document.addEventListener("money-input-added", event => event.detail?.form && update(event.detail.form));
            if (typeof MutationObserver === "function") {
                const observer = new MutationObserver(records => records.forEach(record => record.addedNodes.forEach(node => {
                    if (node.nodeType !== 1) return;
                    if (node.matches?.(formSelector)) bind(node);
                    node.querySelectorAll?.(formSelector).forEach(bind);
                    const form = node.closest?.(formSelector);
                    if (form) update(form);
                })));
                const observe = () => document.body && observer.observe(document.body, { childList: true, subtree: true });
                if (document.body) observe();
                else document.addEventListener("DOMContentLoaded", observe, { once: true });
            }
        }
    }

    return { splitGross, group, init, update };
});
