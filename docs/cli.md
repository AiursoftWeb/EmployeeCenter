# EmployeeCenter CLI (`empl`) & .NET SDK Guide

The EmployeeCenter CLI (`empl`) and .NET SDK (`Aiursoft.EmployeeCenter.SDK`) let employees, CI pipelines, and automation agents authenticate with a Personal API Key and interact with EmployeeCenter APIs using the account's live roles and permissions.

## Personal API Keys

1. Sign in to EmployeeCenter and open **Personal → Settings → API Keys** (`/ApiKeys`).
2. Select **Create New Key**, enter a friendly name, and choose an expiration duration (1 day up to 100 years).
3. Copy the newly generated `empl_...` secret from the usage page. The plaintext key is shown only once; the server stores only its SHA-256 hash.

Key properties:

- **Live permission inheritance**: Every API request rebuilds the user's current roles and permission claims on the fly. Role or permission changes, account lockouts, and key revocations take effect immediately.
- **Non-rotating updates**: You can rename a key or adjust its expiration time (up to 100 years) without rotating the secret.
- **Usage telemetry**: The server records total call count and last-used timestamp for each key.

## Installation

Install the global tool with the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0):

```bash
dotnet tool install --global Aiursoft.EmployeeCenter.Client
```

Or build from source from the repository root:

```bash
dotnet publish src/Aiursoft.EmployeeCenter.Client/Aiursoft.EmployeeCenter.Client.csproj -c Release \
  --no-self-contained -p:UseAppHost=false -o ./bin/client
dotnet ./bin/client/empl.dll --help
```

## Authentication & Credential Precedence

`empl` resolves connection settings in the following order (highest precedence first):

1. Command-line flags: `--server` and `--api-key`
2. Environment variables: `EMPL_SERVER` and `EMPL_API_KEY`
3. Locally saved credentials: `~/.empl/auth.json` (created with `0700` directory / `0600` file permissions on Unix)

A locally saved key is used **only** when the resolved server URL matches the endpoint verified at login. Non-loopback endpoints must use `https://` (`http://` is permitted only for `localhost`, `127.0.0.1`, and `::1`).

### Interactive or scripted login

```bash
empl login --server https://employee.aiursoft.com
```

`empl login` verifies the key against `GET /api/v1/whoami` before writing `~/.empl/auth.json`. Remove saved credentials at any time with:

```bash
empl logout
```

### CI / Automation via environment variables

```bash
export EMPL_SERVER=https://employee.aiursoft.com
export EMPL_API_KEY='empl_<your-personal-api-key>'
empl whoami --json
```

## Commands

All API commands support `--server`, `--api-key`, and `--json` (complete AiurProtocol / structured JSON output).

### `empl whoami`

Displays the authenticated user profile, live roles, permissions, and active API key telemetry:

```bash
empl whoami
empl whoami --json
```

### `empl file`

Upload or download files using signed, policy-checked grants:

```bash
empl file upload --purpose reimbursement --file ./receipt.pdf --json
empl file download --url "/download/avatar/example.png" --output ./avatar.png
```

Supported upload purposes and required account permissions:

| Purpose | Storage | Required Permission |
| --- | --- | --- |
| `avatar` | Public (`avatar`) | Authenticated user |
| `markdown-image` | Public (`markdown-images/<id>`) | Authenticated user |
| `reimbursement` | Vault (`reimbursement`) | `CanSubmitReimbursement` |
| `ledger-invoice` | Vault (`ledger-invoices`) | `CanManageLedger` |
| `ledger-mt103` | Vault (`ledger-mt103`) | `CanManageLedger` |
| `ledger-voucher` | Vault (`ledger-vouchers`) | `CanManageLedger` |
| `contract` | Vault (`contract`) | `CanCreateContract` |
| `collection` | Vault (`collection-record`) | `CanManageCollectionChannels` |
| `asset-invoice` | Vault (`asset-invoices`) | `CanManageAssets` |
| `intangible-invoice` | Vault (`intangible-asset-invoices`) | `CanManageAssets` |
| `intangible-certificate` | Vault (`intangible-asset-certificates`) | `CanManageAssets` |
| `intangible-trademark` | Public (`intangible-assets/trademark-images`) | `CanManageAssets` |
| `company-file` | Public (`companyfiles`) | `CanManageCompanyEntities` |
| `company-cert` | Vault (`company-certs`) | `CanManageCompanyEntities` |
| `qualification` | Vault (`qualifications-upload/<userId>/<id>`) | `CanManageQualifications` |
| `qualification-detection` | Vault (`qualifications-detect/<userId>/<id>`) | `CanManageQualifications` |
| `password-attachment` | Vault (`password-attachments`) | `CanAddGlobalPassword` |
| `project-logo` | Public (`project-logo`) | `CanManageGlobalSettings` |
| `audio` | Vault (`audio`) | `CanManageAudio` |

