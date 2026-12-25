"use strict";
const assert = require("node:assert/strict");
const approval = require("./billing-approval-actions.js");

assert.equal(approval.getActionConfig("Approved", "ProjectManager").label, "Approve");
assert.equal(approval.getActionConfig("Approved", "ProjectManager").consequence, "This advances the application to finance review.");
assert.equal(approval.getActionConfig("Approved", "Finance").consequence, "This authorizes issuing an invoice for this application.");
assert.equal(approval.getActionConfig("Returned", "Finance").label, "Return for Changes");
assert.equal(approval.getActionConfig("Returned", "Finance").buttonClass, "btn-warning");
assert.equal(approval.getActionConfig("Returned", "Finance").consequence, "This sends the application back for changes and cancels all remaining approval tasks.");
assert.equal(approval.getActionConfig("Rejected", "ProjectManager").label, "Reject Permanently");
assert.equal(approval.getActionConfig("Rejected", "ProjectManager").buttonClass, "btn-danger");
assert.equal(approval.getActionConfig("Rejected", "ProjectManager").consequence, "This permanently rejects the current application attempt and cancels all remaining approval tasks.");
assert.equal(approval.getActionConfig("invalid", "Finance"), null);
const zhMessages = {
    approve: "批准", confirmApproval: "确认批准", approvalComment: "审批意见（可选）",
    advanceFinance: "此操作将申请推进至财务复核。", authorizeInvoice: "此操作将授权开具发票。",
    returnForChanges: "退回修改", confirmReturn: "确认退回修改", returnReason: "退回原因", returnConsequence: "此操作将申请退回修改。",
    rejectPermanently: "永久拒绝", confirmRejection: "确认永久拒绝", rejectionReason: "永久拒绝原因", rejectConsequence: "此操作将永久拒绝申请。",
    invalidAction: "请选择有效审批操作。", tooLong: "意见过长。", reasonRequired: "请输入原因。", permanentRequired: "请确认永久拒绝。", permanentOnly: "仅拒绝可确认。", processing: "处理中…"
};
assert.equal(approval.getActionConfig("Approved", "ProjectManager", zhMessages).label, "批准");
assert.equal(approval.getActionConfig("Approved", "ProjectManager", zhMessages).consequence, "此操作将申请推进至财务复核。");
assert.equal(approval.validate("Returned", "", false, zhMessages).error, "请输入原因。");
assert.notEqual(approval.getActionConfig("Rejected", "Finance", zhMessages).title, approval.getActionConfig("Rejected", "Finance").title);

assert.equal(approval.validate("Approved", "", false).valid, true);
assert.equal(approval.validate("Approved", "optional", false).valid, true);
assert.equal(approval.validate("Returned", "", false).valid, false);
assert.equal(approval.validate("Returned", " \n ", false).valid, false);
assert.equal(approval.validate("Returned", "Needs changes", false).valid, true);
assert.equal(approval.validate("Rejected", "Fraudulent request", false).valid, false);
assert.equal(approval.validate("Rejected", "Fraudulent request", true).valid, true);
assert.equal(approval.validate("Approved", "", true).valid, false);
assert.equal(approval.validate("Returned", "Needs changes", true).valid, false);
assert.equal(approval.validate("Approved", "a".repeat(500), false).valid, true);
assert.equal(approval.validate("Approved", "a".repeat(501), false).valid, false);
assert.equal(approval.validate("Unknown", "reason", false).valid, false);

console.log("billing-approval-actions tests passed");
