#!/usr/bin/env python3
"""Generate and validate the shared finance UI resources without external dependencies."""
from __future__ import annotations

import argparse
import json
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
CATALOG = ROOT / "src/Aiursoft.EmployeeCenter/Localization/finance-ui.catalog.json"
RESOURCE_DIR = ROOT / "src/Aiursoft.EmployeeCenter/Resources/Localization"
VIEWS_DIR = ROOT / "src/Aiursoft.EmployeeCenter/Views"
PROJECT_NODE_POLICY = ROOT / "src/Aiursoft.EmployeeCenter/Services/ProjectManagement/ProjectNodePolicyService.cs"
PROJECT_DETAILS_VIEW = VIEWS_DIR / "ProjectManagement/Details.cshtml"
SCOPES = (
    "Billing", "CurrencyManagement", "Customers", "ExpenseClaims", "ExpenseRules",
    "InvoiceDocuments", "LegacyFinanceMigration", "Payables", "Payments", "ProjectFinance",
    "ProjectManagement", "PurchaseContracts", "PurchaseOrders", "Receipts", "SalesContracts", "Suppliers",
)
LITERAL_KEY = re.compile(r'(?:FinanceLocalizer|Localizer)\s*\[\s*"([^"]*)"')
OLD_LOCALIZER = re.compile(r'(?<!Finance)Localizer\s*\[')
PLACEHOLDER = re.compile(r'(?<!\{)\{(\d+)(?:[^{}]*)\}(?!\})')
# Reviewed simplified-only characters that must not leak into Traditional Chinese resources.
SIMPLIFIED_ONLY = set("这为个与体关门车辆万亿汇币额账项计经审单据录处复应开销购类费员垫转输规务资负债权归档启闭删确认详细统结标题号码证择让数预进过还误丢损坏无紧况仅适将于时实写运败弃试导阶显称联览质译长说请仓储变术专对笔记业办软换税")
RESX_HEADER = """<?xml version=\"1.0\" encoding=\"utf-8\"?>
<root>
  <resheader name=\"resmimetype\"><value>text/microsoft-resx</value></resheader>
  <resheader name=\"version\"><value>2.0</value></resheader>
  <resheader name=\"reader\"><value>System.Resources.ResXResourceReader, System.Windows.Forms</value></resheader>
  <resheader name=\"writer\"><value>System.Resources.ResXResourceWriter, System.Windows.Forms</value></resheader>
"""


def load_catalog() -> dict:
    with CATALOG.open(encoding="utf-8") as stream:
        return json.load(stream)


def placeholders(value: str) -> list[str]:
    return sorted(PLACEHOLDER.findall(value))


def audited_views() -> list[Path]:
    return sorted(path for scope in SCOPES for path in (VIEWS_DIR / scope).glob("*.cshtml"))


def resource_path(culture: str) -> Path:
    return RESOURCE_DIR / f"FinanceUiResource.{culture}.resx"


def render_resx(culture: str, entries: dict) -> str:
    root = ET.fromstring(RESX_HEADER + "</root>")
    for key in sorted(entries):
        data = ET.SubElement(root, "data", {"name": key, "xml:space": "preserve"})
        ET.SubElement(data, "value").text = entries[key][culture]
    ET.indent(root, space="  ")
    body = ET.tostring(root, encoding="unicode", short_empty_elements=True)
    return '<?xml version="1.0" encoding="utf-8"?>\n' + body + "\n"


def read_resx(path: Path) -> dict[str, str]:
    return {node.attrib["name"]: node.findtext("value", "") for node in ET.parse(path).getroot().findall("data")}


