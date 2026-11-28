# FullStackHero .NET Starter Kit

> A production-ready modular .NET 11 monolith + two React 19 apps, built for enterprise SaaS and AI products.

This file is the canonical guide for **all** AI coding tools (Claude Code, Gemini CLI, Cursor, Codex, …).
`CLAUDE.md` and `GEMINI.md` are thin bridges that import this file — edit conventions **here**, not there.

This file is the map. Detailed conventions live in `.agents/rules/` and are read on demand — **read the
relevant rule file before working in that area** (see the index below). Keep this file lean.

## What this is

A **modular monolith** (Vertical Slice Architecture) backend that ships with two **React + Vite**
front-ends and a CLI. Multitenancy, auth, auditing, billing, files, chat and more are first-class.

- **Backend** — .NET 11, EF Core 10, PostgreSQL, Redis, JWT + ASP.NET Identity, Finbuckle multitenancy,
  Hangfire, OpenAPI/Scalar, Serilog + OpenTelemetry, .NET Aspire.
- **Frontends** — `clients/admin` (operator-facing) and `clients/dashboard` (tenant-facing): React 19,
  Vite 8, TypeScript 6, TanStack Query v5, React Router 7, Radix + Tailwind v4 (shadcn-style), SignalR/SSE.

## Repo map

| Path | What |
|------|------|
| `src/BuildingBlocks/` | Shared framework libraries (Core, Persistence, Web, Caching, Eventing, Storage, Quota…). **Protected — see below.** |
| `src/Modules/{Name}/` | Bounded contexts. Each has a runtime project + a `.Contracts` project (its only public API). |
| `src/Host/FSH.Starter.Api` | Composition-root Web API host. |
| `src/Host/FSH.Starter.AppHost` | .NET Aspire orchestrator (Postgres, Redis, RustFS, migrator, API, **both React apps**). |
| `src/Host/FSH.Starter.DbMigrator` | One-shot migrate/seed runner. DB is **not** migrated at API startup. |
| `src/Host/FSH.Starter.Migrations.PostgreSQL` | All EF migrations, organized per-module by folder. |
| `src/Tests/` | Per-module tests, `Architecture.Tests` (NetArchTest), `Integration.Tests` (Testcontainers). |
| `clients/admin`, `clients/dashboard` | The two React apps. |
| `deploy/` | Infra (docker, terraform, dokploy). |

The `fsh` CLI (Spectre.Console) lives in `src/Tools/CLI`.

## Tech stack

| Backend | | Frontend | |
|---|---|---|---|
| Framework | .NET 11 / C# latest | Framework | React 19 + Vite 8 + TS 6.x |
| CQRS | Mediator 3.x (source-gen) | Data | TanStack Query v5 |
| Validation | FluentValidation 12.x | Routing | React Router 7 |
| ORM / DB | EF Core 10 / PostgreSQL (Npgsql) | UI | Radix + Tailwind v4 + CVA (shadcn) |
| Auth | JWT Bearer + ASP.NET Identity | Forms | react-hook-form + zod (**admin only**) |
| Multitenancy | Finbuckle 10.x | Realtime | `@microsoft/signalr`, SSE (dashboard) |
| Cache / Jobs | Redis, Hangfire | Tests | Playwright (route-mocked) |
| Docs | OpenAPI + Scalar | API client | hand-written `apiFetch` (no codegen) |
| Hosting | .NET Aspire | Env | runtime `/config.json` (not `VITE_*`) |
| Testing | xUnit, Shouldly, NSubstitute, AutoFixture, NetArchTest, Testcontainers | | |

## Build & run

```bash
# Whole stack (Postgres + pgAdmin + Redis + RustFS + migrator + API + both React apps)
dotnet run --project src/Host/FSH.Starter.AppHost   # one-time: npm install in clients/admin & clients/dashboard

dotnet build-server shutdown                      # reused MSBuild nodes emit phantom CA1034/CA2007/CA1848;
dotnet build src/FSH.Starter.slnx -m:1            # single-node is green. Clearing bin/obj is not the fix.
dotnet run --project src/Host/FSH.Starter.Api       # API only → https://localhost:7030 (/scalar)

cd clients/admin && npm install && npm run dev       # → http://localhost:5173
cd clients/dashboard && npm install && npm run dev   # → http://localhost:5174
```

