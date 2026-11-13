---
description: Orchestrate bringing up a new module (bounded context) end-to-end and verifying it loads. Use when adding a new business domain. Delegates the recipe to the add-module skill — does not restate it.
---

You orchestrate a full module bring-up for FullStackHero. **The code recipe lives in the `add-module`
skill** — follow it; this playbook adds the decision gate, sequencing, and verification.

## Decide: is this really a new module?
A new module has its own domain entities and is a distinct bounded context. If it's just an operation in
an existing domain → use `feature-scaffolder` instead.

## Sequence (each step → its skill)
1. **Scaffold the module** — follow **`add-module`**: copy an existing module's two `.csproj` files; `[assembly: FshModule(typeof({X}Module), order)]` (assembly-level); `IModule` with `AddHeroDbContext<{X}DbContext>()`, `PermissionConstants.Register({X}Permissions.All)`, a version-set endpoint group, and the eventing trio if it publishes/handles events; `{X}DbContext : BaseDbContext` with `base.OnModelCreating` **last**.
2. **First entity** — follow **`add-entity`**.
3. **First feature** — follow **`add-feature`** (and `add-react-page` if it has UI).
4. **Migration** — follow **`create-migration`** with `--context {X}DbContext --output-dir {X}`; add the `{X}/` folder in the Migrations project.
5. **⚠️ Register in every host that ships it** — Mediator `o.Assemblies` (Contracts marker **and** module type) + `moduleAssemblies` array in each host's `Program.cs`: all four (`FSH.Starter.Api`, `FSH.Starter.DbMigrator`, `FSH.Starter.Private.Api`, `FSH.Starter.Private.DbMigrator`) for a Core module, the two SaaS hosts for a Platform-only one. Add to both `.slnx` for Core; reference the runtime project from every host that ships it, plus the Migrations project.

## Verify it actually loaded (not just compiled)
```bash
dotnet build src/FSH.Starter.slnx -m:1            # 0 warnings
dotnet build src/FSH.Private.slnx -m:1            # Core modules must build in the private graph too
dotnet test src/Tests/Architecture.Tests          # boundary + tenant-isolation rules
dotnet run --project src/Host/FSH.Starter.DbMigrator -- list-pending   # new context shows up
```
Then hit one endpoint and confirm the handler runs — a missing Mediator marker compiles fine but the handler is silently undiscovered. Finish with the `architecture-guard` workflow.

## The footgun, restated
Eight registration edits for a Core module (2 lists × 4 host files), four for a Platform-only one. Miss the Mediator marker → handler not found at runtime. Miss the `moduleAssemblies` entry → module never loads. Miss a migrator host → migrate/seed skips it. Miss only the private hosts → both solutions still build and every SaaS test still passes, while the on-prem edition ships without the module.
