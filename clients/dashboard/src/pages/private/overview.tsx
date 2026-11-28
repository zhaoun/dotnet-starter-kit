import { Link } from "react-router-dom";
import { useTranslation } from "react-i18next";
import { useQuery } from "@tanstack/react-query";
import { getLicenseStatus } from "@/api/license";

export function PrivateOverviewPage() {
  const { t } = useTranslation("system");
  const status = useQuery({ queryKey: ["license", "status"], queryFn: getLicenseStatus });

  return (
    <div className="space-y-6">
      <header className="space-y-1">
        <h1 className="text-2xl font-semibold">{t("private.overview.title")}</h1>
        <p className="text-sm opacity-70">{t("private.overview.description")}</p>
      </header>

      <div className="grid grid-cols-1 gap-3 sm:grid-cols-3">
        <Stat label={t("private.overview.licence")} value={status.data?.state ?? "…"} tone={status.data?.isBlocked ? "warn" : "ok"} />
        <Stat label={t("private.overview.edition")} value={status.data?.edition ?? "—"} />
        <Stat label={t("private.overview.seats")} value={status.data ? String(status.data.seats) : "—"} />
      </div>

      {status.data?.isReadOnly ? (
        <p className="rounded-lg border border-amber-400/40 bg-amber-500/10 p-3 text-sm">
          {t("private.overview.readOnly")}
        </p>
      ) : null}

      <nav aria-label={t("private.overview.operatorNav")} className="grid grid-cols-1 gap-3 sm:grid-cols-3">
        <LinkCard to="/license" title={t("private.overview.licenceLink")} body={t("private.overview.licenceBody")} />
        <LinkCard to="/system" title={t("private.overview.systemLink")} body={t("private.overview.systemBody")} />
        <LinkCard to="/backup" title={t("private.overview.backupLink")} body={t("private.overview.backupBody")} />
      </nav>
    </div>
  );
}

function Stat({ label, value, tone }: { label: string; value: string; tone?: "ok" | "warn" }) {
  return (
    <div className="rounded-xl border bg-card p-4">
      <div className="text-xs uppercase tracking-wide opacity-60">{label}</div>
      <div className={tone === "warn" ? "mt-1 text-lg font-medium text-amber-600" : "mt-1 text-lg font-medium"}>{value}</div>
    </div>
  );
}

function LinkCard({ to, title, body }: { to: string; title: string; body: string }) {
  return (
    <Link to={to} className="rounded-xl border bg-card p-4 hover:bg-accent/40">
      <div className="text-sm font-medium">{title}</div>
      <div className="mt-1 text-xs opacity-70">{body}</div>
    </Link>
  );
}