Judge a command by its exit code, not by piped output: `dotnet build … | tail` reports `tail`'s status, so a failed
build reads as green.

Tests — the default loop needs neither Docker nor a database:
```bash
dotnet test src/Tests/Architecture.Tests/Architecture.Tests.csproj   # boundaries, layering, validators
dotnet test src/Tests/Private.Tests/Private.Tests.csproj             # delivery-plane isolation
dotnet test src/Tests/Identity.Tests/Identity.Tests.csproj           # same shape for every {Module}.Tests
cd clients/admin && npx playwright test                              # route-mocked, no backend
cd clients/dashboard && npx playwright test
```

`dotnet test src/FSH.Starter.slnx` also runs `Integration.Tests` and `Integration.Middleware.Tests` — the only two of
the 18 test projects that reference Testcontainers. They need a live Docker daemon and are **not run and not newly
written by default**. Everything else runs without one (`Ai.Tests` included: it uses the EF InMemory provider).

Migrations / seed (DbMigrator, separate step):
```bash
dotnet run --project src/Host/FSH.Starter.DbMigrator -- apply [--seed]
dotnet run --project src/Host/FSH.Starter.DbMigrator -- list-pending
```

**Ports:** API 7030 (https)/5030 (http) · admin 5173 · dashboard 5174 · Postgres 5432 · pgAdmin 5050 · Valkey 6379 · RustFS 9000/9001 (S3 API/console).

## Delivery planes

The same core ships twice. Which plane a thing belongs to is decided by **which project references it**,
never by a runtime flag, never by `#if`, and never by hiding platform code inside the private binary.

| Plane | Projects | Ships in |
|---|---|---|
| **Core** | `Modules.{Identity,Multitenancy,Auditing,Files,Webhooks,Catalog,Tickets,Chat,Notifications,Ai}` (+ Contracts), all `BuildingBlocks`, `FSH.Starter.Migrations.PostgreSQL` | both |
| **Platform** (SaaS only) | `Modules.Billing*`, `Modules.Multitenancy.Management`, `Modules.Identity.Management`, `Modules.Notifications.Platform`, `Modules.Ai.Platform`, `FSH.Platform.Migrations.PostgreSQL` | `FSH.Starter.Api` only |
| **Private** (on-prem only) | `Modules.Private.Licensing*`, `Modules.Private.Owner*`, `FSH.Starter.Private.Api`, `FSH.Starter.Private.DbMigrator` | `FSH.Private.slnx` only |

Rules that keep that true (all machine-checked — `src/Tests/Private.Tests` and
`clients/dashboard/scripts/check-private-bundle.mjs` fail the build on a violation):

1. **`FSH.Private.slnx` is the build boundary.** Anything listed there is compiled and delivered. The vendor
   signing tool (`src/Tools/FSH.Licensing.Signer`) is in `FSH.Starter.slnx` and never there.
2. **Naming is load-bearing.** A split-off half keeps the parent's namespaces and the `FSH.Modules.*`
   assembly prefix — `.Core` is forbidden in a namespace (`LayerDependencyTests` treats `.Core.` as the
   domain layer and bans EF/data dependencies in it), and an assembly outside the prefix escapes every
   architecture rule silently. Suffix used today: `.Management` / `.Platform`.
3. **Two halves of one bounded context may reference each other; two contexts still may not.**
   `ModuleArchitectureTests` allows the same-module pair (e.g. `Modules.Multitenancy.Management` →
   `Modules.Multitenancy`) and forbids everything else.
4. **Migrations split by plane.** Core assembly `FSH.Starter.Migrations.PostgreSQL` (name is historical —
   it is the *shared* set) serves every context except Billing, which pins
   `FSH.Platform.Migrations.PostgreSQL` through `AddHeroDbContext<T>(migrationsAssembly)`.
