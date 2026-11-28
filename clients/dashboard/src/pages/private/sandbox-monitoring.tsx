import { useState } from "react";
import { useTranslation } from "react-i18next";
import type { TFunction } from "i18next";
import { keepPreviousData, useQuery } from "@tanstack/react-query";
import {
  AlertTriangle,
  Boxes,
  RefreshCw,
  Server,
  ShieldAlert,
} from "lucide-react";
import {
  getSandboxInstances,
  getSandboxMonitoring,
  type SandboxInstance,
  type SandboxInstancesParams,
  type SandboxJobStatus,
  type SandboxMonitoringSnapshot,
} from "@/api/sandbox-monitoring";
import { useAuth } from "@/auth/use-auth";
import { ApiRequestError } from "@/lib/api-client";
import { cn } from "@/lib/cn";
import { Button } from "@/components/ui/button";
import { Skeleton } from "@/components/ui/skeleton";
import {
  EntityListHeader,
  EntityListRow,
  EntityPageHeader,
  EntityPager,
  EntityStatusBadge,
  type EntityStatusTone,
} from "@/components/list";

const POLL_INTERVAL_MS = 60_000;
const PAGE_SIZE = 20;
const VIEW_PERMISSION = "Permissions.System.Sandbox.View";
const EMPTY_VALUE = "—";

const STATE_KEYS = {
  unknown: "sandbox.state.unknown",
  unconfigured: "sandbox.state.unconfigured",
  healthy: "sandbox.state.healthy",
  ok: "sandbox.state.healthy",
  reachable: "sandbox.state.reachable",
  unreachable: "sandbox.state.unreachable",
  degraded: "sandbox.state.degraded",
  unhealthy: "sandbox.state.unhealthy",
  stale: "sandbox.state.stale",
  neverrun: "sandbox.state.neverRun",
  running: "sandbox.state.running",
  starting: "sandbox.state.starting",
  stopping: "sandbox.state.stopping",
  resizing: "sandbox.state.resizing",
  pending: "sandbox.state.pending",
  active: "sandbox.state.active",
  paused: "sandbox.state.paused",
  suspended: "sandbox.state.suspended",
  failed: "sandbox.state.failed",
  error: "sandbox.state.failed",
  expired: "sandbox.state.expired",
  released: "sandbox.state.released",
  stopped: "sandbox.state.stopped",
  supported: "sandbox.state.supported",
  absent: "sandbox.state.absent",
  matched: "sandbox.state.matched",
  reconciled: "sandbox.state.reconciled",
  vendoronly: "sandbox.state.vendorOnly",
  leaseonly: "sandbox.state.leaseOnly",
  drift: "sandbox.state.drift",
} as const satisfies Record<string, `sandbox.state.${string}`>;

function stateLabel(t: TFunction<"system">, value: string | null | undefined): string {
  if (!value) return t("sandbox.noValue");
  const key = STATE_KEYS[value.toLowerCase() as keyof typeof STATE_KEYS];
  return key ? t(key) : value;
}

function stateTone(value: string | null | undefined): EntityStatusTone {
  switch (value?.toLowerCase()) {
    case "healthy":
    case "ok":
    case "reachable":
    case "matched":
    case "running":
    case "active":
    case "supported":
    case "reconciled":
      return "success";
    case "degraded":
    case "starting":
    case "stopping":
    case "resizing":
    case "pending":
    case "paused":
    case "suspended":
    case "unknown":
    case "unconfigured":
    case "stale":
    case "neverrun":
      return "warning";
    case "unreachable":
    case "unhealthy":
    case "failed":
    case "error":
    case "expired":
    case "drift":
      return "danger";
    default:
      return "default";
  }
}

function formatNumber(value: number): string {
  return new Intl.NumberFormat(i18nLanguage()).format(value);
}

function i18nLanguage(): string {
  // The page is rendered only after i18n initialization; resolvedLanguage also honors English fallback.
  return document.documentElement.lang || "en-US";
}

