# AuthSystem Developer Guide

A comprehensive guide for developers to set up, configure, and use the AuthSystem — a multi-tenant, enterprise-grade authentication and authorization platform.

---

## Table of Contents

1. [System Overview](#1-system-overview)
2. [Prerequisites](#2-prerequisites)
3. [Getting Started](#3-getting-started)
4. [Architecture Deep Dive](#4-architecture-deep-dive)
5. [API Reference](#5-api-reference)
6. [Common Workflows](#6-common-workflows)
7. [Database Schema Overview](#7-database-schema-overview)
8. [Security Best Practices](#8-security-best-practices)
9. [Testing](#9-testing)
10. [Troubleshooting](#10-troubleshooting)
11. [Permission Matrix](#11-permission-matrix)

[Appendix A. Configured but Not Working](#appendix-a-configured-but-not-working)

---

## 1. System Overview

### 1.1 What is AuthSystem

AuthSystem is a production-grade authentication and authorization platform built on .NET 10. It provides multi-application, multi-organization identity management with hierarchical permissions, role-based access control (RBAC), two-factor authentication, external provider login (Google), application programming interface (API) key management, session tracking, and comprehensive audit logging. It is designed as a centralized identity service that other applications integrate with over HTTP.

**The product is three running programs, not one.** There is a back-end API, and there are two web applications that people actually click on. Everything a human does in this system — an administrator creating a user, an end user turning on two-factor authentication — happens in one of those two web applications. They are single-page applications (SPAs: a web page that loads once and then updates itself in the browser instead of reloading), written in React and served by their own web server.

| | Console | Accounts |
|---|---|---|
| Who uses it | An administrator running the platform | An end user managing their own account |
| What it is for | Users, roles, permissions, applications, organizations, audit logs, notification templates, system settings | Sign-in, profile, password, two-factor, sessions, account deletion |
| Folder | `Auth_UI/apps/console` | `Auth_UI/apps/accounts` |
| Workspace name | `@authsystem/console` | `@authsystem/accounts` |
| Development address | `https://localhost:5173` | `https://localhost:5174` |

Both applications talk to the same back-end API, and neither can do anything the API does not already allow. Section [3.6b](#36b-install-and-run-the-two-web-applications) gets them running on your machine.

### 1.2 API Capabilities at a Glance

The back-end API spreads its **308 endpoints** across **33 route-bearing controllers**. An "endpoint" here means one HTTP action — one method in a controller marked with a verb attribute such as `[HttpGet]` or `[HttpPost]`; a method that answers two verbs (the OpenID Connect user-info endpoint answers GET and POST) counts once. A "controller" is one C# class that groups related endpoints. There are 35 controller files in total; two of them are shared base classes with no endpoints of their own, `Auth_API/Common/ApiController.cs` and `ApplicationDirectoryController.cs` (the base of the two application-directory controllers), which is why 33 rather than 35 carry routes. Counted from the controllers on 2026-11-12; their `[Http…]` attributes are the source, and the rows below add up to the total.

| Feature area | Endpoints | What it covers |
|---|---|---|
| **Discovery** | 3 | OpenID Connect (OIDC) discovery document, JSON Web Key Set (JWKS), public signing key |
| **Authentication** | 45 | Password sign-in, the three-step verify-first sign-up, sign-in by an emailed code, external (Google/Apple) sign-in with the Google code exchange, token refresh and revoke, the OAuth 2.0 authorization-code + PKCE endpoints (authorize, token, user info, end session), sign-out, password change, removal and reset, a set-password link the signed-in person asks for their own account, email verification, sessions, known devices, sign-in history, organization set-up after sign-up, the account bar, and account deletion requested or undone without signing in |
| **Two-Factor Auth** | 14 | Time-based one-time password (TOTP) setup, enable and verify; the emailed code as a second factor (enable, confirm, disable) and before a first factor; step-up; status; regenerating recovery codes; replacing the authenticator app; disable |
| **Passkeys** | 10 | Register a passkey (with an emailed code), list, rename and remove passkeys, look up whether an address has one, sign in with one, and recover an account pending deletion with one |
| **Proving the person in place** | 4 | A signed-in person proves themself again without signing out: the ways available, an emailed code, a password or code proof, a passkey proof |
| **Users** | 33 | Create, read, update, delete and hard delete; a user's roles, organization roles, organizations, applications and permissions; lock/unlock, activate/deactivate, reset two-factor, send a password reset link to the user's own address; profile images; the person's own profile, applications, interface preferences and account deletion |
| **Roles** | 9 | Create, read, update, delete, the users and applications attached to a role, and granting and revoking its permissions |
| **Permissions** | 9 | Create, read, update, delete, the users holding a permission, and the permissions it implies |
| **Applications** | 19 | Registering the applications that use this identity service: create, read, update, delete, activate/deactivate; their roles, permissions, users and organizations; who may use them; their appearance, logo height and two-factor readiness; the public branding and sign-in design a sign-in screen reads |
| **Application machine keys** | 5 | An application's machine keys (create, list, revoke) and what its machine identity may reach |
| **Application directory** | 6 | The read-only view of an organization an application gets (the organization, its members, its pending invitations), once with a person's token and once with the application's machine token (3 + 3) |
| **Machine credential checks** | 3 | An application's own server checks an API key, a webhook key or a token (introspection) |
| **Organizations** | 25 | Multi-tenant create/read/update/delete, member management and membership roles, invitations (send, resend, list), application subscriptions, members' application roles and permissions, ownership transfer |
| **Invitations** | 3 | Read an invitation by its token, register through it, accept it |
| **API Keys** | 4 | Create, list, revoke, rotate with a grace period (validation is under Machine credential checks) |
| **Webhook Keys** | 4 | Create, list, revoke, rotate (validation is under Machine credential checks) |
| **Audit Logs** | 5 | Query, filter, user-scoped and entity-scoped reads, export |
| **Dashboard** | 6 | Aggregated counts and charts for the console home screen |
| **Notification Templates** | 14 | The email templates, their versions and their seven translations |
| **Notification Layouts** | 7 | The shared HTML shell that wraps every email: list, read, create, edit the draft, publish, delete, preview |
| **Notification Outbox** | 3 | The queue of emails waiting to be sent, and its failures |
| **Notification Types** | 2 | The catalogue of events that can produce a notification |
| **Privacy Policy** | 9 | Policy versions, their content and translations, publication, and notifying users of a new version |
| **Public Policy** | 3 | The publicly readable policy pages, no sign-in required |
| **Secrets (Admin)** | 27 | Secret status, key generation, key import (bring-your-own-key), the HMAC keyring (stage, promote, discard, reinstate, retire), step-up challenges, SMTP password, Google client secret, Cloudflare Turnstile secret and connection string updates |
| **System Settings** | 5 | Runtime settings stored in the database as overrides on the configuration files, a reset to the file values, a test email, and how many accounts use the emailed code as a second factor |
| **Platform Settings** | 7 | Platform-wide branding values, theme, logo height, hidden languages, and the heading and body fonts |
| **Sign-in Page Designs** | 18 | The sign-in page designs of each application and of the platform (9 + 9) |
| **Platform** | 4 | The public endpoints the sign-in screens read before anyone is signed in: branding, the sign-in design, the password policy, the bot check's mode and sitekey |
| **Images** | 1 | Upload for avatars and logos |
| **Internal — gateway settings** | 1 | The API Gateway pulls its rate limits from here; not routed through the gateway itself |

> See [Section 5 — API Reference](#5-api-reference) for full endpoint details with request/response examples.

### 1.3 Architecture Diagram

Read this top to bottom. A person opens one of the two web applications in a browser; that application calls the back-end API; the API is the only thing that talks to the database.

```text
         Administrator                       End user
               │                                 │
               ▼                                 ▼
┌────────────────────────────┐    ┌────────────────────────────┐
│ Console SPA                │    │ Accounts SPA               │
│ @authsystem/console        │    │ @authsystem/accounts       │
│ dev: https://localhost:5173│    │ dev: https://localhost:5174│
└──────────────┬─────────────┘    └──────────────┬─────────────┘
               └───────────────┬─────────────────┘
                               │  HTTPS + JSON, bearer token
                               ▼
                 ┌─────────────┴──────────────┐
                 │ API_Gateway (YARP proxy)   │
                 │ dev: https://localhost:7159│
                 │ 24 allow-listed routes     │
                 │ adds X-Gateway-Token       │
                 │ edge rate limiting         │
                 └─────────────┬──────────────┘
                               ▼
                 ┌─────────────┴──────────────┐
                 │ Auth_API (the REST API)    │
                 │ dev: https://localhost:5101│
                 │ 33 controllers             │
                 │ JWT + permission checks    │
                 │ audit logging, email outbox│
                 └─────────────┬──────────────┘
                               ▼
                 ┌─────────────┴──────────────┐
                 │ SQL Server - 52 tables     │
                 │ dev catalog: AuthSystem   │
                 └────────────────────────────┘
```

Four things about that picture are worth stating plainly, because they change what you do on your own machine.

**YARP is the reverse proxy, and it is optional in development.** YARP stands for "Yet Another Reverse Proxy"; it is Microsoft's .NET reverse-proxy library. `API_Gateway` uses it to sit in front of the API, stamp an `X-Gateway-Token` header on every forwarded request, and apply rate limits at the edge. In development the API is configured to accept requests without that header, so you can skip the gateway entirely and point the web applications straight at the API — which is exactly what their committed development settings do.
*In code:* `Auth/Auth_API/appsettings.Development.json` sets `Gateway:ValidationEnabled` to `false`.

**The two web applications call the API directly in development.** Both are built against `https://localhost:5101`, the API's own HTTPS address, not the gateway's.
*In code:* `Auth_UI/apps/console/.env.development` and `Auth_UI/apps/accounts/.env.development`, key `VITE_API_BASE_URL`.

**Other applications integrate over the same HTTP API.** A third-party application sends its users to the accounts application to sign in, using the authorization-code flow with Proof Key for Code Exchange (PKCE), and receives a token back. It does not post passwords to the API itself.

**There is no message broker, container platform or external key vault in this picture.** The API writes to SQL Server and to the local filesystem, and sends email over SMTP. That is the whole of its outbound world.

### 1.4 Solution Structure

This is the real folder layout on disk, from the root of the cloned repository.

```text
AuthSystem/
├── Auth/                        the .NET back end
│   ├── Auth.Domain              entities, interfaces, enums, error definitions
│   ├── Auth.Application         CQRS commands/queries, DTOs, validators, configuration
│   ├── Auth.Infrastructure      Dapper repositories, JWT, Argon2id, secret storage,
│   │                            Google auth, TOTP, SMTP, image storage
│   ├── Auth_API                 the ASP.NET Core 10 REST API — 33 route-bearing
│   │                            controllers
│   ├── Auth.Shared              configuration contracts and secret-storage primitives
│   ├── Auth_Localization        resource files for 7 languages (en, ar, tr, fr, zh, ur, fa)
│   ├── API_Gateway              YARP reverse proxy: rate limiting, security headers
│   ├── Auth.Sdk                 an unfinished .NET client library — see the note below
│   ├── Auth_Setup               a console utility that prints SQL: the seeded
│   │                            administrator's address and password (--email), and
│   │                            the owner's emergency two-factor reset; it touches
│   │                            no database and no config
│   ├── Auth_API.Tests           xUnit, Moq, FluentAssertions
│   ├── Auth_DB                  SQL Server database project: 52 tables in 6 groups,
│   │                            plus 9 stored procedures (only 4 of which are called)
│   ├── Auth.sln                 the Visual Studio solution file
│   └── Directory.Build.props    turns nullable-reference warnings into build errors
├── Auth_UI/                     the two web applications (a pnpm workspace)
│   ├── apps/
│   │   ├── console              @authsystem/console — the administrator application
│   │   └── accounts             @authsystem/accounts — the end-user application
│   └── packages/
│       ├── account              screens shared by both applications
│       ├── api                  the typed client generated from the API's OpenAPI document
│       ├── auth                 sign-in pages, session handling, route guards
│       ├── i18n                 the 7 display languages
│       └── ui                   the shadcn/ui component library
├── ReadMe/                      the documentation you are reading
├── docs/                        ADRs, the error-code list, plans (finished ones in docs/plans/archive/)
└── Tools/                       one standalone script, verify-system-settings.mjs
```

Ten of those `Auth/` entries are C# projects; `Auth_DB` is a SQL Server database project built by a different toolchain, which matters in [§3.1](#31-clone-and-build).

**If Visual Studio shows you a different tree, you are looking at solution folders.** `Auth/Auth.sln` groups the projects under a top-level `src` folder holding `Services`, `Database`, `Shared`, `Gateway`, `Setup` and `Tests`. (`Auth.Sdk` is grouped nowhere; it sits at the solution root.) Those names exist only inside the solution file. There is no `src` folder on disk, and `cd Auth/src/Services/Auth_API` will fail.

**A warning about `Auth.Sdk`.** It is a client-library skeleton, not a shipped package. Nothing in this repository references it, there is no NuGet packaging target for it, and it currently sends the `X-Gateway-Token` header twice — once when the HTTP client is registered and again when a request is built. A gateway that validates that header compares a single value, so a two-value header can never match and every such call is rejected with HTTP 403. Treat it as unfinished.
*In code:* `Auth/Auth.Sdk/Extensions/ServiceCollectionExtensions.cs` and `Auth/Auth.Sdk/AuthSystemClient.cs`.

### 1.5 Technology Stack and Rationale

**Back end (`Auth/`).** Versions are exact: every `.csproj` in this repository pins a single version, so what you see here is what restores.

| Technology | Purpose | Why This Over Alternatives |
|---|---|---|
| **.NET 10** (`net10.0`) | Runtime & framework | Latest version, with OpenAPI document generation built into the framework rather than added by a third-party package |
| **Dapper 2.1.89** | Database access (micro-ORM) | Full SQL control, stored procedure support, superior performance vs Entity Framework for read-heavy auth workloads. It is the **only** data-access library here; every query is hand-written SQL |
| **Microsoft.Data.SqlClient 7.1.0** | SQL Server driver | The connection layer Dapper runs on |
| **MediatR 12.5.0** | CQRS pattern | Decoupled command/query handlers, pipeline behaviors for cross-cutting concerns, excellent testability |
| **ErrorOr 2.1.1** | Error handling | Discriminated union pattern avoids exception-driven flow control; cleaner than Result pattern libraries |
| **FluentValidation 12.1.1** | Input validation | Declarative validation rules separated from domain logic; richer than Data Annotations |
| **RS256 JWT** (`Microsoft.IdentityModel.Tokens` / `System.IdentityModel.Tokens.Jwt` 8.23.0) | Token signing | Asymmetric keys allow external services to validate tokens using the public key without sharing the private key (unlike HS256) |
| **Konscious.Security.Cryptography.Argon2 1.3.1** | Password hashing (Argon2id) | OWASP 2024 recommended; memory-hard algorithm resistant to GPU/ASIC attacks (superior to bcrypt/PBKDF2) |
| **Microsoft.AspNetCore.DataProtection 10.0.13** | Encrypting the secret store at rest | Ships with the framework; the key ring protects the secrets file and stored two-factor secrets |
| **Secret storage (PlainText / Certificate / Dpapi)** | Secret encryption at rest | Pluggable `StorageMode`: PlainText for a quick cross-platform start, Certificate for portable encryption that survives server moves (recommended for shared hosting), Dpapi for Windows machine-bound encryption — no external key vault required |
| **Yarp.ReverseProxy 2.3.0** | API Gateway | .NET-native reverse proxy; configured in `appsettings.json`; superior .NET integration vs NGINX/Ocelot |
| **Serilog.AspNetCore 10.0.0** | Structured logging | Console and rolling-file sinks, enrichers, structured output; industry standard for .NET |
| **SQL Server + SSDT** | Database | Enterprise-grade relational database; SSDT (SQL Server Data Tools) provides a version-controlled schema. The schema model targets SQL Server 2019 or later |
| **xUnit 2.9.3 + Moq 4.20.72 + FluentAssertions 8.11.0** | Testing | Most popular .NET test stack; FluentAssertions for readable assertions; Moq for lightweight mocking |
| **Otp.NET 1.4.1** | TOTP two-factor | Lightweight RFC 6238 implementation for time-based one-time passwords |
| **Google.Apis.Auth 1.76.0** | External authentication | Official Google library for ID token validation |
| **MailKit 4.18.0** | Sending email | SMTP delivery for verification, password-reset and notification email |
| **Fluid.Core 2.40.0** | Email templating | Renders the Liquid templates that live in the database, inside a sandbox so a template cannot reach application state |
| **AngleSharp 1.11.1** | Checking an email | Reads a finished email the way a browser does, so that a code or a link in it is found wherever it stands |
| **SkiaSharp 4.152.1** | Image processing | Resizes and re-encodes uploaded avatars and logos |
| **MaxMind.GeoIP2 6.1.0** | Approximate sign-in location | Reads a local GeoLite2 city database. **Off by default and no database file ships** — see [§3.4](#34-configuration-reference) |
| **Asp.Versioning.Mvc 10.2.1** | Version management | URL-based versioning (`/api/v1/`) for clear API evolution without breaking existing consumers |
| **Microsoft.AspNetCore.OpenApi 10.0.13** | API description document | Produces `/openapi/v1.json`, **in the Development environment only** |

**Front end (`Auth_UI/`).** These are the versions declared in `package.json`. They are ranges, not pins: the repository fixes exact resolutions in `pnpm-lock.yaml` (lockfile version `9.0`) rather than in `package.json`.

| Technology | Declared | Purpose |
|---|---|---|
| **React** + **React DOM** | `^19.3.0` | The user-interface runtime for both applications |
| **Vite** | `^8` | Development server and production bundler |
| **TypeScript** | `~6` | Type checking across every app and package |
| **Tailwind CSS** + `@tailwindcss/vite` | `^4` | Styling |
| **shadcn/ui on the `radix-ui` base** | `radix-ui ^1.6.7` | The component library in `packages/ui`, using the `radix-luma` style |
| **lucide-react** | `^1.47.0` | The only icon library |
| **react-router-dom** | `^7.18.4` | Routing in both applications |
| **@tanstack/react-query** | `^5.103.2` | Caching and refetching of server data |
| **@tanstack/react-table** | `^8.21.3` | The shared sortable, filterable data table |
| **react-hook-form** + **zod** | `^7.88.0` / `^4.6.5` | Forms and their validation rules |
| **i18next** + **react-i18next** | `^26.4.2` / `^17.0.15` | The 7 display languages |
| **openapi-fetch** + **openapi-typescript** | `^0.17.0` / `^7.13.0` | The typed API client, generated from the API's own OpenAPI document |
| **sonner** | `^2.0.8` | Toast notifications |
| **recharts** | `3.10.1` (exact) | Dashboard charts in the console |
| **vitest** + Testing Library | `^4.1.11` | Unit tests |
| **@playwright/test** | `^1.63.0` | End-to-end browser tests |

**Not used here.** Each of the following is a reasonable guess about a system of this shape, and each is absent from this repository. If you read otherwise anywhere, that text is out of date.

- **Blazor** — the administrator interface is a React application. There is no `.razor` file in the repository.
- **Entity Framework Core** — not referenced by any project. Persistence is Dapper over hand-written SQL. (Entity Framework appears in this guide only as the comparison that explains why Dapper was chosen.)
- **Swagger / Swashbuckle** — no Swagger user interface exists in any environment. The OpenAPI document comes from .NET 10 itself and is served only in Development.
- **Redis** or any distributed cache — caching is in-process only.
- **Docker** and **Kubernetes** — there is no Dockerfile, compose file or manifest. Deployment is to IIS.
- **RabbitMQ** or any message broker — the integration-event publisher that exists is a no-op that sends nothing anywhere.
- **SignalR** — there is no real-time channel.
- **Azure Key Vault** — there are exactly three secret storage modes: `PlainText`, `Certificate`, `Dpapi`.
- **MongoDB** — SQL Server is the only datastore.
- **A continuous-integration pipeline** — `.github/workflows/` exists and is empty. Nothing builds, tests or deploys automatically.

---

## 2. Prerequisites

Install the five tools in §2.1 before you start, then the certificate in §2.2. Each row gives the command that tells you whether you already have it; run those from any directory.

### 2.1 Required

| Requirement | How to check you have it | Why you need it |
|---|---|---|
| **.NET 10 SDK** | `dotnet --version` prints a version starting with `10.` | Every C# project in `Auth/` targets `net10.0`. The repository has no `global.json`, so the highest installed SDK is used — having .NET 8 or 9 alongside it is fine. [Download](https://dotnet.microsoft.com/download/dotnet/10.0) |
| **SQL Server** | The `SQL Server (SQLEXPRESS01)` service appears in the Windows Services list. If you also have the `sqlcmd` tool, `sqlcmd -S localhost\SQLEXPRESS01 -Q "SELECT @@VERSION"` prints a version banner | The only datastore. Express or Developer edition is enough. The schema targets SQL Server 2019 or later. The instance name matters — see [§3.2](#32-database-setup) |
| **Visual Studio with SQL Server Data Tools (SSDT)**, or **MSBuild.exe with SSDT** | Open `Auth/Auth_DB/Auth_DB.sqlproj` in Visual Studio without an error dialog | The **only** way to build the database package. The `dotnet` command-line tool cannot build this project — see [§3.1](#31-clone-and-build). This is not optional; without it you cannot create the database |
| **Node.js** | `node --version` | Runs the build tooling for the two web applications |
| **pnpm** | `pnpm --version` | The package manager the `Auth_UI/` workspace is built around. Install it with `npm install -g pnpm` if `npm` is available, or follow [pnpm's installation page](https://pnpm.io/installation) |

**About the Node.js and pnpm versions.** This repository does not declare them. There is no `engines` field, no `packageManager` field, no `.nvmrc` file and no continuous-integration configuration to copy a version from. What does constrain you:

- **The floor its dependencies accept is Node `^20.19.0 || ^22.13.0 || >=24`.** In plain terms: Node 20.19 or later within the 20 line, 22.13 or later within the 22 line, or any version 24 and above. That range is declared by the installed packages themselves, not by this repository.
- **The lockfile is `lockfileVersion: '9.0'`.** Any pnpm release that reads a version 9.0 lockfile will install this workspace. `pnpm install` tells you if yours cannot.
*In code:* `Auth_UI/pnpm-lock.yaml`, first line.

### 2.2 Required before sign-in works in a browser

| Requirement | How to check you have it | Why you need it |
|---|---|---|
| **A development HTTPS certificate, exported as PEM** | The files named by `DEV_HTTPS_CERT` and `DEV_HTTPS_KEY` exist on disk | Both web applications must serve HTTPS, matching the API. If they serve plain HTTP, Chrome silently discards the identity-provider session cookie and sign-in loops forever with no error message anywhere. [§3.6b](#36b-install-and-run-the-two-web-applications) shows the one command that creates it |

You can install everything else and still be unable to sign in without this. It is listed separately for that reason, not because it is less important.

### 2.3 Required only for a specific secret storage mode

The system stores its cryptographic keys in one of three ways, chosen by `SecretManagement:StorageMode`. Which extra prerequisites you need depends entirely on which mode you run. [§3.3](#33-first-startup-and-secret-generation) explains the modes themselves.

| Mode | Extra prerequisite | Notes |
|---|---|---|
| **`PlainText`** | None | This is what the committed development configuration uses, and it runs on Windows, Linux and macOS alike. If you are following this guide on your own machine, this is your mode and you need nothing extra |
| **`Certificate`** | An X.509 certificate as a `.pfx` file, and its password | **Runs anywhere .NET 10 runs.** It is not Windows-only. This is the shipped default for real deployments |
| **`Dpapi`** | **Windows** | Data Protection API (DPAPI) is a Windows feature. Keys are bound to that machine and that account, so this mode does not survive a server move |

### 2.4 Optional

| Tool | How to check you have it | What it gives you |
|---|---|---|
| **SqlPackage** | `sqlpackage /version` | A command-line alternative to publishing the database from inside Visual Studio. It is a separate download and is frequently **not** already on your `PATH` |
| **Postman** | The application opens | A request collection ships at `Auth/Auth_API/Postman/AuthSystem.postman_collection.json` (path is from the repository root). It covers 103 requests, about half of the endpoints, and its `baseUrl` variable is set to a port nothing in this repository listens on — change `baseUrl` to `https://localhost:5101` before your first request |

---

## 3. Getting Started

### 3.1 Clone and Build

**Step 1 — clone the repository.** Run this from whichever folder you keep your code in. Replace `<repository-url>` with the actual clone URL.

```bash
git clone <repository-url>
```

**You should see:** git print `Resolving deltas: 100%`, then return to the prompt. It creates a new folder whose name comes from the repository URL — this guide calls it `AuthSystem/`, but yours may differ.

**Step 2 — move into the back-end folder.** Run this from the folder git just created.

```bash
cd Auth
```

The rest of §3.1 runs from this `Auth/` folder. Every later step names its own directory, and they are not all the same one — §3.6 runs from `Auth/Auth_API/` and §3.6b runs from `Auth_UI/`.

**Step 3 — build the two programs you will run.**

```bash
dotnet build Auth_API/Auth_API.csproj
```

```bash
dotnet build API_Gateway/API_Gateway.csproj
```

**You should see:** for each, a line ending `-> ...\bin\Debug\net10.0\Auth_API.dll` (or `API_Gateway.dll`), then `Build succeeded.` with `0 Error(s)`.

**Do not run `dotnet build Auth.sln`. It fails, and it is not your fault.** The solution file includes the database project `Auth_DB`, which is an older-style SQL Server Data Tools (SSDT) project that only Visual Studio's MSBuild can build. The `dotnet` command-line tool cannot load its build targets, so the whole solution build is reported as failed even though every C# project inside it compiled successfully. This is the exact output:

```text
Auth_DB.sqlproj : warning NU1503: Skipping restore for project '...\Auth_DB.sqlproj'.
  The project file may be invalid or missing targets required for restore.
Auth_DB.sqlproj(56,3): error MSB4278: The imported file
  "$(MSBuildExtensionsPath)\Microsoft\VisualStudio\v$(VisualStudioVersion)\SSDT\Microsoft.Data.Tools.Schema.SqlTasks.targets"
  does not exist and appears to be part of a Visual Studio component. This file may require
  MSBuild.exe in order to be imported successfully, and so may fail to build in the dotnet CLI.
Build FAILED.   1 Warning(s)   1 Error(s)
```

If you see that, nothing is broken. Build the two `.csproj` files above instead, and build the database project from Visual Studio as described in §3.2.
*In code:* the failing import is at `Auth/Auth_DB/Auth_DB.sqlproj:56`; `Auth/Auth.sln` puts that project in the default build set.

### 3.2 Database Setup

**There is exactly one supported path: build the database package and publish it.** The package is a `.dacpac` file — a Data-tier Application Package, which is a single file containing the whole schema. Publishing it creates the tables *and* runs the post-deployment script, and that script is what creates the roles, the permissions and the administrator account. A database with tables but no post-deployment run is a database nobody can sign in to.

There is no Entity Framework migration path here. `dotnet ef database update` does not apply to this repository.

**Step 1 — decide the instance and database name, or match the committed one.** The development configuration in git points at a specific SQL Server instance and a specific database:

```text
Data Source=localhost\SQLEXPRESS01;Initial Catalog=AuthSystem;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=true
```

That means a **named** instance called `SQLEXPRESS01` — not the default instance, and not `.\SQLEXPRESS` — holding a database literally named `AuthSystem`, reached with your Windows login. You have two choices, and you must make one of them now:

- **Match it.** Publish to an instance named `SQLEXPRESS01` and a database named `AuthSystem`. Nothing else to configure.
- **Override it.** Publish wherever you like, then create the file `Auth/Auth_API/appsettings.Development.local.json` and put your own connection string in it. That file is ignored by git, it layers on top of the committed development settings, and §3.5 explains the layering.

*In code:* `Auth/Auth_API/appsettings.Development.json`, key `ConnectionStrings:AuthDb`.

**Step 2 — open the solution in Visual Studio.** Double-click `Auth/Auth.sln`. You need the SQL Server Data Tools component installed; §2.1 covers that.

**Step 3 — build the database project.** In Solution Explorer, right-click the `Auth_DB` project and choose **Build**.

**You should see:** the Output window end with `Build succeeded`, and a new file at `Auth/Auth_DB/bin/Debug/Auth_DB.dacpac`. That `bin` folder is ignored by git, which is why a fresh clone has no `.dacpac` until you do this.

**Step 4 — create a publish profile.** Right-click `Auth_DB` and choose **Publish**. A dialog opens with an empty target.

**There is no publish profile in the repository to open.** All publish profiles (`*.publish.xml`, `*.pubxml`) are git-ignored, so they exist only on the machine that created them. Yours is a new one you are about to create, and it will not be committed either.

**Step 5 — set the target and publish.** In the publish dialog:

1. Click **Edit…** next to the target database connection.
2. Set the server name to `localhost\SQLEXPRESS01` (or your own instance from Step 1).
3. Choose **Windows Authentication**.
4. Set the database name to `AuthSystem` (or your own from Step 1). If it does not exist yet, type the name anyway — publishing creates it.
5. Click **Save Profile As…** so you do not have to retype this. Save it anywhere; git will ignore it.
6. Click **Publish**.

**You should see:** the Data Tools Operations window report `Publish` succeeded, with `Created admin user with NO password - run Auth_Setup and apply the UPDATE it prints` among the messages printed by the post-deployment script.

**If you prefer the command line**, the equivalent is `SqlPackage /Action:Publish` pointed at the `.dacpac` from Step 3. SqlPackage is a separate download and is often not on your `PATH` — see §2.4.

#### What publishing actually creates

**The schema: 52 tables in 6 groups.** Authentication 7, Core 11, Notifications 6, Organizations 7, Security 16, System 5. Also 9 stored procedures, of which only 4 are ever called by the application — the rest of the data access is inline SQL.

**The seed data that runs:**

| What | How many |
|---|---|
| Roles | 8 — `super-admin`, `admin`, `user-manager`, `auditor`, `user`, `org-owner`, `org-admin`, `org-member` |
| Permission rows | One for every code the API enforces, plus the global `*` and one wildcard per area |
| Users | 2 — the administrator you will sign in as, and an inactive `system` account that cannot sign in |
| Notification types | 16 |
| Notification templates | 15, each with 7 language translations (105 translation rows) |
| Notification layouts | 1 |
| External auth providers | the Google and Apple rows, with Apple disabled |
| Privacy-policy versions, content and permissions | seeded |

**Every file in `Auth/Auth_DB/dbo/Scripts/SeedData/` runs.** The post-deployment script includes each one with `:r`, and every insert is guarded by `IF NOT EXISTS`, so publishing again adds what is missing and overwrites nothing. The seed describes the current state, not a history: how a change to seeded data reaches an existing database, and how to upgrade a database created before commit `8ae40fbe`, are in `Auth/Auth_DB/README.md`. Which seeded role holds which code is in section [11](#11-permission-matrix).
*In code:* `Auth/Auth_DB/dbo/PostDeployment/Script.PostDeployment.sql` — its `:r` lines are the complete list of files that run.

### 3.3 First Startup and Secret Generation

You never run a key-generation command. The first time the API starts it mints the cryptographic material it needs and writes it somewhere it can read back on the next start. This section says what it mints, where that lands, and what the log looks like when it worked.

**Four secrets are generated, not three.**

| Secret | Purpose | Can it be rotated? |
|---|---|---|
| **RSA key pair** | Signs JSON Web Tokens (JWTs) with the RS256 algorithm | Yes. Rotating invalidates every access token already issued |
| **Refresh-token HMAC key** | Hashes refresh tokens before they are stored, so a database dump alone cannot replay them | Yes. Rotating logs everyone out |
| **Gateway token** | Proves to the API that a request came through the API Gateway. Written under two configuration keys — `Gateway:ExpectedToken` for the API and `Gateway:Token` for the gateway — holding the same value | Yes, but the API and the gateway must be updated together |
| **Account-deletion identifier HMAC key** | Hashes the email addresses of deleted accounts so they stay reserved without being stored in the clear | **No. This key is permanent.** Every existing reservation is tied to it; replacing it silently orphans all of them |

*In code:* `Auth/Auth.Shared/Configuration/PlainTextSecretInitializer.cs`, method `EnsureSecrets`.

#### The three storage modes

| Mode | Where keys live | Protected by | Use when |
|---|---|---|---|
| **`PlainText`** | Readable JSON in an `appsettings` file — see below | File permissions only | Local development, and any quick cross-platform start |
| **`Certificate`** | An encrypted `secrets.dpapi` file | An X.509 certificate you own, so the file survives a server move | Shared hosting; servers that may be rebuilt or migrated |
| **`Dpapi`** | An encrypted `secrets.dpapi` file | The Windows Data Protection API, bound to this machine and this account | A Windows box you fully control and will not move |

**Which mode is active is not obvious, so here are all three facts.** The C# class's own fallback, if the key is missing everywhere, is `PlainText`. The committed base file `Auth/Auth_API/appsettings.json` sets `Certificate` — that is the shipped default for a real deployment. The committed development file `Auth/Auth_API/appsettings.Development.json` explicitly sets `PlainText`, because no developer has the certificate and `Certificate` mode would abort startup. So on your own machine you are in `PlainText` mode, deliberately.

#### Where PlainText keys are actually written — read this before you change anything

**They go to `appsettings.{Environment}.local.json`, next to the running application.** In Development that is `Auth/Auth_API/appsettings.Development.local.json`. That file is git-ignored, and it layers on top of the committed development settings so the next start reads the keys back instead of generating new ones.

**Do not point `SecretManagement:PlainTextTargetFile` at `appsettings.Production.json`.** That was the original fixed default and it was removed because it broke twice. Two separate failures came from it: in Development, `appsettings.Production.json` is not part of the loaded configuration, so every run generated fresh keys and invalidated every token issued before the restart; and it quietly seeded the Production configuration file with plaintext development keys — which is the exact state the production start-up guard refuses to boot on. If plaintext key material is found in Production configuration, the API stops with:

```text
Refusing to start: plaintext secret(s) [Jwt:PrivateKeyPem, ...] were found in the Production
configuration. The JWT signing key and the refresh-token HMAC key must never be stored in
plaintext in appsettings.
```

*In code:* `Auth/Auth.Shared/Configuration/PlainTextSecretInitializer.cs`, method `ResolveTargetFile`; the guard is `Auth/Auth_API/Common/ProductionSecretGuard.cs`.

#### Where Certificate and Dpapi keys are written

- **The secrets file:** the path in `SecretManagement:SecretFilePath`. When that key is empty, the default is `%LOCALAPPDATA%\AuthSystem\Secrets\secrets.dpapi`.
- **The Data Protection key ring** that encrypts that file: the path in `DataProtection:KeyPath`. When empty, the default is `%ProgramData%\AuthSystem\Keys`.

#### When generation fires — it differs by mode

**In `PlainText` mode, any missing secret is generated on any start** while `AutoGenerateKeys` is `true`. If all four are already present, nothing happens.

**In `Certificate` and `Dpapi` mode, generation happens on the first start only.** The condition is that the secrets file does not yet exist. Once it exists the keys are loaded and never regenerated — even if one of them reads empty. That restriction is deliberate, and the reasoning is worth understanding: a blanket top-up would re-mint whichever secret happened to read empty after a restored backup, a renamed property or a changed file path, invalidating every issued token or leaving the gateway holding a token the API no longer accepts. The code calls that "a total outage that repeats on every restart".

There is exactly one exception. The permanent account-deletion identifier key was added after that file format existed, so an existing secrets file missing only that key gets it topped up — logged at Warning level, and checked against the deletion registry before it is written, because minting a new one over existing reservations would orphan them.
*In code:* `Auth/Auth_API/Program.cs`, the block that begins `Auto-generate keys on FIRST startup ONLY`.

**Every generation path asks the database first.** The plain-text generator, the first start of the secrets file, the identifier-key top-up and the password pepper each count the rows written under the key they are about to replace — live refresh tokens and SSO sessions, webhook keys in use, pending invitations, active machine keys, account-deletion reservations, peppered hashes — before anything is written. Outside Development any such row refuses the start with `Refusing to generate …`; a placeholder connection string, an unreachable database or a missing table refuses too, because the claim cannot be checked. **In Development generation goes ahead**, with a Warning that lists what the new keys orphan, so a fresh clone pointed at a shared database still starts. The seeded System user and administrator are not among those rows, so a brand-new database generates everywhere.
*In code:* `Auth/Auth_API/Common/KeyRegenerationGuard.cs`.

#### What a good first run prints

Three lines, in this order:

```text
[HH:mm:ss INF] Generated plain-text secrets: Jwt:PrivateKeyPem, Jwt:RefreshTokenHmacKeyPlain, Gateway:ExpectedToken, AccountDeletion:IdentifierHmacKeyPlain
[HH:mm:ss INF] JWT Public Key (for external validation):
-----BEGIN PUBLIC KEY----- ...
[HH:mm:ss INF] Starting Auth API...
```

**And what a bad one prints.** If the keys were generated but could not be saved to disk, you get this warning. The API will run, but every restart mints new keys and logs everyone out, so fix the file permissions before going further:

```text
[HH:mm:ss WRN] Generated secrets are active for this run but were NOT saved to disk. They will be
regenerated on restart (invalidating existing tokens) until this is fixed.
```

#### After the first run

Set `SecretManagement:AutoGenerateKeys` to `false` once the keys exist. From then on, a missing secret makes the application fail loudly at startup instead of silently minting a replacement — which would invalidate every issued token and log everyone out.

To rotate a key or supply your own, use the [Secrets Admin API](#512-secrets-admin). **The import endpoints work only in `Certificate` and `Dpapi` mode.** In `PlainText` mode they refuse with HTTP 409 and the error code `Secret.ImportNotSupportedInPlainText`.

> **Deploying to production?** Storage-mode setup, the API Gateway, BYOK / server migration, and the password pepper & breached-password check are covered end-to-end in **[PRODUCTION_DEPLOYMENT_GUIDE.md](PRODUCTION_DEPLOYMENT_GUIDE.md)**.

### 3.4 Configuration Reference

The base configuration file is `Auth/Auth_API/appsettings.json`. It is 291 lines and holds about two dozen top-level sections. **Every JSON block below is copied from that file as committed**, so what you see is what a fresh clone has — placeholders and all. The sections you will not touch on a first run are listed at the end of this section rather than expanded.

Two conventions in that file are worth knowing before you read it:

- **Keys beginning with an underscore are comments.** JSON has no comment syntax, so `"_comment"`, `"_jwt_comment"` and similar keys carry the explanation. Nothing reads them.
- **`{{DOUBLE_BRACE}}` values are placeholders you must replace.** They are not defaults. A real value for `{{JWT_ISSUER_URL}}` looks like `https://auth.example.com`.

Throughout this guide a setting is written with colons between its levels: `Jwt:Issuer` means the `Issuer` key inside the `Jwt` object.

#### ConnectionStrings

```json
{
  "ConnectionStrings": {
    "AuthDb": "ConnectionStrings__AuthDb"
  }
}
```

**That value is not a mistake and it is not a connection string.** It is the *name of an environment variable*, left there as a deliberate placeholder so that a server which forgot to supply a real connection string fails immediately instead of failing later. If you start the API with that value still in place, it refuses to boot:

```text
Refusing to start: the AuthDb connection string is still the placeholder
'ConnectionStrings__AuthDb' from appsettings.json
```

For development you do not need to touch this: `appsettings.Development.json` already overrides it with the local string shown in [§3.2](#32-database-setup).
*In code:* `Auth/Auth_API/Common/ConnectionStringGuard.cs`.

#### JWT Settings

```json
{
  "Jwt": {
    "Issuer": "{{JWT_ISSUER_URL}}",
    "Audience": "{{JWT_AUDIENCE_URL}}",
    "AccessTokenLifetimeMinutes": 15,
    "RefreshTokenLifetimeDays": 7,
    "KeyId": "auth-key-1",
    "RotateRefreshTokens": true,
    "ClockSkewSeconds": 60,
    "PrivateKeyPath": "",
    "PrivateKeyPem": "",
    "PrivateKeyEncrypted": ""
  }
}
```

| Field | Description |
|---|---|
| `Issuer` | The token's `iss` claim, identifying who issued it. Replace the placeholder with your own origin, for example `https://auth.example.com` |
| `Audience` | The token's `aud` claim, identifying who the token is for. Replace the placeholder the same way |
| `AccessTokenLifetimeMinutes` | How long an access token stays valid. The file sets 15 |
| `RefreshTokenLifetimeDays` | How long a refresh token stays valid. The file sets 7. **This is the value that actually determines how long a session lives** — see the `Session` block below |
| `KeyId` | The `kid` of the one signing key a deployment has before its first signing keyring change saves the ring (S12). Read from this file or the environment only: it is no longer a system setting. Every key staged through the keyring is named by its RFC 7638 thumbprint instead |
| `RotateRefreshTokens` | When `true`, using a refresh token issues a new one and retires the old one |
| `ClockSkewSeconds` | How far apart two servers' clocks may be before a token is judged expired |
| `PrivateKeyPath` | A file to read the signing key from. Empty means the key comes from the secret store instead |
| `PrivateKeyPem` | The signing key inline, in plain text. Only ever populated by `PlainText` mode, and only in the git-ignored local file |
| `PrivateKeyEncrypted` | An encrypted form of the signing key, used by `Certificate` and `Dpapi` mode |

**`Jwt:PublicKeyPem` is inert — do not set it.** Of the JWT keys, the secret layer maps only `Jwt:PrivateKeyPem` and `Jwt:RefreshTokenHmacKeyPlain` into configuration; `Jwt:PublicKeyPem` is not on its list, and no code anywhere reads that key. The public key is derived from the private key at runtime, so a value you place there is never read. ([4.6](#46-secret-management) lists every key the secret layer does fill.)
*In code:* `Auth/Auth.Shared/Configuration/DpapiSecretConfigurationProvider.cs`; derivation at `Auth/Auth.Infrastructure/Authentication/JwtTokenService.cs`.

#### Password Policy

```json
{
  "Password": {
    "MinimumLength": 8,
    "RequireUppercase": true,
    "RequireLowercase": true,
    "RequireDigit": true,
    "RequireSpecialCharacter": true,
    "HistoryCount": 3,
    "MaxFailedAttempts": 5,
    "LockoutDurationMinutes": 15,
    "ConsecutiveFailureLimit": 100,
    "ConsecutiveFailureMode": "Enforce",
    "Argon2MemorySize": 19456,
    "Argon2Iterations": 2,
    "Argon2Parallelism": 1,
    "SaltSize": 16,
    "HashSize": 32,
    "Pepper": { "Enabled": false },
    "BreachedPasswordCheck": {
      "Enabled": true,
      "Mode": "Enforce",
      "FailOpen": true,
      "RejectThreshold": 1,
      "TimeoutMs": 2000
    }
  }
}
```

| Field | Description |
|---|---|
| `MinimumLength` | Minimum password length. The file sets **8**, and so does the code's fallback if the key is missing entirely. The console accepts **6 to 128** — 6 is the floor the whole stack honours, not a recommendation. OWASP recommends 12 or more |
| `HistoryCount` | Number of previous passwords to prevent reuse |
| `MaxFailedAttempts` | Wrong passwords before a lock — counted per account for the lock itself, and separately per client address, so an address that keeps failing is refused even while the account is open |
| `LockoutDurationMinutes` | Account lockout duration after max failed attempts |
| `ConsecutiveFailureLimit` | Consecutive wrong passwords after which the account stays locked with no expiry until the password is reset or changed, the owner signs in with it from a familiar source, or an administrator unlocks it (10–100, default 100; there is no "off") |
| `ConsecutiveFailureMode` | `Enforce` applies the limit; `Legacy` is the hot rollback for the first 16 days after X12 only: no new hard lock, a lapsed lock restarts the count, no ceiling on accounts pending deletion |
| `Argon2MemorySize` | Memory cost in KB (19456 = ~19 MB, OWASP 2024 recommended) |
| `Argon2Iterations` | Time cost (number of iterations) |
| `Argon2Parallelism` | Thread count for hashing |
| `Pepper.Enabled` | Mix a server-side secret into every Argon2id hash (defense-in-depth against a DB-only breach). Key material is auto-provisioned into the active secret store; **back it up like the JWT keys — losing it permanently locks out all peppered users.** |
| `BreachedPasswordCheck` | Reject or warn on known-breached passwords via the keyless HIBP Pwned Passwords range API (k-anonymity). `Mode`: `Enforce` rejects, `Warn` allows but returns an `X-Password-Warning` header. `FailOpen` allows the change if HIBP is unreachable or slower than `TimeoutMs` (100–30000 ms, read per call). Every field is hot: a value saved in the console applies to the next request. Needs outbound HTTPS to `api.pwnedpasswords.com`; the startup log states the posture and whether HIBP answers. |

> `Pepper` is **opt-in** (default `false`); `BreachedPasswordCheck` is **on by default** for new passwords; Argon2id hashing itself is always on. See [PRODUCTION_DEPLOYMENT_GUIDE.md §F](PRODUCTION_DEPLOYMENT_GUIDE.md) for migration and rotation details.

**There is no password-expiry setting.** A `Password:ExpirationDays` key used to exist and was removed, because nothing ever computed a password's age. The `Users.PasswordExpiresUtc` database column still exists but is never given a value, so no password ever expires. If you need forced rotation, it is a feature to build, not a setting to turn on.
*In code:* the removal is recorded in a comment in `Auth/Auth.Application/Configuration/PasswordSettings.cs`.

#### Gateway Settings

```json
{
  "Gateway": {
    "TokenHeaderName": "X-Gateway-Token",
    "ValidationEnabled": true,
    "ExemptPaths": [
      "/.well-known/",
      "/health",
      "/ready",
      "/swagger",
      "/openapi",
      "/uploads/"
    ]
  }
}
```

| Field | Description |
|---|---|
| `ValidationEnabled` | When `true`, every request must arrive with the gateway header. The committed development file sets this to `false` so you can call the API without running the gateway |
| `TokenHeaderName` | The header name carrying the gateway token |
| `ExemptPaths` | Path prefixes that skip the check. Six entries, not five |

**Why `/uploads/` is exempt.** Uploaded avatars and logos are served as static files, and static-file serving is wired into the pipeline before the authorization stage. Without the exemption every image would be rejected.

**`/swagger` is vestigial — leave it, but do not go looking for it.** There is no Swagger user interface in this system, in any environment. The only API description document is at `/openapi/v1.json`, and that is served in the Development environment only.
*In code:* `Auth/Auth_API/Program.cs` wraps `app.MapOpenApi()` in a Development-only check.

#### Session Settings

```json
{
  "Session": {
    "LifetimeHours": 24,
    "ExtendOnActivity": true,
    "ExtensionHours": 1,
    "MaxConcurrentSessions": 0,
    "TerminateOldestOnMax": true,
    "IdleTimeoutMinutes": 30
  }
}
```

**Four of these six keys are read by nothing. Setting them changes nothing at all.** They are `LifetimeHours`, `ExtendOnActivity`, `ExtensionHours` and `IdleTimeoutMinutes`. The only places those names appear in the code are the property declarations themselves. A session's real lifetime is `Jwt:RefreshTokenLifetimeDays`, described above.

| Field | Does it do anything? | Description |
|---|---|---|
| `LifetimeHours` | **No** | Inert. Nothing reads it |
| `ExtendOnActivity` | **No** | Inert |
| `ExtensionHours` | **No** | Inert |
| `IdleTimeoutMinutes` | **No** | Inert |
| `MaxConcurrentSessions` | Yes | The maximum number of simultaneous sessions per user, counted across every application. **`0` means unlimited, and `0` is the shipped value** |
| `TerminateOldestOnMax` | Yes, when the cap is above 0 | `true` ends the user's least recently used sessions to make room. `false` **refuses the new sign-in instead**, returning the error `Session.MaxSessionsReached` |

*In code:* the enforcement is in `Auth/Auth.Application/Features/Authentication/Common/LoginResponseBuilder.cs`; the inert keys are declared in `Auth/Auth.Application/Configuration/SessionSettings.cs`.

#### Email Settings

```json
{
  "Email": {
    "SmtpHost": "{{SMTP_HOST}}",
    "SmtpPort": 587,
    "UseSsl": true,
    "Username": "{{SMTP_USERNAME}}",
    "Password": "Email__Password",
    "SenderEmail": "{{SENDER_EMAIL}}",
    "SenderName": "Auth System",
    "FrontendBaseUrl": "{{FRONTEND_BASE_URL}}",
    "OtpExpirationMinutes": 5,
    "ResetTokenExpirationMinutes": 30,
    "RateLimitWindowSeconds": 60,
    "MaxOtpRequestsPerWindow": 3,
    "Enabled": true,
    "MaxWrongCodesPerDay": 20
  }
}
```

| Field | Description |
|---|---|
| `SenderEmail`, `SenderName` | The From address and display name on every outgoing message |
| `Password` | Like the connection string, the committed value `Email__Password` is the *name of an environment variable*, not a password |
| `FrontendBaseUrl` | The origin that password-reset and verification links point at. **Required as an absolute URL whenever `Enabled` is `true`** |
| `OtpExpirationMinutes` | How long a one-time code stays valid. The file sets 5 |
| `ResetTokenExpirationMinutes` | How long a password-reset link stays valid. The file sets 30 |
| `MaxOtpRequestsPerWindow`, `RateLimitWindowSeconds` | How many one-time codes a single recipient may request, and over what period |
| `MaxWrongCodesPerDay` | How many wrong codes one address may enter in 24 hours at the steps that need no sign-in: sign-up, sign-in by code and recovery by code together (see `email-code/start`), confirming an address (see `verify-email`), and deleting an account from the public page (see `deletion/confirm`). Each of the three has a count of its own, and once it is reached the address's codes are refused at that step until the 24 hours have passed. 20 as shipped, 5–100 |
| `Enabled` | Master switch, `true` in the base file (Development turns it off). `false` means no mail is sent at all |

**`FrontendBaseUrl` will stop your startup if you get it wrong, and that is intentional.** With email on — the base file's default — an empty, relative or still-placeholder (`{{FRONTEND_BASE_URL}}`) value fails configuration validation immediately:

```text
Email:FrontendBaseUrl must be an absolute URL when Email:Enabled is true.
```

The check exists because without it, every reset and verification link in every email would be silently relative — that is, dead — and nobody would find out until a user complained.

> **Note:** Keep the real SMTP password out of `appsettings.json`. Supply it through the `Email__Password` environment variable, or store it in the encrypted secret store (`Certificate` and `Dpapi` modes).

#### Passkeys Settings

```json
{
  "Passkeys": {
    "Enabled": false,
    "RpId": "",
    "CodeSignInProofMinutes": 5
  }
}
```

| Field | Description |
|---|---|
| `Enabled` | The switch, `false` as shipped, read per request. While it is off every passkey endpoint answers **404**, the pages show no passkey control, and no rule demands a passkey or leans on one: a live passkey is no usable factor then (off means off, [5.3b](#53b-passkeys)), and nothing is revoked. **Switch it on only after the steps in the production guide's passkey section** (the privacy text, the RP ID, the recycle, a real device): the release ships it off, and nothing switches it on for you |
| `RpId` | The relying party ID every passkey is bound to: the registrable domain both first-party apps share (`example.com` when they are `console.example.com` and `accounts.example.com`), or `localhost` on a developer machine. Read once at start-up: a change needs an application-pool recycle. Never a public suffix such as `co.uk`: browsers refuse one, so nobody could add a passkey. Empty means passkeys cannot run, and also that no live passkey counts as a factor: the security posture logs `passkey.rpid-mismatch` at Critical while any exists, whatever the switch says |
| `CodeSignInProofMinutes` | How long a sign-in by emailed code also stands for the code a first passkey asks for, and the next one of an ordinary account whose only factor is a passkey (OI-280 PR B, OI-358 B): **5** as shipped, **1 to 15**, read per request, and a value outside the range is brought inside it (0 reads as 1, 99 as 15). Within that time, a session that proved the mailbox with an emailed code (its sign-in by code, or a code given in place in the window) adds such a passkey without a second code; past it, the code is emailed as before ([5.3b](#53b-passkeys)). It never covers an account that holds a platform permission, which is asked for the code every time (D-160-1). The re-authentication window (`TwoFactor:ReauthenticationMaxAgeMinutes`) stays the outer limit, so a window of 5 with 15 here acts as 5, and a session that has not proved the account's password gives it first. **Its price** (owner decision D-S20-21): a session stolen within that time adds a passkey without the second code. If it has not proved the account's password yet, the thief must give it first; if it has (a password sign-in whose second step was the emailed code, a registration that set a password, the password given in the window), or the account has none, nothing more. The notice email and the 72-hour revocation remain. Shorter is safer, longer is easier |

**Passkeys run only when the switch is on and the configuration allows them.** The RP ID must be a host name (never a URL, an address or a port); every origin in `IdentityProvider:FirstPartySpaOrigins` must be a bare `https` origin whose host is the RP ID or a subdomain of it; the passkey tables must be deployed; and no live passkey may be bound to another RP ID. Otherwise the endpoints answer 404 and, while the switch is on, the security posture logs `passkey.configuration` at Critical with the reason. Live passkeys of another RP ID are also logged as `passkey.rpid-mismatch` (Critical) whatever the switch says.

**The RP ID is permanent in practice.** A passkey made under one RP ID never works under another, so a changed value is refused while live passkeys carry the old one. To move a deployment to another domain: announce it and ask people to add another way to sign in; run `dotnet run --project Auth/Auth_Setup -- --retire-passkey-rp-id <old RP ID>` and execute the statement it prints against the database (one transaction; one audit row per retired passkey, reason `rp-id-move`); then set the new `RpId` and recycle. The decision and its alternatives: `docs/adr/0006-passkey-rp-id.md`.

**All three are in the console** (S20 PR C; `CodeSignInProofMinutes` since OI-280 PR B): Platform settings › System settings › **Passkeys**, in the Security group, all three marked high-impact. `Enabled` and `CodeSignInProofMinutes` take effect at once; `RpId` is restart-required, so a saved value shows as pending until the application pool recycles, and the API reads it at start-up only after the database layer joined the configuration (a value saved in the console is the one it boots with). The console refuses two `RpId` values, both as `SystemSettings.InvalidFieldValue`, with the reason in a message that stays until it is dismissed (the reason is in English, as every rule of this page; no field is marked): one that is neither empty nor a host name covering every effective first-party origin, and **any new value, the empty one included, while a live passkey is bound to another RP ID**, whose sentence names `Auth_Setup --retire-passkey-rp-id`. The reset of the section is held by the same second rule. A later change of `IdentityProvider:FirstPartySpaOrigins` that the RP ID does not cover is not refused: the posture switches passkeys off (`passkey.configuration`, Critical) until the two agree again.
*In code:* `Auth/Auth.Application/Configuration/PasskeySettings.cs`, `Auth/Auth.Application/Features/Passkeys/Common/PasskeyConfiguration.cs`, `Auth/Auth.Application/Features/Passkeys/Common/PasskeyFeature.cs`; the console's rules in `Auth/Auth.Application/Features/SystemSettings/Common/SystemSettingsValueValidator.cs` (the static one) and `Auth/Auth.Application/Features/Passkeys/Common/PasskeyRpIdChange.cs` (the live-passkey one, asked by the update and reset handlers before they write).

#### External Authentication

```json
{
  "ExternalAuth": {
    "Google": {
      "Enabled": true,
      "ClientId": "{{GOOGLE_CLIENT_ID}}"
    },
    "Apple": {
      "Enabled": false,
      "ServicesId": "{{APPLE_SERVICES_ID}}",
      "TeamId": "{{APPLE_TEAM_ID}}",
      "KeyId": "{{APPLE_KEY_ID}}"
    },
    "AvatarImport": {
      "Enabled": true,
      "TimeoutMs": 3000,
      "MaxBytes": 2097152
    }
  }
}
```

**Google.** The client ID is a public value, not a secret. The Google client *secret* is needed, and it is a secret: the apps' "Continue with Google" button uses Google's authorization-code method, so the API exchanges the one-time code Google sends back for the ID token, with that secret and the sign-in's PKCE verifier (`POST /api/v1/auth/external/google/code`). Never write it in this file: set it on the console's **Secrets** page (`GoogleClientSecret`, encrypted), or, in Development, as `ExternalAuth:Google:ClientSecret` in the git-ignored `appsettings.Development.local.json`. Production refuses to start with it in plaintext configuration. The OAuth client at Google must list `https://<app origin>/google-callback.html` for each of the two apps among its **Authorized redirect URIs** (in Development, `https://localhost:5173/google-callback.html` and `https://localhost:5174/google-callback.html`). Validating the ID token still reads only the client ID.

**Apple.** Disabled in the committed file. Turning it on takes more than flipping `Enabled`: you need the Apple Developer prerequisites (a Services ID, a verified domain with return URLs, and a `.p8` signing key), the private key must be provisioned into the secret store as `AppleSigningKeyPem` rather than written here, **and** the seeded `apple` row in the `ExternalAuthProviders` database table must be switched to `IsEnabled = 1`. The `google` row is seeded enabled; the `apple` row is seeded disabled.

**AvatarImport.** On a user's first external sign-in, if they have no picture yet, their provider profile picture is copied into this system's own image storage. It is copied rather than linked because the content-security policy names only this origin for images, so a remote provider URL would fail to load and fall back to initials. Set `Enabled` to `false` on a server with no outbound HTTP access.

**The sign-in nonce.** Not a setting. A Google or Apple sign-in, and pending-deletion recovery by provider, must carry a nonce this server issued to this browser (`POST /api/v1/auth/external-nonce`, backed by an HttpOnly `SameSite=Lax` cookie, `auth_extnonce`); the shipped apps fetch it in each click. The nonce call takes only a first-party `Origin` (`[RequireFirstPartyOrigin]`, `403 Auth.FirstPartyOriginRequired` otherwise), so another site cannot replace the cookie of a sign-in under way. Nothing turns this check off (S10), so the apps and the API must be on the same site. A database that still holds an override for the removed `ExternalAuth:RequireNonce` is ignored. Each refusal writes one Warning, `External login rejected for provider … (reason …, client …, agent …)`, with the reason (`MissingNonce`, `MissingCookie` or `Mismatch`), the client address and the user agent (cut to 200 characters, control and format characters replaced).

#### CORS

Cross-Origin Resource Sharing (CORS) is the browser rule that decides which web origins may call this API. Get it wrong and the two web applications cannot talk to the API at all.

```json
{
  "Cors": {
    "AllowedOrigins": [
      "{{FRONTEND_ORIGIN_1}}",
      "{{FRONTEND_ORIGIN_2}}"
    ],
    "AllowCredentials": true
  }
}
```

**Never set `AllowedOrigins` to `["*"]`, in any environment, including your own machine.** It looks like a convenient shortcut and it silently breaks sign-in. The reason is specific: when the list contains `*`, the code takes a different branch that calls `AllowAnyOrigin()` and **never calls `AllowCredentials()`**. Without credentials allowed, the browser refuses to store the identity-provider session cookie. Sign-in appears to succeed, nothing is kept to prove it, and the authorize endpoint bounces straight back to the login page — an endless loop with no error message anywhere. Outside Development the wildcard is worse still: that branch is Development-only, so in any other environment a wildcard list produces a deny-all policy and every browser call fails.

**What to do instead: list every origin explicitly, with its scheme and port.** The committed development file lists all four combinations of `http`/`https` and ports `5173`/`5174` for exactly this reason — see [§3.5](#35-development-overrides). For production, list your real front-end origins.

**And in production, the list may not be empty.** Starting outside Development with no origins configured aborts the boot:

```text
CORS AllowedOrigins must be explicitly configured in production.
Set Cors:AllowedOrigins in appsettings.json
```

*In code:* `Auth/Auth_API/Common/DynamicCorsPolicyProvider.cs` holds the wildcard branch; the startup check is in `Auth/Auth_API/Program.cs`.

#### Rate Limiting

```json
{
  "RateLimiting": {
    "LoginPermitLimit": 20,
    "LoginWindowSeconds": 60,
    "PasswordResetPermitLimit": 10,
    "PasswordResetWindowSeconds": 60
  }
}
```

**This section is flat — there is no `General` bucket and no nesting.** It holds one entry per *named* policy that endpoints deliberately opt into. There are exactly two such policies: `login` (20 requests per 60 seconds) and `password-reset` (10 per 60 seconds).

**The API has no global rate limit, by design.** No default bucket applies to the other endpoints. A general policy that read `RateLimiting:PermitLimit`, `WindowSeconds` and `QueueLimit` used to exist and was deleted, because no endpoint ever opted into it. Those three keys no longer exist; if you find them referenced anywhere, that text is out of date. Broad throttling is the API Gateway's job, which is the next section.
*In code:* `Auth/Auth_API/Program.cs`, the rate-limiter registration block.

#### Gateway Rate Limiting

```json
{
  "GatewayRateLimiting": {
    "GlobalPermitLimit": 1000,
    "GlobalWindowSeconds": 60,
    "GlobalQueueLimit": 100,
    "AuthPermitLimit": 20,
    "AuthWindowSeconds": 60,
    "ApiPermitLimit": 100,
    "ApiWindowSeconds": 60,
    "AdminPermitLimit": 120,
    "AdminWindowSeconds": 60
  }
}
```

**These are the API Gateway's limits, living in the API's configuration file. That is not a mistake.** The gateway is a separate process and it cannot read the database, so it cannot pick up settings an administrator changed in the console. Instead it *pulls* these values from the API over an internal endpoint, `/api/v1/internal/gateway-settings`, which lets the console own them like any other setting.

The gateway applies four buckets: a global one across everything, then tighter ones for authentication routes, general API routes and administration routes.

**These values must stay identical to the `RateLimiting` section of `Auth/API_Gateway/appsettings.json`.** A test enforces it, so a change to one and not the other fails the build.
*In code:* `Auth/Auth_API.Tests/Configuration/GatewayRateLimitingParityTests.cs`.

#### Secret Management

```json
{
  "SecretManagement": {
    "StorageMode": "Certificate",
    "SecretFilePath": "",
    "PlainTextTargetFile": "",
    "AutoGenerateKeys": true,
    "EnableAdminApi": false,
    "RequiredPermission": "secrets.manage"
  }
}
```

**The shipped `StorageMode` is `Certificate`, not `PlainText`.** That is the value a real deployment needs. On your own machine `appsettings.Development.json` overrides it to `PlainText`, which is why a fresh clone starts without a certificate — see [§3.3](#33-first-startup-and-secret-generation).

| Field | Description |
|---|---|
| `StorageMode` | `PlainText`, `Certificate` or `Dpapi`. The file sets `Certificate`; the development file overrides it to `PlainText` — see [§3.3](#33-first-startup-and-secret-generation) |
| `SecretFilePath` | Where the encrypted secrets file lives, in `Certificate` and `Dpapi` mode. Empty means the default `%LOCALAPPDATA%\AuthSystem\Secrets\secrets.dpapi` |
| `PlainTextTargetFile` | Which file `PlainText` mode writes generated keys into. **Empty means `appsettings.{Environment}.local.json`, which is what you want.** Read the warning in [§3.3](#33-first-startup-and-secret-generation) before you set this to anything |
| `AutoGenerateKeys` | Generate missing keys at startup. Turn this off once the keys exist, so a missing secret fails loudly instead of being replaced silently |
| `EnableAdminApi` | Enables the `/api/v1/admin/secrets` endpoints |
| `RequiredPermission` | **Inert. Changing it does nothing.** The permission `secrets.manage` is compiled into every secrets endpoint as an attribute, so it cannot be changed by configuration. The settings registry deliberately leaves this key out for that reason |

#### Data Protection

```json
{
  "DataProtection": {
    "KeyPath": "",
    "Certificate": {
      "PfxPath": "",
      "Password": "",
      "PasswordEnvironmentVariable": "AUTH_DP_CERT_PASSWORD",
      "Thumbprint": "",
      "AdditionalPfxPaths": []
    }
  }
}
```

| Field | Description |
|---|---|
| `KeyPath` | Where the Data Protection key ring is stored. Empty defaults to `%ProgramData%\AuthSystem\Keys`. On IIS or shared hosting the application-pool identity often cannot write there, so set it to a writable folder **outside the public web root**, and point the Auth API and the API Gateway at the **same** folder so both share one ring |
| `Certificate:PfxPath` | The certificate file, used only in `Certificate` storage mode |
| `Certificate:Password` | The `.pfx` password inline. Prefer the environment variable below |
| `Certificate:PasswordEnvironmentVariable` | The name of an environment variable holding the `.pfx` password. Defaults to `AUTH_DP_CERT_PASSWORD` |
| `Certificate:Thumbprint` | Load the certificate from the machine's certificate store by thumbprint instead of from a file |
| `Certificate:AdditionalPfxPaths` | Older certificates kept only for decrypting existing data during a rotation |

#### Serilog

```json
{
  "Serilog": {
    "MinimumLevel": {
      "Default": "Information",
      "Override": {
        "Microsoft": "Warning",
        "Microsoft.Hosting.Lifetime": "Information",
        "System": "Warning"
      }
    },
    "WriteTo": [
      {
        "Name": "Console",
        "Args": {
          "outputTemplate": "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}"
        }
      },
      {
        "Name": "File",
        "Args": {
          "path": "Logs/auth-api-.log",
          "rollingInterval": "Day",
          "rollOnFileSizeLimit": true,
          "fileSizeLimitBytes": 104857600,
          "retainedFileCountLimit": 30
        }
      }
    ],
    "Enrich": [ "FromLogContext", "WithMachineName", "WithThreadId" ]
  }
}
```

**`path` is relative, and this guide cannot tell you where it lands on a server.** Log files are written relative to wherever the process is running from. On your own machine that is the project folder, so look in `Auth/Auth_API/Logs/`. On a server hosted by IIS it is the content root of the deployed application — to find it, look next to the deployed `Auth_API.dll`.

**A busy day takes several files.** A file that reaches 100 MB goes on in a new one (`auth-api-20260815_001.log`), so the 30 files may cover fewer than 30 days. To keep more, raise `fileSizeLimitBytes` or `retainedFileCountLimit`.

#### Risk (the sign-in comparison) and GeoIp

Two features read IP data, and they share no file:

| Section | What it does | Its data |
|---|---|---|
| `Risk` | Compares every platform sign-in with the account's own recent sign-ins on five signals (new device, new country, new network, refused passwords just before it, a dormant account) and writes an unusual one to the log as `risk.anomaly-detected`. Under `Mode = Notify` the account's owner is also emailed. Nothing is ever refused. | DB-IP's free country and ASN databases (CC BY 4.0), which the server downloads each month into `Risk:DataDirectory` |
| `GeoIp` | Shows an approximate city in a session's details. | A MaxMind GeoLite2 City file you supply (below) |

The `Risk` keys, all read per sign-in (no restart):

| Key | Default | Notes |
|---|---|---|
| `Mode` | `Monitor` | What an unusual sign-in does. `Monitor`: the log line only, and every email exactly as before. `Notify`: the owner also gets an unusual-sign-in email in place of that sign-in's new-device email, at most one per person per hour, and a `user.sign-in-unusual` audit row is written. Switch to `Notify` only after the measurement's gate in ADR 0008, and only once the database seeds that carry the email's templates are deployed. A typo reads as `Monitor`, and the comparison logs one Warning line saying so. |
| `DataDirectory` | `""` | An absolute path to a folder the server can write and the web server does not serve. Empty: no country or network is compared (the security posture warns in Production). Read-only in the console: set it in the settings file. |
| `BaselineDays` | `90` | 30–365. The days of successful sign-ins that make up the account's usual places; the smaller of this and `AccountDeletion:LoginAttemptRetentionDays` applies. The console refuses a baseline longer than the retention, and a retention shorter than the baseline; a reset to the files' values is never refused (the smaller value then applies). |
| `DormancyDays` | `90` | 30–365. Days without a sign-in or activity in a session that is still open, after which an account is dormant. A session that has ended (sign-out, the sign-in session's maximum lifetime, expiry) no longer counts, so the last sign-in decides: when `IdentityProvider:IdpSessionLifetimeDays` is at or above this value, everyone who stays signed in until their session's maximum reads as dormant at their next sign-in. |

For local development, leave `DataDirectory` empty, or point it at a folder **outside the repository**: at start the server downloads the two files there over HTTPS from `download.db-ip.com`. Never commit a `.mmdb` file: `.gitignore` excludes them and CI refuses a tracked one. Tests build their small databases in code (`MmdbTestDatabase` in the test project).

What to look for in the log: the posture line `risk.ip-data` (the loaded month, both database types and build dates, or why no data is usable), and the lines `risk.anomaly-detected` (with the mode in force), `risk.evaluation-failed` and `risk.ip-data-refresh-failed`. No line, and no audit row, carries an address, a country or a network: under `Notify` the country and network names exist only in the rendered email (kept in the delivery log like any sent email). The comparison's handler, `SignInRiskEventHandler`, also decides each platform sign-in's notice, once; the code exchange keeps its new-device notice in `LoginResponseBuilder`. The design, the thresholds, the notice's hour floor and the measurement's gate: [ADR 0008](../docs/adr/0008-sign-in-risk-signals.md).

#### Sections not expanded here

The base file holds more than the blocks above. These do not need attention on a first run, and each is described where it is actually used:

`AllowedHosts`, `Logging`, `HealthChecks`, `ImageStorage`, `PrivacyPolicyPublication`, `Notifications`, `GeoIp`, `AccountDeletion`, `DataController`, `IdentityProvider`.

Two of them deserve a warning even so:

- **`GeoIp` does nothing as shipped.** `Enabled` is `false`, `DatabasePath` is empty, and no MaxMind `.mmdb` database file ships with this repository. The lookup fails open, so turning `Enabled` on without supplying a database file shows no locations at all rather than an error.
- **`IdentityProvider:PublicBaseUrl` must exactly match the origin the web applications were built against.** The authorize endpoint builds its return address from this value, and the web applications reject any other origin as a possible open-redirect attack. A mismatch drops the post-sign-in resume silently, with no error shown.

### 3.5 Development Overrides

Configuration is layered. Each layer overrides the one before it, and only for the keys it actually mentions:

**base `appsettings.json` → `appsettings.{Environment}.json` → `appsettings.{Environment}.local.json` → environment variables → database system settings.**

In Development that middle pair means `appsettings.Development.json`, which is committed to git and must stay free of secrets, then `appsettings.Development.local.json`, which is git-ignored and is where the API writes the keys it generates on first run. **If a setting is not behaving the way the committed file says it should, check the `.local.json` file first** — it beats every committed file.
*In code:* the local file's position is computed rather than appended, in `Auth/Auth.Shared/Configuration/LocalConfigurationExtensions.cs`, so an environment variable still beats a stale `.local.json` value.

**The database layer is last, so it beats an environment variable too.** The overrides an administrator saves in the console are added to the configuration after every file and after the environment-variable provider, which means a value edited in the console wins over the same key set in `web.config` or the shell. Only the keys the settings registry marks editable are loaded that way, and secret-owned keys are excluded from it entirely. If you need to get a bad database override out of the way, start the process with the environment variable `AUTH_DISABLE_DB_SETTINGS=true`, which skips the layer altogether.
*In code:* `Auth/Auth.Infrastructure/Configuration/DbSettingsConfigurationProvider.cs`; the layer is added in `Auth/Auth_API/Program.cs`.

Everything the committed `Auth/Auth_API/appsettings.Development.json` overrides, in the order it appears:

| Setting | Development value | Why |
|---|---|---|
| `Logging:LogLevel:Default` | `Debug` | More detail while you work |
| `Logging:LogLevel:Microsoft.AspNetCore` | `Information` | — |
| `SecretManagement:StorageMode` | `PlainText` | **The single most important override.** No developer has the Data Protection certificate, so `Certificate` mode would abort startup |
| `ConnectionStrings:AuthDb` | `Data Source=localhost\SQLEXPRESS01;Initial Catalog=AuthSystem;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=true` | A named instance and a specific catalog — see [§3.2](#32-database-setup) |
| `Jwt:Issuer` | `https://localhost:5101` | The API's own HTTPS address |
| `Jwt:Audience` | `https://localhost:5101` | The same address |
| `Gateway:ValidationEnabled` | `false` | So the API is reachable without running the gateway |
| `Email:SmtpHost` / `SmtpPort` | `localhost` / `1025` | Point these at a local mail catcher such as Papercut or MailHog |
| `Email:UseSsl` | `false` | A local catcher has no certificate |
| `Email:Username` | `""` | — |
| `Email:SenderEmail` | `dev@localhost` | — |
| `Email:FrontendBaseUrl` | `https://localhost:5174` | The accounts application, where reset links must land |
| `Email:Enabled` | `false` | No mail is sent until you turn this on. The base file ships `true`, so every other environment sends |
| `ExternalAuth:Google:Enabled` | `true` | — |
| `ExternalAuth:Google:ClientId` | `your-google-client-id.apps.googleusercontent.com` | A placeholder. Put a real one in the `.local.json` file — it is not a secret, but it is machine-specific |
| `IdentityProvider:AccountsBaseUrl` | `https://localhost:5174` | Where the authorize endpoint sends people who are not signed in |
| `IdentityProvider:PublicBaseUrl` | `https://localhost:5101` | Must equal the origin the web applications are built against |
| `IdentityProvider:FirstPartySpaOrigins` | `["https://localhost:5173", "https://localhost:5174"]` | The two local apps. With `SpaRefreshCookieEnabled` on by default, this list is what puts local development in cookie mode |
| `Cors:AllowedOrigins` | `["http://localhost:5173", "https://localhost:5173", "http://localhost:5174", "https://localhost:5174"]` | Four explicit origins, never a wildcard. Both schemes are listed on purpose, because the development servers fall back to plain HTTP when the certificate variables are unset |
| `Cors:AllowCredentials` | `true` | Required, or the browser discards the session cookie |
| `ImageStorage:PublicBaseUrl` | `https://localhost:5101/uploads/images` | Absolute and HTTPS on purpose: an HTTP image on an HTTPS page is mixed content, which Chrome upgrades to `https://localhost:5100`, where nothing listens — breaking every avatar and logo |

**There is no production configuration in this repository.** No `appsettings.Production.json` is committed, nor is any `web.config` for the .NET applications, nor any publish profile. A clean clone has none of them, and building a server's configuration from scratch is covered in **[PRODUCTION_DEPLOYMENT_GUIDE.md](PRODUCTION_DEPLOYMENT_GUIDE.md)**.

### 3.6 Running the API and Gateway

**Start the Auth API. Run this from `Auth/Auth_API/`.**

```bash
dotnet run --launch-profile https
```

**You should see:** the secret-generation lines from [§3.3](#33-first-startup-and-secret-generation), then

```text
Now listening on: https://localhost:5101
Now listening on: http://localhost:5100
Application started. Press Ctrl+C to shut down.
```

**The `--launch-profile https` part is not optional.** Without it the .NET command-line tool picks the first profile in the launch settings file, which is `http`, and the API listens on `http://localhost:5100` **only**. Both web applications are built against `https://localhost:5101`, and on plain HTTP the browser discards the identity-provider session cookie, so sign-in loops with no error. The committed development configuration says the same thing in a comment: run the API on the `https` launch profile.
*In code:* `Auth/Auth_API/Properties/launchSettings.json`.

Leave this terminal running. Open a new one for the next step.

**Starting the API Gateway is optional in development.** The committed development configuration turns gateway-token validation off, so the API answers requests that did not come through the gateway, and both web applications point straight at the API. Skip this unless you are specifically testing gateway behaviour.

If you do want to run it, there is a step you cannot skip. **The gateway needs the token the API generated, and nothing copies it for you.**

1. Open `Auth/Auth_API/appsettings.Development.local.json`, the file the API wrote on its first run.
2. Copy the value of `Gateway:ExpectedToken`.
3. Create `Auth/API_Gateway/appsettings.Development.local.json` and paste that value in as `Gateway:Token`:

   ```json
   {
     "Gateway": {
       "Token": "paste-the-value-from-the-API-here"
     }
   }
   ```

4. Start the gateway. **Run this from `Auth/API_Gateway/`.**

   ```bash
   dotnet run --launch-profile https
   ```

**You should see:** `Now listening on: https://localhost:7159` and `Now listening on: http://localhost:5034`.

**If you skip the copy step in Development, nothing stops you, and that is the trap.** The missing-secret guard is deliberately skipped when the environment is Development, so the gateway starts normally with an empty `Gateway:Token`. It then forwards every request **without** the `X-Gateway-Token` header, because the code only adds the header when the token is a non-empty string. Nothing in the log says the header is missing.

**That is harmless only while the API is not checking.** The moment you turn the API's own check on, every request the gateway forwards is rejected with HTTP 403 and a problem whose `code` is `Auth.InvalidGatewayToken` — from a gateway that looks perfectly healthy.
*In code:* the guard and its `!builder.Environment.IsDevelopment()` condition are in `Auth/API_Gateway/Program.cs`; the rejection is in `Auth/Auth_API/Common/Middleware/GatewayTokenValidationMiddleware.cs`.

**Outside Development the same missing token stops the gateway before it serves anything**, with a message beginning:

```text
Refusing to start: missing required secret(s) [...]. Ensure the encrypted secrets file
contains the GatewayToken.
```

To actually route traffic through the gateway you must also set `Gateway:ValidationEnabled` back to `true` on the API side, in `Auth/Auth_API/appsettings.Development.local.json`. Do that only after the token is in place, for the reason just given.

### 3.6b Install and Run the Two Web Applications

Everything so far produced a back-end API answering on a port. **Nobody signs in to a port.** This step gets the two web applications running, and it is where a first-time reader most often stops too early.

#### Step 1 — Install the workspace dependencies

`Auth_UI/` is a pnpm *workspace*: one dependency tree shared by both applications and the five packages they import. You install once, at the top, not per application.

**Run this from `Auth_UI/`.**

```bash
pnpm install
```

**You should see:** a progress summary ending with `Done in ...s`, and a new `node_modules` folder in `Auth_UI/` and in each app and package. Nothing is committed; `node_modules` is git-ignored.

#### Step 2 — Create the development HTTPS certificate

**Do this before you start either application.** Both must serve HTTPS, matching the API's `https://localhost:5101`. If they serve plain HTTP instead, Chrome treats `http://localhost` and `https://localhost` as different sites, refuses to store the identity-provider session cookie, and sign-in loops between the login page and the authorize endpoint **forever, with no error message in the browser, in the console or in the API log**. It is the single most confusing failure in this whole setup, which is why it gets its own step.

Export the certificate your .NET installation already trusts. **Run this from any directory**, in PowerShell:

```bash
dotnet dev-certs https --export-path "$env:USERPROFILE\.aspnet\https\localhost.pem" --format PEM --no-password
```

**You should see:** `The HTTPS developer certificate was generated successfully.` and two files created — `localhost.pem` and `localhost.key`, both under `%USERPROFILE%\.aspnet\https\`.

Now point each application at those two files. Create `.env.development.local` in **both** app folders — `Auth_UI/apps/console/` and `Auth_UI/apps/accounts/` — each containing the two absolute paths. Replace `<you>` with your Windows user name:

```ini
DEV_HTTPS_CERT=C:\Users\<you>\.aspnet\https\localhost.pem
DEV_HTTPS_KEY=C:\Users\<you>\.aspnet\https\localhost.key
```

Those files are git-ignored, so they stay on your machine.

**What happens if you skip this.** The development server still starts, but over plain HTTP, after printing this warning — which is easy to scroll past:

```text
[dev-https] DEV_HTTPS_CERT/DEV_HTTPS_KEY not set - serving http.
OAuth sign-in will loop between /login and /auth/authorize: Chrome
drops the IdP session cookie when the SPA and the API differ in scheme.
```

**And if you point them at a file that is not there**, you get an opaque Node.js error rather than a helpful "file not found". That is deliberate: the code reads the files itself so a wrong path fails honestly, instead of being swallowed and passed through as if it were a certificate.
*In code:* `Auth_UI/dev-https.ts`.

#### Step 3 — Start the console (the administrator application)

**Run this from `Auth_UI/`.**

```bash
pnpm dev
```

**You should see:** Vite print `Local: https://localhost:5173/`. Leave it running.

#### Step 4 — Start the accounts application (the end-user application)

**Run this from `Auth_UI/`, in another terminal.**

```bash
pnpm dev:accounts
```

**You should see:** Vite print `Local: https://localhost:5174/`. Leave it running too.

**Both ports are pinned, and a busy port is a hard failure, not a fallback.** Each application sets `strictPort`, so if 5173 or 5174 is already taken, Vite exits instead of quietly choosing another port. That is on purpose: the API's allowed-origins list names exactly those two ports, so an application that silently moved to 5175 would be rejected by the browser's cross-origin rules with a much more confusing error. If a start fails this way, free the port rather than changing it.

At this point four things are running: the API, the console, the accounts application, and SQL Server. The gateway is not, and does not need to be.

### 3.6c Sign In for the First Time

**Open `https://localhost:5173` in a browser.** That is the console. Your browser may warn about the certificate the first time; accept it, because it is the development certificate you exported in §3.6b.

**Give the seeded administrator your address and a password first — it has neither.** The seed creates the administrator (Id `00000000-0000-0000-0000-000000000002`) with the placeholder address `admin@company.com` and `PasswordHash` set to `NULL`, so no deployment of this system ships a password anyone could look up. Pick a password and run:

```bash
dotnet run --project Auth/Auth_Setup -- --email <an address you own>
```

Type the password when it asks, then run the statement it prints against your database. It sets your address (marked confirmed, on your word), the password, and `MustChangePassword = 0`, keyed on the seeded Id; it fails loudly, changing nothing, if that row is missing or deleted. Run again on an account in use, it also signs that account out everywhere. Locally `Email:Enabled` is usually off, so any address you own works; on a server, use a mailbox you read — the code that turns on this account's two-step verification goes there. The old form with two plain arguments (`"<password>" "<email>"`) is refused on purpose.

**Then sign in:**

- **Email:** the address you gave `Auth_Setup`
- **Password:** the one you just set

Until you do this, sign-in is refused: `LoginCommandHandler` rejects a null hash before it reaches the password verifier, so the account exists and holds `super-admin` but cannot authenticate.

**A password an administrator chose gives no session until it is replaced.** While an account has a password and `MustChangePassword = 1`, every way of signing in to it is held: the answer carries a ticket instead of tokens ([the third case](#post-apiv1authlogin)), and the page `/force-password-change` asks for the new password. The server holds the account, not the browser. Whoever knows the temporary password can still be the one who replaces it, so hand it over in private, to one person. That is also why the seed sets no password at all, although it sets the flag.
*In code:* the seed is in `Auth/Auth_DB/dbo/PostDeployment/Script.PostDeployment.sql`; the null-hash refusal is `Auth/Auth.Application/Features/Authentication/Login/LoginCommandHandler.cs`; the hold is `Auth/Auth.Application/Features/Authentication/Common/LoginResponseBuilder.cs`; the page is `Auth_UI/packages/auth/src/pages/force-password-change.tsx`.

**You should see, after the password change:** the console dashboard, with navigation to the administration areas — `/users`, `/roles`, `/permissions`, `/applications`, `/organizations`, `/api-keys`, `/webhook-keys`, `/audit-logs`, `/notifications` and the `/admin/*` settings screens.
*In code:* the full route list is `Auth_UI/apps/console/src/routes.tsx`.

**This account is a super administrator: it holds the global `*` permission grant, which reaches every code the API enforces.** On a freshly published database it is the only account that can sign in, so it is the one you use to create the next administrators. The seeded `admin` role is narrower: it does not hold `secrets.manage`, `system-settings:manage` or `privacy-policy:manage` ([Section 11](#11-permission-matrix)).

**There is a second seeded account, and it cannot sign in.** The user `system` / `system@localhost` exists with an inactive status and a placeholder password hash that matches nothing. It exists so that database rows created by the system itself have an author to point at. Do not try to use it, and do not delete it.

**To see the end-user application, open `https://localhost:5174`** and sign in with the same account. It shows the same person a different set of screens: their own profile at `/profile` (which is where password, two-factor setup and active sessions live), the organizations they belong to at `/organizations`, and account deletion at `/delete-account`. It also owns the screens a person reaches without being signed in — `/register`, `/forgot-password`, `/reset-password`, `/verify-email`, `/accept-invitation` and `/account-recovery`. Nothing administrative appears there.
*In code:* `Auth_UI/apps/accounts/src/routes.tsx`.

### 3.7 Verifying the Setup

Run each of these from any directory, with the API running. `curl` ships with Windows 10 and later; if `curl` is not available, opening the same URL in a browser works just as well.

**If `curl` reports a certificate problem**, the development certificate is not trusted on your machine. Fix it once with `dotnet dev-certs https --trust` (run from any directory, and accept the Windows prompt), or add `-k` to each command below to skip the check for a one-off probe.

**Check 1 — is the process alive?**

```bash
curl https://localhost:5101/health
```

**A healthy response** is HTTP 200 with a body of this shape. `/health` deliberately checks nothing external, so it stays green during a database outage — that is what makes it safe as a restart probe:

```json
{"status":"Healthy","totalDurationMs":0.4,"checks":[{"name":"self","status":"Healthy","durationMs":0.1,"description":"Auth API process is running.","tags":["live"]}]}
```

**Check 2 — can it actually serve a sign-in?**

```bash
curl https://localhost:5101/ready
```

**A healthy response** is HTTP 200 listing four checks, `database`, `signing-key`, `revocation` and `retention-sweep`. This is the check that proves your work in §3.2 and §3.3 landed: `database` opens a real connection with a 5-second limit, `signing-key` asks the token service for its public key, `revocation` says the token revocation list was loaded from the database when the API started, and `retention-sweep` reports the retention sweep of this process: "has not completed since this process started" before its first success, "ran within its window" after it. It is Healthy on any process younger than about a day, whatever the sweep did, and a recycle starts it over, so a Healthy `retention-sweep` alone does not prove the sweep works.

```json
{"status":"Healthy","totalDurationMs":38.2,"checks":[{"name":"database","status":"Healthy","durationMs":37.9,"tags":["ready"]},{"name":"signing-key","status":"Healthy","durationMs":0.3,"tags":["ready"]},{"name":"revocation","status":"Healthy","durationMs":0.0,"tags":["ready"]},{"name":"retention-sweep","status":"Healthy","durationMs":0.0,"tags":["ready"]}]}
```

If `status` is `Degraded`, look at which check reported it: `database` means the database check failed — go back to §3.2; `retention-sweep` means no retention sweep has succeeded in this process for over a day — the log file holds each failed attempt. The audit log usually holds a "Data retention sweep ran" entry marked as a failure, at most one a day while the sweep keeps failing, but not always: when the database is down that entry cannot be written either, and when the due-deletion pass fails first the sweep is not attempted at all. No failure entry does not mean no failure. If it is `Unhealthy`, look at which check failed: `signing-key` means the signing key is missing or empty — go back to §3.3; `revocation` means the revocation list could not be loaded at startup, usually because the database was not reachable — the API retries every 30 seconds and turns healthy on its own once it loads. Failure messages are hidden from this response by default, because `/health` and `/ready` are publicly reachable; the full error is always in the log file. Set `HealthChecks:ExposeErrorDetails` to `true` briefly if you need to see it here.

**Check 3 — is the OpenID Connect discovery document correct?**

```bash
curl https://localhost:5101/.well-known/openid-configuration
```

**A healthy response** is HTTP 200 with a JSON document whose `issuer` is `https://localhost:5101` and whose `authorization_endpoint` and `token_endpoint` are absolute URLs on that same origin, ending `/api/v1/auth/authorize` and `/api/v1/auth/token`.

Read those origins carefully, because they do not come from the address you called. `issuer` comes from `Jwt:Issuer`, and every endpoint URL is built from `IdentityProvider:PublicBaseUrl`. A probe sent to `http://localhost:5100` therefore comes back full of `https://localhost:5101` URLs and looks inconsistent when nothing is actually wrong.

**None of these three checks proves that a human can sign in.** They are server-side probes. The cookie problem described in §3.6b is invisible to `curl`, because `curl` does not enforce the browser's same-site cookie rules. **The only real verification is opening `https://localhost:5173` and signing in**, which is §3.6c.

---

## 4. Architecture Deep Dive

### 4.1 Clean Architecture Layers

```text
┌─────────────────────────────────────────┐
│              Auth_API (Outer)           │
│  Controllers, Middleware, Authorization  │
├─────────────────────────────────────────┤
│         Auth.Infrastructure             │
│  Repositories, JWT, Argon2, DPAPI, SMTP │
├─────────────────────────────────────────┤
│          Auth.Application               │
│  Commands, Queries, DTOs, Validators    │
├─────────────────────────────────────────┤
│            Auth.Domain (Core)           │
│  Entities, Interfaces, Errors, Enums    │
└─────────────────────────────────────────┘
```

**The dependency rule: arrows point inward only.** The innermost project knows nothing about the ones around it, and each outer ring may only reach in. Concretely, `Auth.Domain` references no other project in this repository — its only two packages are `ErrorOr` and `MediatR.Contracts`. `Auth.Application` references `Auth.Domain` and nothing else. `Auth.Infrastructure` references `Auth.Domain`, `Auth.Application`, `Auth.Shared` and `Auth_Localization`. Nothing at all references `Auth_API` except the test project.

*In code:* the `<ProjectReference>` lines in `Auth/Auth.Domain/Auth.Domain.csproj`, `Auth/Auth.Application/Auth.Application.csproj`, `Auth/Auth.Infrastructure/Auth.Infrastructure.csproj` and `Auth/Auth_API/Auth_API.csproj`.

**`Auth_API` names only two of those projects in its own project file: `Auth.Infrastructure` and `Auth_Localization`.** It still uses Domain and Application types everywhere, because a project reference is transitive — referencing Infrastructure pulls in everything Infrastructure references. That is why you will see `using Auth.Domain...;` in a file whose project never mentions `Auth.Domain`.

**Two more projects sit beside the four layers rather than inside them.** `Auth.Shared` holds the startup, secret-loading, data-protection and security-header code that both the API and the API Gateway need; it references no other project in the solution. `Auth_Localization` holds the embedded translation resources and the localization middleware, described in [4.11](#411-localization).

**There are no per-layer registration helpers.** If you have worked on a solution like this before, you will look for an `AddApplication()`, `AddInfrastructure()` or `AddPersistence()` extension method to add your new service to. **They do not exist here** — a search of the whole repository returns none. Every service, repository, options binding and hosted service is registered directly, inline, in one file.

*In code:* `Auth/Auth_API/Program.cs` — 1,075 lines of top-level statements.

### 4.2 CQRS with MediatR

Every API endpoint dispatches one message and waits for one answer. The pattern is called **CQRS**, short for Command Query Responsibility Segregation: a **command** changes something and a **query** reads something, and the two never share a handler. The library that carries the message from the controller to its handler is MediatR.

**Naming convention:**
- Command: `LoginCommand` → `LoginCommandHandler`
- Query: `GetUserByIdQuery` → `GetUserByIdQueryHandler`

**File organization — there is no `Commands/` or `Queries/` folder level.** The shape is `Features/{Area}/{UseCase}/` and the file name says which kind it is:

```text
Auth/Auth.Application/Features/
├── Authentication/
│   ├── Register/
│   │   ├── RegisterCommand.cs
│   │   ├── RegisterCommandHandler.cs
│   │   └── RegisterCommandValidator.cs
│   └── Login/
├── Users/
│   ├── CreateUser/
│   └── GetUsers/
│       ├── GetUsersQuery.cs
│       ├── GetUsersQueryHandler.cs
│       └── GetUsersQueryValidator.cs
└── ...
```

**There are 17 feature areas**, and these are their exact folder names: `AccountDeletion`, `ApiKeys`, `Applications`, `AuditLogs`, `Authentication`, `Dashboard`, `Discovery`, `Notifications`, `Organizations`, `Permissions`, `Platform`, `PrivacyPolicy`, `Roles`, `Secrets`, `SystemSettings`, `Users`, `WebhookKeys`.

**The controller side uses different names on purpose.** A controller for the `Users` feature area lives at `Auth/Auth_API/Modules/UserManagement/Controllers/UsersController.cs`. The `Management` suffix belongs to the API module, not to the application feature; do not go looking for a `UserManagement` folder under `Features/`.

**Counts, so you know the scale of what you are joining.** There are 190 handlers: 120 command handlers and 70 query handlers. Each one implements `IRequestHandler<TRequest, ErrorOr<TResponse>>` and receives its dependencies through its constructor.

**Controllers send messages through `ISender`, never `IMediator`.** 31 of the 33 route-bearing controllers inject `ISender`; the two that do not are `GatewayRuntimeSettingsController` and `ImagesController`, which do their work without a handler.

**Cross-cutting concerns go in a pipeline behavior, and there are five.** A behavior wraps a message on its way to the handler, in registration order. The first two wrap every message; the last three apply only to the messages that carry their marker, by their type constraint or, for the bot check, by a check of the marker:

| Order | Behavior | What it does |
|---|---|---|
| 1 | `LoggingBehavior` | Logs the request at Information level, logs a Warning when the handler returns an error, and logs a second Warning when the handler took longer than 500 milliseconds |
| 2 | `ValidationBehavior` | Runs every `IValidator<TRequest>` registered for the message, in parallel. If any fails, the handler is never called and the failures come back as validation errors |
| 3 | `BotDefenseBehavior` | For the four messages marked `IBotProtectedRequest`: verifies the page's bot-check token before the handler, and under Enforce refuses a missing or refused one |
| 4 | `PasswordBreachCheckBehavior` | For the five messages marked `ICandidatePasswordRequest`: asks the breach corpus about the password being set, before the request takes an Argon2id permit, so no permit waits on that outside call. It decides nothing: the handler's own evaluation reads the kept answer |
| 5 | `Argon2idGateBehavior` | For the messages marked `IArgon2idWork` (every message whose handler reaches the password hasher): takes one of the process's Argon2id permits before the handler and gives it back when the handler returns or throws. Past the queue or its one second of waiting, the handler never runs and the client gets the rate limiter's 429 |

*In code:* the five files in `Auth/Auth.Application/Behaviors/`, registered at the `AddMediatR` call in `Auth/Auth_API/Program.cs`. A guard test keeps each marker on exactly the messages that need it (`Argon2idWorkGuardTests`).

**There is no transaction, caching, authorization or performance behavior.** If you add a new cross-cutting concern, this is where it goes, and you must register it in `Program.cs` yourself. MediatR scans two assemblies for handlers — `Auth_API` and `Auth.Application` — so a handler placed anywhere else is never found.

### 4.3 Error Handling (ErrorOr Pattern)

Handlers return `ErrorOr<T>` instead of throwing exceptions. Controllers map results to HTTP responses:

```text
ErrorOr<T> Success  → 200/201 with response body
ErrorOr<T> Error    → application/problem+json (RFC 9457), through Problem(errors)
```

**Error-to-HTTP mapping.** The first error decides the status:

| Error Type | HTTP Status |
|---|---|
| `Error.Validation` | 400 Bad Request |
| `Error.NotFound` | 404 Not Found |
| `Error.Conflict` | 409 Conflict |
| `Error.Forbidden` | 403 Forbidden |
| `Error.Unauthorized` | 401 Unauthorized |
| `Error.Failure`, `Error.Unexpected` | 500 Internal Server Error |

**One error contract covers the API and the gateway.** The decision and its reasons are in [ADR 0001](../docs/adr/0001-error-contract.md). Every code a client can receive is listed in [`docs/api/error-codes.json`](../docs/api/error-codes.json), and a listed code is never renamed, removed or reused. Every error body is `application/problem+json` with these members. The one exception is for a person, not for a program: their own browser window reads a page for a 429 or a 5xx ([ADR 0001, section 8](../docs/adr/0001-error-contract.md#8-the-page-a-person-reads-2026-12-31)).

| Member | What it holds |
|---|---|
| `code` | Always present, and always a published code. **Branch on this member and on nothing else** |
| `type`, `title` | The framework's defaults for the status: an RFC 9110 link and the standard reason phrase. A 429 has a `title` and no `type`. Neither ever carries the code |
| `status` | The same number as the status line |
| `detail` | The published sentence for `code`, in the caller's language, with a `Content-Language` header. Never exception text |
| `instance` | The request path |
| `traceId` | Added by the framework. Quote it when you report a fault |
| `errors` | Only on a validation result with two or more failures. See below |

There is no `correlationId` member, no exception member in any environment, and no `retryAfter` member.

A single handler error — a wrong password at sign-in:

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.1",
  "title": "Bad Request",
  "status": 400,
  "detail": "The provided credentials are invalid.",
  "instance": "/api/v1/auth/login",
  "code": "User.InvalidCredentials",
  "traceId": "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-00"
}
```

**When a validation result has two or more failures, `errors` lists them.** Only then. Each entry is `{ "code", "pointer" }`, in the order the rules are declared; the first entry has the same code as `code`, and no entry carries text. `pointer` is the RFC 6901 JSON pointer of the request-body member, in URI-fragment form (`#/newPassword`, `#/translations/0/languageCode`). It is left out when the failure is not about a body member, for example a query parameter. A single failure has no `errors`; the published list gives each validation code's `pointer` instead. Here a change-password request sent an empty `newPassword` and a `confirmNewPassword` that does not match it:

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.1",
  "title": "Bad Request",
  "status": 400,
  "detail": "New password is required.",
  "instance": "/api/v1/auth/change-password",
  "code": "Password.NewRequired",
  "errors": [
    { "code": "Password.NewRequired", "pointer": "#/newPassword" },
    { "code": "Password.ConfirmationMismatch", "pointer": "#/confirmNewPassword" }
  ],
  "traceId": "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-00"
}
```

**A validation code names the rule, never the field.** Every FluentValidation rule declares `.WithErrorCode(...)` with a catalog code, so one code means one rule on every endpoint: `Password.TooLong` is the length ceiling on the sign-in password, `Password.NewTooLong` the one on a new password, and `Paging.PageSizeOutOfRange` the page-size range on every list. A business-rule failure carries the domain error's own code, such as `User.InvalidCredentials`.

**Request contracts carry no DataAnnotations and no C# `required`.** A missing member reaches the validator and gets its rule code. A body that cannot be read at all, such as malformed JSON, is `Http.BadRequest` with no `errors`.

**Errors the framework produces carry a transport code.** No handler stands behind them, so their `code` is the one for their status:

| Status | `code` |
|---|---|
| 400, and any other 4xx without its own code | `Http.BadRequest` |
| 401 | `Http.Unauthenticated`, or a reason: `Http.TokenExpired` for an expired access token, `Http.TokenRevoked` or `Http.SessionRevoked` from the token blacklist |
| 403 | `Http.Forbidden` |
| 404 | `Http.NotFound` |
| 405 | `Http.MethodNotAllowed` |
| 413 | `Http.ContentTooLarge` |
| 415 | `Http.UnsupportedMediaType` |
| 429 | `Http.RateLimited` |
| 502, 503, 504 | `Http.Unavailable` |
| 500, and any other 5xx | `Http.Unexpected` |

A middleware or filter that refuses a request with a catalog error keeps that error's code: a missing or wrong gateway token is 403 `Auth.InvalidGatewayToken`, and a call to the secrets admin API while it is switched off is 403 `Secret.AdminApiDisabled`.

**`Retry-After` is a header, in whole seconds, rounded up.** It comes with every 429 and every 503. A 429 is the same problem from both hosts:

```http
HTTP/1.1 429 Too Many Requests
Content-Type: application/problem+json
Content-Language: en
Retry-After: 43
```

```json
{
  "title": "Too Many Requests",
  "status": 429,
  "detail": "Too many requests. Please try again later.",
  "instance": "/api/v1/auth/login",
  "code": "Http.RateLimited",
  "traceId": "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-00"
}
```

**Exceptions never reach the body.** One exception handler decides the answer:

| Exception | Status | `code` |
|---|---|---|
| A dependency outage: `HttpRequestException`, `TimeoutException`, a `TaskCanceledException` whose inner exception is a `TimeoutException`, or a `SqlException` numbered -2, 2, 53, 233, 4060, 10053, 10054, 10060 or 40613 | 503, with `Retry-After` | `Http.Unavailable` |
| `SqlException` 547: a reference blocks a hard delete | 409 | `Persistence.ReferenceConflict` |
| Anything else, including `SqlException` 2601/2627, `KeyNotFoundException`, `InvalidOperationException` and `ArgumentException` | 500 | `Http.Unexpected` |

A 503 that nobody gave a `Retry-After` gets `ErrorContract:Outage:RetryAfterSeconds`, 30 by default.

**`detail` is translated; `title` is not.** `detail` is looked up by `code` in `DomainErrors.resx`, which holds exactly one sentence per published code, transport codes included, in all seven languages. `title` is the framework's reason phrase: do not show it and do not branch on it. A request whose `Accept` header admits neither JSON, `application/problem+json` nor a wildcard gets no body for a framework-produced error.

**Adding an error code.** Declare it in its `{Concept}Errors` class, add it to `docs/api/error-codes.json` before anything emits it (with its status, and its `pointer` if it is a validation code), add its sentence to `DomainErrors.resx` in all seven languages, and run `pnpm gen:error-codes` in `Auth_UI` so the client knows it. `ErrorCatalogContractTests`, `DomainErrorResourceCoverageTests` and the client's `error-codes.test.ts` fail until the catalog, the list and the sentences agree.

*In code:* `Auth/Auth_API/Common/Errors/ProblemMapping.cs`, the one mapper, called by `Problem` in `Auth/Auth_API/Common/ApiController.cs`; `ErrorStatusMap.cs`, `SqlExceptionProblemTranslator.cs`, `JwtChallengeReasons.cs` and `ApiErrorContractExtensions.cs` beside it. The part both hosts share is `Auth/Auth.Shared/Http/ErrorContract/`: `ProblemCustomization.cs` writes `code` and `detail`, `ProblemText.cs` translates, `ErrorContractExceptionHandler.cs` and `OutageClassifier.cs` handle exceptions, and `TransportErrorCodes.cs` and `ChallengeReasonCodes.cs` hold the codes. How the caller's language is chosen is [4.11](#411-localization).

### 4.4 Permission-Based Authorization

Authorization here is not ASP.NET Identity roles. Every protected action names one **permission code**, and the caller's access token must carry a claim that satisfies it.

**How a single check runs, end to end:**

1. A controller action carries `[RequirePermission("users:read")]`.
2. `PermissionPolicyProvider` turns that string into an authorization policy on demand — there is no policy list to register.
3. `PermissionRequirementHandler` reads the caller's `permissions` claims out of the validated token and compares each one against the required code.
4. If none matches, the handler logs a warning naming the required permission and the claims the caller actually held, and ASP.NET Core returns **403 Forbidden**.

*In code:* `Auth/Auth_API/Authorization/RequirePermissionAttribute.cs`, `PermissionPolicyProvider.cs`, `PermissionRequirementHandler.cs`.

**Permission code format:** `{resource}:{action}`, or `{app}:{resource}:{action}` for a code scoped to one application. Real examples from this system: `users:read`, `roles:create`, `org:members:manage`.

#### The matching rule, stated exactly

Matching is a **string prefix** test, not a walk over a tree. Three arms are tried against each claim the caller holds, in this order: the claim is the single character `*`; the claim equals the required code, ignoring case; or the claim ends in the literal `:*` and the required code starts with everything before that `:*` plus a colon.

*In code:* `Auth/Auth_API/Authorization/PermissionRequirementHandler.cs`, method `PermissionMatches`.

**What it matches:**

- `*` satisfies every requirement in the system, with no exceptions.
- `users:*` satisfies `users:read`, `users:manage-roles`, `users:manage-permissions` — and any deeper code such as `users:sessions:revoke`. **One `:*` covers the whole subtree, at every depth**, not one level.
- `users:*` also satisfies the bare code `users`, if such a code ever existed.
- Case does not matter for the second and third arms: a claim spelled `Users:Read` satisfies `users:read`.

**What it does not match. Each of these is a real and expensive misunderstanding:**

- **A namespaced grant does *not* satisfy an unprefixed requirement.** A grant of `crm:users:*` does not satisfy `users:read`, because the required string `users:read` does not start with `crm:`.
- **A parent code without `:*` grants nothing below it.** Holding `users` does not satisfy `users:read`. Holding `notification-templates:manage` does not satisfy `notification-templates:read`; the read endpoints will return 403 to a manage-only holder.
- **An asterisk inside a code is not a pattern.** `user*` matches nothing. `users:*:read` matches nothing. Only a trailing `:*`, as the final two characters, is special.
- **The global wildcard must stand alone.** It is compared with an exact equality test, so `**`, `" *"` and `"* "` grant nothing.
- **A partial segment is not a prefix.** A claim of `user:*` (prefix `user`) does not satisfy `users:read`, because `users:read` does not start with `user:`.

**`secrets.manage` uses a dot, not a colon — so no wildcard can ever reach it except the global `*`.** Not `secrets:*`, nor any other wildcard. The prefix arm needs a colon to work with, and this code has none. All 25 endpoints under `/api/v1/admin/Secrets` are therefore reachable only by a holder of the literal code `secrets.manage` or of `*`, permanently, unless the code itself is changed.

#### Permission implications do not grant anything

The database has a `PermissionImplications` table, and seeds `07`, `13` and `15` add a few rows to it. The `Permissions` table also has `ParentId`, `Level` and `IsWildcard` columns, and they are populated too.

**None of it affects authorization.** The permission list baked into a token is a flat union of the codes granted through the user's roles and the codes granted to the user directly — no recursive walk, no join to `PermissionImplications`. **A role holding `users:manage` therefore does not thereby satisfy `users:read`**, no matter what implication row says otherwise. Those rows and columns are display metadata for the admin console.

*In code:* `Auth/Auth.Infrastructure/Persistence/PermissionRepository.cs`, the query that builds the permission list.

#### Organization-scoped permissions

A second kind of claim exists for permissions that only apply inside one organization. It is called `org_perm`, and there is one claim per organization-and-permission pair. The value is the organization's identifier, a colon, then the code — for example `3f2a...:org:members:manage`.

*In code:* the constant is `JwtClaimNames.OrgPermissions`; the claims are emitted in `Auth/Auth.Infrastructure/Authentication/JwtTokenService.cs`.

**The org-scoped branch runs only when all three of these are true:** the required permission starts with `org:`, the request is an HTTP request, and an organization identifier can be read from the route. The route value `orgId` is tried first and the route value `id` second, which is why both `/organizations/{id}` and `/organizations/{orgId}/members` work.

**Platform claims are checked first**, so a holder of `*` passes every organization endpoint without being a member of anything.

**There is a live-membership fallback, and its trigger is narrower than it looks.** If the token carries **no** `org_perm` claim for that organization at all, the handler reads the user's membership straight from the database and matches against that instead. It exists so that a user who creates an organization during the current session is not locked out of it until their next token refresh.

Two consequences follow, and both matter in production:

- **It costs one database query per request** from any token with no claim for the organization in the route — including every request from a stranger probing an organization identifier. There is no caching of the negative answer.
- **A role downgrade is not enforced until the token expires.** The fallback fires only on *zero* claims, so a member whose token still carries `org:members:manage` keeps that power until the token is refreshed, even after an administrator takes the role away. The same is true in reverse for an upgrade inside an organization the user was already a member of.

*In code:* `Auth/Auth_API/Authorization/PermissionRequirementHandler.cs`, method `HandleRequirementAsync`.

#### Organization creation from an application

An application can ask, at sign-in, that the user own an organization set up for it (authorize with
`create_organization=true`; the integration guide has the journey). Three settings decide it:

| Setting | Where | Default | What it does |
|---|---|---|---|
| `AllowOrganizationCreation` | Each application (`Applications` column), console → Applications → Edit | off | Lets the application ask. The authorize endpoint answers `unauthorized_client` while it is off |
| `OrganizationCreatorRoleId` | Each application, same dialog | none | The application role granted inside the user's organization. Saved only when it is this application's, active, carries at least one permission, and the administrator saving it holds every one of those permissions. Not a foreign key: a deleted or changed role makes creation unavailable, it is never granted wrongly |
| `Organizations:MaxSelfServiceOrganizationsPerUser` | System settings → Organizations (hot) | 1 | How many organizations an ordinary user may own through self-service, here and on the console's create page. Personal organizations do not count, deactivated ones do; 0 allows none; `organizations:manage` is not limited |

**The platform switch `Organizations:AllowSelfServiceCreation` does not stop this.** It governs the console's
and the accounts app's "Create organization" only; creation from an application is governed by that
application's own setting, which this switch does not stop. To stop creation from one application, switch
its `AllowOrganizationCreation` off.

**`org_id` and `org_name` are not specific to this step.** Any application access token whose user holds that
application's delegated codes (not `org:` codes) in exactly one organization carries both, however those codes
were granted; zero organizations, or two or more, means neither. Platform tokens never carry them. The grant
this step writes is made without the organization grant guard: its authority is the administrator's setting,
checked when it was saved, and the audit row `organization.provisioned_for_application` records that.

*In code:* the entity `Auth/Auth.Domain/Entities/Application.cs` (`SetOrganizationCreation`); the save check
`Auth/Auth.Application/Features/Applications/UpdateApplication/UpdateApplicationCommandHandler.cs:184`; the
one transaction `Auth/Auth.Infrastructure/Persistence/OrganizationRepository.cs:1621`; the claim rule
`Auth/Auth.Application/Features/Authentication/Common/TokenClaimsResolver.cs:95`; the setting
`Auth/Auth.Application/SystemSettings/SystemSettingsRegistry.cs:446`.

> **Before you plan a role model, read [Section 11](#11-permission-matrix).** It lists every code the API enforces and which seeded role holds it.

### 4.5 Middleware Pipeline

Every HTTP request passes through a fixed chain of steps before it reaches a controller. The order is not cosmetic — several of these stages only work because of what runs before them.

**This is the real order, as registered:**

```text
Request
  │
  ▼
 1. UseHsts                        — outside Development only. Sends the HTTP Strict Transport
  │                                  Security (HSTS) header telling browsers to use https for
  │                                  365 days, including sub-domains
  ▼
 2. UseForwardedHeaders            — reads X-Forwarded-Proto only, the scheme the gateway saw;
  │                                  the client address is IClientAddressResolver's (OI-332)
  ▼
 3. SecurityHeadersMiddleware      — adds the OWASP response headers, removes the Server header
  │
  ▼
 4. UseSerilogRequestLogging       — one structured log line per request that the rate limits let
  │                                  through; the line of any other is at Debug
  │
  ▼
 5. UseAuthLocalization            — picks the response language for this request
  │
  ▼
 6. UseErrorContract               — UseExceptionHandler, then UseStatusCodePages: turns an
  │                                  unhandled exception or an empty 4xx/5xx into a problem+json
  │                                  body with its code (see 4.3)
  ▼
 7. GatewayTokenValidationMiddleware — checks X-Gateway-Token; disabled in Development
  │
  ▼
 8. MapOpenApi                     — Development only. Serves /openapi/v1.json
  │
  ▼
 9. UseHttpsRedirection            — sends plain http requests to https
  │
  ▼
10. UseStaticFiles                 — serves uploaded images from ImageStorage:PhysicalPath
  │
  ▼
11. UseCors                        — applies the Cross-Origin Resource Sharing policy
  │
  ▼
12. UseRateLimiter                 — applies a rate-limit policy, but only to endpoints that ask
  │
  ▼
13. UseAuthentication              — validates the Bearer token, builds the ClaimsPrincipal
  │
  ▼
14. JwtBlacklistValidationMiddleware — rejects a token whose identifier was revoked at logout
  │
  ▼
15. UseAuthorization               — runs the permission checks from 4.4
  │
  ▼
/health, /ready, then the controller action
```

*In code:* `Auth/Auth_API/Program.cs`, everything after the line `var app = builder.Build();`.

**Three placements are load-bearing, and changing them breaks things quietly:**

- **Localization (5) runs before the error contract (6)**, so that every problem's `detail` is in the caller's language. The error contract in turn runs before the gateway check, authentication and the rate limiter, because it writes the body of the empty 403, 401 and 429 they produce. The code carries a comment saying this, and `ErrorContractWiringGuardTests` fails the build if the order changes.
- **The blacklist check (14) runs after authentication (13)**, not before. It needs the token to have been parsed and validated first; putting it earlier would leave it inspecting an unverified string.
- **Rate limiting (12) has no global bucket.** `UseRateLimiter` is in the chain, but the API defines only two named policies, `login` and `password-reset`, and sets no global limiter. An endpoint is limited only if it carries `[EnableRateLimiting(...)]`. This is deliberate — a general policy existed once, was read by no endpoint, and was removed. The gateway is where a blanket limit lives; see [4.8](#48-api-gateway-yarp).

### 4.6 Secret Management

The full explanation of what is generated, when, and where it lands is in [3.3 First Startup and Secret Generation](#33-first-startup-and-secret-generation). This section covers only what the running application does with those secrets.

**Secrets are loaded at startup and layered into `IConfiguration`.** After that, the rest of the code reads them exactly like any other setting — nothing calls a "get secret" service at request time. `SecretManagement:StorageMode` decides how they were protected at rest, and that is the only difference between the three modes:

| Mode | Where the values are written | Protected by | Survives a server move? |
|---|---|---|---|
| **`PlainText`** | `appsettings.{Environment}.local.json`, next to the running application, unless `SecretManagement:PlainTextTargetFile` names another file | File permissions only | Yes — it is a readable file you can copy. It is also readable by anyone who can read the folder |
| **`Certificate`** | The encrypted file at `SecretManagement:SecretFilePath`, default `%LOCALAPPDATA%\AuthSystem\Secrets\secrets.dpapi` | An X.509 certificate you supply as a `.pfx` file | Yes — carry the certificate, the Data Protection key ring and the secrets file together |
| **`Dpapi`** | The same encrypted file | The Windows Data Protection API, bound to this machine and this account | No. The file is unreadable on any other machine |

**The class default is `PlainText`, the shipped `appsettings.json` sets `Certificate`, and `appsettings.Development.json` sets `PlainText` back.** All three statements are true at once; on your own machine you are in `PlainText` mode deliberately, because no developer has the certificate.

**Which configuration keys the secret file fills.** In `Certificate` and `Dpapi` mode the encrypted file is deserialized and each stored value is written to a configuration key:

| Stored secret | Configuration key it becomes |
|---|---|
| RSA private key | `Jwt:PrivateKeyPem` |
| Refresh-token HMAC key | `Jwt:RefreshTokenHmacKeyPlain` |
| Account-deletion identifier HMAC key | `AccountDeletion:IdentifierHmacKeyPlain` |
| Apple sign-in signing key | `ExternalAuth:Apple:PrivateKeyPem` |
| SMTP password | `Email:Password` |
| Gateway token | `Gateway:ExpectedToken` **and** `Gateway:Token` — one value, written under both names, because the API expects it and the gateway sends it |
| Database connection string | `ConnectionStrings:AuthDb` |
| Password pepper material | `Password:Pepper:Keys:{id}` and `Password:Pepper:CurrentKeyId` |
| The HMAC keyring the refresh-token HMAC key belongs to: every key and its state, when the file holds a keyring | `Keyring:Hmac:CurrentKeyId`, `Keyring:Hmac:NextKeyId`, `Keyring:Hmac:LegacyCutoverUtc`, `Keyring:Hmac:LegacyVerifyUntilUtc` and `Keyring:Hmac:Keys:{id}:Material`, `:CreatedAtUtc`, `:VerifyUntilUtc`, `:DemotedAtUtc`, `:Compromised`; and `Keyring:Hmac:FileVersion` whenever the file's `Version` says a keyring beyond key 1 existed, even if it is gone |
| The signing keyring (S12): every signing key and its state, when the file holds a ring | `Keyring:Rsa:CurrentKid`, `Keyring:Rsa:NextKid` and `Keyring:Rsa:Keys:{kid}:PrivateKeyPem` (the current and the staged key only), `:PublicKeyPem`, `:CreatedAtUtc`, `:PublishedAtUtc`, `:VerifyUntilUtc`, `:Compromised`. The memory of removed keys (`SigningRemovedKeys`) is not mapped |
| Any custom secret | `Secrets:Custom:{key}` |

*In code:* `Auth/Auth.Shared/Configuration/DpapiSecretConfigurationProvider.cs`.

The API Gateway reads the same file but keeps `Gateway:Token` alone (`DpapiSecretFilters.GatewayTokenOnly`), so the signing key and the HMAC keyring never sit in its configuration.

**`Jwt:PublicKeyPem` is not on that list, and setting it does nothing.** The public key is never stored. It is derived from the private key at startup, which is what the JSON Web Key Set (JWKS) endpoint publishes.

**The secret file outranks environment variables.** This surprises people deploying under Internet Information Services (IIS), where `ConnectionStrings__AuthDb` and `Email__Password` are usually set as environment variables in `web.config`: if the secrets file holds a connection string, the file wins. The escape hatch is the environment variable `AUTH_IGNORE_SECRET_CONNECTIONSTRING=true`, which makes the provider skip the stored connection string and let the environment value through.

### 4.7 JWT Token Lifecycle

A successful sign-in returns two very different things. The **access token** is a signed statement about who you are that any service can verify on its own; it is short-lived. The **refresh token** is an opaque random string that is worth nothing except at this API, and its only job is to obtain a new access token.

```text
Login
  │
  ├──▶ Access token — signed with RS256, lifetime from Jwt:AccessTokenLifetimeMinutes
  │                   (the shipped value is 15 minutes)
  │
  └──▶ Refresh token — 32 random bytes, lowercase hex. Lifetime from Jwt:RefreshTokenLifetimeDays
                       (the shipped value is 7 days). Only its HMAC-SHA256 hash is stored,
                       so a stolen database dump cannot be replayed

Refresh
  │
  ├──▶ A new access token
  └──▶ A new refresh token; the old one is revoked  (Jwt:RotateRefreshTokens, shipped true)

Logout
  │
  ├──▶ The access token's jti is added to the in-memory revocation list
  └──▶ The refresh token is revoked in the database
```

**`Jwt:RefreshTokenLifetimeDays` is what actually governs how long a session survives.** If you went looking for `Session:LifetimeHours`, stop: nothing in this system reads it. The same is true of `Session:ExtendOnActivity`, `Session:ExtensionHours` and `Session:IdleTimeoutMinutes`.

**Every claim the access token carries.** The first seven rows and the last row are always present. The rows between them appear only when the underlying value exists:

| Claim | Meaning |
|---|---|
| `sub` | The user's identifier |
| `email` | The user's email address |
| `name`, `given_name`, `family_name` | Display name, first name, last name |
| `jti` | A unique identifier for this token — this is what logout blacklists |
| `iat` | When the token was issued |
| `nbf` | The moment the token becomes usable. Set to the issue time, so it never delays anything on a clock that agrees |
| `exp` | When it expires |
| `sid` | The session identifier. **It stays the same across refreshes**, so it identifies the sign-in rather than the token |
| `locale`, `timezone`, `theme` | The user's stored display preferences, when set |
| `roles` | One claim per role code |
| `permissions` | One claim per platform permission code |
| `org_perm` | One claim per organization-and-permission pair — see [4.4](#44-permission-based-authorization) |
| `scope` | Application tokens only (the authorization-code flow): the scopes granted to the application, as **one** space-separated string such as `openid profile email`. It is a grant, not a permission, and nothing in this system authorizes on it |
| `amr` | How this session's sign-in was proven, as a JSON array of RFC 8176 values: `pwd` (password), `otp` (a code from an authenticator app) and `mfa` (two different factors). A recovery code, an emailed code and an external provider have no registered value of their own: only `mfa` shows a recovery code. That includes an emailed code that opened the sign-in of an account without a password (OI-215): such a session lists nothing for its first factor, and `["otp","mfa"]` once its authenticator app is proved. Console and accounts tokens only, and only when the session recorded it; a sign-in through an external provider alone has no value to list, so the claim is absent. A refresh repeats the session's value, so a second factor proved inside the session (`POST /api/v1/auth/2fa/step-up`, or switching two-factor on) shows from the next refresh |
| `auth_time` | When the session signed in, in seconds since 1970 (UTC). It does not move on refresh. Present whenever the session recorded how it signed in — with `amr`, except after a sign-in through an external provider alone, which has no `amr` value to list |
| `mfa_req` | Present **only** while `TwoFactor:EnforceForPlatformAdmins` withholds a platform administrator's authority: what the session must do first — `enroll`, `step_up` or `reauthenticate`. A token that carries it has no `roles` and no `permissions`. See [5.3](#53-two-factor-authentication) under `step-up` |
| `iss`, `aud` | Issuer, and audience. The audience is `Jwt:Audience` for a direct sign-in to the console or accounts application, and the requesting application's own audience for the authorization-code flow |

*In code:* `Auth/Auth.Infrastructure/Authentication/JwtTokenService.cs`, method `GenerateAccessToken`; the claim names are constants in `Auth/Auth.Domain/Constants/JwtClaimNames.cs`.

**The access-token lifetime is read fresh for every token issued**, so changing it in system settings applies to the next sign-in without a restart. The issuer, the audience and the signing key are captured once at startup, because issuing tokens with values the validator did not capture would reject every new token.

**External validation.** Any service can verify an access token without calling this API, using the public key:

- `GET /.well-known/openid-configuration` — the discovery document, which points at the two below
- `GET /.well-known/jwks.json` — the JSON Web Key Set (JWKS)
- `GET /.well-known/public-key.pem` — the same public key in PEM form

### 4.8 API Gateway (YARP)

The gateway is a separate program that sits in front of the API and forwards requests to it. It is a reverse proxy built on YARP, and it is optional in development.

| Feature | What it does |
|---|---|
| **Routing** | 24 routes, all forwarding to one cluster named `auth-cluster` |
| **Rate limiting** | Four policies — see below |
| **Header injection** | Adds `X-Gateway-Token`; sets `X-Forwarded-For`, `X-Forwarded-Host` and `X-Forwarded-Proto` to what it determined, and adds `X-Gateway-Forwarded-For-Proof`, the proof of that `X-Forwarded-For`; removes `X-Real-IP`, `CF-Connecting-IP`, `True-Client-IP`, `Forwarded` and `X-Forwarded-Prefix` whatever the caller sent, and `X-Edge-Proof`, the proof a proxy in front adds, under both modes; and adds an `X-Correlation-ID` it generates when the caller did not send one (`Auth/API_Gateway/Forwarding/GatewayRequestTransforms.cs`) |
| **Health monitoring** | Probes the API every 30 seconds and marks a destination unhealthy after consecutive failures. A healthy destination is preferred; when there is none, as with one API behind the gateway, requests still go on to it (`AvailableDestinationsPolicy`: `HealthyOrPanic`) |
| **Security headers** | The same OWASP response headers as the API |

*In configuration:* `Auth/API_Gateway/appsettings.json`, section `ReverseProxy`.

#### Routing is an allowlist, and that is the usual cause of a 404

**A path that has no route entry is not forwarded — it is refused.** The gateway does not proxy everything under `/api`; each feature has its own route. If you add a controller with a new path prefix and call it through the gateway, you will get a 404 until you add a route for it.

**Route paths are written version-agnostically**, as `/api/v{version:int}/users/{**catch-all}`. A new API *version* therefore needs no gateway change. A new *feature prefix* does.

**A test enforces this so you cannot forget.** `Auth/Auth_API.Tests/Gateway/GatewayRouteCoverageTests.cs` compares the controllers against the gateway's route table and fails the build when a controller prefix has no route. One prefix is excluded on purpose: `api/v{version}/internal/gateway-settings`, because the gateway calls the API directly for it rather than proxying it.

#### The rate-limit policies

| Policy | Applied to | Shipped seed value |
|---|---|---|
| Global | Every request through the gateway | 1000 per 60 seconds, with a queue of 100 |
| `auth` | The authentication routes | 20 per 60 seconds |
| `token` | `POST /auth/token`, `POST /auth/revoke` and `POST /auth/end-session/server`, on routes of their own | 300 per 60 seconds |
| `api` | The 19 general feature routes | 100 per 60 seconds |
| `admin` | The admin routes | 120 per 60 seconds |

Three routes carry no policy at all: the discovery document, the OpenAPI document, and the uploaded-image path.

**Those numbers are only a startup seed.** The gateway cannot read the database, so it pulls the live values from the API at `/api/v1/internal/gateway-settings` and replaces its own. The values it serves come from the `GatewayRateLimiting` section of the API's configuration, which an administrator edits in the console. The seeded numbers stay as the fallback for whenever the API is unreachable, and a test named `GatewayRateLimitingParityTests` fails if the two files disagree.

#### One setting here does nothing

**`Services:AuthApi:HealthUrl` has no reader.** It is set in `Auth/API_Gateway/appsettings.json` and nothing in the code looks at it. The probe target is `Services:AuthApi:ReadyUrl`; when that is empty the gateway derives it as `Services:AuthApi:BaseUrl` plus `/ready`, and failing that falls back to `http://localhost:5100/ready`.

### 4.9 Domain Events and Side Effects

When something happens that other parts of the system should react to — a user was created, a password changed, a session was force-ended — the code publishes an **event**. Anything that wants to react subscribes to it. This is how audit rows get written and how emails get sent, without the command handler knowing about either.

**There are 34 event types and 38 subscribers.**

*In code:* the events are records in `Auth/Auth.Domain/Events/`; every subscriber is a class implementing `INotificationHandler<TEvent>` under `Auth/Auth_API/Modules/`.

**Two ways an event gets published, and the less obvious one is the common one:**

- **The entity raises it.** A method on an aggregate such as `User` records the event on itself, and `MediatRDomainEventDispatcher` publishes the collected events afterwards. Only 13 places in the whole Domain layer do this, all inside `User` and `NotificationTemplate`.
- **The handler publishes it directly.** A command handler injects `IPublisher` and publishes the event itself. **27 handlers do this**, so it is the majority path. Three shared collaborators publish that way too — `LoginResponseBuilder`, `AccountDeletionRequestor` and `AccountDeletionRecoverer`. If you are looking for where an event comes from, search the feature folder before searching the entity.

**Where a subscriber lives tells you what it is for.** Every subscriber's class name ends in `EventHandler`. The ones that write audit rows all live together in `Auth/Auth_API/Modules/AuditLog/EventHandlers/`, and most of them carry an `Audit` infix — `UserCreatedAuditEventHandler`, for example — though a few do not, so use the folder rather than the name to decide. Subscribers that cause a side effect such as an email live in the owning module's own `EventHandlers/` folder instead.

**Two events have no subscriber at all.** `WebhookKeyCreatedEvent` and `WebhookKeyRevokedEvent` are published and nothing listens, so creating or revoking a webhook key writes **no audit row** — unlike an API key, which has one. If you need that trail, you have to write the handler.

**A subscriber that fails does not fail the act.** The event is published after the change is saved. A subscriber that throws leaves one Error line that names it, the event and every id the event carries (the account, the role, the key, whoever acted), with the exception and its text; an address, a name or a code of the event is never in the line's own words. The subscribers after it run, and the act answers as it would have. Its own row or email is then missing, and the line says whose. A subscriber whose row matters most, such as the one that records a change to a secret, writes a line of its own that says who changed what.

**An act that has started is finished and recorded, even when its caller leaves.** Closing the page or losing the connection cancels a read, and never a change halfway: the change, its audit row and its email complete. Twelve actions stop with their caller instead, each marked with its reason: the batches, which stop between two people, the audit export, the questions servers ask again, and the password sign-in, its second step, the refresh and the token request, whose product is the answer. A sign-in among them stops only until its first row is written: `LoginResponseBuilder` looks once, right before that row, and whoever has left by then leaves no session and no token behind. From that row on the sign-in is recorded whole: its session, the session limit, its history, its device and its audit row. A new action that is not a `GET` finishes by default; marking one is a decision, and a test holds the list.

*In code:* `Auth/Auth.Infrastructure/IsolatingNotificationPublisher.cs`; `StartedActFilter` and `StopsWithItsCallerAttribute` in `Auth/Auth_API/Common/Filters/`.

**Integration events go nowhere.** There is an `IIntegrationEventPublisher` interface with three contracts defined against it, and its only implementation does nothing at all. Nothing leaves this process. Do not build on the assumption that another service will receive these.

*In code:* `Auth/Auth.Infrastructure/IntegrationEvents/NoOpIntegrationEventPublisher.cs`.

### 4.10 How a Notification Becomes an Email

This is the path a message takes from the moment something decides to notify someone, to the moment mail leaves the server. Follow it in order; each step hands off to the next.

**Step 1 — something asks for a notification.** Either a command handler sends it as part of its own work (registration asking for a verification email), or an `INotificationHandler<TEvent>` sends it as a side effect of an event (a new-device sign-in). Both build a `NotificationRequest` and call `INotificationService.SendAsync`.

**The request names a type code, a recipient and a bag of variables. It never names a template, a language or a layout** — those are resolved for it. Type codes are constants, such as `email-verification` and `password-reset`.

*In code:* `Auth/Auth.Application/Notifications/NotificationRequest.cs`; the codes are in `Auth/Auth.Domain/Constants/NotificationTypeCodes.cs`.

**Step 2 — the message is rendered first, always, before anything is queued.** If rendering fails, nothing is queued and nothing is sent; the error goes back to whoever asked. Rendering resolves four things in this order:

1. **The template.** If the request named an application, an application-specific template is looked for first; otherwise, or on a miss, the global template is used. The template must have a published version — a draft is never sent.
2. **The language.** The first of these that yields a supported language wins: an explicit language on the request; the recipient's stored `PreferredLanguage`, looked up by user identifier or, failing that, by email address; the language hint carried from the current request; the template's own default language; and finally English.
3. **The variables.** The renderer supplies platform and application values — sender name, current year, platform name, the email logo renditions, the application's name and base URL — and then merges the caller's own variables **last**, so a caller's value wins.
4. **The layout.** One shared wrapper supplies the visual chrome. Application-specific first, then global. It must be published too.

**The template language is Liquid, rendered by Fluid in a sandbox.** It cannot reach into .NET objects — every variable resolves from the supplied dictionary and nothing else — and it is capped at 5,000 execution steps, so a runaway loop is stopped rather than hanging the request. HTML bodies, the layout and the layout's text strings are HTML-encoded; the subject line and the plain-text body are not. A variable that does not exist renders as an empty string rather than raising an error.

**Every render is bounded while it runs, not measured after.** A notification renders at most 100,000 bytes of UTF-8 (`NotificationLimits.MaxRenderedBytes`, counted after encoding), the size past which Gmail clips an email; a sign-in design at most 256 KB (`LoginDesign.MaxRenderedBytes`). The writer refuses the write that would pass the cap, so a 59-byte loop that used to build 147 million characters stops at the cap instead (`Template.OutputTooLarge`; a design reports `LoginDesign.RenderedTooLarge`). The parts of one message (subject, body, the layout's strings, the layout, the text part) render through one session (`ITemplateRenderer.BeginSession`) and share one budget: what they build may total eight times the cap, no single string may be longer than the cap, a range is charged before it is built, and the render time is one second. Blocks may nest 24 deep and an expression 31 filters or operators deep, because Fluid parses and renders nesting by recursion and a deeper template ended the process with a stack overflow. Anything over these is `Template.TooComplex`. The five filters that can build far more than they are given (`date` with a width, `format_number`, `format_string`, `replace`, `join`) are estimated before they run.

**No template and no layout ever holds a code or a link that opens an account.** `OtpCode`, `ResetLink`, `InvitationLink` and `InvitationToken` (`SecretVariables`) reach Liquid as random letters, new for every message, and a layout is not given the message's variables at all, only its content. The values are put in at the end, in two places: the text a person reads, not joined to an address; and, for a link, the start of the `href` of an `<a>` or an `<area>`. From another site a message loads an ordinary `<img src>` and nothing else: no font, background, style sheet or frame. Tags that hold another document, or that programs read in two ways (`svg`, `select`, `noscript` and a few more), are not allowed, and neither is a script in an attribute (`onerror`) or in an address (`javascript:`). A design made in an email editor usually brings its fonts from another site, with `<link>` or `@import`: take them out, or publishing refuses it. The `<noscript>` that some editors write in a comment for Outlook is allowed.

Programs read HTML in their own ways, so a tag has to be written in the way that all of them read. A `<` stands only where a tag, an end tag or a comment starts. In the text, in a `<title>` and in the value of an attribute, write it as `&lt;`, unless a space, a line, a digit or `=` comes after it (`a < b`, `<3`). In a `<style>`, only a `<!--` that is closed before the style ends, or a tag that is its name alone (`<img>` in a comment), may stand. An end tag is its name alone. In a start tag, quotes stand around a value and nowhere else, and only ordinary spaces, tabs and lines part the words.

Publishing, rolling back, previewing and sending a test refuse what breaks these rules (`Notification.UnsafeContent`, with the language, the place and the site), and a filter that changes the code or the link, such as `split` or `slice`, because it would print random letters. To space out the digits of a code, use `letter-spacing` in a style. Between an address and a code there has to be a space or a line. A space counts when it stands in an element that also holds the code, and a line counts unless the element's own `style` or `hidden` takes it away; neither counts inside the `<` and `>`, or the quotes, around the address. No style sheet is read for this: what one hides there loads nothing by itself, and takes a click. A message that asks for more than is read of one is refused as well (`Template.TooComplex`): elements nested 512 deep, or formatting tags left open so that a browser would open more than 1,000 of them again. When it is already published, it goes out as plain text with its values. A message that is already published is never held back: what is wrong is taken out, the code or the link still arrives, on a line of its own at the end when it had no other place, and one Error line `notification.foreign-link-removed` names the template version or the layout to correct.

A code may stand in a subject. On the page of sent messages the subject of a message that carries a code or a link is shown only when its template names none of the four variables there. Otherwise, or when that template is gone, it reads `[redacted]`, a search does not find what was in it, and it is wiped together with the bodies. The log names an email by its type, never by its subject.

*In code:* `Auth/Auth.Infrastructure/Notifications/NotificationRenderingService.cs` and `FluidTemplateRenderer.cs`; the bounds live in `Auth/Auth.Infrastructure/Notifications/Liquid/`, the check of the finished message in `Auth/Auth.Infrastructure/Notifications/Finishing/`.

**Step 3 — the rendered message becomes one row in the outbox.** With `Notifications:UseOutbox` at its shipped default of `true`, the finished subject and both body versions are written to the `NotificationOutbox` table with status Pending, a signal is raised to wake the dispatcher, and the caller is told the send succeeded. **Because the row stores the already-rendered text, editing a template later never changes mail that is already queued.**

With `Notifications:UseOutbox` set to `false` the message is instead sent inline, inside the original request, and a delivery failure becomes the caller's failure.

**Step 4 — the background dispatcher picks the row up.** `NotificationOutboxDispatcher` is a hosted background service. It wakes either on the enqueue signal or after `Notifications:PollIntervalSeconds` (30). On waking it first returns any row that has been stuck in Processing for longer than `Notifications:StaleClaimMinutes` (5) back to Pending, then claims up to `Notifications:BatchSize` (20) rows in a single atomic database statement — so two dispatchers can never deliver the same message twice — and keeps draining batches until one comes back empty.

**Step 5 — the email channel sends it.** The dispatcher looks up a channel by type. **Only the email channel is registered**; a message for any other channel fails with "No delivery channel registered". The email channel opens one SMTP connection per message with a 30-second timeout, authenticates when a username is configured, sends, and disconnects. Port 465 uses implicit TLS; any other port uses STARTTLS.

**Step 6 — the row is closed out.** On success the row is marked Sent. For the six notification types that carry a live secret — email verification, password reset, organization invitation, ownership-transfer code, account-deletion verification and secret-operation challenge — **both bodies are overwritten with `[redacted]` at that moment**, so the delivery log can never be used to re-read someone's one-time code.

#### What happens when SMTP is down

**The user's operation already succeeded.** With the outbox on, success was reported back at Step 3, before any connection was attempted. Nothing the user did fails.

**The row is retried on a widening schedule.** Each failure increments the attempt count, records the error text on the row, and sets the next attempt at 1, 4, 16, 64 and then 256 minutes. After `Notifications:MaxAttempts` (5) the row is marked **Dead** and is never claimed again. Each attempt logs a Warning; the dead-letter logs an Error.

**Where to look:** the row itself, with its `AttemptCount` and `LastError`, at `GET /api/v1/notification-outbox` — the console shows it under **Notifications → Delivery log**, where a Retry or Dead row can be requeued by hand.

**Four failure modes are worth knowing because they do not look like failures:**

- **`Email:Enabled` is `false`** — the development default (the base file ships `true`). The channel logs what it would have sent and **reports success**, so the outbox row reads Sent and its body is redacted, even though no mail left the building. Whenever email is disabled, the one-time codes and password-reset links are additionally written to the log at Warning level — which is how you read them on a machine with no SMTP server. The sign-up and sign-in codes are the exception: their starts (`registration/start`, `email-code/start`) refuse while email is off, so signing up needs `Email:Enabled` on, and in Development the API then writes each code it sends to the log (`Development only - OTP for …`).
- **A malformed recipient address** is caught by the same handler as a network failure, so it consumes the whole retry budget before being dead-lettered, rather than failing immediately.
- **A missing or unpublished template** fails at Step 2, before anything is queued, and the failed resolution is cached for up to 15 minutes. Publishing from the console clears that cache immediately; editing the database by hand does not.
- **A username with no password** is treated as a configuration fault, not a transient one. It is logged as an Error naming `Email:Password` and the send is not attempted.

**Two startup tasks run alongside the dispatcher, and neither can block startup.** One checks that every system notification type has a published global email template and logs an Error listing any that do not — this is your first warning that the seed is incomplete. The other rebuilds the email-safe logo images, because some mail clients cannot display the format the console stores.

> **`welcome-email` is a seeded notification type with no template at all** — the only one of the 16 without one. It can never send. It is not a system type, so the startup check will not flag it.

### 4.11 Localization

The API answers in the caller's language. Seven languages are supported, and the same seven are supported by the two web applications:

| Code | Language | Text direction |
|---|---|---|
| `en` | English (the default) | left to right |
| `ar` | Arabic | right to left |
| `tr` | Turkish | left to right |
| `fr` | French | left to right |
| `zh` | Chinese | left to right |
| `ur` | Urdu | right to left |
| `fa` | Persian | right to left |

*In code:* the list is `SupportedCultures` in `Auth/Auth_Localization/Extensions/LocalizationServiceExtensions.cs`.

**Two families of translated text exist, and each has all seven languages.** English is the neutral file with no language suffix; the other six ship as satellite resources beside it.

| Family | What it holds | How a key is named |
|---|---|---|
| `DomainErrors` | The `detail` sentence of every published error code: business rules, validation rules and transport codes alike | The key **is** the error code, for example `User.InvalidCredentials` or `Http.RateLimited` |
| `AuthMessages` | Success messages that opt in to translation | Either a plain name or a dotted message code |

*In code:* `Auth/Auth_Localization/Resources/`.

**There is no third family for email content.** Email and notification bodies are not resource files at all — they live in the database and are edited in the console. That is [4.10](#410-how-a-notification-becomes-an-email).

**Success messages are translated only when the handler opts in** by returning a message code alongside its English text. **Exactly three exist in the entire codebase**: `ApiKey.Rotated`, `Invitation.AlreadyMember` and `Invitation.Joined`. Every other success message comes back in English.

#### How a client asks for a language

Four sources are consulted **in this order**, and the first one that yields a supported language wins:

1. The query string, `?culture=ar`
2. A culture cookie
3. The standard **`Accept-Language`** request header
4. The custom `X-Language` request header

**Use `Accept-Language`.** It is what this system's own two web applications send on every request.

**`X-Language` is last, which makes it a trap.** A client that sends `X-Language: ar` while its HTTP library also sends `Accept-Language: en` gets **English**, because the third source answered before the fourth was reached. If you use `X-Language`, you must make sure no `Accept-Language` header is present.

**An unsupported or malformed language never produces an error.** There is no 400 and no warning header. The value is ignored and the response comes back in English. A regional code falls back to its parent, so `ar-EG` resolves to `ar`.

*In code:* the provider list is at the end of `Auth/Auth_Localization/Extensions/LocalizationServiceExtensions.cs`.

**The user's stored `preferredLanguage` does not select the response language.** It becomes the `locale` claim in their token, and it decides which language their *notifications* are rendered in. The language of an API response is decided per request, by the four sources above, and by nothing else.

**Two tests fail the build if a translation file drifts.** `BaselineCoverageTests` compares both families across all seven languages in both directions — a key present in one file and missing from another fails, as does a `{0}` placeholder that appears in the English text but not the translation. `DomainErrorResourceCoverageTests` fails unless the neutral `DomainErrors` file holds exactly the codes published in `docs/api/error-codes.json`: none missing, none left over.

*In code:* both are in `Auth/Auth_API.Tests/Localization/`.

### 4.12 The Two Web Applications

Everything above describes the back end. The interface a human being actually uses is two React applications in `Auth_UI/`, and neither of them is part of the .NET solution.

| | Console | Accounts |
|---|---|---|
| Workspace name | `@authsystem/console` | `@authsystem/accounts` |
| Folder | `Auth_UI/apps/console` | `Auth_UI/apps/accounts` |
| Who it is for | An administrator running the platform | An end user managing their own account |
| Development address | `https://localhost:5173` | `https://localhost:5174` |
| Talks to | The API at `https://localhost:5101` by default | The same API |

Setting them up and running them is [3.6b](#36b-install-and-run-the-two-web-applications).

**Both are single-page applications built by Vite, and both are https-only in development, deliberately.** The port is fixed with `strictPort: true`, so if the port is already taken the server **exits** rather than choosing another one — a fallback port would not be in the API's allowed-origins list.

#### The five shared packages

Both applications are workspaces in one pnpm workspace, and they share five packages. Nothing has a single barrel file; you import the exact module, for example `@authsystem/ui/button`.

| Package | What it holds |
|---|---|
| `@authsystem/api` | The typed API client, the token store, cross-tab session sync, error helpers, the device identifier header |
| `@authsystem/auth` | The session context (`AuthProvider`, `useAuth`), the route guards, and the shared sign-in pages: login, forgot password, reset password, forced password change, two-factor verification, email verification, invitation acceptance |
| `@authsystem/i18n` | The seven languages, the loader, and the text-direction provider |
| `@authsystem/ui` | The shadcn/ui component library, the shared data table, and the layout shell |
| `@authsystem/account` | The screens both applications mount: profile, sessions, security, organizations |

#### How a session is held in the browser

**The server decides, per request, where the refresh token of the two applications goes.** The tokens are held in two different places on purpose:

- **The access token lives in memory only.** It is never written to disk. It is broadcast to the other tabs of the same origin so that they adopt a refresh instead of each racing their own.
- **The refresh token is out of JavaScript's reach once `IdentityProvider:SpaRefreshCookieEnabled` is on — the shipped default, inert until the origin list below is filled.** For a request whose `Origin` is listed in `IdentityProvider:FirstPartySpaOrigins`, the API puts the refresh token in a per-app cookie on its own host — `__Host-auth_rt_<16 hex of the origin's SHA-256>`, `HttpOnly`, `Secure`, `SameSite=Strict`, `Path=/` — and the response body carries the sentinel `"__cookie__"` instead. The app stores that sentinel under `auth.refreshToken` only as the hint that a session exists, and refreshes with `{ "renewalId": "<uuid>" }`, no token, and `credentials: "include"`. With the switch off (the rollback), or while the origin list is empty (the shipped state), the token comes in the body and is stored in `localStorage` as before; its first refresh after the switch is turned on migrates it to the cookie.

**The refresh token is single-use.** The server rotates it on every use and treats a second presentation of the same value as theft, revoking every token the account holds. Every tab shares it — through `localStorage`, or through the cookie jar — which is why the client takes a cross-tab lock before refreshing. With the cookie it also names each renewal: a random `renewalId`, the same for every tab and after a reload until an answer is stored. The server gives the same renewal, asked again, the same token, however often and however late, as long as that token is unused, so an answer that never arrived signs nobody out. (A token kept in `localStorage` has no such name: the client records that it is about to spend it, so a tab that dies mid-refresh can tell on the next load that it may have consumed a token without learning the outcome.) The server rotates atomically (two concurrent refreshes of one token: one wins, the other gets a sibling token, nobody is signed out), and answers a cookie token that comes without the name of the renewal that spent it once more within `Jwt:RefreshReplayGraceSeconds` of its rotation. An application's refresh token at the token endpoint has its own window, `Jwt:ApplicationRefreshReplayGraceSeconds` (30 seconds, 0 turns it off, 60 at most), and gets it only when the request's `client_id` names the application the token was issued to; a `client_id` naming any other client is refused with `Auth.InvalidClient` before anything is revoked. Neither window applies to the other's tokens, and both answer once. In the browser only the server's final refusal of the token, or the person's own sign-out, ends the session. A refresh answered with 429 or a 5xx, or not answered at all, leaves it as it was: the request that needed the new token is not sent and gets that failure, and the next one asks again. (A refresh token kept in `localStorage` is the exception: only a 429 leaves it, because it may already be spent.)

*In code:* `Auth_UI/packages/api/src/token-store.ts` and `tab-sync.ts`.

**One separate cookie does exist, and it is not the session.** Signing in also mints an HttpOnly identity-provider session cookie, which is what lets the authorization-code flow recognise an already-signed-in user. That cookie is why both development servers must run on https: a browser treats `http://localhost` and `https://localhost` as different sites and silently drops it, and the symptom is a sign-in that loops back to the login page with no error at all.

#### How the typed API client is generated

**The client is generated from the API's own OpenAPI document, not written by hand.** Run this from `Auth_UI/`, with the API already running:

```bash
pnpm gen:api
```

It overwrites `Auth_UI/packages/api/src/schema.d.ts`. Success looks like a changed file and no output; failure is a connection error, which means the API is not running.

**That script targets `http://localhost:5100/openapi/v1.json` — the plain-http port — while everything else in the applications defaults to `https://localhost:5101`.** Both work, because the API's `https` launch profile binds both ports. The mismatch is real, and it is confusing the first time you meet it.

**The OpenAPI document is served in Development only.** In any other environment there is no API document to generate from.

#### How route guards work

Three components do all the gating, and all three are render-time only:

| Component | Behaviour |
|---|---|
| `RequireAuth` | Shows a spinner while the session is being established; sends an unauthenticated visitor to `/login`, remembering where they were going. While a session is held but its account cannot be read, it says so in the page's place, with **Try again** and **Sign out**, and the address stays |
| `RequireAnonymous` | The inverse — keeps an already-signed-in user off the login and registration pages, returning them to where they were headed |
| `PermissionRoute` | Redirects to `/403` when the user's token does not carry the required permission. Used only in the console |

There is also `RequirePermission`, which hides a button or menu item rather than redirecting.

**These guards are convenience, not security.** They run in the user's browser, on claims decoded from the user's own token. The API re-checks every permission on every request, as described in [4.4](#44-permission-based-authorization). A guard that is missing is a user-experience bug, not an open door.

**One console route has no permission guard: `/organizations`.** Unlike `/users`, `/roles` and `/api-keys`, it is reachable by any signed-in administrator. The page itself then chooses between the platform-wide list and the user's own memberships based on whether they hold `organizations:read`.

**The accounts application has no permission guards at all, and no `/403` route.** Every screen in it is about the signed-in user's own account, so authentication is the only gate it needs.

#### Sign-up and password managers

Self-registration in the accounts application is two screens, and the second one ends in the step where a password manager decides whether it has just seen a new credential worth saving. Since OI-215 the code screen is the sign-in page's code flow: once the code matched, the server names the next step, and for a new account that is «Complete your account» on the same screen. The screens are:

| Screen | What it asks for | What it sends |
|---|---|---|
| `/register` | The email address, nothing else | `POST /api/v1/Auth/email-code/start` with the address and the display language (OI-215; `registration/start` before) |
| `/register/verify` | The six-digit code that was mailed to that address; then, for a new account, the fields the settings ask for (a first and last name, a password, or none); an address that already has an account signs in instead | `POST /api/v1/Auth/email-code/verify` with the pending handle and the code, then `POST /api/v1/Auth/registration/complete` with the handle, the code and the fields asked — never the address (`email-code/sign-in` for an existing account) |
| `/register/complete` | Nothing: the former third screen, kept as an address | Redirects to `/register/verify`, which asks for the code again (a matched code is never stored) |

**«Complete your account» shows the address in a real, read-only field with `autocomplete="username"`.** That field exists for password managers: it is the field they pair the new password with, so the saved entry carries the address a person can sign in with. The password field carries `autocomplete="new-password"` and a show/hide button instead of a "confirm password" field. When the account is created the form is removed from the page before the application navigates, and where the browser supports the Credential Management API the credential is offered to it directly.

**Whether a given password manager actually saves the credential cannot be checked by the automated suites.** The browser-driven tests run without any password manager, and no password manager exposes its prompt to automation. So this is a manual check, and it is recorded here rather than assumed. Run it on a real deployment (or on the two development servers over https) after any change to `Auth_UI/packages/auth/src/pages/email-code-flow.tsx` or to `Auth_UI/packages/auth/src/password-field.tsx`, and write the date and the result into the table.

**The procedure, once per row:**

1. Sign out of the manager's existing entry for the site, so a stale entry cannot be mistaken for a new one.
2. Open `/register`, enter an address you can read mail for, and go through the code screen.
3. On «Complete your account» (still `/register/verify`), click into the password field. Note whether the manager offers to generate a password.
4. Enter the names and a password and press **Create account**.
5. Note whether the manager offers to save. Open the saved entry and check that its username is the **full address**, not a masked form and not empty.
6. Sign out, open `/login`, and note whether the manager fills both fields from that entry.

| Password manager | Offers to generate on the password field | Offers to save on Create account | Saved username is the full address | Fills the sign-in form later | Last run (date, result) |
|---|---|---|---|---|---|
| Chrome — Google Password Manager | | | | | not yet run |
| Microsoft Edge — built-in | | | | | not yet run |
| Firefox — built-in | | | | | not yet run |
| Safari on macOS — iCloud Keychain | | | | | not yet run |
| Safari on iOS — iCloud Keychain | | | | | not yet run |
| 1Password — browser extension | | | | | not yet run |
| Bitwarden — browser extension | | | | | not yet run |

**If a row fails, fix the screen, not the row.** The two things a manager keys on are the read-only username field beside the password and a form submission that is followed by leaving the page; both are deliberate in the completion screen, and a manager that ignores one of them is a finding about that screen.

---

## 5. API Reference

Every endpoint below obeys the same handful of rules: which address you call, what a success body looks like, what an error body looks like, how enumerated values are spelled, and how lists are paged and sorted. Those rules are written out once here and are not repeated on each endpoint.

**Where the API listens in development.** There are four addresses. Use the first one unless you have a specific reason not to.

| Address | What it is | When to use it |
|---|---|---|
| `https://localhost:5101` | The API itself, over HTTPS | **The default choice.** Both web applications are built against this address, and a browser only keeps the sign-in cookie over HTTPS |
| `http://localhost:5100` | The API itself, over plain HTTP | A quick command-line probe only. The browser sign-in flow does not complete on it |
| `https://localhost:7159` | The API Gateway, over HTTPS | When you want the gateway's routing and rate limits in the path, the way production has them |
| `http://localhost:5034` | The API Gateway, over plain HTTP | The same, without transport security |

The API listens on `https://localhost:5101` **only** when you start it with the `https` launch profile. Started with no profile it listens on `http://localhost:5100` and nothing else. [Section 3.6](#36-running-the-api-and-gateway) gives the exact command and the line you should see in the console.
*In code:* `Auth/Auth_API/Properties/launchSettings.json`, `Auth/API_Gateway/Properties/launchSettings.json`.

**Production addresses are not in this repository.** Every committed configuration value for a public origin is a placeholder such as `{{JWT_ISSUER_URL}}`. Do not copy a hostname out of this guide into a production client.

**The version segment is part of the path, and `v1` is its only value today.** A client writes it literally: `/api/v1/auth/login`. The route template behind it is `api/v{version:apiVersion}`, and exactly one version — `1.0` — is declared anywhere in the code, so no other value matches. Two alternative ways of naming a version are also registered, the request header `X-Api-Version` and the query-string parameter `api-version`, but neither can replace the path segment: without the segment the route does not match at all, so the header and the query string are only ever redundant. Three groups of endpoints carry no version segment because they are fixed public addresses: the three discovery endpoints under `/.well-known/`, the three public policy pages under `/privacy`, and the two health endpoints `/health` and `/ready`.
*In code:* `Auth/Auth_API/Program.cs:700-715`.

**Route matching ignores letter case.** The route templates spell some segments with a capital letter, because they are generated from the C# class name — `UsersController` produces `/api/v1/Users`. ASP.NET Core matches routes case-insensitively, so `/api/v1/users` reaches the same action. The index in 5.0 prints the literal template casing so you can see what the code actually declares; the per-endpoint sections that follow use lowercase. Both work.

**Most endpoints need a bearer token.** Send it as the request header `Authorization: Bearer <access token>`, where the access token is the `token.accessToken` value that signing in returned. Endpoints marked *Anonymous* in the tables take no token. Endpoints marked with a permission code need a token whose permission claims satisfy that code — the matching rule is in [4.4](#44-permission-based-authorization), and the catalogue of codes is in [Section 11](#11-permission-matrix).
*Where the token goes:* in the `Authorization` header, and nowhere else. A token sent as an `access_token` query-string parameter or form field is never read, so the request is anonymous: no bearer scheme registers a hook that reads another source, because the revocation check reads the header alone (`Auth/Auth_API/Common/Authentication/BearerSchemeRegistration.cs`; guarded by `BearerTokenIntakeConformanceTests`).

**There is no response envelope.** A successful body is the object itself. There is no `success` flag, no `data` wrapper and no `message` field around it — if a description below says the response is a `UserDto`, then the whole body is that user object. Three serialization rules apply to every response: property names are camelCase; **any property whose value is null is omitted from the body entirely**, so a client must treat "absent" and "null" as the same thing; and every date-time value is written in Coordinated Universal Time (UTC) with a trailing `Z`, for example `2026-03-12T10:00:00Z`.
*In code:* `Auth/Auth_API/Program.cs:688-697`.

**A paged list is a small object whose item array is named after the entity, not `items`.** The user list calls its array `users`, the audit-log list calls its array `logs`, and so on. The remaining fields are the same everywhere:

```json
{
  "users": [],
  "totalCount": 42,
  "pageNumber": 1,
  "pageSize": 20,
  "totalPages": 3,
  "hasPreviousPage": false,
  "hasNextPage": true
}
```

`totalPages`, `hasPreviousPage` and `hasNextPage` are computed from the other three; the server sends them so the client does not have to.
*In code:* `Auth/Auth.Application/DTOs/UserDto.cs:65-74`.

**Errors come back as `application/problem+json`, and `code` is the member to branch on.** `code` is always present and is always one of the codes published in [`docs/api/error-codes.json`](../docs/api/error-codes.json), such as `User.InvalidCredentials`. `detail` is the sentence for that code, translated into the caller's language. `title` is the framework's reason phrase, such as `Bad Request`, and never the code. `errors` appears only when a validation result has two or more failures, as `{ code, pointer }` entries. There is no `correlationId` member. [Section 4.3](#43-error-handling-erroror-pattern) gives every member, the error-type-to-status mapping, the codes of the errors the framework produces, and examples; [ADR 0001](../docs/adr/0001-error-contract.md) records the decision.

**HTTP 429 Too Many Requests is the same problem from the API and from the gateway.** Its `code` is `Http.RateLimited`, it has a `title` and no `type`, and the wait is the standard `Retry-After` header, in whole seconds, rounded up. There is no `retryAfter` member in the body:

```http
HTTP/1.1 429 Too Many Requests
Content-Type: application/problem+json
Retry-After: 43
```

```json
{
  "title": "Too Many Requests",
  "status": 429,
  "detail": "Too many requests. Please try again later.",
  "instance": "/api/v1/auth/login",
  "code": "Http.RateLimited",
  "traceId": "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-00"
}
```

A window policy supplies its own wait. When the limiter supplies none — a concurrency limit frees a slot when work finishes, not on a clock — the API sends 5 seconds and the gateway sends 60.

*In code:* the two `OnRejected` callbacks, `Auth/Auth_API/Program.cs:1018-1052` and `Auth/API_Gateway/Program.cs:334-374`. They set the status and the header only; the status-code pages write the body.

**The API itself rate-limits only two things, and there is no general limit.** Two named policies exist, both counted per client IP address over a rolling window: `login` allows **20 requests per 60 seconds**, and `password-reset` allows **10 requests per 60 seconds**. Only the endpoints marked with a policy in the tables below are limited; every other endpoint on the API has no limit at all, deliberately. The gateway is where broad limits live, and it applies its own four policies to whole path prefixes — see [4.8](#48-api-gateway-yarp).
*In code:* `Auth/Auth_API/Program.cs:770-840`; the numbers come from `RateLimiting:LoginPermitLimit`, `RateLimiting:LoginWindowSeconds`, `RateLimiting:PasswordResetPermitLimit` and `RateLimiting:PasswordResetWindowSeconds` in `Auth/Auth_API/appsettings.json:241-247`.

**Enumerated values travel as their names, spelled exactly as the code declares them.** A user's status is the string `"Active"`, never the number `1`; a sort direction is `"Asc"` or `"Desc"`. Two enumerations override this and use lower-case names fixed by the specification they implement: a token type hint is `"access_token"` or `"refresh_token"`, and a device type is `"unknown"`, `"desktop"`, `"mobile"` or `"tablet"`.
*In code:* `Auth/Auth_API/Program.cs:692`; the two exceptions are `Auth/Auth.Domain/Enums/TokenTypeHint.cs` and `Auth/Auth.Domain/Enums/DeviceType.cs`.

**Every list endpoint takes the same paging and sorting parameters, and going outside their limits is an error, not a silent correction.** All four are optional.

| Parameter | Type | Default | Limit, and what happens outside it |
|---|---|---|---|
| `pageNumber` | integer | `1` | Must be 1 or more. `0` or a negative number returns **400 Bad Request** |
| `pageSize` | integer | `20` — **except the audit-log endpoints, where it is `50`** | Must be between 1 and 100 inclusive. `0`, `101` or `1000` returns **400 Bad Request**; the server does **not** quietly clamp it to 100 |
| `sortBy` | string | `null`, meaning the endpoint's own default order | Must be a field name on that endpoint's allow-list, compared case-insensitively. Anything else returns **400 Bad Request**; it is **not** ignored |
| `sortDirection` | string | `"Asc"` — **except the notification-outbox list, where it is `"Desc"`** | `"Asc"` or `"Desc"` |

**Each endpoint has its own allow-list of sortable fields**, kept in one file so the API and the console cannot drift apart. The names are camelCase, exactly as a client sends them. For the user list, for example, the allowed values are `name`, `displayName`, `firstName`, `lastName`, `email`, `status`, `emailConfirmed`, `phoneConfirmed`, `twoFactorEnabled`, `preferredLanguage`, `timeZone`, `createdAt`, `modifiedAt` and `lastLoginAt`. Some columns are deliberately absent: `phoneNumber` cannot be sorted on because the stored value is per-user encrypted text, and identifiers, JSON blobs and secret hashes are excluded on purpose.
*In code:* `Auth/Auth.Domain/Constants/SortFields.cs`; the bounds above are enforced in `Auth/Auth.Application/Validators/Rules/SharedValidationRules.cs:74-90` and `:160-168`.

**Two list endpoints use their own bounds instead of the shared ones.** Sign-in history (`GET /api/v1/Auth/login-history`) takes `take` rather than a page, between 1 and 100, default 20. The dashboard's credential-expiry endpoint takes `horizonDays` between 1 and 365, default 14, while every other dashboard endpoint takes `days` between 1 and 90, default 30.

**Status codes used across the API:**

| Code | Meaning |
|---|---|
| 200 | Success, with a body |
| 201 | Created, with a body |
| 202 | Accepted — the work was queued, not finished |
| 204 | Success, deliberately with no body |
| 302 | Redirect (only the browser-facing sign-in and policy endpoints) |
| 304 | Not Modified (only the public policy pages, in answer to `If-None-Match`) |
| 400 | The request was rejected: validation failure or a broken business rule |
| 401 | No token, an expired token, or a token that has been revoked |
| 403 | Authenticated, but the token lacks the required permission — also what a missing or wrong gateway token returns |
| 404 | No such record, or no such route |
| 409 | Conflict, for example a duplicate email or a stale `rowVersion` |
| 429 | Rate limited — `Http.RateLimited`, with a `Retry-After` header; see above |
| 500 | Unhandled server-side failure — `Http.Unexpected` |
| 503 | A dependency, such as the database, is unreachable — `Http.Unavailable`, with a `Retry-After` header. Through the gateway, an unreachable API is 502 or 504 with the same code |

### 5.0 Endpoint Index

**This list was built from the controllers at an earlier count and may miss actions added since; the controllers’ `[Http…]` attributes are the source.** It covers the areas that do not get their own worked example further down too. Paths are printed with the literal casing the route templates declare; route matching ignores case, so a lowercase path reaches the same action.

How to read the last column. **Anonymous** means no token is required. **Authenticated** means any valid access token will do and no permission is checked. A code such as `users:read` means the token's permission claims must satisfy that code. `login` and `password-reset` name the rate-limit policy that applies — 20 and 10 requests per 60 seconds respectively, counted per client IP address.

#### Discovery — 3 endpoints

These three carry no `/api/v1/` segment. They are the fixed addresses another system reads to learn how to verify this one's tokens.

| Method | Path | What it does | Auth |
|---|---|---|---|
| GET | `/.well-known/openid-configuration` | The OpenID Connect discovery document — the addresses of every endpoint a standards-based client needs | Anonymous |
| GET | `/.well-known/jwks.json` | The public signing keys as a JSON Web Key Set, so another service can verify a token offline | Anonymous |
| GET | `/.well-known/public-key.pem` | The same signing key as plain PEM text, for tools that cannot read a key set | Anonymous |

#### Authentication — 35 endpoints

| Method | Path | What it does | Auth |
|---|---|---|---|
| POST | `/api/v1/Auth/login` | Sign in with email and password; also mints the browser sign-in cookie | Anonymous · `login` |
| POST | `/api/v1/Auth/registration/start` | Begin a sign-up: mail a code to an address, create nothing | Anonymous · `register` |
| POST | `/api/v1/Auth/registration/verify` | Check the mailed code against the sign-up handle | Anonymous · `registration-followup` |
| POST | `/api/v1/Auth/registration/complete` | Create the account for the proven address and sign it in | Anonymous · `registration-followup` |
| POST | `/api/v1/Auth/email-code/start` | Begin a sign-in or sign-up by emailed code: one message to the address, the same answer for every address | Anonymous · `register` |
| POST | `/api/v1/Auth/email-code/verify` | Check the emailed code without spending it, and say what comes next | Anonymous · `registration-followup` |
| POST | `/api/v1/Auth/email-code/sign-in` | Spend the emailed code to sign in; also mints the browser sign-in cookie | Anonymous · `login` |
| POST | `/api/v1/Auth/email-code/recover` | Spend the emailed code to bring back an account waiting for deletion | Anonymous · `login` |
| POST | `/api/v1/Auth/remove-password` | Remove one's own password, after a recent sign-in that proved it | Authenticated |
| GET | `/api/v1/Auth/external-providers` | List the external sign-in buttons a login screen should draw | Anonymous |
| POST | `/api/v1/Auth/external/google/code` | Turn the one-time code Google sent to an app's callback page into the ID token the sign-in presents; refuses a request without a listed first-party `Origin` | Anonymous · `external-code` |
| POST | `/api/v1/Auth/external-login` | Sign in with a Google or Apple identity token instead of a password | Anonymous · `login` |
| POST | `/api/v1/Auth/refresh` | Trade a refresh token for a new pair of tokens | Anonymous |
| GET | `/api/v1/Auth/authorize` | The OAuth 2.0 authorization endpoint. Redirects the browser back to the application with a one-time code, or to the accounts application's sign-in page | Anonymous |
| POST | `/api/v1/Auth/token` | The OAuth 2.0 token endpoint. Trades that one-time code for tokens. Takes form-encoded fields, not JSON | Anonymous · `token` |
| POST | `/api/v1/Auth/logout` | End this session, revoke its tokens and clear the sign-in cookie | Authenticated |
| POST | `/api/v1/Auth/change-password` | Change one's own password, knowing the current one | Authenticated |
| POST | `/api/v1/Auth/change-password/sign-in` | Choose the new password an account owes, with the ticket its sign-in answered, and complete that sign-in | Anonymous · `login` |
| POST | `/api/v1/Auth/forgot-password` | Start a password reset; emails a reset link | Anonymous · `login` |
| POST | `/api/v1/Auth/reset-password` | Finish a password reset using the token from that link | Anonymous · `password-reset` |
| GET | `/api/v1/Auth/sessions` | List one's own signed-in sessions | Authenticated |
| DELETE | `/api/v1/Auth/sessions/{sessionId}` | End one of one's own sessions | Authenticated |
| DELETE | `/api/v1/Auth/sessions` | End all of one's own sessions except the current one | Authenticated |
| GET | `/api/v1/Auth/devices` | List the browsers this account has signed in from | Authenticated |
| DELETE | `/api/v1/Auth/devices/{deviceId}` | Forget a browser: end every session it still holds, and its single sign-on | Authenticated |
| GET | `/api/v1/Auth/login-history` | One's own recent sign-in attempts, successful and failed | Authenticated |
| GET | `/api/v1/Auth/me` | Echo the caller's own token claims. Reads no database row | Authenticated |
| GET, POST | `/api/v1/Auth/userinfo` | The OpenID Connect UserInfo endpoint, for applications: the user's profile, read at the call and limited to the token's scopes | An application's access token only |
| POST | `/api/v1/Auth/revoke` | Revoke a token (RFC 7009). Anonymous by design: the token is the credential | Anonymous · `token` |
| POST | `/api/v1/Auth/send-verification-email` | Email a fresh verification code to the signed-in caller | Authenticated · `login` |
| POST | `/api/v1/Auth/verify-email` | Confirm an email address with the code. Two behaviours — see [5.2](#52-authentication) | Anonymous · `login` |
| POST | `/api/v1/Auth/resend-verification-email` | Re-send the verification code to an address, no sign-in needed | Anonymous · `login` |
| POST | `/api/v1/Auth/deletion/request` | Step 1 of deleting an account without signing in: email a code | Anonymous · `login` |
| POST | `/api/v1/Auth/deletion/confirm` | Step 2: prove the mailbox with that code and schedule the deletion | Anonymous · `login` |
| POST | `/api/v1/Auth/deletion/recover` | Cancel a scheduled deletion using the password, and sign in | Anonymous · `login` |
| POST | `/api/v1/Auth/deletion/recover-external` | The same, for an account that has no password and uses Google or Apple | Anonymous · `login` |

#### Two-Factor Authentication — 10 endpoints (status, recovery codes and replacing the app are in [5.3](#53-two-factor-authentication))

| Method | Path | What it does | Auth |
|---|---|---|---|
| POST | `/api/v1/auth/2fa/setup` | Produce a secret and a QR-code address for an authenticator app, and say whether `enable` will also need an emailed code | Authenticated, signed in within `TwoFactor:ReauthenticationMaxAgeMinutes` |
| POST | `/api/v1/auth/2fa/email-code` | Email a code to the confirmed address of an account turning on its first second factor (while `Email:Enabled` is on) | Authenticated, signed in within `TwoFactor:ReauthenticationMaxAgeMinutes` · `two-factor-email-code` |
| POST | `/api/v1/auth/2fa/enable` | Turn two-factor on after checking one code, and the emailed code when `setup` asked for it; returns the recovery codes | Authenticated, signed in within `TwoFactor:ReauthenticationMaxAgeMinutes` |
| POST | `/api/v1/auth/2fa/verify` | Finish a sign-in that stopped for two-factor. **Anonymous**, because the sign-in has not happened yet | Anonymous · `login` |
| POST | `/api/v1/auth/2fa/verify/email-code` | Email a new code for a pending sign-in, for an account whose second factor is the emailed code: the resend (the sign-in emailed the first one itself) | Anonymous · `login` |
| POST | `/api/v1/auth/2fa/step-up` | Prove the second factor inside the current session, so the session counts as two-factor from its next refresh | Authenticated · `login` |
| POST | `/api/v1/auth/2fa/disable` | Turn two-factor off after checking an authenticator code or a recovery code; signs out every other session and emails the owner (when `Email:Enabled`) | Authenticated, signed in within `TwoFactor:ReauthenticationMaxAgeMinutes` |
| POST | `/api/v1/auth/2fa/email/enable` | Start making the emailed code the account's second factor: email a code to the confirmed address | Authenticated, signed in within `TwoFactor:ReauthenticationMaxAgeMinutes` · `two-factor-email-code` |
| POST | `/api/v1/auth/2fa/email/confirm` | Bind the emailed code with that code; returns recovery codes when the account had none | Authenticated, signed in within `TwoFactor:ReauthenticationMaxAgeMinutes` · `login` |
| POST | `/api/v1/auth/2fa/email/disable` | Switch the emailed code off: without a code, email one (202); with it or a recovery code, switch off (204) | Authenticated, signed in within `TwoFactor:ReauthenticationMaxAgeMinutes` · `two-factor-email-code` |

**Setup, the email code, enable, disable and the three `email/*` endpoints need a recent sign-in, or a recent proof.** The session the access token belongs to must have signed in, or proved the person again ([below](#proving-the-person-in-place--4-endpoints)), no longer ago than `TwoFactor:ReauthenticationMaxAgeMinutes` (default 15, from 5 to 60, read per request); the tables here and below write that as "signed in within". A refreshed token keeps its session, so refreshing does not make an old sign-in recent. An older session — or a token that carries no session — is answered **403 `Auth.ReauthenticationRequired`** before anything else runs: prove the person in place and retry, with nothing signed out. It is 403 and not 401 on purpose: a client refreshes and replays on a 401, and the refreshed token belongs to the same old session. Branch on the code, not on the status: `TwoFactor.LockedOut` is a 403 too.
*In code:* `Auth/Auth.Application/Features/Authentication/Common/ReauthenticationGuard.cs`.

#### Proving the person in place — 4 endpoints

A signed-in person whose change was answered `Auth.ReauthenticationRequired` proves themself where they stand, and goes on from there: the proof a sign-in of the same account would ask for, with no new sign-in, no new token and nothing signed out. Signing out and back in stays as the way out.

| Method | Path | What it does | Auth |
|---|---|---|---|
| GET | `/api/v1/auth/reauthentication` | What this account must prove: `passkey`, `password`, `emailCode`, `secondStep` (`None`, `AuthenticatorApp`, `EmailCode`, `RecoveryCodeOnly`) and `canProveInPlace`. The requests below check the same rule | Authenticated · `sign-in-page` |
| POST | `/api/v1/auth/reauthentication/email-code` | Email the code this account's proof asks for, and answer the masked address. A new code replaces the one before it. It stops once the account has had 5 emailed codes in 24 hours, of the 10 a day every purpose shares: a stolen token reaches this endpoint, and what it cannot spend stays the owner's, for a sign-in | Authenticated · `two-factor-email-code` |
| POST | `/api/v1/auth/reauthentication` | Prove it, in one request: `password`, or the `emailCode` of an account without one, and `secondStepCode` (with `useRecoveryCode` for a recovery code). `204` | Authenticated · `login` |
| POST | `/api/v1/auth/reauthentication/passkey` | Prove it with a passkey of this account, alone, answering `auth/passkeys/assertion/options`. `204`; 404 while passkeys do not run | Authenticated · `login` |

- **What it asks.** A passkey the account can use, alone; or the password, on a confirmed address, then the second step a sign-in would ask for; or, with no password and email on, the emailed code, then the authenticator app when it is on. An administrator whose only usable factor is a passkey proves with that passkey alone, and so does an account whose flag sends a sign-in to a second step no factor row can answer. An account none of these fits answers `canProveInPlace: false`, and its way forward is a sign-in.
- **What it records.** `UserSessions.LastProofAt` and `UserSessions.LastProofMethods`: when, by the API's clock, and what **that one proof** proved, never what the session ever proved. A session that proved two factors an hour ago and a password just now has proved a password just now, so a change that needs two factors still refuses it. A change reads the sign-in while it is recent, and this record after it. `AuthMethods` is raised by the proof and never lowered, so the session's next token and its single sign-on session say what it proved.
- **Only for the tokens issued after it.** Past the sign-in, a proof counts only for an access token whose `iat` is at or after it, read to its second. The sign-out the window replaced ended every copy of the session's token; a proof given in one browser must not serve a copy held somewhere else. So the window refreshes this browser's token before it hands back, and the refresh token never leaves that browser. In the legacy storage mode, a copied refresh token can still mint a token after the proof.
- **What goes on by itself.** The change that was refused, with what the person typed: the step stays under the window, and the proof sends the refused request again, once. Switching the emailed code on, confirming it and switching it off; setting up the app and enabling it; new recovery codes; a new app; removing a passkey, with the passkey that was confirmed. A change whose own request carried an authenticator code is the exception: a code is accepted only while its time step is newer than the last one accepted, so a proof that spent the app's code leaves the held code unusable. Sending it anyway would be counted against the factor and answered as a code someone else used. So that form keeps its place, empty, and asks for the next code. The confirm step of a new app keeps the secret just scanned and asks for the new app's next code. A proof with a passkey or a recovery code leaves a held code good, and the change goes on.
- **What it does not do.** It lifts no lock and clears no count of wrong passwords: a wrong password is counted as at the sign-in page, through one door (`PasswordDoor`). The proof itself issues no token and emails nobody, because nothing about the account changed. A passkey of another account answers `400 Passkey.NotThisAccount`, before anything of that passkey is recorded, and logs `passkey.not-this-account`. The audit log records `session.reauthenticated`, with what the proof proved, the address and the browser, never the proof; and a failure row of the same action when the first secret was right and the second step was refused.
- **Who it does not answer.** A token with no live session gets `403 Auth.ReauthenticationRequired` here too: it can only sign in again.

*In code:* `Auth/Auth.Domain/ValueObjects/ReauthenticationRequirement.cs`, `Auth/Auth.Application/Features/Authentication/Reauthenticate/`, `Auth_UI/packages/auth/src/reauthenticate-dialog.tsx`.

#### Passkeys — 10 endpoints (S20; every one answers 404 while passkeys do not run — see [5.3b](#53b-passkeys))

| Method | Path | What it does | Auth |
|---|---|---|---|
| POST | `/api/v1/auth/passkeys/registration/options` | Start adding a passkey: the WebAuthn options, and a five-minute challenge held server-side behind a `__Host-` cookie | Authenticated, signed in within `TwoFactor:ReauthenticationMaxAgeMinutes` · `login` |
| POST | `/api/v1/auth/passkeys/registration/email-code` | Email a code to the confirmed address of an account adding its first qualifying factor, or an ordinary account adding a passkey beside its only factor, a passkey (OI-358 B) (while `Email:Enabled` is on) | Authenticated, signed in within `TwoFactor:ReauthenticationMaxAgeMinutes` · `two-factor-email-code` |
| POST | `/api/v1/auth/passkeys/registration/verify` | Finish adding it: check the browser's response and store the passkey | Authenticated, signed in within `TwoFactor:ReauthenticationMaxAgeMinutes` · `login` |
| GET | `/api/v1/auth/passkeys` | The caller's live passkeys | Authenticated · `sign-in-page` |
| PATCH | `/api/v1/auth/passkeys/{id}` | Rename one | Authenticated · `sign-in-page` |
| DELETE | `/api/v1/auth/passkeys/{id}` | Remove one; ends the caller's other sessions | Authenticated, signed in within `TwoFactor:ReauthenticationMaxAgeMinutes` · `login` |
| POST | `/api/v1/auth/passkeys/lookup` | The sign-in page's question after the address (OI-280): `{ "passkey": true }` when the address has a live passkey here, `{ "passkey": false }` for every other address, known or not — the same status, shape and headers for both, and nothing else | Anonymous, first-party `Origin` only · `passkey-lookup` |
| POST | `/api/v1/auth/passkeys/assertion/options` | Start a passkey sign-in: WebAuthn options that name no credential, and a five-minute challenge behind the `__Host-` cookie; a reloaded page gets its live challenge again | Anonymous, first-party `Origin` only · `sign-in-page` |
| POST | `/api/v1/auth/passkeys/assertion/verify` | Sign in with a passkey: check the browser's answer and issue the session | Anonymous, first-party `Origin` only · `login` |
| POST | `/api/v1/auth/passkeys/assertion/recover` | Sign in with a passkey to an account waiting for deletion, and cancel the deletion | Anonymous, first-party `Origin` only · `login` |

#### Users — 43 endpoints

| Method | Path | What it does | Permission |
|---|---|---|---|
| GET | `/api/v1/Users` | Paged list of users | `users:read`; adding `includeDeleted=true` also needs `users:manage` |
| GET | `/api/v1/Users/{id}` | One user | `users:read` |
| POST | `/api/v1/Users` | Create a user as an administrator | `users:create` |
| GET | `/api/v1/Users/creation-options` | Whether email sending is on, and how many people each batch takes | `users:create` |
| POST | `/api/v1/Users/bulk/check` | Check up to 100 addresses before adding them | `users:create` |
| POST | `/api/v1/Users/bulk/welcome` | Add up to 100 people without a password, and send each the welcome message | `users:create` |
| POST | `/api/v1/Users/bulk` | Add up to 20 people by manual entry, each with a password | `users:create` |
| POST | `/api/v1/Users/{id}/welcome` | Send the welcome message again | `users:create` |
| PUT | `/api/v1/Users/{id}` | Update a user's profile | `users:update` |
| DELETE | `/api/v1/Users/{id}` | Soft-delete: the row stays, marked deleted | `users:delete` |
| DELETE | `/api/v1/Users/{id}/permanent` | **Irreversible.** Purge an already soft-deleted account and everything attached to it | `users:purge` |
| POST | `/api/v1/Users/{id}/roles` | Give a user a role | `users:manage-roles` |
| GET | `/api/v1/Users/{id}/roles` | The roles a user holds | `users:read` |
| DELETE | `/api/v1/Users/{id}/roles/{roleId}` | Take a role away | `users:manage-roles` |
| GET | `/api/v1/Users/{id}/organization-roles` | The roles a user holds through organizations | `users:read` |
| GET | `/api/v1/Users/{id}/organizations` | The organizations a user belongs to | `users:read` |
| GET | `/api/v1/Users/{id}/applications` | The applications a user may reach | `users:read` |
| GET | `/api/v1/Users/{id}/permissions` | Permissions granted to the user directly | `users:read` |
| POST | `/api/v1/Users/{id}/permissions` | Grant one permission directly | `users:manage-permissions` |
| DELETE | `/api/v1/Users/{id}/permissions/{permissionId}` | Take that direct grant away | `users:manage-permissions` |
| POST | `/api/v1/Users/{id}/lock` | Lock an account, with a reason and an optional duration | `users:manage` |
| POST | `/api/v1/Users/{id}/unlock` | Unlock it | `users:manage` |
| POST | `/api/v1/Users/{id}/activate` | Move the account to Active | `users:manage` |
| POST | `/api/v1/Users/{id}/deactivate` | Move the account to Inactive | `users:manage` |
| PUT | `/api/v1/Users/{id}/account-type` | Move the account between the team and the people who use the applications | `users:update` |
| POST | `/api/v1/Users/{id}/two-factor/reset` | Reset the account's second factor | `users:reset-two-factor` |
| POST | `/api/v1/Users/{id}/password-reset` | Email the account a link to set a password | `users:manage` |
| GET | `/api/v1/Users/me` | The caller's own full profile, read from the database | Authenticated |
| PUT | `/api/v1/Users/me` | Update the caller's own profile | Authenticated |
| PUT | `/api/v1/Users/me/profile-image` | Set one's own picture from an already uploaded image key | Authenticated |
| DELETE | `/api/v1/Users/me/profile-image` | Remove one's own picture | Authenticated |
| GET | `/api/v1/Users/me/applications` | The applications the caller may reach | Authenticated |
| GET | `/api/v1/Users/me/ui-preferences` | One's own display settings, as a key-to-value map | Authenticated |
| PUT | `/api/v1/Users/me/ui-preferences/{key}` | Store one display setting | Authenticated |
| DELETE | `/api/v1/Users/me/ui-preferences/{key}` | Remove one display setting | Authenticated |
| GET | `/api/v1/Users/views` | The Users page's saved views: one's own, and those shared | `users:read` |
| POST | `/api/v1/Users/views` | Save a view | `users:read` |
| PUT | `/api/v1/Users/views/{viewId}` | Change one's own view | `users:read` |
| DELETE | `/api/v1/Users/views/{viewId}` | Delete one's own view; with `users:manage`, a shared one too | `users:read` |
| PUT | `/api/v1/Users/{id}/profile-image` | Set another user's picture | `users:update` |
| DELETE | `/api/v1/Users/{id}/profile-image` | Remove another user's picture | `users:update` |
| POST | `/api/v1/Users/me/deletion` | Ask to delete one's own account, proving the mailbox with an emailed code | Authenticated · `login` |
| POST | `/api/v1/Users/me/deletion/send-code` | Email that code | Authenticated · `login` |

#### Roles — 9 endpoints

| Method | Path | What it does | Permission |
|---|---|---|---|
| GET | `/api/v1/Roles` | List roles, optionally for one application | `roles:read` |
| GET | `/api/v1/Roles/{id}` | One role | `roles:read` |
| GET | `/api/v1/Roles/{id}/users` | Paged list of the users holding the role | `roles:read` |
| GET | `/api/v1/Roles/{id}/applications` | The applications the role relates to | `roles:read` |
| POST | `/api/v1/Roles` | Create a role | `roles:create` |
| PUT | `/api/v1/Roles/{id}` | Rename a role or change its description | `roles:update` |
| DELETE | `/api/v1/Roles/{id}` | Delete a role | `roles:delete` |
| POST | `/api/v1/Roles/{id}/permissions` | Add a permission to a role | `roles:update` |
| DELETE | `/api/v1/Roles/{id}/permissions/{permissionId}` | Take a permission away from a role | `roles:update` |

#### Permissions — 9 endpoints

| Method | Path | What it does | Permission |
|---|---|---|---|
| GET | `/api/v1/Permissions` | List permissions, optionally for one application | `permissions:read` |
| GET | `/api/v1/Permissions/{id}` | One permission | `permissions:read` |
| GET | `/api/v1/Permissions/{id}/users` | Paged list of the users granted it | `permissions:read` |
| POST | `/api/v1/Permissions` | Create a permission | `permissions:create` |
| PUT | `/api/v1/Permissions/{id}` | Rename it or change its description | `permissions:update` |
| DELETE | `/api/v1/Permissions/{id}` | Delete it | `permissions:delete` |
| GET | `/api/v1/Permissions/{id}/implications` | The permissions recorded as implied by this one | `permissions:read` |
| POST | `/api/v1/Permissions/{id}/implications` | Record an implication | `permissions:manage` |
| DELETE | `/api/v1/Permissions/{id}/implications/{impliedId}` | Remove one | `permissions:manage` |

Implications are descriptive only. They are stored and shown in the console, and they grant nothing at runtime — see [4.4](#44-permission-based-authorization).

#### Applications — 18 endpoints

| Method | Path | What it does | Permission |
|---|---|---|---|
| GET | `/api/v1/Applications` | Paged list of registered applications | `applications:read` |
| GET | `/api/v1/Applications/{clientId}/public-branding` | Name, logos (light and dark mode), the icon of its browser tab, the application's own appearance while it is switched on, and which design the sign-in panel shows, for a sign-in screen before anyone is signed in. **Anonymous** — the accounts application calls it | Anonymous |
| GET | `/api/v1/Applications/{clientId}/login-design` | The design the panel of this application's sign-in pages shows, rendered for one language, as JSON. Rate limit `sign-in-page`; see [5.21b](#521b-sign-in-page-designs) | Anonymous |
| GET | `/api/v1/Applications/{id}` | One application | `applications:read` |
| GET | `/api/v1/Applications/{id}/mfa-readiness` | Of the users who started a session in it in the last 30 days, how many have an authenticator app: `{activeUsers, withQualifyingFactor, withoutQualifyingFactor, windowDays}`. The console shows it before the two-factor requirement is switched on | `applications:read` |
| GET | `/api/v1/Applications/{id}/roles` | Its roles | `applications:read` |
| GET | `/api/v1/Applications/{id}/permissions` | Its permissions | `applications:read` |
| GET | `/api/v1/Applications/{id}/users` | Paged list of its users | `applications:read` |
| GET | `/api/v1/Applications/{id}/organizations` | Paged list of organizations that have it enabled | `applications:read` |
| POST | `/api/v1/Applications` | Register an application, with its redirect URIs and access mode | `applications:create` |
| PUT | `/api/v1/Applications/{id}` | Update it | `applications:update` |
| DELETE | `/api/v1/Applications/{id}` | Delete it | `applications:delete` |
| POST | `/api/v1/Applications/{id}/activate` | Switch it on | `applications:update` |
| POST | `/api/v1/Applications/{id}/deactivate` | Switch it off and revoke its sessions and tokens | `applications:update` |
| PUT | `/api/v1/Applications/{id}/appearance` | Switch its own appearance on or off, and save it | `applications:update` |
| GET | `/api/v1/Applications/{id}/access` | Its individual access list, used when access mode is Restricted | `applications:read` |
| POST | `/api/v1/Applications/{id}/access` | Add a user to that list | `applications:update` |
| DELETE | `/api/v1/Applications/{id}/access/{userId}` | Remove a user and revoke that application's tokens for them | `applications:update` |

**An application's two-factor requirement (`requireTwoFactor`).** The administrator's choice, off by default. When it is on, the authorize endpoint, the code exchange and every refresh of the application's tokens require a sign-in that proved two factors: a first one and an authenticator-app or recovery code (an emailed code never counts). `IdentityProvider:ApplicationMfaEnforcement` decides what happens to one that did not: `Monitor` (the default) logs `app-mfa.would-require` and lets it through; `Enforce` sends the person to sign in with a reason, answers `login_required` under `prompt=none`, `access_denied` with `error_description=application_requires_two_step_verification` when they come back without progress, and **403 `Application.TwoFactorRequired`** at the token endpoint, where a refused refresh ends that session (`app-mfa.refused`). What a sign-in proved is read from its SSO session (`IdpSessions.AuthMethods`) and recorded on the application's session row for its refreshes; the application's token carries no `amr` and no `auth_time`. A `PUT` that omits `requireTwoFactor` or `accessMode` leaves it unchanged, and each change of the requirement is audited (`application.two-factor-requirement-changed`). The relying party's view is in the [integration guide](APPLICATION_INTEGRATION_GUIDE.md#when-your-application-requires-two-factor-authentication). *In code:* `Auth/Auth.Application/Features/Authentication/Common/ApplicationMfaPolicy.cs`.

**The sign-in journey of that requirement (accounts app).** Under `Enforce`, authorize sends the person to `/login` with two short words after the pending request: `reason` (`mfa_step_up`, `mfa_enroll`, `mfa_reauthenticate`, or `mfa_passkey` — read since the passkey button exists, S20 PR C: the account's only qualifying factor is a passkey, so the page puts the passkey first and names the way out for a lost one) and `method` (`password` when the account has one, `code` when it signs in by an emailed code only). Both are display hints: the page shows an `Alert` saying why, puts the server's method before the remembered one (the person's click still wins), and asks a sign-in by code for full proof, so a password account that takes the code link proves its password too. The server decides again from the new sign-in on the resume, so a forged word changes what the page says, never what is required. One module owns the words (`Auth_UI/packages/auth/src/sign-in-reason.ts`), and they travel only with the pending request: in the accounts links' query (`toAccountsSearch(returnTo, reason)`), in router state, and in the in-memory challenge store, set and cleared with `returnTo` (`pending-challenge.ts`), never in browser storage. `useLoginCompletion` reads them from the same place as the request and carries them through `challenge()`, `interstitial()` and the forced password change. It has one rule for them: `complete()` with a valid request and `mfa_enroll` opens `/two-factor/required` in **application mode** (`state: { mode: "application", returnTo, from }`, without the reason) instead of resuming. **One sign-in, not two (OI-275):** when that bounce follows a sign-in in the same tab, the sign-in page skips its form. Right before `complete()` resumes a request it writes a `sessionStorage` marker (a digest of the validated request, the token's `sub` and `sid`, the time, and the proof the ending screen passed as `CompletionOptions.proof`: `password`, `code` or `external`). `/login` under `mfa_enroll` then calls `complete({})` without rendering the form when the marker names the same request, the same `sub` and `sid`, is at most 120 seconds old, and its sign-in proved a first factor the set-up accepts (the method word `code`, or a typed password or external identity; unknown never skips). The `mfa_enroll` branch spends the marker, and so does sign-out, so a set-up the server refuses (window lapsed, no first factor) sends the person to the form, and the page does not skip to the set-up page again. The set-up page's own resume leaves no marker (`CompletionOptions.endsSignIn: false`). While passkeys run, the offer to add a passkey may stand between a sign-in and its resume (OI-280 PR B, [The pages](#the-pages-s20-pr-c)): never before this set-up page, and every way out of it is `complete()` with the sign-in's own proof, so the marker is the one the sign-in would have written. Any condition false is the form, as before. That page ignores the platform requirement and never completes by itself: it offers the Enroll step (X02's emailed proof before the first factor, S24's replacement of an emailed-code factor, the recovery codes; and, while passkeys run and email is on, **Add a passkey** beside the app, used once in place, OI-280 PR B), or **Continue** when the account already has an authenticator, and **Cancel**; each resumes the request once, and Cancel then meets the loop guard's `access_denied`. A demand to sign in again inside Enroll goes to `/login` with the request and the reason, never a sign-out, which would lose the request. *In code:* `Auth_UI/packages/auth/src/login-completion.ts`, `Auth_UI/packages/auth/src/sign-in-marker.ts`, `Auth_UI/packages/auth/src/pages/login.tsx`, `Auth_UI/packages/auth/src/pages/two-factor-required.tsx`; the browser journey is pinned by `Auth_UI/e2e/harness/s23-app-mfa.spec.ts`.

#### Organizations — 23 endpoints

| Method | Path | What it does | Permission |
|---|---|---|---|
| GET | `/api/v1/Organizations` | The organizations the **caller** belongs to | Authenticated |
| GET | `/api/v1/Organizations/all` | Paged list of every organization on the platform | `organizations:read` |
| GET | `/api/v1/Organizations/{id}` | One organization. A caller holding `organizations:read` may read any; otherwise membership decides | Authenticated |
| POST | `/api/v1/Organizations` | Create one. The creator becomes its owner | Authenticated |
| PUT | `/api/v1/Organizations/{id}` | Rename it or change its details | `org:update` |
| DELETE | `/api/v1/Organizations/{id}` | Delete it. Ownership is checked inside the handler; a caller holding `organizations:manage` may delete any | Authenticated |
| POST | `/api/v1/Organizations/{orgId}/ownership/initiate` | The owner emails a transfer code to the next owner | Authenticated |
| POST | `/api/v1/Organizations/{orgId}/ownership` | Complete the transfer with that code | Authenticated |
| GET | `/api/v1/Organizations/{id}/members` | Paged member list | `org:members:read` |
| PUT | `/api/v1/Organizations/{orgId}/members/{userId}/role` | Change a member's organization role | `org:members:manage` |
| DELETE | `/api/v1/Organizations/{orgId}/members/{userId}` | Remove a member, with every application role and permission they held in the organization | `org:members:manage` |
| GET | `/api/v1/Organizations/{id}/invitations` | The organization's invitations, every status, paged | `org:members:invite` |
| POST | `/api/v1/Organizations/{id}/invitations` | Invite someone by email | `org:members:invite` |
| POST | `/api/v1/Organizations/{orgId}/invitations/{invitationId}/resend` | Issue a fresh token for an existing invitation | `org:members:invite` |
| GET | `/api/v1/Organizations/{id}/applications` | Applications enabled for the organization | `org:apps:read` |
| GET | `/api/v1/Organizations/{id}/applications/available` | Applications it could still enable | `org:apps:manage` |
| POST | `/api/v1/Organizations/{id}/applications` | Enable one | `org:apps:manage` |
| PUT | `/api/v1/Organizations/{id}/applications/{applicationId}` | Change that subscription | `org:apps:manage` |
| DELETE | `/api/v1/Organizations/{id}/applications/{applicationId}` | Disable it | `org:apps:manage` |
| GET | `/api/v1/Organizations/{orgId}/members/{userId}/roles` | A member's application-level roles | `org:permissions:read` |
| POST | `/api/v1/Organizations/{orgId}/members/{userId}/roles` | Give a member an application role | `org:permissions:manage` |
| DELETE | `/api/v1/Organizations/{orgId}/members/{userId}/roles/{roleId}` | Take it away | `org:permissions:manage` |
| POST | `/api/v1/Organizations/{orgId}/members/{userId}/permissions` | Grant a member one permission directly | `org:permissions:manage` |

#### Application directory — 3 endpoints

Read by a relying application's server **with a user's own access token for that application**, under the scope `organizations.read`, and by nothing else: a console token gets 401 here, and the token opens none of the endpoints above. What the user may read comes from their membership at the call, never from the token's claims. The full contract (fields, paging, statuses, refusals, budget) is in `ReadMe/APPLICATION_INTEGRATION_GUIDE.md`, «Reading your users' organizations: the application directory».

| Method | Path | What it does | Auth |
|---|---|---|---|
| GET | `/api/v1/app/organizations/{orgId}` | The organization: id, name, logo | An application token with `organizations.read`; an active member |
| GET | `/api/v1/app/organizations/{orgId}/members` | Paged active members; each one's roles in the calling application with `org:permissions:read` | The same, and `org:members:read` in the membership |
| GET | `/api/v1/app/organizations/{orgId}/invitations` | Paged invitations carrying the calling application's role, by effective status | The same, and `org:members:invite` in the membership |

All three are on the `app-read` rate-limit policy: per application and per address once the token verifies and carries `organizations.read`, per address otherwise.

#### Invitations — 3 endpoints

| Method | Path | What it does | Auth |
|---|---|---|---|
| POST | `/api/v1/Invitations/preview` | Show what an invitation is for, before accepting it | Anonymous · `login` |
| POST | `/api/v1/Invitations/register` | Create an account through the invitation. The email arrives already confirmed | Anonymous · `login` |
| POST | `/api/v1/Invitations/accept` | Accept it as someone who already has an account | Authenticated |

#### API Keys — 5 endpoints

| Method | Path | What it does | Permission |
|---|---|---|---|
| GET | `/api/v1/ApiKeys` | List keys. Omitting `applicationId` returns every application's keys | `apikeys:read` |
| POST | `/api/v1/ApiKeys` | Create a key. The secret is shown once, in this response | `apikeys:create` |
| POST | `/api/v1/ApiKeys/{id}/revoke` | Revoke a key | `apikeys:revoke` |
| POST | `/api/v1/ApiKeys/{id}/rotate` | Issue a replacement, with a grace period for the old one | `apikeys:rotate` |

`apikeys:validate` is still seeded under the `apikeys:*` wildcard, but no endpoint asks for it since OI-128 PR B: an application's server validates keys with its own machine key ([Machine credential checks](#machine-credential-checks--3-endpoints)). See [Section 11](#11-permission-matrix).

#### Webhook Keys — 4 endpoints

| Method | Path | What it does | Permission |
|---|---|---|---|
| GET | `/api/v1/WebhookKeys` | List webhook keys | `webhookkeys:read` |
| POST | `/api/v1/WebhookKeys` | Create one for a target URL | `webhookkeys:create` |
| POST | `/api/v1/WebhookKeys/{id}/revoke` | Revoke one | `webhookkeys:revoke` |
| POST | `/api/v1/WebhookKeys/{id}/rotate` | Rotate one, with a grace period | `webhookkeys:rotate` |

#### Machine credential checks — 3 endpoints

An application's own server asks about a credential presented to it, with its machine token (OI-128 PR B). Each answers only about that application's own credentials. No permission: each needs its machine scope.

| Method | Path | What it does | Machine scope |
|---|---|---|---|
| POST | `/api/v1/app/machine/apikeys/validate` | Check an API key presented to the application | `apikeys.validate` |
| POST | `/api/v1/app/machine/webhookkeys/validate` | Check a webhook key presented to the application | `webhookkeys.validate` |
| POST | `/api/v1/app/machine/tokens/introspect` | Ask whether one of the application's tokens is still active (RFC 7662) | `tokens.introspect` |

**All five `webhookkeys:` codes are seeded under the `webhookkeys:*` wildcard, which the seeded `admin` role holds.**

#### Audit Logs — 5 endpoints

| Method | Path | What it does | Permission |
|---|---|---|---|
| GET | `/api/v1/audit-logs` | Paged audit trail. Default page size is **50**, not 20 | `auditlogs:read` |
| GET | `/api/v1/audit-logs/{id}` | One entry | `auditlogs:read` |
| GET | `/api/v1/audit-logs/users/{userId}` | Paged entries for one user | `auditlogs:read` |
| GET | `/api/v1/audit-logs/entities/{entityType}/{entityId}` | Entries for one record, unpaged | `auditlogs:read` |
| POST | `/api/v1/audit-logs/export` | Export a filtered range as a file | `auditlogs:export` |

#### Dashboard — 6 endpoints

Aggregated figures for the console's home screen. Each takes `days` between 1 and 90, default 30, unless noted.

| Method | Path | What it does | Permission |
|---|---|---|---|
| GET | `/api/v1/dashboard/user-stats` | Totals, sign-ups over time, activation funnel, dormant accounts | `users:read` |
| GET | `/api/v1/dashboard/auth-stats` | Sign-in outcomes, daily active users, failure reasons, lockouts | `auditlogs:read` |
| GET | `/api/v1/dashboard/audit-stats` | Audit totals with a daily series and breakdowns | `auditlogs:read` |
| GET | `/api/v1/dashboard/session-stats` | Session and refresh-token hygiene | `auditlogs:read` |
| GET | `/api/v1/dashboard/app-activity` | Activity per application, and organization enablements | `applications:read` |
| GET | `/api/v1/dashboard/credential-stats` | Which API and webhook keys expire soon. Takes `horizonDays`, 1–365, default 14 | Authenticated. Deliberately has no permission attribute: the handler blanks out whichever family the caller cannot read |

#### Notification Templates — 14 endpoints

| Method | Path | What it does | Permission |
|---|---|---|---|
| GET | `/api/v1/notification-templates` | Paged template list | `notification-templates:read` |
| GET | `/api/v1/notification-templates/summary` | Overview of what exists and what is published | `notification-templates:read` |
| GET | `/api/v1/notification-templates/{id}` | One template with its versions and translations | `notification-templates:read` |
| GET | `/api/v1/notification-templates/{id}/versions/{versionId}` | One version's translations | `notification-templates:read` |
| POST | `/api/v1/notification-templates` | Create an empty draft | `notification-templates:manage` |
| PUT | `/api/v1/notification-templates/{id}/draft` | Save draft edits | `notification-templates:manage` |
| DELETE | `/api/v1/notification-templates/{id}/draft` | Discard the draft. Returns 200 with the template, not 204 | `notification-templates:manage` |
| POST | `/api/v1/notification-templates/{id}/publish` | Publish the draft | `notification-templates:publish` |
| POST | `/api/v1/notification-templates/{id}/unpublish` | Unpublish it | `notification-templates:publish` |
| POST | `/api/v1/notification-templates/{id}/rollback` | Point the published version back at an earlier one | `notification-templates:publish` |
| POST | `/api/v1/notification-templates/{id}/versions/{versionId}/restore-draft` | Copy an old version into a new draft | `notification-templates:manage` |
| DELETE | `/api/v1/notification-templates/{id}` | Delete the template and its history | `notification-templates:manage` |
| POST | `/api/v1/notification-templates/preview` | Render an editor buffer on the server | `notification-templates:read` |
| POST | `/api/v1/notification-templates/{id}/test-send` | Send one rendered test message | `notification-templates:manage` |

#### Notification Layouts — 6 endpoints

| Method | Path | What it does | Permission |
|---|---|---|---|
| GET | `/api/v1/notification-layouts` | Every layout, the global one first | `notification-templates:read` |
| GET | `/api/v1/notification-layouts/{id}` | One layout | `notification-templates:read` |
| POST | `/api/v1/notification-layouts` | Create a layout for one application | `notification-layouts:manage` |
| PUT | `/api/v1/notification-layouts/{id}/draft` | Save draft edits | `notification-layouts:manage` |
| POST | `/api/v1/notification-layouts/{id}/publish` | Publish the draft | `notification-layouts:manage` |
| POST | `/api/v1/notification-layouts/preview` | Preview a layout buffer | `notification-templates:read` |

Note the asymmetry: reading uses `notification-templates:read`, writing uses `notification-layouts:manage`. There is no `notification-layouts:read` code.

#### Notification Outbox — 3 endpoints

| Method | Path | What it does | Permission |
|---|---|---|---|
| GET | `/api/v1/notification-outbox` | Paged delivery log. `sortDirection` defaults to `Desc` here | `notification-templates:read` |
| GET | `/api/v1/notification-outbox/{id}` | One entry with the message as it was rendered | `notification-templates:read` |
| POST | `/api/v1/notification-outbox/{id}/retry` | Put a failed or dead message back in the queue | `notification-templates:manage` |

#### Notification Types — 2 endpoints

| Method | Path | What it does | Permission |
|---|---|---|---|
| GET | `/api/v1/notification-types` | Every seeded type with its variable catalogue and sample data | `notification-templates:read` |
| PUT | `/api/v1/notification-types/{id}` | Edit a type's name, description, variable list or sample data | `notification-templates:manage` |

#### Privacy Policy — 8 endpoints

| Method | Path | What it does | Permission |
|---|---|---|---|
| GET | `/api/v1/privacy-policy/published` | The published policy for a language, plus the live configuration disclosures | Anonymous |
| GET | `/api/v1/privacy-policy/versions` | Every revision, newest first | `privacy-policy:read` |
| POST | `/api/v1/privacy-policy/versions` | Record a new revision, named `YYYY.MM` | `privacy-policy:manage` |
| PUT | `/api/v1/privacy-policy/versions` | Change a revision's effective date or note. The revision is named in the body, not the path | `privacy-policy:manage` |
| GET | `/api/v1/privacy-policy/versions/content` | One language's document for one revision. `version` and `language` are required | `privacy-policy:read` |
| PUT | `/api/v1/privacy-policy/versions/content` | Create or replace one language's document | `privacy-policy:manage` |
| POST | `/api/v1/privacy-policy/versions/publish` | Make a revision the published one | `privacy-policy:manage` |
| POST | `/api/v1/privacy-policy/versions/notify` | Email the change notice to every active confirmed user | `privacy-policy:manage` |

#### Public Policy — 3 endpoints

Outside `/api/`, unversioned, and meant to be linked to from an app store listing or a website footer.

| Method | Path | What it does | Auth |
|---|---|---|---|
| GET | `/privacy` | Redirects to the reader's best language, chosen from the `Accept-Language` header | Anonymous |
| GET | `/privacy/{language}` | The published notice as a complete HTML page | Anonymous |
| GET | `/privacy/v{version}/{language}` | A superseded revision, at a permanent address | Anonymous |

#### Platform — 3 endpoints

| Method | Path | What it does | Auth |
|---|---|---|---|
| GET | `/api/v1/Platform/branding` | The platform name and logo addresses that sign-in screens draw before anyone is signed in | Anonymous |
| GET | `/api/v1/Platform/login-design` | The platform's active sign-in page design, rendered for one language, as JSON. Rate limit `sign-in-page`; see [5.21b](#521b-sign-in-page-designs) | Anonymous |
| GET | `/api/v1/Platform/password-policy` | The composition rules a new password must satisfy — the minimum length and the four character-class switches — so sign-up, invitation and reset forms can show them live while the person types | Anonymous |

#### Platform Settings — 3 endpoints

| Method | Path | What it does | Permission |
|---|---|---|---|
| GET | `/api/v1/admin/platform-settings` | The branding values with their audit fields | `platform-settings:manage` |
| PUT | `/api/v1/admin/platform-settings` | Update `platformName`, `logoUrl`, `logoUrlDark`, `faviconUrl` | `platform-settings:manage` |
| PUT | `/api/v1/admin/platform-settings/theme` | Replace the appearance: base color, theme, chart color, radius, menu accent, control height, table row height | `platform-settings:manage` |

#### Sign-in Page Designs — 18 endpoints

The same nine actions for one application's designs and for the platform's; [5.21b](#521b-sign-in-page-designs) describes them.

| Method | Path | What it does | Permission |
|---|---|---|---|
| GET | `/api/v1/applications/{applicationId}/login-designs` | The application's designs, the active one first | `applications:read` |
| GET | `/api/v1/applications/{applicationId}/login-designs/{designId}` | One design, with its content, texts, revision and warnings | `applications:read` |
| POST | `/api/v1/applications/{applicationId}/login-designs` | Create a design. It starts inactive | `applications:update` |
| PUT | `/api/v1/applications/{applicationId}/login-designs/{designId}` | Save it. On the active design, what visitors see next | `applications:update` |
| POST | `/api/v1/applications/{applicationId}/login-designs/{designId}/copy` | Copy it into a new, inactive design | `applications:update` |
| POST | `/api/v1/applications/{applicationId}/login-designs/{designId}/activate` | Make it the one the application's sign-in pages show | `applications:update` |
| POST | `/api/v1/applications/{applicationId}/login-designs/{designId}/deactivate` | Stop showing it | `applications:update` |
| DELETE | `/api/v1/applications/{applicationId}/login-designs/{designId}` | Delete an inactive design | `applications:update` |
| POST | `/api/v1/applications/{applicationId}/login-designs/preview` | Render unsaved content in one language. Stores nothing | `applications:read` |
| GET | `/api/v1/admin/platform-settings/login-designs` | The platform's designs, the active one first | `platform-settings:manage` |
| GET | `/api/v1/admin/platform-settings/login-designs/{designId}` | One design | `platform-settings:manage` |
| POST | `/api/v1/admin/platform-settings/login-designs` | Create a design. It starts inactive | `platform-settings:manage` |
| PUT | `/api/v1/admin/platform-settings/login-designs/{designId}` | Save it | `platform-settings:manage` |
| POST | `/api/v1/admin/platform-settings/login-designs/{designId}/copy` | Copy it into a new, inactive design | `platform-settings:manage` |
| POST | `/api/v1/admin/platform-settings/login-designs/{designId}/activate` | Make it the one the platform's pages, and those of every application without an active design, show | `platform-settings:manage` |
| POST | `/api/v1/admin/platform-settings/login-designs/{designId}/deactivate` | Stop showing it | `platform-settings:manage` |
| DELETE | `/api/v1/admin/platform-settings/login-designs/{designId}` | Delete an inactive design | `platform-settings:manage` |
| POST | `/api/v1/admin/platform-settings/login-designs/preview` | Render unsaved content in one language. Stores nothing | `platform-settings:manage` |

#### System Settings — 5 endpoints

| Method | Path | What it does | Permission |
|---|---|---|---|
| GET | `/api/v1/admin/system-settings` | Every section, showing each field's effective value, its database override, its file baseline, and whether a restart is pending | `system-settings:manage` |
| PUT | `/api/v1/admin/system-settings/{sectionKey}` | Replace one section's overrides. The payload is the **complete** new set — any field left out reverts to the file value. `rowVersion` guards against a concurrent edit, which returns 409 | `system-settings:manage` |
| POST | `/api/v1/admin/system-settings/{sectionKey}/reset` | Drop every override in a section | `system-settings:manage` |
| POST | `/api/v1/admin/system-settings/email/test` | Send a diagnostic email using the settings currently in effect | `system-settings:manage` |
| GET | `/api/v1/admin/system-settings/email/two-factor-accounts` | How many accounts use the emailed code as their second factor — what switching `Email:Enabled` off would affect | `system-settings:manage` |

#### Secrets (Admin) — 25 endpoints

All twenty-five require the permission `secrets.manage` — **note the dot, which is unique in this system; every other code uses colons** — and all twenty-five return 403 with the code `Secret.AdminApiDisabled` when `SecretManagement:EnableAdminApi` is `false`.

| Method | Path | What it does | Permission |
|---|---|---|---|
| GET | `/api/v1/admin/Secrets/status` | Which secrets are configured. Never their values | `secrets.manage` |
| POST | `/api/v1/admin/Secrets/challenges` | Start a step-up confirmation, emailing a code | `secrets.manage` · `login` |
| POST | `/api/v1/admin/Secrets/challenges/{challengeId}/verify` | Answer with that code; returns what the change would affect | `secrets.manage` · `login` |
| POST | `/api/v1/admin/Secrets/generate/rsa` | Emergency replacement of the token-signing key, effective when the API restarts: a stage and an emergency promote (S12 alias, until SUNSET(S12)) | `secrets.manage` |
| POST | `/api/v1/admin/Secrets/generate/hmac` | Emergency rotation of the HMAC key behind refresh tokens, SSO sessions, links, codes and webhook keys: everyone signs in again | `secrets.manage` |
| POST | `/api/v1/admin/Secrets/generate/gateway-token` | Rotate the gateway token | `secrets.manage` |
| POST | `/api/v1/admin/Secrets/import/rsa` | Emergency replacement by a signing key you supply, effective when the API restarts (S12 alias). 409 in PlainText storage mode | `secrets.manage` |
| POST | `/api/v1/admin/Secrets/import/hmac` | Emergency rotation to an HMAC key you supply. 409 in PlainText mode | `secrets.manage` |
| GET | `/api/v1/admin/Secrets/keyring` | The HMAC keyring: each key's state, dates and webhook keys, as the file and this process hold it; the `rsa` member is the signing keyring, or why it cannot be managed. Never the material | `secrets.manage` |
| POST | `/api/v1/admin/Secrets/keyring/hmac/stage` | Stage a new HMAC key, generated or supplied: it verifies and issues nothing | `secrets.manage` |
| POST | `/api/v1/admin/Secrets/keyring/hmac/promote` | Make the staged key issue (`emergency: true`: a fresh key at once, every older key refused) | `secrets.manage` |
| POST | `/api/v1/admin/Secrets/keyring/hmac/discard-next` | Remove the staged key | `secrets.manage` |
| POST | `/api/v1/admin/Secrets/keyring/hmac/reinstate/{id}` | Make an older key issue again: the rollback of a promote | `secrets.manage` |
| POST | `/api/v1/admin/Secrets/keyring/hmac/retire/{id}` | Remove an older key from the secrets file and its backup copy | `secrets.manage` |
| POST | `/api/v1/admin/Secrets/keyring/rsa/stage` | Stage a new signing key, generated or supplied: published and accepted from the next restart, signing nothing | `secrets.manage` |
| POST | `/api/v1/admin/Secrets/keyring/rsa/promote` | Make the staged signing key sign: needs it loaded here and published 24 hours (`emergency: true` skips both; the old key is neither accepted nor published) | `secrets.manage` |
| POST | `/api/v1/admin/Secrets/keyring/rsa/discard-next` | Remove the staged signing key | `secrets.manage` |
| POST | `/api/v1/admin/Secrets/keyring/rsa/retire/{kid}` | Remove an older signing key, or a compromised record, from the secrets file and its backup copy | `secrets.manage` |
| POST | `/api/v1/admin/Secrets/import/gateway-token` | Supply your own gateway token. 409 in PlainText mode | `secrets.manage` |
| PUT | `/api/v1/admin/Secrets/smtp-password` | Move the mail-server password into the encrypted store | `secrets.manage` |
| PUT · DELETE | `/api/v1/admin/Secrets/google-client-secret` | Set, replace or remove Google's client secret in the encrypted store | `secrets.manage` |
| PUT | `/api/v1/admin/Secrets/connection-string` | Move the database connection string into the encrypted store | `secrets.manage` |
| PUT | `/api/v1/admin/Secrets/custom/{key}` | Set a custom secret | `secrets.manage` |
| DELETE | `/api/v1/admin/Secrets/custom/{key}` | Delete a custom secret | `secrets.manage` |

#### Images — 1 endpoint

| Method | Path | What it does | Auth |
|---|---|---|---|
| POST | `/api/v1/Images` | Upload and process an image, returning `{ key, url }`. Send it as `multipart/form-data` with the form field named `file`. `?purpose=Panel` keeps a larger image, for a sign-in page design | Authenticated, no permission code; `?purpose=Panel` needs `applications:update` or `platform-settings:manage`. Failures are problems with an `Image.*` code; see [5.23](#523-images) |

#### Internal — gateway settings — 1 endpoint

| Method | Path | What it does | Auth |
|---|---|---|---|
| GET | `/api/v1/internal/gateway-settings` | Serves the API Gateway its live allowed origins and rate limits | Framework-anonymous, but the action itself demands a valid gateway token header and returns 401 without one |

This one path is deliberately **not** on the gateway's own route list: the gateway calls the API directly for it.

#### Four more HTTP addresses that are not controller endpoints

These are not part of the list above and have no permission gate. They are listed so you are not surprised by them.

| Method | Path | What it does |
|---|---|---|
| GET | `/health` | Liveness. Answers as long as the process is running. Carries the `public-surface` concurrency ceiling: 16 requests in flight, for this endpoint alone. `/ready` and each discovery document have their own 16, so requests waiting on one of them refuse no other |
| GET | `/ready` | Readiness. Runs the SQL Server probe and the signing-key, revocation and retention-sweep checks. The probe result is cached for 5 seconds and only one probe runs at a time, so a burst of requests costs one pooled connection, not one per request. Same `public-surface` policy, with its own 16 |
| GET | `/uploads/images/**` | Serves uploaded images as static files |
| GET | the OpenAPI document | A JSON description of the API, **registered only in Development** — production serves no API document at all. It is a JSON file, not a browsable page: this system ships no interactive API explorer in any environment |

---

### 5.1 Discovery (OIDC)

These endpoints follow the OpenID Connect Discovery specification. They are **version-neutral** (no `/api/v1/` prefix) and **anonymous**.

#### GET `/.well-known/openid-configuration`

Returns the OpenID Connect discovery document — the single address another system reads to learn how to talk to this one.

**Auth:** Anonymous

**Response (200), as a development install answers it:**

```json
{
  "issuer": "https://localhost:5101",
  "jwks_uri": "https://localhost:5101/.well-known/jwks.json",
  "authorization_endpoint": "https://localhost:5101/api/v1/auth/authorize",
  "token_endpoint": "https://localhost:5101/api/v1/auth/token",
  "userinfo_endpoint": "https://localhost:5101/api/v1/auth/userinfo",
  "end_session_endpoint": "https://localhost:5101/api/v1/auth/end-session",
  "revocation_endpoint": "https://localhost:5101/api/v1/auth/revoke",
  "server_end_session_endpoint": "https://localhost:5101/api/v1/auth/end-session/server",
  "response_types_supported": ["code"],
  "subject_types_supported": ["public"],
  "token_endpoint_auth_methods_supported": ["none", "private_key_jwt"], "token_endpoint_auth_signing_alg_values_supported": ["ES256"],
  "scopes_supported": ["openid", "profile", "email", "phone", "organizations.read"],
  "claims_supported": ["sub", "email", "name", "roles", "permissions", "iat", "exp", "aud", "iss",
                       "given_name", "family_name", "locale", "zoneinfo", "picture",
                       "email_verified", "phone_number", "phone_number_verified"],
  "grant_types_supported": ["authorization_code", "refresh_token", "client_credentials"],
  "code_challenge_methods_supported": ["S256"],
  "prompt_values_supported": ["login", "none", "create"],
  "ui_locales_supported": ["en", "ar", "tr", "fr", "zh", "ur", "fa"]
}
```

**The property names here are snake_case, and that is deliberate.** Every other response in this API uses camelCase; this one contract is pinned to the exact names RFC 8414 and OpenID Connect Discovery define, because standards-based clients recognise nothing else.
*In code:* `Auth/Auth.Application/Features/Discovery/GetDiscoveryDocument/GetDiscoveryDocumentQuery.cs:19-68`.

**The document advertises implemented capabilities and nothing else, so what is missing from it is information too.** `scopes_supported` lists the five scopes `/auth/authorize` grants (`organizations.read` opens the application directory); each application is granted only those of them an administrator allowed it, plus `openid`, which every application has. One field a reader may expect is absent, and its absence is a statement of fact rather than an oversight: there is no `id_token_signing_alg_values_supported`, because this system issues no OpenID Connect identity token. It is declared in the contract as nullable and left unset, and null properties are omitted from every response in this API, so it simply does not appear. `introspection_endpoint` is absent the same way, for a different reason: introspection (`/app/machine/tokens/introspect`) answers an application's own server about its own tokens, with its machine token, so a public client with no secret could never call it, and listing it promised every such client a failure. `userinfo_endpoint` names `/auth/userinfo`, which takes an application's token, not `/auth/me`, which refuses one; `claims_supported` lists the access token's claims and then what UserInfo adds for the granted scopes.
*In code:* `Auth/Auth.Application/Features/Discovery/GetDiscoveryDocument/GetDiscoveryDocumentQueryHandler.cs:29-33,40-51,57-65`; the scope names are `Auth/Auth.Domain/Constants/OAuthScopes.cs`.

**`token_endpoint_auth_methods_supported` is `["none", "private_key_jwt"]` on purpose.** A browser or mobile application is a public client and PKCE is mandatory (`none`), so it does not authenticate itself at the token endpoint, and no client ever sends a secret. `private_key_jwt` is a key-signed assertion: a machine key authenticates the `client_credentials` grant (§5.10c), and a sign-in key authenticates a server-side web application's `authorization_code` and `refresh_token` grants, whose refresh tokens are then bound to that key (OI-171, `docs/adr/0003-confidential-server-side-clients.md`); `token_endpoint_auth_signing_alg_values_supported` is `["ES256"]`. Leaving the field out would have been worse than saying `none`: RFC 8414 says an omitted value implies `client_secret_basic`, which would tell every client to send credentials this system does not accept.

**Every address in the body except `issuer` is built from `IdentityProvider:PublicBaseUrl`, falling back to the host of the request.** That is what keeps the API Gateway's internal destination out of a document the whole world reads. `issuer` comes from `Jwt:Issuer`. In development both are `https://localhost:5101`; in production both must be the public origin, and neither is committed to this repository.
*In code:* `Auth/Auth_API/Controllers/DiscoveryController.cs:54-58`.

#### GET `/.well-known/jwks.json`

Returns the JSON Web Key Set — the public half of the signing key, in the format another service's token library reads automatically.

**Auth:** Anonymous

**Response (200):**

```json
{
  "keys": [
    {
      "kty": "RSA",
      "use": "sig",
      "alg": "RS256",
      "kid": "auth-key-1",
      "n": "<modulus, base64url>",
      "e": "AQAB"
    }
  ]
}
```

**`kid` is not a fixed string, and the set is not one key.** A deployment that never rotated its signing key publishes it under `Jwt:KeyId` (`auth-key-1` by default). Every key staged through the signing keyring (S12) is named by its RFC 7638 thumbprint. During a rotation the set lists up to four keys, the one that signs first: a staged key from the restart after its stage, and a previous key for about a day after a promote. A key marked compromised is never listed. Select the key by the token's `kid`, and fetch the set again when a token names a `kid` you do not have; never pin one key.
*In code:* `Auth/Auth.Infrastructure/Authentication/JwtTokenService.cs` (`GetJwks`); `Auth/Auth.Application/Security/Keyring/RsaKeyring.cs` (`Published`).

#### GET `/.well-known/public-key.pem`

Returns the RSA public key in PEM format.

**Auth:** Anonymous

**Response:** `text/plain`

```text
-----BEGIN PUBLIC KEY-----
MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEA...
-----END PUBLIC KEY-----
```

---

### 5.2 Authentication

**Base route:** `/api/v1/auth`

#### POST `/api/v1/auth/login`

Authenticate a user with email and password.

**Auth:** Anonymous | **Rate limited:** `login` policy — 20 requests per 60 seconds, per client IP address

**Request:**

```json
{
  "email": "user@example.com",
  "password": "SecureP@ssw0rd!",
  "deviceId": "optional-device-identifier"
}
```

**Response (200) — the ordinary case, where the sign-in completed:**

```json
{
  "token": {
    "accessToken": "eyJhbGciOiJSUzI1NiIs...",
    "refreshToken": "dGhpcyBpcyBhIHJlZnJlc2ggdG9rZW4...",
    "tokenType": "Bearer",
    "expiresIn": 900,
    "refreshExpiresIn": 604800
  },
  "user": {
    "id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    "email": "user@example.com",
    "firstName": "John",
    "lastName": "Doe",
    "displayName": "John Doe",
    "preferredLanguage": "en",
    "timeZone": "UTC",
    "theme": "dark",
    "roles": ["admin", "user"],
    "permissions": ["users:read", "users:create", "roles:read"]
  },
  "requiresPasswordChange": false,
  "requiresTwoFactor": false
}
```

**The `user` object already contains the caller's roles and permissions, so do not call another endpoint to fetch them.** `roles` and `permissions` are always present, as arrays that may be empty. `displayName`, `preferredLanguage`, `timeZone` and `theme` appear only when the account has a value for them, because null properties are omitted from every response. That is the complete list of fields on this object — it is a `UserInfo`, not the full profile, so `phoneNumber`, `emailConfirmed`, `twoFactorEnabled` and `status` are not here; read those from `GET /api/v1/users/me`.
*In code:* `Auth/Auth.Application/DTOs/UserInfo.cs`; it is filled in at `Auth/Auth.Application/Features/Authentication/Common/LoginResponseBuilder.cs:313-325`.

**`firstSignIn: true` marks the account's first sign-in.** It stands beside `user` in the answer that carries that sign-in's tokens, and is absent from every later sign-in. The platform's own apps read it to leave out the offer of a passkey; it grants nothing.
*In code:* `Auth/Auth.Application/DTOs/LoginResponse.cs`.

**Response (200) — the second case, where the account has two-factor authentication turned on.** This is still a 200, and it is easy to mistake for success. No tokens are issued: `token` and `user` are absent from the body altogether, because null properties are omitted. `requiresTwoFactor` is `true` and `twoFactorChallengeToken` carries the ticket you hand to `POST /api/v1/auth/2fa/verify` to finish. The sign-in is not complete until that call succeeds.

```json
{
  "requiresPasswordChange": false,
  "requiresTwoFactor": true,
  "twoFactorChallengeToken": "opaque-challenge-string"
}
```

**Response (200) — the third case, where the account owes a new password.** An administrator chose the account's password and asked for another at the first sign-in. This too is a 200 without `token`, `user` or a sign-in cookie. `requiresPasswordChange` is `true`, and `passwordChangeTicket` carries the ticket you hand, with the new password, to `POST /api/v1/auth/change-password/sign-in`; the answer to that call is the first case, with its cookie, and «Stay signed in» as this sign-in asked for it. Every way of signing in answers so, and an account with two-factor authentication gives its second step first.

```json
{
  "requiresPasswordChange": true,
  "requiresTwoFactor": false,
  "passwordChangeTicket": "opaque-ticket-string"
}
```

**The ticket lasts 15 minutes and signs in once.** A new password the policy refuses is a 400 with the same codes as a change of password, and the ticket still works. A ticket that has ended, was used, or whose account got another password meanwhile is **400 `Auth.SessionExpired`**: the person signs in again.
*In code:* `Auth/Auth.Application/Features/Authentication/Common/PasswordChangeTicket.cs` and `Auth/Auth.Application/Features/Authentication/SignInWithNewPassword/`.

**A successful sign-in also sets a cookie that never appears in the body.** The response carries `Set-Cookie: auth_idp=…`, marked HttpOnly, Secure, SameSite=Lax. Its lifetime follows the «Stay signed in» box on the sign-in page, which the request body carries as `staySignedIn` (optional, false when absent): ticked, seven days that survive closing the browser; unticked, a browser-session cookie with no expiry, whose session also ends after 30 minutes without use and 10 hours at most (`IdentityProvider:IdpBrowserSession*`). A deployment's administrator may decide instead (`IdentityProvider:StaySignedInMode`): the page then shows no box, and the server ignores the field. That cookie is the browser's identity-provider session — it is what lets `GET /api/v1/auth/authorize` recognise the user later without asking for the password again. It is deliberately kept out of the JSON so that no client can copy it into storage a script can read. Because it is marked Secure, a browser will not store it if you are running the API over plain HTTP; that is the root of the sign-in loop described in [Section 10](#10-troubleshooting).
*In code:* `Auth/Auth_API/Common/IdpSessionCookie.cs`; the cookie name comes from `IdentityProvider:IdpSessionCookieName`.

**For the platform's own two apps the refresh token may not be in the body either.** When `IdentityProvider:SpaRefreshCookieEnabled` is on and the request's `Origin` is listed in `IdentityProvider:FirstPartySpaOrigins`, `token.refreshToken` reads `"__cookie__"` and the real token arrives in `Set-Cookie: __Host-auth_rt_<16 hex>=…` (HttpOnly, Secure, SameSite=Strict, Path=/), with the same lifetime rule: it outlives the browser only for a sign-in that ticked «Stay signed in», and a refresh keeps that only while the request presents a live `auth_idp` session of the same user that did. The app's sign-in also lasts only as long as the `auth_idp` session it began with: once that session is signed out, replaced by another person's sign-in, past its maximum, or idle without the box, the next refresh is refused with 403 `Auth.RefreshTokenRevoked` (a final refusal: the client clears its session). That holds for a sign-in made from a browser page, whose request carries an `Origin`; a sign-in without one (a server, the SDK) is not tied to the `auth_idp` session and refreshes as before. Any other caller — a server, Postman, an unlisted origin — gets the real token in the body, as before. And once that list is filled, a browser `Origin` outside it is refused with 403 `Auth.FirstPartyOriginRequired`, on this endpoint and on every other sign-in exit; a request with no `Origin` passes.
*In code:* `Auth/Auth_API/Common/FirstParty/FirstPartySessionResultFilter.cs`, `RequireFirstPartyOriginAttribute.cs`.

**Error codes:** `User.InvalidCredentials`, `User.AccountLocked`, `User.AccountInactive`, `User.AccountPending`, `User.EmailNotConfirmed`, and one that surprises people: `Session.MaxSessionsReached` (or `Session.MaxSessionsReachedUntil`).

**About that last one.** When `Session:MaxConcurrentSessions` is set above zero and `Session:TerminateOldestOnMax` is `false`, a sign-in that would exceed the cap is **refused** rather than silently ending an older session. The refusal is a 400 whose `detail` names how many sessions are open, what the limit is, and — when it is known — the moment the earliest of them expires, so the user has a way forward: sign out on another device, or wait until that time. Shipped configuration sets `MaxConcurrentSessions` to `0`, which means no limit, so this error cannot occur until an operator changes it.
*In code:* `Auth/Auth.Domain/Errors/SessionErrors.cs:41-53`; the check is at `Auth/Auth.Application/Features/Authentication/Common/LoginResponseBuilder.cs:102-131`.

#### POST `/api/v1/auth/registration/start`

Self-registration is three requests, and this is the first. It takes an email address, mails a six-digit code to it, and **creates nothing** — no account, no password hash, no organization. Until the third request succeeds, the only thing on the server is a pending row keyed to the address.

**Auth:** Anonymous | **Rate Limited:** `register` policy — this is the one request of a sign-up that sends mail, so it spends the sign-up budget: one permit per sign-up.

**Request:**

```json
{
  "email": "newuser@example.com",
  "preferredLanguage": "en"
}
```

| Field | Required | Description |
|---|---|---|
| `email` | Yes | The address the code is mailed to; it becomes the account's email and username |
| `preferredLanguage` | No | The language the code email is written in, and the account's language if the completion request carries none |

**Response (200):**

```json
{
  "pendingId": "opaque-handle",
  "maskedEmail": "n***r@example.com",
  "expiresAt": "2026-03-12T10:15:00Z"
}
```

**The response is the same shape, with the same timing, for every address** — one that is free, one that already has an account, and one that a deleted account has reserved. Only what is mailed differs: a free address receives the registration code; an address that already has an account receives the **sign-in code** (`email-sign-in-code`), exactly as `email-code/start` sends it (OI-215; before, a notice with no code); an address a deleted account has reserved receives a notice that someone tried to sign up with it, with links to sign in or reset the password, and no code. The code minted for an account opens that account (`email-code/sign-in`), so it is never minted without being sent to it. So nothing about this endpoint tells a caller whether an address is registered here, and the same holds for the two requests that follow.

**Asking again rotates the code.** A second call for the same address while a code is live issues a new code and voids the old one; the handle stays the same. Each address may be mailed at most three times a minute, and a code stays valid until `expiresAt`.

**This door can be shut.** `Registration:AllowSelfRegistration` (System settings → Who may create an account) decides whether this endpoint and the completion below do anything. Closed, both answer `403 User.SelfRegistrationClosed` before touching anything. Invitation redemption (`POST /api/v1/invitations/register`) and administrator-created users are not affected.

**The provider door is separate.** A first sign-in through Google or Apple that matches no local account also creates one, so closing this switch alone leaves self-registration open by another route. `Registration:AllowExternalProvisioning` closes that one; see the external-login endpoint below.

**Neither switch means "administrators only".** An organization invitation still registers the address it was sent to, with the email already confirmed — and, once an operator opens `Organizations:AllowSelfServiceCreation` (it ships closed), any signed-in user may create an organization and invite. Closing both switches buys "no account without someone here", which is a different sentence.

**Email sending off refuses it, for every address.** With `Email:Enabled` off it answers `403 User.EmailCodeSignInUnavailable`, the refusal of `email-code/start`, before the address is normalized or classified (a closed door is checked first and keeps `User.SelfRegistrationClosed`): nothing could deliver the code, and a code nobody received would wait in the address's row as if mailed. Before OI-215 it answered 200 and wrote the code to the log in Development; a client that still calls it with email off gets the 403.

**In development the code is also written to the API log**, as a warning line beginning `Development only - OTP for`, with the address masked, whenever the message carries one (the registration code, or an account's sign-in code; never a reserved address's). So a development machine signs up with `Email:Enabled` on; without a mail server, that line is the only readable copy of the code: the server stores a keyed hash.

*In code:* `Auth/Auth.Application/Features/Authentication/StartRegistration/StartRegistrationCommandHandler.cs`.

#### POST `/api/v1/auth/registration/verify`

The second request: proves the code before a person is asked for a name and a password. A client that already has both may skip it and go straight to the completion, which checks the code itself.

**Auth:** Anonymous | **Rate Limited:** `registration-followup` policy

**Request:**

```json
{
  "pendingId": "opaque-handle",
  "otp": "123456"
}
```

**Response:** `204 No Content`. The code stays valid for the completion.

**Errors:** `400 EmailVerification.InvalidOrExpiredOtp` for a wrong or expired code, and `400 EmailVerification.TooManyAttempts` after five wrong codes, at which point the code is spent and only a fresh start issues another. The attempts are counted against the pending row under a lock, so a burst of parallel guesses does not get more than five.

*In code:* `Auth/Auth.Application/Features/Authentication/VerifyRegistration/VerifyRegistrationCommandHandler.cs`.

#### POST `/api/v1/auth/registration/complete`

The third request, and the only one that creates anything. It takes the handle, the code once more, the password and the name — **never the email address**, which the handle already proves — creates the account with its address already confirmed, and answers with the same body as a sign-in.

**Auth:** Anonymous | **Rate Limited:** `registration-followup` policy

**Request:**

```json
{
  "pendingId": "opaque-handle",
  "otp": "123456",
  "password": "SecureP@ssw0rd!",
  "firstName": "Jane",
  "lastName": "Doe",
  "timeZone": "Europe/Istanbul",
  "createOrganization": false,
  "staySignedIn": false
}
```

| Field | Required | Description |
|---|---|---|
| `pendingId` | Yes | The handle from the start step |
| `otp` | Yes | The mailed code, presented again |
| `password` | When `Registration:PasswordAtSignUp` is on (as shipped) | Must meet the password policy; it is checked only after the code has passed. Off (and email on), it may be omitted: the account then signs in by emailed code |
| `firstName`, `lastName` | When `Registration:NameAtSignUp` is on (as shipped) | The person's name; off, both may be omitted |
| `timeZone` | No | An IANA zone such as `Europe/Istanbul`; omitted, the profile stays on automatic |
| `createOrganization` | No | If `true`, creates a personal organization for the user (default: `false`) |
| `staySignedIn` | No | The «Stay signed in» box of the sign-in page, when that page creates the account: `true`, the session outlives the browser, as for `login`; `false` or absent, it ends with the browser (the default, and what `/register` sends: it shows no box). `IdentityProvider:StaySignedInMode` still decides over it |

**Response (200): a full login response** — access token, refresh token and user — and the identity-provider sign-in cookie is set on the same response, exactly as `POST /api/v1/auth/login` does. **The person is now signed in, with a confirmed address. There is no separate verification and no separate login call.**

**The order of checks is part of the contract.** The code is checked first, under the pending row's lock and with the same five-attempt gate as the verify step; then the password policy; only then whether the address already has an account. A caller holding a handle and no code therefore spends nothing of the server's and learns nothing about the address.

**Errors:** the password policy's own codes (`Password.*`) and `EmailVerification.InvalidOrExpiredOtp` / `EmailVerification.TooManyAttempts` as 400; `403 User.SelfRegistrationClosed` when sign-up is closed; `409 User.DuplicateEmail` when the address gained an account while the code was being typed, or when the same request is sent twice — the account exists, and the answer is to sign in; and `409 User.AccountCreatedSignInRequired` in the rare case that the account was created but the session could not be issued, which the accounts application answers by sending the person to the sign-in screen.

*In code:* `Auth/Auth.Application/Features/Authentication/CompleteRegistration/CompleteRegistrationCommandHandler.cs`; the account and the consumed code are written in one transaction by `UserRepository.CreateVerifiedAsync`.

#### POST `/api/v1/auth/email-code/start`

**Sign-in and sign-up by emailed code** (OI-215) are one flow of three or four requests: the address, the code, then the step the server names once the code matched. This is the first. It takes an address and sends **one message** to it; the answer is the same for every address.

**Auth:** Anonymous, first-party origins only (`[RequireFirstPartyOrigin]`) | **Rate Limited:** `register` policy, and a gateway route of its own under the same policy — one message per start, so it spends the sign-up budget.

**Request:** `{ "email": "person@example.com", "preferredLanguage": "en" }` — `preferredLanguage` is the language of a message to an address with no account, and of an account created from it.

**Response (200):** the shape of `registration/start` — `{ "pendingId", "maskedEmail", "expiresAt" }` — for every address.

**One answer, one message, chosen by server state and never visible in the answer.** Both lookups (the account, the deletion reservation) run for every address in the same order; then exactly one message is enqueued:

| The address | The message |
|---|---|
| has an account (confirmed or not, or waiting for deletion) | a sign-in code (`email-sign-in-code`) |
| has no account, and sign-up is open | the registration code (`email-verification`, as `registration/start` sends) |
| has no account, and sign-up is closed | a "no account at this address" notice (`sign-in-no-account`); the code is stored, never sent |
| is reserved by a deleted account | the existing notice, no code |

The row is the registration's own: one live row and one mail window per address, shared with `registration/start`, so the two doors together never mail an address more than either would alone. Asking again rotates the code.

**Errors:** `400` for an address that is not one; `403 User.EmailCodeSignInUnavailable` for **every** address while `Email:Enabled` is off (nothing could deliver a code), before any lookup. The steps that take the code refuse the same way while email is off, so the screens need email to sign up too: a development machine runs with `Email:Enabled` on (in Development the API writes the code it sends to its log) or with a local mail sink.

`registration/start` keeps its own door for API clients (its closed door refuses before classification), refuses the same way while email is off, and classifies an address exactly as this start does; the screens no longer call it.

**The wrong-code ceiling (D-110-2).** Each code has five tries. On top of that, every wrong code at any step that checks the pending row's code — `email-code/verify`, `email-code/sign-in`, `email-code/recover`, `registration/verify` and `registration/complete` — counts against the **address**, under the row's lock, in a window that opens at its first wrong code and lasts 24 hours. A new code never resets the count (a successful one ends the row). Once `Email:MaxWrongCodesPerDay` (default 20, 5–100) is reached, every code for that address is refused with **`400 EmailVerification.WrongCodeLimitReached`** — a right one too — until the window passes, before any comparison. The password, a provider and "forgot password" stay open. It is the same for every address, with an account or without. Two more steps take an emailed code without a sign-in, `verify-email` and `deletion/confirm`: each has a count of its own with the same number, described at the step.

*In code:* `Auth/Auth.Application/Features/Authentication/StartEmailCodeSignIn/StartEmailCodeSignInCommandHandler.cs`.

#### POST `/api/v1/auth/email-code/verify`

Checks the code **without spending it**, and only after it matched says what comes next. Nothing in an answer before the match depends on the account.

**Auth:** Anonymous, first-party origins only | **Rate Limited:** `registration-followup` policy — it sends nothing.

**Request:** `{ "pendingId": "opaque-handle", "otp": "123456" }`

**Response (200):** `{ "step": "signIn" }`, `{ "step": "recover" }`, or `{ "step": "completeAccount", "passwordRequired": true, "nameRequired": false }` — the last with the fields the deployment's settings ask a new account for (`Registration:PasswordAtSignUp`, `Registration:NameAtSignUp`).

**Errors:** `403 User.EmailCodeSignInUnavailable` while `Email:Enabled` is off, before any lookup and with no attempt charged (the same for `sign-in` and `recover`); `400 EmailVerification.InvalidOrExpiredOtp` / `EmailVerification.TooManyAttempts` (five wrong codes across every step of the row spend it) / `EmailVerification.WrongCodeLimitReached` (the address's wrong-code ceiling, above); `403 User.SelfRegistrationClosed` for a matched code to an address with no account while sign-up is closed; `409 User.DuplicateEmail` for an account being deleted for good.

| `step` | Next request |
|---|---|
| `signIn` | `POST /api/v1/auth/email-code/sign-in` |
| `recover` | `POST /api/v1/auth/email-code/recover` |
| `completeAccount` | `POST /api/v1/auth/registration/complete` with the same handle and code, and the fields named (none: the account is created straight away) |

*In code:* `Auth/Auth.Application/Features/Authentication/VerifyEmailCodeSignIn/VerifyEmailCodeSignInCommandHandler.cs`.

#### POST `/api/v1/auth/email-code/sign-in`

Spends the code and signs in. A sign-in exit like `login`: it mints the browser sign-in cookie, takes the "Stay signed in" choice, and ends in a session, a second-factor challenge, or a `nextStep`.

**Auth:** Anonymous, first-party origins only, issues a first-party session | **Rate Limited:** `login` policy — one sign-in, one permit, like the password.

**Request:**

```json
{
  "pendingId": "opaque-handle",
  "otp": "123456",
  "requireFullProof": false,
  "staySignedIn": false
}
```

**The order is the contract.** The code's shape, then the code under the row's lock (a wrong one is charged first); the account by the row's address (none, or waiting for deletion: `nextStep` names the step, nothing spent); the lock by the provider sign-in's rule — an emailed code proves the mailbox, never the password, so it **lifts no lock**: a lapsed one is repaired, a timed one admits only the owner's own device, the hard lock and an administrator's lock refuse; then the code is spent atomically, so it signs in **once**.

**The first confirmation touches nothing but the address.** An address proven here for the first time is confirmed, once the code is spent. A password the account already has stays, with the change an administrator may have asked for at the first sign-in: the answer is then a `passwordChangeTicket` and no session, as after a password sign-in. The two other proofs of the mailbox confirm it the same way: a password set through the emailed reset link, and a Google or Apple sign-in whose verified address is the account's own.

**Then the decision:**

| The account | The answer |
|---|---|
| has a password and holds any platform permission, or the request asked `requireFullProof` | `200` with `nextStep: { "step": "passwordRequired" }` and no token: the client continues with the ordinary `POST /api/v1/auth/login`, which counts wrong passwords and opens the second step as today |
| has the authenticator app | the challenge, as a password sign-in gets it (`twoFactorMethods`: `totp`, `recovery`) |
| has the emailed code as its second factor | the session, with no second step: the code just proved that mailbox. The server logs one line under its own signal code, with the account id only |
| otherwise | the session |

**Full proof is read from the platform claims, never from the enforcement switch.** A password account that holds a platform permission always proves its password after the code, whatever `TwoFactor:EnforceForPlatformAdmins` says: keyed on the switch, a mailbox holder would reach an administrator whenever it is off. `requireFullProof` is add-only: a client that forges it only asks for more.

**The rule covers platform administrators with a password.** An administrator without one signs in by code: its mailbox is its first factor and its authenticator app its only second proof. So authority over the platform is never given to an account that has neither a password nor the app, and never left with one, whether `TwoFactor:EnforceForPlatformAdmins` is on or off. A role or a permission that reaches the platform is refused to it (409 `User.PlatformAuthorityNeedsPasswordOrApp`), and so is a permission added to a platform role it holds (409 `Role.HolderNeedsPasswordOrApp`; an account waiting for deletion counts too, until it is deleted); `remove-password` refuses until the app is bound; and while the account has no password, `2fa/disable` (409 `TwoFactor.AppNeededWithoutPassword`) and an administrator's reset (409 `TwoFactor.ResetNeedsPassword`) leave the app where it is. A passkey takes the place of neither, since passkeys can be switched off. **An account that held the authority before this rule keeps it.** The console shows it on the **Team** tab under the **No password** filter: send it the password link, or have its owner bind the app.

**How the session records it.** A sign-in opened by the emailed code records `EmailCode`; for an account **without a password** it also records `EmailCodeFirstFactor`, so the code counts as that account's first factor:

| Bit | Value | Meaning | First factor | Proves the password |
|---|---|---|---|---|
| `Password` | 1 | The password | yes | yes |
| `ExternalIdentity` | 2 | Google or Apple | yes | no |
| `EmailCode` | 4 | An emailed code was proved | no, by itself | no |
| `Totp` | 8 | The authenticator app | — (second factor) | no |
| `RecoveryCode` | 16 | A recovery code | — (second factor) | no |
| `Passkey` | 32 | A passkey signed the sign-in (S20; issued from PR B) | yes | no |
| `PasskeyUserVerified` | 64 | The device verified the person for that passkey: two factors on its own | — | no |
| `EmailCodeFirstFactor` | 128 | The emailed code opened the sign-in of an account without a password | yes | no |

A session's two-factor status is a first factor and the app or a recovery code, or (S20, from PR B) a user-verified passkey, which proves two factors by itself: its `amr` is `pop`, `user`, `mfa`. A password account that signs in by code holds `EmailCode` only, so anything that needs a first factor asks for its password — binding the authenticator app included (`2fa/setup` and `2fa/enable` answer `403 Auth.ReauthenticationRequired`); an account without one holds the new bit and manages its app and platform authority fully. An older build reads the stored value through its own mask and sees `EmailCode` alone.

**Errors:** the code's `400`s as on `verify`; the lock refusals as on `login`; `429` from the budget.

*In code:* `Auth/Auth.Application/Features/Authentication/SignInWithEmailCode/SignInWithEmailCodeCommandHandler.cs`; the full-proof rule is `Common/EmailCodeFullProofRule.cs`; the bit is in `Auth/Auth.Domain/ValueObjects/AuthenticationMethods.cs`.

#### POST `/api/v1/auth/email-code/recover`

The third way back from the deletion grace period, beside the password (`deletion/recover`) and the provider (`deletion/recover-external`): an account without a password could otherwise never return. Same request as `sign-in` plus `twoFactorCode` (the app's code or a recovery code). With the app bound and no code sent, it answers `403 User.TwoFactorRequired` **before** spending the code, so the person keeps it for the next try; and the emailed code is spent only after the app's code was accepted, so a wrong app code keeps it too. A password account that holds platform authority, or a request with `requireFullProof`, is answered `nextStep: passwordRequired` and recovers through `deletion/recover`; an administrator whose only usable factor is a passkey is answered `403 Auth.PasskeyRequired` before that, with the code unspent. No lock refuses: a deactivated, not yet activated or administrator-locked account has its deletion cancelled and gets no session, as at `deletion/recover`.

**Auth:** Anonymous, first-party origins only, issues a first-party session | **Rate Limited:** `login` policy.

*In code:* `Auth/Auth.Application/Features/AccountDeletion/RecoverAccountWithEmailCode/RecoverAccountWithEmailCodeCommandHandler.cs`.

#### POST `/api/v1/auth/remove-password`

Removes the signed-in account's own password (D-215-3). Afterwards the account signs in with an emailed code.

**Auth:** Authenticated. **No body**: the confirmation is the screen's.

**Allowed only when all of these hold:** a sign-in, or a proof in place, within `TwoFactor:ReauthenticationMaxAgeMinutes` that **proved the password**, and the authenticator app too when it is on (an emailed code never suffices); `Email:Enabled` on and the address confirmed; the emailed code is not the account's second factor (it would follow a sign-in by emailed code: switch it off or bind the app first); and an account that holds any platform permission has its **authenticator app bound** (D-110-1): without a password and without the app, the mailbox alone would open it. Platform administrators may remove theirs once the app is bound.

**Effects:** in one transaction, the account's other sessions end and the hash is removed only over the hash that was read, and joins the password history: either all of it is saved or nothing is. After it a `PasswordRemovedEvent` is audited and emails the account (`password-removed`); and the tokens of the ended sessions and every other credential of the account are revoked — **always**, whatever `Session:TerminateSessionsOnPasswordChange` says — and the current session is kept.

**Response:** `204`. **Errors:** `403 Auth.ReauthenticationRequired` (prove the password in place, or sign in again with it), `403 User.EmailNotConfirmed`, `409 User.PasswordNotSet`, `409 User.PasswordRemovalRequiresEmail`, `409 User.PasswordRemovalBlockedByEmailCodeFactor`, `409 User.PasswordRemovalRequiresAuthenticatorApp` (platform authority without the app; the profile card says to set the app up first).

Binding the emailed code as a second factor (`POST /api/v1/auth/2fa/email/enable`) is refused for an account without a password (`TwoFactor.EmailCodeRequiresPassword`, in place since the emailed second factor itself).

*In code:* `Auth/Auth.Application/Features/Authentication/RemovePassword/RemovePasswordCommandHandler.cs`.

#### Sign-up options: `Registration:PasswordAtSignUp` and `Registration:NameAtSignUp`

Both `true` as shipped, so a deployment that changes nothing keeps today's sign-up. They apply to both doors that create accounts — `registration/complete` and `invitations/register` — and never to the administrator's create-user form.

- **`PasswordAtSignUp` off:** a new account has no password and signs in by emailed code; the sign-in page puts the code first (`primaryMethod: "code"` in the branding answer). **Honoured only while `Email:Enabled` is on** — with email off, sign-up asks for a password whatever the switch says — and a save that would leave it off with email off is refused from either section (`400 SystemSettings.PasswordlessSignUpRequiresEmail`). Switching email off while accounts without a password exist asks for a confirmation that shows how many (`GET /api/v1/admin/system-settings/email/two-factor-accounts` answers `passwordlessCount` beside `count`).
- **`NameAtSignUp` off:** the names are optional. An account without a name shows its address wherever a name is shown or mailed, its access token carries no `name`, `given_name` or `family_name` claim, and the profile and the administrator's edit accept empty names.

A field sent when it is not required is validated and kept. An invitation without a password creates the account without a session, as before; the page then starts a sign-in by code for the invited address.

The branding answer (`GET /api/v1/platform/branding`) carries the effective options for the sign-in page: `codeSignInOffered` (email on), `primaryMethod`, `selfRegistrationOpen`, `passwordAtSignUp`, `nameAtSignUp`. The browser caches them; the server decides every request on its own settings.

#### GET `/api/v1/auth/external-providers`

List all enabled external authentication providers.

**Auth:** Anonymous

**Response (200):**

```json
[
  {
    "code": "google",
    "name": "Google",
    "iconUrl": "https://...",
    "isEnabled": true,
    "displayOrder": 1
  }
]
```

#### POST `/api/v1/auth/external-login`

Authenticate via external provider (e.g., Google).

**Auth:** Anonymous | **Rate Limited:** `login` policy

**A first sign-in here is a registration.** When the provider identity matches no account, this endpoint creates one. `Registration:AllowExternalProvisioning` decides whether it may; closed, it answers `403 User.ExternalRegistrationClosed` before the avatar import, and creates nothing. Only that branch is gated — an account that already exists keeps signing in, and a provider still links to an account holding the same address.
*In code:* `Auth/Auth.Application/Features/Authentication/ExternalLogin/ExternalLoginCommandHandler.cs`, in the branch that creates a user, after the reservation guard and before the avatar import.

**It confirms the address it proves.** When the address the provider verified is the account's own, an account whose address was not confirmed yet — one an administrator created — is confirmed by this sign-in, and keeps its password. A returning person is found by the link, not by the address, so an address that has changed at the provider since confirms nothing.

**Request:**

```json
{
  "provider": "google",
  "idToken": "eyJhbGciOiJSUzI1NiIs...",
  "nonce": "random-nonce-value",
  "createOrganization": false
}
```

**Response (200):** Same as login response.

**`nonce` must be the value `POST /api/v1/auth/external-nonce` returned to this browser.** That call also sets an HttpOnly cookie holding its hash, and the sign-in is refused with `ExternalAuth.NonceRequired` when the pair does not match. No setting turns this off. Pending-deletion recovery by provider follows the same rule. A successful sign-in (a session or a two-step challenge) and a successful recovery delete the cookie; an error keeps it, so the pending-deletion and two-step answers can be resubmitted with the same token and nonce.

> The system validates the Google ID token server-side, creates/links the user account, and returns JWT tokens.

**Where the Google ID token comes from.** The shipped apps' button opens a popup to Google's authorization page (`response_type=code`, `scope=openid email profile`, a fresh `state`, the server-issued `nonce`, a PKCE S256 challenge, `prompt=select_account`). Google returns the person to `<app origin>/google-callback.html` with a one-time code; that page hands it to the sign-in page, which calls `POST /api/v1/auth/external/google/code` below and presents the returned ID token here, unchanged. No Google script is loaded into the apps.

#### POST `/api/v1/auth/external/google/code`

Exchange the one-time code Google sent to an app's callback page for the ID token, at Google's token endpoint, with the client secret and the sign-in's PKCE verifier.

**Auth:** Anonymous; the `Origin` must be exactly one of `IdentityProvider:FirstPartySpaOrigins` (`403 Auth.FirstPartyOriginRequired` otherwise, a request **without** an `Origin` and every request while the list is empty included: the callback address is built from it) | **Rate Limited:** `external-code` policy (20 per 60 s per client address: `RateLimiting:ExternalCodePermitLimit`, `RateLimiting:ExternalCodeWindowSeconds`). The gateway forwards it on a route of its own (`external-code-route`, `api` policy), off the sign-in limit, so a Google sign-in spends one `login` permit (at `external-login`), as before.

**Request:**

```json
{
  "code": "4/0Ab...",
  "codeVerifier": "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"
}
```

`code`: required, at most 512 characters (`ExternalAuth.CodeRequired`, `ExternalAuth.CodeTooLong`). `codeVerifier`: 43 to 128 characters of `A-Z a-z 0-9 - . _ ~` (RFC 7636, `ExternalAuth.CodeVerifierInvalid`). There is no `redirectUri` member: the API sends Google `<Origin>/google-callback.html`, built from the verified `Origin`.

**Response (200):** `{ "idToken": "eyJ..." }` with `Cache-Control: no-store`. **Only the ID token**: Google's access token and any refresh token never leave the API. It is not validated here and nobody is signed in; `external-login` validates it (signature, audience, the server-issued nonce) exactly as before. No audit row is written here; the sign-in writes its own.

**Failures:** `400 ExternalAuth.CodeExchangeFailed` when Google refuses the code (spent, expired, another verifier); `400 ExternalAuth.ProviderNotConfigured` when Google sign-in is off, its client ID or secret is missing, or Google refuses the client (`invalid_client`, `unauthorized_client`, `redirect_uri_mismatch`: logged at Error with Google's reason); `503 Http.Unavailable` with `Retry-After` when Google cannot be reached in 5 seconds or answers 5xx. Nothing secret is logged: not the code, the verifier, the secret or any token.

#### POST `/api/v1/auth/refresh`

Exchange a refresh token for new access and refresh tokens.

**Auth:** Anonymous

**Request:**

```json
{
  "refreshToken": "dGhpcyBpcyBhIHJlZnJlc2ggdG9rZW4..."
}
```

**Response (200):**

```json
{
  "accessToken": "eyJhbGciOiJSUzI1NiIs...",
  "refreshToken": "bmV3IHJlZnJlc2ggdG9rZW4...",
  "tokenType": "Bearer",
  "expiresIn": 900,
  "refreshExpiresIn": 604800
}
```

> When `RotateRefreshTokens` is `true` (default), the old refresh token is revoked and a new one is issued.

**The console and the accounts app send no token, only `{ "renewalId": "<uuid>" }`.** With `IdentityProvider:SpaRefreshCookieEnabled` on, their token lives in their own `__Host-` HttpOnly cookie, which is read only when the `Origin` is listed in `IdentityProvider:FirstPartySpaOrigins`; the response carries `"__cookie__"` as `refreshToken` and the rotated token in `Set-Cookie`. A real token in the body still wins, so every non-browser client keeps this exact contract. Two concurrent refreshes of one token no longer race: one rotates and the other gets a token of its own in the same session.

**`renewalId` names the renewal** (optional, a UUID). The app sends the same one until it has stored an answer; the same renewal asked again gets the token it was given while that token is unused. It counts only with the cookie: beside a token in the body it is ignored. A value that is no UUID is a 400.

**`POST /api/v1/auth/logout/cookie`** (anonymous, first-party `Origin` only) ends the session behind the app's refresh cookie, and this browser's SSO session with it, when the bearer sign-out cannot run — an expired or refused access token — or has failed, and deletes the cookie. Body `{ "sessionId": "<sid>" }`, optional: when given and the cookie now belongs to another session, nothing is ended. Response `{ "ended": true|false }`.

#### How a person actually signs in: the authorization-code flow with PKCE

**This is the flow both shipped web applications use, and the one a third-party application should use.** It exists so that an application never handles anyone's password. Instead the application sends the browser to this API, the person types their password on a page this API controls, and the application gets back a short-lived code that it trades for tokens. PKCE — Proof Key for Code Exchange, pronounced "pixy" — is the part that stops a stolen code from being useful to anyone but the application that started the flow.

**There are no client secrets here.** An application that runs in a browser or on a phone is a *public client*: a secret could be read out of it, so the system does not issue one. PKCE takes the secret's place, and it is mandatory — a token request without a valid verifier is rejected. A server-side web application (a Backend-for-Frontend) can authenticate itself without a secret too: it signs an assertion with a sign-in key (`private_key_jwt`), and a code issued to one of its server-side redirect URIs is redeemable only that way (OI-171). The discovery document lists `"none"` and `"private_key_jwt"`, and never `client_secret_basic`.

The eight steps, in order. Nothing is skipped.

1. **The application invents a random string and keeps it.** This is the `code_verifier`. It never leaves the application.
2. **The application hashes that string with SHA-256 and base64url-encodes the result.** This is the `code_challenge`. It is safe to send in a URL, because a hash cannot be turned back into the verifier.
3. **The application sends the browser to the authorize endpoint**, with the challenge and the address it wants the person returned to:

   ```text
   GET https://localhost:5101/api/v1/Auth/authorize
       ?response_type=code
       &client_id=my-app
       &redirect_uri=https://localhost:5173/callback
       &code_challenge=E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM
       &code_challenge_method=S256
       &state=opaque-value-the-app-checks-later
   ```

   `client_id` is the application's code as registered. `redirect_uri` must be one of the addresses registered for that application; `state` is any opaque value the application will recognise when it comes back, and checking it is how the application detects a forged return. Two optional parameters force a fresh sign-in at AuthSystem even when the person already has a session: `prompt=login`, and `max_age=<seconds>`, which rejects a session older than that many seconds. A sign-in through an external provider is answered by that provider's own session (see [APPLICATION_INTEGRATION_GUIDE.md](APPLICATION_INTEGRATION_GUIDE.md#asking-for-a-fresh-sign-in-promptlogin)).
4. **The API checks `client_id` and `redirect_uri` before doing anything else.** If the application is unknown, or the redirect address is not one of its registered ones, the answer is **400 Bad Request and no redirect at all** — deliberately, because redirecting to an unverified address is how open-redirect attacks work.
5. **Now the API looks for the browser's `auth_idp` sign-in cookie.** If a valid one is present, skip to step 7.
6. **If there is no valid cookie, the API stores the request and sends the browser to the accounts application's sign-in page**, at `{IdentityProvider:AccountsBaseUrl}/login?client_id=<application code>&auth_request=<64 lowercase hex characters>`, followed by the resolved `ui_locales` and `ui_theme` when the application sent them (the language and colour mode of the accounts pages for this flow; see [APPLICATION_INTEGRATION_GUIDE.md](APPLICATION_INTEGRATION_GUIDE.md#step-2-how-a-person-actually-signs-in)). The handle is a 256-bit random reference to the stored request (only its HMAC is kept, in `dbo.AuthorizationRequests`), so the page URL holds no address a web application firewall could refuse. The person signs in there, which sets the `auth_idp` cookie, and the accounts application sends the browser to `/api/v1/auth/authorize/resume` with the same two values: the API runs this same authorize request again from the stored values, every check included, now with a cookie. This is the only place a password is typed. With `IdentityProvider:AuthorizationRequestHandlesEnabled` off (the rollback lever), the page carries `returnTo=<the whole original authorize URL>` instead, and the accounts application sends the browser back to it.
7. **The API mints a one-time code and redirects the browser to the application's `redirect_uri`**, with `code` and the original `state` attached. **That code is valid for 60 seconds and can be used once.**
8. **The application exchanges the code for tokens** by calling the token endpoint from its own code, sending the verifier it kept in step 1. The API hashes that verifier, compares it with the challenge from step 3, and issues tokens only if they match.

*In code:* the authorize endpoint is `Auth/Auth_API/Modules/Authentication/Controllers/AuthController.cs:219`, its logic `Auth/Auth.Application/Features/Authentication/Authorize/AuthorizeCommandHandler.cs`; the code lifetime is `IdentityProvider:AuthorizationCodeLifetimeSeconds`, default 60 (`Auth/Auth.Application/Configuration/IdentityProviderSettings.cs:43`).

#### GET `/api/v1/auth/authorize`

The OAuth 2.0 authorization endpoint — step 3 above. It always answers with a redirect (HTTP 302), never with a JSON body, except when it refuses.

**Auth:** Anonymous

**Query parameters.** All are spelled in snake_case, as the OAuth specification requires — not camelCase like the rest of this API.

| Parameter | Required | Description |
|---|---|---|
| `response_type` | Yes | Must be `code`. Nothing else is supported |
| `client_id` | Yes | The registered application's code |
| `redirect_uri` | Yes | Must exactly match one of that application's registered redirect addresses |
| `code_challenge` | Yes | Base64url of the SHA-256 hash of the verifier |
| `code_challenge_method` | Yes | Must be `S256`. The weaker `plain` method is not supported |
| `state` | No, but use it | Opaque value echoed back untouched on the redirect |
| `prompt` | No | `login` forces a fresh sign-in at AuthSystem even if a session exists; a sign-in through an external provider is answered by that provider's own session |
| `max_age` | No | Seconds. A session older than this must sign in again |

**Response (302), when the browser already had a valid sign-in cookie:**

```text
Location: https://localhost:5173/callback?code=<one-time code>&state=opaque-value-the-app-checks-later
```

**Response (302), when it did not:**

```text
Location: https://accounts.example.com/login?client_id=<application code>&auth_request=<64 lowercase hex characters>
```

With `IdentityProvider:AuthorizationRequestHandlesEnabled` off, the same redirect carries `returnTo=<url-encoded original authorize request>` instead. `prompt=create` opens `/register` rather than `/login`, and `create_organization=true` may open `/create-organization`, in the same shape.

**Response (400):** a ProblemDetails body, with no redirect, when `client_id` is unknown or `redirect_uri` is not registered for it.

#### GET `/api/v1/auth/authorize/resume`

Where the accounts application sends the browser back once its page is done with a stored request. It reads the same two cookies as the authorize endpoint and runs the stored request through the same pipeline, every check included; a resume that needs an accounts page again sends the browser there with the same handle.

**Auth:** Anonymous. Rate-limited by the Gateway's `auth` policy, through the same route as the authorize endpoint.

| Parameter | Required | Description |
|---|---|---|
| `client_id` | Yes | Must be the `client_id` the stored request was made with |
| `auth_request` | Yes | The handle: exactly 64 lowercase hex characters |
| `skip_organization` | No | `true` withdraws the stored request's `create_organization`, for good ("continue without an organization"). Any other value is ignored |

**Response (302):** whatever the authorize endpoint would answer for the stored request. An unknown, expired or malformed handle, or a `client_id` that is not the stored request's, redirects to `{IdentityProvider:AccountsBaseUrl}/sign-in-expired`, with `?client_id=<code>` only when that code is an active application's, and never a JSON body.

#### POST `/api/v1/auth/token`

The OAuth 2.0 token endpoint — step 8 above. Two things about it differ from every other endpoint in this API, and both trip people up.

**It takes a form, not JSON.** The `Content-Type` must be `application/x-www-form-urlencoded`. Posting JSON to it returns 415.

**Its response uses snake_case field names**, because standard OAuth client libraries expect exactly those names. Everything else in this API is camelCase.

**Auth:** Anonymous | **Rate limited:** `token` policy — 300 requests per 60 seconds, per client address (its own budget, apart from sign-in)

**Request — the `authorization_code` grant:**

```text
grant_type=authorization_code
&code=<the one-time code from the redirect>
&redirect_uri=https://localhost:5173/callback
&client_id=my-app
&code_verifier=<the random string kept in step 1>
```

**Request — the `refresh_token` grant.** The same endpoint also renews tokens, which is convenient for a standard OAuth client that only knows this one address:

```text
grant_type=refresh_token
&refresh_token=<a valid refresh token>
```

Any other `grant_type` is rejected with the error code `Auth.UnsupportedGrantType`.

**Response (200):**

```json
{
  "access_token": "eyJhbGciOiJSUzI1NiIs...",
  "token_type": "Bearer",
  "expires_in": 900,
  "refresh_token": "dGhpcyBpcyBhIHJlZnJlc2ggdG9rZW4...",
  "refresh_expires_in": 604800
}
```

*In code:* `Auth/Auth_API/Modules/Authentication/Controllers/AuthController.cs:267`; the response record is `OAuthTokenResponse` in `Auth/Auth.Application/Features/Authentication/TokenExchange/ExchangeAuthorizationCodeCommand.cs:36-51`.

#### POST `/api/v1/auth/logout`

Terminate the current session and revoke tokens.

**Auth:** Authenticated

**Request:**

```json
{
  "refreshToken": "dGhpcyBpcyBhIHJlZnJlc2ggdG9rZW4...",
  "logoutAllDevices": false
}
```

| Field | Description |
|---|---|
| `refreshToken` | Optional; if provided, the specific refresh token is revoked |
| `logoutAllDevices` | If `true`, revokes all sessions and tokens for the user |

**Response:** 204 No Content, once the session and this browser's SSO session have ended. If either could not be ended, the answer is a 5xx: send the request again. A 401 to that one means that the token is refused, as it is once its session has ended; `POST /api/v1/auth/logout/cookie`, with the session's id, then ends what is left.

#### POST `/api/v1/auth/change-password`

Change the authenticated user's password.

**Auth:** Authenticated

**Request:**

```json
{
  "currentPassword": "OldP@ssw0rd!",
  "newPassword": "NewSecureP@ss1!",
  "confirmNewPassword": "NewSecureP@ss1!",
  "terminateSessions": false
}
```

| Field | Description |
|---|---|
| `terminateSessions` | If `true`, terminates all other sessions after password change |

**Response:** 204 No Content

**Validations:** Password policy enforcement, password history check (last 3 passwords).

**Refusals:** 400 `User.InvalidCurrentPassword` for a wrong current password; 403 `User.AccountLockedUntil`, `User.AccountLocked` or `User.AccountLockedResetRequired` while a lock, or the limit of the client's address, refuses it, as on `login`; 403 `User.AccountInactive` or `User.AccountPending` for an account that may not sign in. The current password goes through the sign-in's own check, so a wrong one adds to the same count, and a change that succeeds lifts an automatic lock and restarts that count.

#### POST `/api/v1/auth/forgot-password`

Initiate password reset flow (sends email with reset token/OTP).

**Auth:** Anonymous | **Rate Limited:** `login` policy

**Request:**

```json
{
  "email": "user@example.com"
}
```

**Response (200):**

```json
{
  "message": "If the email exists, a password reset link has been sent.",
  "maskedEmail": "us***@example.com"
}
```

> The response is intentionally vague to prevent email enumeration.

> **One live link per account.** While an unused, unexpired link exists, a further request reissues nothing — no new token, no invalidation, no mail — and returns this same body, so a repeat cannot be told apart from a fresh issue. This is what keeps a stranger who knows your address from killing your link by asking again. The cost is explicit: a lost email waits out `Email:ResetTokenExpirationMinutes` (shipped **30**), which is therefore also the reissue interval. A successful reset invalidates every other live link for the account.

#### POST `/api/v1/auth/reset-password`

Complete a password reset using the token from the emailed link.

**Auth:** Anonymous | **Rate limited:** `password-reset` policy — 10 requests per 60 seconds, per client IP address. This is the stricter of the two policies; every other anonymous endpoint in this section uses `login`, which allows 20.

**There is no email field, and that is deliberate.** The token identifies the account on its own — the server looks the reset up by a hash of the token alone. Sending an address alongside it would add nothing and would let an attacker test whether an address exists.

**Request:**

```json
{
  "token": "reset-token-from-email",
  "newPassword": "NewSecureP@ss1!",
  "confirmNewPassword": "NewSecureP@ss1!",
  "terminateSessions": true
}
```

| Field | Required | Description |
|---|---|---|
| `token` | Yes | The token from the reset link. Identifies the account by itself |
| `newPassword` | Yes | Checked against the configured password policy at the moment of use, not against a hardcoded length |
| `confirmNewPassword` | Yes | Must equal `newPassword` |
| `terminateSessions` | No | End every other session after the change. When omitted, the server's configured default applies |

**Response:** 204 No Content
*In code:* `Auth/Auth_API/Modules/Authentication/Contracts/ResetPasswordRequest.cs`.

**It also confirms the address.** The link goes to the account's own address and nowhere else, whoever asked for it, so a completed reset proves the mailbox: an account whose address was not confirmed yet signs in with the new password at once, with no further code.

#### GET `/api/v1/auth/sessions`

List all active sessions for the authenticated user.

**Auth:** Authenticated

**Response (200):**

```json
[
  {
    "id": "3fa85f64-...",
    "ipAddress": "192.168.1.1",
    "userAgent": "Mozilla/5.0...",
    "deviceId": "device-123",
    "createdAt": "2026-03-12T10:00:00Z",
    "lastActivityAt": "2026-03-12T14:30:00Z",
    "expiresAt": "2026-03-13T10:00:00Z",
    "isCurrent": true
  }
]
```

#### DELETE `/api/v1/auth/sessions/{sessionId}`

Terminate a specific session.

**Auth:** Authenticated

**Response:** 204 No Content

#### DELETE `/api/v1/auth/sessions`

Terminate all sessions except the current one.

**Auth:** Authenticated

**Response (200):**

```json
{
  "terminatedCount": 3
}
```

#### GET `/api/v1/auth/devices`

List the browsers this account has signed in from. A *device* here is one browser on one machine, not one session — a person who has three tabs open in Chrome has one device and possibly several sessions.

**Auth:** Authenticated

**Response (200):**

```json
[
  {
    "id": "3fa85f64-...",
    "deviceName": "Chrome on Windows",
    "deviceType": "desktop",
    "firstSeenAt": "2026-01-04T09:12:00Z",
    "lastSeenAt": "2026-03-12T14:30:00Z",
    "activeSessionCount": 2,
    "isCurrent": true
  }
]
```

`deviceType` is one of `unknown`, `desktop`, `mobile`, `tablet` — lower-case, unlike most enumerated values in this API. The browser's own signature is deliberately not returned; the `id` is all you need to act on it.
*In code:* `Auth/Auth.Application/DTOs/KnownDeviceDto.cs`.

#### DELETE `/api/v1/auth/devices/{deviceId}`

Forget a browser: end every session it still holds and its single sign-on, then remove its recognition record. From then on that browser asks for a sign-in before it enters any application. The person's other browsers keep their single sign-on, the one that asks among them.

The two endings are one transaction. When it fails, the answer is an error, nothing has changed and the browser is still in the list. A browser has an entry in the list for each address of the platform it signs in at, because it keeps its identifier per address, and one single sign-on for all of them: forgetting one of these entries from another browser ends it, unless every session of that entry had ended before the browser last signed in: the single sign-on then belongs to the other entry, which is still in the list.

**Auth:** Authenticated

**Response (200):**

```json
{
  "terminatedCount": 2
}
```

`terminatedCount` counts the sessions alone. It can be `0`, when they had all ended before; the single sign-on ends then too.

**You cannot forget the browser you are calling from.** That request is refused. Signing out is what ends the current session; forgetting is for the other machines.

#### GET `/api/v1/auth/login-history`

The caller's own recent sign-in attempts, successful and failed. This is a record of what happened, so nothing here can be revoked.

**Auth:** Authenticated

**Query parameters:**

| Parameter | Type | Default | Limit |
|---|---|---|---|
| `take` | integer | 20 | Between 1 and 100. Outside that range returns 400 |

**Response (200):**

```json
[
  {
    "id": "3fa85f64-...",
    "attemptedAt": "2026-03-12T14:30:00Z",
    "isSuccess": false,
    "secondFactorIncomplete": false,
    "secondFactorAttempts": 0,
    "failureReason": "Invalid password",
    "ipAddress": "203.0.113.7",
    "location": "Cairo, Egypt",
    "deviceName": "Chrome on Windows",
    "deviceType": "desktop"
  }
]
```

Three fields need explaining. **`secondFactorIncomplete`** is `true` when the password was accepted but the verification code was never supplied — the sign-in simply stopped, so it is neither a success nor a rejection, and `failureReason` is absent. **`secondFactorAttempts`** counts the codes that were rejected during one sign-in, so the history can show how hard somebody tried without one row per guess. **`location`** is approximate and derived from the IP address; it is absent unless the optional geographic-lookup database is configured, which by default it is not.
*In code:* `Auth/Auth.Application/DTOs/LoginAttemptDto.cs`.

#### GET `/api/v1/auth/me`

Echo back what the caller's own access token says about them, including the roles and permissions it carries.

**Auth:** Authenticated

**Response (200):**

```json
{
  "id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "email": "user@example.com",
  "firstName": "John",
  "lastName": "Doe",
  "displayName": "John Doe",
  "preferredLanguage": "en",
  "timeZone": "UTC",
  "theme": "dark",
  "roles": ["admin", "user"],
  "permissions": ["users:read", "users:create", "roles:read"],
  "mfaRequirement": "none"
}
```

**Those eleven fields are the whole body — there are no others.** The action builds the answer entirely from the claims in the bearer token and never reads a database row, so anything the token does not carry cannot appear here. In particular **`phoneNumber`, `emailConfirmed`, `twoFactorEnabled` and `status` are not on this endpoint at all**; asking for them here returns nothing, and a client that expects them will read `undefined`. `displayName`, `preferredLanguage`, `timeZone` and `theme` come back only when the token carries them, because null properties are omitted from every response; `roles` and `permissions` are always present, as arrays that may be empty.

**Use `GET /api/v1/users/me` ([5.4](#54-users)) when you need the real profile.** That one reads the database and returns a full `UserDto`, which does carry `phoneNumber`, `emailConfirmed`, `twoFactorEnabled`, `status` and the rest. The trade-off is the point of having both: `/auth/me` is a cheap claims echo that costs no query, `/users/me` is the authoritative record.
*In code:* `Auth/Auth_API/Modules/Authentication/Controllers/AuthController.cs:950-971`; the shape is `Auth/Auth.Application/DTOs/UserInfo.cs`.

**`/auth/me` is for the console and the accounts app only.** An application's access token (audience: the application's Code) gets 401 here, as on every other endpoint that requires authentication except `/auth/userinfo` below.

#### GET or POST `/api/v1/auth/userinfo`

The OpenID Connect UserInfo endpoint (OIDC Core §5.3), for applications that sign their users in through this system: the signed-in user's profile, limited to what the token's scopes allow. It is the address the discovery document lists as `userinfo_endpoint`.

**Auth:** an application's access token in the `Authorization` header, and nothing else. The action names its own authentication scheme, `OidcUserInfo`, which accepts a token whose audience is exactly one application Code (not `Jwt:Audience`) and is otherwise checked like every token here: issuer, signing key, `RS256`, lifetime. A console token gets 401 here, and the application's token gets 401 at every other endpoint that requires authentication, because those authenticate with the default scheme, whose audience is `Jwt:Audience`. A token in the query string or in a form field is never read. `POST` takes no body.

**Response (200), for a token whose `scope` is `openid profile email phone`:**

```json
{
  "sub": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "name": "John Doe",
  "given_name": "John",
  "family_name": "Doe",
  "locale": "en",
  "zoneinfo": "Europe/Istanbul",
  "picture": "https://localhost:5101/uploads/images/avatars/3fa85f64.png",
  "email": "user@example.com",
  "email_verified": true,
  "phone_number": "+90 532 123 4567",
  "phone_number_verified": false
}
```

**The body is built from the user's row, read at the call, and filtered by the token's `scope` claim.** `sub` is always there. `profile` adds `name`, `given_name`, `family_name`, `locale`, `zoneinfo` and `picture`; `email` adds `email` and `email_verified`; `phone` adds `phone_number` and `phone_number_verified`. A member is also left out when the user has no value: `zoneinfo` while the time zone is on automatic (stored as `UTC`; `Etc/UTC` is passed through), `picture` unless the composed image address is an absolute `http(s)` URL with no credentials (the relative default `ImageStorage:PublicBaseUrl` gives none), and both phone members when there is no phone. The two `*_verified` members are JSON booleans; `phone_number_verified` is `false` for everyone, because nothing verifies phones yet. A token minted before scopes existed has no `scope` claim and reads as `openid`. `roles`, `permissions`, `org_perm`, `org_id`, `org_name`, `theme` and `scope` never appear, although an application token can carry each of them. The response carries `Cache-Control: no-store`.

**A user the row read does not return (deleted) or who may not renew credentials (deactivated, pending, locked) gets the same 401 a revoked token gets:** code `Http.TokenRevoked` and `WWW-Authenticate: Bearer error="invalid_token"`, from the one helper the blacklist uses too. A revoked token, session or user is refused by the blacklist before the action runs, whichever scheme the endpoint names.

**What it does not re-check.** The scopes come from the token, and the application's entitlement is not read again: a scope removed from the application still reads through a token already issued, for at most one access-token lifetime. The next refresh narrows or refuses. Removing one user's access, restricting the application to invited users, switching it off, deleting it, or revoking the token at `/auth/revoke` is different: each ends the session or blacklists the token, and the next call gets 401.

**Rate limit:** none in the API, like the other single-row authenticated reads; at the gateway it has its own `userinfo-route` on the `api` policy, carved out of the sign-in limit of `auth-route`.
*In code:* the action is `Auth/Auth_API/Modules/Authentication/Controllers/AuthController.cs:988-1006`; the scheme is `Auth/Auth_API/Common/Authentication/AccessTokenValidation.cs` and its registration `BearerSchemeRegistration.cs` beside it; the answer is `Auth/Auth.Application/Features/Authentication/GetOidcUserInfo/GetOidcUserInfoQueryHandler.cs:38-76`; the shared 401 is `Auth/Auth_API/Common/Errors/BearerTokenRejection.cs`.

#### POST `/api/v1/auth/revoke`

Revoke a token (RFC 7009 compliant).

**Auth:** Anonymous. This is not an oversight: RFC 7009 makes the token itself the credential, so a client that holds a token can retire it without also holding a valid session. The companion endpoint `introspect`, immediately below, is the opposite — it **requires** a bearer token, because asking questions about someone else's token is a privileged act.

**Request:** `application/x-www-form-urlencoded`, as RFC 7009 has it; a JSON body is answered 415.

```http
POST /api/v1/auth/revoke
Content-Type: application/x-www-form-urlencoded

token=<the token>&token_type_hint=access_token
```

| Field | Required | Value |
|---|---|---|
| `token` | yes | The access token or refresh token to retire |
| `token_type_hint` | no | `access_token` or `refresh_token`: where the search starts. A token not found under the hint is looked up under the other type (RFC 7009 §2.1), so a mislabelled token is still revoked. Without a hint, a token containing dots is tried as an access token first and anything else as a refresh token; an unknown value is ignored |

**What each kind of token revokes:**

| Token | Effect |
|---|---|
| An access token: the console's, the accounts app's, or an application's | Its `jti` is blacklisted until the token's own `exp` plus `Jwt:ClockSkew`, and plus the largest skew the settings accept (300 seconds) on top, so the entry outlasts the last moment validation would still accept it. From the next request it gets 401 `Http.TokenRevoked`, at `/auth/userinfo` too. Its session and the session's other tokens are left alone: a leaked access token must not be enough to sign anyone out. A token already revoked is answered without a second write |
| A refresh token issued by a sign-in (it belongs to a session) | The whole session ends: its row ends first, and nothing renews it from there on; then its `sid` is blacklisted and every refresh token issued under it (this one included) is revoked. The `sid` stays blacklisted for at least 24 h 5 min (the longest access-token lifetime plus the largest clock skew), so a token issued before the lifetime was lowered is covered too. The session's access tokens then get 401 `Http.SessionRevoked` (RFC 7009 §2.1). The same user's other sessions stay signed in. Once the first write starts, the request's cancellation no longer stops it, so a client that signs out and hangs up does not leave it half done. An expired refresh token that was never revoked does the same (harmless: the session is dead anyway) |
| A refresh token without a session (legacy) | That one row |
| Anything else: unknown, already revoked, forged, an expired access token, malformed, or signed for another audience | Nothing is stored |

**Which access tokens count as this server's:** exactly those one of the two bearer schemes would accept: RS256 under the server's signing key, the configured issuer, not expired, and either the platform audience or exactly one application audience. Anything else is invalid, and nothing is stored for it, which is what keeps this anonymous endpoint from becoming a store anyone can write to.

**Where revocation holds:** on this server's own endpoints (`/auth/userinfo` and the rest of the API), where the blacklist is checked on every request. A resource server that validates the access token itself, for example through `Auth.Sdk`, does not see the blacklist and accepts a revoked access token until its `exp`.

**Response:** 200 OK with an empty body for any token, valid or not (RFC 7009 §2.2: an error would tell an anonymous caller whether a token was real). 400 `Auth.TokenRequired` only when `token` is missing or empty.

**Rate limit:** none in the API; at the gateway, the `auth` policy per address (`auth-route`).
*In code:* the action is `Auth/Auth_API/Modules/Authentication/Controllers/AuthController.cs:1013-1034`; the handler `Auth/Auth.Application/Features/Authentication/RevokeToken/RevokeTokenCommandHandler.cs`; the token check `Auth/Auth_API/Common/Authentication/IssuedAccessTokenValidator.cs`, registered beside the schemes in `BearerSchemeRegistration.cs`; the session kill `CredentialRevocationService.TerminateSessionAsync` in `Auth/Auth.Infrastructure/Authentication/`.

#### POST `/api/v1/app/machine/tokens/introspect`

Ask whether a token is still active (RFC 7662), as an application's own server, about that application's own tokens (OI-128 PR B; the former `/api/v1/auth/introspect`, which wanted a platform token, is gone).

**Auth:** an application's machine token carrying `tokens.introspect`. Not listed in the discovery document: client libraries that read it hold no machine token.

**Request:** `application/x-www-form-urlencoded`, as RFC 7662 fixes it: `token=<the token>`, and optionally `token_type_hint=access_token` or `refresh_token`.

**Response (200):**

```json
{
  "active": true,
  "scope": "openid profile",
  "client_id": "CRM-WEB",
  "sub": "3fa85f64-...",
  "username": "user@example.com",
  "email": "user@example.com",
  "exp": 1710244200,
  "iat": 1710243300,
  "iss": "https://localhost:5101",
  "aud": "CRM-WEB",
  "token_type": "bearer",
  "roles": ["customer"],
  "permissions": ["crm:leads:read"]
}
```

`active` is `true` only for an access token whose single audience is the calling application's code and that no revocation reaches (the token, its session, the person's sign-out of everything), or for the application's own refresh token that is neither revoked nor expired and whose session has not ended. Every other token, a platform token included, is `{ "active": false }`, with every other field omitted. The fields are what the token itself carries; nothing is read from the user's record.

**This is the one response in the whole API that uses snake_case.** RFC 7662 fixes the field names, so `token_type` and `client_id` are spelled that way here while every other endpoint would call them `tokenType` and `clientId`. Do not assume camelCase when parsing this one.
*In code:* `Auth/Auth.Application/DTOs/IntrospectTokenResponse.cs`.

`iss` is `Jwt:Issuer`; `aud` and `client_id` are the application's code.
*In code:* `Auth/Auth_API/Modules/MachineCredentialChecks/Controllers/MachineCredentialChecksController.cs`; `Auth/Auth.Application/Features/Authentication/IntrospectToken/IntrospectTokenQueryHandler.cs`.

#### POST `/api/v1/auth/send-verification-email`

Send a verification email to the authenticated user.

**Auth:** Authenticated | **Rate Limited:** `login` policy

**Response (200):**

```json
{
  "expiresAt": "2026-03-12T10:15:00Z",
  "maskedEmail": "us***@example.com"
}
```

#### POST `/api/v1/auth/verify-email`

Confirm an email address with the six-digit one-time password (OTP) that was emailed to it.

**Auth:** Anonymous | **Rate Limited:** `login` policy

**This endpoint has two behaviours, and which one you get depends on which field you send.** Send exactly one of `userId` or `email`; `otp` is always required.

**Path one — the self-service path, keyed by `email`.** This is what the accounts application uses after somebody registers. Confirming the address also **signs the person in**: the answer is a **200** carrying a full login response, and the identity-provider sign-in cookie is set on the same response. Nobody has to type their password again just after proving they own the mailbox.

```json
{
  "email": "user@example.com",
  "otp": "123456",
  "deviceId": "optional-device-identifier"
}
```

Response: **200**, with the same body shape as `POST /api/v1/auth/login`.

**Path two — the administrative path, keyed by `userId`.** This is for an administrator marking somebody's address confirmed. It signs nobody in and returns nothing.

```json
{
  "userId": "3fa85f64-...",
  "otp": "123456"
}
```

Response: **204 No Content.**

A client that assumes 204 will break on the first path, and a client that assumes a body will break on the second. Branch on the status code.

**What a refused code answers:** `400 EmailVerification.InvalidOrExpiredOtp` for a wrong or expired code and where there is no live one; `400 EmailVerification.TooManyAttempts` once the code's own five tries are spent, where a new code helps; `400 EmailVerification.WrongCodeLimitReached` once the account's wrong codes for the day are reached, where a new code does not.

**The wrong codes of a day (OI-346).** Every wrong code entered here counts against the **account**, on both paths alike and over every code issued to it; the tries of a code count until 24 hours after it expired. A new code never resets the count. Once it reaches `Email:MaxWrongCodesPerDay` (default 20, 5–100), the account's codes are refused here, a right one too, before any comparison. The count belongs to this step alone: a password reset link, a sign-in code and a provider that verified the same address still confirm it.
*In code:* `Auth/Auth_API/Modules/Authentication/Controllers/AuthController.cs:721-751`; the request contract is `Auth/Auth_API/Modules/Authentication/Contracts/VerifyEmailRequest.cs`.

#### POST `/api/v1/auth/resend-verification-email`

Resend email verification to a specific email address.

**Auth:** Anonymous | **Rate Limited:** `login` policy

**Request:**

```json
{
  "email": "user@example.com"
}
```

**Response (200):**

```json
{
  "expiresAt": "2026-03-12T10:15:00Z",
  "maskedEmail": "us***@example.com"
}
```

> **One live code per account.** While a valid code exists — unused, unexpired, attempts remaining — a further request reissues nothing and returns this same body; the code already in the inbox stays the only one that works, so a stranger cannot kill it by asking again. A code whose attempts are exhausted does not count as live, so its owner can always get a fresh one. A lost email waits out `Email:OtpExpirationMinutes` (shipped **5**).

#### Deleting an account without signing in

**These four endpoints exist because an app-store listing must offer a way to delete an account to somebody who has forgotten their password.** They form one flow, so they are explained together and then listed. Deletion is two-phase: confirming it schedules the account for destruction after a **30-day grace window**, during which the person can change their mind; only after that window does the irreversible work run. The grace period is `AccountDeletion:GraceDays`, which the shipped configuration sets to `30`.

The first two endpoints schedule a deletion. The second two cancel one that is still inside its grace window.

#### POST `/api/v1/auth/deletion/request`

Step 1: ask for a deletion code to be emailed to an address.

**Auth:** Anonymous | **Rate Limited:** `login` policy

**Request:**

```json
{
  "email": "user@example.com"
}
```

**Response:** 202 Accepted, with no body. **The answer is the same whether or not that address has an account** — the endpoint never reveals which addresses exist.

> **One live code per account.** While a valid code exists — unused, unexpired, attempts remaining — a further request here makes no code, mails nothing and answers the same, so asking again does not end the code that is in the inbox. Inside the app, `POST /api/v1/users/me/deletion/send-code` ends the live code and sends a new one. A code whose email could not be handed over for delivery does not stay live.

#### POST `/api/v1/auth/deletion/confirm`

Step 2: prove the mailbox with the code, and schedule the deletion.

**Auth:** Anonymous | **Rate Limited:** `login` policy

**Request:**

```json
{
  "email": "user@example.com",
  "otpCode": "123456"
}
```

**Response:** 202 Accepted. A code is used once: a second request with the same code gets the refusal below, and the deletion stays as it was scheduled.

**Errors:** `400 AccountDeletion.InvalidOtp` for every refusal alike — an unknown address, no live code, a wrong, expired or used one, one whose five tries are spent, and an account whose wrong codes for the day are reached — so the answer reveals nothing. The server's log names the reason of a refused attempt, with the account.

**The wrong codes of a day (OI-346).** They count against the **account** as at `verify-email`, in a count of the deletion's own. This endpoint stops at `Email:MaxWrongCodesPerDay`. The deletion inside the app, `POST /api/v1/users/me/deletion`, reads the same count and stops at twice that number, so nothing entered here can use up the app's part.

#### POST `/api/v1/auth/deletion/recover`

Cancel a pending deletion during the grace window, for an account that has a password. Success cancels the deletion, restores the account **and signs the person in**.

**Auth:** Anonymous | **Rate Limited:** `login` policy

**Request:**

```json
{
  "email": "user@example.com",
  "password": "SecureP@ssw0rd!",
  "twoFactorCode": "123456"
}
```

`twoFactorCode` is required only for accounts that have two-factor authentication turned on.

**Response (200):** the same body shape as `POST /api/v1/auth/login`.

#### POST `/api/v1/auth/deletion/recover-external`

The same recovery, for an account that has no password because it signs in through Google or Apple.

**Auth:** Anonymous | **Rate Limited:** `login` policy

**Request:**

```json
{
  "provider": "google",
  "idToken": "eyJhbGciOiJSUzI1NiIs...",
  "nonce": "random-nonce-value",
  "twoFactorCode": "123456"
}
```

**Response (200):** the same body shape as `POST /api/v1/auth/login`.

**Every recovery entry: the account keeps its state** (owner decision D-151-1 (b)). A recovery whose proof is right is accepted whatever the account's state: the deletion is cancelled, the account is restored, and its owner is emailed as for every recovery. A deactivated account, one not yet activated, and one an administrator locked keep that state and get no session: **403 `User.DeletionCancelledAccountInactive`**, **`User.DeletionCancelledAccountPending`** or **`User.DeletionCancelledAccountLocked`**, whose sentence says both that the account will not be deleted and why it cannot sign in. Nothing is signed in, no lock is lifted and no sign-in row is written; the page shows the sentence and no longer offers the recovery. A lock raised by wrong passwords is lifted by the password entry, which proved the password, and left in place by the other entries. The same holds at `email-code/recover` and `passkeys/assertion/recover`. An administrator who deactivates an account while its recovery is in flight can still let that recovery mint one session, as a sign-in in flight can: the state is read after the restore and before the session, and renewal refuses the account, so the session lasts one access-token lifetime at most.

**These two recovery endpoints read the caller's address as every other action does.** `GetClientIpAddress()` asks `IClientAddressResolver`: behind the gateway, the client its proof names; reached directly, the connection's address (OI-332). So the audit entry and the location shown for these recoveries are the user's.
*In code:* `GetClientIpAddress()` in `Auth/Auth_API/Common/ApiController.cs`, called by `RecoverAccount` and `RecoverAccountExternal` in `Auth/Auth_API/Modules/Authentication/Controllers/AuthController.cs`.

---

### 5.3 Two-Factor Authentication

**Base route:** `/api/v1/auth/2fa`

Fourteen endpoints. Twelve of them — `setup`, `email-code`, `enable`, `step-up`, `disable`, `status`, `recovery-codes`, `replace`, `replace/confirm`, `email/enable`, `email/confirm` and `email/disable` — manage the feature for somebody who is already signed in, and require a bearer token. The other two, `verify` and `verify/email-code`, are **anonymous**, and the reason is worth stating plainly: they complete a sign-in that has not happened yet, so there is no token to present.

**An account has at most one second factor: an authenticator app, or a code emailed to it.** The app is the default and the stronger one. The emailed code is an opt-in for somebody without an app (the three `email/*` endpoints below); it stops an attacker who holds only the password, but not one who also holds the mailbox — and the mailbox is where a password reset goes. So **no two-factor policy counts it**: a platform administrator under `TwoFactor:EnforceForPlatformAdmins` still needs the app, and `qualifyingMfa` in `GET /api/v1/users/me` says whether the account's factor is one a policy accepts, and `twoFactorRequiredByPolicy` whether a policy keeps the account's app right now — its switch-off and the emailed code in its place are then refused (`TwoFactor.RequiredByPolicy`), and the screens say why instead of offering them. Binding one factor replaces the other; the two are never bound together. A passkey ([5.3b](#53b-passkeys)) is a separate door: it stands beside either, and counts as a qualifying factor by itself while passkeys run. An administrator's reset of another account's factor is in [5.4](#54-users) (`POST /api/v1/users/{id}/two-factor/reset`).

**How a two-factor sign-in works, end to end.** It is two calls, not one.

1. The client calls `POST /api/v1/auth/login` with email and password as usual. Because the account has two-factor turned on, the answer is a **200** with `requiresTwoFactor: true` and a `twoFactorChallengeToken`, and with **no tokens and no user object**. The person is not signed in.
2. The client shows a code box, then calls `POST /api/v1/auth/2fa/verify` with that challenge token and the six-digit code from the authenticator app. This call returns the real login response — tokens, user, and the sign-in cookie.

The first answer also carries `twoFactorMethods`: the factors this sign-in may be finished with, by name (`totp`, `recovery`, `email`), in the order a client offers them. An account whose factor is the emailed code lists `email` and `recovery`, and the server has already emailed the first code: the answer then carries `twoFactorEmailCode` (`expiresAt`, `maskedEmail`, `sendsRemaining`, the shape of `verify/email-code`). The client asks for the code at once, offers `POST /api/v1/auth/2fa/verify/email-code` as the resend, and sends what arrives to `verify` with `"method": "email"`. Without `twoFactorEmailCode` (the send was refused or failed), the client calls `verify/email-code` when the person asks for a code, and shows its refusal. The same holds after a provider sign-in, unless the provider controls the account's own mailbox: then the provider sign-in answers with tokens and no challenge.

A client that treats the first 200 as success will appear to sign people in and then fail on every subsequent request, because it never received a token. Check `requiresTwoFactor` before reading `token`.

#### POST `/api/v1/auth/2fa/setup`

Generate a TOTP secret and QR code URI for 2FA setup.

**Auth:** Authenticated, from a sign-in that proved a first factor: a password account signed in by emailed code alone is answered `403 Auth.ReauthenticationRequired` here and on `2fa/enable` (it proved its mailbox only; an app bound from there would lock the owner's next password sign-in). A passwordless account's code is its first factor.

**Response (200):**

```json
{
  "secret": "JBSWY3DPEHPK3PXP",
  "qrCodeUri": "otpauth://totp/AuthSystem:user%40example.com?secret=JBSWY3DPEHPK3PXP&issuer=AuthSystem&algorithm=SHA1&digits=6&period=30",
  "manualEntryKey": "JBSW Y3DP EHPK 3PXP",
  "emailCodeRequired": true
}
```

**Three fields describe the secret, and the third is the one people forget.** `qrCodeUri` is what you render as a QR code. `manualEntryKey` is the same secret broken into four-character groups separated by spaces, for somebody typing it in by hand on a device that cannot scan — show both, because scanning is not always possible. `secret` is the raw value behind the other two.

**`emailCodeRequired` says whether `enable` will also need a code emailed to the account.** It is `true` while `Email:Enabled` is on: every account that gets a 200 here has no second factor yet, and binding its first one then also takes its mailbox. Show the email step when it is `true` — call `POST /api/v1/auth/2fa/email-code` and send what arrives as `emailCode` to `enable`.

**Note the two details in the URI that are easy to get wrong when hand-building one.** The account label is percent-encoded, so an email address carries `%40` rather than `@`, and the algorithm is stated explicitly as `SHA1` with `digits=6` and `period=30`.

**The name before the colon is the platform name, not a fixed string.** It is read from Platform Settings ([5.21](#521-platform-settings)), which is what an authenticator app displays as the account's provider. If no platform name is set, the system falls back to the host part of `Jwt:Issuer` — `localhost` in development — and only then to the literal `AuthSystem`.
*In code:* `Auth/Auth.Infrastructure/Authentication/TotpService.cs:36-45`; the issuer is resolved in `Auth/Auth.Application/Features/Authentication/SetupTwoFactor/SetupTwoFactorCommandHandler.cs:103-129`.

**Nothing is switched on by this call.** The secret is stored against the account but two-factor stays off until `enable` succeeds. Calling `setup` again on an account that is already enrolled returns **409** and no secret; calling it again mid-enrolment replaces the stored secret in place, which invalidates any QR code already on screen — and keeps the failure count and any lock that wrong codes at `enable` have earned, so starting setup again does not clear them.

**It needs a recent sign-in** (see the note under the endpoint table): an older session gets **403 `Auth.ReauthenticationRequired`** and no secret.
*In code:* the rotation is `TryStorePendingSecretAsync` in `Auth/Auth.Infrastructure/Persistence/TwoFactorStateStore.cs`.

#### POST `/api/v1/auth/2fa/email-code`

Email a fresh six-digit code to the account's confirmed address, for an account turning on its first second factor.

**Auth:** Authenticated, signed in within `TwoFactor:ReauthenticationMaxAgeMinutes` (403 `Auth.ReauthenticationRequired` otherwise) | **Rate Limited:** `two-factor-email-code` policy — `RateLimiting:TwoFactorEmailCodePermitLimit` requests per `RateLimiting:TwoFactorEmailCodeWindowSeconds` per client address (20 per 60 s as shipped)

**Request:** no body.

**Response (200):**

```json
{
  "emailCodeRequired": true,
  "sentTo": "o***r@example.com",
  "expiresAt": "2026-10-03T09:19:00Z"
}
```

**Why it exists.** Without it, somebody holding only a stolen password could bind an authenticator app of their own to an account that has none, and from then on sign in where the owner cannot. The code makes binding a first factor also take the account's mailbox. It is not a second factor and signs nobody in: it lets `enable` bind this one factor, and nothing else.

**When it is needed.** While `Email:Enabled` is true (read per request) — the same answer `setup` gave in `emailCodeRequired`. Otherwise the answer is **200 with `emailCodeRequired: false`** and nothing is sent; `enable` then needs only the authenticator code.

**What it refuses, in this order.** `TwoFactor.SetupRequired` (400) when there is no pending factor — call `setup` first. `User.TwoFactorAlreadyEnabled` (409) when the factor is already on. **409 `TwoFactor.EmailCodeRecipientUnavailable`** when the account has no confirmed address: the code goes to the account's confirmed address. Every account proved its own, except the seeded administrator, whose address the operator sets with `Auth_Setup` and vouches for — its first bind is the first proof that mailbox receives mail. A password sign-in always has one, and so does a Google or Apple sign-in whose verified address is the account's own, which confirms it; one whose address differs from an account's that was never confirmed does not — the security tab then offers to confirm the address first, through `POST /api/v1/Auth/resend-verification-email` and `POST /api/v1/Auth/verify-email` with the user id (which answers 204 and signs nobody in). **403 `TwoFactor.EmailCodeTooManyRequests`** after `Email:MaxOtpRequestsPerWindow` codes in `Email:RateLimitWindowSeconds` for the same account (3 per 60 s as shipped), whichever client address asks. The count is read before the code is written, so requests sent at the same moment can pass it together; the `two-factor-email-code` policy is what bounds such a burst, and only the newest of its codes works. **500 `TwoFactor.EmailCodeSendFailed`** when the email could not be handed over — ask again.

**Each send replaces the code before it**, so only the newest one works. A code lives `Email:OtpExpirationMinutes` (5 in the shipped `appsettings.json`), takes at most five attempts, and is stored only as a keyed hash under a label of its own, so no other code of the account can stand in for it. It is never returned or logged. The email — notification type `two-factor-bind-code`, in the account's language — also names the time, the device and the address the request came from, so an owner who did not ask knows somebody has the password.
*In code:* `Auth/Auth.Application/Features/Authentication/Common/FirstFactorEmailProof.cs`; the table is `Auth/Auth_DB/dbo/Tables/Security/TwoFactorBindCodes.sql`.

#### POST `/api/v1/auth/2fa/enable`

Enable 2FA after verifying a TOTP code.

**Auth:** Authenticated

**Request:**

```json
{
  "code": "123456",
  "emailCode": "654321"
}
```

| Field | Required | Description |
|---|---|---|
| `code` | Yes | The six-digit code from the authenticator app |
| `emailCode` | When `setup` answered `emailCodeRequired: true` | The six-digit code that `POST /api/v1/auth/2fa/email-code` emailed. When sent it must be six digits; it is checked only while required |
| `replacementProofCode` | When the account's factor is the emailed code | A code `POST /api/v1/auth/2fa/email/disable` emailed, or one of the recovery codes — the proof that lets the emailed code go (below) |
| `replacementProofIsRecoveryCode` | No | `true` when `replacementProofCode` is a recovery code. Default `false` |

**Response (200):**

```json
{
  "recoveryCodes": [
    "ABCD-2345",
    "EFGH-6789",
    "JKLM-NPQR",
    "STUV-WXYZ",
    "2345-ABCD",
    "6789-EFGH",
    "NPQR-JKLM",
    "WXYZ-STUV",
    "A2B3-C4D5",
    "E6F7-G8H9"
  ]
}
```

**There are always exactly ten codes, and each is eight characters printed as two groups of four.** The alphabet deliberately leaves out `I`, `O`, `0` and `1`, because those are the characters people mistype when reading a code off a printout.

**A recovery code is accepted with or without its dash, in any letter case** — the server strips dashes and spaces and upper-cases before checking. Send it to `POST /api/v1/auth/2fa/verify` with `useRecoveryCode` set to `true`.

**This is the only time the codes exist in readable form.** Only Argon2id hashes of them are stored, so nobody — including a platform administrator — can show them again. To replace them with a new set, use `POST /api/v1/auth/2fa/recovery-codes` below; `GET /api/v1/auth/2fa/status` says how many are left.
*In code:* `Auth/Auth.Infrastructure/Authentication/TotpService.cs:70-118`; the count is the constant `CodeCount` in `Auth/Auth.Application/Features/Authentication/Common/RecoveryCodeIssuance.cs`, the one place a set is issued (enable, new codes, a new authenticator).

**The code is checked like any second-factor code.** It needs a recent sign-in (403 `Auth.ReauthenticationRequired` otherwise), and one failure is counted on the pending factor before the code is checked, so five wrong codes lock it for 15 minutes (`TwoFactor.LockedOut`). The factor row, its recovery codes, the code's time step and the account flag that sign-in reads are written in one transaction, only while the pending row still holds the secret the code was checked against. Of two enables at once only one writes: the other gets **409 `User.TwoFactorAlreadyEnabled`** — or `TwoFactor.SetupRequired` when another tab replaced the secret meanwhile — and never sees codes, because its codes are not the stored ones. Because the code's step is claimed by the same transaction, the code that switched two-factor on cannot sign in afterwards.
*In code:* `TryEnableAsync` in `Auth/Auth.Infrastructure/Persistence/TwoFactorStateStore.cs`.

**The emailed code is checked after the authenticator code, and spent by the same transaction.** When it is required:

- **No `emailCode` at all** is answered **400 `TwoFactor.EmailCodeRequired`** before anything is counted — such a request can never succeed. Show the email step. This is also what a client built before the step existed receives.
- **A code that is not six digits** is answered **400 `TwoFactor.EmailCodeInvalidFormat`** (pointer `#/emailCode`), before anything is counted.
- **A wrong, expired, replaced or already spent code** is one answer, **400 `TwoFactor.EmailCodeInvalid`**, so a guesser learns nothing from it. The failure on the factor and the attempt on the code both stay counted: five failures lock the factor, and a code takes five attempts at most. Ask for a new code.
- **The right code** is spent as the first write of the transaction that switches two-factor on. Of two enables racing for one code only one spends it; the other gets `TwoFactor.EmailCodeInvalid` (or `User.TwoFactorAlreadyEnabled`, when the winner had already finished).

*In code:* `Auth/Auth.Application/Features/Authentication/EnableTwoFactor/EnableTwoFactorCommandHandler.cs`.

**The session that switched two-factor on counts as two-factor.** The same transaction marks the caller's session — and its SSO sign-in, when the request carries the cookie — as proven by the authenticator code, so the next refresh of a password sign-in carries `amr: ["pwd","otp","mfa"]` (`["otp","mfa"]` after an external provider). A session that is gone by then is not an error: two-factor is on, and the log says the session was not upgraded.

**An account that already has a second factor answers 403 `Auth.ReauthenticationRequired`** when this session did not prove it — before any code is checked — and 409 `User.TwoFactorAlreadyEnabled` when it did. A session that signed in with the password alone counts no attempt and changes nothing; signing in again with the code makes it two-factor.
*In code:* the upgrade is `TryEnableAsync` in `Auth/Auth.Infrastructure/Persistence/TwoFactorStateStore.cs`.

**Over the emailed code, `enable` replaces it with the app, and needs the proof that lets it go.** Without `replacementProofCode` the answer is **400 `TwoFactor.ReplacementProofRequired`**, before anything is counted: call `POST /api/v1/auth/2fa/email/disable` with no body to have a code emailed, then send it here — or send a recovery code with `replacementProofIsRecoveryCode: true`. On this path the app's code is checked without being counted — it proves only the secret the caller has just set up and could read back — so a mistyped app code charges no counter; the proof is counted (an emailed proof on the emailed code's own counter and its challenge, a recovery code on the shared one) and checked last, and both are spent by the one transaction that turns the app on and clears the emailed code. The same transaction replaces the recovery codes with a new set, returned as at any `enable`: the codes issued with the emailed code stop working. Then, as when the emailed code is switched off, every other session is signed out and the owner is emailed once. A mailbox code here also stands for the bind code `emailCode`, so it is asked for once; a recovery code does not, so with a recovery code the bind code is still needed while `emailCodeRequired` is `true`.
*In code:* `TryReplaceEmailCodeWithTotpAsync` in `Auth/Auth.Infrastructure/Persistence/TwoFactorStateStore.cs`.

#### POST `/api/v1/auth/2fa/verify`

Finish a sign-in that stopped for two-factor verification, using the challenge token that `POST /api/v1/auth/login` returned.

**Auth:** Anonymous — the caller has no token yet, which is the whole point of this endpoint | **Rate Limited:** `login` policy

**Request:**

```json
{
  "challengeToken": "opaque-challenge-string",
  "code": "123456",
  "useRecoveryCode": false,
  "deviceId": "optional-device-identifier"
}
```

| Field | Required | Description |
|---|---|---|
| `challengeToken` | Yes | The `twoFactorChallengeToken` from the login response |
| `code` | Yes | The six-digit code from the authenticator app, or one of the recovery codes |
| `useRecoveryCode` | No | Set to `true` when `code` is a recovery code rather than an app code. Default `false`. Read only when `method` is absent |
| `method` | No | The factor `code` is presented as: `totp`, `recovery` or `email` — one of the login response's `twoFactorMethods`. Absent, `useRecoveryCode` decides, as it always has. Any other value is **400 `TwoFactor.MethodInvalid`** |
| `deviceId` | No | A stable client identifier, used only to decide whether a sign-in from an unfamiliar device is worth emailing the owner about. It is never trusted for authorization |

**Response (200):** the full login response — `token`, `user`, `requiresPasswordChange` — with the same shape as `POST /api/v1/auth/login`. This response also sets the identity-provider sign-in cookie. For an account that owes a new password it is the third case of that response instead: a `passwordChangeTicket`, with no session and no cookie.

**Every attempt is counted before its code is checked.** The server first reserves one failure on the account and one attempt on the challenge, each with a single conditional statement, and only then checks the code. Five failures lock the second factor for 15 minutes (`TwoFactor.LockedOut`) however many requests arrive at once; at `Password:ConsecutiveFailureLimit` (100) consecutive failures it accepts no code at all, from the app or a recovery code, until it is reset (`TwoFactor.LockedAdminResetRequired`: the owner resets the password by email, then an administrator resets the factor); and a challenge takes at most five attempts (then `TwoFactor.ChallengeInvalid`). A correct code consumes the challenge and clears the failure count in one transaction. If another request has already used the challenge, or spent the same recovery code, the answer is `TwoFactor.ChallengeInvalid` and nothing is issued. Requests sent one at a time get the same answers as before.
*In code:* `Auth/Auth.Application/Features/Authentication/Common/SecondFactorVerifier.cs` and `Auth/Auth.Infrastructure/Persistence/TwoFactorStateStore.cs`; the email-verification and ownership-transfer codes reserve the same way through `Auth/Auth.Infrastructure/Persistence/SingleUseCodeStatements.cs`.

#### POST `/api/v1/auth/2fa/step-up`

Prove the second factor inside the current session — a code from the authenticator app, or a recovery code — so the session counts as two-factor. It is the step a platform administrator who signed in with the password alone takes while `TwoFactor:EnforceForPlatformAdmins` is on.

**Auth:** Authenticated (console or accounts token) | **Rate Limited:** `login` policy

**Request:**

```json
{
  "code": "123456",
  "useRecoveryCode": false
}
```

| Field | Required | Description |
|---|---|---|
| `code` | Yes | The six-digit code from the authenticator app, or one of the recovery codes |
| `useRecoveryCode` | No | `true` when `code` is a recovery code. Default `false` |

**Response:** 204 No Content. **The token in hand does not change** — refresh (`POST /api/v1/auth/refresh`): the next token carries `amr` with `mfa` (and `otp` when the code came from the authenticator app), and the permissions it had been missing.

**The code is checked like the sign-in's.** One failure is counted before the code is checked (five lock the factor, `TwoFactor.LockedOut`), and the code, the factor's state and the session's record are written in one transaction. The code that signed in a moment ago is refused as `TwoFactor.CodeAlreadyUsed` — wait for the next one. A wrong code is `User.InvalidTwoFactorCode` or `TwoFactor.InvalidRecoveryCode`; an account with no enabled factor is `User.TwoFactorNotEnabled`.

**Answers that need no code:**

- **A session that already proved two factors answers 204** without checking anything — usually another tab stepped up first.
- **403 `Auth.ReauthenticationRequired`** when the token names no session, the session has ended or belongs to someone else, or the session's sign-in does not count as a first factor — it was opened before this version, or it began with an emailed code (the sign-in that confirms an email address). Prove the password and the code in place; a token with no live session can only sign in again.

**What withholds the authority in the first place.** While `TwoFactor:EnforceForPlatformAdmins` is `true` (it ships `false`), a console or accounts token for an account that holds any platform permission carries no `roles` and no `permissions` until its session proves a second factor, and carries `mfa_req` instead; `GET /api/v1/auth/me` echoes it as `mfaRequirement`. Every endpoint that needs a permission then answers **403 `TwoFactor.RequiredByPolicy`** with `WWW-Authenticate: Bearer error="insufficient_user_authentication"`. The value says what to do:

| `mfaRequirement` | Meaning | What the client does |
|---|---|---|
| `none` | Nothing is withheld | Nothing |
| `enroll` | The account has no enabled second factor | Set one up: `setup`, `email-code` when asked, `enable`, then refresh |
| `step_up` | The session signed in with its first factor only | This endpoint, then refresh |
| `reauthenticate` | The session has no first factor this counts: opened before this version, begun with an emailed code, or its record is gone | Prove both factors in place, with nothing signed out |

A value the client does not know is read as `reauthenticate`. Application tokens (the authorization-code flow), `org_perm` claims and accounts without a platform permission are never affected. With the setting off nothing is withheld, and each sign-in or refresh that it *would* strip logs a `PlatformMfa.WouldRequire` warning.
*In code:* `Auth/Auth.Application/Features/Authentication/StepUpTwoFactor/StepUpTwoFactorCommandHandler.cs`; the decision is `Auth/Auth.Application/Features/Authentication/Common/PlatformMfaPolicy.cs`; the 403 is `Auth/Auth_API/Authorization/MfaForbiddenResultHandler.cs`.

#### POST `/api/v1/auth/2fa/disable`

Disable 2FA, confirmed by a code from the authenticator app or by one of the recovery codes.

**Auth:** Authenticated, signed in within `TwoFactor:ReauthenticationMaxAgeMinutes` (403 `Auth.ReauthenticationRequired` otherwise)

**Request:**

```json
{
  "code": "123456",
  "useRecoveryCode": false
}
```

| Field | Required | Description |
|---|---|---|
| `code` | Yes | The six-digit code from the authenticator app, or one of the recovery codes |
| `useRecoveryCode` | No | `true` when `code` is a recovery code — for a person whose phone is gone. Default `false` |

**Response:** 204 No Content

**What else happens.** Every other session and browser of the account is signed out (the caller's own session and SSO cookie are kept), and the owner is emailed that two-factor was switched off (when email sending is on, `Email:Enabled`). The factor row and the account flag that sign-in reads are removed and cleared in one transaction. A failure is counted before the code is checked, as at sign-in. The code the person signed in with a moment ago is refused as `TwoFactor.CodeAlreadyUsed` — wait for the next one; a recovery code spent by a concurrent sign-in answers `TwoFactor.InvalidRecoveryCode`.

**A platform administrator cannot switch it off while `TwoFactor:EnforceForPlatformAdmins` is on:** the answer is **403 `TwoFactor.RequiredByPolicy`**, before any code is checked or counted, and nothing changes. **Nor can one who has no password**, whatever the setting says: **409 `TwoFactor.AppNeededWithoutPassword`**, before any code is checked or counted. Setting a password first lifts it.
*In code:* `Auth/Auth.Application/Features/Authentication/DisableTwoFactor/DisableTwoFactorCommandHandler.cs`; the transaction is `TryDisableAsync` in `Auth/Auth.Infrastructure/Persistence/TwoFactorStateStore.cs`.

#### POST `/api/v1/auth/2fa/verify/email-code`

Email a new code for a pending sign-in, for an account whose second factor is the emailed code. The sign-in emailed the first code itself (`twoFactorEmailCode` in its answer), so this is the resend — or the first send, when that one was refused or failed. A different route from `email-code`, which serves a signed-in account binding its first factor.

**Auth:** Anonymous — the sign-in has not happened yet | **Rate Limited:** `login` policy

**Request:** `{ "challengeToken": "opaque-challenge-string" }` — the `twoFactorChallengeToken` from the login response.

**Response (200):**

```json
{
  "expiresAt": "2026-10-25T09:19:00Z",
  "maskedEmail": "o***r@example.com",
  "sendsRemaining": 2
}
```

**Sent with the challenge; this endpoint is the resend.** The sign-in emails the first code itself when it opens the challenge, and its answer carries `twoFactorEmailCode` (`expiresAt`, `maskedEmail`, `sendsRemaining`); this endpoint sends the next one, or the first when that send was refused or failed (the answer then has no `twoFactorEmailCode`). Every send, the automatic one included, passes the same limits, so a password guesser reaches the owner's inbox no more often than a button press would. Each send replaces the code before it — an older one is refused as **400 `TwoFactor.EmailCodeSuperseded`** — and restarts the sign-in's clock: it expires `TwoFactor:EmailCodeLifetimeMinutes` after the send (5 to 10, 10 as shipped). One sign-in emails at most three codes (`sendsRemaining`); the account at most `Email:MaxOtpRequestsPerWindow` in `Email:RateLimitWindowSeconds` and ten in 24 hours, counting every emailed second-factor code it was sent — then **403 `TwoFactor.EmailCodeTooManyRequests`**: start the sign-in again later, or use a recovery code. The code is never returned or logged.

**After the password or a provider.** A Google or Apple sign-in of an emailed-code account at an address that provider runs itself (`gmail.com`, `googlemail.com`; `icloud.com`, `me.com`, `mac.com`, Apple's private relay) asks for no second step and answers with tokens. At any other address the emailed code follows the provider as it follows the password, and is sent with the challenge. A sign-in that an emailed link opened, or any sign-in while `Email:Enabled` is off, answers **409 `TwoFactor.EmailCodeUnavailable`** and is finished with a recovery code; `twoFactorMethods` then lists `recovery` alone.

**The code is checked at `verify` with `"method": "email"`.** One failure is counted on the emailed code before it is checked — apart from the authenticator app's count: five lock it for 15 minutes (**403 `TwoFactor.LockedOut`**), and at `Password:ConsecutiveFailureLimit` consecutive failures it accepts none until the password is reset (**403 `TwoFactor.EmailCodeLocked`**). A recovery code still works meanwhile, and a completed password reset clears the count. A wrong code is **400 `User.InvalidTwoFactorCode`**. A sign-in finished this way never counts as two-factor: not for `TwoFactor:EnforceForPlatformAdmins`, not for a step-up, and not for the endpoints that need a two-factor session. Nor does one finished with a recovery code issued when the emailed code was bound: those codes stand in for the emailed code, not for an app.
*In code:* `Auth/Auth.Application/Features/Authentication/SendSignInEmailCode/SendSignInEmailCodeCommandHandler.cs`; the code is checked by `EmailCodeProofStrategy` in `Auth/Auth.Application/Features/Authentication/Common/`.

**The next three endpoints bind and remove the emailed code.** Each needs a recent sign-in (above). The owner is emailed once for each change, and the audit log records `twofactor.email-code-enabled` or `twofactor.email-code-disabled`.

#### POST `/api/v1/auth/2fa/email/enable`

Start making the emailed code the account's second factor: a six-digit code goes to the account's confirmed address, and `email/confirm` checks it.

**Auth:** Authenticated, signed in within `TwoFactor:ReauthenticationMaxAgeMinutes` | **Rate Limited:** `two-factor-email-code` policy

**Request:** no body.

**Response (200):** `{ "expiresAt": "…", "maskedEmail": "o***r@example.com", "sendsRemaining": 2 }` — the shape of `verify/email-code`.

**What it refuses, in this order, before any email goes out:**

1. **403 `Auth.ReauthenticationRequired`** — the sign-in is not recent.
2. **409 `TwoFactor.EmailCodeUnavailable`** — `Email:Enabled` is off, read for this request.
3. **409 `TwoFactor.EmailCodeRequiresPassword`** — the account has no password. An account that signs in only through a provider or an emailed link already proves the same mailbox, so the emailed code would add nothing. Set a password first.
4. **409 `TwoFactor.EmailCodeRecipientUnavailable`** — the address is not confirmed.
5. **409 `User.TwoFactorAlreadyEnabled`** — the emailed code is already the factor.
6. **Over an authenticator app** the emailed code replaces it, so two more rules apply: the session must have proved two factors (**403 `Auth.ReauthenticationRequired`** otherwise — or whoever holds the password could swap the owner's app for the mailbox), and a platform administrator under `TwoFactor:EnforceForPlatformAdmins` may not give up the one factor the policy counts (**403 `TwoFactor.RequiredByPolicy`**).

Then the send's own limits: three codes per enrolment, each replacing the one before, and the account caps of `verify/email-code` (**403 `TwoFactor.EmailCodeTooManyRequests`**); **500 `TwoFactor.EmailCodeSendFailed`** when the email could not be handed over. Two requests at the same instant share one enrolment (it is opened in one statement, under one database lock per account), so the second send is a resend on it. The email says what the code is for — turning codes by email on, here; turning them off or replacing them by an app for `email/disable` — and that someone signed in asked for it: it is never worded as a sign-in code.
*In code:* `Auth/Auth.Application/Features/Authentication/EnableEmailCode/EnableEmailCodeCommandHandler.cs`.

#### POST `/api/v1/auth/2fa/email/confirm`

Bind the emailed code with the code `email/enable` sent.

**Auth:** Authenticated, signed in within `TwoFactor:ReauthenticationMaxAgeMinutes` | **Rate Limited:** `login` policy

**Request:** `{ "code": "123456" }` — six digits.

**Response (200):** `{ "recoveryCodes": [ …ten codes… ] }` when the account had none — shown once, as at `enable`. Over an authenticator app the account's recovery codes stay, and the body is `{}`.

**A wrong, replaced or expired code — or none sent — is one answer, 400 `TwoFactor.EmailCodeInvalid`.** Each attempt is counted before the code is checked, and the code takes five at most; then ask `email/enable` for a new one. Before counting, `Email:Enabled` and the factor are read again: an emailed code bound meanwhile is **409 `User.TwoFactorAlreadyEnabled`**, and an app bound since the code was sent brings back the two-factor-session and policy rules of `email/enable`.

**One transaction spends the code and binds the factor**, only while the account's factor row is still the one this request read; over an app the same statement removes the app's secret. Nothing can leave the account with a row that names no factor: the database refuses one (`CK_TwoFactorAuth_HasFactor`). When the emailed code replaced an app, every other session and browser is signed out (this one stays) and the owner is emailed once, about the change as a whole.
*In code:* `Auth/Auth.Application/Features/Authentication/ConfirmEmailCode/ConfirmEmailCodeCommandHandler.cs`; the transaction is `TryBindEmailCodeAsync` in `Auth/Auth.Infrastructure/Persistence/TwoFactorStateStore.cs`.

#### POST `/api/v1/auth/2fa/email/disable`

Switch the emailed code off. It takes two calls when the person proves it with the mailbox, one with a recovery code.

**Auth:** Authenticated, signed in within `TwoFactor:ReauthenticationMaxAgeMinutes` | **Rate Limited:** `two-factor-email-code` policy

**Request:**

| Body | Answer |
|---|---|
| `{}` | **202 Accepted** with `{ "expiresAt", "maskedEmail", "sendsRemaining" }`: a code was emailed. Nothing is switched off yet |
| `{ "code": "123456" }` | **204 No Content**: the emailed code is off |
| `{ "code": "ABCD-2345", "useRecoveryCode": true }` | **204 No Content**, with a recovery code instead of the mailbox |

**The same emailed code serves replacing the factor with an app** — send it to `enable` as `replacementProofCode`.

**What it refuses.** **400 `User.TwoFactorNotEnabled`** when the account's factor is not the emailed code. **400 `TwoFactor.RecoveryEmailCodeRequired`** when no switch-off code is live — none was asked for, or it expired or ran out of attempts. A wrong code against a live one is **400 `User.InvalidTwoFactorCode`** (an older code a newer send replaced, `TwoFactor.EmailCodeSuperseded`), counted on the emailed code first as at sign-in: five lock it for 15 minutes (**403 `TwoFactor.LockedOut`**) while a recovery code still works. **400 `TwoFactor.InvalidRecoveryCode`** for a wrong recovery code, or one a concurrent request spent. With `Email:Enabled` off no code can be emailed (**409 `TwoFactor.EmailCodeUnavailable`**): use a recovery code.

**What else happens.** The factor row and the account flag that sign-in reads go in one transaction with the proof. Every other session and browser is signed out (this one stays), and the owner is emailed — when email sending is on.
*In code:* `Auth/Auth.Application/Features/Authentication/DisableEmailCode/DisableEmailCodeCommandHandler.cs`; the transaction is `TryRemoveEmailCodeAsync`.

**A password reset clears every code waiting for the account** — sign-in, enrolment, removal and account recovery alike — and returns the emailed-code sends those codes had used, so the owner who just proved the mailbox is not locked out of asking for one.

**The next three endpoints change a factor in use, so they need more than a recent sign-in.** `recovery-codes`, `replace` and `replace/confirm` need a sign-in from the last `TwoFactor:ReauthenticationMaxAgeMinutes` (15 by default) **that proved two factors** — the code at sign-in, a step-up since, or a proof in place. Anything else — a password-only session, one opened before sessions recorded how they were proven, an older one — is answered **403 `Auth.ReauthenticationRequired`** before any code is counted: prove both in place, then retry. Each is rate-limited by the `login` policy.

#### GET `/api/v1/auth/2fa/status`

The caller's own two-factor status. Never another account's.

**Auth:** Authenticated

**Response (200):**

```json
{
  "recoveryCodesRemaining": 7
}
```

`recoveryCodesRemaining` is how many unused recovery codes the enabled factor holds — a spent code is removed from the stored set — or `null` when the account has no enabled factor. Whether two-factor is on is still read from `twoFactorEnabled` in `GET /api/v1/users/me`; this endpoint is not a second source for it. The security tab warns at three or fewer, and once after a sign-in that used a recovery code.
*In code:* `Auth/Auth.Application/Features/Authentication/GetTwoFactorStatus/GetTwoFactorStatusQueryHandler.cs`.

#### POST `/api/v1/auth/2fa/recovery-codes`

Replace the recovery codes with a new set. The old codes stop working.

**Auth:** Authenticated, a recent two-factor sign-in (above) | **Rate Limited:** `login` policy

**Request:** the same body as `step-up` — `{ "code": "123456", "useRecoveryCode": false }`, where `code` is a code from the authenticator app or, with `useRecoveryCode: true`, one of the current recovery codes.

**Response (200):** `{ "recoveryCodes": [ …ten codes… ] }` — shown once, like at enable.

**The code is checked like the sign-in's**, one failure counted first. The code (its TOTP step claimed, or the recovery code spent) and the new set are written in one transaction, the set only while the stored one is still the set this request saw — so of two requests at once only one set survives, and only its codes are shown; the other gets `TwoFactor.CodeAlreadyUsed` or `TwoFactor.InvalidRecoveryCode`. The owner is emailed; the audit log records `twofactor.recovery-codes-regenerated`.
*In code:* `Auth/Auth.Application/Features/Authentication/RegenerateRecoveryCodes/RegenerateRecoveryCodesCommandHandler.cs`; the transaction is `TryRegenerateCodesAsync`.

#### POST `/api/v1/auth/2fa/replace`

Start moving the factor to a new authenticator app. The current app keeps working until the new one is confirmed.

**Auth:** Authenticated, a recent two-factor sign-in (above) | **Rate Limited:** `login` policy

**Request:** `{ "code": "123456", "useRecoveryCode": false }` — a code from the **current** app, or a recovery code when the phone is gone.

**Response (200):** the shape of `setup` — `secret`, `qrCodeUri`, `manualEntryKey`, and `emailCodeRequired` always `false` (the emailed code is for a first factor only). The new secret waits beside the current one for ten minutes; a second `replace` replaces it and restarts the clock. Nothing changes for the owner yet, so nothing is emailed.
*In code:* `Auth/Auth.Application/Features/Authentication/BeginAuthenticatorReplacement/BeginAuthenticatorReplacementCommandHandler.cs`.

#### POST `/api/v1/auth/2fa/replace/confirm`

Confirm the new authenticator app with a code it shows.

**Auth:** Authenticated, a recent two-factor sign-in (above) | **Rate Limited:** `login` policy

**Request:** `{ "code": "654321" }` — six digits from the **new** app. A recovery code cannot confirm a new app.

**Response (200):** `{ "recoveryCodes": [ …ten codes… ] }` — a new set, shown once; the old codes stop working with the old app.

**409 `TwoFactor.NoPendingReplacement`** when nothing waits — none started, already confirmed, or older than ten minutes — before anything is counted: call `replace` again (the same answer, after the count, when the recovery codes were renewed meanwhile). Otherwise one failure is counted first and the code is checked against the **waiting** secret. One statement makes the swap, only while the waiting secret is the one the code was checked against and younger than ten minutes by the database's clock, and clears it — so the confirmation happens once — and records the new app's time step, so the confirming code cannot sign in again. The same statement replaces the recovery codes only while they are the set this request read, so a regeneration that committed first keeps the codes it showed. The session is not upgraded: it proved two factors already. Every other session and browser of the account is then signed out (this session and its single sign-on cookie stay): whoever signed in with the old app does not stay signed in. The owner is emailed; the audit log records `twofactor.authenticator-replaced`.
*In code:* `Auth/Auth.Application/Features/Authentication/ConfirmAuthenticatorReplacement/ConfirmAuthenticatorReplacementCommandHandler.cs`; the statement is `TryConfirmReplacementAsync`.

**When everything is lost** — the app and every recovery code — the way back is another administrator's reset ([5.4](#54-users), `POST /api/v1/users/{id}/two-factor/reset`), or, with no other administrator, the owner's emergency script: `dotnet run --project Auth/Auth_Setup -- --reset-two-factor <address>`, which prints one transaction of SQL to run on the database, followed by an application-pool recycle. The deployment guide's Reference §K.4 walks through it.

**While `TwoFactor:EnforceForPlatformAdmins` is on, platform grants wait for a factor.** Assigning a platform role (`POST /api/v1/users/{id}/roles` with no application), granting a platform permission (`POST /api/v1/users/{id}/permissions` with no application), or adding a permission to a platform role one of whose holders has no enabled factor is refused with **409 `TwoFactor.RequiredForPlatformGrant`**: the account sets up two-step verification first. Application and organization grants are never refused. With the setting off nothing is read — except after the API starts and before it has read its database settings once (normally minutes, but as long as the cause lasts): it enforces then, whatever the files say (the deployment guide's §K.2). Creating a user (`POST /api/v1/users`) assigns no role, so a platform role is given only through `POST /api/v1/users/{id}/roles`. *In code:* `Auth/Auth.Application/Common/PlatformGrantFactorGuard.cs`.

### 5.3b Passkeys

**Base route:** `/api/v1/auth/passkeys` · **Status:** built and off. S20 PR A (adding and managing passkeys), PR B (signing in with one) and PR C (the pages: the sign-in button and suggestion, the two-factor page's passkey step, the recovery page's passkey choice, Profile › Security › Passkeys, the console's section and the user page's passkey leg; [The pages](#the-pages-s20-pr-c) below), and OI-280 PR A (the sign-in page's question after the address, [`POST lookup`](#post-apiv1authpasskeyslookup), and the passkey screen), and OI-280 PR B (the offer to add a passkey after a sign-in, a passkey beside the app on the set-up page, the time a sign-in by code counts for, and the passkey screen opening the browser's window by itself). Nothing is reachable until a deployment switches `Passkeys:Enabled` on.

**While `Passkeys:Enabled` is off, every endpoint here answers 404** (the error contract's `Http.NotFound`), before authentication, so a signed-out caller learns nothing more than a signed-in one. The switch and the RP ID: [Passkeys Settings](#passkeys-settings).

**What a passkey is here.** A WebAuthn credential the person's device makes and keeps; the private key never leaves the device. Registration asks for a discoverable credential with user verification (the device checks the person: a fingerprint, a face, a PIN), attestation `none`, ES256 or RS256 only. At most ten live passkeys per account. Each stores the RP ID it was made under, and only those of the RP ID in force are listed, renamed, removed by their owner, or counted.

**A passkey counts as a qualifying second factor while passkeys run.** The inventory every MFA policy starts from (FA2) is the authenticator app, or a live, user-verified passkey of the RP ID in force. **Off means off** (D-150-4): while passkeys do not run (the switch off, or a configuration that cannot run them), no rule demands a passkey or leans on one. Every rule weighs the *usable* factors (`UsableSecondFactors`), which leave the passkey out then: the platform and application policies see none, setting up the authenticator app treats the account as having no factor, the platform-grant guard, the administrators allowed to reset a factor and the readiness count ignore it, and the refusal of a passkey-only administrator (below) pauses. Nothing is revoked, and when passkeys run again every rule applies again. Three readers keep the inventory whatever the switch says: switching the app off while email is off (`TwoFactor.PasskeyNeedsApp`, below), an administrator's reset, and the console's user page. A platform administrator or an application that requires two-step verification asks a passkey-only account for `mfa_req: passkey` (`MfaRequirement.Passkey`, `ApplicationMfaRequirement.Passkey`): only a passkey sign-in proves two factors for it (`assertion/verify`, below). Every account without a passkey gets exactly the answers it got before. `GET /api/v1/users/{id}` reports `qualifyingMfa` from the inventory, and `passkeyCount`.

**The authenticator app beside a usable passkey is a further factor.** `2fa/setup` and `2fa/enable` then need a session that proved two factors (`403 Auth.ReauthenticationRequired` otherwise, whatever `TwoFactor:EnforceForPlatformAdmins` says), and no emailed code is asked: `emailCodeRequired` is `false`, and `2fa/email-code` mints none.

#### POST `/api/v1/auth/passkeys/registration/options`

**Auth:** Authenticated, a recent sign-in that proved a first factor (a password account signed in by emailed code alone gets `403 Auth.ReauthenticationRequired`; a passwordless account's code is its first factor), and **two factors when the account already has a qualifying one** (the app or a passkey), except an ordinary account's second passkey, which takes the proof of its first (below). | **Rate Limited:** `login` policy

**Response (200):** `{ "options": { …PublicKeyCredentialCreationOptions… }, "expiresAt": "…", "emailCodeRequired": false }`, and the `__Host-auth_webauthn` cookie (HttpOnly, Secure, SameSite=Strict, `Path=/`, five minutes) holding a random handle. The challenge stays in the database (`WebAuthnChallenges`), stored by the keyed fingerprint of the handle only. The options exclude the account's live passkeys, and give the account a random 64-byte user handle, set once and kept. `emailCodeRequired` is `true` when the account has no qualifying factor, or adds a passkey for a second device from a session that proved one factor (below), unless the session's last proof was an emailed code, a few minutes ago (below).

**A sign-in by code counts as the emailed code for a few minutes** (OI-280 PR B; owner decisions D-S20-14 and D-S20-21). The code a session signed in with, or gave in place in the window, proved the mailbox when it was accepted. Within `Passkeys:CodeSignInProofMinutes` of that proof (5 by default, 1 to 15, [Passkeys Settings](#passkeys-settings)), a first passkey, or the next one of an ordinary account whose only factor is a passkey (OI-358 B), asks for no second code: `emailCodeRequired` is `false`, `registration/email-code` sends nothing, and the gate logs one Information line that names the user id only. The time is the one the re-authentication window reads: the sign-in while it is recent, and past it the last proof inside the session. A password account that signed in by code is still asked for its password first (the first-factor rule above), and the password it gives in the window while the sign-in is recent keeps the code's time, so the person goes from the window to the device. A session that also carries an authenticator-app code, a recovery code or a passkey never counts its code: a code-first two-step sign-in proved its code when the challenge opened, minutes before the session began, and such an account needs no code while its factor stays. The re-authentication window stays the outer limit. **Never for an account that administers the platform** (REVIEW 160, D-160-1): one that holds any platform permission, read from its platform claims and never from the enforcement switch, is asked for the code every time, because an emailed code never qualifies, so a first passkey would be its only qualifying factor: full platform authority at its next sign-in, and the password door shut to the real administrator. The gate reads the claims only when the exemption would otherwise apply. **A registration raises no session:** attestation `none` signs nothing, so the passkey just added proves nothing until it is used (the set-up page has it used once, in place, [The pages](#the-pages-s20-pr-c)). That use proves that the person's device works; it does not stop a stolen session within that time, since a script that registered a key of its own can answer it too. **The price, accepted by the owner:** a session stolen within that time adds a passkey without the second code. If that session has not yet proved the account's password, the thief must give it first (the first-factor rule above); if it has (a password sign-in whose second step was the emailed code, a registration that set a password, or the password given in the window), or the account has no password, nothing more is asked; an account that administers the platform is outside all of this. The owner is still told (`passkey-registered`), and a password reset, a password change or an administrator's lock still revokes the passkeys added in the 72 hours before it ([below](#passkeys-that-are-revoked-without-their-owner)). The rule is in `Auth/Auth.Application/Features/Passkeys/Common/PasskeyRegistrationGate.cs`, the time in `Auth/Auth.Application/Features/Authentication/Common/ReauthenticationGuard.cs`.

**A passkey for a second device** (OI-358 B; owner decision, 2027-01-02). A passkey on another device proves nothing on this one, so an account whose only factor is a passkey adds another with exactly what its first one asked for: a recent first factor, and the emailed code unless the session proved the mailbox as above. The gate decides it again at the options, at the send and at the bind, and logs one Information line of its own.

| The account | From a session that proved one factor | From a session that proved two |
|---|---|---|
| No qualifying factor, email on | The emailed code | The emailed code |
| A passkey alone, no platform permission, email on | The emailed code (before OI-358 B: refused) | Added, no code |
| A passkey alone, with any platform permission, whatever the enforcement switch says | `403 Auth.ReauthenticationRequired` | Added, no code |
| A passkey alone, email off | `403 Auth.ReauthenticationRequired` | Added, no code |
| The authenticator app, with or without a passkey | `403 Auth.ReauthenticationRequired` | Added, no code |

**The price, accepted by the owner:** whoever stole the mailbox, and the password where there is one, can add a passkey beside the owner's. Before, they reached the same by removing the owner's passkey first, which the owner notices. An account with the app stays out of it because a stolen password would add a door that never asks for the app; one that administers the platform, because the mailbox must not open it; any account while email is off, because nothing proves its mailbox. The audit row, the `passkey-registered` notice, the exclusion of the live passkeys and the limit of ten are the same.

**With `Email:Enabled` off, a passkey is never an account's first factor.** An account with no qualifying factor gets **409 `Passkey.EmailRequired`** here, at `registration/email-code` and again at verify, so email switched off between the two lets nothing through: with no code to send, a passkey bound from a password sign-in alone would be a second door nobody is told of. The way in is the authenticator app first (with email off it binds without a code), then the passkey, from a session that proved both. Removing a passkey is unaffected. **Nor its only factor:** while a live passkey of the RP ID in force is on the account, switching the authenticator app off gets **409 `TwoFactor.PasskeyNeedsApp`**, so remove the passkeys first; replacing the app is unchanged, and the rule holds whatever `Passkeys:Enabled` says. The switch-off and the registration each decide again at the write, one after the other under one database lock per account, so the two at the same moment never leave a passkey as the account's only factor.

**409 `Passkey.LimitReached`** at ten live passkeys.

#### POST `/api/v1/auth/passkeys/registration/email-code`

**Auth:** as `registration/options` | **Rate Limited:** `two-factor-email-code` policy

Emails a code to the account's confirmed address, the same code `2fa/email-code` sends before a first app (X02). It mints only while the account has a live registration challenge (`400 TwoFactor.SetupRequired` otherwise), and answers `{ "emailCodeRequired": false }` without sending when the session's proof is enough without it (two factors beside one the account holds, or a mailbox proved a few minutes ago); with email off and none, **409 `Passkey.EmailRequired`**.

#### POST `/api/v1/auth/passkeys/registration/verify`

**Auth:** as `registration/options` | **Rate Limited:** `login` policy | **Body:** at most 64 KB

**Request:** `{ "credential": { …the browser's PublicKeyCredential, as JSON… }, "name": "Laptop", "emailCode": "123456" }` — `name` optional (blank names it "Passkey"; at most 64 characters, counted as Unicode code points), `emailCode` when `emailCodeRequired` was `true`.

**Response (200):** the passkey: `id`, `name`, `createdAt`, `lastUsedAt`, `isBackupEligible`, `isBackedUp`, `lastCounterRegressionAt`. The cookie is deleted.

The order is the guarantee: no cookie, or **two** cookies (one may have been planted by a sibling host), is refused with nothing spent; then the session rule; then the emailed code (`400 TwoFactor.EmailCodeRequired` without it, `400 TwoFactor.EmailCodeInvalid` when wrong — counted before it is checked); then the challenge is **spent before the response is checked**, so every failure after it costs the challenge; then the WebAuthn check (origin among the first-party origins, the RP ID hash, the challenge, user presence and verification, no cross-origin frame, an offered algorithm). The row is written with the ten-passkey limit in the same statement and only while the session the checks accepted is still live — a password change, a reset or a lock that ended it meanwhile leaves nothing stored and the code unspent (**403 `Auth.ReauthenticationRequired`**) — and the emailed code is spent in the same transaction. A credential whose key is not EC2 or RSA is refused before the WebAuthn library reads it (the library would load its native EdDSA code for one). **400 `Passkey.VerificationFailed`** for every refused response, whatever the reason, the reason going to the log only; **409 `Passkey.LimitReached`**; **400 `Passkey.NameTooLong`**. The owner is told (the two-factor notice, `passkey-registered`), and the audit log records `passkey.registered`.

**The boundary** (OI-280 PR B, D-B4): the gate runs again here, so a time that ran out between the options and the bind answers `400 TwoFactor.EmailCodeRequired` before the challenge is spent. The add dialog keeps the device's answer, emails the code at once, and sends the same answer again with the code while the challenge lives, without asking the device a second time; past the challenge, fresh options.

#### GET `/api/v1/auth/passkeys`

**Auth:** Authenticated | **Rate Limited:** `sign-in-page` policy. **Response (200):** `{ "rpId": "example.com", "userHandle": "…", "passkeys": [ … ] }`: the caller's live passkeys of the RP ID in force, oldest first, in the shape above plus each one's `credentialId` (base64url); the account's `userHandle` (base64url, `null` while it has none) and the `rpId` in force. These three are shown to the signed-in owner only, for the clean-up below, and never logged. The Profile › Security card reads the list on every opening of the tab: no gateway route of its own (the management routes stay on the general one).

#### PATCH `/api/v1/auth/passkeys/{id}`

**Auth:** Authenticated | **Rate Limited:** `sign-in-page` policy | **Request:** `{ "name": "Work laptop" }`. **204**; **404 `Passkey.NotFound`** for an id that is not the caller's own live passkey; **400 `Passkey.NameTooLong`**.

#### DELETE `/api/v1/auth/passkeys/{id}`

**Auth:** Authenticated, a recent sign-in that proved a first factor, and two factors when the account has the authenticator app; no passkey proof is asked. | **Rate Limited:** `login` policy

**204.** Every other session and browser of the account is signed out (this session and its single sign-on cookie stay); the owner is told (`passkey-removed`); the audit log records `passkey.removed`, reason `user`. **404 `Passkey.NotFound`** for an id that is not the caller's own live passkey, with nothing changed. **403 `TwoFactor.RequiredByPolicy`** when it is the last qualifying factor of a platform administrator `TwoFactor:EnforceForPlatformAdmins` binds — decided at the write under one database lock per account, so two removals at once cannot take the last two. A failure to sign the other sessions out is logged, and the removal stands, with its notice and its audit row.

#### POST `/api/v1/auth/passkeys/lookup`

**Auth:** Anonymous; a request that carries an `Origin` must come from one of `IdentityProvider:FirstPartySpaOrigins` (`403 Auth.FirstPartyOriginRequired` otherwise) | **Rate Limited:** `passkey-lookup` policy, 20 per 60 seconds per client address (`RateLimiting:PasskeyLookupPermitLimit`, `RateLimiting:PasskeyLookupWindowSeconds`), and the gateway's matching `passkey-lookup` policy on a route of its own (`passkey-lookup-route`; `GatewayRateLimiting:PasskeyLookupPermitLimit`, `…WindowSeconds`). Both pairs are in the console, and the lower one is what a client meets. Its own bucket at both layers: on the sign-in limit every check would spend one of the twenty sign-in attempts, and on the page budget an answer about an account would be priced as page rendering.

**Request:** `{ "email": "ada@example.com" }`. POST, so the address never sits in a URL or an access log. A malformed address gets the 400 the emailed code's start gives (`Email.Required`, `Email.InvalidFormat`, `Email.TooLong`).

**Response (200):** `{ "passkey": true }` when the account with this address holds a live passkey of the RP ID in force; `{ "passkey": false }` for every other address — unknown, deleted (other than waiting for deletion), without a passkey, with only revoked passkeys or passkeys of another RP ID. The two answers have the same status, the same shape and the same headers: no credential id, user handle, name, count or masked address, and no cookie. The account's state does not change the answer: a locked, deactivated or unconfirmed account, or one waiting for deletion, answers `true` when it holds a passkey, and the sign-in (`assertion/verify`) judges it as it always did.

**One answer for every address without a passkey (D-S20-10).** The sign-in page asks it after the address and **Continue** ([The pages](#the-pages-s20-pr-c)). The price the owner accepted: anyone can learn whether an address holds a passkey here, at this limiter's rate per client address (several addresses multiply it, and more addresses hold one as adoption grows), and a penetration test that follows OWASP will report it. An address without a passkey reads exactly as an unknown one, so nothing is learnt about accounts without a passkey. One statement for every address, known or not (an `EXISTS` over `Users` and `UserPasskeys`, where a deleted account counts only while its deletion request is in its grace period), so an unknown address costs the same one round trip as a known one.

**Nothing is written or logged.** No row, audit line, event, notice or challenge comes of it, and no line names the address: a line per answer would be a record of who holds a passkey. The request pipeline's two generic lines (`Handling PasskeyLookupQuery`, `Completed PasskeyLookupQuery in … ms`) carry neither the address nor the answer, and are the same for both answers. Detecting a flood beyond the limiter is the bot defence's, not this endpoint's.

**Off means off.** It answers 404 while passkeys do not run, like every route here, and the page then stops asking. The branding answer (`GET /api/v1/Platform/branding`) carries `passkeySignInOffered` (`Passkeys:Enabled` on, an RP ID in force, and every origin in `IdentityProvider:FirstPartySpaOrigins` covered by it, at least one listed: the settings part of this route's own check, with no database read), which the page shapes its first screen by at first paint: a hint, cached with the branding, and this route's 404 stays the authority.

#### POST `/api/v1/auth/passkeys/assertion/options`

**Auth:** Anonymous; a request that carries an `Origin` must come from one of `IdentityProvider:FirstPartySpaOrigins` (`403 Auth.FirstPartyOriginRequired` otherwise) | **Rate Limited:** `sign-in-page` policy. The gateway forwards it on a route of its own (`passkey-assertion-options-route`), off the sign-in limit: the sign-in page asks on every load, before anyone chose to sign in.

**Response (200):** `{ "options": { …PublicKeyCredentialRequestOptions… }, "expiresAt": "…" }`, and the `__Host-auth_webauthn` cookie as at registration. The options name no credential (`allowCredentials` is empty: the device offers the passkeys it holds for the RP ID, and its answer says whose), require user verification, and carry a fresh challenge for five minutes. A page that asks again while its challenge has more than a minute left gets the same options and keeps its cookie, so a reload writes nothing.

#### POST `/api/v1/auth/passkeys/assertion/verify`

**Auth:** Anonymous; the first-party `Origin` as above | **Rate Limited:** `login` policy, and the gateway's sign-in limit | **Body:** at most 16 KB

**Request:** `{ "credential": { …the browser's PublicKeyCredential, as JSON… }, "deviceId": "…", "staySignedIn": false }`

**Response (200):** the sign-in response of `POST /auth/login`, from the same builder; the challenge cookie is deleted. The session proved two factors (`amr` `pop`, `user` and `mfa`), never the password, so no second step follows and no lock is lifted.

The order is the guarantee, as at registration. No cookie, or two, is refused with nothing spent. Then the challenge is **spent before the answer is read**, so every failure after it costs the challenge. Then the credential id, looked up byte for byte among the live passkeys of the RP ID in force, and the user handle the answer carries, compared in constant time with the owner's. Then the WebAuthn check: the origin among the first-party origins, the RP ID hash, the challenge, user presence and verification, no cross-origin frame, and the signature over the stored key. Then the signature counter: one that did not grow is refused, unless neither the stored nor the new one counts (both zero), and the passkey records `lastCounterRegressionAt` and stays live (a copied or broken authenticator: its owner or an administrator removes it), logged `passkey.counter-regressed`. Then the record, conditional on the counter it was read with and on the passkey still being live: two answers checked against the same stored counter cannot both pass, and a removal or a reset that got there first refuses (the single-use challenge already stops one answer presented twice). Once the session is written, the passkey is read again: one revoked in between (a removal, an administrator's reset or lock, a password change or reset) ends the session just issued, with `Passkey.VerificationFailed`, and each of those revocations ends the account's sessions again after its passkeys, so whichever lands second sees the other. **400 `Passkey.VerificationFailed`** answers every refused answer, whatever the reason: the reason goes to the log only (`passkey.verification-failed`), and no sign-in row is written. A stored key the server cannot read is its own fault: 500 `Http.Unexpected`.

**Then the account.** A deleted account is no sign-in: one waiting for deletion gets **403 `User.AccountPendingDeletion`** with the end of its grace period, as the password sign-in answers it, and any other gets `Passkey.VerificationFailed`. An inactive or pending account gets its own code, and **an administrator's lock refuses** with the password sign-in's answer. **A lock raised by wrong passwords, timed or hard, admits the passkey and lifts nothing**: the status, the failure count and the expiry stay as they were, logged `passkey.admitted-while-locked` with the lock's kind. A stranger who knows the address can push an account to the hard lock with wrong passwords; refusing the passkey would let them lock the owner out of the one way in that a look-alike site cannot relay. The audit log records the sign-in (`user.login`), and its details carry `methods` and `amr`, as for every sign-in.

#### POST `/api/v1/auth/passkeys/assertion/recover`

**Auth, Rate Limited, Body:** as `assertion/verify` | **Request:** `{ "credential": { … }, "deviceId": "…" }`

The passkey entry of the grace-period recovery (`POST /auth/deletion/recover` is the password's). The passkey's own steps of `assertion/verify` (the cookie, the challenge, the credential, the user handle, the WebAuthn check, the counter and its record), then, for an account waiting for deletion only, the shared recovery: the request is cancelled, the account restored, the cancellation published as for every recovery, and a session issued that asks no second step (the passkey proved two factors) and lifts no lock. A lock raised by wrong passwords admits the passkey, as at the sign-in. A deactivated, not yet activated or administrator-locked account has its deletion cancelled and gets no session (`403 User.DeletionCancelledAccount*`, above at `deletion/recover`). A passkey revoked while the session was written ends that session, and the deletion stays cancelled. An account that is not waiting for deletion gets `User.InvalidCredentials`, the answer the password entry gives. The page sends it only when the person chose to recover the account: a plain passkey sign-in never cancels a deletion.

#### An administrator whose only usable factor is a passkey

**It signs in with the passkey alone** (D-S20-4). Every other sign-in refuses it after its own proof and before any second step or session, with **403 `Auth.PasskeyRequired`**: the password, an external provider, a code emailed for sign-in, the sign-in after a verified address, the second step of a sign-in opened earlier, the password, provider and emailed-code entries of the recovery, and the request for the recovery's emailed code. Each refusal is logged `passkey.required` with its door. «Administrator» means holding any platform permission, read from the platform claims, never from `TwoFactor:EnforceForPlatformAdmins`. A refusal opens nothing: no challenge, no email, no sign-in row, no session, and no lock is lifted. A door that spends its own proof before deciding keeps it spent (the emailed sign-in code, the second step's code), so it cannot be presented again. One exception, by the provider sign-in's own order: it links a provider identity whose verified address matches the account before it judges the lock and asks the refusal, so a refused provider sign-in can leave that new link. The link signs nothing in while passkeys run; while they do not, the provider opens the account as any such link does.

**Its platform authority rides only on a passkey session, whatever the switch says.** A session it opened another way, before it became passkey-only or while passkeys did not run, keeps its organization claims and loses its platform permissions at its next token refresh — one that proved the password and the authenticator app included, such as the session that switched the app off (`mfa_req: passkey`, logged `PlatformMfa.Withheld`), with `TwoFactor:EnforceForPlatformAdmins` on or off. Every account that also has the authenticator app, and every account without platform permission, is decided as before.

**To remove its password it adds the authenticator app first** (D-S20-5): `POST /api/v1/auth/remove-password` answers **409 `User.PasswordRemovalRequiresAuthenticatorApp`**, whether passkeys run or not, since the rule that keeps a second proof the mailbox cannot give reads the app alone.

**While passkeys do not run, all of this pauses**: the passkey is no usable factor, so such an account signs in as it did before passkeys, and under `TwoFactor:EnforceForPlatformAdmins` it is asked to set up the authenticator app.

#### Passkeys that are revoked without their owner

| When | Which | Reason recorded |
|---|---|---|
| A password reset by email, a password change, an administrator's lock | The passkeys registered in the 72 hours before it, of any RP ID (one an attacker added with the stolen password goes), right after the change is written and the sessions ended, whatever the client does. The owner is emailed for each: which passkey, and why. The password-changed email — the password-created email for a first password set by the reset link — lists the passkeys still live, with when each was added and last used; a revocation that failed leaves the recent ones listed too, and logs `passkey.revocation-failed` | `password-reset`, `password-change`, `admin-lock` |
| An administrator's two-factor reset (`POST /api/v1/users/{id}/two-factor/reset`) | Every live passkey, in the reset's own transaction. An account whose only factor is a passkey can be reset | `peer-reset` |
| The owner's break-glass script (`Auth_Setup --reset-two-factor`) | Every live passkey, in the same transaction, one audit row each | `break-glass` |
| A move to another domain (`Auth_Setup --retire-passkey-rp-id`) | Every live passkey of the old RP ID, one audit row each | `rp-id-move` |

Each revocation of the first two rows is published as an event, so it gets an audit row. The owner is emailed for their own removal, and for each passkey of the first row in words of its reason: which passkey and when it was added, why (it was added in the 72 hours before, and a passkey that new may be someone else's), and what to do — add it again once signed in, or once the lock is lifted; if it was not theirs, review the security settings or contact the administrator. An administrator's two-factor reset sends its own notice, and none per passkey. A passkey is never deleted while its account lives: revoked rows stay, with when, why and by whom. The account's permanent deletion purges them.

*In code:* `Auth/Auth_API/Modules/Authentication/Controllers/PasskeysController.cs`; the slices are under `Auth/Auth.Application/Features/Passkeys/` (the sign-in's own steps in `Common/PasskeyAssertionCeremony.cs`, the lock in `Common/PasskeyLockAdmission.cs`, the usable factors in `Common/UsableSecondFactors.cs`), the recovery entry under `Auth/Auth.Application/Features/AccountDeletion/RecoverAccountWithPasskey/`, and the refusal at the other doors in `Auth/Auth.Application/Features/Authentication/Common/PasskeyOnlyAdministratorRule.cs`; the WebAuthn library (Fido2, MIT) is used only in `Auth/Auth.Infrastructure/Authentication/Passkeys/Fido2WebAuthnVerifier.cs`, which maps the library's rejections to `Passkey.VerificationFailed` and lets anything else answer 500 `Http.Unexpected`; the FA2 statements are in `Auth/Auth.Infrastructure/Persistence/TwoFactorStateStore.cs`; the tables are `Auth/Auth_DB/dbo/Tables/Security/UserPasskeys.sql` and `WebAuthnChallenges.sql`, and `Users.WebAuthnUserHandle`.

#### The pages (S20 PR C)

Every page below renders **exactly as before while passkeys do not run**: it asks `POST assertion/options` (or reads the list), and a 404 shows nothing. The sign-in page asks `POST lookup` only while the branding's `passkeySignInOffered` is true and the options did not answer 404. A browser without `PublicKeyCredential` asks nothing at all.

| Where | What it offers |
|---|---|
| The sign-in page, both apps (one component) | OI-280: **no passkey button for every visitor** (D-S20-11). The address first, and **Continue** (**Continue with email** in code mode) asks [`POST lookup`](#post-apiv1authpasskeyslookup); a row of the account list asks the same. **What follows is `startingWay`'s to say** (OI-358, `packages/auth/src/sign-in-method.ts`), the first of these that can run now: the way the person chose for that address on this visit; the passkey or the method the server asked for; the newest way that worked in this browser for that account, kept with it in the list (`ways` in `auth.signIn.accounts`, written when a sign-in ends); the deployment's. An account listed before its ways were kept starts as it did, until its next sign-in. An account that holds a passkey and starts with another way has **Sign in with a passkey** under the main button of its password step or code screen: one press opens the window over that step, and closing it keeps what was typed and the code sent, and gives the button its focus back. Where that step's code could not be sent, such an account gets the passkey screen. Where the passkey is the way: **the passkey screen** — the address read-only with **Use a different email address**, the passkey button first and focused, and the browser's window opening by itself once per arrival, as soon as the options are in hand (OI-280 PR B, T-B14: never after a cancel, once **Try another way** is open, while the note that the browser withheld the sign-in cookie shows, or when passkeys are gone; a browser that grants the window only to a click answers as a cancel, and the button starts it inside its click), and **Try another way**, which opens in place the same list for every account, and gives its place to that list by itself once a window ended without a sign-in or the options could not be had (OI-358; the focus returns to the passkey button): the emailed code where it is offered, the password, and the enabled external providers; under `mfa_passkey` the list holds **I lost my passkey** alone, which drops the request in place and leaves the list for everyone, the focus on its first way. A provider in the list that answers `Auth.PasskeyRequired` leaves the API's sentence above the button, which takes the focus. The other ways say nothing: the code, sent only after the lookup's answer (at most 3 seconds); or the password step, the address read-only and still the password's `username` field, whose link to the code sends the code for that address without asking about it again. Nothing about the answer is kept. The passkeys stay in the address field's suggestions where the browser offers them (`autocomplete="username webauthn"`). The passkey button comes first, above the address, after a door answered `Auth.PasskeyRequired` (on this page, or on the second step, the address's confirmation or the sign-up, which pass `method: "passkey"` in the router's state), under `mfa_passkey`, and after the "sign in again" dialog of a passkey account; **Continue** under it asks as for everyone. A passkey of another account signs that account in. While passkeys do not run, the page is as before: in password mode the address and the password on one screen, and in code mode the code sent with no other request |
| After a sign-in, both apps (OI-280 PR B) | **The offer to add a passkey** (`/passkey/offer`), after every sign-in but the account's first (OI-357), between a sign-in that did not use a passkey and where it goes: before an application's request resumes, before the console, the landing or an invitation's application. The completion rule opens it while the branding's `passkeySignInOffered` is true and no passkey request on that page answered 404, in a browser with WebAuthn, and without **Don't ask again on this device**. The page then shows a spinner until it knows the rest, and goes on at once when any of it is false: this device can make a passkey of its own (`isUserVerifyingPlatformAuthenticatorAvailable`; a computer without one is not sent to a phone's QR code), and the account, read afresh (`GET /Users/me`), either holds none and may add one (`passkeyCount` 0, and email on or a qualifying factor), or holds one, is kept by this browser with no passkey among the ways it came in by, and can add another without it (OI-358 B: not an administrator without the app, not with email off, and under the limit of ten). A holder this browser does not keep (a Google or Apple sign-in, or storage blocked) is not offered one: nothing there could ever say that its passkey is already here, so the offer would come back at every sign-in. It never opens after a passkey sign-in or a completion that ends no sign-in, never before a forced password change or a set-up page, which come first, and never after a set-up page. **Add a passkey** runs the profile's addition, so the window and the code come as the gate asks; **Not now** stores nothing, and the next sign-in asks again; **Don't ask again on this device** stores one browser-wide flag (`auth.passkeyOffer.off` in `localStorage`; on a shared browser it stops the offer for every account there). Every way out is the completion rule with the sign-in's own proof, so the sign-in marker (OI-275) is the one the sign-in would have written. The page decides within about 3 seconds, or goes on as after a failed read. Above **Add a passkey**, an account that administers the platform and has no authenticator app is told, in one sentence, that its password and emailed codes stop signing it in once it holds a passkey (D-160-2); the set-up page says the same. Before an application's two-step requirement, a registration raises no session, so the resume comes back to the sign-in page, whose passkey button goes on, with no second offer (D-160-3) |
| My applications, both apps (OI-357) | **A card under the applications** that suggests a first passkey in the offer's own words, from the account's first sign-in on. Its conditions are the offer's for an account that holds none: passkeys run here, this browser was not told **Don't ask again on this device**, this device can make one, and the account holds none and may add one. An account that holds one gets the offer alone, never the card. While any of it is unknown or failed there is no card. **Add a passkey** runs the profile's addition in place; the other button stores the offer's own flag, so neither comes back in that browser |
| The two-factor page, platform mode | A **passkey** step for `mfa_req: passkey`: the button, and the way out for a lost passkey (another administrator's reset). The sign-in it makes replaces the session and leaves through the completion rule. For `enroll`, while passkeys run here and email is on, **Add a passkey** beside the authenticator app (OI-280 PR B): added through the profile's addition, then used once in place (`POST auth/reauthentication/passkey`), since a registration raises no session; the page then refreshes the session and completes |
| The two-factor page, application mode | For an account whose qualifying factor is a passkey (`qualifyingMfa` true, `totpEnabled` not), the sentence names the passkey instead of the authenticator app. The account's own read of `qualifyingMfa` says what it can use: while passkeys are off a passkey does not count there, so the page offers the set-up the server accepts. The console's page of another account says what the account holds. The set-up step offers **Add a passkey** beside the app under the same conditions as the platform mode (OI-280 PR B); the passkey added is used once in place, then the request resumes once, and a cancelled touch keeps the passkey and the step |
| The recovery page | **Cancel the deletion with your passkey**, with the sign-in's options, then `assertion/recover` |
| Profile › Security, both apps | **Passkeys**, first in the two-step section: the list (name, synced, added, last used, the counter's way out), add, rename, remove |
| The console | Platform settings › System settings › Passkeys; the user page's two-factor line names the passkeys (`Passkeys (n)`) beside the server's standing, only where the account has one |

**The client rules.** Each has a test that fails when it is broken.

| Rule | What it says |
|---|---|
| T-C1, one loader | `@simplewebauthn/browser` (MIT) is imported by `packages/auth/src/passkey/webauthn.ts` alone, by dynamic import, after `PublicKeyCredential` was seen and the options answered 200. The profile card goes through the loader. A first chunk never carries it (`login-payload.spec.ts`); a source scan fails on any other import (`webauthn-import.test.ts`) |
| T-C2, the click | The options and the helper are in hand before the click: the button stays away (before the first answer) or disabled (while fresh options come) until both are there. The click calls `startAuthentication`, and the add dialog's confirm `startRegistration`, before awaiting anything: a browser grants the ceremony to the click alone. The passkey screen's button too, with the options fetched when the page loaded. That screen also opens the window by itself once per arrival (OI-280 PR B, T-B14, which reverses D8): a browser that grants the window only to a click answers `NotAllowedError`, read as a cancel, and the focused button starts it again inside its click. **Stay signed in** is read when the window opens |
| T-C3, the timing | The options are renewed a minute before they expire (bounded to between 30 seconds and 4 minutes, whatever the device's clock), and after every answer was checked, since the check spends the challenge; each renewal restarts the suggestion; leaving the page aborts everything |
| T-C4, the 404 | Only `assertion/options` answering 404 hides the control. A 404 from any other passkey call is said as an error. A cancelled ceremony (`NotAllowedError`, `AbortError`) says nothing. Until something says passkeys run here (the options answered 200, the `mfa_req: passkey` step, `mfa_passkey`, the T-C7 hint, or a door that answered `Auth.PasskeyRequired`), a failure shows nothing and is asked again by itself, so a deployment without passkeys never shows a passkey control while its API cannot be reached. After that, a 5xx says so and offers to try again, and asks again by itself a minute later; a 429 says how long `Retry-After` asked to wait, and asks again only after it |
| T-C5, the suggestion | Feature-detected (`browserSupportsWebAuthnAutofill`); where unsupported, the button alone |
| T-C6, no proof | A passkey sign-in passes no proof to the completion rule; it says it was a passkey, which the rule keeps with the account as its newest way in this browser (OI-358). The browser-wide `auth.signIn.lastMethod` is written by nothing any more |
| T-C7, no loop at re-authentication | A change that asks for a fresh two-factor session of an account whose qualifying factor is a passkey (the authenticator app's set-up; another passkey, when the account administers the platform or email is off, OI-358 B) opens the window that asks for the passkey alone, and says the password or the code will not do. Its way out, signing in again, writes `passkey` in the full-proof slot (`auth.signIn.fullProof`, `sessionStorage`): the sign-in page then offers the passkey first. A code sign-in from there still proves the password too |
| T-C8, the anonymous routes | `assertion/options`, `assertion/verify`, `assertion/recover` and `lookup` are exact entries of `ANONYMOUS_PATHS`: no bearer is sent, and their 401 neither refreshes nor signs out |
| The lookup's answers (OI-280) | `packages/auth/src/passkey-lookup.ts`: `passkey`, `none`, `off` (the route's 404 only: the page stops asking for the rest of its life) and `unknown` (any other failure, or no answer within 3 seconds, after which the request is given up): no toast follows any of them. `none` and `off` overrule a passkey that worked here; `unknown` does not |

**Where the doors ask for the passkey.** One reader decides it (`passkeyRequiredNotice`, `packages/auth/src/passkey/passkey-required.tsx`), and a source scan fails for a sign-in or recovery caller that does not ask it. The sign-in page keeps the API's sentence above its passkey button, which takes the focus, for the password, the emailed code and the provider buttons under the form; the recovery page keeps it above its passkey choice; the second step and the page after a verified address keep it with a link back to the sign-in page. Never a toast. Accepting an invitation is exempt: it signs in an account registered a moment before.

**Telling the browser which passkeys stay.** After every fresh read of the list (the tab opening, an addition, a removal; never from the cache), the card calls `PublicKeyCredential.signalAllAcceptedCredentials` with the RP ID, the user handle and the live ids, so a password manager that supports it can drop the passkeys the account no longer accepts. Not with a null user handle, not where the browser lacks the call, and **not on Apple devices** (iPhone, iPad, Mac; the client hints' platform when present, else the user agent): a platform bug in one vendor's password manager can delete another account's passkey for the same site on this call, and for an account whose only second factor is a passkey that is a lock-out. Its devices are told nothing until the bug is verified fixed, and the removal's text asks the person to delete the passkey from the device too. Its failures are silent.

**When a passkey cannot be used: the ways out.**

| What the person meets | Why | What they see | The way out |
|---|---|---|---|
| A lost passkey | The device is gone | It is not offered, or it is refused | The password (with the authenticator app where bound) or a linked external provider; then remove it in Profile › Security (a recent password or code is enough for that), or add another. Under `mfa_passkey` a sign-in there would resume the application's request and end at its error page, so the sentence has a link, **I lost my passkey**, that drops the request first and lands on Profile › Security; on the passkey screen, **Try another way** holds that link alone |
| An administrator held to a passkey whose only factor is lost | The device is gone | `mfa_req: passkey`, and a sentence naming the way out | Another administrator's two-factor reset, or the owner's emergency script; both revoke the passkeys, then set up a factor |
| Binding the authenticator app is refused | A passkey account in a session that did not prove two factors | `Auth.ReauthenticationRequired`, and the window that asks for the passkey | Prove it with the passkey, in place. Lost: an account no policy binds removes it first; a bound administrator asks for a reset |
| A passkey of another RP ID | The deployment moved its domain | The old passkeys are not listed | The password or a linked provider, then a new passkey |
| An administrator's lock | An administrator locked the account | `User.AccountLocked` or `User.AccountLockedUntil` | An administrator unlocks it |
| A lock raised by wrong passwords, timed or hard | Failed passwords | The passkey is admitted and lifts nothing (`passkey.admitted-while-locked`); the password and the provider stay refused under the hard lock | The passkey itself; for the other doors, the reset link, or the familiar source |
| A counter that went back | A copied or broken authenticator | `Passkey.VerificationFailed`, and the row says it can mean a copy | Remove it and add another; an administrator held to it asks for a reset |
| Passkeys switched off, an administrator whose only factor is a passkey | `Passkeys:Enabled` off, or a configuration that cannot run them | The account signs in as before passkeys, and is asked to set up the app where a policy binds it | Switch them on again, or a reset |
| An account waiting for deletion | A deletion request | `User.AccountPendingDeletion` at the passkey sign-in | The recovery page and its passkey choice |
| A spent or expired challenge | Another tab, or a long pause | `Passkey.VerificationFailed` once | The page renews the options after every answer and a minute before they expire; try again |
| A registration ended by a sign-in page in the same browser | Both share the one challenge cookie | `Passkey.VerificationFailed` in the add dialog | **Start again** in the dialog, which asks for fresh options |
| The emailed code before a passkey (a first one, or an ordinary account's next one, OI-358 B) does not arrive, or expires | Mail delay, the code's own lifetime | The add dialog waits for the code, with a resend after a minute | A new code within the send limits, or fix the mail delivery. While email is off, a first passkey is not offered: the card says to add the authenticator app first (`Passkey.EmailRequired` is the server's fallback) |
| The time a sign-in by code counts for runs out between the options and the bind | `Passkeys:CodeSignInProofMinutes` passed while the dialog was open | The add dialog asks for the code it has just emailed | Type the code: the same device answer goes again with it, with no second touch; past the challenge, fresh options (OI-280 PR B, T-B5) |

*In code (the pages):* `Auth_UI/packages/auth/src/passkey/` (the loader, `use-passkey-sign-in.ts`, the button, the messages, the door reader, the signal, the addition every page shares in `add-passkey.tsx` and `add-passkey-dialog.tsx`, and the offer's flags in `passkey-offer.ts`), `Auth_UI/packages/auth/src/passkey-lookup.ts`, `Auth_UI/packages/auth/src/login-completion.ts`, `Auth_UI/packages/auth/src/pages/login.tsx`, `pages/two-factor-required.tsx`, `pages/passkey-offer.tsx`, `Auth_UI/apps/accounts/src/pages/account-recovery.tsx`, `Auth_UI/packages/account/src/pages/profile/passkeys-card.tsx` and `passkey-list.ts`, `Auth_UI/apps/console/src/pages/system-settings/lib/sections.ts`, and the user page's `twoFactorSummary` in `Auth_UI/apps/console/src/pages/users/user-detail-page.tsx`.

---

### 5.4 Users

**Base route:** `/api/v1/users`

Thirty-four endpoints, and they fall into two groups that are easy to confuse.

**The `/{id}` endpoints are administrative**: they act on somebody else's account and each one needs a permission code. **The `/me` endpoints are self-service**: they act on the caller's own account and need only a valid token, no permission at all. That is deliberate — a person must be able to change their own display name without an administrator granting them `users:update`.

#### The account rules: who may act on whose account

**Every administrative action on an account follows three rules on top of its permission code**, and so does a person's request to delete their own account. The permission code says who may use the endpoint at all; the rules say on which accounts. They are decided in one place, and the same place tells the console which controls to show.

| Rule | What it refuses | Code (403) |
|---|---|---|
| **1. Never the system account** | Any action whose target is the internal system account (`00000000-0000-0000-0000-000000000001`), which authors the seed data and stands in for purged actors | `User.CannotDeleteSystemUser` on the two deletes and the self-deletion; `User.CannotModifySystemUser` on every other action |
| **2. Only an administrator who covers the account** | An action on **another** account that holds a platform permission the caller does not hold. Both sides are read live, with the wildcard matching every permission check uses — the comparison the two-factor reset makes | `User.AuthorityNotCovered` |
| **3. Never leave the platform without a full administrator** | An action that would leave no account that can sign in and holds the platform wildcard `*` | `Role.CannotRemoveLastAdmin` on a role removal; `User.LastFullAdministrator` on every other action |

**The actions they cover:** `PUT /{id}`, `PUT /{id}/account-type`, `PUT` and `DELETE /{id}/profile-image`, `DELETE /{id}`, `DELETE /{id}/permanent`, `DELETE /{id}/roles/{roleId}`, `DELETE /{id}/permissions/{permissionId}`, `POST /{id}/lock`, `/unlock`, `/activate` and `/deactivate`, and the account's own deletion (`POST /me/deletion`, and the public `POST /api/v1/auth/deletion/confirm`, which shares its pipeline). Rule 2 never refuses an action on one's own account. Moving an account out of the team has [a condition of its own](#put-apiv1usersidaccount-type). Unlocking and activating are covered too: re-enabling an account that someone stronger disabled is the same overreach as disabling it.

**What rule 2 means in practice.** A user manager (the seeded `user-manager` role) acts on every account below its authority — every application user and every organization owner included, whose grants are not platform permissions — but gives and takes no role and no permission, and touches no account holding a permission it lacks, such as `*`. The rules only ever refuse; the grant paths (`POST /{id}/roles`, `POST /{id}/permissions`) keep their own no-amplification rule, below.

**Nobody gives what they do not hold, nor for longer than they hold it.** Every path that gives a role or a permission of the platform or of an application, or an API key, asks both of the caller's live permissions (inside an application, `applications:update` among them): what is not covered is 403 `Permission.CannotGrantHigher`, and what would outlast the caller's own authority is **403 `Permission.CannotGrantBeyondOwnEnd`**, whose text names the last day it can be given to. The same moment is allowed. A permission held in two ways reaches as far as the later of them; several permissions given together, as far as the one that ends first. What has no end of its own takes an authority that has none: a permission added to a role, a role an application gives by default, an invitation's application role. The membership role of an organization is outside this rule: whoever holds `org:members:manage` in the organization gives one, and only of the assignable membership roles. A request for many people is asked once, for all of them. Nothing already given is touched when an authority ends.

**What rule 3 counts.** A *full administrator* is an account that holds `*` through a platform-scoped role or a direct platform grant, and that can sign in now: not deleted or waiting for deletion, not inactive or pending, not under an administrator's lock, and with its email address confirmed. Two more conditions are stricter than signing in, on purpose: the account has a password or a linked external sign-in, and its `*` has no end date. An account with neither credential, such as a seeded one nobody has set up, cannot be the one who remains; and a `*` that ends at a date, even one still ahead, leaves the platform without a full administrator when it ends. A linked sign-in counts even if its provider has been turned off, and a password counts even if it can no longer be verified: both recover through the forgotten-password link. An automatic lock — the timed and hard locks that wrong passwords raise — does not stop an account counting: its owner still signs in from a known device or renews the session, and a password reset lifts it. Counting it out would let anyone who knows an administrator's address stop that administrator, by typing wrong passwords, from acting on the other one. An account that does not count cannot be the last: acting on a deleted, inactive, administrator-locked or unconfirmed holder of `*`, one with no way to authenticate, or one that holds `*` only until a date, is never refused by rule 3. Only the actions that can take a full administrator away are subject — a lock, a deactivation, a delete or permanent delete, the account's own deletion, and the removal of a platform `*` role or a direct platform `*` — and only when the account holds `*`. Removing `*` from a platform role is subject too, since it takes `*` from every holder of the role at once (`DELETE /api/v1/roles/{id}/permissions/{permissionId}`). The count is the one *after* the action: removing one of two `*` roles from an account that keeps the other is allowed.

**Two removals at once cannot both pass.** Each of these writes decides rules 1 and 2 first, then takes one database lock (`sp_getapplock` on `Auth.FullAdministrators`, held by the transaction), reads who holds `*` under it, decides rule 3, writes, and commits. Two administrators stripping or deactivating each other at the same moment are therefore decided one after the other, and the second sees what the first left. A lock not granted within 15 seconds is a 503 with `Retry-After` (`Http.Unavailable`), never a decision taken without it: the lock comes before any write, so the request can be sent again. A deadlock met by any write stays a 500. The permanent delete takes no lock: it only reaches a soft-deleted account, which cannot sign in and was never counted.

**Handing over the last `*`** is two steps: give `*` to a second account first, then act on the first.

**A refusal changes nothing and publishes nothing.** It writes one warning to the log naming the rule and the action; that line is its record, and no audit row is written for it.

**The reads tell the caller what it may do, by the same rules:**
- `GET /{id}`, each row of `GET /`, and `GET /me` carry `allowedActions`: `update`, `profileImage`, `leaveTeam`, `lock`, `unlock`, `activate`, `deactivate`, `delete`, `permanentDelete` and `resetTwoFactor`, each true or false for the caller. `resetTwoFactor` follows the reset's own rules (below): never the caller's own account or the system account, and only an account whose platform permissions the caller covers; the last-full-administrator rule never applies to it, since a reset takes no grant away. `GET /me` adds `requestDeletion`, false for the only full administrator. `leaveTeam` is the move to the people who use the applications, false while the account holds a permission on the platform. Whether an action fits the account's state (locking a locked account) is not part of it.
- Each item of `GET /{id}/roles` and `GET /{id}/permissions` carries `canRemove`.
- The list computes them for the whole page from three reads, whatever the page size.
- **A field that is absent means allowed.** Every other response that carries a `UserDto` leaves them out, and so does an API older than these fields, so a client treats a missing answer as "allowed" and the API still refuses.

#### What an administrator proves first, what is recorded, and who is told

**Some acts need a recent proof of who is asking**, on top of the permission and the account rules: a session left open, or stolen, must not be enough for them. The caller signed in, or [proved themself in place](#proving-the-person-in-place--4-endpoints), within `TwoFactor:ReauthenticationMaxAgeMinutes` (15 by default); otherwise the answer is **403 `Auth.ReauthenticationRequired`**, nothing has been done, and the same request can be sent again after the proof. The proof is the one a sign-in of that account asks for: nobody is asked for a second factor they do not have.

| Act | When the proof is asked |
|---|---|
| `DELETE /users/{id}`, `DELETE /users/{id}/permanent` | First, before the account is read |
| `POST /users/{id}/roles`, `POST /users/{id}/permissions`, `POST /roles/{id}/permissions` | Last, after the rules that say whether the caller may give it, and only when the grant reaches the platform and carries a permission. A role or a permission inside an application asks for nothing |
| `POST /roles/{id}/users`, `POST /permissions/{id}/users` | Once for the whole request, on the same condition |
| Publishing, unpublishing, rolling back or deleting a notification template; publishing or deleting a notification layout | First, before anything is read |
| Saving or resetting any section of the system settings | First, before anything is read |
| `POST /notification-templates/{id}/test-send` | First, and only when the message goes to anybody but the caller: to the address the caller's own account has now, and has confirmed, it goes at once |

**A script that signs in once and works for longer than the window has to sign in again** before one of these: refreshing its token does not count, since the token belongs to the same old session.

**Every act on somebody else's account leaves an audit row**: who, on whom, when, and what. A change of details (`user.updated`) holds each value before and after, a phone number only by its last three digits, since the store keeps it encrypted. A lock holds the reason typed for it.

**And the person is told by email** (`account-changed-by-admin`): a lock and its end, a deactivation and its end, a deletion, a change of name, phone, language, time zone or picture, a role or a permission given or taken, on the platform or in an application. The email says "an administrator", never which one, and never the reason of a lock. It is not sent for an act on one's own account, for what the platform does by itself (an application's default role), or to an address nobody has confirmed, which may be a stranger's: an account an administrator has just created is confirmed by its first sign-in. The two-factor reset, the emailed password link and the permanent deletion keep the emails they had.

*In code:* the proof is `Auth/Auth.Application/Behaviors/RecentSignInBehavior.cs` and `Auth/Auth.Application/Common/PlatformGrantProof.cs`; the email is `Auth/Auth_API/Modules/UserManagement/EventHandlers/AccountChangedByAdministratorNotificationEventHandler.cs`; the rules above are `Auth/Auth.Application/Common/AccountActionPolicy.cs`; the lock is `NamedLock.FullAdministrators` in `Auth/Auth.Infrastructure/Persistence/NamedLock.cs`, taken by `BeginAuthorityChangeAsync` in `Auth/Auth.Infrastructure/Persistence/UserRepository.cs`; who holds `*` is `FullAdministratorGrantsSql` in `Auth/Auth.Infrastructure/Persistence/PermissionRepository.cs`. `AccountActionPolicyGuardTests` fails the build when a new endpoint that changes another account does not ask the rules.

#### GET `/api/v1/users`

List users with paging, search and sorting.

**Permission:** `users:read`. Adding `includeDeleted=true` additionally requires `users:manage`.

**Query parameters:**

| Parameter | Type | Default | Description |
|---|---|---|---|
| `pageNumber` | integer | 1 | Which page. Must be 1 or more |
| `pageSize` | integer | **20** | How many per page. Must be between 1 and 100; anything outside returns 400 |
| `searchTerm` | string | null | Matches against name and email |
| `sortBy` | string | null | One of the allowed field names listed at the top of [Section 5](#5-api-reference). Anything else returns 400 |
| `sortDirection` | string | `Asc` | `Asc` or `Desc` |
| `includeDeleted` | boolean | `false` | Include soft-deleted accounts. See below |
| `accountType` | integer or name | null | `1` (`Team`) or `2` (`User`); left out, both. See below |

**Each row carries `allowedActions`** for the caller: which of the account actions the rules above allow on it.

**`includeDeleted` is guarded separately, and the refusal does not look like a normal permission failure.** The endpoint itself is gated by `users:read`, but asking for deleted accounts is a second, stricter act: the check for `users:manage` happens inside the action, so a caller who has `users:read` but not `users:manage` receives a **403 whose `code` is `User.DeletedUsersViewNotAllowed`**, rather than the framework's `Http.Forbidden`. Treat that code as "you may list users, but not deleted ones".
*In code:* `Auth/Auth_API/Modules/UserManagement/Controllers/UsersController.cs` (`GetUsers`).

**`accountType` says whether an account belongs to the team that administers the platform or to a person who uses its applications.** It sorts the console's two tabs and **grants nothing**: no permission check reads it, and an application must not either. An account an administrator creates is `Team` unless the request says otherwise; one that signed up, accepted an invitation or came from Google or Apple is `User`. **Whoever holds a permission on the platform is `Team` for as long as they hold it**, directly or through a role that carries one, in the filter and in what the lists and an account's page show, whatever is stored: so the team's list is where every administrator is found. An account that is given such a permission is also stored as `Team` at that moment, and taking the permission away moves nobody back; a permission added to a role later stores nothing on the accounts that hold the role, which leave the team's list when it is taken away again. An administrator moves an account by hand with [`PUT /api/v1/users/{id}/account-type`](#put-apiv1usersidaccount-type). A value that is neither gives 400.
*In code:* `Auth/Auth.Domain/Enums/AccountType.cs`; the automatic move is `Auth/Auth_API/Modules/UserManagement/EventHandlers/PlatformAuthorityAccountTypeEventHandler.cs`.

**Response (200).** Note the array is called `users`, not `items`:

```json
{
  "users": [
    {
      "id": "3fa85f64-...",
      "email": "user@example.com",
      "firstName": "John",
      "lastName": "Doe",
      "displayName": "John Doe",
      "status": "Active",
      "accountType": "User",
      "emailConfirmed": true,
      "twoFactorEnabled": false,
      "createdAt": "2026-01-01T00:00:00Z"
    }
  ],
  "totalCount": 42,
  "pageNumber": 1,
  "pageSize": 20,
  "totalPages": 3,
  "hasPreviousPage": false,
  "hasNextPage": true
}
```

**That item is trimmed to the fields a list screen draws; a real row carries the whole `UserDto`.** The full object also holds `phoneNumber`, `profileImageUrl`, `phoneConfirmed`, `preferredLanguage`, `timeZone`, `theme`, `lastLoginAt`, `failedLoginAttempts`, `lockoutEnd`, `lastLoginIp`, `passwordChangedAt`, `passwordExpiresUtc`, `mustChangePassword`, `hasPassword`, `createdBy`, `createdByName`, `modifiedAt`, `modifiedBy`, `modifiedByName`, `isDeleted`, `deletedAt`, `roles` and `permissions`. Fields whose value is null are omitted, so a given row will show fewer than all of them. Two are worth knowing about: **`hasPassword` is `false` on an account created through Google or Apple**, which is what makes the system ask that person for an emailed code instead of a password when it needs re-confirmation; and **`passwordExpiresUtc` is never set by anything in this system**, so treat it as always absent rather than as a rotation date.
*In code:* `Auth/Auth.Application/DTOs/UserDto.cs`.

#### GET `/api/v1/users/{id}`

Get a user by ID.

**Permission:** `users:read`

**Response (200):** one `UserDto` — **the same object as one item of the list above, not a richer one.** The list is not a reduced projection: both paths build the whole `UserDto` from the same fields, `allowedActions` included.

**A soft-deleted account is not reachable here at all.** The query behind this endpoint filters deleted rows out, so asking for one by identifier returns **404**, never a body with `"isDeleted": true`. There is no `includeDeleted` switch on this endpoint. To see a deleted account, use the list endpoint with `includeDeleted=true` and the `users:manage` permission.
*In code:* `Auth/Auth.Application/Features/Users/GetUserById/GetUserByIdQueryHandler.cs:38-91`; the filter is `AND [IsDeleted] = 0` in `Auth/Auth_DB/dbo/StoredProcedures/Users/sp_GetUserById.sql:46`.

#### POST `/api/v1/users`

Create a new user (admin-initiated).

**Permission:** `users:create`

**Request:**

```json
{
  "email": "newuser@example.com",
  "password": "SecureP@ssw0rd!",
  "firstName": "Jane",
  "lastName": "Doe",
  "phoneNumber": "+1234567890",
  "preferredLanguage": "en",
  "timeZone": "UTC",
  "accountType": "Team"
}
```

`accountType` is optional and `Team` when left out: whom an administrator adds by hand is a colleague as a rule. A provisioning client that creates the people who use an application sends `"User"`.

The account is created with no role, and a `roleIds` member in the body is ignored: assign roles afterwards with `POST /api/v1/users/{id}/roles` (`users:manage-roles`), which refuses a role whose permissions the caller does not hold.

**Response (201):** `UserDto`

#### Adding several people at once

The console's **Add several users** page sends these. Each person passes the checks of `POST /api/v1/users`, and a role those of `POST /api/v1/users/{id}/roles`; one refusal leaves the others alone. **With email sending off (`Email:Enabled`) none of them adds anybody** and the answer is 409 `User.SignInNeedsEmailSending`: every account an administrator adds signs in the first time with a code sent to its address, which confirms it. A role given with the people also needs `users:manage-roles` (403 otherwise), and a role over the platform the role's own rules.

| Method | Path | What it does |
|---|---|---|
| GET | `/api/v1/users/creation-options` | `{ emailSending, mostByHand, mostWithWelcome, platformRolesAtCreation }`: what the page needs before it offers anything. `platformRolesAtCreation` is false while `TwoFactor:EnforceForPlatformAdmins` is on: a new account has no second factor, so it cannot take a role over the platform |
| POST | `/api/v1/users/bulk/check` | `{ "emails": [...] }`, up to 100: each address is `Available`, `Taken` (an account holds it, or held it and was destroyed) or `Invalid`. Reads only; saving checks again. Rate limited per network (`login` policy) |
| POST | `/api/v1/users/bulk/welcome` | Up to **100** people **without a password**, each sent the welcome message (`account-created-by-admin`): the account is ready, and they sign in with a code sent to the address. The message holds no secret. A missing name stays empty for the person to fill in. Rate limited per network (`login` policy) |
| POST | `/api/v1/users/bulk` | Up to **20** people by **manual entry**, each with the password the administrator hands over; `requirePasswordChange` is on when left out. Everybody is checked first, then the passwords of those who passed are hashed together under one Argon2id permit (about a second for twenty), each asked about in the breach corpus before it, and the permit is given back before the first account is saved. A busy server answers 429 for the whole request and adds nobody. Rate limited per network (`login` policy) |
| POST | `/api/v1/users/{id}/welcome` | The welcome message again, to the account's own address. Refused with 409 `User.WelcomeNeedsActiveAccount` for a locked or deactivated account, and with 409 `User.WelcomeNotAwaited` for one that has a password or whose owner has signed in: the message's words are not for them. Once an hour for each account, counted from the last welcome message, the one sent when the account was added included: sooner is 409 `User.WelcomeSentRecently`. The hour is read from the delivery log, so it does not hold while `Notifications:UseOutbox` is off, and two requests at the same moment may both send. Rate limited like the password link (`login` policy, per network) |

All need `users:create`. A person of the two batches:

```json
{
  "people": [
    {
      "email": "rana@example.com",
      "firstName": "Rana",
      "lastName": "Haddad",
      "password": "only for POST /bulk",
      "preferredLanguage": "ar",
      "accountType": "Team",
      "roleId": "role-guid"
    }
  ],
  "requirePasswordChange": true
}
```

**Response (200):** `{ "created": [{ "index", "userId", "roleError" }], "refused": [{ "index", "error": { "code", "detail" } }] }`. Each person is named by their place in the request. `roleError` is set when the account exists and its role was refused; `detail` is the code's sentence in the request's language.

**What is refused for the whole request, before anybody is added:** 400 `User.BulkCreationOutOfRange` for none, or more than one request takes; 404 `Role.NotFound`; with the welcome message, 400 `User.WelcomeCannotGivePlatformAuthority` for a role that reaches the platform and carries a permission, since an account without a password opens with a code sent to its address and the mailbox alone would then hold that authority; with the manual entry, 409 `TwoFactor.RequiredForPlatformGrant` for such a role while `TwoFactor:EnforceForPlatformAdmins` is on, since a new account has no second factor, and 403 `Auth.ReauthenticationRequired` when such a role is given and the administrator's sign-in is not recent ([the proof](#what-an-administrator-proves-first-what-is-recorded-and-who-is-told)).

**Recorded:** each account as `user.created`, each welcome message as `user.welcome-sent`. `GET /api/v1/users?hasPassword=false` lists the accounts with no password: added with the welcome message, from Google or Apple, or whose owner removed it.
*In code:* `Auth/Auth.Application/Features/Users/CreateUsers/`, `Auth/Auth.Application/Features/Users/Common/NewAccountWriter.cs`, the message in `Auth/Auth_API/Modules/UserManagement/EventHandlers/WelcomeMessageNotificationEventHandler.cs`.

#### Saved views of the Users page

A view is a name for filters, a sort order and columns. It is its owner's alone, or shared with everybody who can open the page. It grants nothing: whoever opens one asks for the list with their own permissions, and the list refuses them what it always did.

| Method | Path | What it does |
|---|---|---|
| GET | `/api/v1/users/views` | The caller's own views and the shared ones, by name: `[{ "id", "name", "query", "layout", "isShared", "isMine", "ownerName" }]`. `ownerName` is null for one's own, and for a view whose owner's account was destroyed |
| POST | `/api/v1/users/views` | Save one. **201** with the view |
| PUT | `/api/v1/users/views/{viewId}` | Replace one's own: name, filters, columns and sharing together. Anybody else's answers 404 `UserListView.NotFound`, shared or not |
| DELETE | `/api/v1/users/views/{viewId}` | **204**. One's own; a shared one also by a holder of `users:manage` |

All need `users:read`. The body of the two writes:

```json
{
  "name": "Never signed in",
  "query": "lastLogin=never&accountType=user",
  "layout": "{\"cols\":{\"roles\":false},\"order\":[]}",
  "isShared": true
}
```

- **`query`** is the filters and the order as the console's address carries them, up to 1000 characters, or empty. The API stores it and never runs it; only letters, digits and `*._%=&+-` are accepted (400 `UserListView.QueryInvalid`). The console leaves the search text out: it is usually somebody's name or address, which a shared view would show to everybody.
- **`layout`** is the columns, a JSON object of up to 4000 characters (400 `UserListView.LayoutInvalid`).
- **`name`** is up to 80 characters, once per person whatever the letter case (409 `UserListView.NameTaken`). One person keeps at most 50 (409 `UserListView.TooMany`).

**When an account is destroyed,** its private views go with it. The shared ones stay for the others, with no owner: nobody changes them any more, and a holder of `users:manage` deletes them.

**In the console** a view opens as an address, `/users?view={id}&…`, so the filter bar always shows what it narrows by. The view the page opens on is the display setting `opening-view:users`, whose value is the view's id as a JSON string; it applies only when the address asks for nothing. A view that needs a filter the reader has no permission for is shown with the reason and does not open, not even by its link; whoever may delete it still can.
*In code:* `Auth/Auth.Domain/Entities/UserListView.cs`, `Auth/Auth.Application/Features/Users/ListViews/`, `Auth_UI/apps/console/src/pages/users/use-user-list-views.ts`.

#### PUT `/api/v1/users/{id}`

Update a user's profile information.

**Permission:** `users:update`

**Request:**

```json
{
  "firstName": "Jane",
  "lastName": "Smith",
  "displayName": "Jane Smith",
  "phoneNumber": "+1234567890",
  "preferredLanguage": "ar",
  "timeZone": "Asia/Riyadh"
}
```

A `preferredLanguage`, `timeZone` or `theme` left out keeps the person's own. A `phoneNumber` left out clears it.

**Response (200):** `UserDto`, without `allowedActions`.

**Refusals:** the account rules (rules 1 and 2): `User.CannotModifySystemUser`, `User.AuthorityNotCovered`.

#### PUT `/api/v1/users/{id}/account-type`

Move an account between the team and the people who use the applications. It changes which of the console's two tabs lists the account, and nothing it may do.

**Permission:** `users:update`

**Request:** `{ "accountType": "User" }` — `Team` or `User`.

**Response:** 204 No Content, also when the account has that type already: then nothing is written and nothing is audited. A move is audited as `user.account-type-changed`, with the type before and after.

**Refusals:** 400 `User.AccountTypeInvalid` for a number that is no type or a body without one, and `Http.BadRequest` for a name that is no type; 404 `User.NotFound`; the account rules (rules 1 and 2): `User.CannotModifySystemUser`, `User.AuthorityNotCovered`; and 409 `User.PlatformAuthorityStaysInTeam` for a move to `User` while the account, the caller's own included, holds a permission on the platform: take it away first.
*In code:* `Auth/Auth.Application/Features/Users/SetAccountType/SetAccountTypeCommandHandler.cs`.

#### DELETE `/api/v1/users/{id}`

Soft-delete a user. **Nothing is destroyed.** The row stays, marked deleted with a timestamp, and disappears from ordinary listings; only a caller holding `users:manage` can see it again, with `includeDeleted=true`. This is the delete the console offers.

**Permission:** `users:delete`

**Response:** 204 No Content

**Refusals:** the three account rules — `User.CannotDeleteSystemUser` (the system account is told by its well-known identifier, never by a flag: there is no `IsSystemUser` column, so that property is always `false` at runtime), `User.AuthorityNotCovered`, and `User.LastFullAdministrator` — all before anything is removed. Then the organization rule: an account that owns an organization with other members in it cannot be deleted until the organization is transferred or emptied (409). An owned organization with no other members is deleted along with the account.
*In code:* `Auth/Auth.Application/Features/Users/DeleteUser/DeleteUserCommandHandler.cs:48-71`.

#### DELETE `/api/v1/users/{id}/permanent`

**Irreversible.** This destroys the account. There is no undo inside the system.

**Permission:** `users:purge`, a code of its own: whoever locks accounts every day (`users:manage`) does not destroy them unless given this one too. It also needs [a recent proof](#what-an-administrator-proves-first-what-is-recorded-and-who-is-told) of who is asking.

**The account must already be soft-deleted.** Calling this on a live account returns an error whose code is `User.NotSoftDeleted`; use the ordinary delete first. The account rules apply too, before the account is read: `User.CannotDeleteSystemUser` and `User.AuthorityNotCovered`. Rule 3 never refuses it: a deleted account does not count, so purging it takes no full administrator away. The same owned-organization rule applies.

**Response:** 204 No Content

**What "permanent" means here, precisely.** Three different things happen to three kinds of data, and the difference matters if you have a retention obligation.

1. **A tombstone is written first**, before anything is destroyed, so that a failure part-way through cannot lose the record that a deletion happened.
2. **Credentials and personal data are deleted outright** — the encryption key that protects the person's phone number and authenticator secret, then refresh tokens, sessions, sign-in cookies, external logins, password history, two-factor records, role and permission assignments, organization memberships and invitations, queued email, display preferences and recognised devices.
3. **The audit trail and the sign-in history are anonymized, never deleted.** The rows survive with the identity and the personal fields stripped: the user reference becomes null, before-and-after values, details, IP address and user agent are cleared, and anything the deleted account *performed* is re-attributed to the built-in system account. The security record therefore stays intact while the person does not.

**The email address can never be registered again.** The tombstone holds a keyed hash of it, and every path that creates a user checks that registry. An attempt to re-register the address returns the ordinary "email already taken" conflict — byte for byte the same answer as any duplicate — so nothing about the deletion leaks. The tombstone itself is retained for `AccountDeletion:IdentifierReservationDays`, which the shipped configuration sets to 1095 days.
*In code:* `Auth/Auth_API/Modules/UserManagement/Controllers/UsersController.cs:201`; the rules are in `Auth/Auth.Application/Features/Users/HardDeleteUser/HardDeleteUserCommandHandler.cs:43-90`, the purge itself in `Auth/Auth.Infrastructure/Persistence/UserRepository.cs`, and the address check in `Auth/Auth.Application/Features/Users/Common/IdentifierReservationGuard.cs`.

#### POST `/api/v1/users/{id}/roles`

Assign a role to a user.

**Permission:** `users:manage-roles`. A grant that reaches the platform and carries a permission also needs [a recent proof](#what-an-administrator-proves-first-what-is-recorded-and-who-is-told) of who is asking (403 `Auth.ReauthenticationRequired` otherwise).

**Request:**

```json
{
  "roleId": "role-guid",
  "expiresAt": "2026-12-31T23:59:59Z"
}
```

| Field | Description |
|---|---|
| `expiresAt` | Optional; if set, the role assignment expires at this time |

**Response:** 204 No Content

**Scope.** A role an application owns is assigned at that application's scope, whatever the request carries; a global role stays platform-wide. An assignment at an application's scope also needs `applications:update`, the permission the application page asks for, checked together with the role's own codes by the rule "grant nothing you do not hold" (403 `Permission.CannotGrantHigher`), nor for longer than you hold it (403 `Permission.CannotGrantBeyondOwnEnd`). When the user has no valid access grant to that application, the same request writes one, or reinstates a revoked or lapsed one, with the assignment's `expiresAt`; a valid one is left as it is. 409 `User.RoleAlreadyAssigned` answers only a valid assignment at the same scope.
*In code:* `Auth/Auth.Application/Features/Users/AssignRole/AssignRoleCommandHandler.cs`, and the access write in `Auth/Auth.Application/Common/ApplicationAccessWriter.cs`.

#### GET `/api/v1/users/{id}/roles`

Get all roles assigned to a user.

**Permission:** `users:read`

**Response (200):**

```json
[
  {
    "roleId": "role-guid",
    "roleName": "Admin",
    "roleCode": "admin",
    "applicationId": null,
    "assignedAt": "2026-01-01T00:00:00Z",
    "expiresAt": null,
    "canRemove": true
  }
]
```

**`canRemove`** says whether the caller may remove that assignment by the account rules.

**`applicationIsDeleted`** is true on a row whose application has been deleted; `applicationName` still names it, so the row is never mistaken for a platform-wide assignment. Absent on a platform row.

This lists the user's own assignments only. A role held through an organization is in `GET /api/v1/users/{id}/organization-roles` (next): it stays in that application's tokens when the user's own assignment of the same role is removed.

#### GET `/api/v1/users/{id}/organization-roles`

The application roles this user holds through organizations, as the user's application tokens carry them: active, not expired, an active role. Each is managed on the organization's member page, not here.

**Permission:** `users:read`

**Response (200):** an array, not paged; empty when there are none. **404 `User.NotFound`** for an unknown user.

```json
[
  {
    "organizationId": "org-guid",
    "organizationCode": "org-a",
    "organizationName": "Organization A",
    "applicationId": "app-guid",
    "applicationCode": "crm",
    "applicationName": "CRM",
    "applicationIsDeleted": false,
    "roleId": "role-guid",
    "roleCode": "crm-agent",
    "roleName": "Agent",
    "expiresAt": null
  }
]
```

The console lists them read-only under the user's own roles, each linking to its organization. A console calling an API without this endpoint gets 404 and shows nothing.

#### GET `/api/v1/users/{id}/organizations`

The organizations this user is a member of.

**Permission:** `users:read`

**Query parameters:** `sortBy`, `sortDirection`. Both optional; the allow-list rule from the top of [Section 5](#5-api-reference) applies.

**Response (200):** an array of organization summaries. Not paged.

#### GET `/api/v1/users/{id}/applications`

The applications this user can reach, whether through an organization or through an individual invitation.

**Permission:** `users:read`

**Query parameters:** `sortBy`, `sortDirection`.

**Response (200):** an array. Not paged.

#### DELETE `/api/v1/users/{id}/roles/{roleId}`

Remove a role from a user.

**Permission:** `users:manage-roles`

**Query parameters:** `applicationId`, the application the assignment is scoped to; omit it for a platform-wide assignment. A user can hold the same role at both scopes, and this removes only the one named, so pass the `applicationId` that `GET /api/v1/users/{id}/roles` reports for it.

**Response:** 204 No Content, or 404 `Role.NotAssigned` when the user holds no such assignment at that scope.

**Refusals:** the three account rules — `User.CannotModifySystemUser`, `User.AuthorityNotCovered`, and `Role.CannotRemoveLastAdmin` when the role carries `*`, is held at the platform scope, and is the last way the last full administrator holds `*`. An administrator who covers an account keeps removing its application-scoped roles.

#### GET `/api/v1/users/{id}/permissions`

Get all permissions for a user (direct + inherited from roles).

**Permission:** `users:read`

**Response (200):**

```json
[
  {
    "permissionId": "perm-guid",
    "permissionCode": "users:read",
    "permissionName": "Read Users",
    "source": "direct",
    "applicationId": null,
    "expiresAt": null,
    "canRemove": true
  }
]
```

**`canRemove`** says whether the caller may revoke that grant by the account rules.

**`applicationIsDeleted`** is true on a row whose application has been deleted; `applicationName` still names it. Absent on a platform row.

#### POST `/api/v1/users/{id}/permissions`

Grant a permission directly to a user.

**Permission:** `users:manage-permissions`. A grant that reaches the platform and carries a permission also needs [a recent proof](#what-an-administrator-proves-first-what-is-recorded-and-who-is-told) of who is asking (403 `Auth.ReauthenticationRequired` otherwise).

**Request:**

```json
{
  "permissionId": "perm-guid",
  "applicationId": "app-guid",
  "expiresAt": "2026-12-31T23:59:59Z"
}
```

**Response:** 204 No Content

**Scope.** A permission an application owns is granted inside that application: leave `applicationId` out (as the console does) or send its owner; any other application answers 404 `Permission.NotFound`. A platform permission is granted platform-wide without `applicationId`, or inside the application it names, which must exist (404 `Application.NotFound`). Any grant inside an application also needs `applications:update`, checked with the permission's code (403 `Permission.CannotGrantHigher`, or `Permission.CannotGrantBeyondOwnEnd` for a grant that would outlast the caller's own), and writes the user's access grant to that application when they have no valid one, as for roles.

**Duplicates and re-grants.** A grant is (user, permission, scope), so a grant at the other scope is no duplicate. 409 `Permission.AlreadyGranted` answers only a valid grant at the same scope; an expired or deactivated one is granted again on its own row.
*In code:* `Auth/Auth.Application/Features/Users/GrantUserPermission/GrantUserPermissionCommandHandler.cs`.

#### DELETE `/api/v1/users/{id}/permissions/{permissionId}`

Revoke a directly granted permission from a user.

**Permission:** `users:manage-permissions`

**Query parameters:** `applicationId`, the application the grant is scoped to; omit it for a platform-wide grant. As with roles, this revokes only the grant at the scope named, so pass the `applicationId` that `GET /api/v1/users/{id}/permissions` reports for it.

**Response:** 204 No Content, or 404 `Permission.NotGranted` when the user holds no such grant at that scope.

**Refusals:** the three account rules — `User.CannotModifySystemUser`, `User.AuthorityNotCovered`, and `User.LastFullAdministrator` when the grant is a direct platform `*` and the last way the last full administrator holds it.

#### POST `/api/v1/users/{id}/lock`

Lock a user account.

**Permission:** `users:manage`

**Request:**

```json
{
  "reason": "Suspicious activity detected",
  "lockDurationMinutes": 60
}
```

| Field | Description |
|---|---|
| `lockDurationMinutes` | Optional; if omitted, the account is locked indefinitely until manually unlocked |

**Response:** 204 No Content

**Refusals:** the three account rules — `User.CannotModifySystemUser`, `User.AuthorityNotCovered`, `User.LastFullAdministrator` (a locked account cannot sign in).

#### POST `/api/v1/users/{id}/unlock`

Unlock a locked user account.

**Permission:** `users:manage`

**Response:** 204 No Content

**Refusals:** rules 1 and 2 — `User.CannotModifySystemUser`, `User.AuthorityNotCovered`.

#### POST `/api/v1/users/{id}/two-factor/reset`

Remove another account's second factor — for an owner who lost both the authenticator app and every recovery code.

**Permission:** `users:reset-two-factor` (held through `users:*` and `*`) | **Rate Limited:** `login` policy

**Also:** the caller's own sign-in, or proof in place, from the last `TwoFactor:ReauthenticationMaxAgeMinutes` (15 by default) that proved two factors — the rule for changing one's own factor, whatever `TwoFactor:EnforceForPlatformAdmins` says. A stolen administrator password alone must not strip anyone's second factor.

**Response:** 204 No Content

**What it does.** Every session, refresh token and single sign-on session of the account is revoked first, and every access token it holds is rejected. Then the factor row and its recovery codes are removed and the account's two-factor flag cleared, in one transaction, whatever state the factor was in. In that order a failure leaves the account signed out with its factor intact, and the same request, sent again, completes. The owner is emailed, and the audit log records `twofactor.reset-by-administrator` with the account as the subject and the administrator as the actor. The account's next sign-in offers to set two-step verification up again — with the emailed code first while `Email:Enabled` is on.

**What it refuses**, in this order: **403 `Auth.ReauthenticationRequired`** when the caller's own session is not a recent two-factor one (before the account is read at all; the console then opens the window that proves the caller in place, or — to a caller with no second factor of their own — offers to set one up first); **403 `TwoFactor.ResetNotPermitted`** for the caller's own account and for the internal system account (before anything about the account's grants is read); **403 `TwoFactor.ResetNotPermitted`** when the account holds a platform permission the caller's own platform permissions do not cover (no amplification: the next person to set up the factor would hold that authority); **400 `User.TwoFactorNotEnabled`** when there is no factor row and the flag is off; **403 `TwoFactor.PasswordResetRequiredFirst`** when the factor reached the consecutive-failure limit (`Password:ConsecutiveFailureLimit`, the second-factor hard lock) and the account's owner has not changed the password since the failure that locked it (`Users.LastPasswordChangeUtc` later than `TwoFactorAuth.ModifiedAt`) — whoever drove the factor there knew the password, so the owner resets it by email first; **409 `TwoFactor.ResetNeedsPassword`** when the account holds a permission on the platform and has no password: the app is all that stands beside its mailbox, so a password comes first, by the emailed link. Nothing is revoked when either refuses. A user manager (`users:*`) can therefore reset any account below its authority — every application user and every organization owner included, whose grants are not platform permissions — but not a super-administrator (`*`).
The account reads carry `allowedActions.resetTwoFactor` from the same two rules (the caller's own account and the system account; coverage), so the console offers the reset only where these two refusals would not answer; the rest are decided when it is sent.
*In code:* `Auth/Auth.Application/Features/Users/ResetUserTwoFactor/ResetUserTwoFactorCommandHandler.cs`; the transaction is `TryResetAsync` in `Auth/Auth.Infrastructure/Persistence/TwoFactorStateStore.cs`.

#### POST `/api/v1/users/{id}/activate`

Activate a deactivated user account.

**Permission:** `users:manage`

**Response:** 204 No Content

**Refusals:** rules 1 and 2 — `User.CannotModifySystemUser`, `User.AuthorityNotCovered`.

#### POST `/api/v1/users/{id}/deactivate`

Deactivate a user account.

**Permission:** `users:manage`

**Response:** 204 No Content

**Refusals:** the three account rules — `User.CannotModifySystemUser`, `User.AuthorityNotCovered`, `User.LastFullAdministrator` (a deactivated account cannot sign in).

#### GET `/api/v1/users/me`

Get the authenticated user's own profile.

**Permission:** None (authentication only)

**Response (200):** `UserDto`, with `allowedActions` for one's own account. `allowedActions.requestDeletion` is false when the caller is the only full administrator who can sign in: the console then says so instead of offering the deletion form.

#### PUT `/api/v1/users/me`

Update the authenticated user's own profile.

**Permission:** None (authentication only)

**Request:**

```json
{
  "firstName": "John",
  "lastName": "Doe",
  "displayName": "Johnny",
  "phoneNumber": "+1234567890",
  "preferredLanguage": "en",
  "timeZone": "America/New_York"
}
```

All fields are optional.

**Response (200):** `UserDto`

#### PUT `/api/v1/users/me/profile-image`

Set the caller's own profile picture.

**Permission:** None (authentication only)

**This is a two-step operation, and this endpoint is the second step.** First upload the file to `POST /api/v1/Images`, which stores it and answers with `{ key, url }`. Then send that `key` here. This endpoint does not accept a file.

**Request:**

```json
{
  "imageKey": "the key returned by the image upload"
}
```

**Response:** 204 No Content

#### DELETE `/api/v1/users/me/profile-image`

Remove the caller's own profile picture.

**Permission:** None (authentication only)

**Response:** 204 No Content

#### GET `/api/v1/users/me/ui-preferences`

The caller's own display settings — today, the saved column layouts of the console's tables, and the [saved view](#saved-views-of-the-users-page) their Users page opens on. These are the caller's own view settings and nobody else's, which is why they need no permission.

**Permission:** None (authentication only)

**Response (200):** a flat map of key to value.

```json
{
  "table:users": "{\"columnOrder\":[\"email\",\"status\"]}"
}
```

#### PUT `/api/v1/users/me/ui-preferences/{key}`

Store or replace one display setting. The key travels in the path; the value is an opaque string the server never interprets.

**Permission:** None (authentication only)

**This endpoint is deliberately fenced in, because any signed-in caller can write to it.** Without limits it would be a general-purpose storage service behind a login. Three rules apply, and breaking any of them returns 400:

- The key must match `table:` followed by 1 to 60 lowercase letters, digits or hyphens — for example `table:users` — or be `opening-view:users`. No other key is accepted.
- The key is at most 100 characters and the value at most 4000.
- One account may hold at most 100 keys. The 101st new key is refused.

**Request:**

```json
{
  "value": "{\"columnOrder\":[\"email\",\"status\"]}"
}
```

**Response:** 204 No Content

#### DELETE `/api/v1/users/me/ui-preferences/{key}`

Remove one display setting.

**Permission:** None (authentication only)

**Response:** 204 No Content

#### PUT `/api/v1/users/{id}/profile-image`

Set another user's profile picture, as an administrator. Same two-step upload as the self-service version above.

**Permission:** `users:update`

**Request:**

```json
{
  "imageKey": "the key returned by the image upload"
}
```

**Response:** 204 No Content

#### DELETE `/api/v1/users/{id}/profile-image`

Remove another user's profile picture.

**Permission:** `users:update`

**Response:** 204 No Content

**Refusals, here and on `PUT` above:** rules 1 and 2 — `User.CannotModifySystemUser`, `User.AuthorityNotCovered`.

#### POST `/api/v1/users/me/deletion/send-code`

Email the caller a six-digit code, which the next endpoint requires. Call this one first.

**Permission:** None (authentication only) | **Rate Limited:** `login` policy

**Response:** 202 Accepted

#### POST `/api/v1/users/me/deletion`

Ask to delete one's own account, from inside the application.

**Permission:** None (authentication only) | **Rate Limited:** `login` policy

**Being signed in is not enough.** The caller must also supply the code emailed by `send-code` above. That is a fresh proof of mailbox possession, demanded of every account — including accounts that sign in through Google or Apple and have no password to re-enter.

**Request:**

```json
{
  "otpCode": "123456"
}
```

**Response (202):**

```json
{
  "graceEndsAtUtc": "2026-04-11T10:00:00Z"
}
```

**Refused to the only full administrator who can sign in** with 403 `User.LastFullAdministrator` — checked before the code is spent, and again, under the account-rules lock, when the deletion is written. Hand `*` to a second account first. The system account is refused with `User.CannotDeleteSystemUser`.

**What happens immediately, and what happens later.** On success the account is deactivated at once and every session is revoked — the caller is signed out everywhere. The account is then destroyed only after the grace window closes, at the moment given in `graceEndsAtUtc`, which is `AccountDeletion:GraceDays` (shipped value: 30) after the request. Until then the person can undo it with `POST /api/v1/auth/deletion/recover`.

---

### 5.5 Roles

**Base route:** `/api/v1/roles`

A role is a named bundle of permissions. Assigning a role to a person is how they get permissions in bulk, instead of one at a time.

**A role either belongs to one application or belongs to none.** A role with no application is global and applies everywhere; a role with an application is scoped to it. The database column is nullable for exactly this reason, and the unique constraint is on the pair (code, application), so two different applications may each have a role coded `admin`.
*In code:* `Auth/Auth_DB/dbo/Tables/Core/Roles.sql`.

**A role created through this API has its code stored lowercase, whatever case you send.** Post `Editor` and the stored code is `editor`, which is also what the same response returns. That matches the eight roles the database seed creates — `super-admin`, `admin`, `user-manager`, `auditor`, `user`, `org-owner`, `org-admin`, `org-member`.
*In code:* `Auth/Auth.Domain/Entities/Role.cs:86`.

**Upgrading a database created before commit `8ae40fbe`: roles created before this rule keep their upper-case codes** (`EDITOR`) until the operator runs the manual lowercase script on the upgrade path in `Auth/Auth_DB/README.md`. A database publish never runs it. A role code travels in the `roles` claim, and a relying party that compares it by exact case (`IsInRole`, `[Authorize(Roles = "...")]`) stops matching a renamed code, so tell every relying party before you run it. The script lists each role it changes, with the old code to undo it.

**A role holds only its own application's permissions, and a global role only global ones.** Adding any other permission — through `permissionIds` when the role is created, or to an existing role — is refused with 400 and the error code `Role.PermissionNotForApplication`. Removing a permission is never refused on these grounds, so a mismatched one added before this rule can still be taken off.
*In code:* `Role.EnsureCanHold` in `Auth/Auth.Domain/Entities/Role.cs`.

**All four permission codes this area enforces — `roles:read`, `roles:create`, `roles:update`, `roles:delete` — are seeded.** The seeded `admin` role holds them through `roles:*`, and `user-manager` holds `roles:read`. [Section 11](#11-permission-matrix) lists who holds what.

#### GET `/api/v1/roles`

List roles. This endpoint is **not paged** — the response is a plain JSON array.

**Permission:** `roles:read`

**Query parameters:**

| Parameter | Type | Default | Description |
|---|---|---|---|
| `applicationId` | Guid | not set | Return only the roles belonging to this application. **Leaving it out returns every role on the platform**, global and application-scoped alike — it does not mean "global roles only" |
| `sortBy` | string | null | One of `name`, `code`, `description`, `isSystem`, `isActive`, `createdAt`, `modifiedAt`. Anything else returns 400 |
| `sortDirection` | string | `Asc` | `Asc` or `Desc` |

**Response (200).** Each item carries its permissions as an array of permission **codes**, not identifiers, and not a count:

```json
[
  {
    "id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    "applicationId": "8b1d9f20-1111-2222-3333-444455556666",
    "applicationName": "Customer Relationship Manager",
    "code": "editor",
    "name": "Content Editor",
    "description": "Can edit and publish content",
    "isSystem": false,
    "isActive": true,
    "level": 0,
    "createdAt": "2026-01-01T00:00:00Z",
    "createdBy": "00000000-0000-0000-0000-000000000001",
    "createdByName": "System",
    "permissions": ["crm:leads:read", "crm:leads:update"]
  }
]
```

Two fields need a warning. **`level` is always `0` on a role** — the property exists on the object and is never assigned, so it is meaningless here; do not build anything on it. `applicationName`, `modifiedAt`, `modifiedBy` and `modifiedByName` are present only when they have values, because null properties are omitted from every response body in this API.
*In code:* `Auth/Auth.Application/DTOs/RoleDto.cs`; the projection that leaves `level` unset is `Auth/Auth.Application/Features/Roles/GetRoles/GetRolesQueryHandler.cs:68-92`.

**`canGrant`** says whether the caller may assign the role to a user now (`POST /api/v1/users/{id}/roles`): the caller's own grants cover the role's codes, plus `applications:update` when an application owns the role; and `false` for a role whose application is deleted, since assigning it answers `Application.NotFound`. It is read once per request from the caller's live grants, and the owners' names and deleted state in one more read. Absent means not computed, and a client treats an absent field as grantable. The console's role picker leaves out a role where it is `false`.

#### GET `/api/v1/roles/{id}`

Get one role.

**Permission:** `roles:read`

**Response (200):** a single `RoleDto`, the same shape as one item of the list above, plus `removablePermissions`: which of `permissions` the caller may remove now, by the rules `DELETE /{id}/permissions/{permissionId}` enforces (below) beyond its `roles:update` permission, which the client checks itself. Only this read computes it; every other response that returns a `RoleDto` leaves it out, and a client treats an absent field as every code removable. The console shows no remove control on a code the list leaves out.

#### GET `/api/v1/roles/{id}/users`

The people who currently hold this role, paged. Use it before deleting a role, to see who is about to lose it.

**Permission:** `roles:read`

**Query parameters:** `pageNumber` (default 1), `pageSize` (default 20), `searchTerm`, `sortBy` — one of `email`, `firstName`, `lastName`, `displayName`, `status`, `lastLoginAt`, `createdAt` — and `sortDirection`.

**Response (200).** The array is called `users`. Each row says **how** the person got the role, which matters because removing a direct assignment does not remove one that arrives through an organization:

```json
{
  "users": [
    {
      "userId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
      "email": "user@example.com",
      "firstName": "John",
      "lastName": "Doe",
      "fullName": "John Doe",
      "status": "Active",
      "lastLoginAt": "2026-03-12T14:30:00Z",
      "createdAt": "2026-01-01T00:00:00Z",
      "assignmentSource": "direct",
      "organizationNames": null
    }
  ],
  "totalCount": 12,
  "pageNumber": 1,
  "pageSize": 20,
  "totalPages": 1,
  "hasPreviousPage": false,
  "hasNextPage": false
}
```

`assignmentSource` is one of `"direct"`, `"organization"` or `"both"`. When an organization is involved, `organizationNames` lists them, comma-separated.
*In code:* `Auth/Auth.Application/DTOs/RoleUserDto.cs`.

#### GET `/api/v1/roles/{id}/applications`

The applications this role relates to — the one that owns it, plus any application the role has actually been assigned in. Not paged.

**Permission:** `roles:read`

**Response (200):**

```json
[
  {
    "applicationId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    "code": "CRM",
    "name": "Customer Relationship Manager",
    "logoUrl": null,
    "isActive": true,
    "relationship": "owner"
  }
]
```

`relationship` is `"owner"` (the application the role belongs to), `"assigned"` (the role is used there) or `"both"`.

#### POST `/api/v1/roles`

Create a role.

**Permission:** `roles:create`

**Request:**

```json
{
  "applicationId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "code": "editor",
  "name": "Content Editor",
  "description": "Can edit and publish content",
  "permissionIds": ["a1b2c3d4-0000-0000-0000-000000000001"]
}
```

| Field | Required | Description |
|---|---|---|
| `applicationId` | no | The application the role belongs to. Leave it out, or send `null`, for a global role; that is what the console does when no application is chosen |
| `code` | yes | Unique within that application. Stored lowercase |
| `name` | yes | Display name |
| `description` | no | Free text |
| `permissionIds` | no | Permissions to attach immediately. **An identifier that matches no permission is silently skipped** — the role is still created, just without that permission. A permission of another application, or a global one for an application's role, refuses the whole request with `Role.PermissionNotForApplication`, and nothing is created. **The caller must hold what is attached:** every code, and `applications:update` too when the role belongs to an application (its permissions are then that application's), in one check; otherwise **403 `Permission.CannotGrantHigher`**, and nothing is created |

**Response (201):** a `RoleDto`. Its `permissions` array lists only the permissions that were actually attached, so compare it against what you sent.

**A duplicate code is refused** with the error code `Role.DuplicateCode`.
*In code:* `Auth/Auth.Application/Features/Roles/CreateRole/CreateRoleCommandHandler.cs:31-61`.

#### PUT `/api/v1/roles/{id}`

Change a role's display name or description. **This endpoint cannot change the code, the application or the permissions** — the code and the application are fixed at creation, and the permissions are added and removed through `POST` and `DELETE /{id}/permissions` (below).

**Permission:** `roles:update`

**Request:**

```json
{
  "name": "Senior Editor",
  "description": "Can edit, publish, and approve content"
}
```

**Response (200):** `RoleDto`

#### DELETE `/api/v1/roles/{id}`

Delete a role.

**Permission:** `roles:delete`

**Response:** 204 No Content

**A role marked `isSystem` cannot be deleted** — the request comes back 403 with the error code `Role.CannotDeleteSystemRole`. All eight seeded roles are system roles. Check `GET /api/v1/roles/{id}/users` first: deleting a role removes it from everyone who held it.
*In code:* `Auth/Auth.Application/Features/Roles/DeleteRole/DeleteRoleCommandHandler.cs:32-38`.

#### POST `/api/v1/roles/{id}/permissions`

Add a permission to a role.

**Permission:** `roles:update`. A grant that reaches the platform and carries a permission also needs [a recent proof](#what-an-administrator-proves-first-what-is-recorded-and-who-is-told) of who is asking (403 `Auth.ReauthenticationRequired` otherwise).

**Request:** `{ "permissionId": "permission-guid" }`

A role holds only its own application's permissions (a platform role, platform permissions): any other is **400 `Role.PermissionNotForApplication`**, and an inactive one **`Permission.Inactive`**. **The caller must hold what is added:** its code, and `applications:update` too when an application owns the permission, the same rule as granting it from the user page; otherwise **403 `Permission.CannotGrantHigher`**, before anything is written. A permission already on the role is **409**.

#### DELETE `/api/v1/roles/{id}/permissions/{permissionId}`

Take one permission away from a role, and so from every account that holds the role.

**Permission:** `roles:update`

**Response:** 204 No Content

**Only a holder removes.** The caller must hold the code removed, by the matching granting uses (`users:*` covers `users:read`, and `*` covers every code), on every role: built-in or custom, platform or application. Otherwise 403 `Permission.CannotRemoveHigher`. A role can lose only what its editor could have put in it, and a holder of `*` can remove anything, a code granted to the wrong scope earlier included.

**Never the last full administrator.** Removing `*` from a platform role takes it from every holder at once, so it follows rule 3 of [the account rules](#the-account-rules-who-may-act-on-whose-account): refused with 403 `User.LastFullAdministrator` when no full administrator would remain. Every removal is decided and written under the same database lock as the account actions.

**A built-in role's seeded grants come back.** Each database deploy grants the built-in roles their seeded permissions again (`*` to `super-admin`, and the platform roles' codes), so removing one of those lasts until the next deploy.

Other answers: 404 `Role.NotFound`; 404 `Permission.NotGranted` when the role does not hold the permission, or another removal took it first.
*In code:* `Auth/Auth.Application/Features/Roles/RevokeRolePermission/RevokeRolePermissionCommandHandler.cs`, and the rules in `Auth/Auth.Application/Common/AccountActionPolicy.cs`.

---

### 5.6 Permissions

**Base route:** `/api/v1/permissions`

A permission is a single named right, such as `users:read`. Endpoints check permission codes; roles are just a convenient way to hand out several at once.

**All five codes this area enforces — `permissions:read`, `permissions:create`, `permissions:update`, `permissions:delete`, `permissions:manage` — are seeded**, and the seeded `admin` role holds them through `permissions:*`. [Section 11](#11-permission-matrix) sets out the whole picture.

#### GET `/api/v1/permissions`

List permissions. **Not paged** — the response is a plain JSON array.

**Permission:** `permissions:read`

**Query parameters:**

| Parameter | Type | Default | Description |
|---|---|---|---|
| `applicationId` | Guid | not set | Return only the permissions belonging to this application. **Leaving it out returns every permission on the platform**, not just the global ones |
| `sortBy` | string | null | One of `name`, `code`, `description`, `level`, `isWildcard`, `isActive`, `createdAt`, `modifiedAt`. Anything else returns 400 |
| `sortDirection` | string | `Asc` | `Asc` or `Desc` |

**Response (200):**

```json
[
  {
    "id": "a1b2c3d4-0000-0000-0000-000000000001",
    "applicationId": "8b1d9f20-1111-2222-3333-444455556666",
    "applicationName": "Customer Relationship Manager",
    "code": "crm:leads:read",
    "name": "Read Leads",
    "description": "View CRM leads",
    "level": 3,
    "isWildcard": false,
    "isActive": true,
    "createdAt": "2026-01-01T00:00:00Z",
    "createdBy": "00000000-0000-0000-0000-000000000001",
    "createdByName": "System"
  }
]
```

`parentId`, `modifiedAt`, `modifiedBy` and `modifiedByName` appear when they have values.
*In code:* `Auth/Auth.Application/DTOs/PermissionDto.cs`.

**Do not trust `level` on a seeded row.** For a permission created through this API the value is computed from the code, but the value on an existing row is simply whatever was written when the row was inserted, and the seed scripts do not follow the computed rule — `org:update` has one colon yet is seeded with `level` 3. The field is display metadata either way; nothing in the authorization path reads it.
*In code:* `Auth/Auth_DB/dbo/Scripts/SeedData/07_OrganizationRolesPermissions.sql:56`.

**`canGrant`** says whether the caller may grant the permission directly to a user now (`POST /api/v1/users/{id}/permissions`): the caller's own grants cover its code, plus `applications:update` when an application owns it. It is `false` for a permission whose application is deleted. Absent means not computed, and a client treats an absent field as grantable. Adding a permission to a role (`POST /api/v1/roles/{id}/permissions`) asks the same codes, so the console's role-permission picker leaves out every code where it is `false`. That endpoint does not itself refuse a permission whose application is deleted: only the picker leaves it out.

#### GET `/api/v1/permissions/{id}`

Get one permission.

**Permission:** `permissions:read`

**Response (200):** a single `PermissionDto`.

#### GET `/api/v1/permissions/{id}/users`

The people who currently hold this permission, paged — and, importantly, **how** each of them holds it.

**Permission:** `permissions:read`

**Query parameters:** `pageNumber` (default 1), `pageSize` (default 20), `searchTerm`, `sortBy` — one of `email`, `firstName`, `lastName`, `displayName`, `status`, `lastLoginAt`, `createdAt` — and `sortDirection`.

**Response (200).** The array is called `users`. The three `via` flags are independent and more than one can be true at once:

```json
{
  "users": [
    {
      "userId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
      "email": "user@example.com",
      "fullName": "John Doe",
      "status": "Active",
      "createdAt": "2026-01-01T00:00:00Z",
      "viaDirect": false,
      "viaOrganization": false,
      "viaRole": true,
      "roleNames": "Content Editor"
    }
  ],
  "totalCount": 7,
  "pageNumber": 1,
  "pageSize": 20,
  "totalPages": 1,
  "hasPreviousPage": false,
  "hasNextPage": false
}
```

Revoking the permission from one source does not revoke it from the others. `roleNames` lists the roles that carry it, comma-separated, and is present only when `viaRole` is true.
*In code:* `Auth/Auth.Application/DTOs/PermissionUserDto.cs`.

#### POST `/api/v1/permissions`

Create a permission.

**Permission:** `permissions:create`

**Request:**

```json
{
  "applicationId": "8b1d9f20-1111-2222-3333-444455556666",
  "code": "crm:leads:read",
  "name": "Read Leads",
  "description": "View CRM leads",
  "parentId": null
}
```

| Field | Required | Description |
|---|---|---|
| `applicationId` | yes | The application the permission belongs to |
| `code` | yes | **Stored lower-cased and trimmed.** Only lower-case letters, digits, colons and asterisks are accepted; anything else returns 400 with `PermissionCode.InvalidFormat`. Maximum 100 characters |
| `name` | yes | Display name |
| `description` | no | Free text |
| `parentId` | no | Another permission's identifier, recorded for display in the console. It has no effect on who can call what |

**Response (201):** `PermissionDto`. A duplicate code in the same application is refused with `Permission.DuplicateCode`.

**Two fields on the response are computed for you and cannot be sent.** `level` is the number of colon-separated segments in the code — `*` is level 0, `users` is 1, `users:read` is 2, `crm:leads:read` is 3 — and `isWildcard` is true when the code is exactly `*` or ends in `:*`.
*In code:* `Auth/Auth.Domain/ValueObjects/PermissionCode.cs:28-31,99-103`.

**The naming convention is real; the hierarchy is not enforced by it.** Writing codes as `area:resource:action` keeps them readable and makes the console's grouping useful, but `level` and `parentId` are descriptive columns. What actually decides access is the matching rule in [4.4](#44-permission-based-authorization): an exact match, or a held code ending in `:*` whose prefix matches. **One `:*` covers the whole subtree at every depth** — a token holding `crm:*` satisfies `crm:leads:read` and `crm:leads:approve:bulk` alike — and a code without `:*` grants nothing below it, so holding `crm:leads` does not satisfy `crm:leads:read`.

#### PUT `/api/v1/permissions/{id}`

Change a permission's display name or description. **The code cannot be changed** — create a new permission instead, because every token and every seed row refers to the code.

**Permission:** `permissions:update`

**Request:**

```json
{
  "name": "View Leads",
  "description": "View CRM leads and their details"
}
```

**Response (200):** `PermissionDto`

#### DELETE `/api/v1/permissions/{id}`

Delete a permission.

**Permission:** `permissions:delete`

**Response:** 204 No Content

**One permission is protected: the global wildcard `*`.** Deleting it returns 403 with the error code `Permission.CannotDeleteSystemPermission`. Every other permission, including seeded ones, can be deleted — check `GET /api/v1/permissions/{id}/users` first.
*In code:* `Auth/Auth.Application/Features/Permissions/DeletePermission/DeletePermissionCommandHandler.cs:34-38`.

#### The three implication endpoints, and what they do not do

**An implication is a note that one permission is meant to cover another. It is recorded, it is displayed, and it grants nothing.** The list of permissions baked into an access token is a flat union of the codes granted by the holder's roles and the codes granted to them directly; no query walks the implication table, at sign-in or at any other time. Holding `users:manage` therefore does **not** let you call an endpoint that requires `users:read` — that call returns 403. If you want someone to have both, grant both, or grant a code ending in `:*`.
*In code:* the token's permission list is built by `Auth/Auth.Infrastructure/Persistence/PermissionRepository.cs:133-158` — a single `UNION`, with no implication join.

The implication rows the database seeds are in the same position: recorded, shown in the console's permission screen, and inert.

#### GET `/api/v1/permissions/{id}/implications`

The permissions recorded as implied by this one. Not paged.

**Permission:** `permissions:read`

**Response (200):** an array of `PermissionDto`, sorted by `code` unless you pass `sortBy` (`name`, `code`, `description`, `level`, `isWildcard`, `isActive`, `createdAt`, `modifiedAt`) and `sortDirection`.

#### POST `/api/v1/permissions/{id}/implications`

Record that this permission implies another.

**Permission:** `permissions:manage`

**Request:**

```json
{
  "impliedPermissionId": "a1b2c3d4-0000-0000-0000-000000000002"
}
```

**Response:** 201 Created, with no body.

Three refusals are possible: either identifier matching no permission gives `Permission.NotFound`; a pair that already exists gives 409 `Permission.AlreadyGranted`; and a pair that would close a loop gives 400 `Permission.CircularImplication`.

#### DELETE `/api/v1/permissions/{id}/implications/{impliedId}`

Remove a recorded implication.

**Permission:** `permissions:manage`

**Response:** 204 No Content

---

### 5.7 Applications

**Base route:** `/api/v1/applications`

An application is a system that uses this platform for identity — a website, a mobile app, an internal service. Registering one gives it a `code` (which doubles as its public client identifier in the sign-in flow), a redirect-URI allowlist, and its own roles and permissions.

**Two independent switches decide who may sign in, and they are not the same thing.** `isActive` answers "is this application switched on at all?" and beats everything: an inactive application admits nobody. `accessMode` is consulted only for an application that is already active, and has two values — `"Everyone"`, meaning any authenticated platform user may sign in, and `"Restricted"`, meaning only users on the application's own access list may. **`Restricted` is the default for a newly created application**, so an application you create and forget to populate admits nobody but leaves no error to explain why.
*In code:* `Auth/Auth.Domain/Enums/ApplicationAccessMode.cs`.

**Five fields on this object are stored and returned but change nothing.** They round-trip through create, update, the response and the sort allow-list, and no sign-in path reads them: `allowSelfRegistration`, `requireTwoFactor`, `requireEmailVerification`, `sessionTimeoutMinutes` and `maxConcurrentSessions`. The only concurrent-session cap that is applied is the platform-wide `Session:MaxConcurrentSessions` setting. Do not build a security expectation on any of the five.
*In code:* the enforced cap is read in `Auth/Auth.Application/Features/Authentication/Common/LoginResponseBuilder.cs:102`; the entity's own comment on `MaxConcurrentSessions` says "Stored, never enforced" (`Auth/Auth.Domain/Entities/Application.cs:91-107`).

All four codes this area enforces — `applications:read`, `applications:create`, `applications:update`, `applications:delete` — are seeded, and the seeded `admin` role holds them through `applications:*`. See [Section 11](#11-permission-matrix).

#### GET `/api/v1/applications`

List applications, paged.

**Permission:** `applications:read`

**Query parameters:**

| Parameter | Type | Default | Description |
|---|---|---|---|
| `pageNumber` | integer | 1 | Which page |
| `pageSize` | integer | **20** | Between 1 and 100; anything outside returns 400 |
| `searchTerm` | string | null | Matches name and code. The parameter is `searchTerm`, not `search` |
| `isActive` | boolean | not set | Leave it out to get both active and inactive |
| `sortBy` | string | null | One of `name`, `code`, `description`, `baseUrl`, `contactEmail`, `status`, `isActive`, `allowSelfRegistration`, `requireTwoFactor`, `requireEmailVerification`, `sessionTimeoutMinutes`, `maxConcurrentSessions`, `createdAt`, `modifiedAt` |
| `sortDirection` | string | `Asc` | `Asc` or `Desc` |

**Response (200).** The array is called `applications`:

```json
{
  "applications": [
    {
      "id": "8b1d9f20-1111-2222-3333-444455556666",
      "code": "CRM",
      "name": "Customer Relationship Manager",
      "description": "Lead and contact management",
      "baseUrl": "https://crm.example.com",
      "contactEmail": "crm@example.com",
      "isActive": true,
      "accessMode": "Restricted",
      "allowSelfRegistration": false,
      "requireTwoFactor": false,
      "requireEmailVerification": true,
      "sessionTimeoutMinutes": 60,
      "maxConcurrentSessions": 5,
      "redirectUris": [],
      "createdAt": "2026-01-01T00:00:00Z",
      "createdBy": "00000000-0000-0000-0000-000000000001"
    }
  ],
  "totalCount": 3,
  "pageNumber": 1,
  "pageSize": 20,
  "totalPages": 1,
  "hasPreviousPage": false,
  "hasNextPage": false
}
```

**`redirectUris` is deliberately empty in this list, and so is `postLogoutRedirectUris`.** They are filled in only when you read a single application, because the list query does not join the redirect-URI tables. Do not conclude from an empty array here that an application has no redirect URIs.
*In code:* `Auth/Auth.Application/DTOs/ApplicationDto.cs:49-53`.

#### GET `/api/v1/applications/{clientId}/public-branding`

The name and logo to show on a sign-in screen, for a person who is not signed in yet. **This is the one anonymous endpoint in this area** — the accounts application calls it while handling an authorization request, before any token exists.

**Auth:** Anonymous. No token, no permission.

**Path parameter:** `clientId` is the application's `code`, not its identifier.

**Response (200).** The name and the logos only, on purpose — nothing else about the application is exposed to an anonymous caller:

```json
{
  "name": "Customer Relationship Manager",
  "logoUrl": "https://auth.example.com/uploads/app-logos/crm.png",
  "logoUrlDark": "https://auth.example.com/uploads/app-logos/crm-dark.png"
}
```

**`logoUrlDark` is absent when the application has one logo for both modes.** Show it while the dark theme is active, and the light one otherwise; when either is missing, the other stands in, as for the platform's logos.

**`faviconUrl`, the application's icon for the browser tab, is absent when it has none**, and the answer never puts another image in its place: the page decides. An accounts page that names an application writes the application's `name` to the tab with this icon, else its logo of the current mode, else the platform's icon; every other page carries the platform's name and icon. This does not depend on `theme`: it holds while the application's own appearance is switched off too. A change shows at the page's next load, within a minute of the save.
*In code:* `Auth_UI/packages/ui/src/branding.tsx`.

**An unknown code and a switched-off application both return 404**, with the same body, so an anonymous caller cannot use this endpoint to discover which applications exist.
*In code:* `Auth/Auth_API/Modules/ApplicationManagement/Controllers/ApplicationsController.cs:68-85`.

**`theme` is present only while the application's own appearance is switched on**, with the shape of the platform's `theme` ([5.21](#521-platform-settings)). It stands in place of the platform's appearance on every accounts page that names the application: the screens of its sign-in flow and the organization step, by the pending request, and the sign-out confirmation (`/logout`), the signed-out page and the expired-request page (`/sign-in-expired`), by the `client_id` in their address. Absent or null, the platform's appearance applies; and for the 404 above, such a page is the platform's own, in its appearance and its design.

**`themeOwnChoices` names the choices of that `theme` that are the application's own**: `base`, `theme`, `chart`, `card`, `cardBorder`, `radius`, `menuAccent` and `heights` (the six heights together). The page takes every other choice from the platform's `theme`, so a change of the platform's shows at its next load, within a minute of the save (both public answers may be reused for a minute); the value `theme` holds for such a choice is the one seen at the last save, shown while the platform's appearance is not known. Absent, every choice is the application's own: its appearance was saved before the list existed. An empty list is the opposite: every choice is the platform's. The server sends the two and never merges them; the one merge is `mergeAppearance` in `Auth_UI/packages/ui/src/theme/theme-config.ts`.

**`loginDesign` names the design the panel of this application's sign-in pages shows**: `{ "id": …, "contentHash": …, "showPlatformLogo": … }`, for the application's own active design, else the platform's active design. It is absent when neither is active, and the panel stays plain. `contentHash` changes with every save of the content or the texts, so a page keys its copy of the render on it. `showPlatformLogo: false` gives the page's corner to the application's logo in place of the platform's mark; "Secured by" still names the platform. The design itself is fetched from `GET /api/v1/applications/{clientId}/login-design` ([5.21b](#521b-sign-in-page-designs)).

**`loginPanelShown: false` says that this application's sign-in pages go without the panel**: they are one column with the form in the middle, and `loginDesign` is absent even when the application has an active design of its own, which stays active and shows again with the panel. `loginPlatformLogoShown` then says whether the platform's logo stands in the page's corner; it means nothing while the panel is shown. Both are true for an application that never chose. `PUT /api/v1/applications/{id}/login-panel` changes either or both, with `{ "shown": …, "platformLogoShown": … }` and the permission `applications:update`; a field left out, or null, stays as it is; in the console they stand at the top of the **Templates** tab of an application's page. While the panel is hidden, every accounts page the server sends the browser to for that application carries `login_panel=hidden` (`hidden_no_logo` without the platform's logo), so a first visit is one column from its first frame; the word is a hint for that frame, and the branding decides once it comes.

#### PUT `/api/v1/applications/{id}/appearance`

Switch the application's own appearance on or off, and save it. While it is on, the accounts pages this application sends people to show it in place of the platform's appearance, except for the choices it leaves to the platform. In the console this is the **Appearance** tab of an application's page.

**Permission:** `applications:update`

**Request:**

```json
{
  "enabled": true,
  "theme": {
    "base": { "preset": "neutral" },
    "theme": { "preset": "violet" },
    "chart": { "preset": "cyan" },
    "radius": "small",
    "menuAccent": "subtle",
    "controlSize": { "preset": "default" },
    "tableRowHeight": { "preset": "default" }
  },
  "ownChoices": ["theme", "radius"]
}
```

**`theme` takes the platform appearance's choices and rules** ([5.21](#521-platform-settings)), and a refused choice answers with the same codes (`SystemSettings.Theme…`). It is required to switch the appearance on (`Application.AppearanceThemeRequired` otherwise). To switch it off, it may be left out: the saved appearance is kept for when it is switched on again.

**`ownChoices` names the choices that are the application's own**, with the names of `themeOwnChoices` above; every other choice follows the platform. `theme` is still sent whole and valid. Left out or null beside a `theme`, every choice is the application's own; without a `theme` it has no effect, and the saved list stays. Any other name, the side menu's colours and the header's icon size among them, is refused with `Application.AppearanceChoiceUnknown`.

**Response (200):** `{ "enabled": …, "theme": …, "ownChoices": … }`, as stored. Saving what is already stored changes nothing. A change is written to the audit log as `application.appearance.changed`, with the switch, the appearance and its own choices before and after. `GET /api/v1/applications/{id}` returns the three as `themeEnabled`, `theme` and `themeOwnChoices`.
*In code:* `Auth/Auth.Application/Features/Applications/UpdateApplicationAppearance/`.

#### GET `/api/v1/applications/{id}`

Get one application. This is the read that returns a populated `redirectUris` array.

**Permission:** `applications:read`

**Response (200):** a single `ApplicationDto`.

#### GET `/api/v1/applications/{id}/roles`

The roles that belong to this application. Not paged.

**Permission:** `applications:read`

**Response (200):** an array of `RoleDto`, the shape shown in [5.5](#55-roles). `sortBy` and `sortDirection` use the role allow-list.

#### GET `/api/v1/applications/{id}/permissions`

The permissions that belong to this application. Not paged.

**Permission:** `applications:read`

**Response (200):** an array of `PermissionDto`, the shape shown in [5.6](#56-permissions).

#### GET `/api/v1/applications/{id}/users`

The people attached to this application, paged.

**Permission:** `applications:read`

**Query parameters:** `pageNumber` (default 1), `pageSize` (default 20), `searchTerm`, `sortBy` — one of `email`, `firstName`, `lastName`, `displayName`, `status`, `lastLoginAt`, `createdAt` — and `sortDirection`.

**Response (200).** The array is called `users`:

```json
{
  "users": [
    {
      "userId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
      "email": "user@example.com",
      "fullName": "John Doe",
      "status": "Active",
      "createdAt": "2026-01-01T00:00:00Z",
      "roleNames": "Content Editor",
      "accessSource": "grant"
    }
  ],
  "totalCount": 12,
  "pageNumber": 1,
  "pageSize": 20,
  "totalPages": 1,
  "hasPreviousPage": false,
  "hasNextPage": false
}
```

**This is a roster, not an admission list, and the difference bites in both directions.** `accessSource` says why the person appears — `"grant"` (on the access list), `"direct"` (holds an application-scoped role), `"organization"` (holds one through an organization) or `"multiple"`. For a `Restricted` application only a `grant` actually lets someone in, so a row showing `direct` is not proof of access; for an `Everyone` application people sign in who never appear on this list at all.
*In code:* `Auth/Auth.Application/DTOs/ApplicationUserDto.cs:9-12`.

#### GET `/api/v1/applications/{id}/organizations`

The organizations that have enabled this application, paged. Organizations whose link is inactive are included, so an administrator can see disabled tenants.

**Permission:** `applications:read`

**Query parameters:** `pageNumber` (default 1), `pageSize` (default 20), `searchTerm`, `sortBy` — one of `name`, `code`, `enabledAt`, `expiresAt`, `isActive`, `organizationIsActive`, `memberCount` — and `sortDirection`.

**Response (200).** The array is called `organizations`. Note the two separate active flags: `isActive` is the enablement link, `organizationIsActive` is the organization itself:

```json
{
  "organizations": [
    {
      "organizationId": "7c9e6679-7425-40de-944b-e07fc1f90ae7",
      "code": "acme-corp",
      "name": "Acme Corporation",
      "organizationIsActive": true,
      "isActive": true,
      "enabledAt": "2026-01-01T00:00:00Z",
      "memberCount": 25
    }
  ],
  "totalCount": 4,
  "pageNumber": 1,
  "pageSize": 20,
  "totalPages": 1,
  "hasPreviousPage": false,
  "hasNextPage": false
}
```

#### POST `/api/v1/applications`

Register an application.

**Permission:** `applications:create`

**Request:**

```json
{
  "code": "CRM",
  "name": "Customer Relationship Manager",
  "description": "Lead and contact management",
  "baseUrl": "https://crm.example.com",
  "logoUrl": "https://crm.example.com/logo.png",
  "contactEmail": "crm@example.com",
  "allowSelfRegistration": false,
  "requireTwoFactor": false,
  "requireEmailVerification": false,
  "sessionTimeoutMinutes": 60,
  "maxConcurrentSessions": 5,
  "redirectUris": ["https://crm.example.com/signin-callback"],
  "reauthenticationMaxAgeMinutes": null,
  "accessMode": "Restricted"
}
```

| Field | Required | Default if omitted | Description |
|---|---|---|---|
| `code` | yes | — | Unique, at most 50 characters. Also the public client identifier used by `/api/v1/auth/authorize` and by the public-branding endpoint |
| `name` | yes | — | Display name |
| `description`, `baseUrl`, `logoUrl`, `contactEmail` | no | null | Descriptive |
| `logoUrlDark` | no | null | The dark-mode logo, under the same rule as `logoUrl`. Null means the one logo serves both modes |
| `faviconUrl` | no | null | The icon of the browser tab, under the same rule as `logoUrl`, at most 500 characters. Null means the pages show the logo in its place |
| `allowSelfRegistration`, `requireTwoFactor`, `requireEmailVerification` | no | `false` | Stored, returned — **and read by nothing** |
| `sessionTimeoutMinutes` | no | `60` | Stored, returned — **read by nothing** |
| `maxConcurrentSessions` | no | `5` | Stored, returned — **read by nothing**; the platform-wide setting is the one that applies |
| `redirectUris` | no | empty | Exact-match allowlist for the authorization-code flow. A redirect URI that is not on this list is rejected |
| `postLogoutRedirectUris` | no | empty | Exact-match allowlist for `post_logout_redirect_uri` at `/api/v1/auth/end-session`: the only addresses the browser is sent back to after signing out. The `redirectUris` rules apply, with the codes `Application.PostLogoutRedirectUriInvalid` and `Application.PostLogoutRedirectUrisTooMany` |
| `confidentialRedirectUris` | no | empty | Server-side redirect URIs (OI-171): a code issued to one of them is redeemable only by a request that authenticates the application with a sign-in key (`private_key_jwt`), and its refresh tokens are bound to that key. The `redirectUris` rules apply, with the codes `Application.ConfidentialRedirectUriInvalid` and `Application.ConfidentialRedirectUrisTooMany`; an address in both this list and `redirectUris` is refused with `Application.RedirectUriInBothLists`, checked on the lists as they stand after the save |
| `reauthenticationMaxAgeMinutes` | no | null | **This one is enforced.** When set, an authorization request for this application is honoured only if the person signed in within that many minutes; an older single-sign-on session is made to sign in again. Null disables the check |
| `accessMode` | no | `"Restricted"` | `"Everyone"` or `"Restricted"` |

**There is no `isActive` field here, and its absence is deliberate.** Switching an application on or off has its own two endpoints, so that a full-object update assembled from stale client state — say, while uploading a logo — can never switch a deactivated application back on as a side effect.
*In code:* `Auth/Auth_API/Modules/ApplicationManagement/Contracts/CreateApplicationRequest.cs:5-10`.

**`logoUrl` takes an image you uploaded yourself, an `https://` address, or null.** Send the key (or the full address) that `POST /api/v1/Images` returned to you; a key somebody else uploaded, an `http://` address or any other text returns `400 Image.NotAvailable`, and nothing is saved. The same rule applies to the organization and platform logos.
*In code:* `Auth/Auth.Application/Common/ImageReferenceGuard.cs`.

**Response (201):** `ApplicationDto`. A duplicate code returns 409; a `logoUrl` you may not store returns `400 Image.NotAvailable`.

#### PUT `/api/v1/applications/{id}`

Update an application. Same fields as create **except `code`, which cannot be changed**, and still no `isActive`. The `logoUrl` rule is the create rule, except that resending the value already stored always passes, whoever uploaded it.

**`logoUrlDark`, the dark-mode logo, and `faviconUrl`, the icon of the browser tab, follow the same rule, but null or absent leaves each UNCHANGED, and the empty string removes it.** They arrived after this contract was published, so a client that does not know them cannot strip them by saving.

**`postLogoutRedirectUris` and `confidentialRedirectUris` are left UNCHANGED when null or absent, and cleared by an empty list**, like `redirectUris`, for the same reason.

**Permission:** `applications:update`

**Response (200):** `ApplicationDto`. A `logoUrl` you may not store returns `400 Image.NotAvailable`.

#### DELETE `/api/v1/applications/{id}`

Delete an application.

**Permission:** `applications:delete`

**Response:** 204 No Content

**Two things refuse the delete, both with 409.** An application that still has active user assignments returns `Application.HasActiveUsers`; one that is still enabled for at least one organization returns `Application.HasActiveOrganizations`. Clear both first, or deactivate the application instead of deleting it.
*In code:* `Auth/Auth.Application/Features/Applications/DeleteApplication/DeleteApplicationCommandHandler.cs:38-43`.

#### POST `/api/v1/applications/{id}/activate`

Switch the application on. Its access mode is left exactly as it was, so an application that was `Restricted` before is `Restricted` after.

**Permission:** `applications:update`

**Response:** 204 No Content

#### POST `/api/v1/applications/{id}/deactivate`

Switch the application off. **This is not only a flag change: every refresh token and every session for this application is revoked immediately**, so people using it are signed out rather than continuing until their tokens expire. Nobody signs in or refreshes while it is off, whatever the access mode says.

**Permission:** `applications:update`

**Response:** 204 No Content

#### GET `/api/v1/applications/{id}/access`

The application's access list — the users individually invited to it. This is the list that decides admission when `accessMode` is `"Restricted"`. Not paged.

**Permission:** `applications:read`

**Response (200):**

```json
[
  {
    "userId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    "email": "user@example.com",
    "fullName": "John Doe",
    "status": "Active",
    "grantedAt": "2026-02-01T09:00:00Z",
    "grantedBy": "00000000-0000-0000-0000-000000000001",
    "grantedByName": "Platform Admin",
    "expiresAt": null,
    "note": "Pilot group"
  }
]
```

`expiresAt` null means the invitation stands until it is withdrawn.

#### POST `/api/v1/applications/{id}/access`

Invite one user to the application.

**Permission:** `applications:update`

**Request:**

```json
{
  "userId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "roleId": "a1b2c3d4-0000-0000-0000-000000000009",
  "expiresAt": "2027-01-01T00:00:00Z",
  "note": "Pilot group"
}
```

| Field | Required | Description |
|---|---|---|
| `userId` | yes | Who to invite |
| `roleId` | no | A role scoped to this application, assigned at the same time. **The invitation only opens the door** — without a role the invitee signs in able to do nothing, so supplying one here saves a second call |
| `expiresAt` | no | When the invitation lapses on its own |
| `note` | no | Free text, e.g. which trial this is for |

**Response:** 204 No Content. Inviting someone who is already on the list returns 409.

**A role is handed over only by someone who holds its permissions.** With a `roleId`, the role's current permissions, and `applications:update` with them, must all be covered by the caller's own live platform permissions, for as long as the grant lasts, by the same no-amplification rule as `POST /api/v1/users/{id}/roles`; otherwise **403 `Permission.CannotGrantHigher`** or **`Permission.CannotGrantBeyondOwnEnd`**, checked before anything is written — neither the access grant nor the role. Without a `roleId` nothing about the caller's grants is read.

#### DELETE `/api/v1/applications/{id}/access/{userId}`

Withdraw one user's invitation. **Their tokens and sessions for this application are revoked immediately**; their access to every other application is untouched.

**Permission:** `applications:update`

**Response:** 204 No Content

---

### 5.8 Organizations

**Base route:** `/api/v1/organizations`

An organization is a tenant: a group of people, with its own membership roles, that enables applications for itself. Twenty-three endpoints, and they divide into five groups — the organization itself, ownership, members, invitations, and enabled applications.

**Two different families of permission code appear in this section, and they behave differently.** The `org:` codes — `org:update`, `org:members:read`, `org:apps:manage`, and so on — are **organization-scoped**: they are checked against the caller's rights *inside the organization named in the route*, and they are what a member of one organization holds. The `organizations:` codes — `organizations:read` and `organizations:manage` — are **platform-wide**: they let a platform administrator act on any organization. [Section 4.4](#44-permission-based-authorization) explains the mechanism, including the live-membership fallback.

**A trap worth reading before you design roles.** The seeded `org-admin` role does **not** hold `org:update`. It holds `org:members:*`, `org:apps:*` and `org:permissions:*`. Only `org-owner`, whose grant is the single wildcard `org:*`, can rename an organization or change its details. If an administrator reports that saving the organization's name gives them 403, this is why.
*In code:* `Auth/Auth_DB/dbo/Scripts/SeedData/07_OrganizationRolesPermissions.sql:150-201`.

**Whoever creates an organization is made its owner**, and receives the `org-owner` role in it. That includes the organization created automatically when someone registers with `createOrganization: true`.
*In code:* `Auth/Auth.Application/Features/Organizations/CreateOrganization/CreateOrganizationCommandHandler.cs:45`; the registration path is `Auth/Auth.Application/Features/Authentication/Common/PersonalOrganizationCreator.cs`.

#### GET `/api/v1/organizations`

The organizations the **caller** belongs to. Not paged, and it is not a platform-wide list — use `/all` for that.

**Auth:** Authenticated. No permission code.

**Query parameters:** `sortBy` — one of `name`, `code`, `roleName`, `memberCount`, `isActive` — and `sortDirection`.

**Response (200).** A summary object, deliberately smaller than the full organization:

```json
[
  {
    "id": "7c9e6679-7425-40de-944b-e07fc1f90ae7",
    "code": "acme-corp",
    "name": "Acme Corporation",
    "logoUrl": null,
    "isActive": true,
    "userRole": "Organization Owner",
    "memberCount": 25
  }
]
```

The caller's own role in each organization is the field `userRole`, not `role`.
*In code:* `Auth/Auth.Application/DTOs/OrganizationDto.cs:46-55`.

#### GET `/api/v1/organizations/all`

Every organization on the platform, paged. This is the administrative list.

**Permission:** `organizations:read`

**Query parameters:** `pageNumber` (default 1), `pageSize` (default 20), `searchTerm`, `sortBy` — one of `name`, `code`, `contactEmail`, `isActive`, `memberCount`, `createdAt`, `modifiedAt` — and `sortDirection`.

**Response (200).** The array is called `organizations`, and each item is the full `OrganizationDto` shown below.

#### GET `/api/v1/organizations/{id}`

One organization, with its members and its enabled applications included.

**Auth:** Authenticated. Membership normally decides access; a caller who holds the platform code `organizations:read` may read any organization, member or not.

**Response (200):**

```json
{
  "id": "7c9e6679-7425-40de-944b-e07fc1f90ae7",
  "code": "acme-corp",
  "name": "Acme Corporation",
  "description": "A leading technology company",
  "website": "https://acme.example.com",
  "contactEmail": "admin@acme.example.com",
  "ownerId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "ownerName": "John Doe",
  "ownerEmail": "john@acme.example.com",
  "isActive": true,
  "memberCount": 25,
  "enabledAppCount": 3,
  "createdAt": "2026-01-01T00:00:00Z",
  "createdBy": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "members": [ /* one object per member */ ],
  "enabledApplications": [ /* one object per enabled application */ ]
}
```

**Those last two arrays are fully populated here, and they are not paged.** Each `members` entry has the shape shown under `GET /{id}/members` below, and each `enabledApplications` entry the shape shown under `GET /{id}/applications`. For an organization with thousands of members this single call returns every one of them, so use the paged member endpoint when you only need a page.

The count of enabled applications is `enabledAppCount`. There is no `applicationCount` field and no `isAutoCreated` field on this object.
*In code:* `Auth/Auth.Application/DTOs/OrganizationDto.cs:6-41`; the projection is `Auth/Auth.Application/Features/Organizations/GetOrganizationById/GetOrganizationByIdQueryHandler.cs:150-151`.

#### POST `/api/v1/organizations`

Create an organization. **Any signed-in person may do this once an operator opens `Organizations:AllowSelfServiceCreation`** — there is no permission code on it, by design, because self-service organization creation is a product feature. The switch ships closed (System settings → Organizations, hot): while it is off, an ordinary user gets `403 Organization.SelfServiceCreationClosed`, and a holder of `organizations:manage` still creates.

**Auth:** Authenticated.

**Request:**

```json
{
  "code": "acme-corp",
  "name": "Acme Corporation",
  "contactEmail": "admin@acme.example.com",
  "description": "A leading technology company",
  "logoUrl": "https://acme.example.com/logo.png",
  "website": "https://acme.example.com"
}
```

`code`, `name` and `contactEmail` are required; the other three are optional. A duplicate code returns 409. `logoUrl` takes an image you uploaded yourself, an `https://` address, or null; anything else returns `400 Image.NotAvailable`.

**Response (201):** `OrganizationDto`. The caller is now the owner and holds `org-owner` in it.

#### PUT `/api/v1/organizations/{id}`

Change the organization's details.

**Permission:** `org:update` — which, as noted above, **the seeded `org-admin` role does not have.**

**Request:**

```json
{
  "name": "Acme Corp International",
  "contactEmail": "global@acme.example.com",
  "description": "Updated description",
  "logoUrl": "https://acme.example.com/logo.png",
  "website": "https://acme.example.com",
  "isActive": true
}
```

`name` and `contactEmail` are required; `isActive` is optional and omitting it leaves the current value alone. The `code` cannot be changed. `logoUrl` follows the create rule, except that resending the value already stored always passes.

**Response (200):** `OrganizationDto`. A `logoUrl` you may not store returns `400 Image.NotAvailable`.

#### DELETE `/api/v1/organizations/{id}`

Delete an organization. Members, enabled applications and invitations go with it, through the database's own cascade rules.

**Auth:** Authenticated — **there is no permission attribute on this endpoint.** Ownership is checked inside the handler instead: the caller must be the organization's owner, *or* hold the platform code `organizations:manage`, which lets them delete any organization. A caller who is neither gets the error code `Organization.NotOwner`.
*In code:* `Auth/Auth.Application/Features/Organizations/DeleteOrganization/DeleteOrganizationCommandHandler.cs:35-39`.

**Response:** 204 No Content

#### POST `/api/v1/organizations/{orgId}/ownership/initiate`

Start handing the organization to somebody else. This sends a six-digit confirmation code by email to the prospective new owner; nothing changes yet.

**Auth:** Authenticated. **Strictly the sitting owner** — the code flow exists to prove the current owner consents, so even a platform administrator is refused here and uses the direct transfer below instead.

**Request:**

```json
{
  "newOwnerId": "3fa85f64-5717-4562-b3fc-2c963f66afa6"
}
```

**Response (200).** The address is masked, so the response never reveals an email the caller might not already know:

```json
{
  "expiresAt": "2026-03-12T14:35:00Z",
  "targetEmailMasked": "j***@acme.example.com"
}
```

**Five rules can refuse it**, each with its own error code: the caller is not the owner (`Organization.NotOwner`); the organization is the personal one created with an account and never changes hands (`Organization.CannotTransferPersonalOrganization`); the target is the current owner (`Organization.CannotTransferToSelf`); the target is not an active, unexpired member, or their account is not active with a confirmed email (`Organization.CannotTransferOwnership` / `Organization.TransferTargetNotEligible`); or too many codes have been requested for this organization recently (`Organization.TooManyTransferRequests`). Issuing a new code invalidates any outstanding one. The code's lifetime is the shared `Email:OtpExpirationMinutes` setting, whose shipped value is 5 minutes.
*In code:* `Auth/Auth.Application/Features/Organizations/InitiateOwnershipTransfer/InitiateOwnershipTransferCommandHandler.cs:61-125`.

**When email is switched off in development, the code is written to the log** rather than lost — look for the warning line beginning `Email disabled - Ownership transfer code`.

#### POST `/api/v1/organizations/{orgId}/ownership`

Complete the transfer.

**Auth:** Authenticated. The owner supplies the code the new owner received. A caller holding the platform code `organizations:manage` may transfer without a code — that is the recovery path for an organization whose owner is gone.

**Request:**

```json
{
  "newOwnerId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "code": "418203"
}
```

**Response:** 204 No Content

#### GET `/api/v1/organizations/{id}/members`

The organization's members, paged.

**Permission:** `org:members:read`

**Query parameters:** `pageNumber` (default 1), `pageSize` (default 20), `searchTerm`, `sortBy` — one of `name`, `fullName`, `firstName`, `lastName`, `email`, `roleName`, `roleCode`, `isActive`, `joinedAt`, `invitedByName`, `expiresAt` — and `sortDirection`.

**Response (200).** The array is called `members`. `id` is the membership row, not the person — the person is `userId`:

```json
{
  "members": [
    {
      "id": "c0ffee00-0000-0000-0000-000000000001",
      "organizationId": "7c9e6679-7425-40de-944b-e07fc1f90ae7",
      "userId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
      "email": "member@acme.example.com",
      "firstName": "John",
      "lastName": "Doe",
      "fullName": "John Doe",
      "roleId": "10000000-0000-0000-0001-000000000002",
      "roleCode": "org-admin",
      "roleName": "Organization Admin",
      "isActive": true,
      "joinedAt": "2026-01-15T00:00:00Z",
      "invitedBy": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
      "invitedByName": "Jane Roe"
    }
  ],
  "totalCount": 25,
  "pageNumber": 1,
  "pageSize": 20,
  "totalPages": 2,
  "hasPreviousPage": false,
  "hasNextPage": true
}
```

#### PUT `/api/v1/organizations/{orgId}/members/{userId}/role`

Change a member's organization-level role — the membership role, one of `org-owner`, `org-admin` or `org-member`, not an application role.

**Permission:** `org:members:manage`

**Request:**

```json
{
  "roleId": "10000000-0000-0000-0001-000000000002"
}
```

**Response (200):** `OrganizationMemberDto`

#### DELETE `/api/v1/organizations/{orgId}/members/{userId}`

Remove a member. The removal takes what the membership held: the person's application roles and individual permissions in this organization, for every application and in every state (active, expired or switched off), are deleted in the same transaction as the membership. Adding the person back later starts from nothing; their roles and permissions must be granted again. **Changed in OI-231:** the membership row used to be deleted alone, and the roles and permissions stayed behind. Rows left that way by a removal before this change are not deleted: they reach no token while the person is not a member, and they come back if the same person rejoins the same organization.

The organization's owner is never removed (`400 Organization.CannotRemoveOwner`), also when ownership moves to the person while the request runs. A person who is no longer a member answers `404 Organization.NotMember`, also when a concurrent removal got there first.

The removal is recorded in the audit log as one row, `organization.member_removed`, whose details list the organization and every application role and permission that went with the membership.

**Permission:** `org:members:manage`

**Response:** 204 No Content

#### GET `/api/v1/organizations/{id}/invitations`

One page of this organization's invitations, in every status. **Contract change (OI-193):** the response used to be an array and is now a paged object, like the members list, so the API and both apps are deployed together.

**Permission:** `org:members:invite` — the right to invite, not to read members. **Changed in OI-193 (D-91-1):** this used to be `org:members:read`, which every plain member holds. The list names who was invited, who accepted and who invited them, including people who later left, so a member who may only read the member list no longer reads it, and no longer reads the pending invitations either; the apps hide the Invitations tab from them. A platform administrator passes the gate as before, through the platform `permissions` claim (`*`, `org:*`, `org:members:*`), and `organizations:read` widens the answer to an organization they are not a member of.

The status shown is the **effective status**: an invitation stored `Pending` whose `expiresAt` has passed reads `Expired`, computed at read. `isExpired` is true exactly when the effective status is `Expired`. `canResend` is true while the invitation is stored `Pending`, expired or not — the rule the resend endpoint applies.

**Query parameters:**

- `status` (repeatable): `Pending`, `Expired`, `Accepted`, `Cancelled` or `Declined`, by name or by the enum's number. Without `status`, the endpoint returns what it always did: every invitation stored `Pending`, live or expired. An unknown value is a 400. Repeat the parameter for several statuses (`status=Pending&status=Expired`); a single comma-joined value is not split.
- `pageNumber` (from 1, default 1) and `pageSize` (1 to 100, default 20).
- `sortBy` — one of `email`, `roleName`, `roleCode`, `status`, `isExpired`, `invitedByName`, `invitedByEmail`, `acceptedAt`, `createdAt`, `expiresAt` — and `sortDirection`. The default order is newest first.

**Response (200):**

```json
{
  "invitations": [
    {
      "id": "d1e2f3a4-0000-0000-0000-000000000001",
      "organizationId": "7c9e6679-7425-40de-944b-e07fc1f90ae7",
      "organizationName": "Acme Corporation",
      "email": "invitee@example.com",
      "roleId": "10000000-0000-0000-0001-000000000003",
      "roleCode": "org-member",
      "roleName": "Organization Member",
      "status": "Accepted",
      "expiresAt": "2026-03-17T00:00:00Z",
      "isExpired": false,
      "canResend": false,
      "invitedBy": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
      "invitedByName": "Jane Roe",
      "invitedByEmail": "jane@acme.example.com",
      "acceptedAt": "2026-03-12T09:30:00Z",
      "acceptedByUserId": "5b8c2d1e-0000-0000-0000-000000000002",
      "acceptedByUserName": "Ada Accepter",
      "createdAt": "2026-03-10T00:00:00Z",
      "applicationId": "8a7b6c5d-0000-0000-0000-000000000003",
      "applicationName": "CRM",
      "applicationRoleId": "9c8d7e6f-0000-0000-0000-000000000004",
      "applicationRoleName": "Sales representative",
      "applicationRoleOutcome": "Applied"
    }
  ],
  "totalCount": 1,
  "pageNumber": 1,
  "pageSize": 20,
  "totalPages": 1,
  "hasPreviousPage": false,
  "hasNextPage": false
}
```

`applicationRoleOutcome` is what acceptance did with the application role: `Applied`, `AlreadyHeld` or `Dropped`. It is omitted for an invitation not yet accepted, and for one that names no application role.

**The `token` field is absent from this listing on purpose.** No response carries the raw invitation token: it goes to the invited mailbox and nowhere else. If it is lost, resend the invitation so a new email goes out.

#### POST `/api/v1/organizations/{id}/invitations`

Invite somebody by email address. The invitation email is sent from the database-held template; **if the email fails to send, the request still succeeds**: the invitation stands, and resending it sends a new email. The token is never in the response.

**Permission:** `org:members:invite`

**Request:**

```json
{
  "email": "invitee@example.com",
  "roleId": "10000000-0000-0000-0001-000000000003",
  "languageCode": "ar"
}
```

| Field | Required | Description |
|---|---|---|
| `email` | yes | Who to invite |
| `roleId` | yes | The organization membership role they will hold |
| `languageCode` | no | Which language to write the email in. Left out, the system uses the invitee's own profile language when they already have an account, and otherwise the language of this request |

**Response (201).** An `OrganizationInvitationDto`, the same shape as one row of the listing above, with no token:

```json
{
  "id": "d1e2f3a4-0000-0000-0000-000000000001",
  "organizationId": "7c9e6679-7425-40de-944b-e07fc1f90ae7",
  "organizationName": "Acme Corporation",
  "email": "invitee@example.com",
  "roleId": "10000000-0000-0000-0001-000000000003",
  "roleCode": "org-member",
  "roleName": "Organization Member",
  "status": "Pending",
  "expiresAt": "2026-03-17T00:00:00Z",
  "isExpired": false,
  "invitedBy": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "createdAt": "2026-03-10T00:00:00Z"
}
```

**An invitation lasts 7 days**, a constant in the handler rather than a setting.
*In code:* `Auth/Auth.Application/Features/Organizations/InviteMember/InviteMemberCommandHandler.cs:21`.

What the invitee does next is in [5.9](#59-invitations).

#### POST `/api/v1/organizations/{orgId}/invitations/{invitationId}/resend`

Issue a fresh token for an invitation that already exists and email it again. The old token stops working.

**Permission:** `org:members:invite`

**Response (200):** `OrganizationInvitationDto`, the same shape as one row of the listing, application role included; the new token is emailed, never returned.

#### GET `/api/v1/organizations/{id}/applications`

The applications this organization has enabled. Not paged.

**Permission:** `org:apps:read`

**Query parameters:** `sortBy` — one of `applicationName`, `applicationCode`, `applicationDescription`, `subscriptionTier`, `enabledAt`, `expiresAt`, `isActive`, `assignedUserCount` — and `sortDirection`.

**Response (200):**

```json
[
  {
    "id": "e5f6a7b8-0000-0000-0000-000000000001",
    "organizationId": "7c9e6679-7425-40de-944b-e07fc1f90ae7",
    "applicationId": "8b1d9f20-1111-2222-3333-444455556666",
    "applicationCode": "CRM",
    "applicationName": "Customer Relationship Manager",
    "isActive": true,
    "enabledAt": "2026-01-01T00:00:00Z",
    "enabledBy": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    "enabledByName": "John Doe",
    "expiresAt": "2027-01-01T00:00:00Z",
    "subscriptionTier": "Enterprise",
    "assignedUserCount": 12
  }
]
```

#### GET `/api/v1/organizations/{id}/applications/available`

The applications this organization could still enable: switched on, open to everyone, and not already enabled here. This feeds the picker in the console, so it returns display fields only.

**Permission:** `org:apps:manage`

**Why this is its own endpoint rather than a filter over `/api/v1/applications`:** that list is guarded by the platform code `applications:read`, which an organization administrator has no reason to hold — and without it the picker would simply come back empty with no explanation.

**Response (200):**

```json
[
  {
    "applicationId": "8b1d9f20-1111-2222-3333-444455556666",
    "code": "CRM",
    "name": "Customer Relationship Manager",
    "logoUrl": null
  }
]
```

**An application whose access mode is `Restricted` never appears here**, and the enable call refuses one outright, because a restricted application admits only the users on its own access list.
*In code:* `Auth/Auth.Application/DTOs/OrganizationApplicationDto.cs:24-39`.

#### POST `/api/v1/organizations/{id}/applications`

Enable an application for the organization.

**Permission:** `org:apps:manage`

**Request:**

```json
{
  "applicationId": "8b1d9f20-1111-2222-3333-444455556666",
  "subscriptionTier": "Enterprise",
  "expiresAt": "2027-01-01T00:00:00Z"
}
```

Only `applicationId` is required. `subscriptionTier` is free text this system stores and reports; it enforces no billing of any kind.

**Response (201):** `OrganizationApplicationDto`. Enabling an application that is already enabled returns 409.

#### PUT `/api/v1/organizations/{id}/applications/{applicationId}`

Change an existing enablement — its tier, its expiry, or whether it is active.

**Permission:** `org:apps:manage`

**Request:**

```json
{
  "subscriptionTier": "Premium",
  "expiresAt": "2027-06-01T00:00:00Z",
  "isActive": true
}
```

All three fields are optional; omitting one leaves it as it is.

**Response (200):** `OrganizationApplicationDto`

#### DELETE `/api/v1/organizations/{id}/applications/{applicationId}`

Disable an application for the organization.

**Permission:** `org:apps:manage`

**Response:** 204 No Content

#### GET `/api/v1/organizations/{orgId}/members/{userId}/roles`

The application-level roles this member holds inside this organization. These are different from the membership role: a membership role says what you may do *to the organization*, an application role says what you may do *in an application* the organization has enabled. Not paged.

An organization's application role reaches the `roles` claim of that application's tokens only through a live membership: the person's membership is active and not expired, the organization is active, and the organization's subscription to the application is enabled and not expired. **Changed in OI-231:** the token read checked only the role row, so a removed member, a member of a deactivated organization, or one whose subscription was switched off kept the role. A membership that lapses keeps its role rows, unused until it is extended or reactivated; only removal deletes them. The user page's "Held through organizations" list applies the same rule.

**Permission:** `org:permissions:read`

**Response (200):**

```json
[
  {
    "id": "f1a2b3c4-0000-0000-0000-000000000001",
    "applicationId": "8b1d9f20-1111-2222-3333-444455556666",
    "applicationCode": "CRM",
    "applicationName": "Customer Relationship Manager",
    "roleId": "a1b2c3d4-0000-0000-0000-000000000009",
    "roleCode": "editor",
    "roleName": "Content Editor",
    "assignedAt": "2026-02-01T09:00:00Z",
    "assignedBy": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
    "assignedByName": "John Doe",
    "expiresAt": null
  }
]
```

#### POST `/api/v1/organizations/{orgId}/members/{userId}/roles`

Give a member an application-level role inside this organization.

**Permission:** `org:permissions:manage`

**Request:**

```json
{
  "applicationId": "8b1d9f20-1111-2222-3333-444455556666",
  "roleId": "a1b2c3d4-0000-0000-0000-000000000009",
  "expiresAt": "2027-01-01T00:00:00Z"
}
```

`expiresAt` is optional; leaving it out makes the assignment permanent until removed.

**Response (201):** `OrganizationMemberAppRoleDto`, whose `id` is the row that holds the assignment.

**409 `Organization.AppRoleAlreadyAssigned`** only while the member holds the role validly (active, not expired). An expired or inactive assignment of the same role is re-assigned in place with the new terms, on its own row. The assignment is recorded in the audit log as `organization.app_role_assigned`.

The write checks the membership again under its own lock, so an assignment cannot outlive a removal that runs at the same time: when the removal wins, the answer is `404 Organization.NotMember` and nothing is written. Accepting an invitation that names an application role writes the role through the same update-or-insert, so an expired, switched-off or earlier row of that role is restored with the invitation's terms instead of failing (500). **Changed in OI-231.**

#### DELETE `/api/v1/organizations/{orgId}/members/{userId}/roles/{roleId}`

Take an application-level role away from a member. **The application is not in the route because it does not need to be** — a role belongs to exactly one application, so the role identifier determines it.

**Permission:** `org:permissions:manage`

**Response:** 204 No Content, when a row was removed, whatever its state: an expired role the member list still shows is removable. **404 `Organization.AppRoleNotAssigned`** when there was none, which is also the answer to the second of two removals sent at once. A removal is recorded in the audit log as `organization.app_role_removed`.

#### POST `/api/v1/organizations/{orgId}/members/{userId}/permissions`

Grant a member one permission directly, without a role. Use this for an exception; use roles for everything else.

**Permission:** `org:permissions:manage`

**Request:**

```json
{
  "applicationId": "8b1d9f20-1111-2222-3333-444455556666",
  "permissionId": "a1b2c3d4-0000-0000-0000-000000000001",
  "expiresAt": "2027-01-01T00:00:00Z"
}
```

**Response (201):**

```json
{
  "id": "9a8b7c6d-0000-0000-0000-000000000001",
  "applicationId": "8b1d9f20-1111-2222-3333-444455556666",
  "applicationCode": "CRM",
  "applicationName": "Customer Relationship Manager",
  "permissionId": "a1b2c3d4-0000-0000-0000-000000000001",
  "permissionCode": "crm:leads:read",
  "permissionName": "Read Leads",
  "grantedAt": "2026-03-12T10:00:00Z",
  "grantedBy": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "grantedByName": "John Doe",
  "expiresAt": "2027-01-01T00:00:00Z"
}
```

**There is no matching revoke endpoint for a directly granted organization permission.** Granting one is a one-way door through this API; removing it means removing the row another way. Prefer an `expiresAt`.

---

### 5.9 Invitations

**Base route:** `/api/v1/invitations`

This is the invitee's side of the flow that [5.8](#58-organizations) starts. Three endpoints, and which two you use depends on one thing: **whether the invited person already has an account.**

- **They have one:** they sign in, then call `POST /accept`.
- **They do not:** they call `POST /register`, which creates the account and accepts the invitation in a single step. They do not register through the ordinary registration endpoint first.

Either way, start with `POST /preview` to show them what they are being invited to — and to find out which of the two paths applies, from the `userExists` field.

**The token always travels in the request body, never in the address.** An address is written down by every server and proxy it passes; a body is not. The emailed link follows the same rule: it carries the token after `#`, the part of an address that a browser keeps to itself. A call without a token answers 400 with `Organization.InvitationTokenRequired`.

**The first two endpoints are anonymous, because possession of the emailed token is the credential.** Both carry the `login` rate-limit policy — 20 requests per 60 seconds per client IP address — so that the token space cannot be searched by brute force.

#### POST `/api/v1/invitations/preview`

Show what an invitation is for, before anyone accepts it.

**Auth:** Anonymous. Rate limit: `login`.

**Request:** `{ "token": "the-token-from-the-link" }`.

**Response (200).** Deliberately limited — it names the organization and the role, and nothing else about either:

```json
{
  "id": "d1e2f3a4-0000-0000-0000-000000000001",
  "organizationName": "Acme Corporation",
  "organizationLogoUrl": null,
  "email": "invitee@example.com",
  "roleName": "Organization Member",
  "invitedByName": "Jane Roe",
  "status": "Pending",
  "expiresAt": "2026-03-17T00:00:00Z",
  "isExpired": false,
  "isAlreadyMember": false,
  "userExists": true
}
```

**Two fields decide what your screen should do next.** `userExists` says whether an account already exists for the invited address: true means send them to sign in and then accept, false means send them to the register-through-invitation call. `isExpired` says whether the seven-day window has closed.

**`isAlreadyMember` is always `false`.** The field exists on the object and no code path ever sets it, so it tells you nothing — do not branch on it. If the person is already a member, the accept call says so instead, with the message code `Invitation.AlreadyMember`.
*In code:* `Auth/Auth.Application/Features/Organizations/GetInvitationByToken/GetInvitationByTokenQueryHandler.cs:53-66`.

An unknown or already-used token returns the error code `Organization.InvitationNotFoundByToken`.

#### POST `/api/v1/invitations/register`

Create an account through the invitation and join the organization in one call. This is the path for somebody who has never used the platform.

**Auth:** Anonymous. Rate limit: `login`.

**Request.** There is no email field — **the address comes from the invitation**, so an invitee cannot redirect the invitation to a different mailbox:

```json
{
  "token": "the-token-from-the-link",
  "password": "SecureP@ssw0rd!",
  "firstName": "Jane",
  "lastName": "Doe",
  "preferredLanguage": "en",
  "timeZone": "UTC"
}
```

`token`, `password`, `firstName` and `lastName` are required. `preferredLanguage` defaults to `en` and `timeZone` to `UTC`.

**Response (200).** Note this is 200, not 201:

```json
{
  "userId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "email": "invitee@example.com",
  "organizationName": "Acme Corporation",
  "roleName": "Organization Member",
  "message": "Account created and invitation accepted. Please sign in."
}
```

**The new account's email address is already confirmed, and no verification email is sent** — receiving the token at that address is what proves the mailbox belongs to them. **No tokens are returned here**, which is what the message means: the person must now sign in normally.
*In code:* `Auth/Auth_API/Modules/OrganizationManagement/Controllers/InvitationsController.cs:54-83`.

#### POST `/api/v1/invitations/accept`

Accept an invitation as somebody who is already signed in.

**Auth:** Authenticated. The token in the body identifies the invitation; the bearer token identifies who is accepting it.

**Request:** `{ "token": "the-token-from-the-link" }`.

**Response (200):**

```json
{
  "success": true,
  "organizationId": "7c9e6679-7425-40de-944b-e07fc1f90ae7",
  "organizationName": "Acme Corporation",
  "roleName": "Organization Member",
  "message": "Successfully joined the organization.",
  "messageCode": "Invitation.Joined"
}
```

There is no `role` field; the field is `roleName`.

**Accepting an invitation you have already accepted is a success, not an error.** The response comes back with `success: true` and the message code `Invitation.AlreadyMember` instead of `Invitation.Joined`, so a client that retries after a dropped connection does not have to treat the second attempt as a failure.

**`messageCode` is the field to branch on, and `message` is the field to display.** These two codes are two of only three places in the whole system where a success message is translated into the caller's language; everywhere else, success messages are plain English. [Section 4.11](#411-localization) explains the mechanism.
*In code:* `Auth/Auth.Application/Features/Organizations/AcceptInvitation/AcceptInvitationCommandHandler.cs:108-146`.

---

### 5.10 API Keys

**Base route:** `/api/v1/apikeys`

An API key is a long-lived secret string that a service uses to identify itself, instead of a person signing in. Each key belongs to one application.

**There are no per-key rate limits.** The fields `rateLimitPerMinute` and `rateLimitPerDay` were stored and enforced by nothing; since OI-128 PR B they are gone from the request, the list and the validation answer (their columns stay, unread). Throttle callers in the service that consumes the key. The sort keys `rateLimitPerMinute` and `rateLimitPerDay` are still accepted.

**A plain key looks like `ak_prod_<selector>_<secret><check>`.** The prefix depends on the `environment` you asked for: `production` gives `ak_prod_`, `staging` gives `ak_stag_`, `development` gives `ak_dev_`, and any other word gives `ak_othr_`. The selector is 16 random base62 characters, stored in clear, by which validation finds the key's one row; the secret is 32 random base62 characters; the check is 6 base62 characters of CRC32 over everything before it, so a mistyped key is refused before any lookup. Only an Argon2id hash of the whole key is stored, so the plain key exists in exactly one place after creation: wherever you put it. A key created before this format has no selector and no longer validates.
*In code:* `Auth/Auth.Domain/Services/ApiKeyFormat.cs`; `Auth/Auth.Infrastructure/Security/ApiKeyGenerator.cs`.

All five codes this area enforces are seeded, and the seeded `admin` role holds them through `apikeys:*`. See [Section 11](#11-permission-matrix).

#### GET `/api/v1/apikeys`

List API keys. **Not paged** — the response is a plain array.

**Permission:** `apikeys:read`

**Query parameters:**

| Parameter | Type | Default | Description |
|---|---|---|---|
| `applicationId` | Guid | not set | Narrow to one application. **Optional** — leaving it out returns every application's keys, which is what the console does so the page renders without waiting for a picker, and which also keeps the page usable for a caller who holds `apikeys:read` but not `applications:read` |
| `sortBy` | string | null | One of `name`, `description`, `keyPrefix`, `environment`, `rateLimitPerMinute`, `rateLimitPerDay`, `createdAt`, `expiresAt`, `lastUsedAt`, `revokedAt` |
| `sortDirection` | string | `Asc` | `Asc` or `Desc` |

**Response (200).** The key itself is not here and never will be — only its prefix:

```json
[
  {
    "id": "b2c3d4e5-0000-0000-0000-000000000001",
    "applicationId": "8b1d9f20-1111-2222-3333-444455556666",
    "applicationName": "Customer Relationship Manager",
    "name": "Production API Key",
    "description": "Main production key",
    "keyPrefix": "ak_prod_",
    "environment": "production",
    "createdAt": "2026-01-01T00:00:00Z",
    "createdBy": "00000000-0000-0000-0000-000000000001",
    "createdByName": "Platform Admin",
    "expiresAt": "2027-01-01T00:00:00Z",
    "lastUsedAt": "2026-03-12T14:30:00Z",
    "isRevoked": false,
    "scopes": ["crm:leads:read"]
  }
]
```

`scopes` lists the permission codes attached to the key.
*In code:* `Auth/Auth.Application/DTOs/ApiKeyDto.cs`.

#### POST `/api/v1/apikeys`

Create a key.

**Permission:** `apikeys:create`

**Request:**

```json
{
  "applicationId": "8b1d9f20-1111-2222-3333-444455556666",
  "name": "Production API Key",
  "description": "Main production key for the CRM integration",
  "environment": "production",
  "expiresAt": "2027-01-01T00:00:00Z",
  "permissionIds": ["a1b2c3d4-0000-0000-0000-000000000001"],
  "allowedIps": ["203.0.113.0/24"]
}
```

| Field | Required | Default if omitted | Notes |
|---|---|---|---|
| `applicationId` | yes | — | Must exist, or the call returns `Application.NotFound` |
| `name` | yes | — | Display name |
| `description` | no | null | Free text |
| `environment` | no | `"production"` | Up to 20 characters, the column's size. `production`, `staging` and `development` get their own segment; anything else gets `ak_othr_` |
| `expiresAt` | no | null (never expires) | Must be in the future |
| `permissionIds` | **yes, at least one** | — | The key's scopes: each an active permission of the key's own application, held by you. None is `ApiKey.ScopesRequired`; a platform code, another application's or an inactive permission is `ApiKey.ScopeNotForApplication`; an unknown id is `Permission.NotFound`; one you do not hold is `Permission.CannotGrantHigher`, and a key that would outlast your own authority is `Permission.CannotGrantBeyondOwnEnd`. The key and its scopes are written in one transaction |
| `allowedIps` | no | none (any address) | Up to 50 IPv4 or IPv6 addresses or CIDR ranges whose host bits are zero, normalized. Anything else is `ApiKey.AllowedIpInvalid`; a 51st is `ApiKey.AllowedIpsTooMany`. The application's SDK refuses the key from any other address |

**Response (201).** This is the only moment the plain key exists in a response. There is no `message` field — the four fields below are the whole body:

```json
{
  "id": "b2c3d4e5-0000-0000-0000-000000000001",
  "apiKey": "ak_prod_7Hq2mXc9LpA4vB1d_9fK2mQx7Ld3PvR8sT1uW4yZ6aB0cE5gHk3Zt9Q",
  "keyPrefix": "ak_prod_",
  "createdAt": "2026-03-12T10:00:00Z",
  "expiresAt": "2027-01-01T00:00:00Z"
}
```

**Store it now.** It cannot be recovered later, by anyone, including a platform administrator with the global `*` permission. If it is lost, rotate the key. The answer carries `Cache-Control: no-store`.

#### POST `/api/v1/apikeys/{id}/revoke`

Revoke a key immediately.

**Permission:** `apikeys:revoke`

**Request.** The body is optional; sending no body at all is valid:

```json
{
  "reason": "Compromised key detected"
}
```

**Response:** 204 No Content. Revoking a key that is already revoked returns 409 with the error code `ApiKey.AlreadyRevoked`.

#### POST `/api/v1/app/machine/apikeys/validate`

Check a key and get its metadata back: the call an application's server makes about a key it was handed (OI-128 PR B; the former `/api/v1/apikeys/validate`, which wanted a platform user holding `apikeys:validate`, is gone).

**Auth:** the application's machine token carrying `apikeys.validate`. Only the application's own keys are reported.

**Request:**

```json
{
  "apiKey": "ak_prod_7Hq2mXc9LpA4vB1d_9fK2mQx7Ld3PvR8sT1uW4yZ6aB0cE5gHk3Zt9Q"
}
```

**Response (200):**

```json
{
  "active": true,
  "apiKeyId": "b2c3d4e5-0000-0000-0000-000000000001",
  "applicationId": "8b1d9f20-1111-2222-3333-444455556666",
  "applicationCode": "CRM-WEB",
  "name": "Production API Key",
  "environment": "production",
  "scopes": ["crm:leads:read"],
  "allowedIps": ["203.0.113.0/24"]
}
```

**A key that does not validate is an error, not `active: false`.** An unknown, malformed, revoked or expired key, **and another application's key**, returns **400** with the error code `ApiKey.Invalid`, byte for byte the same answer. Another application's key is refused before any hash is computed and touches nothing.

**Validation costs one row and at most one Argon2id verify.** The key's selector names its row; an unknown selector costs no hash.

**A successful validation has a side effect:** the key's `lastUsedAt` is updated. Every answer carries `Cache-Control: no-store`.

#### POST `/api/v1/apikeys/{id}/rotate`

Issue a replacement key and put the old one on a timer, so a running service can be switched over without an outage.

**Permission:** `apikeys:rotate`

**Request.** Optional; omitting the body gives a 60-minute grace period:

```json
{
  "gracePeriodMinutes": 60
}
```

**What rotation actually does.** A new key is created with the same application, environment, rate-limit values, scopes and expiry as the old one, named `<old name> (rotated)`. The old key is not revoked — it is given an expiry `gracePeriodMinutes` from now, after which it stops working on its own. **A rotation never moves an expiry later:** when the old key's own comes before the end of the grace period, that one stays, and `oldKeyExpiresAt` and `message` give it.

**Response (200):**

```json
{
  "newApiKey": "ak_prod_Zx4Nm8Qr2Tv6Yb1Dc9Fg3Hj5Kl7Pw0S",
  "newApiKeyId": "c3d4e5f6-0000-0000-0000-000000000002",
  "newKeyPrefix": "ak_prod_",
  "oldKeyExpiresAt": "2026-03-12T15:30:00Z",
  "oldApiKeyId": "b2c3d4e5-0000-0000-0000-000000000001",
  "message": "New API key generated successfully. Old key will remain valid until 2026-03-12 15:30:00 UTC. Please update your applications to use the new key before the grace period ends.",
  "messageCode": "ApiKey.Rotated"
}
```

**This response is one of only three places in the system where a success message is translated into the caller's language.** `message` arrives already translated, with the old key's expiry substituted into it; `messageCode` is the stable identifier `ApiKey.Rotated` to branch on. Display `message`, never build your own sentence from `messageCode`.
*In code:* `Auth/Auth_API/Modules/ApiKeyManagement/Controllers/ApiKeysController.cs:158-166`.

Rotating a revoked key returns 409 with the error code `ApiKey.AlreadyRevoked`, and a key that has expired returns 409 with `ApiKey.CannotRotateExpired`: create a new key.

---

### 5.10b Webhook Keys

**Base route:** `/api/v1/webhookkeys`

A webhook key is a secret shared with one destination URL, so that the receiver can tell that a call really came from this system. It is shaped almost exactly like an API key — list, create, validate, revoke, rotate — with three differences worth knowing.

1. **It carries a `targetUrl`.** The key is bound to the address it signs for; an API key is not bound to any address.
2. **There are no rate-limit fields.** An API key has two that nothing enforces; a webhook key simply does not have them.
3. **The hash is HMAC-SHA256, not Argon2id.** That is why validation can look the key up directly by hash in one query, while validating an API key has to fetch every candidate sharing a prefix and verify them one by one.
*In code:* `Auth/Auth.Infrastructure/Security/WebhookKeyGenerator.cs`.

**Before you plan anything around this area, two honest warnings.**

**All four permission codes these endpoints require — `webhookkeys:read`, `webhookkeys:create`, `webhookkeys:revoke`, `webhookkeys:rotate` — are seeded** (and `webhookkeys:validate`, which no endpoint asks for since OI-128 PR B), and the seeded `admin` role holds them through `webhookkeys:*`. [Section 11](#11-permission-matrix) has the full picture.

**Creating or revoking a webhook key writes no audit-log entry.** The system publishes a `WebhookKeyCreatedEvent` and a `WebhookKeyRevokedEvent` when those things happen, and **no handler anywhere subscribes to either**, so nothing records them. An API key is different — it has an audit handler. If you rely on the audit trail for key lifecycle, this is a gap you must cover elsewhere.
*In code:* the events are published at `Auth/Auth.Application/Features/WebhookKeys/CreateWebhookKey/CreateWebhookKeyCommandHandler.cs:69` and `.../RevokeWebhookKey/RevokeWebhookKeyCommandHandler.cs:51`; no `INotificationHandler` implementation for either type exists in `Auth/Auth_API`.

#### GET `/api/v1/webhookkeys`

List webhook keys. **Not paged** — a plain array.

**Permission:** `webhookkeys:read`

**Query parameters:**

| Parameter | Type | Default | Description |
|---|---|---|---|
| `applicationId` | Guid | not set | Narrow to one application. Optional; leaving it out returns every application's keys, mirroring the API-keys endpoint so the two console pages behave identically |
| `sortBy` | string | null | One of `name`, `description`, `keyPrefix`, `targetUrl`, `environment`, `createdAt`, `expiresAt`, `lastUsedAt`, `revokedAt` |
| `sortDirection` | string | `Asc` | `Asc` or `Desc` |

**Response (200):**

```json
[
  {
    "id": "a7b8c9d0-0000-0000-0000-000000000001",
    "applicationId": "8b1d9f20-1111-2222-3333-444455556666",
    "applicationName": "Customer Relationship Manager",
    "name": "Order events",
    "description": "Signs order webhooks",
    "keyPrefix": "wk_prod_",
    "targetUrl": "https://crm.example.com/hooks/orders",
    "environment": "production",
    "createdAt": "2026-01-01T00:00:00Z",
    "createdBy": "00000000-0000-0000-0000-000000000001",
    "createdByName": "Platform Admin",
    "expiresAt": null,
    "lastUsedAt": "2026-03-12T14:30:00Z",
    "isRevoked": false
  }
]
```

There is no `scopes` array on a webhook key.
*In code:* `Auth/Auth.Application/DTOs/WebhookKeyDto.cs`.

#### POST `/api/v1/webhookkeys`

Create a webhook key.

**Permission:** `webhookkeys:create`

**Request:**

```json
{
  "applicationId": "8b1d9f20-1111-2222-3333-444455556666",
  "name": "Order events",
  "targetUrl": "https://crm.example.com/hooks/orders",
  "description": "Signs order webhooks",
  "environment": "production",
  "expiresAt": "2027-01-01T00:00:00Z"
}
```

| Field | Required | Default if omitted | Notes |
|---|---|---|---|
| `applicationId` | yes | — | Must exist, or the call returns `Application.NotFound` |
| `name` | yes | — | Display name |
| `targetUrl` | yes | — | Must be a valid absolute URL |
| `description` | no | null | Free text |
| `environment` | no | `"production"` | Up to 20 characters, the column's size. `production`, `staging` and `development` give the prefixes `wk_prod_`, `wk_stag_` and `wk_dev_`; anything else gives the bare `wk_` |
| `expiresAt` | no | null (never expires) | Must be in the future |

**Response (201).** The plain key appears here once and nowhere else. Note the field is `webhookKey`, not `apiKey`:

```json
{
  "id": "a7b8c9d0-0000-0000-0000-000000000001",
  "webhookKey": "wk_prod_4hT8nJ2kR6vY1bC5dF9gL3mP7qS0wX",
  "keyPrefix": "wk_prod_",
  "createdAt": "2026-03-12T10:00:00Z",
  "expiresAt": "2027-01-01T00:00:00Z"
}
```

#### POST `/api/v1/app/machine/webhookkeys/validate`

Check a webhook key and get its metadata back, as the application's own server (OI-128 PR B; the former `/api/v1/webhookkeys/validate` is gone).

**Auth:** the application's machine token carrying `webhookkeys.validate`.

**Request:**

```json
{
  "webhookKey": "wk_prod_4hT8nJ2kR6vY1bC5dF9gL3mP7qS0wX"
}
```

**Response (200):**

```json
{
  "active": true,
  "webhookKeyId": "a7b8c9d0-0000-0000-0000-000000000001",
  "applicationId": "8b1d9f20-1111-2222-3333-444455556666",
  "applicationCode": "CRM-WEB",
  "name": "Order events",
  "targetUrl": "https://crm.example.com/hooks/orders",
  "environment": "production"
}
```

**An unknown key, and another application's key, return 400 with the error code `WebhookKey.Invalid`**, not a body saying `active: false`. A successful validation updates the key's `lastUsedAt`; another application's key touches nothing.

#### POST `/api/v1/webhookkeys/{id}/revoke`

Revoke a webhook key immediately.

**Permission:** `webhookkeys:revoke`

**Request.** Optional; sending no body is valid:

```json
{
  "reason": "Endpoint decommissioned"
}
```

**Response:** 204 No Content. A key that is already revoked returns 409 with `WebhookKey.AlreadyRevoked`.

#### POST `/api/v1/webhookkeys/{id}/rotate`

Issue a replacement and give the old key a grace period.

**Permission:** `webhookkeys:rotate`

**Request.** Optional; omitting the body gives 60 minutes:

```json
{
  "gracePeriodMinutes": 60
}
```

The new key keeps the old one's application, target URL and environment, and is named `<old name> (rotated)`. **Passing `0` changes the behaviour**: no expiry is set on the old key at all, so it stays valid until you revoke it by hand — the response message says so.

**Response (200):**

```json
{
  "newWebhookKey": "wk_prod_8pQ3rV7yB2eH6kN0sU4xZ1cG5jM9tW",
  "newWebhookKeyId": "b8c9d0e1-0000-0000-0000-000000000002",
  "newKeyPrefix": "wk_prod_",
  "oldKeyExpiresAt": "2026-03-12T15:30:00Z",
  "oldWebhookKeyId": "a7b8c9d0-0000-0000-0000-000000000001",
  "message": "New webhook key created. Old key remains valid for 60 minutes."
}
```

Unlike the API-key rotation response, this `message` is **not** translated and there is no `messageCode`. Rotating a revoked key returns 403 with the error code `WebhookKey.Revoked`.

---

### 5.10c Machine Keys and the `client_credentials` Grant

An application's own server can authenticate as itself, with no user behind the call: it signs a short assertion with its **machine key** and exchanges it at the token endpoint for a five-minute **machine token** (OAuth 2.0 client credentials, RFC 6749 §4.4, with `private_key_jwt` client authentication, RFC 7523). Design: `docs/adr/0002-machine-clients.md`. The machine token opens the machine directory and, since OI-128 PR B, the three [machine credential checks](#machine-credential-checks--3-endpoints): API-key validation, webhook-key validation and introspection.

**Base route:** `/api/v1/applications/{applicationId}/machine-keys`. The three endpoints use the API-key permissions: a machine key is a credential of the same class.

#### GET `/api/v1/applications/{applicationId}/machine-keys`

Every key of the application, revoked ones included, newest first. Never any key material, not even the public key.

**Auth:** `apikeys:read`

**Response (200):**

```json
[
  {
    "id": "c1d2e3f4-0000-0000-0000-000000000001",
    "applicationId": "a1b2c3d4-0000-0000-0000-000000000001",
    "kid": "q0Wd9Ywm0y8Kx5pWQZ1tQ8e3Sx0cVd1Jg2mN4kq7rTU",
    "name": "Production server",
    "algorithm": "ES256",
    "createdAt": "2026-10-11T08:00:00Z",
    "createdBy": "e5f6a7b8-0000-0000-0000-000000000001",
    "lastUsedAt": null,
    "isRevoked": false,
    "revokedAt": null,
    "revokeReason": null
  }
]
```

An unknown or deleted application returns 404 with `Application.NotFound`.

#### POST `/api/v1/applications/{applicationId}/machine-keys`

Create a key. Without `publicKeyJwk` the server generates an ES256 (P-256) pair, stores the public half, and returns the private key **once** as PKCS#8 PEM (`Cache-Control: no-store`); it is never stored or logged. With `publicKeyJwk` it stores that public key, after checking it is `kty` `EC` on `crv` `P-256`, with `x` and `y` of a point on the curve, and no private member.

**Auth:** `apikeys:create`

**Request:**

```json
{ "name": "Production server", "publicKeyJwk": null, "purpose": "Machine" }
```

**Response (201):**

```json
{
  "id": "c1d2e3f4-0000-0000-0000-000000000001",
  "kid": "q0Wd9Ywm0y8Kx5pWQZ1tQ8e3Sx0cVd1Jg2mN4kq7rTU",
  "clientId": "my-app",
  "issuer": "https://localhost:5101",
  "tokenEndpoint": "https://localhost:5101/api/v1/auth/token",
  "algorithm": "ES256",
  "privateKeyPem": "-----BEGIN PRIVATE KEY-----\n...\n-----END PRIVATE KEY-----\n",
  "createdAt": "2026-10-11T08:00:00Z"
}
```

`kid` is the RFC 7638 thumbprint of the public key. `issuer` is the value the assertion's `aud` must carry. `privateKeyPem` is null for a pasted key. `purpose` (OI-171) is `Machine` (the default when absent: the key obtains machine tokens with `client_credentials`) or `SignIn` (a server-side web application's `authorization_code` and `refresh_token`); a key of one purpose is refused on the other's grants, and the answer and the key list carry it.

| Error code | Status | When |
|---|---|---|
| `MachineKey.InvalidPublicKey` | 400 | The pasted key is not a public P-256 JWK, carries a private member, or is already registered (one public key belongs to one application). |
| `MachineKey.LimitReached` | 409 | The application already has three active keys of this purpose. Revoke one first. |
| `MachineKey.PurposeInvalid` | 400 | `purpose` is neither `Machine` nor `SignIn`. |
| `Application.NotFound` | 404 | No such application. |

#### POST `/api/v1/applications/{applicationId}/machine-keys/{keyId}/revoke`

Revoke a key. It stops obtaining tokens at once; a token it already obtained stays valid until it expires, five minutes at most (machine tokens are not revocable one by one). Deleting the application revokes its machine keys too.

**Auth:** `apikeys:revoke` | **Response:** 204 No Content

| Error code | Status | When |
|---|---|---|
| `MachineKey.NotFound` | 404 | No such key, or a key of another application. |
| `MachineKey.AlreadyRevoked` | 409 | The key was revoked already. |

#### The `client_credentials` grant at POST `/api/v1/auth/token`

The token endpoint (§5.2) accepts a third grant. Form-encoded, anonymous, under the same `token` rate-limit policy as the other grants:

```text
grant_type=client_credentials
&client_assertion_type=urn:ietf:params:oauth:client-assertion-type:jwt-bearer
&client_assertion=<JWS signed with the machine key>
&client_id=my-app            (optional; must equal the assertion's iss when sent)
&scope=apikeys.validate      (optional; absent means every machine scope)
```

The assertion: header `alg` exactly `ES256`, `kid` the machine key's, `typ` absent, `JWT` or `client-authentication+jwt`; claims `iss` and `sub` both the application code, `aud` exactly the issuer (`Jwt:Issuer`, the discovery `issuer`) as the only value, `exp` at most five minutes ahead, `iat` and `nbf` not in the future, and a `jti` of at most 200 characters that has not been used before. Any failure answers `Auth.InvalidClient` (400); the log alone says which rule failed. An unknown scope answers `Auth.InvalidScope` (400).

**Response (200):**

```json
{
  "access_token": "eyJhbGciOiJSUzI1NiIsImtpZCI6...",
  "token_type": "Bearer",
  "expires_in": 300,
  "scope": "apikeys.validate webhookkeys.validate tokens.introspect"
}
```

No refresh token and no id token. The access token is a JWT with header `typ: at+jwt`, and claims `iss`, `sub` = `client_id` = the application code, `aud` = `urn:authsystem:machine`, `scope`, `jti`, `iat`, `exp`, and nothing else. Only the `MachineClient` bearer scheme accepts it; the platform scheme and UserInfo refuse it.

*In code:* `Auth/Auth_API/Modules/ApplicationManagement/Controllers/ApplicationMachineKeysController.cs`; `Auth/Auth.Application/Features/Authentication/ClientCredentials/ClientCredentialsCommandHandler.cs`; `Auth/Auth_API/Common/Authentication/AccessTokenValidation.cs` (`Machine`).

---

### 5.11 Audit Logs

**Base route:** `/api/v1/audit-logs`

A record of things that happened: who did what, to which record, from which address, and when.

**Outcome fields are stored, but older rows do not have them.** The table has `ActionType`, `IsSuccess`, `ErrorMessage` and `CorrelationId` columns. A row records whatever the code that wrote it supplied, and the API returns the stored values. Rows written before these columns were added hold NULL in all four:

1. **`isSuccess` is absent on those rows, not `true`.** NULL means the outcome was not recorded. The `isSuccess` filter is an equality test, so neither `true` nor `false` matches them. If you need failed sign-ins specifically, they are recorded separately and are reachable through `GET /api/v1/auth/login-history`.
2. **`actionType` is an empty string on those rows.** The `actionType` filter matches the stored value exactly. Group by `action` when you need every row, because `action` has always been a real column and holds values such as `user.login`, `password.changed` and `role.assigned`.
3. **`errorMessage` and `correlationId` are omitted when null**, because null properties are left out of every response in this API.

*In code:* the table is `Auth/Auth_DB/dbo/Tables/Security/AuditLogs.sql:29-32`; the filters are at `Auth/Auth.Infrastructure/Persistence/AuditLogRepository.cs:181-195`, and the row mapping, with the empty-string fallback for `ActionType`, at `:283-310`.

**Coverage is good but not universal.** Some operations write no audit row at all — creating or revoking a webhook key is the clearest example, because the events it publishes have no subscriber ([5.10b](#510b-webhook-keys)). Do not describe this log to an auditor as a complete record of every operation without checking the specific operation first.

**Both permission codes here — `auditlogs:read` and `auditlogs:export` — are seeded.** The seeded `admin` role holds both through `auditlogs:*`; the seeded `auditor` role holds `auditlogs:read` only, so it can read the log but not export it. See [Section 11](#11-permission-matrix).

#### GET `/api/v1/audit-logs`

Query the audit trail, paged.

**Permission:** `auditlogs:read`

**Query parameters.** Note the page-size default: **50 here, not the 20 every other list uses.**

| Parameter | Type | Default | What it does |
|---|---|---|---|
| `pageNumber` | integer | 1 | Which page |
| `pageSize` | integer | **50** | Between 1 and 100; outside that returns 400 |
| `userId` | Guid | not set | Exact match on the acting user |
| `applicationId` | Guid | not set | Exact match on the application |
| `action` | string | not set | **Substring** match, not exact — passing `login` matches `user.login` and `user.login.failed` alike |
| `fromDate` | date-time | not set | Entries at or after this moment |
| `toDate` | date-time | not set | Entries at or before this moment. Must be later than `fromDate`, or the call returns 400 |
| `actionType` | string | not set | Exact match on the stored action type. See below |
| `isSuccess` | boolean | not set | Exact match on the stored outcome. See below |
| `sortBy` | string | null | One of `action`, `entityType`, `timestamp`, `actor`, `userName`, `userEmail`, `applicationName`, `ipAddress`, `userAgent` |
| `sortDirection` | string | `Asc` | `Asc` or `Desc` |

**`actionType` and `isSuccess` filter on stored columns.** Both reach the repository's `WHERE` clause as equality tests. Rows written before those columns were added hold NULL, so they match neither `isSuccess` value and no `actionType`; they are returned only when the parameter is not sent.
*In code:* `Auth/Auth.Infrastructure/Persistence/AuditLogRepository.cs:181-195`.

**Response (200).** The array is called `logs`:

```json
{
  "logs": [
    {
      "id": "f0e1d2c3-0000-0000-0000-000000000001",
      "userId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
      "userName": "John Doe",
      "userEmail": "john@example.com",
      "actionType": "System",
      "action": "user.login",
      "entityType": "User",
      "entityId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
      "ipAddress": "203.0.113.24",
      "userAgent": "Mozilla/5.0 ...",
      "isSuccess": true,
      "timestamp": "2026-03-12T14:30:00Z"
    }
  ],
  "totalCount": 1500,
  "pageNumber": 1,
  "pageSize": 50,
  "totalPages": 30,
  "hasPreviousPage": false,
  "hasNextPage": true
}
```

`actionType` and `isSuccess` hold what the writer recorded; on rows older than those columns `actionType` is an empty string and `isSuccess` is absent. `userName`, `userEmail` and `applicationName` are looked up for you and are present when the referenced record still exists.

**Two real columns are not in this response.** The table stores `SessionId` — which sign-in session the action happened in — and `PerformedBy`, which can differ from `UserId`: an administrator changing somebody else's password is recorded with the subject in `UserId` and the administrator in `PerformedBy`. Neither field is on the object this API returns, so "who really did it" is only available by querying the database directly.
*In code:* `Auth/Auth_DB/dbo/Tables/Security/AuditLogs.sql:6,15`.

#### GET `/api/v1/audit-logs/{id}`

One entry, including the before-and-after values.

**Permission:** `auditlogs:read`

**Response (200):**

```json
{
  "id": "f0e1d2c3-0000-0000-0000-000000000001",
  "userId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "userName": "John Doe",
  "userEmail": "john@example.com",
  "actionType": "System",
  "action": "user.updated",
  "entityType": "User",
  "entityId": "7c9e6679-7425-40de-944b-e07fc1f90ae7",
  "oldValues": "{\"firstName\":\"John\"}",
  "newValues": "{\"firstName\":\"Jonathan\"}",
  "ipAddress": "203.0.113.24",
  "userAgent": "Mozilla/5.0 ...",
  "additionalData": "{\"note\":\"bulk import\"}",
  "isSuccess": true,
  "timestamp": "2026-03-12T14:30:00Z"
}
```

`oldValues`, `newValues` and `additionalData` are **strings containing JSON**, not nested objects — parse them a second time. `additionalData` is the table's `Details` column under a different name. `correlationId` appears only when the writer recorded one, because null properties are omitted.

#### GET `/api/v1/audit-logs/users/{userId}`

Everything recorded for one person, paged.

**Permission:** `auditlogs:read`

**Query parameters:** `pageNumber` (default 1), `pageSize` (**default 50**), `fromDate`, `toDate`, `sortBy` and `sortDirection` — the same sort allow-list as the main list.

**Response (200):** the same paged object, with its array called `logs`.

#### GET `/api/v1/audit-logs/entities/{entityType}/{entityId}`

Everything recorded against one record — for example every change ever made to one role. **Not paged**, so it returns the whole history in one array; be careful with a long-lived record.

**Permission:** `auditlogs:read`

**Path parameters:** `entityType` is the string stored in the column, such as `User`, `Role`, `Permission`, `Application`, `ApiKey` or `Session`. `entityId` is a GUID.

**Response (200):** an array of the same entry objects.

#### POST `/api/v1/audit-logs/export`

Download a filtered range as a file.

**Permission:** `auditlogs:export` — a separate, stronger code than reading.

**Request:**

```json
{
  "format": "csv",
  "userId": null,
  "applicationId": null,
  "action": "user.login",
  "fromDate": "2026-01-01T00:00:00Z",
  "toDate": "2026-03-12T23:59:59Z",
  "maxRecords": 10000,
  "sortBy": "timestamp",
  "sortDirection": "Desc"
}
```

| Field | Default | Notes |
|---|---|---|
| `format` | `"csv"` | **`csv` and `json` are the only values that produce a file.** The validator also lets the word `excel` through, but the handler then rejects it with the error code `AuditLog.InvalidExportFormat`. Do not send it |
| `maxRecords` | `10000` | Between 1 and 10000. If more rows match than this, the extra rows are dropped silently — the response is a complete file of truncated data, with only a server-side warning in the log |
| `userId`, `applicationId`, `action`, `fromDate`, `toDate` | not set | The same five filters that work on the list |
| `actionType`, `isSuccess` | not set | The same equality filters as the list |
| `sortBy`, `sortDirection` | null / `Asc` | Same allow-list as the list endpoint |

**Response:** the file itself, as a download. `text/csv` or `application/json`, named `audit_logs_<yyyyMMdd_HHmmss>.csv` or `.json`.

**The CSV is not the same data as the JSON.** The CSV has exactly ten fixed columns — `Id, Timestamp, UserId, UserEmail, ApplicationId, ApplicationName, Action, EntityType, EntityId, IpAddress` — and therefore **drops `oldValues`, `newValues` and `userAgent` entirely**. The JSON export keeps them. If the export is going to an auditor who needs to see what changed, choose `json`.
*In code:* `Auth/Auth.Application/Features/AuditLogs/ExportAuditLogs/ExportAuditLogsCommandHandler.cs:98-133`.

---

### 5.12 Secrets (Admin)

**Base route:** `/api/v1/admin/secrets`

**Prerequisites:** `SecretManagement:EnableAdminApi` must be `true` in configuration (keep it off except while provisioning), and requests must be made over HTTPS — `generate/*` and `import/*` carry private key material.

All endpoints require the `secrets.manage` permission. `generate/*` has the **system** mint a fresh key; `import/*` stores a value **you supply** (BYOK) and works only in Certificate/Dpapi mode.

#### GET `/api/v1/admin/secrets/status`

Get the status of all system secrets (no values exposed).

**Permission:** `secrets.manage`

**Response (200).** Every secret is reported inside one `secrets` map, keyed by name — there is no `…Configured` boolean per secret:

```json
{
  "secretFileExists": true,
  "secretFilePath": "C:\\Users\\you\\AppData\\Local\\AuthSystem\\Secrets\\secrets.dpapi",
  "lastModified": "2026-03-01T10:00:00Z",
  "machineName": "BUILD-01",
  "schemaVersion": 1,
  "secrets": {
    "JwtPrivateKeyPem": "Configured",
    "JwtPublicKeyPem": "NotConfigured",
    "RefreshTokenHmacKey": "Configured",
    "SmtpPassword": "NotConfigured",
    "GoogleClientSecret": "Configured",
    "GatewayToken": "Configured",
    "AccountDeletionIdentifierHmacKey": "Configured",
    "PasswordPepper": "NotConfigured",
    "ConnectionStrings.AuthDb": "NotConfigured",
    "Custom:ApiIntegrationKey": "Configured"
  }
}
```

**Each value in `secrets` is one of three words: `Configured`, `NotConfigured` or `Empty`.** `Empty` means the entry exists but holds only whitespace, which is a misconfiguration rather than an absence — it is worth telling apart from `NotConfigured` for exactly that reason. Any custom secret you have stored appears in the same map under the key `Custom:<name>`.

**When the secret file does not exist yet, the body is short and every secret reads `NotConfigured`.** `secretFileExists` is `false`, `lastModified`, `machineName` and `schemaVersion` are absent or zero, and the map lists the seven built-in names with no custom entries. That is the normal state of a fresh installation, not a fault.

**No value is ever returned, in any state.** The map reports only whether something is there.
*In code:* `Auth/Auth.Infrastructure/Security/DpapiSecretService.cs:370-416`; the shape is `SecretStatusResult` in `Auth/Auth.Application/Interfaces/IDpapiSecretService.cs:189-219`.

#### Six of these endpoints refuse to run until you have confirmed the operation by email

**Rotating or replacing a key is a ceremony in three steps, and the endpoint that does the work is the last of them.** The six destructive endpoints — `generate/rsa`, `generate/hmac`, `generate/gateway-token`, `import/rsa`, `import/hmac` and `import/gateway-token` — the five HMAC keyring changes and the four signing keyring changes each require a body naming a confirmation you have already answered:

```json
{
  "challengeId": "6f2c1e40-0000-0000-0000-000000000001"
}
```

Send one of them without that field, or with an identifier that was never confirmed, and the call returns **403** with the error code `Secret.ChallengeNotApproved`. The three steps are:

1. **Raise the confirmation.** `POST /api/v1/admin/secrets/challenges`, naming the operation you intend to run. A six-digit code is emailed to the confirmed email address of the account making the request — not to a shared operations mailbox.
2. **Answer it.** `POST /api/v1/admin/secrets/challenges/{challengeId}/verify` with that code. The reply states what the operation is about to break, counted in people rather than in rows, and opens an approval window of **five minutes**.
3. **Run the operation** inside that window, sending the same `challengeId`. The approval is spent on use, so a second call carrying the same identifier is refused.

**One approval authorises exactly one operation, and for the three import calls it is bound to the exact key material as well.** That is why raising a confirmation for an import also takes the key you are about to import: the approval is tied to a digest of those bytes. An approval obtained for the operation with the smallest consequences — the gateway token, which invalidates nobody's credentials — therefore cannot be spent on the one with the largest, the refresh-token key that signs everybody out. Reusing an approval across operations, across administrators, or with different key material all fail the same way, with `Secret.ChallengeNotApproved`.
*In code:* `Auth/Auth.Application/Features/Secrets/Common/SecretOperationChallengeService.cs`; the operation names are the members of `Auth/Auth.Domain/Enums/SecretOperation.cs`.

**In development, where `Email:Enabled` is `false` by default, no email is sent and the code goes to the log instead** — at Warning level, in a line beginning `Email disabled - Secret operation confirmation code`. That fallback is gated on the environment as well as on the setting, so an operator who turns email off in production does not start writing this code into a production log file.
*In code:* `Auth/Auth.Application/Features/Secrets/Common/SecretOperationChallengeService.cs:117-127`.

#### POST `/api/v1/admin/secrets/challenges`

Ask for a confirmation code for one destructive operation. **This call rotates nothing.**

**Permission:** `secrets.manage`

**Rate limited:** the `login` policy — 20 requests per 60 seconds per client address. A second, per-administrator limit also applies: at most `Email:MaxOtpRequestsPerWindow` (shipped as **3**) codes within `Email:RateLimitWindowSeconds` (shipped as **60**), after which the call returns 403 `Secret.TooManyChallengeRequests`.

**Request:**

```json
{
  "operation": "GenerateRsaKey"
}
```

| Field | Required | Notes |
|---|---|---|
| `operation` | yes | One of `GenerateRsaKey`, `GenerateHmacKey`, `GenerateGatewayToken`, `ImportRsaKey`, `ImportHmacKey`, `ImportGatewayToken`, spelled exactly like that — enumerated values travel as their names |
| `value` | only for the three `Import…` operations | The key material you are going to import, in the same format the matching import endpoint takes. Omit it for the three `Generate…` operations, where binding a payload would make the digest a constant |
| `keyringAction` | for an HMAC keyring change | One of `Stage`, `StageImport`, `Promote`, `PromoteEmergency`, `DiscardNext`, `Reinstate`, `Retire`. The operation is `ImportHmacKey` for `StageImport` (with `value`) and `GenerateHmacKey` for the others. The approval is bound to the action and to the key the secrets file names for it, so it cannot be spent on another action, or on a key staged after it. Without it, `GenerateHmacKey` and `ImportHmacKey` confirm the emergency aliases |
| `keyId` | for `Reinstate` and `Retire` | The key the change names. The other actions take their key from the secrets file, never from the request |

**Response (200).** The address is masked and the code itself is never in the body:

```json
{
  "challengeId": "6f2c1e40-0000-0000-0000-000000000001",
  "expiresAt": "2026-03-12T10:05:00Z",
  "maskedEmail": "a***n@company.com"
}
```

`expiresAt` is `Email:OtpExpirationMinutes` — shipped as **5 minutes** — after the request. Raising a new confirmation invalidates every outstanding one for the same administrator, so a guesser never has more than one live target.

**Failures worth planning for:**

| Error code | Status | When |
|---|---|---|
| `Secret.ChallengeRecipientUnavailable` | 409 | The requesting account has no confirmed email address, so there is nowhere to send a code |
| `Secret.TooManyChallengeRequests` | 403 | More codes were asked for than the per-administrator window allows |
| `Secret.ImportNotSupportedInPlainText` | 409 | An `Import…` operation was named while `SecretManagement:StorageMode` is `PlainText`. It is refused here, before a code is wasted on an operation that cannot run |
| `Secret.ChallengeEmailFailed` | 500 | The code could not be sent. Nothing was rotated |

#### POST `/api/v1/admin/secrets/challenges/{challengeId}/verify`

Answer a confirmation with the emailed code, and see what the operation would cost before you run it.

**Permission:** `secrets.manage` · **Rate limited:** the `login` policy

**Request:**

```json
{
  "code": "418302"
}
```

For an HMAC keyring change, repeat `keyringAction`, `keyId` and, for `StageImport`, `value`: the reply is costed for that action, and a claim that does not match the confirmation returns `Secret.ChallengeNotApproved`.

**Five attempts are allowed per confirmation, and every failure returns the same error** — `Secret.InvalidChallengeCode`, status 400 — whether the code was wrong, the confirmation had expired, it belonged to a different administrator, or the identifier does not exist at all. The response deliberately does not tell you which.

**Response (200).** The approval window opens now, and this is the last thing you see before the operation runs:

```json
{
  "operation": "GenerateHmacKey",
  "approvalExpiresAt": "2026-03-12T10:07:30Z",
  "affectedUsers": 412,
  "details": [
    { "code": "usersSignedOut", "count": 412 },
    { "code": "usersWithSsoSessions", "count": 96 },
    { "code": "pendingPasswordResets", "count": 3 },
    { "code": "pendingTwoFactorChallenges", "count": 1 },
    { "code": "activeWebhookKeys", "count": 7 }
  ],
  "requiresApiRestart": true,
  "requiresGatewayReconfiguration": false
}
```

**The `details` array holds only the consequences that are real for the operation you named, and the three keys break genuinely different things.** Switch on the `code` values; they are a fixed vocabulary.

| Operation | `affectedUsers` counts | `details` entries | Also true |
|---|---|---|---|
| `GenerateRsaKey`, `ImportRsaKey` | People holding a live session | `usersWithLiveAccessTokens`, `usersWithActiveSessions` | Forces a token refresh but signs **nobody** out — refresh tokens are opaque and unsigned |
| `GenerateHmacKey`, `ImportHmacKey` without `keyringAction`, or with `PromoteEmergency` | People holding a live refresh token | `usersSignedOut`, `usersWithSsoSessions`, `pendingPasswordResets`, `pendingInvitations`, `pendingTwoFactorChallenges`, `pendingEmailCodes`, `pendingRegistrations`, `pendingAuthorizations`, `webhookKeysInGrace` | The one that signs everybody out. The same key fingerprints every one of these, so all stop working now, except webhook keys, which keep validating for 90 days and are re-fingerprinted on their next use |
| Keyring `Stage`, `StageImport`, `DiscardNext` | Nobody | none | A staged key only verifies, and a discarded one never issued |
| Keyring `Promote`, `Reinstate` | People whose refresh token outlives the overlap window | `usersBeyondOverlap`, `ssoSessionsBeyondOverlap` | The old key keeps verifying until the last refresh token and SSO session alive now expires, for at most 30 days. Only a session that outlives that (possible only with lifetimes above 30 days) signs in again: an SSO session is never re-fingerprinted, and a refresh token only when it rotates |
| Keyring `Retire` | People holding a live refresh token still under that key | the same eight as the emergency, without webhook keys | Whatever the key still verifies stops. Refused while webhook keys stored under it are in their grace |
| `GenerateGatewayToken`, `ImportGatewayToken` | People holding a live session | `usersWithActiveSessions` | Invalidates no user credential at all. `requiresGatewayReconfiguration` is `true`: until the gateway carries the same value, every proxied request is rejected — an outage, not a credential loss |

**`requiresApiRestart` is `true` for the RSA key and the gateway token**, because the running process captured the old key when it started: nothing changes for users until the API is recycled, and the counts above describe what happens then, not now. **It is `false` for every HMAC change**: the process that saves the keyring swaps to the saved ring at once, so the counts describe what happens now. Another API process sharing the file keeps its old ring until it is recycled — at once after an emergency, or it keeps accepting the leaked keys — and logs `keyring.process-ring` at Critical meanwhile.
*In code:* `Auth/Auth.Application/Features/Secrets/Common/SecretRotationImpact.cs`.

#### POST `/api/v1/admin/secrets/generate/rsa`

Generate a new RSA key pair (replaces existing). Since the signing keyring (S12) this is an alias, kept until SUNSET(S12): it stages a generated key and promotes it as an emergency in one change, effective when the API restarts, as before; the old key becomes a compromised record. A rotation that signs nobody out is `keyring/rsa/stage`, a restart, then `keyring/rsa/promote` 24 hours later (see the deployment guide, *Rotating the signing key without signing anyone out*).

**Permission:** `secrets.manage`

**Response (200):**

```json
{
  "publicKey": "-----BEGIN PUBLIC KEY-----\nMIIBIjAN...",
  "message": "RSA key pair generated. WARNING: All existing access tokens are now invalid."
}
```

> **Warning:** Regenerating RSA keys invalidates ALL active access tokens. All users will need to refresh their tokens.

#### POST `/api/v1/admin/secrets/generate/hmac`

An emergency rotation of the HMAC key: a fresh key issues at once, and every key the keyring held is marked compromised. Kept for scripts and for consoles loaded before the keyring; the routine rotation is the keyring's stage and promote, below.

**Permission:** `secrets.manage`

**Response (200):**

```json
{
  "message": "HMAC key replaced in an emergency rotation. Everything fingerprinted under the old keys stops working now: users sign in again, and pending links and codes must be requested again. Webhook keys keep working for 90 days and are re-fingerprinted on their next use."
}
```

> **Warning:** everyone signs in again, and every pending link and emailed code stops working. Use it for a leaked key; otherwise stage and promote.

#### POST `/api/v1/admin/secrets/generate/gateway-token`

Generate a new gateway token.

**Permission:** `secrets.manage`

**Response (200):**

```json
{
  "message": "Gateway token generated. Update the API Gateway configuration to use the new token."
}
```

> **Important:** After regeneration, the API Gateway must be restarted to pick up the new token.

#### POST `/api/v1/admin/secrets/import/rsa`

Import a caller-supplied RSA **private** key for JWT signing (bring-your-own-keys). The matching public key is derived and stored automatically. Since the signing keyring (S12) this is an alias, kept until SUNSET(S12): a staged import of the key and its emergency promote, effective when the API restarts. A key the keyring holds or once held is refused with `409 Secret.KeyringKeyReferenced` before your code is spent.

**Permission:** `secrets.manage`

**Request:**

```json
{
  "value": "-----BEGIN PRIVATE KEY-----\nMIIEvg...\n-----END PRIVATE KEY-----"
}
```

> Supply the PEM (PKCS#8 or PKCS#1, ≥ 2048-bit) with newlines JSON-escaped as `\n`.

**Response (200):**

```json
{
  "success": true,
  "message": "RSA signing key imported successfully. All existing access tokens are now invalid. Users must re-authenticate.",
  "publicKeyPem": "-----BEGIN PUBLIC KEY-----\n..."
}
```

> **Storage-mode requirement:** `import/*` works only in **Certificate** or **Dpapi** mode. In **PlainText** mode it returns `409 Secret.ImportNotSupportedInPlainText` — edit the keys directly in `appsettings.Production.json` instead. Importing **replaces** the current key; re-importing the *same* value is a safe no-op for live tokens.

#### POST `/api/v1/admin/secrets/import/hmac`

An emergency rotation to a caller-supplied HMAC key (BYOK): the same effect as `generate/hmac`, with your key. To bring your own key without signing anyone out, stage it instead (`keyring/hmac/stage` with `value`).

**Permission:** `secrets.manage`

**Request:**

```json
{
  "value": "<base64-encoded key, >= 32 bytes>"
}
```

**Response (200):**

```json
{
  "success": true,
  "message": "HMAC key imported in an emergency rotation. Everything fingerprinted under the old keys stops working now: users sign in again, and pending links and codes must be requested again. Webhook keys keep working for 90 days and are re-fingerprinted on their next use."
}
```

> Certificate/Dpapi mode only (`409` in PlainText). A key the keyring holds, or once held (retired or discarded), is refused with `Secret.InvalidKeyMaterial` before the confirmation is spent.

#### The HMAC keyring: GET `keyring` and POST `keyring/hmac/*`

**A scheduled rotation of the HMAC key signs nobody out.** Stage a key (`POST keyring/hmac/stage`, body `{ "challengeId", "value" }`, `value` null to generate one): it verifies and issues nothing. Promote it (`POST keyring/hmac/promote`, `{ "challengeId", "emergency": false }`): it issues from then on, and the old key keeps verifying through its overlap window. `discard-next` removes a staged key; `reinstate/{id}` makes an older key issue again (the rollback of a promote); `retire/{id}` removes an older key from the file and from `secrets.dpapi.bak`. Each answers the keyring, as `GET keyring` does: every key's id, state (`Current`, `Next`, `Previous`), dates, whether it is compromised, its webhook keys, and whether this process holds it. Never the material.

| Error code | Status | When |
|---|---|---|
| `Secret.KeyringNoNextKey` | 409 | A promote or a discard with no staged key, a promote while this process has not loaded the staged key, or a promote of a staged signing key published more than 30 days ago |
| `Secret.KeyringKeyNotFound` | 409 | A reinstate or retire of a key that is unknown, current or staged; for a reinstate, also a key marked compromised or past its window |
| `Secret.KeyringKeyReferenced` | 409 | A retire while webhook keys stored under the key are in their grace |
| `Secret.KeyringUnavailable` | 409 | The deployment does not keep its secrets in the encrypted file (PlainText mode), so it has no keyring to change |
| `Secret.KeyringFileInconsistent` | 409 | The secrets file no longer holds a key this process still verifies under (another API process retired it: restart this one), or its keyring does not read as one any change could have written. The server's state, not the request's |
| `Secret.InvalidKeyMaterial` | 400 | Supplied key material that is not valid, or that the keyring holds or once held: a retired or discarded key is never taken back, and the message names it and whether it was compromised |

The operator's procedure (backups, the admin-API switch, rollback, the emergency) is in [PRODUCTION_DEPLOYMENT_GUIDE.md](PRODUCTION_DEPLOYMENT_GUIDE.md#rotating-the-hmac-key-without-signing-anyone-out).
*In code:* `Auth/Auth_API/Modules/Administration/Controllers/SecretsController.cs`; `Auth/Auth.Application/Features/Secrets/Common/HmacKeyringChangeService.cs`; `Auth/Auth.Application/Security/Keyring/HmacKeyringTransitions.cs`.

#### POST `/api/v1/admin/secrets/import/gateway-token`

Import a caller-supplied gateway token for inter-service authentication (BYOK).

**Permission:** `secrets.manage`

**Request:**

```json
{
  "value": "<gateway token, >= 16 chars>"
}
```

**Response (200):**

```json
{
  "success": true,
  "message": "Gateway token imported successfully. Update the API Gateway configuration with the same token."
}
```

> Certificate/Dpapi mode only (`409` in PlainText). The API Gateway must be configured with the same token.

#### PUT `/api/v1/admin/secrets/smtp-password`

Move the mail-server password into the encrypted secrets file, where it overrides `Email:Password` from configuration.

**Permission:** `secrets.manage`

**No confirmation code is required here, unlike the six rotations above.** The reason is circular dependency: the confirmation code is delivered by email, so demanding one before you may repair a broken mail password would mean the code can only arrive after the fix it was meant to authorise.

**Request:**

```json
{
  "value": "the-smtp-password"
}
```

`value` must not be empty and must be 512 characters or fewer. Nothing else about it is checked — a mail provider may allow any character set, so a stricter rule would reject valid passwords. You prove it works by restarting and then calling `POST /api/v1/admin/system-settings/email/test` ([5.22](#522-system-settings)).

**Response:** 204 No Content. **The new value takes effect on the next API restart**, not immediately.

**Failures:** 400 if the value is missing or too long; **409 `Secret.SetNotSupportedInPlainText`** when `SecretManagement:StorageMode` is `PlainText`, because in that mode there is no encrypted file to write to — supply the password through configuration or an environment variable instead.

#### PUT and DELETE `/api/v1/admin/secrets/google-client-secret`

Set, replace or remove Google's OAuth client secret in the encrypted secrets file, where it becomes `ExternalAuth:Google:ClientSecret`: the server's half of the Google sign-in's code exchange.

**Permission:** `secrets.manage`. **No confirmation code**, as for the SMTP password: the value is Google's, transcribed here, and a wrong one only makes the Google sign-in fail (`ExternalAuth.ProviderNotConfigured`, with Google's reason in the API log) until it is corrected.

**Request (PUT):** `{ "value": "GOCSPX-..." }`, not empty and at most 512 characters. DELETE takes no body.

**Response:** 204 No Content. **It takes effect on the next API restart**: the secrets file is read into configuration at startup. The status endpoint reports `GoogleClientSecret` as `Configured` or `NotConfigured`, never the value. **Failures:** 400 for a missing or over-long value; **409 `Secret.SetNotSupportedInPlainText`** in PlainText mode (Development keeps it in `appsettings.Development.local.json`).

#### PUT `/api/v1/admin/secrets/connection-string`

Move the database connection string into the encrypted secrets file, where it overrides `ConnectionStrings:AuthDb` — including the environment variables supplied by `web.config` on a deployed server.

**Permission:** `secrets.manage`

**Request:**

```json
{
  "value": "Data Source=db.internal;Initial Catalog=AuthSystem;User ID=authapi;Password=REPLACE_ME;TrustServerCertificate=True",
  "forceSave": false
}
```

| Field | Required | Notes |
|---|---|---|
| `value` | yes | The complete connection string. Maximum 2,048 characters |
| `forceSave` | no, defaults to `false` | Store the value even though no connection could be opened with it |

**The value is probed before it is stored, and the two failure shapes mean different things.**

- **It cannot be parsed** → 400 `Secret.ConnectionStringMalformed`. Nothing is stored, and `forceSave` will not help.
- **It parses but no connection opens** → 400 `Secret.ConnectionStringUnreachable`. Nothing is stored on this attempt. Resubmitting the same value with `"forceSave": true` stores it anyway.

**`forceSave` exists for one legitimate case: staging a database password that has not been switched over at the server yet.** Storing a string you cannot connect with is otherwise a mistake, so the endpoint makes you say so twice.

**Response:** 204 No Content. **Takes effect on the next API restart.** In `PlainText` storage mode it returns 409 `Secret.SetNotSupportedInPlainText`, exactly as the SMTP password does.
*In code:* `Auth/Auth.Application/Features/Secrets/SetConnectionString/SetConnectionStringCommandHandler.cs`.

#### PUT `/api/v1/admin/secrets/custom/{key}`

Set a custom secret value.

**Permission:** `secrets.manage`

**Path parameter:** `key` — Alphanumeric characters, underscores, and dots only (max 100 chars)

**Request:**

```json
{
  "value": "my-secret-value"
}
```

**Response:** 204 No Content

> Custom secrets are stored under the `Custom:` namespace (e.g., `Custom:my.api.key`).

#### DELETE `/api/v1/admin/secrets/custom/{key}`

Delete a custom secret.

**Permission:** `secrets.manage`

**Response:** 204 No Content

---

### 5.13 Dashboard

**Base route:** `/api/v1/dashboard`

These six endpoints answer the questions the console's home screen asks: how many people have accounts, how sign-in is going, what the audit trail looks like, how sessions are behaving, which applications are busy, and which keys are about to expire.

**Every figure is computed in the database, across the whole table.** You cannot reproduce them by reading a page of a list endpoint and counting in the client, because a page is a sample. That is the entire reason this area exists.

| Method | Path | What it does | Permission |
|---|---|---|---|
| GET | `/api/v1/dashboard/user-stats` | Totals, the status mix, sign-ups per day, the activation funnel, dormancy, and the ten largest organizations | `users:read` |
| GET | `/api/v1/dashboard/auth-stats` | Sign-in outcomes, daily active users, failure reasons, lockouts and the addresses failing most often | `auditlogs:read` |
| GET | `/api/v1/dashboard/audit-stats` | Audit totals with a daily series and breakdowns by action and entity type | `auditlogs:read` |
| GET | `/api/v1/dashboard/session-stats` | Session and refresh-token hygiene | `auditlogs:read` |
| GET | `/api/v1/dashboard/app-activity` | Activity per application, and which organizations have enabled which application | `applications:read` |
| GET | `/api/v1/dashboard/credential-stats` | Which API keys and webhook keys expire soon | Authenticated, no permission code — see below |

**Three query parameters shape the answer, and the two windows point in opposite directions.** IANA is the Internet Assigned Numbers Authority, whose time-zone identifiers look like `Europe/Istanbul`.

| Parameter | Which endpoints | Default | Range | Meaning |
|---|---|---|---|---|
| `days` | the first five | `30` | 1 to 90; outside it returns **400** | A window that runs **backwards** from now |
| `timeZone` | `user-stats`, `auth-stats`, `audit-stats` only | `"UTC"` | Any IANA identifier, such as `Europe/Istanbul`; an unrecognised or empty one returns **400** | Where the day boundaries are cut for the per-day series |
| `horizonDays` | `credential-stats` only | `14` | 1 to 365; outside it returns **400** | A window that runs **forwards**, because an expiry date is in the future |

**`credential-stats` deliberately carries no permission attribute, and that is not an oversight.** The two credential families it reports are gated by two different codes — `apikeys:read` and `webhookkeys:read` — and the attribute accepts only one. So the check moved inside: a family the caller may not read comes back **`null` rather than `0`**, because zero would assert that nothing is expiring, and this response is not entitled to make that claim when it was not allowed to look.
*In code:* `Auth/Auth_API/Modules/Dashboard/Controllers/DashboardController.cs:148-166`.

**All five permission codes used by this area — `users:read`, `auditlogs:read`, `applications:read`, `apikeys:read`, `webhookkeys:read` — are seeded, and the seeded `admin` role holds all five.** [Section 11](#11-permission-matrix) lists who holds what.

#### GET `/api/v1/dashboard/user-stats`

The first call most people make, because it is what the console's home page loads.

**Permission:** `users:read`

**Query parameters:**

| Parameter | Type | Default | Description |
|---|---|---|---|
| `days` | integer | `30` | Trailing window, 1 to 90 |
| `timeZone` | string | `"UTC"` | IANA identifier used to cut the day buckets in `signupsPerDay` |

**Response (200):**

```json
{
  "days": 30,
  "totalUsers": 1284,
  "byStatus": [
    { "status": 1, "count": 1180 },
    { "status": 2, "count": 61 },
    { "status": 3, "count": 12 },
    { "status": 4, "count": 31 }
  ],
  "activeUsers": 1180,
  "mfaEnabled": 214,
  "newInWindow": 96,
  "signupsPerDay": [
    { "date": "2026-03-10T00:00:00Z", "count": 4 },
    { "date": "2026-03-11T00:00:00Z", "count": 7 }
  ],
  "cohortCreated": 96,
  "cohortEmailConfirmed": 74,
  "cohortLoggedIn": 61,
  "dormantOver30Days": 302,
  "dormantOver60Days": 188,
  "dormantOver90Days": 121,
  "neverLoggedIn": 44,
  "usersByOrganization": [
    {
      "organizationId": "9f8e7d6c-0000-0000-0000-000000000001",
      "organizationName": "Acme Corporation",
      "isAutoCreated": false,
      "count": 42
    }
  ],
  "totalActiveMemberships": 1310
}
```

**Five things about this body will surprise you if nobody says them.**

1. **`status` is a number here, not a name.** Everywhere else in this API a user's status is the string `"Active"`. In this one array it is the raw stored byte: **1 Active, 2 Inactive, 3 Locked, 4 Pending**. The field is a byte rather than the enumerated type, so the name converter never sees it.
2. **`date` in `signupsPerDay` is a calendar day in the time zone you asked for, but it is still written with a trailing `Z`** like every other timestamp in this API. Do not convert it a second time — `2026-03-10T00:00:00Z` here means "the 10th of March, in `Europe/Istanbul`", not midnight UTC.
3. **`cohortCreated` and `newInWindow` are the same number**, read from the same expression. The three `cohort*` values are a funnel over the people created inside the window — created, then confirmed their email, then signed in at least once — so they can only decrease.
4. **`mfaEnabled`, the three `dormantOver*` counts and `neverLoggedIn` are counted among Active accounts only**, while `totalUsers` and `byStatus` count every status. A "dormant" account is one whose last sign-in, or its creation date if it never signed in, is older than the stated number of days.
5. **`usersByOrganization` is the ten largest organizations by active membership, never the whole list.** `totalActiveMemberships` is the denominator, so the console can render an "other" slice. Soft-deleted users are excluded from every count on this endpoint.

*In code:* `Auth/Auth.Infrastructure/Persistence/DashboardStatsRepository.cs:30-107`.

---

### 5.14 Notification Templates

**Base route:** `/api/v1/notification-templates`

**Every word this system emails lives in the database, not in the code**, and these endpoints are how it is edited, translated, previewed and published without a redeployment. [4.10](#410-how-a-notification-becomes-an-email) describes what happens after a message is sent; this section is the editing side of the same system. In the console it is **Notifications → Templates**.

**One template is one notification type, on one channel, for one application or for the whole platform**, and it holds a history of versions. Two pointers decide what happens: a published version, which is what actually gets sent, and a draft, which is what you are editing. A draft is never sent to anyone.

| Method | Path | What it does | Permission |
|---|---|---|---|
| GET | `/api/v1/notification-templates` | Paged template list | `notification-templates:read` |
| GET | `/api/v1/notification-templates/summary` | Counts and what is currently published, for the section overview page | `notification-templates:read` |
| GET | `/api/v1/notification-templates/{id}` | One template with its versions and translations — the editor view | `notification-templates:read` |
| GET | `/api/v1/notification-templates/{id}/versions/{versionId}` | One historical version's translations | `notification-templates:read` |
| POST | `/api/v1/notification-templates` | Create a template as an empty draft, version 1. Returns **201** | `notification-templates:manage` |
| PUT | `/api/v1/notification-templates/{id}/draft` | Save draft edits | `notification-templates:manage` |
| DELETE | `/api/v1/notification-templates/{id}/draft` | Discard the draft. Returns **200 with the template**, not 204 | `notification-templates:manage` |
| POST | `/api/v1/notification-templates/{id}/publish` | Make the draft the published version | `notification-templates:publish` |
| POST | `/api/v1/notification-templates/{id}/unpublish` | Stop sending this template | `notification-templates:publish` |
| POST | `/api/v1/notification-templates/{id}/rollback` | Point the published version back at an earlier one | `notification-templates:publish` |
| POST | `/api/v1/notification-templates/{id}/versions/{versionId}/restore-draft` | Copy an old version into a new draft | `notification-templates:manage` |
| DELETE | `/api/v1/notification-templates/{id}` | Delete the template and its whole history. Returns 204 | `notification-templates:manage` |
| POST | `/api/v1/notification-templates/preview` | Render an editor buffer on the server, without saving anything | `notification-templates:read` |
| POST | `/api/v1/notification-templates/{id}/test-send` | Send one rendered test message. Returns 204. To anybody but the caller's own confirmed address it needs [a recent proof](#what-an-administrator-proves-first-what-is-recorded-and-who-is-told) | `notification-templates:manage` |

**Four behaviours are easy to get wrong from the endpoint names alone.**

1. **Publishing moves a pointer; it copies nothing and deletes nothing.** The previously published version stays in the history, which is what makes rollback instant and lossless. Publishing also clears the draft pointer, so the draft you published is now the published version and there is no draft any more.
2. **All languages of a version publish together.** There is one pointer per template, not one per language, so you cannot publish the French text while holding back the Arabic.
3. **Saving a draft and publishing a draft both run the text through the renderer first.** Saving rejects a syntax error. Publishing goes further: it renders every language against the type's sample data with unknown variables treated as failures, and a single bad language blocks the publish for all of them, with the failing language named in the error.
4. **Publishing requires a translation in the template's own default language.** Without it the operation is refused.

*In code:* `Auth/Auth.Domain/Entities/NotificationTemplate.cs`; the publish gate is `Auth/Auth.Application/Features/Notifications/PublishNotificationTemplate/PublishNotificationTemplateCommandHandler.cs:67-94`.

**The four permission codes used across 5.14 to 5.17 are seeded**, alongside a `notification-templates:*` wildcard row that covers the first three. The seeded `admin` role holds `notification-templates:*` and `notification-layouts:manage`, so it reaches this whole area. [Section 11](#11-permission-matrix) lists who holds what.

#### GET `/api/v1/notification-templates`

List templates, paged. The screen you land on.

**Permission:** `notification-templates:read`

**Query parameters:**

| Parameter | Type | Default | Description |
|---|---|---|---|
| `pageNumber` | integer | `1` | Which page |
| `pageSize` | integer | `20` | 1 to 100 |
| `notificationTypeId` | Guid | not set | Only templates for one notification type |
| `applicationId` | Guid | not set | Only templates belonging to one application |
| `channel` | string | not set | `Email`, `Sms` or `Push`, by name. **Only `Email` can actually be delivered** — see the warning below |
| `isPublished` | boolean | not set | `true` for live templates, `false` for those that are not |
| `searchTerm` | string | not set | Free-text search |
| `sortBy` | string | null | One of `typeName`, `typeCode`, `applicationName`, `channel`, `defaultLanguage`, `publishedVersionNumber`, `createdAt`, `modifiedAt` |
| `sortDirection` | string | `Asc` | `Asc` or `Desc` |

**Response (200).** The array is called `templates`:

```json
{
  "templates": [
    {
      "id": "5c4b3a29-0000-0000-0000-000000000001",
      "notificationTypeId": "40000000-0000-0000-0000-000000000001",
      "typeCode": "email-verification",
      "typeName": "Email Verification",
      "typeIsSystem": true,
      "applicationId": null,
      "applicationName": null,
      "channel": "Email",
      "defaultLanguage": "en",
      "isPublished": true,
      "publishedVersionNumber": 3,
      "hasDraft": true,
      "draftVersionNumber": 4,
      "translationCount": 7,
      "createdAt": "2026-01-01T00:00:00Z",
      "modifiedAt": "2026-03-10T09:12:00Z"
    }
  ],
  "totalCount": 15,
  "pageNumber": 1,
  "pageSize": 20,
  "totalPages": 1,
  "hasPreviousPage": false,
  "hasNextPage": false
}
```

**A null `applicationId` means a global template**, used by every application that has no template of its own. **`typeIsSystem: true` marks a type the platform itself depends on**; the global template of such a type can be neither unpublished nor deleted, and either attempt returns 403 — `Notification.CannotUnpublishSystemTemplate` or `Notification.CannotDeleteSystemGlobalTemplate`.

**Only the email channel can be delivered.** The channel values `Sms` and `Push` exist in the enumeration and can be stored on a template, but no delivery strategy is registered for either one, so a message queued on them fails with "No delivery channel registered" and is retried until it dead-letters. Do not build on them.
*In code:* the only registered channel is `Auth/Auth.Infrastructure/Notifications/Channels/EmailNotificationChannel.cs`.

**A clean database has 15 templates covering 16 seeded notification types.** The one without a template is `welcome-email`, which therefore can never send anything.

---

### 5.15 Notification Layouts

**Base route:** `/api/v1/notification-layouts`

A layout is the shared frame — header, footer, styling — wrapped around every message body, so that changing the look of all your email is one edit rather than fifteen. In the console it is **Notifications → Layouts**.

| Method | Path | What it does | Permission |
|---|---|---|---|
| GET | `/api/v1/notification-layouts` | Every layout, the global one first. **Not paged** — a plain array | `notification-templates:read` |
| GET | `/api/v1/notification-layouts/{id}` | One layout, for editing | `notification-templates:read` |
| POST | `/api/v1/notification-layouts` | Create a layout for one application. Returns 201 | `notification-layouts:manage` |
| PUT | `/api/v1/notification-layouts/{id}/draft` | Save draft edits | `notification-layouts:manage` |
| POST | `/api/v1/notification-layouts/{id}/publish` | Publish the draft | `notification-layouts:manage` |
| POST | `/api/v1/notification-layouts/preview` | Render a layout buffer with placeholder body content | `notification-templates:read` |

**Reading uses `notification-templates:read` while writing uses `notification-layouts:manage`, and that asymmetry is real.** There is no `notification-layouts:read` code anywhere in this system, so do not try to grant one.

**Layouts do not have version history, unlike templates.** Each layout row carries a draft pair of columns and a published pair; publishing copies one into the other. There is nothing to roll back to, so keep your own copy before a large change.
*In code:* `Auth/Auth.Domain/Entities/NotificationLayout.cs:14-15,171-184`.

#### GET `/api/v1/notification-layouts`

**Permission:** `notification-templates:read`

**No query parameters.** The response is a plain array, global layout first.

**Response (200):**

```json
[
  {
    "id": "6d5c4b3a-0000-0000-0000-000000000001",
    "applicationId": null,
    "applicationName": null,
    "channel": "Email",
    "name": "Default email layout",
    "draftContent": "<table>…{{ Body }}…</table>",
    "draftStringsJson": "{\"footerNote\":\"You received this because you have an account.\"}",
    "isPublished": true,
    "hasUnpublishedChanges": false,
    "publishedAt": "2026-02-02T08:00:00Z",
    "createdAt": "2026-01-01T00:00:00Z",
    "modifiedAt": "2026-02-02T07:59:00Z"
  }
]
```

**`applicationId: null` is the global layout, and a clean database seeds exactly one of them.** An application-specific layout is used in preference to the global one when a message belongs to that application.

**`draftStringsJson` is a string containing JSON, not a nested object** — parse it a second time. It holds the layout's own text snippets, kept separate from the markup so they can be translated without touching the HTML. **`hasUnpublishedChanges` compares the draft against the published copy**, so it tells you whether pressing publish would change anything.

---

### 5.16 Notification Outbox

**Base route:** `/api/v1/notification-outbox`

The outbox is the delivery log: one row per message the system has queued, with what was sent, to whom, in which language, by which template version, and how the delivery went. In the console it is **Notifications → Delivery log**. **This is where you look first when someone says they did not receive an email.**

| Method | Path | What it does | Permission |
|---|---|---|---|
| GET | `/api/v1/notification-outbox` | Paged delivery log | `notification-templates:read` |
| GET | `/api/v1/notification-outbox/{id}` | One entry, including the message exactly as it was rendered | `notification-templates:read` |
| POST | `/api/v1/notification-outbox/{id}/retry` | Put a failed message back in the queue for immediate dispatch. Returns 204 | `notification-templates:manage` |

**Retry only applies to a message in `Retry` or `Dead` status.** Asking to retry anything else returns **409 `Notification.OutboxMessageNotRetryable`**.

#### GET `/api/v1/notification-outbox`

**Permission:** `notification-templates:read`

**Query parameters:**

| Parameter | Type | Default | Description |
|---|---|---|---|
| `pageNumber` | integer | `1` | Which page |
| `pageSize` | integer | `20` | 1 to 100 |
| `status` | string | not set | `Pending`, `Processing`, `Sent`, `Retry` or `Dead`, by name |
| `channel` | string | not set | `Email`, `Sms` or `Push`, by name |
| `searchTerm` | string | not set | Free-text search |
| `sortBy` | string | null | One of `typeCode`, `recipient`, `languageCode`, `status`, `attemptCount`, `nextAttemptAt`, `sentAt`, `createdAt` |
| `sortDirection` | string | **`Desc`** | **The one list in this API that defaults to descending**, because the newest message is the one you came to look at |

**Response (200).** The array is called `messages`:

```json
{
  "messages": [
    {
      "id": "7e6d5c4b-0000-0000-0000-000000000001",
      "notificationTypeCode": "password-reset",
      "channel": "Email",
      "applicationId": null,
      "applicationName": null,
      "recipient": "john@example.com",
      "recipientName": "John Doe",
      "recipientUserId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
      "languageCode": "en",
      "templateId": "5c4b3a29-0000-0000-0000-000000000002",
      "templateVersionId": "5c4b3a29-0000-0000-0000-0000000000a1",
      "templateVersionNumber": 3,
      "subject": "Reset your password",
      "status": "Retry",
      "attemptCount": 2,
      "nextAttemptAt": "2026-03-12T14:46:00Z",
      "sentAt": null,
      "lastError": "Connection refused (localhost:1025)",
      "createdAt": "2026-03-12T14:30:00Z",
      "createdBy": "3fa85f64-5717-4562-b3fc-2c963f66afa6"
    }
  ],
  "totalCount": 4021,
  "pageNumber": 1,
  "pageSize": 20,
  "totalPages": 202,
  "hasPreviousPage": false,
  "hasNextPage": true
}
```

**`status` and `channel` come back as names, not numbers**, and `lastError` carries the raw text of the most recent failure — the fastest diagnosis you will get. The retry schedule widens: 1, 4, 16, 64 and then 256 minutes, and after five attempts the row becomes `Dead` and is never picked up again on its own.

**`Sent` does not always mean an email left the building.** When `Email:Enabled` is `false` — the default in development; the base file ships `true` — the channel logs what it would have sent and reports success, so the row reads `Sent` anyway. Check that setting before you conclude that delivery worked.

**A message that carried a one-time code never shows its body here, whatever its status.** Six notification types are treated this way — email verification, password reset, organization invitation, ownership-transfer code, account-deletion verification and secret-operation challenge — and `GET /api/v1/notification-outbox/{id}` returns `[redacted]` in `bodyHtml` and `bodyText` for every one of them, including a message still sitting in `Pending`, `Processing`, `Retry` or `Dead`. The delivery log can never be used to read somebody's code back.

**Two separate mechanisms produce that, and it is worth knowing both.** The stored row keeps the real body only while dispatch still needs it: **the moment delivery succeeds, the database columns themselves are overwritten with `[redacted]`**, so the secret stops existing at rest. Independently of that, this read endpoint substitutes `[redacted]` for these six types before answering, which is what covers the window before delivery. An administrator with `notification-templates:read` therefore cannot read a live verification code out of the delivery log even by opening the entry while the message is still queued.
*In code:* the six codes are `NotificationTypeCodes.SensitiveContentCodes` in `Auth/Auth.Domain/Constants/NotificationTypeCodes.cs:121-129`; the read-path substitution is `Auth/Auth.Application/Features/Notifications/GetNotificationOutboxMessageById/GetNotificationOutboxMessageByIdQueryHandler.cs:74-75`, and the at-rest overwrite is `Auth/Auth.Infrastructure/Persistence/NotificationOutboxRepository.cs:98-107`.

---

### 5.17 Notification Types

**Base route:** `/api/v1/notification-types`

A notification type is a named occasion on which the system sends something — `password-reset`, `email-verification`, and fourteen others. **The catalogue is fixed: types are created by the database seed, and these two endpoints can read them and edit their descriptive metadata, but cannot add or remove one.** Adding a type is a code change, because something in the code has to decide to send it.

| Method | Path | What it does | Permission |
|---|---|---|---|
| GET | `/api/v1/notification-types` | Every seeded type, with its variable catalogue and preview sample data. **Not paged** — a plain array | `notification-templates:read` |
| PUT | `/api/v1/notification-types/{id}` | Edit the name, description, variable list or sample data of one type | `notification-templates:manage` |

#### GET `/api/v1/notification-types`

The call the template editor makes first, because the variable catalogue tells an author which placeholders they are allowed to use.

**Permission:** `notification-templates:read`

**Response (200):**

```json
[
  {
    "id": "40000000-0000-0000-0000-000000000002",
    "code": "password-reset",
    "name": "Password Reset",
    "description": "Sent when a user asks to reset their password",
    "isSystem": true,
    "variablesJson": "[{\"name\":\"UserName\"},{\"name\":\"ResetUrl\"},{\"name\":\"ExpirationMinutes\"}]",
    "sampleDataJson": "{\"UserName\":\"John Doe\",\"ResetUrl\":\"https://example.com/reset#token=…\",\"ExpirationMinutes\":30}",
    "isActive": true
  }
]
```

**`variablesJson` and `sampleDataJson` are strings containing JSON, not nested objects** — parse them a second time. `variablesJson` is the catalogue the editor offers an author; `sampleDataJson` is what a preview and a publish are rendered against, and a publish fails on any placeholder that sample data does not supply. Between them they are what makes a template with a broken placeholder impossible to publish.

**A clean database has 16 types, and `isSystem: true` marks the ones the platform depends on.** Editing a type here changes how it is described and previewed; it never changes when or whether the system sends it.

**`isActive` is presentational.** Template resolution does not consult it, so switching a type to inactive does not stop anything from being sent.
*In code:* `Auth/Auth.Infrastructure/Persistence/NotificationTemplateRepository.cs:307-312`.

---

### 5.18 Privacy Policy

**Base route:** `/api/v1/privacy-policy`

**This is the privacy notice your users are shown, kept as a set of dated revisions rather than as one page you overwrite.** Each revision is named `YYYY.MM`, holds one document per language, and keeps its own permanent address after it is superseded — so an acknowledgement record, a rights request or a regulator can be shown the exact text that applied on a given date. In the console it is **Notifications → Privacy policy versions**.

| Method | Path | What it does | Permission |
|---|---|---|---|
| GET | `/api/v1/privacy-policy/published` | The published notice for one language, plus the configuration values the notice quotes | **Anonymous** |
| GET | `/api/v1/privacy-policy/versions` | Every revision, newest first | `privacy-policy:read` |
| POST | `/api/v1/privacy-policy/versions` | Record a new revision. Returns 201 | `privacy-policy:manage` |
| PUT | `/api/v1/privacy-policy/versions` | Change a revision's effective date, note, or name | `privacy-policy:manage` |
| GET | `/api/v1/privacy-policy/versions/content` | One language's document for one revision. `version` and `language` are **required** query parameters | `privacy-policy:read` |
| PUT | `/api/v1/privacy-policy/versions/content` | Create or replace one language's document | `privacy-policy:manage` |
| POST | `/api/v1/privacy-policy/versions/publish` | Make a revision the published one. Returns 204 | `privacy-policy:manage` |
| POST | `/api/v1/privacy-policy/versions/notify` | Email the change notice to every active, email-confirmed user | `privacy-policy:manage` |

**The two `PUT` endpoints name the revision in the body, not in the path.** That is unusual for this API and it is easy to misread: `PUT /api/v1/privacy-policy/versions` has no `{version}` segment, because the identifying `version` string travels as a field.

**Publishing is not a flag being flipped — it is a rendering step, and it can be refused.** When you publish a revision, the system renders the finished HTML page for all seven languages then and there, and stores those bytes. Reading the notice afterwards touches no template, no settings and no substitution, which is what guarantees a reader can never be shown a half-filled placeholder. Publishing is refused, leaving the previous revision serving, when any of these is true:

1. **The English document is missing.** It is the fallback every other language falls back to.
2. **Any language's document is not readable JSON.**
3. **The data-controller identity is incomplete.** All six of `DataController:LegalName`, `Address`, `PrivacyEmail`, `EmailProvider`, `HostingProvider` and `HostingCountry` must be filled in, and none may still contain a bracketed placeholder. They ship empty, so **a fresh installation cannot publish a policy until somebody fills them in** — through System Settings ([5.22](#522-system-settings)) or the configuration files.
4. **`IdentityProvider:AccountsBaseUrl` is empty.** The notice carries an absolute link to the account-deletion page, and there is no origin to build it from.

*In code:* `Auth/Auth.Application/Features/PrivacyPolicy/PublishPrivacyPolicyVersion/PublishPrivacyPolicyVersionCommandHandler.cs`.

**A language with no written document is not left unreachable and is not silently served English.** It is served the English text carrying a notice, in the reader's own language, saying that this translation is not available yet.

**`privacy-policy:read` and `privacy-policy:manage` are both seeded, with a `privacy-policy:*` wildcard row.** The seeded `admin` role holds `privacy-policy:read` only. `privacy-policy:manage` publishes legally binding text, so it is withheld from `admin` on purpose and only `super-admin` holds it until you grant it to a role yourself. See [Section 11](#11-permission-matrix).

#### GET `/api/v1/privacy-policy/published`

The one endpoint in this area that anybody may call, and the one the accounts application calls on every visit to notice that the policy has changed.

**Auth:** Anonymous

**Query parameters:**

| Parameter | Type | Default | Description |
|---|---|---|---|
| `language` | string | `en` | One of `en`, `ar`, `tr`, `fr`, `zh`, `ur`, `fa`. A regional form such as `tr-TR` is reduced to `tr`; anything unsupported falls back to `en` rather than failing |

**Response (200):**

```json
{
  "version": "2026.03",
  "effectiveDateUtc": "2026-03-01T00:00:00Z",
  "languageCode": "en",
  "contentJson": "{\"title\":\"Privacy Notice\",\"sections\":[…]}",
  "disclosure": {
    "graceDays": 30,
    "otpValidityMinutes": 15,
    "loginAttemptRetentionDays": 365,
    "outboxRetentionDays": 180,
    "identifierReservationDays": 1095,
    "policyVersion": "2026.07",
    "legalName": "Example Ltd",
    "address": "1 Example Street, Example City",
    "privacyEmail": "privacy@example.com",
    "emailProvider": "Example Mail",
    "hostingProvider": "Example Hosting",
    "hostingCountry": "Türkiye",
    "dpoContact": "",
    "verbisNo": "",
    "kepAddress": ""
  }
}
```

**`contentJson` is a string containing JSON, not a nested object** — parse it a second time. It is the structured document, not finished HTML; the ready-made HTML page lives at the public addresses in [5.19](#519-the-public-policy-pages).

**The last three disclosure fields are always present, and an empty string is their normal value.** `dpoContact`, `verbisNo` and `kepAddress` are optional legal details — a data protection officer's contact, a Turkish VERBİS registration number, and a KEP registered-email address. Unlike a null property, they are **not** omitted from the body: they are plain strings, so an installation that has not filled them in sends `""`. That is deliberate, because a JSON null rendered into the published notice would print the literal word "null" in a legal document. Treat an empty string as "omit this line", which is what the notice itself does.
*In code:* `Auth/Auth.Application/DTOs/PrivacyPolicyVersionDto.cs:102-159`; they are filled in at `Auth/Auth.Application/Features/PrivacyPolicy/GetPublishedPrivacyPolicy/GetPublishedPrivacyPolicyQueryHandler.cs:70-92`.

**`disclosure` is read live from configuration on every request, not frozen into the revision.** Those numbers are the retention and recovery windows the notice quotes, so changing a setting changes what the API reports here immediately. That is also why `GET /api/v1/privacy-policy/versions` returns a `disclosureOutOfDate` flag on each revision: it tells an administrator that a published revision's frozen page no longer matches the running configuration and should be published again, rather than letting the system quietly amend a notice people have already been shown.

**There are two version strings in that body and they are not the same thing.** The top-level `version` is the policy revision you are reading, named when somebody recorded it. `disclosure.policyVersion` is the configuration key `AccountDeletion:PolicyVersion`, which stamps the retention policy the deletion machinery is operating under. They are both `YYYY.MM` and they move independently.

**`languageCode` in the response tells you what you actually got**, which is not always what you asked for — compare it with your request before displaying a language label.

**404 `PrivacyPolicy.NoPublishedVersion` means no revision has been published yet.** On a fresh installation that is the normal state, not an error in your client.

---

### 5.19 The Public Policy Pages

**Base route:** `/privacy` — outside `/api/`, with no version segment

**These three addresses serve the privacy notice as a finished web page, for a human being to read.** They are what you put in an app-store listing or a website footer. They are anonymous, they are stable, and they return HTML rather than JSON.

| Method | Path | What it does | Auth |
|---|---|---|---|
| GET | `/privacy` | **302 redirect** to the reader's best language, chosen from the `Accept-Language` header | Anonymous |
| GET | `/privacy/{language}` | The currently published notice, as one complete HTML page | Anonymous |
| GET | `/privacy/v{version}/{language}` | A superseded revision, at its permanent address — for example `/privacy/v2026.01/tr` | Anonymous |

**The browser's language preference is consulted at `/privacy` and nowhere else.** Quality values are honoured and unsupported tags are skipped; an unrecognised preference lands on English. Once a reader is on `/privacy/tr`, that stated choice always wins — overriding it with a guess from the browser would itself be a dark pattern.

**Each page is standalone and inert.** It loads no script, no font, no image and makes no request of any kind. It carries its own Content Security Policy, stricter than the one the rest of the API sends, which denies everything and permits exactly one inline stylesheet named by its hash.

**Caching is deliberate and worth understanding before you put a content delivery network in front of it.** The response sets `Cache-Control: public, s-maxage=300, stale-while-revalidate=604800, stale-if-error=2592000`, a strong `ETag` built from the content, `Last-Modified`, and `Vary: Accept-Encoding`. Sending `If-None-Match` with that ETag returns **304**. There is deliberately no `must-revalidate` and no `no-cache`: those would oblige a disconnected cache to produce an error rather than serve what it holds, which turns a brief outage into a broken legal page.

**A missing document returns 404 with the same problem body as the rest of the API**, whose `code` is `Http.NotFound`. The action returns a plain `NotFound()`, but the controller carries `[ApiController]`, which turns an empty client-error result into a problem.

**In production these pages are not served by the API at all.** The accounts application's IIS configuration rewrites `/privacy/...` to static HTML files that publishing wrote to disk, so the notice stays readable even when the API is down. In development the accounts development server proxies `/privacy` to `https://localhost:5101` so the same links work.
*In code:* `Auth/Auth_API/Modules/NotificationManagement/Controllers/PublicPolicyController.cs`; the rewrite rules are in `Auth_UI/apps/accounts/public/web.config`; the on-disk location is `PrivacyPolicyPublication:PhysicalPath`.

#### GET `/privacy/{language}`

**Auth:** Anonymous

**Path parameter:** `language` — one of `en`, `ar`, `tr`, `fr`, `zh`, `ur`, `fa`.

**Response (200):** `text/html; charset=utf-8`, a complete page.

```text
HTTP/1.1 200 OK
Content-Type: text/html; charset=utf-8
Cache-Control: public, s-maxage=300, stale-while-revalidate=604800, stale-if-error=2592000
ETag: "9f2c…"
Last-Modified: Sun, 01 Mar 2026 00:00:00 GMT
Vary: Accept-Encoding
Content-Security-Policy: default-src 'none'; style-src 'sha256-…'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'

<!doctype html> …
```

**Send that `ETag` back as `If-None-Match` on the next request and you get 304 with no body.**

---

### 5.20 Platform Branding

**Base route:** `/api/v1/Platform`

Two anonymous endpoints that answer questions the screens before sign-in have to ask before anybody is signed in: what is this platform called and what is its logo, and what must a new password look like?

| Method | Path | What it does | Auth |
|---|---|---|---|
| GET | `/api/v1/Platform/branding` | The platform name, logo addresses and appearance | **Anonymous** |
| GET | `/api/v1/Platform/password-policy` | The composition rules for a new password | **Anonymous** |
| GET | `/api/v1/Platform/login-design` | The platform's active sign-in page design, rendered ([5.21b](#521b-sign-in-page-designs)) | **Anonymous** |

#### GET `/api/v1/Platform/branding`

**Auth:** Anonymous. **It is anonymous by necessity** — the login page, the invitation-acceptance page and the browser tab icon all need it before a token exists.

**Response (200), on an installation that has a light logo and nothing else:**

```json
{
  "platformName": "AuthSystem",
  "logoUrl": "https://localhost:5101/uploads/images/9c1f4e2ab7d4436f9c0e5a1b2c3d4e5f.webp",
  "theme": {
    "base": { "preset": "neutral" },
    "theme": { "preset": "neutral" },
    "chart": { "preset": "cyan" },
    "radius": "default",
    "menuAccent": "subtle"
  }
}
```

**`theme` is always present.** It is the appearance both applications draw for every visitor, the sign-in pages included; an installation nobody has customised returns the shipped preset shown above. Its meaning is in [5.21](#521-platform-settings).

**`logoUrlDark` and `faviconUrl` are not in that body at all, and that is what "not set" looks like** — null properties are omitted from every response in this API, so an unset image is an absent key rather than a null one. Do not test for null; test for presence, and fall back the way the applications do: no dark logo means use the light one; no favicon means use the theme logo, then your own default icon.

**Absolute addresses come from `ImageStorage:PublicBaseUrl`**, which in development is `https://localhost:5101/uploads/images`. The stored value is only a key; the API composes the address when it answers. Changing that setting changes every logo address at once.

**This endpoint reads the same record that [5.21](#521-platform-settings) writes.** It simply returns less of it, and asks for nothing.

**`loginDesign` names the platform's active sign-in page design**, `{ "id": …, "contentHash": …, "showPlatformLogo": … }`, which the platform's own sign-in pages show in their panel. It is absent while none is active. An application's pages read the same field from the application's public branding ([5.7](#57-applications)) instead, which falls back to this design.

#### GET `/api/v1/Platform/password-policy`

**Auth:** Anonymous, for the same reason: the sign-up, invitation-acceptance and reset-password forms take a new password before a token exists, and a form cannot show rules it does not know.

**Response (200), with the shipped policy:**

```json
{
  "minimumLength": 8,
  "requireUppercase": true,
  "requireLowercase": true,
  "requireDigit": true,
  "requireSpecialCharacter": true
}
```

**These five properties are the whole payload, by design.** They are the rules a person can act on while typing, and each one is already implied by the validation error it produces. Nothing else under `Password:*` is disclosed — not the lock-out threshold, the history depth, the hashing parameters, nor the breach-check settings — and a test (`PasswordPolicyDisclosureTests`) fails the build the moment a property is added to the DTO.

**The server still judges every submission.** Common patterns, breached passwords and password history are checked only on submit, so a password that satisfies all five rules can still be refused. Each failed rule has its own code: the first is `code`, with its sentence in `detail`, and when two or more fail, `errors` lists them all. The values are read live from the same settings the console edits under System settings; the response carries `Cache-Control: public, max-age=60`, so an operator's change reaches the next visitor within the minute.

---

### 5.21 Platform Settings

**Base route:** `/api/v1/admin/platform-settings`

The administrator's side of the same record: the platform name, the three image addresses and the appearance, with the audit fields showing who changed them last.

| Method | Path | What it does | Permission |
|---|---|---|---|
| GET | `/api/v1/admin/platform-settings` | The branding values, plus who last modified them and when | `platform-settings:manage` |
| PUT | `/api/v1/admin/platform-settings` | Replace `platformName`, `logoUrl`, `logoUrlDark` and `faviconUrl` | `platform-settings:manage` |
| PUT | `/api/v1/admin/platform-settings/theme` | Replace the appearance (base color, theme, chart color, radius, menu accent, control height, table row height). The branding is left as it is | `platform-settings:manage` |

**There is no separate read permission.** Both endpoints require `platform-settings:manage`, so anybody who may look here may also change what every sign-in screen displays. In the console this is the **Platform settings** page.

**`platform-settings:manage` is seeded, and the seeded `admin` role holds it.** [4.4](#44-permission-based-authorization) explains the matching rule and [Section 11](#11-permission-matrix) has the whole picture.

#### GET `/api/v1/admin/platform-settings`

**Permission:** `platform-settings:manage`

**Response (200):**

```json
{
  "platformName": "AuthSystem",
  "logoUrl": "https://localhost:5101/uploads/images/9c1f4e2ab7d4436f9c0e5a1b2c3d4e5f.webp",
  "theme": {
    "base": { "preset": "neutral" },
    "theme": { "preset": "neutral" },
    "chart": { "preset": "cyan" },
    "radius": "default",
    "menuAccent": "subtle"
  },
  "modifiedAt": "2026-03-01T10:00:00Z",
  "modifiedBy": "00000000-0000-0000-0000-000000000001",
  "modifiedByName": "Platform Admin"
}
```

**An image that has never been set is absent from the body**, not present as null — `logoUrlDark` and `faviconUrl` are missing above for that reason. The three `modified*` fields are absent too until somebody saves the record for the first time.

**To change a logo you upload the image first and set the branding second.** `POST /api/v1/Images` ([5.23](#523-images)) stores the file and returns both a key and an address; the `PUT` here then records it in `logoUrl`, `logoUrlDark` or `faviconUrl`. Nothing on this endpoint accepts file content.

**You may send either the key or the full address, and the result is the same.** The endpoint strips the configured public base from whatever you send and stores the bare key, so that changing `ImageStorage:PublicBaseUrl` later moves every image at once instead of stranding stored addresses. Send `null` to clear an image.
*In code:* `Auth/Auth.Application/Common/ImageUrlComposer.cs:37-51`.

**Each image must be one you uploaded yourself, an `https://` address, or the value already stored.** Anything else, including a key another administrator uploaded, returns `400 Image.NotAvailable`, and none of the three images is saved.
*In code:* `Auth/Auth.Application/Common/ImageReferenceGuard.cs`.

#### PUT `/api/v1/admin/platform-settings/theme`

**Permission:** `platform-settings:manage`

The appearance is what the theme builder at https://ui.shadcn.com/create chooses: the same names, merged the same way. In the console it is the **Appearance** card on the **Platform settings** page, which previews a change on the administrator's own screen until it is saved.

**Request:**

```json
{
  "base": { "preset": "custom", "light": "#2563eb", "dark": "#3b82f6" },
  "theme": { "preset": "blue" },
  "chart": { "preset": "orange" },
  "radius": "large",
  "menuAccent": "subtle",
  "controlSize": { "preset": "compact" },
  "tableRowHeight": { "preset": "custom", "px": 52 }
}
```

| Field | Values | What it colours |
|---|---|---|
| `base` | `neutral`, `stone`, `zinc`, `mauve`, `olive`, `mist`, `taupe`, or `custom` | The grays: backgrounds, cards, borders, secondary text |
| `theme` | The chosen base itself, or `amber`, `blue`, `cyan`, `emerald`, `fuchsia`, `green`, `indigo`, `lime`, `orange`, `pink`, `purple`, `red`, `rose`, `sky`, `teal`, `violet`, `yellow`, or `custom` | Primary buttons, links, the selected sidebar item |
| `chart` | The same choices as `theme` | The five series colours of every chart |
| `radius` | `default`, `none`, `small`, `medium`, `large` | Corner rounding |
| `menuAccent` | `subtle`, `bold` | A highlighted menu item: gray, or the theme colour |
| `controlSize` | `compact` (32px), `default` (36px), `comfortable` (40px), or `custom` | The height of every control together: buttons, inputs, selects, input groups, toggles, tabs |
| `tableRowHeight` | `compact` (40px), `default` (44px), `comfortable` (48px), or `custom` | The height of a table row holding one line of text; a row holding an avatar or a button grows by the difference |
| `card` | Absent or `null` (follows `base`), or `custom` | Everything painted as a card: cards, tables, alerts, the sticky save bar, the sign-in form; the selected tab; and what opens over the page: menus, lists, dialogs, side sheets |
| `cardBorder` | Absent or `null` (the faint line each one has by itself), or `custom` | The outline of the same, tables included and the selected tab excepted. The lines inside a card, a table or a menu keep their own colour |
| `sidebar` | Absent or `null` (follows `base`), or `custom` | The side menu of the console and of the account pages |
| `sidebarActive` | Absent or `null` (follows the side menu), or `custom` | The selected item of the side menu |
| `controlSizeTablet`, `controlSizePhone` | Absent or `null` (as `controlSize`), or its values | The height of every control in a window of 768 to 1023px, and under 768px |
| `tableRowHeightTablet`, `tableRowHeightPhone` | Absent or `null` (as `tableRowHeight`), or its values | The height of a table row at the same two widths |

**`custom` takes one `#rrggbb` colour per mode, `light` and `dark`, and both are required.** The console derives the rest: a custom base becomes the page background exactly, with cards, muted fills, borders and the sidebar kept at shadcn's own distances from it and text turned light or dark to stay readable (the console warns, without refusing, when some text would read below 4.5:1); a custom theme becomes the primary colour, with white or black text, whichever reads better; charts are drawn in a custom chart colour exactly, and the four other shades are steps of lightness from it (the console warns when it stands out from the card by less than 3:1). With any other preset, `light` and `dark` are ignored and not stored.

**A custom height takes `px`, a whole number: 28 to 56 for `controlSize`, 32 to 72 for `tableRowHeight`, and a row is never lower than the controls.** With a step, `px` is ignored and not stored. Every pair of steps is valid (the lowest row step is the tallest control step). An appearance saved before these two fields existed reads with both at `default`, and an invalid stored height reads as `default` without touching the colours: every sign-in page renders this value, so reading it never fails.

**The last eight fields are choices that may be left unmade.** Each device that is left unset follows the computer, never the other device, and its row is raised to its own controls where they are taller; a row that is set must not be lower than the controls of its device. An application's own appearance takes `card`, `cardBorder` and the heights; `sidebar` and `sidebarActive` are the platform's alone, because an application's pages have no side menu. A client that leaves these fields out of its request clears them. The account bar in other sites' pages keeps the computer's heights at every width.

**The API stores names and `#rrggbb` codes, never CSS.** The applications compute every colour from their own copy of shadcn's registry, so a stored value can choose a palette but cannot write a style.

**Errors (all 400):** `SystemSettings.ThemeChoiceRequired`, `SystemSettings.ThemeUnknownColor`, `SystemSettings.ThemeColorUnavailableForBase` (a monochrome theme of another base, or of a custom base), `SystemSettings.ThemeCustomColorInvalid`, `SystemSettings.ThemeUnknownRadius`, `SystemSettings.ThemeUnknownMenuAccent`, `SystemSettings.ThemeUnknownSize` (a missing or unknown step), `SystemSettings.ThemeCustomSizeOutOfRange`, `SystemSettings.ThemeRowHeightBelowControlHeight`. Every problem is reported at once.

**Response (200):** the platform settings, as `GET` returns them. The change is written to the audit log as `platform-settings.updated`, with the old and new appearance.
*In code:* `Auth/Auth.Domain/ValueObjects/PlatformTheme.cs`, `Auth_UI/packages/ui/src/theme/build-theme.ts`.

### 5.21b Sign-in Page Designs

**Base routes:** `/api/v1/applications/{applicationId}/login-designs` for one application's designs, and `/api/v1/admin/platform-settings/login-designs` for the platform's.

The accounts sign-in pages are two halves: the form, which is always the platform's, and a panel beside it on screens 1024 px wide and wider. The panel can show a **design**: free HTML and CSS with Liquid placeholders and texts per language, written by an administrator. In the console these are the **Templates** tab of an application's page and the **Sign-in page designs** card of **Platform settings**.

**Which design a page shows.** A page of an application's flow shows that application's active design, else the platform's active design, else the plain panel. The platform's own pages show the platform's active design, else the plain panel. The panel itself may be hidden, and the page is then the form alone: an application hides it on its own flow's pages, whatever design is active, and the platform hides it everywhere except beside an application's own active design. One resolver decides it for both branding answers and both renders, so they never disagree.

**There is no draft and no publish.** An application, and the platform, may hold any number of designs, with at most one active. A new design and a copy start inactive. Saving the active design is what visitors see on their next page. Only `activate` makes a design active, and it deactivates the previous one in the same transaction. A filtered unique index (`UX_LoginDesigns_ActivePerScope`) holds "one active" even when two activations race: the second one answers `409 LoginDesign.ActivationConflict`.

| Method | Path, after the base route | What it does | Application's | Platform's |
|---|---|---|---|---|
| GET | *(none)* | The designs, the active one first, then by name. No content | `applications:read` | `platform-settings:manage` |
| GET | `/{designId}` | One design | `applications:read` | `platform-settings:manage` |
| POST | *(none)* | Create one, inactive. Without `content` it starts from the starter design | `applications:update` | `platform-settings:manage` |
| PUT | `/{designId}` | Save it | `applications:update` | `platform-settings:manage` |
| POST | `/{designId}/copy` | Copy its saved content and texts into a new, inactive design | `applications:update` | `platform-settings:manage` |
| POST | `/{designId}/activate` | Make it the active one | `applications:update` | `platform-settings:manage` |
| POST | `/{designId}/deactivate` | Make it inactive | `applications:update` | `platform-settings:manage` |
| DELETE | `/{designId}` | Delete it. Only an inactive design: the active one is `409 LoginDesign.DeleteActive` | `applications:update` | `platform-settings:manage` |
| POST | `/preview` | Render the editor's unsaved content in one language. Stores nothing | `applications:read` | `platform-settings:manage` |

No new permission exists for designs: an application's are part of the application, and the platform's are part of the platform settings. A design id that belongs to another scope answers `404 LoginDesign.NotFound`, as an unknown one does.

**Requests:**

```json
// POST (create)
{ "name": "Autumn", "content": "<main>…</main>", "stringsJson": "{\"en\":{\"headline\":\"Welcome\"}}", "showPlatformLogo": false }

// PUT (save): expectedRevision is the revision the editor loaded
{ "name": "Autumn", "content": "<main>…</main>", "stringsJson": "{…}", "showPlatformLogo": false, "expectedRevision": "2026-10-29T10:00:00.1234567" }

// POST /{designId}/copy
{ "name": "Autumn (copy)" }

// POST /preview
{ "content": "<main>…</main>", "stringsJson": "{…}", "language": "ar" }
```

**A design (200 or 201):**

```json
{
  "id": "6f1c…",
  "applicationId": "a3d2…",
  "name": "Autumn",
  "content": "<main><h2>{{ strings.headline | raw }}</h2></main>",
  "stringsJson": "{\"en\":{\"headline\":\"Welcome to {{ App.Name }}\"},\"ar\":{\"headline\":\"أهلًا بك في {{ App.Name }}\"}}",
  "showPlatformLogo": false,
  "isActive": true,
  "contentHash": "<64 hexadecimal characters>",
  "revision": "2026-10-29T10:00:00.1234567",
  "createdAt": "2026-10-29T09:12:44.5512345",
  "modifiedAt": "2026-10-29T10:00:00.1234567",
  "warnings": []
}
```

`applicationId` is absent on the platform's designs. `revision` is the value `PUT` sends back as `expectedRevision`: a design saved by someone else since it was loaded answers `409 LoginDesign.ConcurrencyConflict`. `contentHash` is the SHA-256 of the content and the texts, and it changes with every save of either. A preview answers `{ "html": …, "language": …, "dir": …, "warnings": […] }`.

**The Liquid model is the same on every page:** `App.Name` (the application's name; on the platform's own pages, the platform's name), `Platform.Name`, `lang` (the page's language, such as `ar`) and `dir` (`rtl` or `ltr`), and `strings.<key>`, the text of the page's language. A language without its own text falls back to English. Every variable is HTML-encoded. A text is itself Liquid, rendered with the same model, and may carry markup, so a design prints it with `{{ strings.headline | raw }}`. The renderer is the notification layouts' sandbox ([4.10](#410-how-a-notification-becomes-an-email)).

**The save gate.** A create or a save is refused with `400` when:

- the name is empty (`LoginDesign.NameRequired`) or longer than 200 characters (`LoginDesign.NameTooLong`);
- the content is empty (`LoginDesign.ContentRequired`) or larger than 64 KB of UTF-8 (`LoginDesign.ContentTooLarge`);
- the texts are not a JSON object of languages, each an object of strings (`LoginDesign.StringsInvalidJson`), or are larger than 64 KB (`LoginDesign.StringsTooLarge`);
- the Liquid does not parse (`Notification.InvalidTemplateSyntax`);
- the content or a text uses a variable outside the model, in any of the seven languages, even behind `{% if lang == … %}` (`LoginDesign.UnknownVariables`, which names them);
- the rendered HTML is larger than 256 KB of UTF-8 in any language (`LoginDesign.RenderedTooLarge`). The 64 KB limit is on the source, and a loop renders far more than it is long; the render stops at 256 KB, so the excess is never built;
- the design nests too deeply, takes too long, or builds too much text while it renders (`Template.TooComplex`, the limits of [4.10](#410-how-a-notification-becomes-an-email)).

**Markup that cannot run is reported, never refused.** `<script>`, a `javascript:` address and an `on…` attribute such as `onerror=` do nothing on a sign-in page, because the frame runs none of the design's scripts. A design and a preview list them in `warnings` (`Script`, `EventHandler`), so the editor can say so. Nothing in a design is stripped or rewritten, and no address in it is checked: links open in a new tab, and images may come from any `https:` address. A preview refuses the content and texts the save gate refuses, and a language that is not one of the seven (`LoginDesign.UnsupportedLanguage`); a variable outside the model renders there as a blank.

**The audit log** records `login-design.created`, `login-design.updated`, `login-design.activated`, `login-design.deactivated` and `login-design.deleted`, with the design's name, its logo choice and its `contentHash`. A save carries the values before and after it, and an activation names the design it replaced.
*In code:* `Auth/Auth.Domain/Entities/LoginDesign.cs`, `Auth/Auth.Application/Features/LoginDesigns/`.

#### GET `/api/v1/Applications/{clientId}/login-design` and GET `/api/v1/Platform/login-design`

What a sign-in page shows in its panel, rendered. The first serves the pages of an application's flow, `clientId` being the application's `code`. The second serves the platform's own pages.

**Auth:** Anonymous. Rate limit `sign-in-page`: 60 requests per 60 seconds per client address (`RateLimiting:SignInPagePermitLimit`, `RateLimiting:SignInPageWindowSeconds`), the page-rendering allowance, never the sign-in one.

**Query parameter:** `lang`, optional. An unsupported or missing language renders English.

**Response (200):**

```json
{
  "id": "6f1c…",
  "contentHash": "<64 hexadecimal characters>",
  "language": "ar",
  "dir": "rtl",
  "html": "<main><h2>أهلًا بك في Customer Relationship Manager</h2></main>"
}
```

**The HTML travels inside JSON, never as a document of the API's origin**, which must not serve markup an administrator wrote. The accounts application shows it in a sandboxed frame (`allow-scripts allow-popups allow-popups-to-escape-sandbox`, never `allow-same-origin`), with a content security policy of its own that refuses the design's scripts. The frame puts the live appearance (background, colour and font) under the design and repaints it when the mode changes, so a design that sets no colour follows the page. A page fetches the render only when its branding answer names a design (`loginDesign`), and only at 1024 px and wider.

**Failures:** an unknown or switched-off application is `404 Application.NotFoundByCode`, the same answer for both, so this endpoint cannot be used to probe which applications exist. No active design is `404 LoginDesign.NoneActive`. A design that renders more than 256 KB, for example after the application was renamed to a longer name, is `400 LoginDesign.RenderedTooLarge`. On any failure the panel stays plain.

**Each render runs once.** Its outcome, a refusal included, is kept in memory, keyed by the design, its `contentHash`, the language and both names. A save, an activation or a rename reaches the next request without any eviction, and no visitor repeats a render that already ran. The cache has a size bound of its own.
*In code:* `Auth/Auth.Application/Features/LoginDesigns/GetPublicLoginDesign/`, `Auth/Auth.Infrastructure/LoginDesigns/LoginDesignRenderCache.cs`, `Auth_UI/packages/ui/src/login-design/`.

---

### 5.22 System Settings

**Base route:** `/api/v1/admin/system-settings`

**This is how an administrator changes the platform's behaviour — password rules, token lifetimes, mail settings — without editing a configuration file or redeploying anything.** The database stores only the values that have been *overridden*; everything else keeps coming from `appsettings.json`. In the console it is the **System settings** page.

| Method | Path | What it does | Permission |
|---|---|---|---|
| GET | `/api/v1/admin/system-settings` | Every section, with each field's effective value, its database override, its file baseline, the shipped default, and whether a restart is pending | `system-settings:manage` |
| PUT | `/api/v1/admin/system-settings/{sectionKey}` | Replace one section's overrides. Returns the updated section | `system-settings:manage` |
| POST | `/api/v1/admin/system-settings/{sectionKey}/reset` | Drop every override in one section, so it falls back to the files. Returns the section | `system-settings:manage` |
| POST | `/api/v1/admin/system-settings/email/test` | Send a diagnostic email to the calling administrator using the settings in force right now. Returns 204 | `system-settings:manage` |
| GET | `/api/v1/admin/system-settings/email/two-factor-accounts` | `{ "count": 12 }`: how many accounts have the emailed code as their second factor. The console asks before saving `Email:Enabled` off and names the number in its confirmation, because with email off those accounts can finish a sign-in only with a recovery code | `system-settings:manage` |

**`sectionKey` is one of these 22 names, spelled exactly as shown:** `Jwt`, `Password`, `Session`, `Gateway`, `Cors`, `RateLimiting`, `GatewayRateLimiting`, `ExternalAuth`, `IdentityProvider`, `Email`, `Notifications`, `GeoIp`, `ImageStorage`, `AccountDeletion`, `DataRetention`, `DataController`, `Maintenance`, `HealthChecks`, `Serilog`, `DataProtection`, `SecretManagement`, `ConnectionStrings`. Any other value returns **404**.

**Four rules govern writing, and breaking any of them is a wasted afternoon.**

1. **A `PUT` replaces the section's whole override set. It is not a patch.** Any field you leave out of the payload stops being overridden and reverts to its configuration-file value. Send the complete set every time, including the fields you are not changing.
2. **You must echo the `rowVersion` you read.** It is the section's concurrency token. If somebody else saved that section since you loaded it, the call returns **409** and nothing is written. A section that has never been overridden has `rowVersion: null`; send that.
3. **The last three sections cannot be written at all.** `DataProtection`, `SecretManagement` and `ConnectionStrings` come back with `"editable": false`, because they are consumed before the database layer exists — the process must read them to reach the database that would hold their overrides. They are information cards. Key material is managed through [5.12](#512-secrets-admin) instead.
4. **A sensitive field never shows its value**, in any section. `effectiveValue` comes back null for those, so a password cannot be read back out of this endpoint.

**`system-settings:manage` is seeded, but only `super-admin` holds it.** It rewrites the mail transport and the rate limits, so it is withheld from `admin` on purpose; grant it to a role yourself if you need to delegate it. See [Section 11](#11-permission-matrix).

#### GET `/api/v1/admin/system-settings`

The call that tells you not just what a setting is, but where the value came from.

**Permission:** `system-settings:manage`

**Response (200), trimmed to one section and two fields — a real response carries all 22 sections:**

```json
{
  "restartPending": false,
  "dbOverridesUnavailable": false,
  "sections": [
    {
      "key": "Password",
      "group": "security",
      "editable": true,
      "version": 2,
      "rowVersion": "AAAAAAAAB9E=",
      "modifiedAt": "2026-03-01T10:00:00Z",
      "modifiedBy": "00000000-0000-0000-0000-000000000001",
      "modifiedByName": "Platform Admin",
      "fields": [
        {
          "path": "MinimumLength",
          "kind": "int",
          "effectiveValue": 12,
          "overrideValue": 12,
          "baselineValue": 8,
          "defaultValue": 8,
          "source": "database",
          "restartRequired": false,
          "isPendingRestart": false,
          "readOnly": false,
          "sensitive": false,
          "min": 6,
          "max": 128
        },
        {
          "path": "RequireUppercase",
          "kind": "bool",
          "effectiveValue": true,
          "baselineValue": true,
          "defaultValue": true,
          "source": "file",
          "restartRequired": false,
          "isPendingRestart": false,
          "readOnly": false,
          "sensitive": false
        }
      ]
    }
  ]
}
```

**Four values describe every field, and they answer four different questions.**

| Field | The question it answers |
|---|---|
| `effectiveValue` | What is the API running with right now? |
| `overrideValue` | What has been saved into the database? Absent when nothing has |
| `baselineValue` | What would it fall back to if the override were removed — the configuration-file value, or the shipped default when the files say nothing |
| `defaultValue` | What did this system ship with, regardless of anything this deployment configured? |

`source` names the winner in one word: `database`, `file`, `default` or `secrets`. `kind` is one of `bool`, `int`, `string`, `enum` or `stringArray`, and `min`, `max` and `allowedValues` appear only where a bound exists — send a value outside them and the `PUT` returns 400.

**Some changes only take effect after a restart, and the response says which.** A field with `"restartRequired": true` — `Jwt:Issuer` is one — keeps serving the old value until the process is recycled. Once such a field has been saved but not yet applied, its `isPendingRestart` turns true and the top-level `restartPending` turns true with it, which is what the console's banner reads.

**`dbOverridesUnavailable: true` means the last attempt to load overrides from the database failed and you may be looking at stale file values.** The settings layer fails open on purpose: a database that is briefly unreachable degrades this page rather than stopping the API.

**One key you may expect to find here is deliberately absent.** `SecretManagement:RequiredPermission` is not in the registry because nothing reads it — the permission that guards the secrets endpoints is compiled into the controller and cannot be changed by configuration.
*In code:* `Auth/Auth.Application/SystemSettings/SystemSettingsRegistry.cs`.

---

### 5.23 Images

**Base route:** `/api/v1/Images`

One endpoint, and it is the only way to get a picture into this system. Profile photographs, organization logos, application logos and platform branding all upload here first and are then attached to a record by whichever endpoint owns it.

| Method | Path | What it does | Auth |
|---|---|---|---|
| POST | `/api/v1/Images` | Upload and process an image; returns its storage key and public address | **Authenticated, with no permission code** (`?purpose=Panel`: `applications:update` or `platform-settings:manage`) |

**Any signed-in user may upload an image.** There is no permission attribute on this action, because every account needs to be able to set its own profile picture. What an uploaded image can be *attached* to is gated separately by the endpoint that attaches it.

**The one exception is `?purpose=Panel`, the larger allowance for an image inside a sign-in page design.** It is for the people who edit designs: a token holding `applications:update` (an application's designs) or `platform-settings:manage` (the platform's), with the same wildcard rules as every permission check. Anyone else is refused with `403` and `Auth.Unauthorized` before the file is read. The default purpose stays open to every signed-in user.

#### POST `/api/v1/Images`

**Auth:** Any valid access token; with `?purpose=Panel`, one that holds `applications:update` or `platform-settings:manage`.

**Request:** `multipart/form-data` with **one form field named `file`**. Not JSON, and not a base64 string in a JSON body.

```bash
curl -X POST "https://localhost:5101/api/v1/Images" \
  -H "Authorization: Bearer <your access token>" \
  -F "file=@logo.png"
```

**Run that from the directory that contains `logo.png`**, and replace `<your access token>` with the `token.accessToken` value a sign-in returned. Success prints the two-field JSON body below. A `401` means the token is missing or expired; a certificate complaint means the development certificate is not trusted yet — [§3.7](#37-verifying-the-setup) explains how to fix that once, or add `-k` for a one-off probe.

**Response (200):**

```json
{
  "key": "9c1f4e2ab7d4436f9c0e5a1b2c3d4e5f.webp",
  "url": "https://localhost:5101/uploads/images/9c1f4e2ab7d4436f9c0e5a1b2c3d4e5f.webp"
}
```

**Store the `key`, not the `url`.** The key is what the record keeps; the address is composed from `ImageStorage:PublicBaseUrl` each time it is read, so moving the images to a different host later is a configuration change rather than a data migration.

**An upload that nothing uses is deleted.** A daily sweep removes, with its file, every upload that nobody attached and that no logo, profile picture, template or layout references, once it is older than `ImageStorage:OrphanRetentionHours` (24 by default); an upload that something references is kept for good.
*In code:* `Auth/Auth.Infrastructure/Maintenance/ExpiredDataCleanupWorker.cs` (`ReclaimAbandonedUploadsAsync`).

**Your file is not stored as you sent it.** Every upload is re-encoded to WebP at quality 90, resized so its longest edge is at most 1,024 pixels, stripped of metadata including any GPS coordinates, and written under a random name. The original filename is discarded — which is why the key always ends in `.webp` whatever you sent.

**The limits, and what each one rejects:**

| Setting | Shipped value | Effect |
|---|---|---|
| `ImageStorage:AllowedContentTypes` | `image/png`, `image/jpeg`, `image/webp`, `image/gif` | Anything else is refused |
| `ImageStorage:MaxSizeBytes` | `4194304` — 4 MB | A larger file is refused. The request body limit follows this setting live, so the two can never disagree |
| `ImageStorage:MaxMegapixels` | `24` | A file within the byte limit but enormous in dimensions is refused, which is what stops a decompression attack. Every admitted megapixel costs 4 MB of memory during the decode, so this is a memory budget, not a compatibility ceiling |
| `ImageStorage:MaxEdgePx` | `1024` | Not a rejection — anything larger is scaled down |
| `ImageStorage:PanelMaxEdgePx` | `2048` | The same, for an upload sent with `?purpose=Panel`: an image inside a sign-in page design, which fills half a large screen. The design editor's «Insert image» sends it, and only holders of `applications:update` or `platform-settings:manage` may. Without `purpose`, or with `purpose=Default`, `MaxEdgePx` applies |
| `RateLimiting:ImageUploadConcurrencyLimit` | `2` | How many uploads may be decoding at the same moment, process-wide; the next four wait, anything beyond that is refused with `429` |

Both web applications shrink images in the browser before they upload: anything longer than 2048 px on its longest edge is scaled down (aspect ratio kept, never cropped), decoded with its EXIF orientation honoured, and re-encoded as WebP — or JPEG/PNG where the browser cannot encode WebP — so a phone photo arrives as a few hundred kilobytes instead of being refused for exceeding limits the server would have shrunk it past anyway. The original is sent unchanged whenever the result would not be smaller, or the browser cannot decode the file. The limits above still apply to whatever reaches the server, including uploads that bypass the applications. *In code:* `Auth_UI/packages/api/src/image-downscale.ts`, applied inside `uploadImage`, the single upload path.

**Failures on this endpoint are problems like everywhere else in this API, so branch on `code`.** A refused file is `400` with `Image.FileRequired` (no file, or an empty one), `Image.FileTooLarge`, `Image.QuotaExceeded` (the uploader's images would pass `ImageStorage:MaxBytesPerUser`), `Image.UnsupportedType`, `Image.Invalid` (the file is not a valid image) or `Image.DimensionsTooLarge`; the `detail` of the three limit codes names the limit. A `?purpose=Panel` upload from a token that holds neither `applications:update` nor `platform-settings:manage` is `403` with `Auth.Unauthorized`, refused before the file or the quota is read. A fault in the storage itself — for example an uploads directory the application cannot write to — is `500` with `Image.StorageUnavailable`. More uploads decoding than `RateLimiting:ImageUploadConcurrencyLimit` allows, with the short queue behind it full, is `429` with `Http.RateLimited` and `Retry-After: 5`.
*In code:* `Auth/Auth_API/Modules/Media/Controllers/ImagesController.cs`; the processing is `Auth/Auth.Infrastructure/Services/FileSystemImageStorageService.cs`.

**Uploaded files are served back as static files from `/uploads/images/...`, with no token required.** Anyone holding the address can fetch the image, so do not upload anything through this endpoint that should not be public.

---

## 6. Common Workflows

Each workflow below is a complete ordered sequence: every call in the order it must happen, what comes back from each one, and — where one of the two shipped web applications already does the work — the screen that does it. The applications themselves are described in [4.12](#412-the-two-web-applications); the endpoint contracts they call are in [Section 5](#5-api-reference).

**Two things are assumed true before any of these, because they are the two commonest reasons a first attempt fails.** The API is running on its `https` launch profile ([3.6](#36-running-the-api-and-gateway)), and you are signed in as an account that holds the permission each step names ([3.6c](#36c-sign-in-for-the-first-time)). Where a workflow needs a permission that only `super-admin` holds on a freshly published database, it says so at the top rather than at the point of failure.

### 6.1 Sign Up: the Address, the Code, then the Name and Password

**Nothing is created until the mailed code comes back, and the last request signs the person in.** Those two facts decide the whole shape of this flow: it is three calls, the address is proven before a password is ever asked for, and there is no separate login at the end.

**Step 1 — Send the code.** `POST /api/v1/auth/registration/start`, anonymous.

```json
{
  "email": "newuser@example.com",
  "preferredLanguage": "en"
}
```

**Success is 200** with the handle for the next two calls, the masked address, and when the code expires:

```json
{
  "pendingId": "opaque-handle",
  "maskedEmail": "n***r@example.com",
  "expiresAt": "2026-03-12T10:15:00Z"
}
```

This answer is the same for every address, whether or not it already has an account; the difference is in the mail. **No account exists yet.** If the code never arrives, call Step 1 again: a new code is mailed and the old one is voided, up to three messages a minute per address.

**Step 2 — Check the code.** `POST /api/v1/auth/registration/verify`, anonymous, with the handle and the six digits. Success is **204** and says nothing else. This step exists so a screen can ask for a name and a password only from someone who has already proven the mailbox; an API client that already holds all three may skip it.

```json
{
  "pendingId": "opaque-handle",
  "otp": "123456"
}
```

**Step 3 — Create the account, which also signs the person in.** `POST /api/v1/auth/registration/complete`, anonymous. Send the handle and the code again, the password and the name — and **not** the email address; the handle already stands for it.

```json
{
  "pendingId": "opaque-handle",
  "otp": "123456",
  "password": "SecureP@ssw0rd!",
  "firstName": "Jane",
  "lastName": "Doe"
}
```

**Success is 200 carrying a full login response** — access token, refresh token and user — with the address already confirmed, and the identity-provider sign-in cookie set on the same response. **The person is now signed in. There is no verification step after this and no separate login call.**

**Three answers mean "stop and sign in instead".** `409 User.DuplicateEmail` means the address gained an account while the code was being typed, or this very request was sent twice; `409 User.AccountCreatedSignInRequired` means the account was created but the session could not be issued; both are answered by `POST /api/v1/auth/login` with the new password. A `400 EmailVerification.*` code at this step means the code was wrong, expired, or spent: go back to Step 2, or to Step 1 for a fresh code.

**`POST /api/v1/auth/verify-email` and `POST /api/v1/auth/resend-verification-email` are not part of this flow any more.** They remain for an account that exists with an unconfirmed address — one an administrator created, or one signed in with a correct password before confirming — and for that case the email-keyed verify-email still confirms the address and signs the person in. Both answer a confirmed address exactly as they answer an unknown one.

**In the accounts application this is `/register`, then `/register/verify`, which asks for the name and password once the code matched** (OI-215: the sign-up starts and checks the code through `email-code/start` and `email-code/verify`; with email sending off there is no sign-up, and the page says a new account needs a code sent to its address). The identity of the pending sign-up is kept in the tab across a reload of the code screen; the code itself is kept in memory only, so a reload after it matched asks for it again. Signing in with a correct password on an account whose address is still unconfirmed does not show an error either: it sends the person to `/verify-email`, where confirming the code signs them in.
*In code:* `Auth_UI/apps/accounts/src/pages/auth/registration-flow.ts`; the sign-in branch is `Auth_UI/packages/auth/src/pages/login.tsx:110-115`.

**No welcome email is sent after registration.** `welcome-email` is a seeded notification type, and it is the only seeded type with no template of its own, so there is nothing for the system to render.

### 6.2 Sign a Person In From Your Own Application (Authorization Code + PKCE)

**This is how an application that is not part of this repository signs people in, and it is what both shipped applications do.** Your application never sees anyone's password. It sends the browser here, the person signs in on the accounts application, and your application receives a one-time code that it trades for tokens. PKCE — Proof Key for Code Exchange — is what stops a stolen code from being usable by anyone but the application that started the flow. The full eight-step mechanism and both endpoint contracts are in [5.2](#52-authentication); this workflow is the setup you must do first, and the order to do it in.

**Three things must be true before the first redirect, and each one fails in a different way.**

1. **The application must be registered, and your callback address must be on its list.** `POST /api/v1/applications` with `code` — which is what OAuth calls the `client_id` — and `redirectUris` containing the exact address, character for character. In the console this is the **Applications** page, the **New application** button, and then the application's own page. Permission: `applications:create`, which no seeded role holds; see the warning at the top of [6.6](#66-set-up-an-application-with-its-own-roles-and-permissions).
2. **If the application's access mode is `Restricted`, the person must be on its access list.** `Restricted` is the default for a newly created application. Add them with `POST /api/v1/applications/{id}/access`, supplying `userId` and, ideally, a `roleId` — the access list opens the door but grants nothing, so somebody admitted without a role signs in able to do nothing.
3. **The accounts application must be running and reachable at the address in `IdentityProvider:AccountsBaseUrl`.** That is where the browser is sent to type a password. In development it is `https://localhost:5174`.

**Then the flow itself, in five steps.**

1. **Your application invents a random string, keeps it, and hashes it.** The string is the `code_verifier` and never leaves your application. Its SHA-256 hash, base64url-encoded, is the `code_challenge`.
2. **Send the browser to the authorize endpoint** with the challenge and your callback address:

   ```text
   GET https://localhost:5101/api/v1/auth/authorize
       ?response_type=code
       &client_id=my-app
       &redirect_uri=https://localhost:5173/callback
       &code_challenge=E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM
       &code_challenge_method=S256
       &state=opaque-value-the-app-checks-later
   ```

3. **The person signs in — but only if they have to.** If the browser already carries a valid `auth_idp` cookie from an earlier sign-in, this step is skipped entirely and they are never shown a password box. Otherwise the browser is redirected to the accounts application's `/login` page, and returned here afterwards.
4. **The browser arrives at your `redirect_uri` with `code` and your original `state` attached.** Check that `state` matches the one you sent; that check is how you detect a forged return. **The code is valid for 60 seconds and can be used exactly once.**
5. **Exchange the code for tokens from your own server-side or client code.** This call is a form post, not JSON, and its response uses `snake_case` — both differ from every other endpoint in this API. Run this from any directory; it talks to the API over the network:

   ```bash
   curl -X POST https://localhost:5101/api/v1/auth/token \
     -H "Content-Type: application/x-www-form-urlencoded" \
     -d "grant_type=authorization_code" \
     -d "code=THE_ONE_TIME_CODE" \
     -d "redirect_uri=https://localhost:5173/callback" \
     -d "client_id=my-app" \
     -d "code_verifier=THE_RANDOM_STRING_FROM_STEP_1"
   ```

   **You should see** HTTP 200 and a body containing `access_token`, `token_type`, `expires_in`, `refresh_token` and `refresh_expires_in`. Replace the two capitalised values with the code from Step 4 and the verifier from Step 1.

**There is no client secret anywhere in this flow, and that is deliberate.** A browser application is a public client, so it does not authenticate itself at the token endpoint. PKCE takes the secret's place and is mandatory. A server-side application may add a signed client assertion instead of a secret (confidential mode, `ReadMe/APPLICATION_INTEGRATION_GUIDE.md`).

**Three failures account for almost every problem, and they look nothing alike.**

- **400 Bad Request with no redirect at all** means the `client_id` is unknown or the `redirect_uri` is not on that application's list. The API refuses to redirect to an address it has not verified.
- **The sign-in loops back to `/login` forever, with no error message**, means the browser is discarding the `auth_idp` cookie. That happens when anything in the chain is plain HTTP instead of HTTPS, or when `Cors:AllowedOrigins` contains `"*"`. [Section 10](#10-troubleshooting) covers both.
- **The token exchange returns an error about the code** means the 60 seconds elapsed, or the code was already spent. Start again from Step 2.

### 6.3 Turn On Two-Factor Authentication, and Handle the Sign-In It Changes

Two-factor authentication means the person proves who they are twice: with a password, and then with a six-digit code from an authenticator application on their phone. TOTP — Time-based One-Time Password — is the standard those applications implement.

**Step 1 — Ask for a secret.** `POST /api/v1/auth/2fa/setup`, authenticated. Returns 200 with `secret`, `qrCodeUri` and `emailCodeRequired`.

**Step 2 — The person scans that QR code** with an authenticator application such as Google Authenticator or Authy. Nothing has changed on the account yet.

**Step 3 — Prove the scan worked, and switch it on.** `POST /api/v1/auth/2fa/enable`, authenticated, with `{ "code": "123456" }` taken from the application. Returns 200 with an array of recovery codes. **When `setup` answered `emailCodeRequired: true`**, the account is binding its first second factor while email is on, so it must also prove its mailbox: first call `POST /api/v1/auth/2fa/email-code` (authenticated, no body) — a six-digit code goes to the confirmed address, and the answer names that address masked — then send `{ "code": "123456", "emailCode": "654321" }`. Without the emailed code the answer is 400 `TwoFactor.EmailCodeRequired`.

**Step 4 — Store the recovery codes.** **They are shown exactly once.** They are the only way back in for somebody who loses the phone.

**Step 5 — Change your sign-in code, because signing in is now two calls instead of one.** This is the step most clients forget, and forgetting it produces a client that appears to sign people in and then fails on every request afterwards.

From now on `POST /api/v1/auth/login` for this account returns **200 with `requiresTwoFactor: true` and a `twoFactorChallengeToken`, and with no tokens and no user object**. Nobody is signed in yet. The client shows a code box and then calls `POST /api/v1/auth/2fa/verify` — which is **anonymous**, because the caller has no token — with the challenge token and the six-digit code:

```json
{
  "challengeToken": "opaque-challenge-string",
  "code": "123456",
  "useRecoveryCode": false
}
```

That second call returns the real login response and sets the sign-in cookie. Set `useRecoveryCode` to `true` when the person is typing one of their saved recovery codes instead of an application code. **Check `requiresTwoFactor` before you read `token`.**

**Turning it off** is `POST /api/v1/auth/2fa/disable`, authenticated from a sign-in or a proof in place no older than `TwoFactor:ReauthenticationMaxAgeMinutes`, with an authenticator code — or a recovery code and `"useRecoveryCode": true` — 204 No Content. It signs out every other session and emails the owner (when `Email:Enabled`). **Setup, the email code and enable need the same recent sign-in**: on **403 `Auth.ReauthenticationRequired`** prove the person in place (`auth/reauthentication`) or send them to sign in again, then retry.

**In the applications:** both of them carry the same **Profile** page with its security area, so an administrator turns this on for themselves in the console and an end user turns it on in the accounts application. Steps 1 to 4 are that screen; when setup asks for the emailed code, it shows a second field with its own **Send code** button — or, for an address that is not confirmed yet, a **Confirm email** button that confirms it first. Step 5 is the shared `/two-factor` challenge page, which both applications also have.
*In code:* `Auth_UI/packages/account/src/pages/profile/profile-security.tsx`.

**Without an authenticator app, the emailed code is the second step instead.** The same security area holds a **2-Step Verification** section with two methods, **Authenticator app** and **Code by email**: `POST /api/v1/auth/2fa/email/enable` emails a code, `POST /api/v1/auth/2fa/email/confirm` with it binds the factor and shows the recovery codes once. From then on the login response lists `twoFactorMethods: ["email", "recovery"]` and carries `twoFactorEmailCode`, since the server emailed the code with the challenge; the `/two-factor` page asks for it at once, offers the resend after a minute (`POST /api/v1/auth/2fa/verify/email-code`), and sends the code to `verify` with `"method": "email"`. It is weaker than the app — whoever holds the mailbox holds it — so no two-factor policy counts it, and the card says so. Turning it off is `POST /api/v1/auth/2fa/email/disable`: with no body it emails a code (202), with that code or a recovery code it switches off (204). Setting up an app later replaces it; `enable` then also takes that emailed code or a recovery code (`replacementProofCode`).
*In code:* `Auth_UI/packages/account/src/pages/profile/email-code-card.tsx`; the sign-in page is `Auth_UI/packages/auth/src/pages/two-factor-verify.tsx`.

Full request and response shapes are in [5.3](#53-two-factor-authentication).

### 6.4 Reset a Forgotten Password

**Step 1 — Start the reset.** `POST /api/v1/auth/forgot-password`, anonymous, with `{ "email": "user@example.com" }`. Returns 200 with a deliberately vague message: **the answer is the same whether or not that address has an account**, so the endpoint cannot be used to discover which addresses exist.

**Step 2 — The person receives an email containing a link.** The link's origin comes from the configuration key `Email:FrontendBaseUrl`, and it lands on `/reset-password` in the accounts application, with the token after `#` so that no server receives it in an address. **When email is enabled, that key must be an absolute address or the API refuses to start** — deliberately, because a relative value would produce reset links that go nowhere and fail silently ([3.4](#34-configuration-reference)).

**Step 3 — Set the new password.** `POST /api/v1/auth/reset-password`, anonymous:

```json
{
  "token": "reset-token-from-the-emailed-link",
  "newPassword": "NewSecureP@ss1!",
  "confirmNewPassword": "NewSecureP@ss1!",
  "terminateSessions": true
}
```

**There is no email field, and adding one would be a mistake.** The token identifies the account entirely on its own — the server looks the request up by a hash of the token. An address alongside it would add nothing and would hand an attacker a way to test whether an address exists.

**Success is 204 No Content.**

**This endpoint is on the stricter of the two rate-limit policies.** `password-reset` allows 10 requests per 60 seconds per client IP address; every other anonymous endpoint in this area uses `login`, which allows 20.

### 6.5 Invite Somebody Into an Organization, and Have Them Accept

**The flow forks depending on one thing: whether the invited person already has an account.** Skipping the call that tells you which is the usual reason this workflow breaks.

**Step 1 — Send the invitation.** `POST /api/v1/organizations/{id}/invitations`. Permission: `org:members:invite`.

```json
{
  "email": "invitee@example.com",
  "roleId": "10000000-0000-0000-0001-000000000003",
  "languageCode": "ar"
}
```

`email` and `roleId` are required; `roleId` is the organization membership role they will hold. `languageCode` is optional and decides which of the seven languages the email is written in — left out, the system uses the invitee's own profile language if they already have an account, and otherwise the language of your request.

**Success is 201** with an `OrganizationInvitationDto`. **The identifier field is `id`, not `invitationId`.** The token is not in the body: it goes to the invited mailbox and nowhere else.

```json
{
  "id": "d1e2f3a4-0000-0000-0000-000000000001",
  "organizationId": "7c9e6679-7425-40de-944b-e07fc1f90ae7",
  "organizationName": "Acme Corporation",
  "email": "invitee@example.com",
  "roleId": "10000000-0000-0000-0001-000000000003",
  "roleCode": "org-member",
  "roleName": "Organization Member",
  "status": "Pending",
  "expiresAt": "2026-03-17T00:00:00Z",
  "isExpired": false
}
```

**An invitation lasts 7 days**, which is a constant in the handler rather than a configurable setting. **If the invitation email fails to send the call still succeeds**, because the invitation stands without it. Resending the invitation sends a new email.

In the console this is **Organizations**, then the organization, then **Invite member** on its members list.

**Step 2 — Find out which path applies.** `POST /api/v1/invitations/preview`, anonymous, takes `{ "token": "…" }` and shows what the invitation is for and, critically, **`userExists`**: `true` means the invited address already has an account, `false` means it does not. `isExpired` tells you whether the seven days have run out.

**Do not branch on `isAlreadyMember`.** The field is on the object and no code path ever sets it, so it is always `false` and tells you nothing.

**Step 3a — They already have an account (`userExists: true`).** They sign in first, then call `POST /api/v1/invitations/accept` with their bearer token and the body `{ "token": "…" }`. Success is 200:

```json
{
  "success": true,
  "organizationId": "7c9e6679-7425-40de-944b-e07fc1f90ae7",
  "organizationName": "Acme Corporation",
  "roleName": "Organization Member",
  "message": "Successfully joined the organization.",
  "messageCode": "Invitation.Joined"
}
```

**The field is `roleName`; there is no `role` field.** Accepting an invitation that was already accepted is a **success**, not an error — the same 200 comes back with `messageCode: "Invitation.AlreadyMember"` — so a client retrying after a dropped connection does not have to treat the second attempt as a failure.

**Step 3b — They do not have an account (`userExists: false`).** They call `POST /api/v1/invitations/register`, which is **anonymous** and creates the account and joins the organization in one step. They do **not** register through the ordinary registration endpoint first.

```json
{
  "token": "the-token-from-the-link",
  "password": "SecureP@ssw0rd!",
  "firstName": "Jane",
  "lastName": "Doe"
}
```

**There is no email field here either** — the address comes from the invitation, so an invitee cannot redirect it to a different mailbox. Success is **200, not 201**, and carries **no tokens**: the new account's address is already treated as confirmed, no verification email is sent, and the person now signs in normally.

**In the applications:** both branches are the accounts application's `/accept-invitation` screen, which serves anonymous and signed-in visitors alike. The console's `/accept-invitation` route is only a redirect to it.

Full contracts are in [5.9](#59-invitations).

### 6.6 Set Up an Application With Its Own Roles and Permissions

**Every step needs a platform permission: `applications:create`, `permissions:create`, `roles:create` and `users:manage-roles`.** The seeded `admin` role holds all four through its area wildcards, and `super-admin` holds them through `*`.

**On a fresh database, sign in as the seeded administrator, at the address you gave `Auth_Setup`** ([§3.6c](#36c-sign-in-for-the-first-time)), the only account that can sign in. [Section 11](#11-permission-matrix) lists who holds what.

**Step 1 — Register the application.** `POST /api/v1/applications`. Permission: `applications:create`.

```json
{
  "code": "CRM",
  "name": "Customer Relationship Manager",
  "redirectUris": ["https://crm.example.com/signin-callback"]
}
```

Success is 201 with an `ApplicationDto`. **Keep two values from it.** `id` is the identifier the next steps need. `code` is the public client identifier that the authorization-code flow calls `client_id` ([6.2](#62-sign-a-person-in-from-your-own-application-authorization-code--pkce)), and it can never be changed afterwards.

**Step 2 — Create the permission codes this application will check for.** `POST /api/v1/permissions`, once per code. Permission: `permissions:create`.

```json
{
  "applicationId": "app-guid",
  "code": "crm:leads:read",
  "name": "Read Leads"
}
```

Repeat for `crm:leads:create`, and — if you want one code that covers the others — `crm:leads:*`.

**Wildcards match by string prefix and nothing else, so pick the codes carefully.** A held code ending in `:*` matches everything that starts with the part before it: `crm:leads:*` satisfies `crm:leads:read`. But a code **without** the trailing `:*` grants nothing below it, `crm:*:read` matches nothing at all, and matching is on the text of the code, not on any tree structure. [4.4](#44-permission-based-authorization) sets out exactly what matches and what does not.

**Step 3 — Create roles that bundle those permissions.** `POST /api/v1/roles`. Permission: `roles:create`.

```json
{
  "applicationId": "app-guid",
  "code": "crm-editor",
  "name": "CRM Editor",
  "permissionIds": ["read-permission-guid", "create-permission-guid"]
}
```

The code is stored lowercase. Every permission in `permissionIds` must be one this application owns (step 2): a global code or another application's is refused with `Role.PermissionNotForApplication`.

**Step 4 — Assign a role to a person.** `POST /api/v1/users/{userId}/roles` with `{ "roleId": "crm-editor-guid" }`. Permission: `users:manage-roles`. Success is 204 No Content.

**Step 5 — Wait for the person's token to catch up, or make them sign in again.** A person's permissions travel inside their access token, so **assigning a role changes nothing for anybody who is already signed in until they hold a new token**. A new token arrives either when they sign in again, or on their client's next token refresh — at most `Jwt:AccessTokenLifetimeMinutes` away, which the shipped configuration sets to 15. The refresh re-reads roles and permissions from the database, so no sign-out is strictly required.
*In code:* `Auth/Auth.Application/Features/Authentication/RefreshToken/RefreshTokenCommandHandler.cs:190-197`.

**In the console** these four steps are the **Applications**, **Permissions**, **Roles** and **Users** pages, in that order.

### 6.7 Rotate an API Key Without an Outage

An API key is a long-lived secret string that a service presents instead of a person signing in. Rotating one replaces it while leaving the old one working for a while, so a running service can be switched over without downtime.

**Step 1 — Rotate.** `POST /api/v1/apikeys/{id}/rotate`. Permission: `apikeys:rotate`. The body is optional; omitting it gives a 60-minute grace period.

```json
{
  "gracePeriodMinutes": 120
}
```

Success is 200:

```json
{
  "newApiKey": "ak_prod_Zx4Nm8Qr2Tv6Yb1Dc9Fg3Hj5Kl7Pw0S",
  "newApiKeyId": "c3d4e5f6-0000-0000-0000-000000000002",
  "newKeyPrefix": "ak_prod_",
  "oldKeyExpiresAt": "2026-03-12T15:30:00Z",
  "oldApiKeyId": "b2c3d4e5-0000-0000-0000-000000000001",
  "message": "New API key generated successfully. Old key will remain valid until 2026-03-12 15:30:00 UTC. Please update your applications to use the new key before the grace period ends.",
  "messageCode": "ApiKey.Rotated"
}
```

**This response is the only time the new key is readable.** The database stores an Argon2id hash of it and nothing else, so a key that is not captured here is gone.

**`message` arrives already translated into the caller's language**, with the old key's expiry substituted into the sentence — one of only three translated success messages in the whole system. Display `message`; branch on the stable `messageCode`, and never assemble your own sentence from it.

**Step 2 — Move every consumer onto `newApiKey` before `oldKeyExpiresAt`.** Nothing does this for you, and nothing warns you as the deadline approaches.

**Step 3 — The old key stops working by itself.** Rotation does **not** revoke it; it sets an expiry on it `gracePeriodMinutes` from now, or leaves its own when that comes first. The new key inherits the old one's application, environment, scopes, address list and expiry date, and is named `<old name> (rotated)`.

**Rotation copies the scopes, and asks about them as creation does (OI-128 PR B).** You must hold every scope the key carries (`Permission.CannotGrantHigher` otherwise), for as long as the key lasts (`Permission.CannotGrantBeyondOwnEnd` otherwise), each must still be an active permission of the application (`ApiKey.ScopeNotForApplication`), and a key with no scope cannot be rotated (`ApiKey.ScopesRequired`: create a new key). The new key, its scopes and the old key's end are written in one transaction, and the rotation is audited as `apikey.rotated`. The answer carries `Cache-Control: no-store`.
*In code:* `Auth/Auth.Application/Features/ApiKeys/RotateApiKey/RotateApiKeyCommandHandler.cs`; `Auth/Auth.Application/Features/ApiKeys/Common/ApiKeyScopePolicy.cs`.

**Rotating a key that is already revoked returns 409** with the error code `ApiKey.AlreadyRevoked`, and one that has expired **409 `ApiKey.CannotRotateExpired`**: create a new key.


### 6.8 Edit and Publish a Notification Template

**Every word this system emails lives in the database, so changing an email is an edit-and-publish, not a redeployment.** In the console it is **Notifications → Templates**, then the template you want. What happens after a message is sent is [4.10](#410-how-a-notification-becomes-an-email); the endpoint contracts are [5.14](#514-notification-templates).

**Three permissions are involved.** `notification-templates:read` opens the page, `notification-templates:manage` saves a draft, `notification-templates:publish` publishes one. The seeded `admin` role holds all three through `notification-templates:*`.

**Step 1 — Open the template.** `GET /api/v1/notification-templates/{id}` returns the template with its published version, its draft if there is one, and every translation.

**Step 2 — Understand what you are about to edit.** A template holds two pointers: a **published** version, which is what actually gets sent, and a **draft**, which is what you are editing. **A draft is never sent to anyone.** Your first save creates the draft automatically, as a copy of the published version numbered one higher; if a draft already exists, you carry on editing that one.

**Step 3 — Save the draft.** `PUT /api/v1/notification-templates/{id}/draft`:

```json
{
  "translations": [
    {
      "languageCode": "en",
      "subject": "Confirm your email address",
      "bodyHtml": "<p>Hello {{ user.firstName }}, your code is {{ code }}.</p>",
      "bodyText": null
    }
  ],
  "removeLanguages": [],
  "changeNote": "Reworded the subject line",
  "expectedModifiedAt": "2026-03-10T09:12:00Z"
}
```

**Saving runs the text through the template renderer first and refuses a syntax error**, so a broken template can never reach the draft. `expectedModifiedAt` is the concurrency check: send back the value you read, and if somebody else saved in the meantime you get **409** and nothing is written.

**Step 4 — Look at it before you commit to it.** `POST /api/v1/notification-templates/preview` renders your editor buffer on the server, using the notification type's sample data and the published layout, and saves nothing. **What you see is exactly what a real send produces**, with one exception: the console does not show a picture from a host that is neither the API nor named in its build setting `VITE_EMAIL_IMAGE_ORIGINS`. The email still carries that picture. To go further, `POST /api/v1/notification-templates/{id}/test-send` with `languageCode` and `recipientEmail` sends one real message and returns 204. To your own confirmed address it goes at once; to any other it needs a recent proof of who you are (403 `Auth.ReauthenticationRequired` otherwise), and the console asks for it.

**Step 5 — Publish.** `POST /api/v1/notification-templates/{id}/publish`. In the console the **Publish** button stays disabled while you have unsaved edits, so save first.

Four things about publishing are easy to get wrong from the endpoint name alone.

1. **Publishing moves a pointer. It copies nothing and deletes nothing.** The version that was published stays in the history, which is what makes rolling back instant and lossless. Publishing also clears the draft pointer — the draft you published *is* the published version now, and there is no draft any more.
2. **All languages go live together.** There is one pointer per template, not one per language, so you cannot ship the French text while holding the Arabic back.
3. **The publish check is stricter than the save check.** Every language of the draft is rendered against the type's sample data with unknown variables treated as failures, and one bad language blocks the publish for all of them — the error names the language that failed.
4. **Publishing is refused unless the template's own default language has a translation.**

**Step 6 — Undo, three different ways.** `POST /{id}/rollback` points the published pointer back at an earlier version. `POST /{id}/versions/{versionId}/restore-draft` copies an old version into a new draft, and is refused if a draft is already pending. `DELETE /{id}/draft` throws the draft away and deletes its row, returning **200 with the template**, not 204.

**A published template is cached in the API's memory for 15 minutes.** Publishing, unpublishing and rolling back **through these endpoints** clear that cache immediately, so a change made in the console is live at once. **Editing the rows directly in SQL does not clear it**, and such a change can take up to 15 minutes to appear.
*In code:* `Auth/Auth.Infrastructure/Notifications/TemplateCache.cs`.

**A template on the `Sms` or `Push` channel cannot be delivered.** Those values exist in the enumeration and can be stored, but only the email channel has a delivery strategy registered; anything queued on the other two fails and retries until it dead-letters.

### 6.9 Change a System Setting From the Console, and Know Whether It Took Effect

**Settings changed here are stored in the database and win over the configuration files, so you do not edit `appsettings.json` and you do not redeploy.** Only the fields you actually override are stored; everything else keeps coming from the files. In the console it is the **System settings** page; the contract is [5.22](#522-system-settings). Permission: `system-settings:manage`, which on a fresh database only `super-admin` holds.

**Step 1 — Read the section first.** `GET /api/v1/admin/system-settings` returns all 22 sections. For every field it reports four values — what the API is running with, what the database overrides, what it would fall back to, and what shipped — plus a one-word `source` naming the winner.

**Step 2 — Note two things before you change anything.** The section's `rowVersion`, which you must echo back, and the field's `restartRequired`, which decides Step 4.

**Step 3 — Write the whole section back.** `PUT /api/v1/admin/system-settings/{sectionKey}`:

```json
{
  "overrides": {
    "MinimumLength": 12,
    "RequireUppercase": true
  },
  "rowVersion": "AAAAAAAAB9E="
}
```

**This is a replace, not a patch, and getting it wrong silently undoes work.** Any field you leave out of `overrides` stops being overridden and reverts to its configuration-file value. Send the complete set every time, including the fields you are not changing. A section that has never been overridden has `rowVersion: null` — send `null`. **A stale `rowVersion` returns 409 and writes nothing**, which means somebody else saved that section since you read it.

**Step 4 — Find out whether the change is live. There are exactly two outcomes, and the field told you which in Step 2.**

- **`restartRequired: false` — the change is already in force.** Saving re-runs the database configuration provider inside the running process and every consumer rebinds. A five-minute timer is the safety net for changes made straight in SQL rather than through this endpoint. Rate limits, allowed CORS origins, logging levels and health-check detail all work this way.
- **`restartRequired: true` — nothing has changed yet, and will not until the process is recycled.** The field's `isPendingRestart` turns true and the top-level `restartPending` turns true with it, which is exactly what the console's banner is reading. These are the restart-required fields: `Jwt:Issuer`, `Jwt:Audience`, `Jwt:ClockSkewSeconds`, `Password:Argon2MemorySize`, `Password:Argon2Iterations`, `Password:Argon2Parallelism`, `Password:Pepper:Enabled`, `IdentityProvider:IdpSessionCookieName`, `GeoIp:Enabled`, `GeoIp:DatabasePath`, `ImageStorage:RequestPath` and `AccountDeletion:RunEncryptionMigration`.

**To perform that restart in development:** press `Ctrl+C` in the terminal running the API, then, from `Auth/Auth_API/`, run it again:

```bash
dotnet run --launch-profile https
```

**You should see** `Now listening on: https://localhost:5101`, and `restartPending` back to `false` the next time you read the settings. On a Windows server under Internet Information Services (IIS), recycle the application pool instead.

**Step 5 — Undo a section.** `POST /api/v1/admin/system-settings/{sectionKey}/reset` drops every override in that section, so it falls back to the files.

**Three sections cannot be written at all, and the response says so with `"editable": false`.** `DataProtection`, `SecretManagement` and `ConnectionStrings` are read before the database layer exists — the process needs them to reach the very database that would hold their overrides. They are information cards. Key material is managed through [5.12](#512-secrets-admin) instead.

**A gateway setting needs one extra wait that the console cannot show you.** The API Gateway is a separate process that cannot read the database; it polls the API and picks up changed limits within one poll interval, 30 seconds by default.

**`dbOverridesUnavailable: true` in the response means you may be looking at stale file values**, because the last attempt to load overrides from the database failed. The settings layer fails open deliberately: a database blip degrades this page rather than stopping the API.

### 6.10 Delete an Account — the Self-Service Way and the Administrative Way

**These are two entirely different mechanisms, not two entrances to one.** A person deleting their own account gets a 30-day grace window and can change their mind. An administrator deleting somebody else's account performs a reversible soft delete, which a second and irreversible call can then turn into a real destruction.

#### The person deletes their own account, from inside the application

**Step 1 — Ask for a code.** `POST /api/v1/users/me/deletion/send-code`, authenticated. Returns 202 Accepted and emails a six-digit code.

**Step 2 — Confirm with that code.** `POST /api/v1/users/me/deletion` with `{ "otpCode": "123456" }`. **Being signed in is not enough, on purpose**: the code is a fresh proof that the person still controls the mailbox, and it is demanded even of accounts that sign in through Google or Apple and therefore have no password to re-enter. Returns 202 with `graceEndsAtUtc`.

**Step 3 — What happens when, which is not what most people assume.** The account is deactivated **immediately** and every session is revoked, so the person is signed out everywhere at once. The account itself is destroyed only when the grace window closes, at the moment given in `graceEndsAtUtc` — `AccountDeletion:GraceDays` after the request, which the shipped configuration sets to 30.

**Step 4 — Undoing it during the window.** `POST /api/v1/auth/deletion/recover`, anonymous, with `email`, `password` and, for an account with two-factor turned on, `twoFactorCode`. Success cancels the deletion, restores the account **and signs the person in**, returning the same body as an ordinary login. For an account with no password, `POST /api/v1/auth/deletion/recover-external` does the same with a Google or Apple identity token.

**In the accounts application:** **Profile → the danger zone**, which then lands on `/deletion-scheduled`. During the grace window signing in does not show an error — the login screen recognises the pending deletion and routes the person to `/account-recovery`, with the deadline in the message.
*In code:* `Auth_UI/packages/account/src/pages/profile/profile-danger-zone.tsx:71-99`; `Auth_UI/packages/auth/src/pages/login.tsx:119-123`.

#### The person deletes their own account without being able to sign in

**These two endpoints exist because an app-store listing must offer account deletion to somebody who has forgotten their password.**

**Step 1 — Request a code by address alone.** `POST /api/v1/auth/deletion/request` with `{ "email": "user@example.com" }`, anonymous. Returns 202. **The answer is identical whether or not that address has an account**, so it cannot be used to discover which addresses exist. While the account has a live code, asking again sends nothing and that code keeps working.

**Step 2 — Confirm.** `POST /api/v1/auth/deletion/confirm` with `email` and `otpCode`, anonymous. Returns 202. A code is used once, so a second request with the same code is refused, and the deletion stays as it was scheduled. From here the same 30-day grace window and the same two recovery endpoints apply.

**In the accounts application:** `/delete-account`. The login page deliberately does not link to it.

#### An administrator deletes somebody else's account

**Step 1 — Soft delete.** `DELETE /api/v1/users/{id}`. Permission: `users:delete`. Returns 204. **Nothing is destroyed.** The row stays, marked deleted with a timestamp, and disappears from ordinary listings; only a caller holding `users:manage` can see it again by asking for `includeDeleted=true`. This is the delete the console offers.

**Two rules refuse it.** The built-in system account cannot be deleted. And an account that owns an organization with other members in it cannot be deleted until that organization is transferred or emptied — an owned organization with no other members is deleted along with the account.

**Step 2 — Permanent deletion, which is optional and irreversible.** `DELETE /api/v1/users/{id}/permanent`. Permission: **`users:purge`**, a code of its own, apart from the `users:delete` of the soft delete and the `users:manage` that locks accounts. **The account must already be soft-deleted**; calling this on a live account returns the error code `User.NotSoftDeleted`.

**What "permanent" means here, precisely — three kinds of data are treated three different ways.** A tombstone is written **first**, before anything is destroyed, so that a failure part-way through cannot lose the record that a deletion happened. Credentials and personal data are then deleted outright. The audit trail and the sign-in history are **anonymized, never deleted**: those rows survive with the identity stripped, and anything the deleted account performed is re-attributed to the built-in system account, so the security record stays intact while the person does not.

**The email address can never be registered again.** The tombstone holds a keyed hash of it, and every path that creates a user checks that registry. A re-registration attempt returns the ordinary "email already taken" conflict — byte for byte the same answer as any duplicate — so nothing about the deletion leaks. The tombstone is kept for `AccountDeletion:IdentifierReservationDays`, shipped as 1095 days. **This is why `AccountDeletion:IdentifierHmacKeyPlain` must never be rotated** ([3.3](#33-first-startup-and-secret-generation)): replacing it orphans every reservation at once.

**In the console:** **Users**, then the row's action menu for the soft delete. To reach the permanent one, turn on **Show deleted** — the toggle appears only for callers holding `users:manage` — and the deleted row's single available action, for a holder of `users:purge`, is **Delete permanently**, which makes you type the account's email address to confirm.

---

## 7. Database Schema Overview

**The database has 52 tables, and they live in 6 folders that are also how you should think about them.** Each folder under `Auth/Auth_DB/dbo/Tables/` is one group, and every table in the repository is one `.sql` file in one of those folders.

| Group folder | Tables | What the group is for |
|---|---|---|
| `Core/` | 11 | Who exists, what they may do, and which applications they may do it in |
| `Authentication/` | 7 | The record of people signing in and the tokens and sessions that result |
| `Security/` | 16 | Everything that proves an identity or destroys one: codes, keys, hashes and the audit trail |
| `Organizations/` | 7 | Tenant organizations, their members and what those members hold inside them |
| `Notifications/` | 6 | Every message the platform sends, its content, its versions and its delivery log |
| `System/` | 6 | Platform-wide configuration, branding, sign-in page designs and the privacy policy |
| **Total** | **52** | |

**Everything below is one plain sentence per table.** Where a table is documented in more detail elsewhere in this guide, the section is linked.

### Core (11 tables)

| Table | What it holds |
|---|---|
| `Users` | The platform account itself: identity, credentials, profile, lockout state and soft-delete state |
| `Applications` | The client applications registered with this platform, with their sign-in policy switches |
| `ApplicationRedirectUris` | The exact-match list of callback addresses each application is allowed to be sent back to, used by the authorization-code flow |
| `ApplicationPostLogoutRedirectUris` | The exact-match list of addresses each application's users may be sent back to after signing out, used by the end-session endpoint (`post_logout_redirect_uri`) |
| `ApplicationUserAccess` | One row per person individually admitted to an application; read only when that application's access mode is `Restricted` |
| `Roles` | Named role definitions, either global or scoped to one application |
| `Permissions` | The permission codes themselves, written `{application}:{resource}:{action}`, with their wildcard and level metadata |
| `RolePermissions` | Which permissions each role grants |
| `UserRoles` | Which roles each person holds, optionally scoped to one application and optionally time-limited |
| `UserPermissions` | Permissions granted straight to a person, bypassing roles entirely |
| `UserUiPreferences` | Per-person display preferences, one JSON value per allow-listed key |
| `UserListViews` | The saved views of the console's Users page: a name for filters, an order and columns, private to its owner or shared |
| `PermissionImplications` | Rows saying "holding permission A also grants B". **These are stored for the administration screens and have no effect on authorization** — nothing walks them at sign-in time |

### Authentication (7 tables)

| Table | What it holds |
|---|---|
| `RefreshTokens` | HMAC-SHA256 hashes of issued refresh tokens, with the chain of rotations and revocations behind each one |
| `UserSessions` | One row per device session, per application, with how the session was attributed and how it ended |
| `UserKnownDevices` | Device signatures a person has signed in from before, which is what makes a new-device alert possible |
| `IdpSessions` | The server side of the identity-provider sign-in cookie — the thing that lets the authorization-code flow recognise somebody who is already signed in |
| `LoginAttempts` | One row per sign-in ceremony, not per HTTP request, with its outcome and a human-readable failure reason |
| `ExternalAuthProviders` | The catalogue of social sign-in providers and whether each is switched on |
| `UserExternalLogins` | The link between a platform account and its Google or Apple identity |

### Security (16 tables)

| Table | What it holds |
|---|---|
| `AuditLogs` | The append-only record of account and administrative actions, with the before-and-after values as JSON |
| `PasswordHistory` | A person's previous password hashes, so an old password cannot be reused |
| `EmailVerificationTokens` | Keyed hashes (HMAC) of the six-digit email-verification codes, with their attempt counters |
| `PasswordResetTokens` | HMAC-SHA256 hashes of single-use password-reset link tokens |
| `AuthorizationCodes` | The one-time OAuth codes, each with its PKCE challenge and the redirect address it was issued for |
| `RevokedTokens` | The durable backing store for the revocation list that the API keeps in memory |
| `TwoFactorAuth` | A person's authenticator secret (encrypted), their recovery codes and their two-factor lockout counters |
| `TwoFactorChallenges` | The short-lived challenges issued mid-sign-in, keyed by a hash of the opaque challenge token |
| `TwoFactorBindCodes` | The six-digit codes emailed to an account before it binds its first second factor, or an ordinary account's next passkey (OI-358 B): a keyed hash of each, its expiry and its attempt counter ([5.3](#53-two-factor-authentication)) |
| `ApiKeys` | Application API keys: the Argon2id hash, the stored rate-limit values, the address allowlists and the revocation state |
| `ApiKeyScopes` | The permissions each API key is scoped to |
| `WebhookKeys` | Per-application webhook keys, which an external system presents when it posts to the application, stored as keyed HMAC-SHA256 hashes rather than Argon2id, with the target address returned when a key is checked |
| `AccountDeletionRequests` | Deletion requests as they move through their grace window to a final state |
| `AccountDeletionVerifications` | One-time codes proving a deletion request, stored as keyed hashes, including the path that needs no sign-in |
| `AccountDeletionTombstones` | Keyed hashes of deleted email addresses, which is what reserves an address after the account is gone |
| `UserEncryptionKeys` | One wrapped AES-256-GCM key per person; deleting the row destroys that person's encrypted fields outright |
| `SecretOperationChallenges` | The step-up approvals that gate destructive operations on the platform's own signing keys |

### Organizations (7 tables)

| Table | What it holds |
|---|---|
| `Organizations` | The tenant organizations themselves, with their owner, branding and contact details |
| `OrganizationUsers` | Membership: which people belong to which organization, and in what organization-level role |
| `OrganizationInvitations` | Email invitations to join an organization, with their token and status |
| `OrganizationApplications` | Which applications an organization has enabled, with tier and expiry |
| `OrganizationUserRoles` | Application-level roles held inside one organization, scoped to (organization, person, application) |
| `OrganizationUserPermissions` | Permissions granted directly inside one organization, scoped the same way |
| `OwnershipTransferCodes` | One-time hashed codes confirming the transfer of an organization to a new owner |

### Notifications (6 tables)

| Table | What it holds |
|---|---|
| `NotificationTypes` | The catalogue of message kinds, each with the variables its template may use and the sample data used to preview it |
| `NotificationTemplates` | One template per (application, type, channel), holding the two pointers: which version is published and which is the draft |
| `NotificationTemplateVersions` | The numbered, unchangeable versions of a template — this is the history that makes rollback possible |
| `NotificationTemplateTranslations` | The actual subject and body text, one row per (version, language) |
| `NotificationLayouts` | The shared visual wrapper placed around every message body, held as a draft copy and a published copy |
| `NotificationOutbox` | The queue and delivery log of rendered messages, with retry state |

### System (6 tables)

| Table | What it holds |
|---|---|
| `SystemSettingsOverrides` | The settings overridden from the console, one row per section, stored as sparse JSON ([6.9](#69-change-a-system-setting-from-the-console-and-know-whether-it-took-effect)) |
| `PlatformSettings` | The single row of platform branding: name, light and dark logo, favicon |
| `LoginDesigns` | The sign-in page designs, an application's (`ApplicationId`) or the platform's (null), at most one active per scope ([5.21b](#521b-sign-in-page-designs)) |
| `PrivacyPolicyVersions` | The register of privacy-policy revisions, each with its effective date and notice status |
| `PrivacyPolicyTranslations` | The authored policy document, as JSON, per (revision, language) |
| `PrivacyPolicyArtifacts` | The rendered standalone HTML actually served to the public, frozen at the moment of publication |

### Soft Delete Applies to Exactly Two Tables

**Only `Users` and `Applications` carry `IsDeleted`.** Deleting either of those marks the row and hides it from ordinary listings, and the row is still there.

**The remaining 50 tables delete for real.** A row removed from `UserSessions`, `RefreshTokens`, `OrganizationUsers`, `NotificationTemplateVersions` or any other table in this schema is gone, and no `includeDeleted` flag will bring it back. Do not write code that assumes a general soft-delete convention, because there is not one.
*Verified by:* `grep -rl IsDeleted Auth/Auth_DB/dbo/Tables` returns those two files and no others.

The two-stage user delete built on this — soft first, then optionally permanent — is [6.10](#610-delete-an-account--the-self-service-way-and-the-administrative-way).

### Stored Procedures: 9 Exist, 4 Are Used

**There are nine stored procedures in total, in two folders, and five of them are called by nothing.** The folders are `Auth/Auth_DB/dbo/StoredProcedures/Authentication/`, which holds seven, and `Auth/Auth_DB/dbo/StoredProcedures/Users/`, which holds two. **There is no procedure for roles, permissions, applications, API keys, audit or two-factor** — those domains have none at all.

**Called by the application (4):**

| Procedure | Called from |
|---|---|
| `sp_CreateRefreshToken` | `Auth/Auth.Infrastructure/Persistence/RefreshTokenRepository.cs:80` |
| `sp_RevokeAllUserTokens` | `Auth/Auth.Infrastructure/Persistence/RefreshTokenRepository.cs:218` |
| `sp_GetUserById` | `Auth/Auth.Infrastructure/Persistence/UserRepository.cs:62` |
| `sp_GetUserByEmail` | `Auth/Auth.Infrastructure/Persistence/UserRepository.cs:159` |

**Defined but never called (2):** `sp_RevokeRefreshToken`, `sp_ValidateRefreshToken`. They are published to the database and no C# code invokes either. If you are reading one of these to understand how sign-in works, stop — it is not the code that runs. Three more (`sp_CheckAccountLockout`, `sp_RecordLoginAttempt`, `sp_ValidateCredentials`) left the project with X12; the post-deployment script drops them from existing databases (`dbo/Scripts/Upgrades/2026-10-12_DropDeadLockProcedures.sql`).

**Everything else is inline SQL through Dapper.** Dapper is a thin mapper that executes SQL you write by hand and turns the rows into objects; it is not an object-relational mapper that generates queries for you. So apart from those four calls, every read and write in this system is a SQL string in a repository class under `Auth/Auth.Infrastructure/Persistence/`. There is no Entity Framework anywhere in this repository and no migration tooling — the schema is owned entirely by the database project ([3.2](#32-database-setup)).

### What a Fresh Publish Puts in These Tables

Publishing the database package creates the 52 tables **and** runs the post-deployment script, which is what seeds the roles, permissions, users, notification types, templates and policy rows. The counts are set out once in [3.2](#32-database-setup) and are not repeated here.

---

## 8. Security Best Practices

This section is a plain inventory of what protects an account here, with the values the system actually ships with. Where a value is configurable, the exact key is named. Where something looks like a protection and is not one, it says so here rather than sitting in a list that reads as shipped.

### Password Security

**Passwords are stored as Argon2id hashes.** Argon2id is a memory-hard hashing algorithm: checking one password deliberately costs a fixed amount of memory and time, which is what makes guessing billions of them expensive. The shipped parameters are 19,456 kilobytes of memory (19 MiB), 2 iterations and 1 thread, with a fresh 16-byte random salt for every password and a 32-byte result. Verification compares the two hashes in constant time, so a wrong password takes exactly as long as a right one and leaks nothing through timing.
*In code:* `Auth/Auth.Infrastructure/Authentication/Argon2PasswordHasher.cs`. Keys: `Password:Argon2MemorySize`, `Password:Argon2Iterations`, `Password:Argon2Parallelism`, `Password:SaltSize`, `Password:HashSize`.

**Raising those costs later needs no password reset.** If a stored hash was produced with different parameters than the current settings, the next successful sign-in silently re-hashes that password with the current ones.

**The minimum length is 8 characters, and deleting the setting does not weaken it.** `Auth/Auth_API/appsettings.json` sets `Password:MinimumLength` to 8, and the class that reads it also defaults to 8, so a missing key changes nothing.
*In code:* `Auth/Auth.Application/Configuration/PasswordSettings.cs`.

**The console can lower it to 6, and there is no second, hidden floor stopping you.** The system-settings registry accepts any value from 6 to 128 for this field, and the length rule in the validator is the configured number and nothing else. **6 is a genuinely weak password policy** — the Open Worldwide Application Security Project (OWASP), the usual source for this baseline, recommends 12 or more, so even the shipped 8 is a floor rather than a target. Lower it only for a deliberate reason you have written down.
*In code:* `Auth/Auth.Application/SystemSettings/SystemSettingsRegistry.cs` (the `MinimumLength` field definition).

**Four character classes are required as shipped**, each with its own switch: an uppercase letter (`Password:RequireUppercase`), a lowercase letter (`:RequireLowercase`), a digit (`:RequireDigit`) and a special character (`:RequireSpecialCharacter`). Independently of those settings, a short built-in list of obvious substrings is always rejected: `password`, `123456`, `qwerty`, `abc123`, `letmein`, `admin`, `welcome`, `monkey`, `dragon`, `master`, `login`.
*In code:* `Auth/Auth.Application/Validators/PasswordValidator.cs`.

**The last three passwords cannot be reused.** `Password:HistoryCount` is 3. The check runs on both the change-password and the reset-password paths, and it compares against the password currently in force as well as the stored history, so the effective block is "the current one plus three". Older history rows are pruned after each change.

**There is no password expiry, and nothing here will ever force a rotation on a schedule.** The `Password:ExpirationDays` key was removed because nothing ever computed a password's age. The `Users.PasswordExpiresUtc` database column still exists and is never given a value. Forced rotation is a feature somebody would have to build; it is not a setting to switch on.

**Account lockout and request rate limiting are two different defences, and the system needs both.**

- **Lockout shuts out strangers, not the owner.** The sign-in, the proof of the password inside a session and a change of password share one door (`PasswordDoor`) and one count. Every 5th consecutive wrong password (`Password:MaxFailedAttempts`) locks the account for 15 minutes (`Password:LockoutDurationMinutes`), and the next attempt after the window repairs the row — but the count is **kept**, so a guesser who waits reaches the hard lock at `Password:ConsecutiveFailureLimit` (100) consecutive failures: Locked, the count above zero and **no expiry**, answered `User.AccountLockedResetRequired`. One SQL statement counts each failure and decides the lock (`UserRepository.RecordFailedLoginSql`: hard limit first, then the timed threshold, then the lapse repair), and the three lock columns are written by the lock statements alone, never by `UpdateAsync`. `AccountLockState.Kind` is the one classifier: an administrator's lock has a count of 0, a timed lock a count and an expiry ahead, the hard lock a count and no expiry. A *familiar source* — a client address the account signed in from within the last 30 days, or a device that holds a **live** session for it — may still sign in with the password under a timed or a hard lock until the count passes the limit by a further 5 (the seal), and with a provider under a timed lock only; the lock and the per-address ceiling are judged again after a correct password, so a correct guess inside a burst neither signs in nor lifts the lock. Only a sign-in that proved the password (`ILoginResponseBuilder.BuildAsync(passwordProven: true)`: the password form, its second step, a password recovery), a completed reset, a successful change-password, or an administrator's Unlock, Lock or Activate lifts the lock and restarts the count (owner decision G8); a provider, an emailed code and every renewal (refresh, authorize, the code exchange, userinfo, the organization set-up session) never do, and renewals keep working under an automatic lock — only an administrator's lock refuses them. An **administrator's lock** (`POST /api/v1/users/{id}/lock`) is never relaxed this way. An account pending deletion is never locked: its sign-in and `deletion/recover` are bounded by the per-address ceiling instead, before the hash, with the generic answer. Separately, the same five wrong passwords are counted **per client address** regardless of the lock: an address that reaches the count is refused — before the next password verification — until one window has passed since its last wrong guess; refusals themselves do not extend the window. Each transition writes one line (`AccountLockSignalCodes`), and the hard lock also the audit row `user.hard-locked`.
- **The second factor has the same ceiling.** Its own counter (`TwoFactorAuth.FailedAttempts`, authenticator and recovery codes together) locks it for 15 minutes from the fifth wrong code, and at `Password:ConsecutiveFailureLimit` (100) consecutive wrong codes it accepts no code at all: the reservation statement (`TwoFactorStateStore.ReserveAttemptSql`) adds `(@Hard IS NULL OR FailedAttempts < @Hard)`, on every path that verifies a second factor but one, and the answer is `TwoFactor.LockedAdminResetRequired`, never `TwoFactor.LockedOut`. `ISecondFactorLockout` is the one owner of the limit (null under `Legacy`, which caps nothing). Neither waiting nor a password reset lowers the count; the exit is a rebind — the owner resets the password by email, then an administrator resets the factor, which is refused `TwoFactor.PasswordResetRequiredFirst` until the password changed after the lock (`TwoFactorSnapshot.EnsureAdministratorMayReset`), or the owner's emergency script. The reservation that reaches the limit writes one `two-factor.hard-locked` line and publishes `UserHardLockedEvent` (factor `SecondFactor`): the audit row, and an email to the owner and to the administrators who could reset the factor now (`TwoFactorResetAdministrators`, at most 10). The one path without the limit is the recovery of a deletion the account's own signed-in session asked for (`AccountDeletionRequest.WasAskedFromASignedInSession`, then `ISecondFactorVerifier.ReserveUnderTheTimedLockOnlyAsync`, named by `AccountDeletionRecoverer` alone; owner decisions): no way out of the hard lock reaches an account waiting for deletion, so it keeps the timed lock, about 96 guesses a day. A deletion asked through the public no-login page proved the mailbox alone and recovers under the cap.
- **Rate limiting is per client IP address.** The `login` policy allows **20 requests per 60 seconds** from one address. Keys: `RateLimiting:LoginPermitLimit` (20) and `RateLimiting:LoginWindowSeconds` (60).
- **Why both.** Lockout alone still lets one attacker try five passwords each against thousands of accounts. An address limit alone still lets a distributed attacker grind one account slowly from many addresses. Each covers the other's blind spot, and the code says so in a comment where the limiter is registered.

**Two further protections exist: the pepper ships turned off, the breached-password check ships turned on.**

- **A pepper** — a server-side secret mixed into every hash and kept in the secret store rather than in the database, so a stolen copy of the database alone is not enough to test password guesses offline. Turn it on with `Password:Pepper:Enabled`. Existing passwords are not disturbed: a hash stored before the change carries no pepper identifier, so it still verifies and is quietly re-hashed with the pepper at that user's next successful sign-in. **What is unforgiving is losing the pepper afterwards** — verification fails closed for any hash whose pepper identifier is unknown, which locks every peppered user out permanently. Back it up with the rest of the secret store.
- **A breached-password check** against Have I Been Pwned (HIBP), a public catalogue of passwords exposed in known breaches. It uses the keyless range interface and sends only the first five characters of a hash, never the password. It is **on by default** (`Password:BreachedPasswordCheck:Enabled`), `:Mode` chooses `Enforce` (reject the password) or `Warn` (accept it and return an `X-Password-Warning` header), and `:FailOpen` (true) means an unreachable or slow HIBP does not block a password change. Every field is hot, `:TimeoutMs` included: it is read per call. The log states the posture after startup and after each settings change, and a lookup of a known-breached value says whether HIBP answers from this server.

### Token Security

- **Access tokens are signed with RS256** — RSA with SHA-256, an asymmetric signature. Any service can verify a token with the public key; only this service can mint one, because only it holds the private key. A generated key is 2048 bits.
- **Access tokens live 15 minutes** (`Jwt:AccessTokenLifetimeMinutes`), which bounds how long a stolen one is useful.
- **Refresh tokens are 32 random bytes (64 hex characters) and live 7 days** (`Jwt:RefreshTokenLifetimeDays`). **That setting, and nothing under `Session:`, is what actually governs how long a session lasts** — a session row is created with exactly this expiry, and each refresh slides it to the expiry of the refresh token that refresh hands out. The slide is the first write of the transaction that stores the new refresh token, and its condition: it never moves the expiry backwards, and it finds nothing when the session has ended. Then no token is handed out, the answer is `Auth.RefreshTokenRevoked`, and the token presented is revoked. A fault in it fails the refresh and changes nothing, so the same token still works at the next try. So the daily expiry sweep ends the sessions nobody refreshed, and not the ones in use.
  *In code:* `Auth/Auth.Infrastructure/Persistence/RefreshTokenRepository.cs` (`TryRotateAsync`) and `Auth/Auth.Infrastructure/Persistence/UserSessionRepository.cs` (`TouchOnRefreshSql`).
- **An account's credentials change one act at a time.** A sign-in, the end of its sessions and a change of its password each take the account's own named lock first, and a sign-in looks at the account again under it. So a password that was replaced while a sign-in was on its way signs nobody in (`User.InvalidCredentials`), and of two changes of the password that both proved the old one, one is saved and the other is asked for the current password again. A second step opened before the change is over: that person starts the sign-in again. The single sign-on sessions of the account's other browsers end in the transaction that ends its sessions, so an application a browser was entering at that moment does not keep it. That transaction is the act: what follows it (the tokens, the audit row, the email) stands step by step, and a step that fails is one Error line with the account's id, never an error to the person whose act was saved. A new statement that ends sessions, or a new act that writes to an account's sign-in tables, takes the lock and follows the tables' order; `OwnerLockTests` and `OwnerRowOrderTests` list them all and fail until it is added.
  *In code:* `Auth/Auth.Infrastructure/Persistence/NamedLock.cs`, `Auth/Auth.Domain/ValueObjects/SignInPremise.cs` and `Auth/Auth.Application/Common/AfterCommit.cs`.
- **Refresh tokens rotate on every use, and a reused one is treated as theft.** Presenting a token that was already exchanged revokes every token the account holds and raises an event that notifies the user by email. There are two exceptions. The console or the accounts app asking the same renewal again, named by its `renewalId`, gets the token it was given while that token is unused. And a just-rotated token presented again within its replay grace window is answered once: from the first-party cookie (`Jwt:RefreshReplayGraceSeconds`), or by the application it belongs to, named with `client_id` (`Jwt:ApplicationRefreshReplayGraceSeconds`).
- **Nothing token-shaped is stored in readable form.** Refresh tokens, the identity-provider session cookie, OAuth authorization codes and parked authorize-request handles, password-reset and invitation tokens, two-factor challenge tokens, emailed one-time codes, pending-registration handles and webhook keys are all stored as keyed HMAC-SHA256 hashes — a deterministic hash, so the value presented can still be looked up in one query; the provider sign-in nonce and step-up tickets are checked with the same keyed hash. Application programming interface (API) keys and two-factor recovery codes are stored as Argon2id hashes instead, which is slower to check but has no key to lose. (An emailed code stored by the password hasher before codes moved to HMAC is still verified that way until it expires.)
  Each kind of credential in the HMAC group is fingerprinted under its own purpose, on an HMAC keyring loaded once at startup (the `key material validation` step). A keyring that has never rotated issues exactly the values the single key always did.
  *In code:* `Auth/Auth.Infrastructure/Security/KeyringCredentialHasher.cs` and `Auth/Auth.Application/Security/Keyring/CredentialPurposePolicy.cs` for the HMAC group; `Auth/Auth.Infrastructure/Security/ApiKeyGenerator.cs` for the Argon2id group.
- **A revoked access token stops working immediately, without waiting for it to expire.** Revocations are held in memory for speed, written through to the `RevokedTokens` table so they survive a restart, loaded again before the server takes its first request (`/ready` reports it as `revocation`), and re-read every 5 minutes, so a revocation another process wrote reaches this one. Three scopes exist: one token, one session, or every token a user holds. Each is kept as long as the tokens it covers can be accepted: a user-level revocation for 24 h 5 min, because the lifetime and the skew are capped at 1,440 minutes and 300 seconds where they are read. The check runs after the token has been authenticated and before authorization decides anything.

### Encryption at Rest

**Secrets never live in the database and never live in source control.** They sit in one of three storage modes chosen by `SecretManagement:StorageMode`, explained in full in [3.3](#33-first-startup-and-secret-generation): `PlainText` (a git-ignored local file next to the application), `Certificate` (an encrypted file whose key is an X.509 certificate you own — portable between servers, and the mode the shipped base configuration selects) and `Dpapi` (Windows-only, machine-and-account bound). The encrypted secrets file and the Data Protection key ring both belong outside the public web root.

**Individual sensitive columns are encrypted by the application, not by SQL Server.** Every person gets their own data-encryption key, wrapped by the Data Protection key ring and stored in the `UserEncryptionKeys` table. Values are encrypted with AES-256-GCM — the Advanced Encryption Standard in Galois/Counter Mode, which both encrypts and authenticates — and each ciphertext is bound to its purpose and to that user's identifier, so a value copied into another row or another column fails to decrypt rather than quietly working. Three things are protected this way today: the two-factor secret, the phone number, and an external provider's refresh token.
*In code:* `Auth/Auth.Infrastructure/Security/PerUserCryptoService.cs`.

**SQL Server Always Encrypted is not used.** No column in this schema is declared `ENCRYPTED WITH`. If you inherit a connection string carrying `Column Encryption Setting=Enabled`, that flag does nothing here — the protection is entirely application-side, as described above.

**Back up the secret store, and the `.pfx` file in Certificate mode.** Losing either invalidates every token in circulation. If the optional pepper is enabled, losing it locks peppered users out for good.

### Transport Security

- **HTTPS is always redirected to, and outside Development it is enforced with HSTS** — HTTP Strict Transport Security, the response header that tells a browser to refuse plain HTTP for this host from now on. Shipped values: 365 days, including sub-domains, with preload requested.
- **Whether the database connection is encrypted depends entirely on your connection string.** The committed development string sets `TrustServerCertificate=True`, which encrypts the connection but skips validating the server's certificate. That is acceptable on your own machine and must not be carried into production; the production settings belong in [PRODUCTION_DEPLOYMENT_GUIDE.md](PRODUCTION_DEPLOYMENT_GUIDE.md).

### Request Security

- **Gateway token validation** compares the `X-Gateway-Token` header in constant time and answers a mismatch with 403 and a problem-details body.
- **Rate limiting is uneven, deliberately.** The API defines exactly two named policies — `login` (20 requests per 60 seconds) and `password-reset` (10 per 60 seconds) — and **no global limit at all**. The gateway carries the global one: 1000 requests per 60 seconds, plus `auth` at 20/60 s, `api` at 100/60 s and `admin` at 120/60 s. The practical consequence is blunt: **an API that is reachable without going through the gateway has no rate limit on any endpoint that does not opt in.**
- **Cross-Origin Resource Sharing (CORS) uses an explicit origin list in every environment.** Never `["*"]` — see [3.4 — CORS](#cors) for why the wildcard silently breaks sign-in.
- **Security headers are written on every response:** `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`, `X-XSS-Protection: 1; mode=block`, `Referrer-Policy: strict-origin-when-cross-origin`, `Permissions-Policy: geolocation=(), microphone=(), camera=()`, and a Content Security Policy (CSP) of `default-src 'self'; frame-ancestors 'none'`. The `Server` and `X-Powered-By` headers are stripped.
- **The CSP is the one exception to "always overwritten": it is written only if the response does not already carry one.** That is what lets an endpoint returning HTML set its own stricter policy. Every other header in the list above is set unconditionally.

**The API believes a forwarded client address only with the gateway's proof (OI-332).** The gateway sets `X-Forwarded-For` to the client it saw and signs that value with the forwarding key, an HMAC in `X-Gateway-Forwarded-For-Proof`. The API's one reader of the address, `IClientAddressResolver`, takes the header only when the proof verifies, and otherwise the connection's address. So a caller who reaches the API directly, with or without the gateway token, is counted and recorded on its own address: it cannot choose a rate-limit bucket, write another address into the audit log, or present a lock-out victim's usual address. The framework's forwarded-headers middleware reads the scheme only, and both hosts refuse to start when `ForwardedHeaders_Enabled` turns it on. `Gateway:ForwardedForTrust` set to `Legacy` brings back the old reading, the first entry from any caller, until SUNSET(S15), with a posture Warning.
*In code:* `Auth/Auth_API/Common/ClientAddressResolver.cs`, `Auth/Auth.Shared/Http/ForwardedForProof.cs`, `Auth/API_Gateway/Forwarding/ForwardedForProofStamp.cs` and `Auth/Auth.Shared/Configuration/ForwardedHeadersGuard.cs`.

### Authorization

- **Access is decided by permission codes, not by role names.** Roles are just bundles of codes; the check never looks at a role.
- **The only widening rule is a trailing `:*`**, which is a string-prefix test — `users:*` satisfies `users:read` at any depth. `crm:*` does not satisfy `users:read`. The full rule, with the cases that surprise people, is [4.4](#44-permission-based-authorization).
- **Permission implications grant nothing.** The `PermissionImplications` table and the `ParentId` / `Level` / `IsWildcard` columns are display metadata for the console. Holding `users:manage` does not give you `users:read`.
- **Checks read claims out of the already-validated token, so there is no database lookup per request** — with one deliberate exception. An organization-scoped check on a token carrying no claim at all for that organization triggers a single live membership read, which also means an organization role taken away is not enforced until the token is refreshed. Both consequences are in [4.4](#44-permission-based-authorization).
- **The seeded roles separate duties.** `secrets.manage`, `system-settings:manage` and `privacy-policy:manage` are withheld from the seeded `admin` role, so only `super-admin` holds them out of the box, and `auditor` can read the audit log but not export it. [Section 11](#11-permission-matrix) is the whole picture.

### Audit and Monitoring

**Audit rows record who, what, when and where.** Each row carries the acting user, the action name, the entity type and identifier, the old and new values as JSON, the IP address, the user agent, the session, and a `PerformedBy` column that can differ from the subject — an administrator changing somebody else's password is the standard case.

**Coverage is not universal, and older rows have no success-or-failure value.** Two limits, stated plainly because both are easy to assume away:

- **The outcome columns were added late.** `AuditLogs` stores `IsSuccess`, `ActionType`, `ErrorMessage` and `CorrelationId`, and the `isSuccess` and `actionType` query parameters filter on them. Rows written before those columns existed hold NULL, so they report no outcome and match neither `isSuccess` value — see [5.11](#511-audit-logs).
- **Some operations write no audit row at all.** Creating or revoking a webhook key raises an event that has no handler, so nothing is recorded — unlike an API key, whose creation is audited.

**Logging is structured, and request correlation is only half wired.** Serilog writes structured events to the console and to a daily rolling file with 30 files retained, enriched with the log context, the machine name and the thread identifier. The gateway generates an `X-Correlation-ID` when a caller did not send one, forwards it to the API, and puts it on its own request-log line. **The Auth API does not put that value on its log lines**; it only echoes the header back inside an error body when the caller supplied one. So do not expect to trace a single request across both processes by searching the API log for a correlation identifier.

---

## 9. Testing

### 9.1 What Exists, and What Runs It

There are two test suites, one on each side of the product, and they share nothing — not a runner, not a command, not a working directory.

| | Back end | Front end |
|---|---|---|
| Where the tests live | `Auth/Auth_API.Tests/` | inside `Auth_UI/`, next to the code they cover, plus `Auth_UI/e2e/` |
| Runner | xUnit, driven by `dotnet test` | Vitest for unit tests, Playwright for end-to-end tests |
| Run them from | `Auth/` | `Auth_UI/` |
| What must be running first | nothing at all | nothing for the unit tests; quite a lot for the end-to-end ones ([9.4](#94-the-front-end-test-suites)) |

**Nothing runs any of this automatically.** The repository has a `.github/workflows/` folder and it is empty. There is no continuous-integration pipeline, no build server, no check on a pull request. Every command below is something a person types.

### 9.2 The Back-End Test Suite

**One test project covers the entire back end:** `Auth/Auth_API.Tests/Auth_API.Tests.csproj`. There is no second one anywhere in the solution.

| Package | Version | What it does here |
|---|---|---|
| `xunit` | 2.9.3 | The test framework — supplies `[Fact]` and `[Theory]` |
| `xunit.runner.visualstudio` | 4.0.0 | Lets the standard .NET test host discover and run xUnit tests |
| `Microsoft.NET.Test.Sdk` | 18.10.1 | The test host itself |
| `Moq` | 4.20.72 | Creates stand-in objects for dependencies a test does not want to run for real |
| `FluentAssertions` | 8.11.0 | The assertion style used throughout (`result.Should().BeTrue()`) |
| `coverlet.collector` | 10.0.1 | Collects code-coverage data when you ask for it — see below |
| `Microsoft.OpenApi` | 2.12.2 | Used by the tests that check the shape of the generated API description |

**How big it is, counted rather than estimated.** The project holds **176** C# files, of which **171** contain at least one test. Between them they carry **1,412 `[Fact]` attributes** — a `[Fact]` is one test — and **68 `[Theory]` attributes**, where a theory is one test method run once per row of data. Those theories are fed by **241 `[InlineData]` rows** and **2 `[MemberData]` sources**. The number of cases the runner reports is therefore higher than 1,412, because every data row becomes its own case.

**There is no database and no web host in the test project.** Nothing spins up SQL Server, and nothing starts the API in memory. Behaviour that lives in SQL is guarded a different way: those tests read the repository source text and the database project's scripts and assert on what they find. That is why a test can catch a missing foreign key in a purge, or a seed script missing its batch separator, without a database existing.

**Run the back-end tests. Run this from `Auth/`:**

```bash
dotnet test Auth_API.Tests/Auth_API.Tests.csproj
```

**You should see:** the project build, then a run summary whose last line reports `Failed: 0` alongside the passed and total counts. A first run takes a while because it builds; if you have just built, add `--no-build` to skip that.

**Do not run `dotnet test` against `Auth/Auth.sln`.** The solution contains the SQL Server database project, which the `dotnet` command-line tool cannot build — the same failure described in [3.1](#31-clone-and-build). Name the test project explicitly, as above.

**Coverage: the collector is installed, and nothing measures anything.** You can produce raw coverage data on demand. **Run this from `Auth/`:**

```bash
dotnet test Auth_API.Tests/Auth_API.Tests.csproj --collect:"XPlat Code Coverage"
```

That writes a `coverage.cobertura.xml` file under `Auth/Auth_API.Tests/TestResults/`, in a machine-readable format you have to render yourself with a separate tool. **This repository has no coverage threshold, no report task and no build gate, and publishes no coverage figure.** Any percentage you may have seen quoted for this system is unsupported by anything in the code — which is why no number appears here either.

### 9.3 Tests That Will Fail Your Change, and Why

Most tests check one handler. A handful exist to fail the build when a *class* of mistake is made, and those are the ones that will stop you unexpectedly. Knowing they exist saves an afternoon.

| Guard test | What it refuses to let you do |
|---|---|
| `Gateway/GatewayRouteCoverageTests.cs` | Add a controller without adding a matching route to the gateway's configuration. Forget it and the whole feature is a 404 through the gateway while working perfectly when called directly. |
| `Localization/DomainErrorResourceCoverageTests.cs` | Publish an error code without adding its sentence to `DomainErrors.resx`, or leave a sentence behind for a code that is no longer published. |
| `ErrorContract/ErrorCatalogContractTests.cs` | Emit an error code, or give a validator rule a code, that is not published in `docs/api/error-codes.json`, or publish it with a status its error type does not map to. |
| `Localization/BaselineCoverageTests.cs` | Let the seven language files drift apart. Every language must declare the same keys as English *and* the same numbered placeholders inside each string. |
| `Infrastructure/PostDeploymentScriptTests.cs` | Add a seed script that does not end with its own `GO` batch separator, or declare the same variable twice across included batches. One missing `GO` once broke every database publish. |
| `Infrastructure/PlatformSeedContractTests.cs` | Re-seed the retired platform application row, scope a seeded role or permission to an application, or bring back one of the deleted seed copies (`01`, `02`, `03`, `08`). |
| `Configuration/GatewayRateLimitingParityTests.cs` | Change a gateway rate limit in one of its three homes and not the other two. Drift here is invisible at run time: the console would show one limit while the gateway enforced another. |
| `Configuration/SystemSettingsApplyCoverageTests.cs` | Add an editable setting to the console that does not actually reach the configuration key the API reads. The rule it enforces is "a value saved in the console is the value the API runs on". |

### 9.4 The Front-End Test Suites

Both suites live in the workspace root, `Auth_UI/`, and both assume you have already run `pnpm install` there once — that is Step 1 of [3.6b](#36b-install-and-run-the-two-web-applications). If you have not, no command in this part will work.

#### Unit tests — Vitest

**Vitest is the test runner that comes with Vite**, and it runs these tests inside a simulated browser (jsdom) rather than a real one. **Nothing has to be running:** not the API, not either web application, not SQL Server.

There are **40** test files containing **276** `it()` or `test()` cases. They sit beside the code they cover, under `apps/*/src/` and `packages/*/src/`.

**Run them once. Run this from `Auth_UI/`:**

```bash
pnpm test
```

**You should see:** a per-file list ending in a summary that reports every test file passed. Two variants exist for different moments: `pnpm test:watch` re-runs affected tests as you edit, and `pnpm test:coverage` produces a coverage report in the terminal and as HTML.

**Three of these unit tests are guards rather than ordinary tests**, and they are the ones most likely to fail on you: the locale parity test (every one of the six non-English language files must mirror `en.ts` key for key and placeholder for placeholder, and every literal key passed to `t("…")` anywhere in the workspace must exist in English), the query-parameter test (it parses the generated API schema and every API call in the workspace, and fails on any query parameter the endpoint does not accept), and the privacy-policy absence test (it asserts that no policy prose is bundled into the accounts application).

#### End-to-end tests — Playwright

**Playwright drives a real browser** against the two web applications. There are **5** end-to-end specification files, and `pnpm e2e` runs **4** of them — two for the console and two for the accounts application. The fifth belongs to the production suite described at the end of this part and is never run by `pnpm e2e`.

**One-time setup: install the browsers Playwright needs. Run this from `Auth_UI/`:**

```bash
pnpm exec playwright install
```

**You should see:** downloads for Chromium and its dependencies, then nothing further on subsequent runs.

**Then run the suite. Run this from `Auth_UI/`:**

```bash
pnpm e2e
```

**Playwright starts both development servers itself** — you do not start them first. It waits for `https://localhost:5173` and `https://localhost:5174` to answer.

**This is where the development HTTPS certificate becomes non-optional.** Without `DEV_HTTPS_CERT` and `DEV_HTTPS_KEY` set (Step 2 of [3.6b](#36b-install-and-run-the-two-web-applications)), the servers come up on plain HTTP, the two HTTPS addresses never answer, and Playwright fails with a start-up timeout that does not mention certificates at all.

**Two of those four specifications need more than the web applications**, and will fail if you run the suite with only the development servers up:

- The console confirm-dialog specification needs **the API running and a real sign-in**. Pass the seeded credentials as environment variables — `E2E_EMAIL` and `E2E_PASSWORD` — when you run it. Its selectors accept both English and Arabic text, because the console renders in the signed-in administrator's own language.
- The accounts account-deletion specification needs **the API on `https://localhost:5101`**, with `Email:Enabled` set to `false` and `Notifications:UseOutbox` set to `false`. **Only the first of those two is a shipped development value.** `Auth/Auth_API/appsettings.Development.json` already turns email off; `Notifications:UseOutbox` ships as `true` in `Auth/Auth_API/appsettings.json` and nothing in the development file changes it, so you have to set it to `false` yourself — in the git-ignored `Auth/Auth_API/appsettings.Development.local.json` — before this specification will pass. The specification then reads the one-time codes out of the newest Serilog file under `Auth/Auth_API/Logs/`, because with email disabled that is where they are printed, and it runs `sqlcmd` against the development database to set up and check state. It runs its cases in series on purpose, for two reasons: the log lines carry masked email addresses, so parallel cases would read each other's codes, and the deletion endpoints share one per-address rate-limit bucket. **It makes its accounts without `registration/start`**, which refuses while email is off since OI-215 (`403 User.EmailCodeSignInUnavailable`): each one is a confirmed row with no password, written with `sqlcmd`, that takes its first password through "forgot password" (the link read from the log) and the reset, then signs in. The probes under `Tools/probes/` do the same (`Tools/lib/dev-accounts.mjs`); the two that need a real pending registration, `Tools/verify-system-settings.mjs` and `Tools/probes/keyring-dual-verify.mjs`, switch email sending on through System settings for that one request, as an administrator holding `system-settings:manage`, and put the Email section back as it was.

**A separate suite tests the built output rather than the development servers.** Run this from `Auth_UI/`:

```bash
pnpm e2e:production
```

It builds both applications and serves the real `dist/` output through Vite's preview server on ports 4173 and 4174, then checks that the shell loads, the page is not blank, and the caching headers are what the deployment expects. This is the suite that catches a build-only breakage.

### 9.5 The Postman Collection

A Postman collection ships with the repository at `Auth/Auth_API/Postman/AuthSystem.postman_collection.json`. Postman is a graphical HTTP client; a collection is a saved set of requests you can import into it.

**Read this before you import it, because two things about it are misleading:**

- **It is about half of the API.** The collection holds **103 requests**, about half of the actions the API exposes. Treat it as a starting point, not as a reference — the reference is [Section 5](#5-api-reference).
- **Its base address is wrong, and it is wrong in a way that fails silently.** The collection sets its `baseUrl` variable to `http://localhost:5000`. **Nothing in this system has ever listened on port 5000.** Every request will fail to connect until you change it.

**Use it like this:**

1. Open Postman and import `Auth/Auth_API/Postman/AuthSystem.postman_collection.json`.
2. Open the collection's variables and change `baseUrl` from `http://localhost:5000` to `https://localhost:5101`. **Do this before your first request**, not after it fails.
3. If Postman rejects the development certificate, turn off SSL certificate verification in its settings, or run `dotnet dev-certs https --trust` once from any directory.
4. **Run the *Login* request first.** Its test script writes the returned access token into the `accessToken` variable, and every other request in the collection reads that variable for its `Authorization` header. Skip this and everything else returns 401.

**The collection is titled "Identity System API v1"** — an older name for this product. It is the same system.

---

## 10. Troubleshooting

**Before anything else, find the log.** The API writes to a daily file named `auth-api-<date>.log`, at the path `Logs/auth-api-.log` **relative to wherever the process is running from** — in development that is `Auth/Auth_API/Logs/`. On a server it sits next to the deployed application files. On a busy day there are several files, and the newest lines are in the one with the highest number (`auth-api-<date>_002.log`). The same message is usually on the console too, but the file is the one that survives.

### 10.1 The API Refuses to Start

Several guards deliberately stop the process rather than let it run half-configured. Each writes a message naming what is missing and then exits. **This is not a crash — it is the system telling you exactly what is wrong**, and the message names the fix.

**The messages come in two shapes, which matters when you are searching a log file.** The first three rows in the table below begin with the words `Refusing to start:`, so searching for that phrase finds them. The last three do not begin with anything in common — two of them arrive wrapped in an `OptionsValidationException` and one is thrown directly — so the only reliable thing to search for is the sentence quoted in the table itself.

| The line you see | What is actually wrong | What to do |
|---|---|---|
| `Refusing to start: the AuthDb connection string is still the placeholder 'ConnectionStrings__AuthDb' from appsettings.json` | The base configuration file ships that literal string as a placeholder, and nothing has replaced it. It is the name of an environment variable, not a connection string. Confusingly, this same message also appears when the certificate or key ring failed — the guard names both causes for that reason. | Set a real `ConnectionStrings:AuthDb`. In development the committed value in `Auth/Auth_API/appsettings.Development.json` should already apply; if it does not, check whether `appsettings.Development.local.json` is overriding it. See [3.4](#34-configuration-reference). |
| `Refusing to start: N required secret(s) are missing from the resolved configuration under storage mode '<mode>'` — one line per secret, then `Which case is this?` | Key generation is off (`SecretManagement:AutoGenerateKeys` is `false`) or the secrets file exists but is incomplete. Missing keys are never topped up silently, on purpose. | The message names two cases, and they need opposite fixes. **This deployment has run before:** restore the secrets file (with the Data Protection key ring and certificate) and restart; do not turn generation on, because new keys over a database in use sign everyone out and permanently break the account-deletion reservations. **A brand-new install only:** turn generation on for one run, then off again. [3.3](#33-first-startup-and-secret-generation) explains which four secrets exist and where each mode puts them. |
| `Refusing to start: plaintext secret(s) [...] were found in the Production configuration` | Readable private keys are sitting in a Production configuration file. This is the exact accident the guard exists to stop. | Remove those keys from the Production file and move them into the encrypted secret store. Never point `SecretManagement:PlainTextTargetFile` at `appsettings.Production.json`. |
| `Email:FrontendBaseUrl must be an absolute URL when Email:Enabled is true.` | Email is switched on with a relative or empty front-end address. Without an absolute one, every password-reset and verification link the system emails would be relative — that is, dead. | Set `Email:FrontendBaseUrl` to the full origin of the accounts application, for example `https://localhost:5174` in development. |
| `PrivacyPolicyPublication:PhysicalPath must not be empty.` | The folder that published privacy-policy documents are written to has not been named. | Set the key to a writable folder. |
| `CORS AllowedOrigins must be explicitly configured in production` | The origin list is empty and the environment is not Development. | List the real origins. Do not reach for a wildcard; [10.4](#104-cross-origin-errors-and-the-sign-in-loop-they-cause) explains why it makes things worse. |

**Under IIS these guards look like a blank failure.** The browser shows `HTTP Error 500.30 — ASP.NET Core app failed to start` and the application log looks empty, because the process died before the web host was running. The message is still written — look in the log file described at the top of this section, not in the browser.

**A different symptom, same area:** `SqlException: Cannot open database "..."`. The connection string is well-formed but points somewhere that does not exist. The committed development string names a **named** SQL Server Express instance and a specific catalog:

```text
Data Source=localhost\SQLEXPRESS01;Initial Catalog=AuthSystem;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=true
```

Two mistakes account for nearly every case: the instance is `SQLEXPRESS01`, not the more common `SQLEXPRESS`; and the database is `AuthSystem`, not `AuthDB`. Either publish the database project to those names ([3.2](#32-database-setup)) or override the connection string in the git-ignored `Auth/Auth_API/appsettings.Development.local.json`.

### 10.2 Secret and Key-Ring Errors

**Symptom:** `An error occurred while reading the key ring`, or `Access to the path ... is denied`.

**Cause:** `DataProtection:KeyPath` is empty, so the key ring falls back to a folder the running identity cannot write. The fallback is `%ProgramData%\AuthSystem\Keys` — one machine-wide folder, chosen deliberately so the Auth API and the API Gateway share a ring even when they run as different identities. On locked-down shared hosting (Internet Information Services under Plesk, for example) the application pool identity often has no write access to `%ProgramData%` at all, and that is this error.
*In code:* `Auth/Auth.Shared/Configuration/AuthDataProtectionExtensions.cs`, `ResolveKeyRingPath`.

**Fix:** Set `KeyPath` to a writable folder outside the public web root, use the **same** folder for the Auth API and the API Gateway, and grant the application pool identity *Modify* permission on it.

**Symptom, in `Dpapi` mode:** a `CryptographicException`, or a message about failing to decrypt because the data came from a different machine.

**Cause:** `Dpapi` mode ties the encryption to one Windows machine and one account. The secrets file was created elsewhere, or by a different account, or the key ring is gone.

**Fix:** keep the API and the gateway on one machine sharing one key ring, or switch to `Certificate` mode, which is portable between servers.

**One correction worth making explicitly, because older notes get it wrong: only `Dpapi` is Windows-only.** `Certificate` mode loads a `.pfx` file through ordinary cross-platform .NET and runs anywhere .NET 10 runs. If you are moving to a non-Windows host, `Certificate` is the mode to use — not a reason to fall back to `PlainText`.

### 10.3 Everything Through the Gateway Returns 403

**Symptom:** every request that goes through the API Gateway comes back `403 Forbidden`, while the same request sent straight to the API succeeds.

**Cause:** the gateway stamps a shared secret onto each forwarded request, and the API compares it against its own copy. The two do not match, or one of them has no value at all.

**Fix:** make the two agree, and make sure both processes use the **same** `SecretManagement:StorageMode`:

1. **In `PlainText` mode** — copy the API's generated `Gateway:ExpectedToken` into the gateway's `Gateway:Token`. Nothing does this for you; the step is written out in [3.6](#36-running-the-api-and-gateway).
2. **In `Certificate` or `Dpapi` mode** — run both on the same machine, pointed at the same key ring and the same encrypted secrets file. Both then read the token automatically. Restart both after regenerating any secret.

**A different 403-shaped symptom is not this at all.** If exactly one feature returns 404 through the gateway while working directly against the API, the cause is the gateway's route list, not the token — see [4.8](#48-api-gateway-yarp).

> For the production troubleshooting matrix — start-up error 500.30, certificate password problems, and the key-wipe-on-republish trap — see [PRODUCTION_DEPLOYMENT_GUIDE.md § D](PRODUCTION_DEPLOYMENT_GUIDE.md#d-troubleshooting).

### 10.4 Cross-Origin Errors, and the Sign-In Loop They Cause

**These two symptoms are one subject, and separating them is how people break their setup.** The usual "fix" for the first symptom — allowing every origin with a wildcard — is what produces the second.

**Symptom A:** the browser console reports that a request to the API was blocked by cross-origin resource sharing policy, and no response body arrives.

**Symptom B:** sign-in appears to work — the credentials are accepted — and then `/auth/authorize` redirects straight back to the login page. **No error appears anywhere**: not in the browser console, not in the API log.

**The fix for A, which must not create B:**

- **List every origin explicitly in `Cors:AllowedOrigins`**, each with its scheme, host and port, and keep `Cors:AllowCredentials` set to `true`. The committed development file already lists all four local origins — `http` and `https` on ports 5173 and 5174. If yours has been edited, restore that list rather than widening it.
- **Never set the list to `["*"]`, in any environment, including your own machine.** When the list contains a wildcard the code takes a different branch that allows any origin and **never allows credentials**. Without credentials permitted, the browser refuses to store the identity-provider session cookie — and a missing session cookie is exactly Symptom B. Outside Development the wildcard is worse still: that branch is Development-only, so elsewhere a wildcard produces a deny-all policy and every browser call fails. The full explanation is in [3.4 — CORS](#cors).

**The other three causes of Symptom B**, in the order worth checking:

1. **Scheme mismatch.** The identity-provider session cookie is marked `SameSite=Lax; Secure`. A browser counts `http://localhost` and `https://localhost` as different sites, so a cookie set for one is discarded when the page is the other. **Both web applications must run on HTTPS and the API must run on its `https` launch profile.** Setting up the development certificate is Step 2 of [3.6b](#36b-install-and-run-the-two-web-applications).
2. **Origin mismatch.** `IdentityProvider:PublicBaseUrl` must equal, character for character, the origin the web application was built against (`VITE_API_BASE_URL`). With `IdentityProvider:AuthorizationRequestHandlesEnabled` on (the default) the login page carries `client_id` and `auth_request`, and the application builds the resume address from its own `VITE_API_BASE_URL`, so this mismatch no longer drops the resume. It still does for a legacy `returnTo` (the switch off, or a link issued before the upgrade): the authorize endpoint builds that value from `PublicBaseUrl`, and the front-end rejects a `returnTo` on any other origin as an attempted open redirect — silently, because that is the safe behaviour for that class of check. Read the `returnTo` value out of the address bar on the login page and compare the two origins directly.
3. **Something later in the configuration chain is winning.** If editing `appsettings.Development.json` changes nothing, the value is being overridden downstream. In order of precedence: first `appsettings.Development.local.json`, which is git-ignored and on most machines already carries its own `IdentityProvider`, `Email` and `ImageStorage` blocks copied from an older setup — **check here first**, because the committed file cannot override it; then the database-backed system settings, edited in the console under Settings, which beat both files. To take that last layer out of the picture for one run, start the API with the environment variable `AUTH_DISABLE_DB_SETTINGS` set to `true`.

### 10.5 The Web Applications Will Not Start, or Will Not Reach the API

Four failures account for almost everything that goes wrong in `Auth_UI/`. All commands below run from `Auth_UI/`.

**The development server starts on plain HTTP and sign-in loops forever.** The certificate environment variables are not set. You will have seen this warning scroll past at start-up:

```text
[dev-https] DEV_HTTPS_CERT/DEV_HTTPS_KEY not set - serving http.
OAuth sign-in will loop between /login and /auth/authorize: Chrome
drops the IdP session cookie when the SPA and the API differ in scheme.
```

The server runs, the pages load, and nothing else works properly. **Fix it by doing Step 2 of [3.6b](#36b-install-and-run-the-two-web-applications)**: export the development certificate and put `DEV_HTTPS_CERT` and `DEV_HTTPS_KEY` in `.env.development.local` inside **each** application folder.

**A second, different failure looks nothing like the first: the variables are set, but one of them names a file that is not there.** You get a Node.js `ENOENT` error naming the exact path, and the server does not start at all. That is the intended behaviour, not a bug — the shared certificate helper reads both files itself precisely so a wrong path stops you here. Handing the paths to Vite instead would let its own reader swallow the missing file and pass the path string through as though it were the certificate, which fails much later and much less clearly.
*In code:* `Auth_UI/dev-https.ts`.

**Vite exits immediately, complaining that the port is in use.** Ports 5173 and 5174 are pinned with `strictPort`, so a busy port is a hard stop rather than a fallback to 5175. **Do not change the port to work around this.** The API's allowed-origins list names exactly those two ports, so an application that quietly moved would be rejected by the browser instead, with a much more confusing error. Find what is holding the port and stop it. On Windows, from any directory:

```bash
netstat -ano | findstr :5173
```

**You should see:** one line ending in a process identifier, which you can then look up in Task Manager or stop with `taskkill /PID <that number>`. If the command prints nothing, the port is free and the failure is something else.

**The browser blocks calls from an application origin the API does not know.** This is Symptom A of [10.4](#104-cross-origin-errors-and-the-sign-in-loop-they-cause), seen from the front-end side: the page loads, and every API call fails with a cross-origin message naming your origin. It happens when a web application is served from an address that is not in `Cors:AllowedOrigins` — a different port after a port conflict, a machine name instead of `localhost`, or plain HTTP where the list has only HTTPS. **Fix it by adding the exact origin to the list, not by widening the list.** The policy is rebuilt from live configuration, so the change takes effect without a restart in most cases; restart the API if you are not sure.

**`pnpm gen:api` cannot connect.** That script regenerates the typed API client and **targets `http://localhost:5100/openapi/v1.json` — the plain-HTTP port — while the applications themselves default to `https://localhost:5101`.** The mismatch is real and it confuses everybody once. It normally works anyway, because the API's `https` launch profile binds both ports. So a connection failure means one of three things: the API is not running at all; the API is running on some other profile that does not bind 5100; or the environment is not Development, in which case there is no API description document to generate from at any address. Start the API as described in [3.6](#36-running-the-api-and-gateway) and run the command again.

### 10.6 Email Is Not Arriving

**Do not stop at "is SMTP configured".** By default this system does not send an email at the moment something happens — it writes a row into an outbox table and a background worker sends it moments later. That changes where you look.

Work down this list in order:

1. **Is email switched on at all?** `Email:Enabled` is `false` in the committed development configuration, deliberately. With it off, nothing is ever sent — and one-time codes are printed into the log file instead, which is how the end-to-end tests read them.
2. **Is `Email:FrontendBaseUrl` an absolute address?** If email is on and this is relative or empty, the API refuses to start ([10.1](#101-the-api-refuses-to-start)). If it is absolute but wrong, mail is sent with links that go nowhere.
3. **Is the SMTP password where the system can read it?** Keep it out of `appsettings.json`. Set it through the `Email__Password` environment variable, or store it in the encrypted secret store using `PUT /api/v1/admin/Secrets/smtp-password` ([5.12](#512-secrets-admin)).
4. **Look at the outbox row.** With `Notifications:UseOutbox` set to `true` — the shipped default — the send was queued, not attempted inline. Open `GET /api/v1/notification-outbox` in the console or by hand and find the row. It carries the attempt count and the last error, and that error is the real answer. The dispatcher polls on an interval, sends in batches, retries up to a maximum attempt count and then marks the row dead. [4.10](#410-how-a-notification-becomes-an-email) describes the loop.
5. **Check that the notification type has a template.** One seeded type, `welcome-email`, has **no template at all** — it is the only seeded type without one. Nothing will ever be sent for it, no matter how correct your SMTP settings are.

### 10.7 Ports, and One Header Worth Knowing

**The addresses everything uses in development:**

| Process | Addresses |
|---|---|
| Auth API | `https://localhost:5101` and `http://localhost:5100` — the `https` launch profile binds **both**, which is why some tools reach it on 5100 |
| API Gateway | `https://localhost:7159` and `http://localhost:5034` |
| Console web application | `https://localhost:5173` only |
| Accounts web application | `https://localhost:5174` only |

The two web applications are HTTPS-only and their ports are pinned; see [10.5](#105-the-web-applications-will-not-start-or-will-not-reach-the-api) before changing either. For the .NET processes, the ports live in `Properties/launchSettings.json` in each project — and if you change one, the allowed-origins list and `IdentityProvider:PublicBaseUrl` have to change with it.

**When an access token has expired, the API says so in the code and in a header.** A 401 response caused by expiry has the `code` `Http.TokenExpired` and carries `Token-Expired: true`. A client can use either to tell "your token is stale, refresh it" apart from "you are not allowed to do this", and refresh silently instead of bouncing the user to a login page.

---

## 11. Permission Matrix

> **Read this before you plan any role model.** A fresh publish seeds a row for every permission code the API enforces and grants the built-in roles theirs. `PermissionSeedCoverageTests` keeps it that way: it fails if an enforced code has no seeded row, if a seeded code other than a wildcard is enforced nowhere, or if a seed deactivates a permission.

### 11.1 Every Enforced Code, and Who Holds It

A permission code is enforced when an endpoint is marked with it; a code is *seeded* when a row for it exists in the `Permissions` table after publishing the database project. Every enforced code is seeded. The last column names the seeded roles that hold each code, directly or through a wildcard; `super-admin` holds all of them through the global `*`, and **—** means nobody else does.

| Permission code | What it guards | Seeded roles that hold it, besides `super-admin` |
|---|---|---|
| `platform-settings:manage` | Read and update the platform's branding settings | `admin` |
| `system-settings:manage` | Read, update and reset system settings, and send the test email | — |
| `secrets.manage` | All 19 secrets-administration endpoints | — |
| `apikeys:read` | List API keys | `admin` |
| `apikeys:create` | Create an API key | `admin` |
| `apikeys:revoke` | Revoke an API key | `admin` |
| `apikeys:rotate` | Rotate an API key | `admin` |
| `apikeys:validate` | No endpoint since OI-128 PR B (validation moved to the application's machine key); kept until its removal | `admin` |
| `webhookkeys:read` | List webhook keys | `admin` |
| `webhookkeys:create` | Create a webhook key | `admin` |
| `webhookkeys:validate` | No endpoint since OI-128 PR B; kept until its removal | `admin` |
| `webhookkeys:revoke` | Revoke a webhook key | `admin` |
| `webhookkeys:rotate` | Rotate a webhook key | `admin` |
| `applications:read` | Seven application read endpoints, plus the dashboard's application-activity figures | `admin` |
| `applications:create` | Create an application | `admin` |
| `applications:update` | Update, activate, deactivate, and grant or remove a user's access to an application | `admin` |
| `applications:delete` | Delete an application | `admin` |
| `auditlogs:read` | Four audit-log read endpoints, plus three dashboard statistics endpoints | `admin`, `auditor` |
| `auditlogs:export` | Export audit logs to a file | `admin` |
| `notification-templates:read` | Read templates, layouts, outbox rows and notification types, and render previews | `admin` |
| `notification-templates:manage` | Create, edit and delete template drafts, send a test, retry an outbox row, edit a notification type | `admin` |
| `notification-templates:publish` | Publish, unpublish and roll back a template | `admin` |
| `notification-layouts:manage` | Create, edit and publish an email layout | `admin` |
| `privacy-policy:read` | Read privacy-policy versions and their content | `admin` |
| `privacy-policy:manage` | Create, edit, publish and notify on a privacy-policy version | — |
| `organizations:read` | List every organization on the platform (`GET /organizations/all`) | `admin` |
| `org:update` | Rename or otherwise update one organization | `org-owner` |
| `org:members:read` | List one organization's members and invitations | `org-owner`, `org-admin`, `org-member` |
| `org:members:manage` | Change a member's role, remove a member | `org-owner`, `org-admin` |
| `org:members:invite` | Send and resend organization invitations | `org-owner`, `org-admin` |
| `org:apps:read` | List the applications enabled for an organization | `org-owner`, `org-admin`, `org-member` |
| `org:apps:manage` | Enable, update and disable an organization's applications | `org-owner`, `org-admin` |
| `org:permissions:read` | Read a member's roles inside an organization | `org-owner`, `org-admin` |
| `org:permissions:manage` | Assign and remove a member's roles, grant a member a permission | `org-owner`, `org-admin` |
| `permissions:read` | List and read permissions and their implications | `admin` |
| `permissions:create` | Create a permission | `admin` |
| `permissions:update` | Update a permission | `admin` |
| `permissions:delete` | Delete a permission | `admin` |
| `permissions:manage` | Add and remove permission implications | `admin` |
| `roles:read` | List and read roles, and the users and applications attached to one | `admin`, `user-manager` |
| `roles:create` | Create a role | `admin` |
| `roles:update` | Update a role | `admin` |
| `roles:delete` | Delete a role | `admin` |
| `users:read` | Six user read endpoints, plus the dashboard's user figures | `admin`, `user-manager`, `auditor` |
| `users:create` | Create a user | `admin`, `user-manager` |
| `users:update` | Update a user, and set or remove another user's profile image | `admin`, `user-manager` |
| `users:delete` | Soft-delete a user | `admin`, `user-manager` |
| `users:manage` | Lock, unlock, activate and deactivate a user | `admin`, `user-manager` |
| `users:purge` | Permanently delete a deleted user | `admin` |
| `users:manage-roles` | Assign and remove a user's roles | `admin` |
| `users:manage-permissions` | Grant and revoke a user's permissions directly | `admin` |

**`org:permissions:manage` is seeded on its own**, so it can be granted narrowly. `org-admin` and `org-owner` satisfy it through `org:permissions:*` and `org:*`, because a check compares the *claim strings* in a token rather than looking at rows.

**And one code can never be reached by a wildcard at all: `secrets.manage`.** It is the only enforced code that uses a dot instead of a colon. The wildcard rule works by matching a prefix ending in a colon, so nothing — not `secrets:*`, not any other wildcard — can ever satisfy it. The holder needs the literal code `secrets.manage` or the global `*`, and the seed grants it to no role but `super-admin`. See [4.4](#44-permission-based-authorization).

### 11.2 The Eight Seeded Roles, and What Each One Can Do

Publishing the database creates eight roles. The platform grants are in `18_PlatformPermissions.sql`, the organization grants in `07_OrganizationRolesPermissions.sql`.

| Role code | What it holds | What it can do |
|---|---|---|
| `super-admin` | the global `*` | **Everything.** The only seeded role holding `secrets.manage`, `system-settings:manage` and `privacy-policy:manage`. |
| `admin` | `users:*`, `roles:*`, `permissions:*`, `applications:*`, `auditlogs:*`, `apikeys:*`, `webhookkeys:*`, `organizations:read`, `organizations:manage`, `platform-settings:manage`, `notification-templates:*`, `notification-layouts:manage`, `privacy-policy:read` | Run the platform day to day. Secrets, system settings and publishing the privacy policy are withheld on purpose. |
| `user-manager` | `users:read`, `users:create`, `users:update`, `users:delete`, `users:manage`, `users:reset-two-factor`, `roles:read` | Manage accounts: create, edit, lock, deactivate, delete, reset two-factor; `roles:read` shows which roles they hold. Not give or take roles or permissions, not destroy an account for good (`users:purge`), and not create or edit roles. |
| `auditor` | `auditlogs:read`, `users:read` | Read the audit log, with actor names resolved. Not export it. |
| `user` | nothing | **Nothing gated.** The profile endpoints only require a signed-in user. |
| `org-owner` | `org:*` | Every organization endpoint: update, members read/invite/manage, applications read/manage, member permissions read/manage. |
| `org-admin` | `org:members:*`, `org:apps:*`, `org:permissions:*` | Members, applications and member permissions — but **not** `PUT /organizations/{id}`, which needs `org:update`. Only the owner can rename an organization. |
| `org-member` | `org:members:read`, `org:apps:read` | Read the organization's members, invitations and applications. Nothing else. |

A user who registers with an organization, or creates one, is made `org-owner` automatically.

### 11.3 Codes That Narrow Rather Than Gate

**Codes that are checked but do not gate anything.** Three codes are read inside a handler that has already authorized the caller some other way. Failing one of these does not produce 403 — it narrows what you get back:

| Code | Effect when the caller holds it |
|---|---|
| `organizations:read` | Organization list, members, invitations and application reads return **every** organization instead of only the caller's own |
| `organizations:manage` | Lets the caller delete any organization, and act on any ownership transfer, rather than only their own |
| `users:manage` | Lets `GET /users` accept `includeDeleted=true`; without it, that flag is refused |

Note also that `POST /organizations` and `DELETE /organizations/{id}` carry **no** permission requirement at all. They only require a signed-in caller; ownership is decided inside the handler. Do not describe organization creation or deletion as permission-gated.

### 11.4 Changing the Seeded Catalogue

**Permissions for one of your own applications are created through the API**, not the seed: [6.6](#66-set-up-an-application-with-its-own-roles-and-permissions) walks through it. A grant only takes effect in tokens issued after it, a wildcard grant is a prefix match, and `secrets.manage` can never be covered by a wildcard.

**A change to the platform catalogue itself — a new enforced code, or a new grant to a built-in role — goes into the seed.** Add the row to the seed file that owns its area, and `PermissionSeedCoverageTests` tells you if the code and the seed disagree. Seeds never overwrite, so an existing database also needs a temporary, dated upgrade script; `Auth/Auth_DB/README.md` describes the procedure.

---

## Appendix A. Configured but Not Working

**Everything in this appendix is real configuration that does nothing.** It is collected here so that you stop looking for the setting that will make one of these behave — there isn't one. Each item is either a key with no reader, a column nothing acts on, a filter nothing applies, or an event nobody handles.

**Settings that no code reads.** Setting these changes nothing at all:

| Key | What actually governs the behaviour |
|---|---|
| `Session:LifetimeHours` | `Jwt:RefreshTokenLifetimeDays` — that is the real session lifetime |
| `Session:ExtendOnActivity` | nothing; sessions are not extended |
| `Session:ExtensionHours` | nothing |
| `Session:IdleTimeoutMinutes` | nothing; there is no idle timeout |
| `SecretManagement:RequiredPermission` | the permission is compiled into the controller as `secrets.manage` and cannot be changed by configuration |
| `Services:AuthApi:HealthUrl` (gateway) | `Services:AuthApi:ReadyUrl`, falling back to the base address plus `/ready` |

**Columns that are stored and then ignored:**

| Column | What happens |
|---|---|
| `Users.PasswordExpiresUtc` | Written back unchanged on every update, never given a value. No password ever expires. |
| `Applications.MaxConcurrentSessions` | Stored, validated, returned and sortable — **never enforced**. The only session cap that works is the global `Session:MaxConcurrentSessions`. |
| `Applications.SessionTimeoutMinutes` | Same shape: accepted, stored, returned, and consumed by no sign-in or session path. |
| `Applications.RequireEmailVerification` | Same shape: no authentication path reads it. |
| `ApiKeys.RateLimitPerMinute`, `ApiKeys.RateLimitPerDay` | Stored, validated and returned when a key is validated. **No limiter in this system reads them.** Enforce per-key throttling in the consuming service if you need it. |

**Audit-log outcome fields are empty on older rows.** `AuditLogs` stores `ActionType`, `IsSuccess`, `ErrorMessage` and `CorrelationId`, and the `actionType` and `isSuccess` query parameters filter on them. Rows written before those columns were added hold NULL: they report no outcome, and `actionType` reads as an empty string.

**Stored procedures that nothing calls.** Six are defined; four are used. These two are published to the database and invoked by no code: `sp_RevokeRefreshToken`, `sp_ValidateRefreshToken`. If you are reading one of them to learn how sign-in works, stop — it is not the code that runs. See [Section 7](#7-database-schema-overview).

**Events published to nobody.** `WebhookKeyCreatedEvent` and `WebhookKeyRevokedEvent` are raised and have no handler, so creating or revoking a webhook key writes no audit entry. Separately, the integration-event publisher that exists is a no-op: **nothing leaves this process**, and there is no message broker.

**Two more things that look configured and are not.** `GeoIp:Enabled` is `false` and no database file ships, so city lookup never happens although the library is present. And `Column Encryption Setting=Enabled` in a connection string is inert here, because no column in the schema uses SQL Server's Always Encrypted feature — field protection is done by the application, as described in [Section 8](#8-security-best-practices).

**One integration defect belongs on this list too.** The client library in `Auth.Sdk` sends the gateway header twice — once from the registration and once from the client itself. A two-value header can never match the single-value comparison the gateway middleware performs, so every call the library makes through a token-validating gateway is rejected with 403. The library is also referenced by no project in this repository and is not packaged. Treat it as unfinished.

---

*This guide describes AuthSystem as it exists in this repository, running on .NET 10. Its companions in this folder are [PRODUCTION_DEPLOYMENT_GUIDE.md](PRODUCTION_DEPLOYMENT_GUIDE.md) for deploying it, [APPLICATION_INTEGRATION_GUIDE.md](APPLICATION_INTEGRATION_GUIDE.md) for connecting another application to it, and [02_AUTH_SYSTEM_DOCUMENTATION_EN.md](02_AUTH_SYSTEM_DOCUMENTATION_EN.md) for the product-level view.*
