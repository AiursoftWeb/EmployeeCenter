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

Once published to NuGet, install the global tool with the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0):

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

### `empl file upload`

Requests a signed, policy-checked upload grant from `POST /api/v1/files/upload-grant` and uploads a local file:

```bash
empl file upload --purpose reimbursement --file ./receipt.pdf --json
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

### `empl file download`

Downloads a same-origin file URL or relative path (such as a signed `/download-private/...` link) to a local file:

```bash
empl file download --url "/download/avatar/example.png" --output ./avatar.png
```

## HTTP API (AiurProtocol)

Send your personal API key in the `Authorization: Bearer` header:

```bash
curl -fsSL \
  -H "Authorization: Bearer empl_<your-personal-api-key>" \
  https://employee.aiursoft.com/api/v1/whoami
```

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