function formatTimestamp(value: string | null): string {
  if (!value) return EMPTY_VALUE;
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return value;
  return new Intl.DateTimeFormat(i18nLanguage(), {
    year: "numeric",
    month: "2-digit",
    day: "2-digit",
    hour: "2-digit",
    minute: "2-digit",
    second: "2-digit",
    hour12: false,
  }).format(date);
}

function formatBytes(value: number): string {
  if (value < 1024) return `${formatNumber(value)} B`;
  const units = ["KB", "MB", "GB", "TB"];
  let amount = value / 1024;
  let unit = units[0];
  for (const next of units.slice(1)) {
    if (amount < 1024) break;
    amount /= 1024;
    unit = next;
  }
  return `${new Intl.NumberFormat(i18nLanguage(), { maximumFractionDigits: 1 }).format(amount)} ${unit}`;
}

function errorMessage(error: unknown, fallback: string): string {
  return error instanceof ApiRequestError
    ? error.problem?.detail ?? error.message
    : fallback;
}

export function SandboxMonitoringPage() {
  const { t } = useTranslation("system");
  const { user, permissionsHydrated } = useAuth();
  const canView = permissionsHydrated && (user?.permissions.includes(VIEW_PERMISSION) ?? false);
  const [pageNumber, setPageNumber] = useState(1);
  const [status, setStatus] = useState("");
  const [tenantId, setTenantId] = useState("");
  const [sortBy, setSortBy] = useState<SandboxInstancesParams["sortBy"]>("CreatedAtUtc");
  const [sortDir, setSortDir] = useState<"asc" | "desc">("desc");

  const summary = useQuery({
    queryKey: ["system", "sandbox", "monitoring"],
    queryFn: ({ signal }) => getSandboxMonitoring(signal),
    enabled: canView,
    refetchInterval: POLL_INTERVAL_MS,
    refetchOnWindowFocus: false,
  });
  const instances = useQuery({
    queryKey: [
      "system",
      "sandbox",
      "instances",
      { pageNumber, pageSize: PAGE_SIZE, status, tenantId, sortBy, sortDir },
    ],
    queryFn: ({ signal }) =>
      getSandboxInstances(
        { pageNumber, pageSize: PAGE_SIZE, status: status.trim(), tenantId: tenantId.trim(), sortBy, sortDir },
        signal,
      ),
    enabled: canView,
    placeholderData: keepPreviousData,
    refetchInterval: POLL_INTERVAL_MS,
    refetchOnWindowFocus: false,
  });

  function resetPage() {
    setPageNumber(1);
  }

  function refresh() {
    if (!canView) return;
    void summary.refetch();
    void instances.refetch();
  }

  const filtersActive = status.length > 0 || tenantId.trim().length > 0 || sortBy !== "CreatedAtUtc" || sortDir !== "desc";

  return (
    <div className="space-y-6 pb-10">
      <EntityPageHeader
        icon={Boxes}
        title={t("sandbox.title")}
        description={t("sandbox.description")}
        total={instances.data?.totalCount}
        unit="item"
      >
        <Button variant="outline" disabled={!canView || summary.isFetching || instances.isFetching} onClick={refresh}>
          <RefreshCw className={cn("size-4", (summary.isFetching || instances.isFetching) && "animate-spin")} />
          {t("sandbox.refresh")}
        </Button>
      </EntityPageHeader>

      {!permissionsHydrated ? (
        <LoadingPanel label={t("sandbox.loading")} />
      ) : !canView ? (
        <EmptyPanel
          icon={ShieldAlert}
          title={t("sandbox.noAccessTitle")}
          body={t("sandbox.noAccessBody")}
        />
      ) : (
        <>
          {summary.isLoading ? (
            <LoadingPanel label={t("sandbox.loading")} />
          ) : summary.isError ? (
            <ErrorPanel title={t("sandbox.summaryError")} message={errorMessage(summary.error, t("sandbox.summaryError"))} />
          ) : summary.data ? (
            <SnapshotPanels snapshot={summary.data} />
          ) : null}

          <section aria-labelledby="sandbox-instances-title" className="space-y-3">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <h2 id="sandbox-instances-title" className="font-display text-lg font-semibold tracking-tight">
                {t("sandbox.instances")}
              </h2>
              {instances.data && (
                <span className="text-xs font-medium text-[var(--color-muted-foreground)]">
                  {t("sandbox.found", { count: instances.data.totalCount })}
                </span>
              )}
            </div>

            <div className="grid gap-3 rounded-xl border bg-card p-4 sm:grid-cols-2 lg:grid-cols-5" aria-label={t("sandbox.filters")}>
              <Field label={t("sandbox.filterStatus")}>
                <input
                  className={INPUT_CLASS}
                  value={status}
                  onChange={(event) => { setStatus(event.target.value); resetPage(); }}
                  placeholder={stateLabel(t, "Running")}
                />
              </Field>
              <Field label={t("sandbox.filterTenant")}>
                <input
                  className={INPUT_CLASS}
                  value={tenantId}
                  onChange={(event) => { setTenantId(event.target.value); resetPage(); }}
                  placeholder={t("sandbox.filterTenantPlaceholder")}
                />
              </Field>
              <Field label={t("sandbox.filterSort")}>
                <select className={INPUT_CLASS} value={sortBy} onChange={(event) => { setSortBy(event.target.value as SandboxInstancesParams["sortBy"]); resetPage(); }}>
                  <option value="CreatedAtUtc">{t("sandbox.sortCreated")}</option>
                  <option value="Status">{t("sandbox.sortStatus")}</option>
                  <option value="Tenant">{t("sandbox.sortTenant")}</option>
                  <option value="ExpiresAtUtc">{t("sandbox.sortExpires")}</option>
                </select>
              </Field>
              <Field label={t("sandbox.sortDirection")}>
                <select className={INPUT_CLASS} value={sortDir} onChange={(event) => { setSortDir(event.target.value as "asc" | "desc"); resetPage(); }}>
                  <option value="desc">{t("sandbox.sortDesc")}</option>
                  <option value="asc">{t("sandbox.sortAsc")}</option>
                </select>
              </Field>
              <div className="flex items-end gap-2">
                <Button variant="outline" className="h-9 flex-1" onClick={() => { setStatus(""); setTenantId(""); setSortBy("CreatedAtUtc"); setSortDir("desc"); resetPage(); }} disabled={!filtersActive}>
                  {t("sandbox.clearFilters")}
                </Button>
              </div>
            </div>

            {instances.isError && (
              <ErrorPanel title={t("sandbox.instancesError")} message={errorMessage(instances.error, t("sandbox.instancesError"))} />
            )}
            {instances.isError ? null : instances.isLoading ? (
              <LoadingPanel label={t("sandbox.loading")} />
            ) : instances.data?.items.length ? (
              <>
                <InstanceTable items={instances.data.items} />
                <EntityPager
                  page={instances.data.pageNumber}
                  totalPages={Math.max(instances.data.totalPages, 1)}
                  hasPrev={instances.data.hasPrevious}
                  hasNext={instances.data.hasNext}
                  onPrev={() => setPageNumber((page) => Math.max(1, page - 1))}
                  onNext={() => setPageNumber((page) => page + 1)}
                />
              </>
            ) : (
              <EmptyPanel icon={Boxes} title={t("sandbox.emptyTitle")} body={t("sandbox.emptyBody")} />
            )}
          </section>
        </>
      )}
    </div>
  );
}