def validate_catalog(catalog: dict) -> list[str]:
    errors: list[str] = []
    cultures = catalog.get("cultures", [])
    entries = catalog.get("entries", {})
    if len(cultures) != 27 or len(set(cultures)) != 27:
        errors.append(f"Expected 27 unique cultures, got {len(cultures)}")
    native = catalog.get("nativeReviewedCultures", [])
    fallback = catalog.get("englishFallbackCultures", [])
    if set(native) != {"en-GB", "zh-CN", "zh-TW", "zh-HK"}:
        errors.append(f"Reviewed-native culture declaration is invalid: {native}")
    if set(native) & set(fallback) or set(native) | set(fallback) != set(cultures):
        errors.append("Reviewed-native and English-fallback cultures must partition all supported cultures")
    for key, translations in entries.items():
        missing = sorted(set(cultures) - set(translations))
        extra = sorted(set(translations) - set(cultures))
        if missing or extra:
            errors.append(f"{key!r}: culture parity mismatch; missing={missing}, extra={extra}")
        conflicting = [other for other in entries if other != key and other.casefold() == key.casefold()]
        if conflicting:
            errors.append(f"{key!r}: resource keys are case-insensitively duplicated by {conflicting}")
        canonical = placeholders(key)
        for culture in cultures:
            value = translations.get(culture, "")
            if not isinstance(value, str) or not value.strip():
                errors.append(f"{key!r}/{culture}: blank value")
            elif placeholders(value) != canonical:
                errors.append(f"{key!r}/{culture}: placeholder mismatch {canonical} != {placeholders(value)}")
        cn = translations.get("zh-CN", "")
        if len(key) < 90 and re.search(r"[A-Za-z]{3}", key) and cn == key and key not in {"JSON", "CSV", "CNY", "USD", "HKD", "EUR", "GBP", "JPY"}:
            errors.append(f"{key!r}/zh-CN: untranslated English key")
        for culture in ("zh-TW", "zh-HK"):
            value = translations.get(culture, "")
            leaked = "".join(sorted(set(value) & SIMPLIFIED_ONLY))
            if leaked:
                errors.append(f"{key!r}/{culture}: simplified-only characters: {leaked}")
            if cn != key and any(ch in cn for ch in SIMPLIFIED_ONLY) and value == cn:
                errors.append(f"{key!r}/{culture}: unchanged from reviewed Simplified Chinese")
    return errors


def validate_views(catalog: dict) -> list[str]:
    errors: list[str] = []
    keys = set(catalog["entries"])
    extracted: set[str] = set()
    paths = audited_views() + [VIEWS_DIR / "Shared" / "_ApprovalBadgeMessages.cshtml"]
    for path in paths:
        text = path.read_text(encoding="utf-8")
        if path.parent.name in SCOPES and OLD_LOCALIZER.search(text):
            errors.append(f"{path.relative_to(ROOT)}: uses Localizer instead of FinanceLocalizer")
        extracted.update(LITERAL_KEY.findall(text))
    missing = sorted(extracted - keys)
    if missing:
        errors.append("Catalog misses Razor keys: " + ", ".join(repr(key) for key in missing))
    # Dynamic lookup values are explicitly listed here so enum additions require review.
    dynamic_values = set("""General Contract Invoice Payment Receipt Evidence Other Draft Submitted ProjectApproval FinanceReview Approved Returned Rejected Withdrawn Cancelled PartiallyIssued Issued Open PartiallySettled Settled Overdue WrittenOff Pending Running Completed Failed Abandoned DryRun Apply Reimbursement CollectionRecord Imported Skipped Warning Error ProjectManager Finance Applicant Verified NeedsReview PossibleDuplicate Confirmed NotDuplicate Unverified Uploaded Queued Extracting Extracted Matching AwaitingConfirmation Accepted Processing Processed Active Inactive Archived Planned Executed Reversed Created PartiallyPaid Paid PendingApproval PendingExecution PendingPayment PendingReceipt PendingInvoice PendingAllocation Allocated Unallocated Partial Transportation Meals Transport Procurement Meal PrivateCar Fuel Toll Parking Lodging RideHailing ProjectPurchase MerchantDidNotProvide LostOrDamaged NonInvoiceableFee Emergency PendingReview UnderReview ExceptionRequested ExceptionApproved Compliant NonCompliant PerItem PerDay PerNight PerKilometre Blocking Text Number Date Boolean SoftwareDevelopment Consulting Internal Legal Operations FinanceReviewer Member Owner Contributor Viewer String Decimal Integer DateTime SupportingDocument ContractDocument InvoiceDocument ReceiptDocument PaymentEvidence Low Medium High Mandatory Optional Asset Expense Liability Income Equity EmployeeAdvance CompanyBankTransfer DirectPayment PayableSettlement ExpenseReimbursement ProjectCost GeneralPayment NotRequired Complete Exception CorrectionSubmitted CorrectionVerified""".split())
    # Evidence partials render these typed enums dynamically, so inspect their declarations too.
    for enum_name in ("AttachmentCategory", "InvoiceDocumentType", "InvoiceDocumentProcessingStatus", "InvoiceVerificationStatus", "InvoiceDuplicateStatus"):
        enum_source = (ROOT / "src" / "Aiursoft.EmployeeCenter.Entities" / f"{enum_name}.cs").read_text(encoding="utf-8")
        values = re.findall(r"^    (\w+)(?:,|\s*$)", enum_source, re.MULTILINE)
        dynamic_values.update("requirement" if enum_name == "AttachmentCategory" and value == "Requirement" else value for value in values)
    transport_source = (ROOT / "src/Aiursoft.EmployeeCenter.Entities/ExpenseTransportMode.cs").read_text(encoding="utf-8")
    transport_members = re.findall(r"^    (\w+)(?:\s*=\s*(-?\d+))?,?\s*$", transport_source, re.MULTILINE)
    label_source = (ROOT / "src/Aiursoft.EmployeeCenter/Localization/ExpenseTransportModeLabels.cs").read_text(encoding="utf-8")
    transport_labels = dict(re.findall(r'ExpenseTransportMode\.(\w+)\s*=>\s*"([^"]+)"', label_source))
    if not transport_members or set(transport_labels) != {name for name, _ in transport_members}:
        errors.append("Transport enum/localization mapping drift")
    if any(not value or int(value) <= 0 for _, value in transport_members) or len({value for _, value in transport_members}) != len(transport_members):
        errors.append("Transport modes must have explicit unique positive stored values")
    dynamic_values.update(transport_labels.values())
    dynamic_values.update(("Select multiple invoices", "Select multiple supporting files", "Use selected files as invoices", "Link selected claim files", "Confirm / assign invoice coverage", "No duplicate issues"))
    absent_dynamic = sorted(dynamic_values - keys)
    if absent_dynamic:
        errors.append("Catalog misses dynamic enum/code keys: " + ", ".join(absent_dynamic))
    declared_policy = set(catalog.get("dynamicKeys", {}).get("ProjectNodePolicyService", []))
    service_source = PROJECT_NODE_POLICY.read_text(encoding="utf-8")
    service_policy = set(re.findall(r'"([^"]+)"', service_source))
    service_policy = {value for value in service_policy if value in declared_policy}
    view_source = PROJECT_DETAILS_VIEW.read_text(encoding="utf-8")
    view_dynamic = set(re.findall(r'policy\.CanDelete \? "([^"]+)" : policy\.Explanation', view_source))
    if service_policy | view_dynamic != declared_policy:
        errors.append(f"Project node policy dynamic-key drift: service/view={sorted(service_policy | view_dynamic)}, declared={sorted(declared_policy)}")
    missing_policy = sorted(declared_policy - keys)
    if missing_policy:
        errors.append("Catalog misses project node policy keys: " + ", ".join(missing_policy))
    return errors


