"use strict";
const assert = require("node:assert/strict");
const badges = require("./approval-badges.js");

const base = "https://employee.example.com/app/dashboard";
const englishMessages = {
    singular: "{0} pending {1} approval",
    plural: "{0} pending {1} approvals",
    returnSingular: "{0} {1} returned for changes",
    returnPlural: "{0} {1} items returned for changes",
    groupSingular: "{0} pending approval in {1}",
    groupPlural: "{0} pending approvals in {1}",
    attentionGroupSingular: "{0} item needs attention in {1}",
    attentionGroupPlural: "{0} items need attention in {1}",
    expense: "expense",
    billing: "billing",
    purchaseOrder: "purchase order",
    purchaseOrderReturn: "purchase order",
    payment: "payment",
    supplierPrepayment: "supplier prepayment",
    procurementInvoice: "supplier invoice procurement follow-up",
    requirement: "requirement",
    leave: "leave",
    legacyReimbursement: "legacy reimbursement",
    expenseClaims: "Expense Claims",
    projectBilling: "Project Billing",
    procurement: "Procurement",
    finance: "Finance",
    projectRequirements: "Project Requirements",
    leaveManagement: "Leave Management",
    reimbursement: "Reimbursement"
};
const chineseMessages = {
    ...englishMessages,
    singular: "{0} 项待审批{1}",
    plural: "{0} 项待审批{1}",
    groupSingular: "{1}中有 {0} 项待审批",
    groupPlural: "{1}中有 {0} 项待审批",
    attentionGroupSingular: "{1}中有 {0} 项待处理事项",
    attentionGroupPlural: "{1}中有 {0} 项待处理事项",
    returnSingular: "{0} 项{1}被退回修改",
    returnPlural: "{0} 项{1}被退回修改",
    expense: "费用报销",
    purchaseOrderReturn: "采购订单",
    expenseClaims: "费用报销"
};
assert.equal(badges.isBillingInboxHref("/Billing/Inbox", base), true);
assert.equal(badges.isBillingInboxHref("/Billing/Inbox/", base), true);
assert.equal(badges.isBillingInboxHref("/Billing/Inbox?culture=zh-CN", base), true);
assert.equal(badges.isBillingInboxHref("/app/Billing/Inbox?culture=zh-CN", base, "/app"), true);
assert.equal(badges.isBillingInboxHref("https://employee.example.com/Billing/Inbox#pending", base), true);
assert.equal(badges.applicationBasePath("/tenant/employee/scripts/approval-badges.js?v=1", "https://employee.example.com/tenant/employee/home"), "/tenant/employee");
assert.equal(badges.isBillingInboxHref("/tenant/employee/Billing/Inbox", base, "/tenant/employee"), true);
assert.equal(badges.isBillingInboxHref("/evil/tenant/employee/Billing/Inbox", base, "/tenant/employee"), false);
assert.equal(badges.isBillingInboxHref("https://attacker.example.com/tenant/employee/Billing/Inbox", base, "/tenant/employee"), false);
assert.equal(badges.isBillingInboxHref("https://attacker.example.com/Billing/Inbox", base), false);
assert.equal(badges.isBillingInboxHref("/Billing/ApplicationDetails", base), false);
assert.equal(badges.isBillingInboxHref("/not/app/Billing/Inbox", base), false);
assert.equal(badges.isBillingInboxHref("", base), false);
assert.equal(badges.isKnownPathHref("/app/PurchaseOrders/Index", ["/PurchaseOrders", "/PurchaseOrders/Index"], base, "/app"), true);
assert.equal(badges.isKnownPathHref("/app/PurchaseOrders/Details", ["/PurchaseOrders", "/PurchaseOrders/Index"], base), false);
assert.equal(badges.isKnownPathHref("https://attacker.example.com/Payments", ["/Payments"], base), false);

assert.equal(badges.displayCount(0), "0");
assert.equal(badges.displayCount(1), "1");
assert.equal(badges.displayCount(99), "99");
assert.equal(badges.displayCount(100), "99+");
assert.equal(badges.displayCount(-1), "0");
assert.equal(badges.displayCount("1"), "0");
assert.equal(badges.normalizeCount(1), 1);
assert.equal(badges.normalizeCount(-1), 0);
assert.equal(badges.normalizeCount(1.5), 0);
assert.equal(badges.normalizeCount("1"), 0);

class ClassList {
    constructor(values) { this.values = new Set(values || []); }
    contains(value) { return this.values.has(value); }
    add(value) { this.values.add(value); }
    remove(value) { this.values.delete(value); }
}