const INPUT_CLASS = "h-9 w-full rounded-lg border border-[var(--color-border)] bg-[var(--color-background)] px-3 text-sm text-[var(--color-foreground)] outline-none focus:border-[var(--color-ring)] focus:ring-2 focus:ring-[var(--color-ring)]/15";

function Field({ label, children }: { label: string; children: React.ReactNode }) {
  return (
    <label className="space-y-1.5 text-xs font-medium text-[var(--color-muted-foreground)]">
      <span>{label}</span>
      {children}
    </label>
  );
}

function LoadingPanel({ label }: { label: string }) {
  return (
    <div role="status" aria-busy="true" className="space-y-3 rounded-xl border bg-card p-5">
      <span className="sr-only">{label}</span>
      <Skeleton className="h-5 w-40" />
      <Skeleton className="h-24 w-full" />
    </div>
  );
}

function ErrorPanel({ title, message }: { title: string; message: string }) {
  return (
    <div role="alert" className="flex items-start gap-3 rounded-xl border border-[oklch(from_var(--color-destructive)_l_c_h_/_0.3)] bg-[oklch(from_var(--color-destructive)_l_c_h_/_0.05)] p-4">
      <AlertTriangle className="mt-0.5 size-4 shrink-0 text-[var(--color-destructive)]" aria-hidden />
      <div>
        <h2 className="text-sm font-semibold text-[var(--color-destructive)]">{title}</h2>
        <p className="mt-1 break-words text-sm text-[var(--color-muted-foreground)]">{message}</p>
      </div>
    </div>
  );
}