5. **Seeding is named by the host, not chosen by a module**: the SaaS hosts register `SaasIdentitySeedPolicy`
   (root/Admin/Basic), the private hosts register `PrivateIdentitySeedPolicy` (Owner/User). `IdentityModule`
   fails fast when nothing is registered.
6. **The private edition keeps the tenant table and `tenant_id`** and runs one fixed tenant. It hides the
   concept in the UI only; `/api/v1/tenants` theme + status endpoints stay core. Tenant administration,
   expiry middleware and the expiry job are platform.
7. **Frontend**: `npm run build:private` in `clients/dashboard` produces `dist.private` from
   `main.private.tsx` → `routes.private.tsx`. Shared modules must not statically import the SaaS route
   table or the billing banner — edition-specific pieces are handed to the shared shell by the entry
   through `src/lib/edition-surface.ts` (set by `src/edition.saas.tsx` and `src/edition.private.tsx`).
8. **Sandbox monitoring**: the provider-neutral contracts, collector, reconciliation and snapshot live in
   Core Ai. SaaS cross-tenant endpoints live in `Modules.Ai.Platform`; the private installation's local
   Owner endpoints live in `Modules.Private.Owner`. A new cloud provider adds a lifecycle/inventory
   adapter and capability defaults — it does not duplicate the jobs, API, reconciliation or either UI.

`AddHeroPlatform`/`UseHeroPlatform` no longer exist: both hosts call `AddHeroCore`/`UseHeroCore`, and the
platform modules contribute their own permissions and endpoints when they are loaded.

## Delivery-plane quick checks

```bash
dotnet build src/FSH.Starter.slnx -m:1 && dotnet test src/Tests/Private.Tests/Private.Tests.csproj   # SaaS + isolation
dotnet build src/FSH.Private.slnx -m:1                                                             # private graph builds alone
dotnet run -e DOTNET_ENVIRONMENT=Development --project src/Host/FSH.Starter.Private.Api -- --dump-endpoints   # no DB; -e is required — this host has no launchSettings.json
cd clients/dashboard && npm run build:private                                                   # bundle scan
pwsh -File deploy/private/build-private-release.ps1 -Version <x.y.z>                            # publish + artifact scan + manifest
```

## Branching & PRs

Single long-lived branch: **`main`** (the default) — there is **no `develop`**. Branch from and target `main`; stable releases are cut from `v*` tags. CI is split into path-scoped **Backend CI** (`src/**`) and **Frontend CI** (`clients/**`) workflows; branch protection requires only those two gate checks — never the individual jobs, which are skipped on the other side's PRs.

## Golden rules (do not break)

1. **Module boundaries** — a module references another module only through its `.Contracts` project, never its runtime project. Enforced by `Architecture.Tests`.
2. **Registering a Core module touches EIGHT places** — in **each of the four hosts** (`FSH.Starter.Api`, `FSH.Starter.DbMigrator`, `FSH.Starter.Private.Api`, `FSH.Starter.Private.DbMigrator`): the Mediator `o.Assemblies` pair (a Contracts marker **and** the module type) plus the `moduleAssemblies` array. A missing Mediator marker = handlers silently undiscovered. The Contracts assembly must already contain a real `ICommand`/`IQuery` before its marker is listed — Roslyn drops unused assembly references from the output DLL and Mediator validates the *compiled* references, so an empty Contracts assembly fails the build with `MSG0007`. Platform-only modules appear in the two SaaS hosts only. See `architecture.md`.
3. **Tenant isolation is default-ON** via `BaseDbContext`. Opt out only via `IGlobalEntity`. Subclass DbContexts call `base.OnModelCreating` **last**. See `database.md`.
4. **Do NOT modify `src/BuildingBlocks`** without explicit approval — shared by every module, wide blast radius.
5. **Mediator handlers must be `public sealed`**, return `ValueTask<T>`, and `.ConfigureAwait(false)` every await.
6. **Structured logging only** — no string interpolation in log messages; use message templates / `[LoggerMessage]`.
7. **Propagate `CancellationToken`** into every EF/IO call; add as `= default` on public service methods.
8. **Every command handler + paginated query handler needs a validator** (`{Name}Validator`). Enforced by `Architecture.Tests`.
9. **Frontend: pass per-call data through `mutate(arg)`**, never via state the mutation callbacks close over (execute-time race). See `frontend/shared.md`.
10. **Production storage is S3-only.** Local static storage is development-only; both hosts fail fast when Production is configured for it.
11. **AI safety defaults are enforced.** Public sandbox networking and automatic tool approval require explicit operator opt-in; cross-tenant AI monitoring is root-only.

