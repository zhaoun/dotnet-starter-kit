import { useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { getLicenseStatus, importLicense } from "@/api/license";

/**
 * Private-edition Licence page: read the entitlement, hand the vendor the deployment id, install the
 * signed document they return.
 *
 * Copy is inline English (see the note in `pages/private/overview.tsx` for why the i18n pass is a separate
 * change). The important UI rule mirrors the server: nothing on this page may imply that data becomes
 * unreachable — an expired licence narrows writes, and this is where the operator fixes it.
 */
export function LicensePage() {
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
          ? "Document accepted."
          : `Document refused (${next.state}: ${next.reason}); the installed licence is unchanged.`,
      );
      setDocumentText("");
    },
    onError: (error: Error) => setNotice(`Import failed: ${error.message}`),
  });

  const data = status.data;

  return (
    <div className="space-y-6">
      <header className="space-y-1">
        <h1 className="text-2xl font-semibold">Licence</h1>
        <p className="text-sm opacity-70">
          Verified offline against a public key built into this build. Nothing here contacts the vendor.
        </p>
      </header>

      <section className="rounded-xl border bg-card p-4">
        <div className="text-xs uppercase tracking-wide opacity-60">Deployment id</div>
        <div className="mt-1 flex items-center gap-2">
          <code className="select-all text-sm">{data?.deploymentId ?? "…"}</code>
          <button
            type="button"
            className="text-xs underline"
            onClick={() => void navigator.clipboard?.writeText(data?.deploymentId ?? "")}
          >
            Copy
          </button>
        </div>
        <p className="mt-2 text-xs opacity-70">
          Send this value with your licence request. Documents are signed for one deployment id and refuse
          to install anywhere else.
        </p>
      </section>

      <section className="grid grid-cols-1 gap-3 sm:grid-cols-3">
        <Field label="State" value={data ? `${data.state} (${data.reason})` : "…"} warn={data?.isBlocked} />
        <Field label="Edition" value={data?.edition ?? "—"} />
        <Field label="Seats" value={data ? String(data.seats) : "—"} />
        <Field label="Modules" value={data?.modules.join(", ") || "—"} />
        <Field label="Support until" value={format(data?.supportEndsUtc)} warn={data?.hasSupportExpired} />
        <Field label="Updates until" value={format(data?.updatesEndsUtc)} warn={data?.hasUpdatesExpired} />
        <Field label="Hard stop" value={format(data?.hardExpiresUtc)} warn={data?.isReadOnly} />
        <Field label="Signing key" value={data?.keyId ?? "—"} />
        <Field label="Checked" value={format(data?.checkedAtUtc)} />
      </section>

      {data?.isReadOnly ? (
        <p className="rounded-lg border border-amber-400/40 bg-amber-500/10 p-3 text-sm">
          Read-only: writes are refused, your data stays readable and exportable. Importing a renewed
          document restores writing immediately — no restart, no reinstallation.
        </p>
      ) : null}

      <section className="space-y-2">
        <label className="text-sm font-medium" htmlFor="licence-document">
          Signed licence document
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
            {import_.isPending ? "Verifying…" : "Install licence"}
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

function format(value?: string | null): string {
  if (!value) return "—";
  const parsed = new Date(value);
  return Number.isNaN(parsed.getTime()) ? value : parsed.toLocaleDateString();
}
