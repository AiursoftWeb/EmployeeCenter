(function (root, factory) {
    const api = factory();
    if (typeof module === "object" && module.exports) module.exports = api;
    else {
        root.EmployeeCenterApprovalBadges = api;
        if (document.readyState === "loading") {
            document.addEventListener("DOMContentLoaded", () => api.init(), { once: true });
        } else {
            api.init();
        }
    }
})(typeof globalThis !== "undefined" ? globalThis : this, function () {
    "use strict";

    const stateKey = "__employeeCenterApprovalBadges";
    const pollInterval = 60000;
    const badgeSelector = "[data-approval-badge-dynamic='true']";
    const approvalDestinations = [
        { key: "purchaseContracts", paths: ["/PurchaseContracts", "/PurchaseContracts/Index"], kind: "purchase-contracts", nounKey: "purchaseContract", groupNameKey: "procurement", attentionType: "approval" },
        { key: "expenses", paths: ["/ExpenseClaims/Inbox"], kind: "expenses", nounKey: "expense", groupNameKey: "expenseClaims" },
        { key: "billing", paths: ["/Billing/Inbox"], kind: "billing", nounKey: "billing", groupNameKey: "projectBilling" },
        { key: "invoiceConfirmations", paths: ["/Billing/InvoiceApplications", "/Billing/InvoiceApplications/Index"], kind: "invoice-confirmations", nounKey: "invoiceConfirmation", groupNameKey: "projectBilling" },
        { key: "purchaseOrders", paths: ["/PurchaseOrders", "/PurchaseOrders/Index"], kind: "purchase-orders", nounKey: "purchaseOrder", groupNameKey: "procurement", attentionType: "approval" },
        { key: "purchaseOrderReturns", paths: ["/PurchaseOrders", "/PurchaseOrders/Index"], kind: "purchase-order-returns", nounKey: "purchaseOrderReturn", groupNameKey: "procurement", attentionType: "return" },
        { key: "assetCandidates", paths: ["/Assets/Candidates"], kind: "asset-candidates", nounKey: "assetCandidate", groupNameKey: "assets", attentionType: "approval" },
        { key: "procurementInvoices", paths: ["/ProcurementInvoicePreparation", "/ProcurementInvoicePreparation/Index"], kind: "procurement-invoices", nounKey: "procurementInvoice", groupNameKey: "finance" },
        { key: "supplierInvoices", paths: ["/SupplierInvoices", "/SupplierInvoices/Index"], kind: "supplier-invoices", nounKey: "supplierInvoice", groupNameKey: "finance" },
        { key: "supplierPrepayments", paths: ["/SupplierPrepayments", "/SupplierPrepayments/Index"], kind: "supplier-prepayments", nounKey: "supplierPrepayment", groupNameKey: "finance" },
        { key: "payments", paths: ["/Payments", "/Payments/Index"], kind: "payments", nounKey: "payment", groupNameKey: "finance" },
        { key: "requirements", paths: ["/Requirements/Manage"], kind: "requirements", nounKey: "requirement", groupNameKey: "projectRequirements" },
        { key: "leave", paths: ["/Leave/Incoming"], kind: "leave", nounKey: "leave", groupNameKey: "leaveManagement" },
        { key: "legacyReimbursements", paths: ["/Reimbursement/Manage"], kind: "legacy-reimbursements", nounKey: "legacyReimbursement", groupNameKey: "reimbursement" }
    ];

    function normalizePathname(value, base) {
        try {
            const url = new URL(value, base || "http://localhost/");
            return url.pathname.replace(/\/+$/, "") || "/";
        } catch (_) {
            return "";
        }
    }

    function applicationBasePath(scriptSource, pageHref) {
        try {
            const pageUrl = new URL(pageHref || "http://localhost/");
            if (!scriptSource) return "";
            const scriptUrl = new URL(scriptSource, pageUrl);
            if (scriptUrl.origin !== pageUrl.origin) return "";
            const marker = "/scripts/approval-badges";
            const markerIndex = scriptUrl.pathname.toLowerCase().lastIndexOf(marker);
            return markerIndex < 0 ? "" : scriptUrl.pathname.slice(0, markerIndex).replace(/\/+$/, "");
        } catch (_) {
            return "";
        }
    }

    function isKnownPathHref(href, paths, base, appBasePath) {
        if (!href || !Array.isArray(paths)) return false;
        try {
            const pageUrl = new URL(base || "http://localhost/");
            const linkUrl = new URL(href, pageUrl);
            if (linkUrl.origin !== pageUrl.origin) return false;
            const pathname = normalizePathname(linkUrl.href, pageUrl.href).toLowerCase();
            const normalizedBase = normalizePathname(appBasePath || "/", pageUrl.href).toLowerCase();
            const prefix = normalizedBase === "/" ? "" : normalizedBase;
            return paths.some(path => {
                const route = normalizePathname(path, pageUrl.href).toLowerCase();
                return pathname === `${prefix}${route}`;
            });
        } catch (_) {
            return false;
        }
    }

    function isBillingInboxHref(href, base, appBasePath) {
        return isKnownPathHref(href, ["/Billing/Inbox"], base, appBasePath);
    }

    function displayCount(value) {
        const count = value;
        if (!Number.isSafeInteger(count) || count <= 0) return "0";
        return count > 99 ? "99+" : String(count);
    }

    function normalizeCount(value) {
        return Number.isSafeInteger(value) && value >= 0 ? value : 0;
    }

    function findDestinationLink(doc, locationHref, paths, appBasePath) {
        return Array.from(doc.querySelectorAll("a.sidebar-link[href]"))
            .find(link => isKnownPathHref(link.getAttribute("href"), paths, locationHref, appBasePath)) || null;
    }

    function findInboxLink(doc, locationHref, appBasePath) {
        return findDestinationLink(doc, locationHref, ["/Billing/Inbox"], appBasePath);
    }

    function findGroupLink(destinationLink) {
        const dropdown = destinationLink?.closest("ul.sidebar-dropdown[id]");
        if (!dropdown?.id) return null;
        const group = dropdown.closest("li.sidebar-item");
        if (!group) return null;
        return Array.from(group.children).find(element =>
            element.matches?.("a.sidebar-link[data-bs-toggle='collapse']") &&
            element.getAttribute("data-bs-target") === `#${dropdown.id}`) || null;
    }

    function findProjectBillingGroupLink(inboxLink) {
        return findGroupLink(inboxLink);
    }

    function removeBadges(doc) {
        doc.querySelectorAll(badgeSelector).forEach(badge => {
            const link = badge.closest("a.sidebar-link");
            badge.remove();
            if (link && !link.querySelector(badgeSelector)) {
                if (link.dataset.approvalBadgeAddedFlex === "true") link.classList.remove("d-flex");
                if (link.dataset.approvalBadgeAddedAlign === "true") link.classList.remove("align-items-center");
                delete link.dataset.approvalBadgeAddedFlex;
                delete link.dataset.approvalBadgeAddedAlign;
            }
        });
    }

    function removeBadge(doc) {
        removeBadges(doc);
    }

    function appendBadge(doc, link, count, kind, label) {
        if (!link || count <= 0) return;
        if (!link.classList.contains("d-flex")) {
            link.classList.add("d-flex");
            link.dataset.approvalBadgeAddedFlex = "true";
        }
        if (!link.classList.contains("align-items-center")) {
            link.classList.add("align-items-center");
            link.dataset.approvalBadgeAddedAlign = "true";
        }
        const badge = doc.createElement("span");
        badge.className = "badge bg-danger rounded-pill ms-auto";
        badge.dataset.approvalBadge = kind;
        badge.dataset.approvalBadgeDynamic = "true";
        badge.textContent = displayCount(count);
        badge.setAttribute("aria-label", label);
        badge.title = label;
        link.appendChild(badge);
    }

    function formatMessage(template, values) {
        return values.reduce((text, value, index) => text.replaceAll(`{${index}}`, String(value)), template);
    }

    function approvalLabel(count, noun, messages) {
        return formatMessage(count === 1 ? messages.singular : messages.plural, [count, noun]);
    }

    function returnLabel(count, noun, messages) {
        return formatMessage(count === 1 ? messages.returnSingular : messages.returnPlural, [count, noun]);
    }

    function groupApprovalLabel(count, name, messages) {
        return formatMessage(count === 1 ? messages.groupSingular : messages.groupPlural, [count, name]);
    }

    function groupAttentionLabel(count, name, messages) {
        return formatMessage(count === 1 ? messages.attentionGroupSingular : messages.attentionGroupPlural, [count, name]);
    }

    function readMessages(doc) {
        const element = doc.getElementById?.("approval-badge-messages");
        if (!element?.textContent) return null;
        try {
            const messages = JSON.parse(element.textContent);
            const required = [
                "singular", "plural", "returnSingular", "returnPlural", "groupSingular", "groupPlural", "attentionGroupSingular", "attentionGroupPlural", "expense", "billing", "invoiceConfirmation", "purchaseOrderReturn", "assetCandidate",
                "purchaseOrder", "payment", "supplierInvoice", "supplierPrepayment", "procurementInvoice", "requirement", "leave", "legacyReimbursement",
                "expenseClaims", "projectBilling", "procurement", "assets", "finance", "projectRequirements",
                "leaveManagement", "reimbursement"
            ];
            return required.every(key => typeof messages[key] === "string" && messages[key].length > 0)
                ? messages
                : null;
        } catch (_) {
            return null;
        }
    }

    function groupName(groupLink) {
        const explicit = groupLink?.getAttribute?.("aria-label") || groupLink?.getAttribute?.("title");
        if (explicit) return explicit.trim();
        const label = groupLink?.querySelector?.("span.align-middle") || groupLink?.querySelector?.("span");
        return label?.textContent?.trim() || "this section";
    }

    function renderAll(doc, locationHref, payload, suppliedMessages, suppliedBasePath) {
        removeBadges(doc);
        if (!payload || typeof payload !== "object") return;
        const messages = suppliedMessages || readMessages(doc);
        if (!messages) return;
        const script = doc.querySelector?.("script[src*='scripts/approval-badges']");
        const appBasePath = suppliedBasePath !== undefined
            ? suppliedBasePath
            : applicationBasePath(script?.getAttribute("src"), locationHref);
        const groupCounts = new Map();
        for (const destination of approvalDestinations) {
            const count = normalizeCount(payload[destination.key]);
            if (count === 0) continue;
            const link = findDestinationLink(doc, locationHref, destination.paths, appBasePath);
            if (!link) continue;
            const label = destination.attentionType === "return"
                ? returnLabel(count, messages[destination.nounKey], messages)
                : approvalLabel(count, messages[destination.nounKey], messages);
            appendBadge(doc, link, count, destination.kind, label);
            const groupLink = findGroupLink(link);
            if (groupLink) {
                const aggregate = groupCounts.get(groupLink) || { count: 0, name: messages[destination.groupNameKey], hasAttention: false };
                aggregate.count += count;
                aggregate.hasAttention ||= destination.attentionType === "return";
                groupCounts.set(groupLink, aggregate);
            }
        }
        for (const [groupLink, aggregate] of groupCounts) {
            const count = aggregate.count;
            const name = aggregate.name || groupName(groupLink);
            const target = groupLink.getAttribute?.("data-bs-target") || name;
            appendBadge(
                doc,
                groupLink,
                count,
                `group-${String(target).replace(/[^a-z0-9]+/gi, "-").replace(/^-|-$/g, "").toLowerCase()}`,
                aggregate.hasAttention
                    ? groupAttentionLabel(count, name, messages)
                    : groupApprovalLabel(count, name, messages));
        }
    }

    function render(doc, locationHref, value, messages, appBasePath) {
        renderAll(doc, locationHref, { billing: normalizeCount(value) }, messages, appBasePath);
    }

    function endpointUrl(win) {
        const script = win.document.querySelector?.("script[src*='scripts/approval-badges']");
        const basePath = applicationBasePath(script?.getAttribute("src"), win.location.href);
        return `${basePath}/api/approval-counts` || "/api/approval-counts";
    }

    async function refresh(win) {
        try {
            const response = await win.fetch(endpointUrl(win), {
                method: "GET",
                credentials: "same-origin",
                headers: { Accept: "application/json" },
                cache: "no-store"
            });
            if (!response.ok) {
                removeBadges(win.document);
                return;
            }
            renderAll(win.document, win.location.href, await response.json());
        } catch (_) {
            removeBadges(win.document);
        }
    }

    function init() {
        if (typeof window === "undefined" || typeof document === "undefined") return;
        const existing = window[stateKey];
        if (existing) {
            if (document.visibilityState !== "hidden") existing.refresh();
            return;
        }

        const state = { timer: null, refresh: () => refresh(window) };
        const schedule = function () {
            if (state.timer !== null) window.clearInterval(state.timer);
            state.timer = document.visibilityState === "hidden"
                ? null
                : window.setInterval(state.refresh, pollInterval);
        };
        const refreshVisible = function () {
            if (document.visibilityState === "hidden") {
                schedule();
                return;
            }
            state.refresh();
            schedule();
        };
        const refreshFocused = function () {
            if (document.visibilityState !== "hidden") state.refresh();
        };

        window[stateKey] = state;
        document.addEventListener("visibilitychange", refreshVisible);
        window.addEventListener("focus", refreshFocused);
        if (document.visibilityState !== "hidden") state.refresh();
        schedule();
    }

    return {
        approvalDestinations,
        normalizePathname,
        applicationBasePath,
        isKnownPathHref,
        isBillingInboxHref,
        displayCount,
        normalizeCount,
        formatMessage,
        approvalLabel,
        returnLabel,
        groupApprovalLabel,
        groupAttentionLabel,
        readMessages,
        findDestinationLink,
        findInboxLink,
        findGroupLink,
        findProjectBillingGroupLink,
        removeBadges,
        removeBadge,
        renderAll,
        render,
        endpointUrl,
        refresh,
        init
    };
});