### `empl company`

Manage company legal entities, audit logs, and invoice drafts (`/api/v1/company-entities`). Listing and viewing are available to all authenticated users (admin-only certificate/capital/bank details require `CanManageCompanyEntities`); creating, updating, deleting, viewing audit logs, and generating invoice drafts require `CanManageCompanyEntities`.

```bash
empl company list --json
empl company get --id 1
empl company create --name "Aiursoft Ltd." --code "USCC-001" --currency USD --create-ledger
empl company update --id 1 --bank-name "HSBC" --bank-account "001-234567" --logo-file ./logo.png
empl company logs --id 1
empl company invoice-draft --seller-id 1 --buyer-id 2 --json
empl company delete --id 3
```

### `empl ledger`

Double-entry bookkeeping accounts, transactions, OCR results, and financial analytics (`/api/v1/ledger`, requires `CanManageLedger`).

```bash
empl ledger entities
empl ledger account list --entity 1
empl ledger account create --entity 1 --name "Operating Cash" --type Asset --currency USD --show-in-dashboard
empl ledger account update --id 10 --name "Operating Cash" --type Asset --currency USD --show-in-dashboard --archived false

empl ledger tx list --entity 1 --year 2026 --month 12 --search "INV-1001" --skip 0 --take 100
empl ledger tx create --entity 1 --from 10 --to 11 --amount 1199.16 --dest-amount 150.00 --description "Vultr credit top-up" --notes-file ./notes.txt --dedupe-key "000003D93RPS1Q9S" --invoice-file ./receipt.pdf
empl ledger tx get --id 42
empl ledger tx update --id 42 --append-notes "Cleared on 2026-11-29 statement" --voucher-file ./voucher.pdf
empl ledger tx ocr --id 42 --json
empl ledger tx delete --id 42

empl ledger summary --entity 1 --year 2026 --month 12 --json
empl ledger chart --entity 1 --year 2026 --json
empl ledger asset-trend --entity 1 --year 2026 --json
empl ledger distribution --entity 1 --account 10 --year 2026 --json
```

### `empl payroll`

Self-service payroll viewing and administrative payroll issuance/export (`/api/v1/payrolls`). `mine` is available to all authenticated users; `get` allows the payroll owner or `CanManagePayroll`; `list`, `create`, `update`, and `export` require `CanManagePayroll`.

```bash
empl payroll mine --year 2026
empl payroll list --user <userId> --year 2026 --json
empl payroll get --id 7
empl payroll create --user <userId> --month 2026-11 --content "2026-11 Salary" \
  --base-salary 15000 --performance-bonus 2000 --pension-personal 1200 --income-tax 350
empl payroll update --id 7 --performance-bonus 2500 --recalculate-total
empl payroll export --year 2026 --output ./payrolls-2026.csv
```

### `empl reimbursement`

Full expense reimbursement submission and approval workflow (`/api/v1/reimbursements`). Submitting, editing/deleting drafts, and revoking require `CanSubmitReimbursement`; managing, acknowledging, reimbursing, and rejecting require `CanApproveReimbursement` (self-approval is strictly blocked by the server).

