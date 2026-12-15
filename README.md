# Aiursoft EmployeeCenter

<a name="employeecenter"></a>

[![MIT licensed](https://img.shields.io/badge/license-MIT-blue.svg)](https://github.com/aiursoftweb/employeeCenter/blob/master/LICENSE)
[![Pipeline stat](https://badge-proxy.aiursoft.com/aiursoft/employeeCenter/badges/master/pipeline.svg)](https://gitlab.aiursoft.com/aiursoft/employeeCenter/-/pipelines)
[![Test Coverage](https://badge-proxy.aiursoft.com/aiursoft/employeeCenter/badges/master/coverage.svg)](https://gitlab.aiursoft.com/aiursoft/employeeCenter/-/pipelines)
[![S360 compliance](https://s360.aiursoft.com/badge.svg?project=aiursoft%2Femployeecenter)](https://s360.aiursoft.com/SupplyChain?tab=projects&project=aiursoft%2Femployeecenter&scope=baseline&ecosystem=all)
[![Man hours](https://manhours.aiursoft.com/r/github.com/aiursoftweb/employeeCenter.svg)](https://manhours.aiursoft.com/r/github.com/aiursoftweb/employeeCenter.html)
[![Website](https://img.shields.io/website?url=https%3A%2F%2Femployee.aiursoft.com)](https://employee.aiursoft.com)
[![Docker](https://img.shields.io/docker/pulls/aiursoft/employeecenter.svg)](https://hub.docker.com/r/aiursoft/employeecenter)

Employee Center is a project for managing employee information, attendance, leaves, and more. It is built with ASP.NET Core and provides a user-friendly interface for both employees and administrators.

![screenshot](https://raw.githubusercontent.com/aiursoftweb/employeecenter/master/screenshot.png)

Default user name is `admin@default.com` and default password is `Admin@123456!`.

## Overview

### What is EmployeeCenter?

Employee Center is a project for managing employee information, attendance, leaves, and more. It is built with ASP.NET Core and provides a user-friendly interface for both employees and administrators.

## CLI & SDK

### CLI

Install the `empl` CLI global tool package (`Aiursoft.EmployeeCenter.Client`) with the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0):

```bash
dotnet tool install --global Aiursoft.EmployeeCenter.Client
```

Update an existing installation:

```bash
dotnet tool update --global Aiursoft.EmployeeCenter.Client
```

Remove the CLI:

```bash
dotnet tool uninstall --global Aiursoft.EmployeeCenter.Client
```

Set the server URL and your personal API key (or sign in interactively with `empl login`):

```bash
export EMPL_SERVER=https://employee.aiursoft.com
export EMPL_API_KEY='<personal-api-key>'
empl whoami --json
```

Available command groups include `login`, `logout`, `whoami`, `file`, `company`, `ledger`, `payroll`, `reimbursement`, `user`, `role`, `leave`, `contract`, `report`, `asset`, `intangible`, `server`, `service`, `domain-alias`, `service-audit`, `ssh-key`, `password`, `collection`, `customer`, `market`, `blueprint`, `requirement`, `qualification`, `onboarding`, `certificate`, `holiday`, `audio`, `ai`, `setting`, `job`, and `system`. Run `empl --help` to explore commands, or see [the CLI guide](https://github.com/aiursoftweb/employeecenter/blob/master/docs/cli.md) for authentication, credential precedence, and examples.

### SDK

Install the `Aiursoft.EmployeeCenter.SDK` NuGet package (source in [`src/Aiursoft.EmployeeCenter.SDK/`](https://github.com/aiursoftweb/employeecenter/tree/master/src/Aiursoft.EmployeeCenter.SDK)):

```bash
dotnet add package Aiursoft.EmployeeCenter.SDK
```

See [the CLI & SDK guide](https://github.com/aiursoftweb/employeecenter/blob/master/docs/cli.md) for initialization and a complete example.

## Try

Try a running Employee Center [here](https://employee.aiursoft.com).

## Install with Docker

Run the installer with the desired port (omit it to choose an available port):

```bash
curl -fsSL https://raw.githubusercontent.com/aiursoftweb/employeecenter/master/install.sh | sudo bash -s -- 8080
```

Installation starts after three seconds; press Ctrl+C to cancel. Then open `http://localhost:8080`.

## Run manually

Requirements about how to run

1. Install [.NET 10 SDK](http://dot.net/) and [Node.js](https://nodejs.org/).
2. The .NET build automatically runs `npm ci` and `npm run build` to prepare the frontend assets. Node.js and npm must be available when building from source.
3. Execute `dotnet run --project src/Aiursoft.EmployeeCenter/Aiursoft.EmployeeCenter.csproj -- --urls http://localhost:5000` to run the app.
4. Use your browser to view [http://localhost:5000](http://localhost:5000).

## Run in Microsoft Visual Studio

1. Open the `.sln` file in the project path.
2. Press `F5` to run the app.

## Run in Docker

First, install Docker [here](https://docs.docker.com/get-docker/).

Then run the following commands in a Linux shell:

```bash
image=aiursoft/employeecenter
appName=employeecenter
sudo docker pull $image
sudo docker run -d --name $appName --restart unless-stopped -p 5000:5000 -v /var/www/$appName:/data $image
```

That will start a web server at `http://localhost:5000` and you can test the app.

The docker image has the following context:

| Properties  | Value                           |
|-------------|---------------------------------|
| Image       | aiursoft/employeecenter         |
| Ports       | 5000                            |
| Binary path | /app                            |
| Data path   | /data                           |
| Config path | /data/appsettings.json          |

## Usage

### Service audit incidents

The existing scheduled and manual service audit can synchronize its findings with AlertCenter
using SDK 10.2.0. Settings are available under System → Global Settings; environment overrides
lock the corresponding fields. Each audit uses a fresh scoped configuration snapshot.
Configure a dedicated AlertCenter application and its on-call routing, then set
`GlobalSettings__AlertCenter_Enabled=true`, `GlobalSettings__AlertCenter_Endpoint`,
`GlobalSettings__AlertCenter_ApiKey`, and `GlobalSettings__AlertCenter_PublicBaseUrl`
(this EmployeeCenter instance's public base URL). Keep the key in
private deployment configuration. Synchronization is disabled by default; an enabled integration
requires an API key with query, create, severity-change and mitigate permissions.

Critical findings start at sev3 and escalate to sev2 on the next consecutive finding; Error
starts at sev4 and escalate to sev3. Warning stays at sev4; Info remains in the audit only.
Audits repeat after 15 minutes while findings persist, or three hours when all three counts are zero.
Identity is the check type, normalized hostname, service ID and alias ID, not its title, severity or changing diagnostic text. Existing active incidents are
retained; manually closed findings that persist create a new incident on the next audit. Severity
escalations update the same incident. Recovery resets the consecutive finding history.
Duplicate active incidents retain the oldest and mitigate the extras with
an explicit duplicate reason.

Only this audit's marked incidents are managed. Successful fresh collection must prove recovery
or removal of the registered target before mitigating an incident. Skipped availability checks,
missing audit coverage and uncertain DNS results do not authorize recovery. Historical stored
reports cannot authorize recovery. Mitigation preserves the queried version; conflicts wait for
the next audit instead of overwriting concurrent handling.

All active pages are read before any mutation. Failed synchronization is logged separately and
does not change a successful audit result. Repeating a creation for the same audit run and issue
reuses its ReportId. The existing refresh guard prevents overlapping jobs in one application
process; query-and-create is not an atomic cross-instance operation. A subsequent audit cleans up
any matching duplicates. No extra scheduler, database schema or automatic notification retry is
introduced.

### Database upgrade notes

The employee signals module has been removed. Back up your database before upgrading:
the MySQL and SQLite `RemoveEmployeeSignals` migrations permanently delete the old
questionnaires, questions, submissions, answers, and their relationships. They also remove
the `CanSubmitFeedback` and `CanManageFeedback` role claims of type `Permission`.
Historical migrations are retained to support upgrades from existing deployments.
Rolling back this migration recreates only five empty tables and their indexes and foreign
keys; it does not restore deleted data or permission claims.

## Configuration

The application defaults are defined in [`src/Aiursoft.EmployeeCenter/appsettings.json`](https://github.com/aiursoftweb/employeecenter/blob/master/src/Aiursoft.EmployeeCenter/appsettings.json). The Docker image initializes `/data/appsettings.json` on its first start and keeps it for later starts; persist `/data`. Override nested values with double-underscore environment variables, such as `Logging__LogLevel__Default`.

```jsonc
{
  "ConnectionStrings": {
    "AllowCache": "True",
    "DbType": "Sqlite",
    "DefaultConnection": "DataSource=app.db;Cache=Shared"
    // sudo docker run -d --name db -e MYSQL_RANDOM_ROOT_PASSWORD=true -e MYSQL_DATABASE=employeecenter -e MYSQL_USER=employeecenter -e MYSQL_PASSWORD=employeecenter_password -p 3306:3306 hub.aiursoft.com/mysql
    //"DbType": "MySql",
    //"DefaultConnection": "Server=localhost;Database=employeecenter;Uid=employeecenter;Pwd=employeecenter_password;"
  },
  "Storage": {
    "Path": "/tmp/data",
    "PublicOrigin": "",
    "RequireDedicatedInlineOrigin": false,
    "AllowArbitraryInlineOnDedicatedOrigin": false,
    "SafeInlineMediaExtensions": [ "mp3", "ogg", "wav", "webm", "svg" ],
    "SafeInlineSvgSubfolders": ["companyfiles", "project-logo"],
    "UploadPolicy": {
      "RequireAuthenticatedUser": false,
      "ReplaceSpacesWithHyphens": false
    }
  },
  "AppSettings": {
    "ExportPath": "/tmp/export",
    "Agent": {
      "Endpoint": "http://localhost:8000/ask",
      "MeetingMinutesTimeoutSeconds": 600,
      "MeetingMinutesMaxRetryCount": 5
    },
    "CompanyName": "Aiursoft",
    "AuthProvider": "Local", // OIDC or Local
    "DefaultRole": "",
    "PersistsSignIn": false,
    "OIDC": {
      "Authority": "https://auth.aiursoft.com/application/o/employeecenter",
      "ClientId": "",
      "ClientSecret": "",
      "RolePropertyName": "groups",
      "UsernamePropertyName": "preferred_username",
      "UserDisplayNamePropertyName": "name",
      "EmailPropertyName": "email",
      "UserIdentityPropertyName": "sub"
    },
    "Local": {
      "AllowRegister": true,
      "AllowWeakPassword": true
    },
    "OCR": {
      "Enabled": false,
      "Endpoint": "https://ocr.aiursoft.com/api/ocr/pdf",
      "BearerToken": "",
      "TimeoutSeconds": 1800,
      "ContractOcrMaxRetryCount": 30,
      "ContractOcrMaxEmptyRetryCount": 10,
    "TransactionOcrMaxRetryCount": 30,
    "TransactionOcrMaxEmptyRetryCount": 10
  },
  "ASR": {
    "Enabled": false,
    "Endpoint": "https://asr.aiursoft.com/v1/audio/transcriptions",
    "BearerToken": "",
    "Model": "whisperx",
    "Level": "large-v3",
    "Language": "",
    "SegmentDurationSeconds": 1800,
    "SegmentOverlapSeconds": 2,
    "PreferOriginalSegmentCodec": true,
    "TimeoutSeconds": 7200,
    "MediaProcessingTimeoutSeconds": 1800,
    "MaxConcurrentFfmpegProcesses": 2,
    "AsrMaxRetryCount": 30,
    "AsrMaxEmptyRetryCount": 10
  }
},
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.AspNetCore": "Warning",
      "Microsoft.EntityFrameworkCore.Database.Command": "Warning"
    },
    "Clickhouse": {
      "Enabled": false,
      "ConnectionString": "Host=localhost;Protocol=http;Port=8123;User=default;Password=;Database=AspNetCoreLogs",
      "TableName": "EmployeeCenterLogs"
    }
  },
  "AllowedHosts": "*"
}
```

### Shared settings

- `ConnectionStrings` selects the database provider and connection. Prepare the external database before choosing MySQL; keep the SQLite file persistent when using SQLite.
- `Storage` configures local application files. Keep the storage directory persistent and use the documented hostname and upload policies for shared downloads.
- `AppSettings` controls authentication and account synchronization. Choose local accounts or configure the OIDC authority, client and `/signin-oidc` callback; use environment variables for credentials.
- `Logging:LogLevel` controls application and framework verbosity. Configure the optional ClickHouse exporter only when its server and credentials are ready.
- `AllowedHosts` is the ASP.NET Core Host-header allowlist, not a CORS setting.

## Documentation

- [CLI authentication and usage](https://github.com/aiursoftweb/employeecenter/blob/master/docs/cli.md)
- [User manual](https://github.com/aiursoftweb/employeecenter/blob/master/docs/manual.md)

## How to contribute

There are many ways to contribute to the project: logging bugs, submitting pull requests, reporting issues, and creating suggestions.

Even if you have push rights on the repository, you should create a personal fork and create feature branches there when you need them. This keeps the main repository clean and your workflow cruft out of sight.

We're also interested in your feedback on the future of this project. You can submit a suggestion or feature request through the issue tracker. To make this process more effective, we're asking that these include more information to help define them more clearly.

## License

Licensed under the [MIT License](https://github.com/aiursoftweb/employeecenter/blob/master/LICENSE).
