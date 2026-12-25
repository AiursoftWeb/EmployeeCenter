(function (root, factory) {
    const api = factory();
    if (typeof module === "object" && module.exports) module.exports = api;
    else {
        root.EmployeeCenterBillingApprovalActions = api;
        if (document.readyState === "loading") {
            document.addEventListener("DOMContentLoaded", () => api.init(), { once: true });
        } else {
            api.init();
        }
    }
})(typeof globalThis !== "undefined" ? globalThis : this, function () {
    "use strict";

    const defaultMessages = {
        approve: "Approve", confirmApproval: "Confirm approval", approvalComment: "Approval comment (optional)",
        returnForChanges: "Return for Changes", confirmReturn: "Confirm return for changes", returnReason: "Reason for return",
        rejectPermanently: "Reject Permanently", confirmRejection: "Confirm permanent rejection", rejectionReason: "Reason for permanent rejection",
        authorizeInvoice: "This authorizes issuing an invoice for this application.", advanceFinance: "This advances the application to finance review.",
        returnConsequence: "This sends the application back for changes and cancels all remaining approval tasks.",
        rejectConsequence: "This permanently rejects the current application attempt and cancels all remaining approval tasks.",
        invalidAction: "Select a valid approval action.", tooLong: "Comments and reasons cannot exceed 500 characters.",
        reasonRequired: "Enter a reason before confirming.", permanentRequired: "Confirm that you understand this rejection is permanent.",
        permanentOnly: "Permanent rejection confirmation is only valid when rejecting.", processing: "Processing..."
    };
    let configuredMessages;

    function loadMessages(source) {
        if (source) return Object.assign({}, defaultMessages, source);
        if (configuredMessages) return configuredMessages;
        let parsed = {};
        try { parsed = JSON.parse(document.getElementById("billing-approval-messages")?.textContent || "{}"); }
        catch (_) { parsed = {}; }
        configuredMessages = Object.assign({}, defaultMessages, parsed);
        return configuredMessages;
    }

    function actionDefinitions(messageConfig) {
        const messages = loadMessages(messageConfig);
        return {
        Approved: {
            label: messages.approve,
            title: messages.confirmApproval,
            buttonClass: "btn-success",
            commentLabel: messages.approvalComment,
            requiresReason: false,
            requiresPermanentConfirmation: false
        },
        Returned: {
            label: messages.returnForChanges,
            title: messages.confirmReturn,
            buttonClass: "btn-warning",
            commentLabel: messages.returnReason,
            requiresReason: true,
            requiresPermanentConfirmation: false
        },
        Rejected: {
            label: messages.rejectPermanently,
            title: messages.confirmRejection,
            buttonClass: "btn-danger",
            commentLabel: messages.rejectionReason,
            requiresReason: true,
            requiresPermanentConfirmation: true
        }
    };
    }

    const actions = actionDefinitions();

    function getActionConfig(action, step, messageConfig) {
        const localizedActions = messageConfig ? actionDefinitions(messageConfig) : actions;
        const messages = loadMessages(messageConfig);
        const base = localizedActions[action];
        if (!base) return null;
        let consequence;
        if (action === "Approved") {
            consequence = step === "Finance" ? messages.authorizeInvoice : messages.advanceFinance;
        } else if (action === "Returned") {
            consequence = messages.returnConsequence;
        } else {
            consequence = messages.rejectConsequence;
        }
        return Object.assign({}, base, { consequence });
    }

    function validate(action, comment, permanentRejectConfirmed, messageConfig) {
        const messages = loadMessages(messageConfig);
        const config = (messageConfig ? actionDefinitions(messageConfig) : actions)[action];
        if (!config) return { valid: false, error: messages.invalidAction };
        const value = typeof comment === "string" ? comment : "";
        if (value.length > 500) return { valid: false, error: messages.tooLong };
        if (config.requiresReason && !value.trim()) return { valid: false, error: messages.reasonRequired };
        if (config.requiresPermanentConfirmation && permanentRejectConfirmed !== true) {
            return { valid: false, error: messages.permanentRequired };
        }
        if (!config.requiresPermanentConfirmation && permanentRejectConfirmed === true) {
            return { valid: false, error: messages.permanentOnly };
        }
        return { valid: true, error: "" };
    }

    function setText(container, selector, value) {
        const element = container.querySelector(selector);
        if (element) element.textContent = value || "";
    }

    function initForm(form) {
        if (!form || form.dataset.billingApprovalInitialized === "true") return;
        const dialog = form.querySelector("[data-billing-approval-dialog]");
        if (!dialog) return;
        form.dataset.billingApprovalInitialized = "true";

        const actionInput = form.querySelector("[data-billing-action-input]");
        const comment = form.querySelector("[data-billing-comment]");
        const commentLabel = form.querySelector("[data-billing-comment-label]");
        const confirmationSection = form.querySelector("[data-billing-reject-confirmation]");
        const confirmation = form.querySelector("[data-billing-reject-checkbox]");
        const permanentInput = form.querySelector("[data-billing-permanent-input]");
        const confirmButton = form.querySelector("[data-billing-confirm]");
        const cancelButtons = Array.from(form.querySelectorAll("[data-billing-cancel]"));
        const launchers = Array.from(form.querySelectorAll("[data-billing-action]"));
        const validationMessage = form.querySelector("[data-billing-validation]");
        let submitting = false;
        dialog.hidden = true;

        function currentValidation() {
            return validate(actionInput.value, comment.value, confirmation.checked);
        }

        function updateValidation(showMessage) {
            const result = currentValidation();
            confirmButton.disabled = submitting || !result.valid;
            if (validationMessage) validationMessage.textContent = showMessage && !result.valid ? result.error : "";
            return result;
        }

        function closeDialog() {
            if (typeof dialog.close === "function" && dialog.open) dialog.close();
            else dialog.removeAttribute("open");
            dialog.hidden = true;
        }

        function openDialog(action) {
            if (submitting) return;
            const config = getActionConfig(action, form.dataset.approvalStep);
            if (!config) return;
            actionInput.value = action;
            setText(dialog, "[data-billing-dialog-title]", config.title);
            setText(dialog, "[data-billing-selected-action]", config.label);
            setText(dialog, "[data-billing-consequence]", config.consequence);
            commentLabel.textContent = config.commentLabel;
            comment.required = config.requiresReason;
            confirmationSection.hidden = !config.requiresPermanentConfirmation;
            if (!config.requiresPermanentConfirmation) confirmation.checked = false;
            permanentInput.value = confirmation.checked && config.requiresPermanentConfirmation ? "true" : "false";
            confirmButton.textContent = config.label;
            confirmButton.className = `btn ${config.buttonClass}`;
            updateValidation(false);
            dialog.hidden = false;
            if (typeof dialog.showModal === "function") dialog.showModal();
            else {
                dialog.hidden = false;
                dialog.setAttribute("open", "");
            }
            comment.focus();
        }

        launchers.forEach(button => button.addEventListener("click", function () {
            openDialog(button.dataset.billingAction);
        }));
        cancelButtons.forEach(button => button.addEventListener("click", closeDialog));
        comment.addEventListener("input", function () { updateValidation(true); });
        confirmation.addEventListener("change", function () {
            permanentInput.value = confirmation.checked && actionInput.value === "Rejected" ? "true" : "false";
            updateValidation(true);
        });
        comment.addEventListener("keydown", function (event) {
            if (event.key === "Enter") event.stopPropagation();
        });
        form.addEventListener("keydown", function (event) {
            if (event.key === "Enter" && event.target !== confirmButton) event.preventDefault();
        });
        form.addEventListener("submit", function (event) {
            const result = currentValidation();
            if (submitting || event.submitter !== confirmButton || !result.valid) {
                event.preventDefault();
                updateValidation(true);
                return;
            }
            submitting = true;
            launchers.forEach(button => { button.disabled = true; });
            cancelButtons.forEach(button => { button.disabled = true; });
            confirmButton.disabled = true;
            confirmButton.textContent = loadMessages().processing;
        });
        dialog.addEventListener("cancel", function (event) {
            event.preventDefault();
            if (!submitting) closeDialog();
        });
        dialog.addEventListener("keydown", function (event) {
            if (event.key === "Escape" && !submitting) {
                event.preventDefault();
                closeDialog();
            }
        });
    }

    function init(scope) {
        const container = scope?.querySelectorAll ? scope : document;
        container.querySelectorAll("[data-billing-approval-form]").forEach(initForm);
    }

    return { actions, actionDefinitions, getActionConfig, validate, loadMessages, init };
});