```bash
empl reimbursement mine --status Applying
empl reimbursement create --expense-time 2026-11-28 --purpose "Client flight" \
  --amount 1850.00 --category Travel --currency CNY --invoice-file ./ticket.pdf --draft
empl reimbursement update --id 15 --amount 1920.00 --draft false
empl reimbursement revoke --id 15
empl reimbursement delete --id 16

empl reimbursement manage --json
empl reimbursement acknowledge --id 15
empl reimbursement reimburse --id 15 --comment "Paid via wire #8821"
empl reimbursement reject --id 15 --comment "Missing itemized receipt"
```

### `empl user` & `empl role`

Employee directory, account administration, self-profile updates, reporting lines, promotions, and RBAC roles/permissions (`/api/v1/users`, `/api/v1/roles`). Sensitive fields (`BaseSalary`, bank details) are automatically masked unless the caller has `CanEditAndViewDetailsOfUsers` (or owns the profile where allowed).

```bash
empl user search --query "Alice" --json
empl user list
empl user get --id <userId>
empl user create --username alice --display-name "Alice Chen" --email alice@example.com --password "<initial-password>" --job-level P6 --title "Senior Engineer"
empl user update --id <userId> --manager-id <managerId> --base-salary 20000
empl user set-roles --id <userId> --role Administrators --role Finance
empl user update-profile --phone "+1-555-0100" --bank-name "HSBC" --bank-account "622200001234"
empl user report-line --user-id <userId> --json
empl user promotions --take 50
empl user promote --user-id <userId> --job-level P7 --title "Staff Engineer"
empl user delete --id <userId>

empl role list --json
empl role get --id <roleId>
empl role create --name "HR Reviewers" --permission CanReadUsers --permission CanApproveAnyLeave
empl role update --id <roleId> --permission CanReadUsers --permission CanViewReportLine
empl role delete --id <roleId>
empl role permissions --json
```

### `empl leave`

Annual/sick leave balances, leave applications, withdrawals (>24h before start), subordinate/company-wide approval, team calendar, and public holidays (`/api/v1/leaves`). Self-approval is strictly blocked; managers automatically see and can review their recursive subordinate chain, while `CanApproveAnyLeave` unlocks company-wide approvals and user search in the team calendar.

```bash
empl leave mine --year 2026 --json
empl leave apply --type AnnualLeave --start 2026-12-10 --end 2026-12-11 --reason "Family trip"
empl leave withdraw --id 12
empl leave incoming --json
empl leave incoming --subordinates-only
empl leave review --id 12 --approve
empl leave review --id 13 --reject
empl leave team-calendar --search-user-id <userId>
empl leave holidays --start 2026-01-01 --end 2026-12-31
```

### `empl contract`

Company contracts, hierarchical contract folders, Vault uploads, OCR inspection/reset, and contract audit logs (`/api/v1/contracts`). Non-privileged users can browse folders and public contracts; `CanViewContractHistory` reveals private contracts and audit logs; `CanCreateContract` grants create/update/move/delete/folder/OCR-reset permissions.

```bash
empl contract list --folder-id 2 --json
empl contract get --id 5
empl contract create --name "2026 Cloud MSA" --file ./msa.pdf --status Active --public --folder-id 2
empl contract update --id 5 --status Invalid --file ./msa-v2.pdf
empl contract move --id 5 --folder-id 3
empl contract ocr --id 5 --json
empl contract reset-ocr --id 5
empl contract history --contract-key <historyKey> --page 1 --page-size 25
empl contract delete --id 5

empl contract folder list --all
empl contract folder create --name "Vendor Agreements" --parent-id 2
empl contract folder update --id 4 --name "Archived Agreements" --root
empl contract folder delete --id 4
```

### `empl report`

Weekly reports (Sunday-aligned weeks, automatic same-week append, optional project requirement hours, 28-day owner edit window) and personal scratchpad (`/api/v1/weekly-reports`). All authenticated users can read reports and manage their personal notepad; creating requires `CanCreateWeeklyReport` (or `CanManageAnyoneWeeklyReport`), and acting on behalf of others or bypassing the 28-day edit window requires `CanManageAnyoneWeeklyReport`.