function EmptyPanel({ icon: Icon, title, body }: { icon: typeof Boxes; title: string; body: string }) {
  return (
    <div className="rounded-xl border border-dashed bg-card px-5 py-10 text-center">
      <Icon className="mx-auto size-6 text-[var(--color-muted-foreground)]" aria-hidden />
      <h2 className="mt-3 font-display text-base font-semibold">{title}</h2>
      <p className="mx-auto mt-1 max-w-xl text-sm leading-relaxed text-[var(--color-muted-foreground)]">{body}</p>
    </div>
  );
}

function SectionTitle({ id, children }: { id?: string; children: React.ReactNode }) {
  return <h2 id={id} className="font-display text-base font-semibold tracking-tight">{children}</h2>;
}

function SnapshotPanels({ snapshot }: { snapshot: SandboxMonitoringSnapshot }) {
  const { t } = useTranslation("system");
  return (
    <div className="space-y-4">
      {!snapshot.configured && (
        <EmptyPanel icon={Server} title={t("sandbox.unconfiguredTitle")} body={t("sandbox.unconfiguredBody")} />
      )}
      <section aria-labelledby="sandbox-deployment-title" className="space-y-3 rounded-xl border bg-card p-5">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <SectionTitle id="sandbox-deployment-title">{t("sandbox.deployment")}</SectionTitle>
          <div className="flex items-center gap-2">
            <EntityStatusBadge tone={snapshot.configured ? "success" : "warning"} withDot>
              {snapshot.configured ? t("sandbox.configuredYes") : t("sandbox.configuredNo")}
            </EntityStatusBadge>
            <EntityStatusBadge tone={snapshot.stale ? "warning" : "success"} withDot>
              {snapshot.stale ? t("sandbox.stale") : t("sandbox.fresh")}
            </EntityStatusBadge>
          </div>
        </div>
        <dl className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
          <Detail label={t("sandbox.backend")} value={snapshot.backend ?? EMPTY_VALUE} />
          <Detail label={t("sandbox.domain")} value={snapshot.domain ?? EMPTY_VALUE} />
          <Detail label={t("sandbox.apiUrl")} value={snapshot.apiUrl ?? EMPTY_VALUE} />
          <Detail label={t("sandbox.template")} value={snapshot.template ?? EMPTY_VALUE} />
          <Detail label={t("sandbox.controlPlane")} value={stateLabel(t, snapshot.controlPlaneState)} tone={stateTone(snapshot.controlPlaneState)} />
          <Detail label={t("sandbox.inventory")} value={stateLabel(t, snapshot.inventorySupport)} tone={stateTone(snapshot.inventorySupport)} />
          <Detail label={t("sandbox.observedAt")} value={snapshot.observedAtUtc ? formatTimestamp(snapshot.observedAtUtc) : t("sandbox.neverObserved")} />
        </dl>
      </section>

      {snapshot.partialErrors.length > 0 && (
        <section role="alert" className="space-y-2 rounded-xl border border-[oklch(from_var(--color-warning)_l_c_h_/_0.35)] bg-[oklch(from_var(--color-warning)_l_c_h_/_0.06)] p-4">
          <div className="flex items-center gap-2">
            <AlertTriangle className="size-4 text-[var(--color-warning)]" aria-hidden />
            <SectionTitle>{t("sandbox.partialFailures")}</SectionTitle>
          </div>
          <p className="text-sm text-[var(--color-muted-foreground)]">{t("sandbox.partialFailuresBody")}</p>
          <ul className="list-inside list-disc space-y-1 font-mono text-xs">
            {snapshot.partialErrors.map((error, index) => <li key={`${error}-${index}`} className="break-words">{error}</li>)}
          </ul>
        </section>
      )}

      <div className="grid gap-4 xl:grid-cols-2">
        <section aria-labelledby="sandbox-quota-title" className="space-y-3 rounded-xl border bg-card p-5">
          <SectionTitle id="sandbox-quota-title">{t("sandbox.quota")}</SectionTitle>
          <dl className="grid grid-cols-2 gap-3">
            <Detail label={t("sandbox.maxConcurrent")} value={formatNullable(snapshot.quota.maxConcurrentInstances, t("sandbox.quotaUnknown"))} />
            <Detail label={t("sandbox.inUse")} value={formatNullable(snapshot.quota.inUse, t("sandbox.quotaUnknown"))} />
            <Detail label={t("sandbox.maxPaused")} value={formatNullable(snapshot.quota.maxPausedInstances, t("sandbox.quotaUnknown"))} />
            <Detail label={t("sandbox.pausedInUse")} value={formatNullable(snapshot.quota.pausedInUse, t("sandbox.quotaUnknown"))} />
          </dl>
        </section>
        <section aria-labelledby="sandbox-counts-title" className="space-y-3 rounded-xl border bg-card p-5">
          <SectionTitle id="sandbox-counts-title">{t("sandbox.inventoryCounts")}</SectionTitle>
          <dl className="grid grid-cols-2 gap-3 sm:grid-cols-4 xl:grid-cols-2">
            <Detail label={t("sandbox.count.total")} value={formatNumber(snapshot.counts.total)} />
            <Detail label={t("sandbox.count.running")} value={formatNumber(snapshot.counts.running)} />
            <Detail label={t("sandbox.count.paused")} value={formatNumber(snapshot.counts.paused)} />
            <Detail label={t("sandbox.count.failed")} value={formatNumber(snapshot.counts.failed)} tone={snapshot.counts.failed > 0 ? "danger" : undefined} />
            <Detail label={t("sandbox.count.vendorOnly")} value={formatNumber(snapshot.counts.vendorOnly)} />
            <Detail label={t("sandbox.count.leaseOnly")} value={formatNumber(snapshot.counts.leaseOnly)} />
            <Detail label={t("sandbox.count.unknown")} value={formatNumber(snapshot.counts.unknown)} />
          </dl>
        </section>
      </div>

      <section aria-labelledby="sandbox-jobs-title" className="space-y-3 rounded-xl border bg-card p-5">
        <SectionTitle id="sandbox-jobs-title">{t("sandbox.jobs")}</SectionTitle>
        {snapshot.jobs.length === 0 ? (
          <p className="text-sm text-[var(--color-muted-foreground)]">{t("sandbox.jobsEmpty")}</p>
        ) : (
          <div className="space-y-3">
            {snapshot.jobs.map((job) => <JobPanel key={job.name} job={job} />)}
          </div>
        )}
      </section>
    </div>
  );
}