class Element {
    constructor(tag, attributes, text) {
        this.tag = tag;
        this.attributes = { ...(attributes || {}) };
        this.textContent = text || "";
        this.children = [];
        this.parent = null;
        this.dataset = {};
        this.classList = new ClassList((this.attributes.class || "").split(/\s+/).filter(Boolean));
    }
    appendChild(child) { child.parent = this; this.children.push(child); return child; }
    remove() {
        if (!this.parent) return;
        this.parent.children = this.parent.children.filter(child => child !== this);
        this.parent = null;
    }
    getAttribute(name) { return this.attributes[name] ?? null; }
    setAttribute(name, value) { this.attributes[name] = String(value); }
    matches(selector) {
        return selector === "a.sidebar-link[data-bs-toggle='collapse']" && this.tag === "a" &&
            this.classList.contains("sidebar-link") && this.getAttribute("data-bs-toggle") === "collapse";
    }
    closest(selector) {
        let current = this;
        while (current) {
            if (selector === "a.sidebar-link" && current.tag === "a" && current.classList.contains("sidebar-link")) return current;
            if (selector === "ul.sidebar-dropdown[id]" && current.tag === "ul" && current.classList.contains("sidebar-dropdown") && current.id) return current;
            if (selector === "li.sidebar-item" && current.tag === "li" && current.classList.contains("sidebar-item")) return current;
            current = current.parent;
        }
        return null;
    }
    querySelectorAll(selector) {
        const found = [];
        const visit = element => {
            for (const child of element.children) {
                const dynamic = child.dataset.approvalBadgeDynamic === "true";
                if (selector === "[data-approval-badge-dynamic='true']" && dynamic) found.push(child);
                if (selector === "a.sidebar-link[href]" && child.tag === "a" && child.classList.contains("sidebar-link") && child.getAttribute("href")) found.push(child);
                visit(child);
            }
        };
        visit(this);
        return found;
    }
    querySelector(selector) {
        if (selector === "[data-approval-badge-dynamic='true']") return this.querySelectorAll(selector)[0] || null;
        if (selector === "span.align-middle") return this.children.find(child => child.tag === "span" && child.classList.contains("align-middle")) || null;
        if (selector === "span") return this.children.find(child => child.tag === "span") || null;
        return null;
    }
    get id() { return this.getAttribute("id") || ""; }
    set className(value) { this.attributes.class = value; this.classList = new ClassList(value.split(/\s+/)); }
    get className() { return Array.from(this.classList.values).join(" "); }
    set title(value) { this.attributes.title = value; }
    get title() { return this.attributes.title; }
}

class Document extends Element {
    constructor() { super("document"); }
    createElement(tag) { return new Element(tag); }
    getElementById(id) {
        let result = null;
        const visit = element => {
            if (element.id === id) result = element;
            else element.children.forEach(visit);
        };
        visit(this);
        return result;
    }
}

function addGroup(doc, id, name, routes) {
    const item = doc.appendChild(new Element("li", { class: "sidebar-item" }));
    const groupLink = item.appendChild(new Element("a", {
        class: "sidebar-link",
        "data-bs-toggle": "collapse",
        "data-bs-target": `#${id}`
    }));
    groupLink.appendChild(new Element("span", { class: "align-middle" }, name));
    const dropdown = item.appendChild(new Element("ul", { class: "sidebar-dropdown", id }));
    const links = routes.map(route => dropdown.appendChild(new Element("a", { class: "sidebar-link", href: route })));
    return { groupLink, links };
}

const doc = new Document();
const expense = addGroup(doc, "expense", "Expense Claims", ["/app/ExpenseClaims/Inbox"]);
const billing = addGroup(doc, "billing", "Project Billing", ["/app/Billing/Inbox"]);
const procurement = addGroup(doc, "procurement", "Procurement", ["/app/PurchaseOrders"]);
const finance = addGroup(doc, "finance", "Finance", ["/app/Payments/Index", "/app/SupplierPrepayments/Index", "/app/ProcurementInvoicePreparation/Index"]);
const requirements = addGroup(doc, "requirements", "Project Requirements", ["/app/Requirements/Manage"]);
const leave = addGroup(doc, "leave", "Leave Management", ["/app/Leave/Incoming"]);
const reimbursement = addGroup(doc, "reimbursement", "Reimbursement", ["/app/Reimbursement/Manage"]);
const staticBadge = billing.links[0].appendChild(new Element("span", { class: "badge" }, "static"));