```bash
empl report list --user-id <userId> --take 10 --json
empl report get --id 18
empl report available-weeks --json
empl report create --content "## Completed\n- Shipped Phase 3 CLI" --week 2026-11-29 --req 12:16 --req 15:8
empl report create --content-file ./weekly.md --on-behalf-of <userId>
empl report update --id 18 --content-file ./weekly-revised.md --req 12:20
empl report delete --id 18
empl report notepad-get
empl report notepad-set --content "Draft bullets for Friday"
```

### `empl asset`

Physical asset self-service confirmation/rejection and administrative inventory & catalog management (`/api/v1/assets`). `mine`, `my-get`, `confirm`, and `reject` are available to all authenticated employees for assets assigned to them; inventory CRUD, assignment/return, and master data (`category`, `model`, `location`, `vendor`) require `CanManageAssets`.

```bash
empl asset mine --json
empl asset my-get --id <assetGuid>
empl asset confirm --id <assetGuid>
empl asset reject --id <assetGuid> --reason "Damaged screen"

empl asset list --status Idle --search "ThinkPad" --json
empl asset get --id <assetGuid>
empl asset create --tag LAP-001 --model-id 1 --serial SN12345 --location-id 1 --invoice-file ./invoice.pdf
empl asset update --id <assetGuid> --location-id 2 --reason "Moved to Beijing office"
empl asset assign --id <assetGuid> --assignee-id <userId> --notes "New hire laptop"
empl asset return --id <assetGuid> --location-id 1 --reason "Hardware refresh"

empl asset category list
empl asset category create --name "Laptops" --code "LAP"
empl asset category delete --id 3
empl asset model list
empl asset model create --category-id 1 --brand "ThinkPad" --model-name "X1 Carbon" --specs "32GB / 1TB"
empl asset location list
empl asset location create --name "HQ Storage"
empl asset vendor list
empl asset vendor create --name "Lenovo Direct" --contact "sales@lenovo.example"
```

### `empl intangible`

Intangible assets such as domains, SSL certificates, software licenses, and trademarks (`/api/v1/intangible-assets`). Employees can view assets assigned to them and public company assets via `mine` / `my-get` (stored management passwords are always redacted on employee endpoints). Administrative CRUD, assignment, and explicit `--include-password` retrieval require `CanManageAssets`.

```bash
empl intangible mine --json
empl intangible my-get --id <assetGuid>

empl intangible list --type Domain --status Active --json
empl intangible get --id <assetGuid> --include-password
empl intangible create --name "example.com" --type Domain --supplier "Cloudflare" --account "ops@example.com" --password "<secret>" --invoice-file ./invoice.pdf --public
empl intangible update --id <assetGuid> --status Suspended --clear-password
empl intangible assign --id <assetGuid> --assignee-id <userId>
empl intangible delete --id <assetGuid>
```

### `empl server`

Server inventory and hosting providers (`/api/v1/servers`). Reading requires `CanViewInfrastructure`; creating, updating (with optimistic concurrency token protection), soft-retiring (blocked while active services reference the server), and managing providers require `CanManageInfrastructure`.

```bash
empl server list --include-retired --json
empl server get --id 1
empl server create --hostname node-01.example.com --ip 203.0.113.10 --provider-id 1 --location-id 1
empl server update --id 1 --notes "Upgraded kernel to 6.12"
empl server retire --id 1

empl server provider list
empl server provider create --name "Hetzner Cloud"
empl server provider delete --id 2
```

### `empl service`

Service registry, summary metrics, infrastructure data-quality scan, and DNS providers (`/api/v1/services`). Viewing (`summary`, `list`, `get`, `dns-provider list`) requires `CanViewInfrastructure`; `data-quality`, CRUD (with FRPS and alternative-service cycle validation), soft-retiring, and DNS provider management require `CanManageInfrastructure`.