def validate_resources(catalog: dict) -> list[str]:
    errors: list[str] = []
    expected_keys = set(catalog["entries"])
    for culture in catalog["cultures"]:
        path = resource_path(culture)
        if not path.exists():
            errors.append(f"Missing resource {path.relative_to(ROOT)}")
            continue
        actual = read_resx(path)
        if set(actual) != expected_keys:
            errors.append(f"{path.name}: key parity mismatch")
        expected = {key: values[culture] for key, values in catalog["entries"].items()}
        if actual != expected:
            errors.append(f"{path.name}: differs from deterministic catalog output")
    return errors


def generate(catalog: dict) -> None:
    RESOURCE_DIR.mkdir(parents=True, exist_ok=True)
    for culture in catalog["cultures"]:
        resource_path(culture).write_text(render_resx(culture, catalog["entries"]), encoding="utf-8")


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("command", choices=("generate", "check"))
    args = parser.parse_args()
    catalog = load_catalog()
    errors = validate_catalog(catalog)
    if args.command == "generate" and not errors:
        generate(catalog)
    errors.extend(validate_views(catalog))
    errors.extend(validate_resources(catalog))
    if errors:
        print("\n".join(f"ERROR: {error}" for error in errors), file=sys.stderr)
        return 1
    english = {key: values["en-GB"] for key, values in catalog["entries"].items()}
    coverage = {
        culture: sum(values[culture] != english[key] for key, values in catalog["entries"].items())
        for culture in catalog["cultures"]
    }
    print(f"Finance resource key parity OK: {len(audited_views())} views, {len(catalog['entries'])} keys, {len(catalog['cultures'])} cultures.")
    print("Reviewed-native cultures: " + ", ".join(catalog["nativeReviewedCultures"]))
    print("English-fallback cultures: " + ", ".join(catalog["englishFallbackCultures"]))
    print("Values differing from en-GB: " + ", ".join(f"{culture}={coverage[culture]}" for culture in catalog["cultures"]))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
