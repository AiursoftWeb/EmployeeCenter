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