```bash
empl service summary --json
empl service list --status Running --purpose Global --json
empl service get --id 10
empl service data-quality --json
empl service create --name "Portal" --domain portal.example.com --server-id 1 --dns-provider-id 1 --protocols HTTPS --authentik --self-developed
empl service update --id 10 --alternative-service-id 11 --cloudflare-proxied true
empl service retire --id 10

empl service dns-provider list
empl service dns-provider create --name "Cloudflare" --description "Primary authoritative DNS"
empl service dns-provider delete --id 2
```

### `empl domain-alias`

Domain aliases mapping legacy or redirect hostnames to registered services (`/api/v1/domain-aliases`). Listing and inspecting require `CanViewInfrastructure` (audit health is included when the caller also has `CanViewServiceAudit`); creating requires `CanManageInfrastructure` + `CanViewServiceAudit` (the source domain must be a current `UnknownDns` audit finding); updating and deleting require `CanManageInfrastructure`.

```bash
empl domain-alias list --json
empl domain-alias get --id 4
empl domain-alias create --domain legacy.example.com --target-service-id 10 --type HttpRedirect --target-url https://portal.example.com
empl domain-alias update --id 4 --type Cname
empl domain-alias delete --id 4
```

### `empl service-audit`

Service and Cloudflare DNS audit status, scope settings, and manual refresh (`/api/v1/service-audit`). Viewing `status` requires `CanViewServiceAudit`; reading/updating scope `settings` and triggering `refresh` require `CanRunServiceAudit`.

```bash
empl service-audit status --history-count 20 --json
empl service-audit settings --json
empl service-audit set-settings --audit-all-zones false --include-zone example.com --exclude-domain legacy.example.com
empl service-audit refresh --json
```

### `empl ssh-key`

Personal SSH public key management (`/api/v1/ssh-keys`, maximum 5 keys per user). Employees manage their own keys; administrators with `CanManageSshKeys` can target any user with `--user-id` and manage their keys.

```bash
empl ssh-key list --json
empl ssh-key get --id 3
empl ssh-key create --name "MacBook Pro" --public-key-file ~/.ssh/id_ed25519.pub
empl ssh-key update --id 3 --name "Workstation ED25519"
empl ssh-key delete --id 3
empl ssh-key list --user-id <userId>
```

### `empl password`

Encrypted password vault and fine-grained user/role sharing (`/api/v1/passwords`). Secrets and notes are encrypted at rest with ASP.NET Core Data Protection. Creating entries requires `CanAddGlobalPassword`; reading/editing/deleting/sharing obeys ownership, `ReadOnly`/`Editable` user or role shares, and `CanManageAnyPassword` (which also unlocks `list --all`).

```bash
empl password list --json
empl password list --all --json
empl password get --id <passwordGuid> --json
empl password create --title "Prod Root" --account "root@prod" --secret "<secret>" --note "Breakglass only" --file ./recovery-codes.txt
empl password update --id <passwordGuid> --secret "<rotated-secret>"
empl password delete --id <passwordGuid>

empl password share list --password-id <passwordGuid>
empl password share add --password-id <passwordGuid> --user-id <userId> --permission ReadOnly
empl password share add --password-id <passwordGuid> --role-id <roleId> --permission Editable
empl password share remove --password-id <passwordGuid> --share-id <shareGuid>
```

### `empl collection`

Collection channels and recurring/one-off receivable records (`/api/v1/collection-channels`). Reading requires `CanViewCollectionChannels`; creating, updating, terminating, and managing records require `CanManageCollectionChannels`.

```bash
empl collection list --status Active --json
empl collection get --id 1
empl collection create --payer-id 2 --payee-id 1 --amount 50000 --currency CNY --payment-method Wire --recurring --period Monthly --first-payment-date 2026-12-15
empl collection update --id 1 --amount 55000 --contract-id 5
empl collection terminate --id 1

empl collection record-create --channel-id 1 --expected 55000 --actual 55000 --due-date 2026-12-15 --paid-date 2026-12-14 --status Paid --receipt-file ./receipt.pdf --invoice-file ./invoice.pdf --swift-file ./swift.pdf
empl collection record-update --id 10 --status Paid --transaction-id TXN-001
empl collection record-delete --id 10
```

