import { useState } from "react";
import { useTranslation } from "react-i18next";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { getLicenseStatus, importLicense } from "@/api/license";

export function LicensePage() {
  const { t } = useTranslation("system");
  const queryClient = useQueryClient();
  const status = useQuery({ queryKey: ["license", "status"], queryFn: getLicenseStatus });
  const [documentText, setDocumentText] = useState("");
  const [notice, setNotice] = useState<string | null>(null);

  const import_ = useMutation({
    mutationFn: importLicense,
    onSuccess: (next) => {
      queryClient.setQueryData(["license", "status"], next);
      setNotice(
        next.state === "Valid" || next.state === "NotYetValid" || next.state === "HardExpired"
          ? t("private.license.accepted")
          : t("private.license.refused", { state: next.state, reason: next.reason }),
      );
      setDocumentText("");
    },
    onError: (error: Error) => setNotice(t("private.license.importFailed", { message: error.message })),
  });

  const data = status.data;

  return (
    <div className="space-y-6">
      <header className="space-y-1">
        <h1 className="text-2xl font-semibold">{t("private.license.title")}</h1>
        <p className="text-sm opacity-70">{t("private.license.description")}</p>
      </header>

      <section className="rounded-xl border bg-card p-4">
        <div className="text-xs uppercase tracking-wide opacity-60">{t("private.license.deploymentId")}</div>
        <div className="mt-1 flex items-center gap-2">
          <code className="select-all text-sm">{data?.deploymentId ?? "…"}</code>
          <button
            type="button"
            className="text-xs underline"
            onClick={() => void navigator.clipboard?.writeText(data?.deploymentId ?? "")}
          >
            {t("private.license.copy")}
          </button>
        </div>
        <p className="mt-2 text-xs opacity-70">{t("private.license.deploymentHelp")}</p>
      </section>

      <section className="grid grid-cols-1 gap-3 sm:grid-cols-3">
        <Field label={t("private.license.state")} value={data ? `${data.state} (${data.reason})` : "…"} warn={data?.isBlocked} />
        <Field label={t("private.license.edition")} value={data?.edition ?? "—"} />
        <Field label={t("private.license.seats")} value={data ? String(data.seats) : "—"} />
        <Field label={t("private.license.modules")} value={data?.modules.join(", ") || "—"} />
        <Field label={t("private.license.supportUntil")} value={format(data?.supportEndsUtc)} warn={data?.hasSupportExpired} />
        <Field label={t("private.license.updatesUntil")} value={format(data?.updatesEndsUtc)} warn={data?.hasUpdatesExpired} />
        <Field label={t("private.license.hardStop")} value={format(data?.hardExpiresUtc)} warn={data?.isReadOnly} />
        <Field label={t("private.license.signingKey")} value={data?.keyId ?? "—"} />
        <Field label={t("private.license.checked")} value={format(data?.checkedAtUtc)} />
      </section>

      {data?.isReadOnly ? (
        <p className="rounded-lg border border-amber-400/40 bg-amber-500/10 p-3 text-sm">
          {t("private.license.readOnly")}
        </p>
      ) : null}

      <section className="space-y-2">
        <label className="text-sm font-medium" htmlFor="licence-document">
          {t("private.license.document")}
        </label>
        <textarea
          id="licence-document"
          className="h-40 w-full rounded-lg border bg-background p-3 font-mono text-xs"
          value={documentText}
          onChange={(event) => setDocumentText(event.target.value)}
          placeholder="{&quot;payload&quot;: …}"
        />
        <div className="flex items-center gap-3">
          <button
            type="button"
            className="rounded-lg border px-3 py-1.5 text-sm disabled:opacity-50"
            disabled={!documentText.trim() || import_.isPending}
            onClick={() => import_.mutate(documentText)}
          >
            {import_.isPending ? t("private.license.verifying") : t("private.license.install")}
          </button>
          {notice ? <span className="text-xs opacity-80">{notice}</span> : null}
        </div>
      </section>
    </div>
  );
}

function Field({ label, value, warn }: { label: string; value: string; warn?: boolean }) {
  return (
    <div className="rounded-xl border bg-card p-3">
      <div className="text-xs uppercase tracking-wide opacity-60">{label}</div>
      <div className={warn ? "mt-1 text-sm font-medium text-amber-600" : "mt-1 text-sm font-medium"}>{value}</div>
    </div>
  );
}

function format(value?: string | null) {
  if (!value) return "—";
  const parsed = new Date(value);
  return Number.isNaN(parsed.getTime()) ? value : parsed.toLocaleDateString();
}