assert.equal(badges.findProjectBillingGroupLink(billing.links[0]), billing.groupLink);
assert.equal(badges.findProjectBillingGroupLink({ closest: () => null }), null);
badges.renderAll(doc, base, {
    billing: 2,
    expenses: 1,
    purchaseOrders: 3,
    payments: 4,
    supplierPrepayments: 1,
    procurementInvoices: 2,
    requirements: 5,
    leave: 6,
    legacyReimbursements: 100
}, englishMessages, "/app");
assert.equal(doc.querySelectorAll("[data-approval-badge-dynamic='true']").length, 16);
assert.equal(expense.links[0].children.at(-1).textContent, "1");
assert.equal(expense.groupLink.children.at(-1).textContent, "1");
assert.equal(billing.links[0].children.at(-1).textContent, "2");
assert.equal(billing.groupLink.children.at(-1).getAttribute("aria-label"), "2 pending approvals in Project Billing");
assert.equal(procurement.links[0].children.at(-1).textContent, "3");
assert.equal(finance.links[0].children.at(-1).textContent, "4");
assert.equal(finance.links[1].children.at(-1).textContent, "1");
assert.equal(finance.links[2].children.at(-1).textContent, "2");
assert.equal(finance.groupLink.children.at(-1).textContent, "7");
assert.equal(requirements.links[0].children.at(-1).textContent, "5");
assert.equal(leave.links[0].children.at(-1).textContent, "6");
assert.equal(reimbursement.links[0].children.at(-1).textContent, "99+");
assert.equal(reimbursement.links[0].children.at(-1).getAttribute("aria-label"), "100 pending legacy reimbursement approvals");
assert.equal(reimbursement.links[0].children.at(-1).className, "badge bg-danger rounded-pill ms-auto");

badges.renderAll(doc, base, { billing: 0, expenses: -1, purchaseOrders: "3", purchaseOrderReturns: 1, payments: 1.5, requirements: null, leave: 0, legacyReimbursements: 0 }, englishMessages, "/app");
assert.equal(doc.querySelectorAll("[data-approval-badge-dynamic='true']").length, 2);
assert.equal(procurement.links[0].children.at(-1).textContent, "1");
assert.equal(procurement.links[0].children.at(-1).getAttribute("aria-label"), "1 purchase order returned for changes");
assert.equal(procurement.groupLink.children.at(-1).title, "1 item needs attention in Procurement");
assert.equal(billing.links[0].children.includes(staticBadge), true);
assert.equal(billing.links[0].classList.contains("d-flex"), false);

const sharedDoc = new Document();
const shared = addGroup(sharedDoc, "shared", "Finance", ["/Payments", "/Billing/Inbox", "/Billing/Inbox"]);
badges.renderAll(sharedDoc, "https://employee.example.com/dashboard", { billing: 2, payments: 3 }, englishMessages);
assert.equal(shared.groupLink.children.at(-1).textContent, "5");
assert.equal(sharedDoc.querySelectorAll("[data-approval-badge-dynamic='true']").length, 3);
badges.renderAll(sharedDoc, "https://employee.example.com/dashboard", { billing: 2, payments: 3 }, englishMessages);
assert.equal(sharedDoc.querySelectorAll("[data-approval-badge-dynamic='true']").length, 3);

const chineseDoc = new Document();
const chineseExpense = addGroup(chineseDoc, "expense-zh", "费用报销", ["/ExpenseClaims/Inbox"]);
badges.renderAll(chineseDoc, "https://employee.example.com/dashboard", { expenses: 2 }, chineseMessages);
assert.equal(chineseExpense.links[0].children.at(-1).getAttribute("aria-label"), "2 项待审批费用报销");
assert.equal(chineseExpense.groupLink.children.at(-1).title, "费用报销中有 2 项待审批");
assert.equal(badges.approvalLabel(1, "billing", englishMessages), "1 pending billing approval");
assert.equal(badges.returnLabel(1, "purchase order", englishMessages), "1 purchase order returned for changes");
assert.equal(badges.groupApprovalLabel(2, "Project Billing", englishMessages), "2 pending approvals in Project Billing");

const scriptDoc = { querySelector: () => ({ getAttribute: () => "/tenant/employee/scripts/approval-badges.js?v=1" }) };
assert.equal(badges.endpointUrl({ document: scriptDoc, location: { href: "https://employee.example.com/tenant/employee/home" } }), "/tenant/employee/api/approval-counts");

const contractDoc = new Document();
const contractGroup = addGroup(contractDoc, "contracts", "Procurement", ["/PurchaseContracts/Index"]);
badges.renderAll(contractDoc, "https://employee.example.com/dashboard", { purchaseContracts: 1 },
    { ...englishMessages, purchaseContract: "purchase contract confirmation" });
assert.equal(contractGroup.links[0].children.at(-1).textContent, "1");
assert.equal(contractGroup.links[0].children.at(-1).getAttribute("aria-label"), "1 pending purchase contract confirmation approval");
assert.equal(contractGroup.groupLink.children.at(-1).textContent, "1");
badges.renderAll(contractDoc, "https://employee.example.com/dashboard", { purchaseContracts: 0 }, englishMessages);
assert.equal(contractDoc.querySelectorAll("[data-approval-badge-dynamic='true']").length, 0);
console.log("approval-badges tests passed");