function formatNullable(value: number | null, fallback: string): string {
  return value === null ? fallback : formatNumber(value);
}

function Detail({ label, value, tone }: { label: string; value: string; tone?: EntityStatusTone }) {
  return (
    <div className="min-w-0 rounded-lg bg-[var(--color-muted)]/40 p-3">
      <dt className="text-[11px] font-medium uppercase tracking-wide text-[var(--color-muted-foreground)]">{label}</dt>
      <dd className="mt-1 break-words text-sm font-medium">
        {tone ? <EntityStatusBadge tone={tone} withDot>{value}</EntityStatusBadge> : value}
      </dd>
    </div>
  );
}

function JobPanel({ job }: { job: SandboxJobStatus }) {
  const { t } = useTranslation("system");
  const failed = job.state.toLowerCase() === "failed";
  return (
    <article className="rounded-lg border p-4">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h3 className="font-mono text-sm font-semibold">{job.name}</h3>
        <div className="flex items-center gap-2">
          {failed && <AlertTriangle className="size-4 text-[var(--color-destructive)]" aria-hidden />}
          <EntityStatusBadge tone={failed ? "danger" : stateTone(job.state)} withDot>
            {stateLabel(t, job.state)}
          </EntityStatusBadge>
        </div>
      </div>
      <dl className="mt-3 grid gap-3 sm:grid-cols-3">
        <Detail label={t("sandbox.lastStarted")} value={formatTimestamp(job.lastStartedAtUtc)} />
        <Detail label={t("sandbox.lastSucceeded")} value={formatTimestamp(job.lastSucceededAtUtc)} />
        <Detail label={t("sandbox.lastFailed")} value={formatTimestamp(job.lastFailedAtUtc)} />
      </dl>
      <div className="mt-3 text-xs">
        <span className="font-medium text-[var(--color-muted-foreground)]">{t("sandbox.lastError")}: </span>
        <span className="break-words">{job.lastError || t("sandbox.noError")}</span>
      </div>
    </article>
  );
}

