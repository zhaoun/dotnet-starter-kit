import { useTranslation } from "react-i18next";
import { useQuery } from "@tanstack/react-query";
import { getBackupPlan } from "@/api/system";

export function BackupPage() {
  const { t } = useTranslation("system");
  const plan = useQuery({ queryKey: ["system", "backup-plan"], queryFn: getBackupPlan });
  const data = plan.data;

  return (
    <div className="space-y-6">
      <header className="space-y-1">
        <h1 className="text-2xl font-semibold">{t("private.backup.title")}</h1>
        <p className="text-sm opacity-70">{t("private.backup.description")}</p>
      </header>

      <Command label={t("private.backup.backup")} command={data?.dumpCommand} />
      <Command label={t("private.backup.verify")} command={data?.integrityCheckCommand} />
      <Command label={t("private.backup.restore")} command={data?.restoreCommand} destructive />

      <section className="space-y-2">
        <h2 className="text-sm font-semibold">{t("private.backup.afterRestore")}</h2>
        <ul className="space-y-1">
          {(data?.verificationQueries ?? []).map((query) => (
            <li key={query}>
              <code className="block rounded-lg border bg-muted/40 p-2 font-mono text-xs">{query}</code>
            </li>
          ))}
        </ul>
      </section>

      <section className="space-y-2">
        <h2 className="text-sm font-semibold">{t("private.backup.steps")}</h2>
        <ol className="list-decimal space-y-1 pl-6 text-sm">
          {(data?.notes ?? []).map((note) => (
            <li key={note}>{note}</li>
          ))}
        </ol>
      </section>

      {data && !data.clientToolsIncluded ? (
        <p className="rounded-lg border bg-muted/30 p-3 text-xs opacity-80">
          {t("private.backup.clientToolsPre")} <code>pg_dump</code> / <code>pg_restore</code>{" "}
          {t("private.backup.clientToolsPost")}
        </p>
      ) : null}
    </div>
  );
}

function Command({ label, command, destructive }: { label: string; command?: string; destructive?: boolean }) {
  const { t } = useTranslation("system");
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
          {t("private.backup.copy")}
        </button>
      </div>
    </section>
  );
}
