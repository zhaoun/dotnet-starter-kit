import { useQuery } from "@tanstack/react-query";
import { getLicenseStatus } from "@/api/license";

/**
 * The private edition's landing page.
 *
 * It exists because the SaaS overview renders billing usage widgets, and importing it here would pull
 * `api/billing` (and every `/api/v1/billing` path literal) into a bundle that is supposed to prove it has
 * none. The copy is inline English for now: adding a `private` i18n namespace means extending the
 * `LazyNamespace` union in `src/i18n.ts` first, and that edit belongs with the translation pass rather
 * than smuggled in here.
 */
export function PrivateOverviewPage() {
  const status = useQuery({ queryKey: ["license", "status"], queryFn: getLicenseStatus });

  return (
    <div className="space-y-6">
      <header className="space-y-1">
        <h1 className="text-2xl font-semibold">Installation</h1>
        <p className="text-sm opacity-70">
          Licence state, entitlement dates and the operator actions that keep this deployment running.
        </p>
      </header>

      <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
        <Stat label="Licence" value={status.data?.state ?? "…"} tone={status.data?.isBlocked ? "warn" : "ok"} />
        <Stat label="Edition" value={status.data?.edition ?? "—"} />
        <Stat label="Seats" value={status.data ? String(status.data.seats) : "—"} />
      </div>

      {status.data?.isReadOnly ? (
        <p className="rounded-lg border border-amber-400/40 bg-amber-500/10 p-3 text-sm">
          This licence has passed its expiry date, so the installation is read-only. Your data stays
          readable and exportable; import a renewed licence from the Licence page to resume writing.
        </p>
      ) : null}

      <nav aria-label="Operator" className="grid grid-cols-1 gap-3 sm:grid-cols-3">
        <Link href="/license" title="Licence" body="Deployment id, import a signed document, see what is entitled." />
        <Link href="/system" title="System settings" body="Versions, database target, and whether mail, storage and cache are configured." />
        <Link href="/backup" title="Backup & restore" body="The exact dump and restore commands for this installation." />
      </nav>
    </div>
  );
}

function Stat({ label, value, tone }: { label: string; value: string; tone?: "ok" | "warn" }) {
  return (
    <div className="rounded-xl border bg-card p-4">
      <div className="text-xs uppercase tracking-wide opacity-60">{label}</div>
      <div className={tone === "warn" ? "mt-1 text-lg font-medium text-amber-600" : "mt-1 text-lg font-medium"}>
        {value}
      </div>
    </div>
  );
}

function Link({ href, title, body }: { href: string; title: string; body: string }) {
  return (
    <a href={href} className="rounded-xl border bg-card p-4 hover:bg-accent/40">
      <div className="text-sm font-medium">{title}</div>
      <div className="mt-1 text-xs opacity-70">{body}</div>
    </a>
  );
}