const TABLE_COLS = "grid-cols-[minmax(150px,1.4fr)_minmax(100px,0.8fr)_minmax(120px,1fr)_100px_100px_110px_130px_130px_130px_120px_90px_100px]";

function InstanceTable({ items }: { items: SandboxInstance[] }) {
  const { t } = useTranslation("system");
  return (
    <>
      <div className="space-y-3 md:hidden">
        {items.map((item) => <InstanceCard key={`${item.instanceId}-${item.leaseId ?? "vendor"}`} item={item} />)}
      </div>
      <div className="hidden overflow-x-auto rounded-xl border bg-card md:block">
        <div className="min-w-[1500px]">
          <EntityListHeader className={TABLE_COLS}>
            <span>{t("sandbox.col.instance")}</span>
            <span>{t("sandbox.col.tenant")}</span>
            <span>{t("sandbox.col.backend")}</span>
            <span>{t("sandbox.col.provider")}</span>
            <span>{t("sandbox.col.lease")}</span>
            <span>{t("sandbox.col.reconciliation")}</span>
            <span>{t("sandbox.col.created")}</span>
            <span>{t("sandbox.col.expires")}</span>
            <span>{t("sandbox.col.activity")}</span>
            <span>{t("sandbox.col.usage")}</span>
            <span>{t("sandbox.col.p95")}</span>
            <span>{t("sandbox.col.artifacts")}</span>
          </EntityListHeader>
          {items.map((item, index) => (
            <EntityListRow key={`${item.instanceId}-${item.leaseId ?? "vendor"}`} className={cn(TABLE_COLS, "sandbox-instance-row")} isLast={index === items.length - 1}>
              <InstanceIdentity item={item} />
              <code className="truncate text-xs">{item.tenantId ?? EMPTY_VALUE}</code>
              <BackendCell item={item} />
              <StatusCell value={item.providerStatus} />
              <StatusCell value={item.leaseStatus} />
              <StatusCell value={item.reconciliationStatus} />
              <TimeCell value={item.createdAtUtc} />
              <TimeCell value={item.expiresAtUtc} />
              <TimeCell value={item.lastActivityAtUtc} />
              <UsageCell item={item} />
              <span className="text-xs tabular-nums">{t("sandbox.milliseconds", { value: item.p95DurationMs })}</span>
              <span className="text-xs tabular-nums">{formatBytes(item.artifactBytes)}</span>
            </EntityListRow>
          ))}
        </div>
      </div>
    </>
  );
}