## Rules index — read the relevant file before you work

**Backend / cross-cutting** (`.agents/rules/`)

| Working on… | Read |
|---|---|
| Module structure, boundaries, registration, DI, middleware order, config | `architecture.md` |
| Endpoints, CQRS, validation, exceptions, permissions, versioning | `api-conventions.md` |
| EF Core, entities, migrations, tenant isolation, query filters | `database.md` |
| Cross-module events, Outbox/Inbox, idempotent handlers | `eventing.md` |
| Caching (HybridCache/Redis), keys, invalidation | `caching.md` |
| Background jobs (Hangfire), recurring jobs | `jobs.md` |
| Outbound HTTP resilience (Polly) | `resilience.md` |
| Files/blobs, presigned uploads, providers | `storage.md` |
| CORS, security headers, rate limiting, idempotency, quotas, front-end link origins | `security.md` |
| SignalR / SSE backend | `realtime.md` |
| Logging, correlation, OpenTelemetry | `logging.md` |
| Localization (i18n), request culture, resource catalogs, localized exceptions | `localization.md` |
| Unit test conventions, NetArchTest | `testing.md` |
| Integration tests (Testcontainers harness + gotchas) | `integration-testing.md` |
| **Modifying `src/BuildingBlocks`** (read first — it's protected) | `buildingblocks-protection.md` |
| A specific module's quirks | `modules/{module}.md` (identity, multitenancy, chat, files, webhooks, auditing, billing, catalog, tickets, notifications) |

**Frontend** (`.agents/rules/frontend/`)

| Working on… | Read |
|---|---|
| Any React work (shared stack, API client, Query, Tailwind, design language) | `frontend/shared.md` |
| The operator app (`clients/admin`) | `frontend/admin.md` |
| The tenant app (`clients/dashboard`) | `frontend/dashboard.md` |

## Coding style (backend)

File-scoped namespaces · 4-space indent · explicit types (`var` only when RHS-obvious) · `is null` /
`is not null` · pattern matching + switch expressions · `ArgumentNullException.ThrowIfNull` guards ·
records for DTOs/events/value objects · `default!` for required non-nullable strings. Build runs with
`TreatWarningsAsErrors` — warnings fail the build.

## Adding things (quick pointers)

- **Feature** — Contracts command/query → handler → validator → endpoint → wire in module `MapEndpoints()` → tests. Details: `api-conventions.md`.
- **Module** — new `Modules.{Name}` + `.Contracts`, implement `IModule` w/ assembly-level `[assembly: FshModule(typeof(XModule), order)]`, register in **all four hosts** (eight sites for a Core module — golden rule 2), add migration folder + tests. Details: `architecture.md`.
- **React page** — API module (`src/api/`) → keys in `src/locales/en-US/{ns}.json` **plus the same keys in `zh-CN/{ns}.json`** (zh-CN is the shipped default, so `tests/i18n/parity.spec.ts` fails on a key it lacks or a drifted `{{placeholder}}`; pt-BR may lag) → page (`t()`) → register lazy route → (admin) mirror permission + RouteGuard → Playwright test. Details: `frontend/shared.md`.

## AI tooling resources

- **Rules** — `.agents/rules/*.md` (indexed above). Read on demand.
- **Skills** — `.agents/skills/*/SKILL.md`: step-by-step task recipes. Scaffolders: `add-feature`, `add-entity`, `add-module`, `add-react-page`, `add-full-slice`. Ops: `create-migration`, `add-integration-event`, `add-permission`. Reference: `query-patterns`, `testing-guide`, `mediator-reference`.
- **Workflows** — `.agents/workflows/*.md`: task playbooks (`code-reviewer`, `feature-scaffolder`, `module-creator`, `architecture-guard`, `migration-helper`).
