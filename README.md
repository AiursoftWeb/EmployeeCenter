# EmployeeCenter

[![MIT licensed](https://img.shields.io/badge/license-MIT-blue.svg)](https://github.com/aiursoftweb/employeeCenter/blob/master/LICENSE)
[![Pipeline stat](https://gitlab.aiursoft.com/aiursoft/employeeCenter/badges/master/pipeline.svg)](https://gitlab.aiursoft.com/aiursoft/employeeCenter/-/pipelines)
[![Test Coverage](https://gitlab.aiursoft.com/aiursoft/employeeCenter/badges/master/coverage.svg)](https://gitlab.aiursoft.com/aiursoft/employeeCenter/-/pipelines)
[![Man hours](https://manhours.aiursoft.com/r/github.com/aiursoftweb/employeeCenter.svg)](https://manhours.aiursoft.com/r/github.com/aiursoftweb/employeeCenter.html)
[![Website](https://img.shields.io/website?url=https%3A%2F%2Femployee.aiursoft.com)](https://employee.aiursoft.com)
[![Docker](https://img.shields.io/docker/pulls/aiursoft/employeecenter.svg)](https://hub.docker.com/r/aiursoft/employeecenter)

Employee Center is a project for managing employee information, attendance, leaves, and more. It is built with ASP.NET Core and provides a user-friendly interface for both employees and administrators.

![screenshot](./screenshot.png)

## Try

Try a running Employee Center [here](https://employee.aiursoft.com).

## First startup: provision an administrator

When the database has no users or roles, startup requires all three settings below from the deployment configuration. There is no built-in account or password.

| Configuration key | Environment variable |
| --- | --- |
| `BootstrapAdministrator:UserName` | `BootstrapAdministrator__UserName` |
| `BootstrapAdministrator:Email` | `BootstrapAdministrator__Email` |
| `BootstrapAdministrator:Password` | `BootstrapAdministrator__Password` |

Supply a valid username and email and a unique, generated password that meets the deployment's Identity password policy. Inject the values into the application process using your secret manager or protected service/container environment. Do not put the password in source, shell history, launch profiles, or deployment logs. Start one instance for initial provisioning and remove the bootstrap settings after verifying that the account can sign in. If any setting is missing or the account fails validation, startup stops; correct the configuration and retry. For local sign-in, the deployment must allow local authentication.

Databases that already have users or roles do not need these settings. Setting them does not change existing credentials or roles. If a deployment still uses the old default credential, an authorized operator should rotate it through normal account management.

### Legacy purchase-contract corrections

The **Correct Legacy Purchase Contracts** permission (`CanCorrectLegacyPurchaseContracts`) controls payment-term amendments and classification of payment timing or signed evidence. In **Roles → Edit**, explicitly select this permission for an approved role and ensure the intended operator is assigned that role. Have the operator sign in again to refresh permissions. Startup does not grant it to **Administrators** or any other role, nor does it add previously unassigned project or accounts-payable permissions on upgrade. Roles and permissions already in the database are preserved; configure any missing accounts-payable duties through normal role management.

## Run in Ubuntu

The following script will install\update this app on your Ubuntu server. Supports Ubuntu 25.04.

On your Ubuntu server, run the following command:

```bash
curl -sL https://github.com/aiursoftweb/employeeCenter/raw/master/install.sh | sudo bash
```

Of course it is suggested that append a custom port number to the command:

```bash
curl -sL https://github.com/aiursoftweb/employeeCenter/raw/master/install.sh | sudo bash -s 8080
```

It will install the app as a systemd service and attempt to start it automatically. For a fresh database, arrange for the service to receive the bootstrap environment from a protected systemd configuration before it can start successfully. Binary files will be located at `/opt/apps`. Service files will be located at `/etc/systemd/system`.

## Run manually

Requirements about how to run

1. Install [.NET 10 SDK](http://dot.net/) and [Node.js](https://nodejs.org/).
2. Execute `npm install` at `wwwroot` folder to install the dependencies.
3. Provide the bootstrap settings if this is a fresh database, then run from the repository root with a persistent local storage directory:
   ```bash
   export Storage__Path="$HOME/.local/share/employeecenter-uat/storage"
   mkdir -p "$Storage__Path"
   bash tools/run-local.sh
   ```
   Keep this directory alongside the UAT database across restarts (or set `Storage__Path` to the existing absolute UAT storage root). `Storage__Path` maps to `Storage:Path`; originals are under `Vault/<StoragePath>` and public files under `Workspace/<StoragePath>`. Do not use disposable storage for a persistent database. When migrating storage, copy all existing files without overwriting different bytes, and verify evidence against its recorded SHA-256 and size before restarting. Never alter database hashes or bypass integrity checks to repair missing files.

   For a missing draft purchase-contract original, re-upload the exact original in the same attachment category. An authorized upload with matching size and SHA-256 restores missing vault bytes and records `AttachmentFileRestored`; it does not approve or submit the contract. Different content does not replace the missing original, and corrupt existing files are not overwritten.
4. Use your browser to view [http://localhost:5000](http://localhost:5000).

## Run in Microsoft Visual Studio

1. Open the `.sln` file in the project path.
2. If this is a fresh database, supply the bootstrap settings to the debug process without saving credentials in a shared launch profile.
3. Press `F5` to run the app.

## Run in Docker

First, install Docker [here](https://docs.docker.com/get-docker/).

For a fresh database, configure the container to receive the bootstrap environment from your deployment secret store. The following commands show how to start the container for an already initialized database in a Linux shell:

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

## How to contribute

There are many ways to contribute to the project: logging bugs, submitting pull requests, reporting issues, and creating suggestions.

Even if you with push rights on the repository, you should create a personal fork and create feature branches there when you need them. This keeps the main repository clean and your workflow cruft out of sight.

We're also interested in your feedback on the future of this project. You can submit a suggestion or feature request through the issue tracker. To make this process more effective, we're asking that these include more information to help define them more clearly.