### `empl customer`

CRM customer relationships (`/api/v1/customers`). Reading is available to all authenticated users; creating, updating, and deleting require `CanManageCustomerRelationships`.

```bash
empl customer list --search "Acme" --json
empl customer get --id 1
empl customer create --name "Jane Doe" --company-id 2 --job-title "CTO" --email jane@acme.example --phone "+1-555-0199"
empl customer update --id 1 --remark "Key decision maker"
empl customer delete --id 1
```

### `empl market`

Market channels and campaigns (`/api/v1/market-channels`). Reading is available to all authenticated users; creating, updating, and deleting require `CanManageMarketChannels`.

```bash
empl market list --search "GitHub" --json
empl market get --id 1
empl market create --name "GitHub Sponsors" --manager-id <userId> --audience "Open-source developers" --description "Developer outreach"
empl market update --id 1 --audience "Enterprise OSS teams"
empl market delete --id 1
```

### `empl blueprint`

Technical blueprints and hierarchical folders (`/api/v1/blueprints`). Viewing is available to all authenticated users; creating, updating, deleting, and managing folders require `CanManageBlueprints` (circular folder nesting and deleting non-empty folders are blocked).

```bash
empl blueprint list --folder-id 1 --json
empl blueprint get --id 3
empl blueprint create --title "API Gateway RFC" --content-file ./rfc.md --folder-id 1
empl blueprint update --id 3 --title "API Gateway RFC v2" --content-file ./rfc-v2.md
empl blueprint delete --id 3

empl blueprint folder-list --json
empl blueprint folder-create --name "Architecture" --parent-id 1
empl blueprint folder-update --id 2 --name "Core Architecture" --to-root
empl blueprint folder-delete --id 2
```

### `empl requirement`

Project requirements, approval workflow, and threaded comments (`/api/v1/requirements`). Authenticated users can list approved/own requirements, submit, edit pending/changes-requested drafts, and comment; viewing pending items, approving, rejecting, and requesting changes require `CanApproveProjectRequirements`.

```bash
empl requirement list --scope all --json
empl requirement get --id 7
empl requirement create --title "Automated Billing Pipeline" --content-file ./spec.md
empl requirement update --id 7 --title "Automated Billing Pipeline v2" --content "Updated acceptance criteria"
empl requirement request-changes --id 7
empl requirement approve --id 7
empl requirement reject --id 7
empl requirement comment --id 7 --content "Looks good, targeting Q1." --reply-to 12
```

### `empl qualification`

Company qualification certificates, traceable watermarked ZIP issuance, and leaked-image trace detection (`/api/v1/qualifications`). Viewing active certificates, issuing watermarked ZIPs, and downloading own records are available to all authenticated users; managing master certificates, listing retired items, viewing all records (`--all`), and running leak detection require `CanManageQualifications`.

```bash
empl qualification list --include-retired --json
empl qualification create --name "ISO 27001" --company-id 1 --file ./iso27001.png --version "2026"
empl qualification retire --id 1
empl qualification enable --id 1

empl qualification apply --id 1 --recipient "Partner Corp" --purpose "Vendor onboarding" --language auto
empl qualification records --all --query "Partner" --page 1 --json
empl qualification record-get --id 12
empl qualification download-link --id 12 --json
empl qualification detect --file ./leaked-copy.png --json
```

### `empl onboarding`

Employee onboarding progress and administrative task templates (`/api/v1/onboarding`). Employees can view (`mine`), `start`, and `complete` tasks (respecting the server-enforced expected duration cooldown); template CRUD (`list`, `create`, `update`, `delete`) requires `CanManageOnboarding`.

```bash
empl onboarding mine --json
empl onboarding start --id 1
empl onboarding complete --id 1

empl onboarding list --json
empl onboarding create --order 1 --title "Security Training" --description "Complete infosec handbook" --duration 300 --start-link "https://wiki.example.com/security"
empl onboarding update --id 1 --duration 600
empl onboarding delete --id 1
```

### `empl certificate`

