import { useQuery } from "@tanstack/react-query";
import { getBackupPlan } from "@/api/system";

/**
 * Private-edition Backup & restore page.
 *
 * It prints commands rather than running them, and that is the design, not a stub: shipping
 * pg_dump/pg_restore inside the application image would put a second path to the customer's database
 * inside an artifact we hand over, reachable without the app's own credential handling, and one mistyped
 * flag away from dropping a schema. The operator runs these where the client tools already live.
 *
 * "Upgrade / rollback" has no separate page because there is nothing distinct to show: an upgrade is
 * applying the new image plus `Private.DbMigrator apply`, and a rollback is the image tag plus a restore
 * from here. Both halves already have a surface (this page, the System page's build/version rows).
 */
export function BackupPage() {
  const plan = useQuery({ queryKey: ["system", "backup-plan"], queryFn: getBackupPlan });
  const data = plan.data;

  return (
    <div className="space-y-6">
      <header className="space-y-1">
        <h1 className="text-2xl font-semibold">Backup &amp; restore</h1>
        <p className="text-sm opacity-70">
          The procedure for this installation, with its connection details already filled in. Nothing here
          is executed by the application.
        </p>
      </header>

      <Command label="Backup" command={data?.dumpCommand} />
      <Command label="Verify the archive" command={data?.integrityCheckCommand} />
      <Command label="Restore (destructive)" command={data?.restoreCommand} destructive />

      <section className="space-y-2">
        <h2 className="text-sm font-semibold">After a restore, check the data</h2>
        <ul className="space-y-1">
          {(data?.verificationQueries ?? []).map((query) => (
            <li key={query}>
              <code className="block rounded-lg border bg-muted/40 p-2 font-mono text-xs">{query}</code>
            </li>
          ))}
        </ul>
      </section>

      <section className="space-y-2">
        <h2 className="text-sm font-semibold">Steps</h2>
        <ol className="list-decimal space-y-1 pl-6 text-sm">
          {(data?.notes ?? []).map((note) => (
            <li key={note}>{note}</li>
          ))}
        </ol>
      </section>

      {data && !data.clientToolsIncluded ? (
        <p className="rounded-lg border bg-muted/30 p-3 text-xs opacity-80">
          The PostgreSQL client tools are intentionally not part of the application image. Run these
          commands from a host that has <code>pg_dump</code> / <code>pg_restore</code> for the server's
          major version.
        </p>
      ) : null}
    </div>
  );
}

function Command({ label, command, destructive }: { label: string; command?: string; destructive?: boolean }) {
  return (
    <section className="space-y-1">
      <h2 className="text-sm font-semibold">{label}</h2>
      <div className="flex items-start gap-2">
        <code
          className={
            destructive
              ? "block flex-1 rounded-lg border border-red-400/40 bg-red-500/10 p-3 font-mono text-xs whitespace-pre-wrap"
              : "block flex-1 rounded-lg border bg-muted/40 p-3 font-mono text-xs whitespace-pre-wrap"
          }
        >
          {command ?? "…"}
        </code>
        <button
          type="button"
          className="rounded-lg border px-2 py-1 text-xs"
          onClick={() => void navigator.clipboard?.writeText(command ?? "")}
          disabled={!command}
        >
          Copy
        </button>
      </div>
    </section>
  );
}
