(function (root, factory) {
    const api = factory();
    if (typeof module === "object" && module.exports) module.exports = api;
    else {
        root.EmployeeCenterInvoicePlans = api;
        if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", api.init, { once: true });
        else api.init();
    }
})(typeof globalThis !== "undefined" ? globalThis : this, function () {
    "use strict";

    function filterPlans(plans, contractId, selectedPlanId, contractChanged = false) {
        const selected = selectedPlanId == null ? "" : String(selectedPlanId);
        const options = plans.filter(plan => String(plan.contractId) === String(contractId));
        return {
            options,
            selectedPlanId: !contractChanged && options.some(plan => String(plan.planId) === selected) ? selected : ""
        };
    }

    function init() {
        const contractSelect = document.getElementById("SalesContractId");
        const planSelect = document.getElementById("InvoicePlanId");
        const dataElement = document.getElementById("invoice-plan-options-data");
        if (!contractSelect || !planSelect || !dataElement || contractSelect.dataset.invoicePlansBound === "true") return;
        let plans;
        try { plans = JSON.parse(dataElement.textContent || "[]"); }
        catch (_) { return; }

        function render(contractChanged) {
            const currentPlanId = planSelect.value;
            const result = filterPlans(plans, contractSelect.value, currentPlanId, contractChanged);
            const emptyOption = document.createElement("option");
            emptyOption.value = "";
            let localized = {};
            try { localized = JSON.parse(document.getElementById("finance-ui-messages")?.textContent || "{}"); }
            catch (_) { localized = {}; }
            emptyOption.textContent = planSelect.dataset.emptyLabel || localized.noSpecificPlan || "No specific plan";
            planSelect.replaceChildren(emptyOption);
            result.options.forEach(plan => {
                const option = document.createElement("option");
                option.value = String(plan.planId);
                option.textContent = plan.label;
                option.dataset.contractId = String(plan.contractId);
                option.dataset.projectNodeSequence = plan.projectNodeSequence == null ? "" : String(plan.projectNodeSequence);
                option.dataset.plannedInvoiceDate = plan.plannedInvoiceDate;
                option.dataset.sequence = String(plan.sequence);
                option.dataset.displayOrder = String(plan.displayOrder);
                if (plan.isHistoricalCurrent) option.dataset.historicalCurrent = "true";
                planSelect.appendChild(option);
            });
            planSelect.value = result.selectedPlanId;
        }

        contractSelect.dataset.invoicePlansBound = "true";
        contractSelect.addEventListener("change", () => render(true));
        render(false);
    }

    return { filterPlans, init };
});
