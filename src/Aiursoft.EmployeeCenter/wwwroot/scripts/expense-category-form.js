(function (root, factory) {
    const api = factory();
    if (typeof module === "object" && module.exports) module.exports = api;
    else {
        root.EmployeeCenterExpenseCategoryForm = api;
        if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", () => api.init(), { once: true });
        else api.init();
    }
})(typeof globalThis !== "undefined" ? globalThis : this, function () {
    "use strict";

    const typedCategories = ["Transport", "PrivateCar", "Fuel", "Toll", "Parking", "Lodging", "Meal", "RideHailing", "ProjectPurchase"];
    const defaultMessages = {
        employeeAdvanceHint: "Paid personally by the claim submitter; included in employee reimbursement.",
        companyTransferHint: "Already paid by the company; recorded as project cost and excluded from employee reimbursement.",
        paymentSourceHint: "Select who funded this expense."
    };

    function messages(source) {
        if (source) return Object.assign({}, defaultMessages, source);
        try { return Object.assign({}, defaultMessages, JSON.parse(document.getElementById("finance-ui-messages")?.textContent || "{}")); }
        catch (_) { return defaultMessages; }
    }
    const categoryFields = {
        Transport: ["TransportOrigin", "TransportDestination", "TransportMode"],
        PrivateCar: ["PrivateCarOrigin", "PrivateCarDestination", "PrivateCarDistanceKm", "RatePerKm", "VehiclePlate"],
        Fuel: ["FuelOrigin", "FuelDestination", "FuelDistanceKm"],
        Toll: ["TollOrigin", "TollDestination"],
        Parking: ["ParkingLocation", "ParkingStartedAt", "ParkingEndedAt"],
        Lodging: ["CheckInDate", "CheckOutDate", "City", "LodgingCityCode", "HotelName"],
        Meal: ["MealType", "AttendeeCount", "DiningLocation", "BusinessPurpose"],
        RideHailing: ["PickupLocation", "DropoffLocation"],
        ProjectPurchase: ["DynamicFields"]
    };

    function fieldsForCategory(category) {
        return [...(categoryFields[category] || [])];
    }

    function parseUnsignedDecimal(value) {
        const text = String(value ?? "").trim();
        if (!/^\d+(?:\.\d+)?$/.test(text)) return null;
        const [integer, fraction = ""] = text.split(".");
        return { digits: BigInt((integer + fraction).replace(/^0+(?=\d)/, "") || "0"), scale: fraction.length };
    }

    function pow10(count) {
        return BigInt("1" + "0".repeat(Math.max(0, count)));
    }

    function multiplyMoney(distance, rate, decimalPlaces) {
        const left = parseUnsignedDecimal(distance);
        const right = parseUnsignedDecimal(rate);
        const places = Math.max(0, Math.min(4, Number.isInteger(Number(decimalPlaces)) ? Number(decimalPlaces) : 2));
        if (!left || !right) return "";
        let product = left.digits * right.digits;
        const productScale = left.scale + right.scale;
        if (productScale > places) {
            const divisor = pow10(productScale - places);
            const quotient = product / divisor;
            const remainder = product % divisor;
            product = quotient + (remainder * 2n >= divisor ? 1n : 0n);
        } else {
            product *= pow10(places - productScale);
        }
        const raw = product.toString().padStart(places + 1, "0");
        return places ? `${raw.slice(0, -places)}.${raw.slice(-places)}` : raw;
    }

    function groupMoney(value, decimalPlaces) {
        if (!value) return "";
        const places = Math.max(0, Math.min(4, Number(decimalPlaces) || 0));
        const [integer, fraction = ""] = String(value).split(".");
        const grouped = integer.replace(/\B(?=(\d{3})+(?!\d))/g, ",");
        return places ? `${grouped}.${fraction.padEnd(places, "0").slice(0, places)}` : grouped;
    }

    function taxPercentDisplay(ratio, decimalPlaces = 2) {
        const parsed = parseUnsignedDecimal(ratio);
        const places = Math.max(0, Math.min(4, Number(decimalPlaces) || 0));
        if (!parsed) return "";
        let digits = parsed.digits;
        const sourceScale = parsed.scale - 2;
        if (sourceScale > places) {
            const divisor = pow10(sourceScale - places);
            const quotient = digits / divisor;
            digits = quotient + (digits % divisor * 2n >= divisor ? 1n : 0n);
        } else {
            digits *= pow10(places - sourceScale);
        }
        const raw = digits.toString().padStart(places + 1, "0");
        const value = places ? `${raw.slice(0, -places)}.${raw.slice(-places)}` : raw;
        return `${groupMoney(value, places)}%`;
    }

    function selectedCurrency(form) {
        const select = form.elements.namedItem("OriginalCurrency");
        const option = select?.options?.[select.selectedIndex];
        return {
            code: option?.value || select?.value || "",
            symbol: option?.dataset.currencySymbol || "",
            decimals: Math.max(0, Math.min(4, Number(option?.dataset.currencyDecimals ?? 2)))
        };
    }

    function clearValues(section) {
        section?.querySelectorAll("input, select, textarea").forEach(control => {
            if (control.type === "checkbox" || control.type === "radio") control.checked = false;
            else if (control.type !== "hidden" || (!control.name.endsWith(".DefinitionId") && control.name !== "DynamicFields.index")) control.value = "";
        });
    }

    function setSectionState(section, active) {
        section.hidden = !active;
        section.querySelectorAll("input, select, textarea, button").forEach(control => { control.disabled = !active; });
    }

    function updatePurchaseFields(form) {
        const active = form.elements.namedItem("CategoryCode")?.value === "ProjectPurchase";
        const date = form.elements.namedItem("ExpenseDate")?.value;
        form.querySelectorAll(".purchase-dynamic-field").forEach(field => {
            const effective = active && !!date && field.dataset.effectiveFrom <= date && (!field.dataset.effectiveTo || field.dataset.effectiveTo >= date);
            field.hidden = !effective;
            field.querySelectorAll("input, select, textarea").forEach(control => { control.disabled = !effective; });
        });
    }

    function updateMileage(form) {
        const category = form.elements.namedItem("CategoryCode")?.value;
        const amount = form.elements.namedItem("OriginalAmount");
        const amountVisible = amount?._moneyVisible || amount;
        const editableContainer = form.querySelector("[data-editable-original-amount]");
        const calculated = form.querySelector("[data-private-car-calculated]");
        const calculatedInput = calculated?.querySelector("input[readonly]");
        const confirmation = calculated?.querySelector("[data-money-confirm-value]");
        const mileage = category === "PrivateCar";
        if (editableContainer) editableContainer.hidden = mileage;
        if (calculated) calculated.toggleAttribute("data-money-confirm-calculated", mileage);
        if (amountVisible) {
            amountVisible.disabled = false;
            amountVisible.readOnly = mileage;
            amountVisible.required = !mileage;
            amountVisible.setAttribute("aria-hidden", mileage ? "true" : "false");
            amountVisible.tabIndex = mileage ? -1 : 0;
        }
        if (amount) {
            amount.disabled = false;
            amount.required = !mileage;
        }
        if (amount?._moneyInvariantMarker) amount._moneyInvariantMarker.disabled = mileage;
        if (!mileage) return;
        const currency = selectedCurrency(form);
        const value = multiplyMoney(form.elements.namedItem("PrivateCarDistanceKm")?.value, form.elements.namedItem("RatePerKm")?.value, currency.decimals);
        if (amount) amount.value = value;
        const formatted = value ? `${currency.code} ${currency.symbol}${groupMoney(value, currency.decimals)}` : "—";
        if (calculatedInput) calculatedInput.value = formatted;
        if (confirmation) confirmation.textContent = formatted;
        if (calculated) calculated.dataset.moneyConfirmValue = formatted;
    }

    function paymentSourceHint(source, messageConfig) {
        const localized = messages(messageConfig);
        if (source === "EmployeePersonalAdvance") return localized.employeeAdvanceHint;
        if (source === "CompanyBankTransfer") return localized.companyTransferHint;
        return localized.paymentSourceHint;
    }

    function updatePaymentSource(form) {
        const source = form.elements.namedItem("PaymentSource")?.value || "";
        const hint = form.querySelector("[data-payment-source-hint]");
        if (hint) hint.textContent = paymentSourceHint(source);
    }

    function update(form, clearInactive) {
        if (!form?.matches?.("form[data-expense-category-form]")) return;
        const category = form.elements.namedItem("CategoryCode")?.value || "";
        form.querySelectorAll("[data-expense-category-section]").forEach(section => {
            const active = section.dataset.expenseCategorySection === category;
            if (!active && clearInactive) clearValues(section);
            setSectionState(section, active);
        });
        updatePurchaseFields(form);
        updateMileage(form);
        updatePaymentSource(form);
    }

    function init(scope) {
        const target = scope?.querySelectorAll ? scope : (typeof document !== "undefined" ? document : null);
        if (!target) return;
        const forms = target.matches?.("form[data-expense-category-form]") ? [target] : target.querySelectorAll("form[data-expense-category-form]");
        forms.forEach(form => {
            if (form.dataset.expenseCategoryInitialized === "true") { update(form, false); return; }
            form.dataset.expenseCategoryInitialized = "true";
            const category = form.elements.namedItem("CategoryCode");
            const expenseDate = form.elements.namedItem("ExpenseDate");
            category?.addEventListener("change", () => {
                const previous = form.dataset.expenseCategoryValue || "";
                const current = category.value;
                if (previous === "PrivateCar" && current !== "PrivateCar") {
                    const amount = form.elements.namedItem("OriginalAmount");
                    if (amount) amount.value = "";
                    if (amount?._moneyVisible) amount._moneyVisible.value = "";
                }
                if (previous && previous !== current) {
                    const previousSection = [...form.querySelectorAll("[data-expense-category-section]")]
                        .find(section => section.dataset.expenseCategorySection === previous);
                    clearValues(previousSection);
                }
                form.dataset.expenseCategoryValue = current;
                update(form, false);
            });
            expenseDate?.addEventListener("change", () => updatePurchaseFields(form));
            form.elements.namedItem("PaymentSource")?.addEventListener("change", () => updatePaymentSource(form));
            form.addEventListener("input", event => {
                if (["PrivateCarDistanceKm", "RatePerKm"].includes(event.target?.name)) updateMileage(form);
            });
            form.elements.namedItem("OriginalCurrency")?.addEventListener("change", () => updateMileage(form));
            form.dataset.expenseCategoryValue = category?.value || "";
            update(form, false);
        });
    }

    return { fieldsForCategory, multiplyMoney, groupMoney, taxPercentDisplay, paymentSourceHint, init };
});