function InstanceIdentity({ item }: { item: SandboxInstance }) {
  const { t } = useTranslation("system");
  return (
    <div className="min-w-0">
      <code className="block truncate text-xs font-semibold" title={item.instanceId}>{item.instanceId}</code>
      {item.conversationId && <span className="block truncate text-[10px] text-[var(--color-muted-foreground)]" title={`${t("sandbox.conversation")}: ${item.conversationId}`}>{t("sandbox.conversation")}: {item.conversationId}</span>}
      {item.leaseId && <span className="block truncate text-[10px] text-[var(--color-muted-foreground)]" title={`${t("sandbox.leaseId")}: ${item.leaseId}`}>{t("sandbox.leaseId")}: {item.leaseId}</span>}
    </div>
  );
}

function BackendCell({ item }: { item: SandboxInstance }) {
  return (
    <div className="min-w-0">
      <span className="block truncate text-xs font-medium">{item.backend}</span>
      <span className="block truncate text-[10px] text-[var(--color-muted-foreground)]">{item.template ?? EMPTY_VALUE}</span>
    </div>
  );
}

function StatusCell({ value }: { value: string }) {
  const { t } = useTranslation("system");
  return <EntityStatusBadge tone={stateTone(value)} withDot>{stateLabel(t, value)}</EntityStatusBadge>;
}

function TimeCell({ value }: { value: string | null }) {
  return <time className="text-[11px] tabular-nums text-[var(--color-muted-foreground)]" dateTime={value ?? undefined}>{formatTimestamp(value)}</time>;
}

function UsageCell({ item }: { item: SandboxInstance }) {
  return (
    <div className="text-xs tabular-nums">
      <span>{formatNumber(item.invocationCount)}</span>
      <span className="text-[var(--color-muted-foreground)]"> ({formatNumber(item.succeededCount)} / {formatNumber(item.failedCount)})</span>
    </div>
  );
}

function InstanceCard({ item }: { item: SandboxInstance }) {
  const { t } = useTranslation("system");
  return (
    <article className="space-y-4 rounded-xl border bg-card p-4">
      <div className="flex items-start justify-between gap-3">
        <InstanceIdentity item={item} />
        <StatusCell value={item.providerStatus} />
      </div>
      <div className="grid grid-cols-2 gap-3">
        <CardDetail label={t("sandbox.col.tenant")} value={item.tenantId ?? EMPTY_VALUE} />
        <CardDetail label={t("sandbox.col.backend")} value={[item.backend, item.template].filter(Boolean).join(" / ")} />
        <CardDetail label={t("sandbox.col.lease")} value={stateLabel(t, item.leaseStatus)} />
        <CardDetail label={t("sandbox.col.reconciliation")} value={stateLabel(t, item.reconciliationStatus)} />
        <CardDetail label={t("sandbox.col.created")} value={formatTimestamp(item.createdAtUtc)} />
        <CardDetail label={t("sandbox.col.expires")} value={formatTimestamp(item.expiresAtUtc)} />
        <CardDetail label={t("sandbox.col.activity")} value={formatTimestamp(item.lastActivityAtUtc)} />
        <CardDetail label={t("sandbox.col.p95")} value={t("sandbox.milliseconds", { value: item.p95DurationMs })} />
        <CardDetail label={t("sandbox.col.usage")} value={`${formatNumber(item.invocationCount)} (${formatNumber(item.succeededCount)} / ${formatNumber(item.failedCount)})`} />
        <CardDetail label={t("sandbox.col.artifacts")} value={formatBytes(item.artifactBytes)} />
      </div>
    </article>
  );
}

function CardDetail({ label, value }: { label: string; value: string }) {
  return (
    <div className="min-w-0">
      <dt className="text-[10px] font-medium uppercase tracking-wide text-[var(--color-muted-foreground)]">{label}</dt>
      <dd className="mt-1 break-words text-xs font-medium">{value}</dd>
    </div>
  );
}