Employment and income certificates in 29 supported cultures (`/api/v1/certificates`). Listing `cultures` is available to all authenticated users; generating your own certificate requires `CanPrintSelfCertificates`; generating on behalf of another user (`--user-id`) requires `CanPrintCertificates`.

```bash
empl certificate cultures --json
empl certificate generate --type Employment --lang en-US --json
empl certificate generate --type Income --lang zh-CN --user-id <userId>
```

### `empl holiday`

Public holiday overrides and adjusted workdays (`/api/v1/holiday-adjustments`). Requires `CanManageGlobalSettings`.

```bash
empl holiday list --json
empl holiday calendar --start 2026-01-01 --end 2026-12-31 --json
empl holiday toggle --date 2026-10-08
empl holiday create --date 2026-05-04 --type Holiday --reason "Company Day"
empl holiday update --id 5 --type WorkDay --reason "Swap workday"
empl holiday delete --id 5
```

### `empl audio`

Meeting audio recordings, ASR transcripts, AI meeting minutes, optimistic-concurrency editing, and user/role sharing (`/api/v1/audios`). Reading/editing obeys ownership, `ReadOnly`/`Editable` user or role shares, and `CanManageAudio` (required for `create`, `delete`, `retry-media`, `reset-asr`, and sharing on managed records).

```bash
empl audio list --page 1 --page-size 20 --json
empl audio get --id 4
empl audio create --name "Weekly Engineering Sync" --file ./sync.mp3
empl audio update --id 4 --name "Weekly Engineering Sync (2026-12-02)"
empl audio edit-transcript --id 4 --text-file ./transcript.txt --expected-revision 1
empl audio edit-minutes --id 4 --markdown-file ./minutes.md --expected-revision 1
empl audio regenerate-minutes --id 4
empl audio retry-media --id 4
empl audio reset-asr --id 4
empl audio delete --id 4

empl audio shares --id 4 --json
empl audio share-add --id 4 --user-id <userId> --permission ReadOnly
empl audio share-add --id 4 --role-id <roleId> --permission Editable
empl audio share-remove --id 4 --share-id <shareGuid>
```

### `empl ai`

Asynchronous EmployeeCenter AI Assistant (`/api/v1/ai`, rate-limited to 5 requests/min per user, requires `CanChatWithAi`).

```bash
empl ai ask --question "How many annual leave days do I have left?" --language en-US --wait --timeout-seconds 90
empl ai status --task-id <taskId> --json
```

### `empl setting`

Global application settings (`/api/v1/settings`, requires `CanManageGlobalSettings`). Secret keys (`Cloudflare_API_Token`, `AlertCenter_ApiKey`, etc.) are masked in API responses (`hasValue`/`isSecret`); environment-variable overrides are reported as read-only (`isOverriddenByConfig`); `ServiceAudit_Scope` is managed exclusively via `empl service-audit set-settings`.

```bash
empl setting list --json
empl setting get --key ProjectName
empl setting set --key ProjectName --value "Aiursoft EmployeeCenter"
```

### `empl job`

Registered recurring background jobs and execution queue (`/api/v1/jobs`, requires `CanViewBackgroundJobs`).

```bash
empl job list --json
empl job trigger --job AnnualLeaveAllocationJob
empl job cancel --id <jobGuid>
```

### `empl system`

Server runtime diagnostics, EF Core table counts, migration status, and controlled application shutdown (`/api/v1/system`). `info` requires `CanViewSystemContext`; `shutdown` requires `CanRebootThisApp` and explicit `--confirm`.

```bash
empl system info --json
empl system shutdown --confirm
```

## HTTP API (AiurProtocol)

Send your personal API key in the `Authorization: Bearer` header:

```bash
curl -fsSL \
  -H "Authorization: Bearer empl_<your-personal-api-key>" \
  https://employee.aiursoft.com/api/v1/whoami
```

API route groups:

- `/api/v1/whoami` — authenticated identity, roles, permissions, and key metadata
- `/api/v1/files/upload-grant` — signed, policy-checked file upload grants
- `/api/v1/company-entities` — company entities CRUD, audit logs, and invoice draft
- `/api/v1/ledger` — double-entry accounts, transactions, OCR results, summary, cashflow chart, asset trend, and distribution
- `/api/v1/payrolls` — personal and managed payrolls CRUD and CSV export
- `/api/v1/reimbursements` — reimbursement draft/submit/revoke/acknowledge/reimburse/reject workflow
- `/api/v1/users` — employee search/CRUD, self-profile updates, reporting lines, and promotions
- `/api/v1/roles` — RBAC roles CRUD and system permission catalog
- `/api/v1/leaves` — leave balances, applications, withdrawals, approvals, team calendar, and public holidays
- `/api/v1/contracts` — contracts and folders CRUD, Vault file uploads, OCR inspection/reset, and audit history
- `/api/v1/weekly-reports` — Sunday-aligned weekly reports, requirement hours, available weeks, and personal notepad
- `/api/v1/assets` — employee asset confirmation/rejection, inventory CRUD, assignment/return, and catalog master data
- `/api/v1/intangible-assets` — employee read-only view (passwords redacted) and administrative intangible asset CRUD
- `/api/v1/servers` — server inventory CRUD, optimistic concurrency, soft-retire, and hosting providers
- `/api/v1/services` — service summary, inventory CRUD, data-quality scan, soft-retire, and DNS providers
- `/api/v1/domain-aliases` — domain alias CRUD with `UnknownDns` audit verification and redirect/CNAME health
- `/api/v1/service-audit` — service/DNS audit status, recent runs, scope settings, and manual refresh trigger
- `/api/v1/ssh-keys` — self-service and administrative SSH public key management (max 5 per user)
- `/api/v1/passwords` — encrypted password vault CRUD, vault attachments, and user/role sharing
- `/api/v1/collection-channels` — collection channels, termination, and receivable records with Vault attachments
- `/api/v1/customers` — CRM customer relationships CRUD
- `/api/v1/market-channels` — market channels CRUD
- `/api/v1/blueprints` — technical blueprints and hierarchical folders CRUD
- `/api/v1/requirements` — project requirements, approval state transitions, and threaded comments
- `/api/v1/qualifications` — qualification certificates, watermarked ZIP issuance, download links, and leak detection
- `/api/v1/onboarding` — employee onboarding progress with cooldown enforcement and task templates CRUD
- `/api/v1/certificates` — employment/income certificate generation across 29 localized cultures
- `/api/v1/holiday-adjustments` — public holiday/workday adjustments CRUD, toggle, and effective calendar
- `/api/v1/audios` — meeting audio recordings, ASR transcripts, meeting minutes, media/ASR retry, and sharing
- `/api/v1/ai` — asynchronous AI assistant ask & task status polling
- `/api/v1/settings` — global settings inspection and updates with secret redaction and config-override protection
- `/api/v1/jobs` — registered background jobs, recent queue runs, manual trigger, and cancellation
- `/api/v1/system` — runtime metrics, table counts, migration status, and guarded application shutdown

Invalid, expired, or revoked keys return AiurProtocol `Code.WrongKey` JSON, and missing permissions return AiurProtocol `Code.Unauthorized` JSON with `Cache-Control: no-store` (never an HTML login redirect).

## .NET SDK Usage

Register `Aiursoft.EmployeeCenter.SDK` in DI:

```csharp
using Aiursoft.EmployeeCenter.SDK;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddLogging();
services.AddEmployeeCenterSdk("https://employee.aiursoft.com");
services.AddScoped<IEmployeeCenterAccessTokenProvider>(_ => new StaticTokenProvider(apiKey));

using var provider = services.BuildServiceProvider();
var client = provider.GetRequiredService<EmployeeCenterApiClient>();
var me = await client.WhoAmIAsync();
Console.WriteLine($"{me.DisplayName} ({me.Permissions.Count} permissions)");

sealed class StaticTokenProvider(string token) : IEmployeeCenterAccessTokenProvider
{
    public ValueTask<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<string?>(token);
}
```
