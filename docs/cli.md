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
| `qualification` | Vault (`qualifications-upload/<id>`) | `CanManageQualifications` |
| `password-attachment` | Vault (`password-attachments`) | `CanAddGlobalPassword` |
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

empl ledger tx list --entity 1 --year 2026 --month 12
empl ledger tx create --entity 1 --from 10 --to 11 --amount 1200.50 --description "Cloud hosting" --invoice-file ./invoice.pdf
empl ledger tx get --id 42
empl ledger tx update --id 42 --notes "Reconciled" --voucher-file ./voucher.pdf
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
