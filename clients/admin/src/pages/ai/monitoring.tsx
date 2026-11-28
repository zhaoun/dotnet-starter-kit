import { useState, type FormEvent } from "react";
import { useTranslation } from "react-i18next";
import type { ParseKeys, TFunction } from "i18next";
import { keepPreviousData, useQuery } from "@tanstack/react-query";
import { Bot, Boxes, RefreshCw } from "lucide-react";
import {
  getAiSandboxMonitoring,
  getPlatformUsage,
  getProviderBalance,
  listAiSandboxInstances,
  type AiSandboxInstanceDto,
} from "@/api/ai-monitoring";
import { describeError } from "@/lib/api-client";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Badge, type BadgeProps } from "@/components/ui/badge";
import { EmptyState } from "@/components/empty-state";
import {
  EntityPageHeader,
  ErrorBand,
  FilterBar,
  LoadingRow,
  Pagination,
  SettingsSection,
  Stat,
  StatStrip,
} from "@/components/list";
import { cn } from "@/lib/cn";
import { formatDateTime, formatNumber } from "@/lib/format";

const REFRESH_INTERVAL_MS = 60_000;
const DEFAULT_PROVIDER = "deepseek";

const fmt = (n: number) => n.toLocaleString();
const INSTANCE_PAGE_SIZE = 20;
const INSTANCE_SORT = { sortBy: "CreatedAtUtc", sortDir: "desc" } as const;

const STATUS_KEYS = {
  active: "sandbox.status.active",
  running: "sandbox.status.running",
  starting: "sandbox.status.starting",
  stopping: "sandbox.status.stopping",
  resizing: "sandbox.status.resizing",
  stopped: "sandbox.status.stopped",
  paused: "sandbox.status.paused",
  suspended: "sandbox.status.suspended",
  expired: "sandbox.status.expired",
  released: "sandbox.status.released",
  failed: "sandbox.status.failed",
  healthy: "sandbox.status.healthy",
  stale: "sandbox.status.stale",
  neverrun: "sandbox.status.neverRun",
  unknown: "sandbox.status.unknown",
  unconfigured: "sandbox.status.unconfigured",
  vendoronly: "sandbox.status.vendorOnly",
  leaseonly: "sandbox.status.leaseOnly",
  matched: "sandbox.status.matched",
  ready: "sandbox.status.ready",
  reachable: "sandbox.status.reachable",
  unreachable: "sandbox.status.unreachable",
  degraded: "sandbox.status.degraded",
  supported: "sandbox.status.supported",
  absent: "sandbox.status.absent",
  unsupported: "sandbox.status.unsupported",
  partial: "sandbox.status.partial",
} as const satisfies Record<string, ParseKeys<"ai">>;

function statusLabel(t: TFunction<"ai">, status: string): string {
  const key = STATUS_KEYS[status.toLowerCase() as keyof typeof STATUS_KEYS];
  return key ? t(key) : t("sandbox.status.other", { status });
}

function statusTone(status: string): BadgeProps["variant"] {
  switch (status.toLowerCase()) {
    case "active":
    case "running":
    case "healthy":
    case "matched":
    case "ready":
    case "reachable":
    case "supported":
      return "success";
    case "failed":
      return "danger";
    case "starting":
    case "stopping":
    case "resizing":
    case "paused":
    case "suspended":
    case "expired":
    case "released":
    case "stale":
    case "neverrun":
    case "unknown":
    case "unconfigured":
    case "vendoronly":
    case "leaseonly":
    case "degraded":
    case "unreachable":
    case "absent":
    case "unsupported":
    case "partial":
      return "warning";
    default:
      return "muted";
  }
}

function formatBytes(bytes: number): string {
  if (bytes < 1024) return `${formatNumber(bytes)} B`;
  if (bytes < 1024 * 1024) return `${formatNumber(bytes / 1024)} KB`;
  if (bytes < 1024 * 1024 * 1024) return `${formatNumber(bytes / (1024 * 1024))} MB`;
  return `${formatNumber(bytes / (1024 * 1024 * 1024))} GB`;
}

function useSandboxMonitoring() {
  const [pageNumber, setPageNumber] = useState(1);
  const [filters, setFilters] = useState({ status: "", tenantId: "" });
  const [statusInput, setStatusInput] = useState("");
  const [tenantInput, setTenantInput] = useState("");

  const summary = useQuery({
    queryKey: ["ai", "sandbox", "monitoring"],
    queryFn: getAiSandboxMonitoring,
    refetchInterval: REFRESH_INTERVAL_MS,
    refetchOnWindowFocus: false,
    retry: 1,
  });
  const instances = useQuery({
    queryKey: ["ai", "sandbox", "instances", { pageNumber, ...filters, ...INSTANCE_SORT }],
    queryFn: () =>
      listAiSandboxInstances({
        pageNumber,
        pageSize: INSTANCE_PAGE_SIZE,
        status: filters.status,
        tenantId: filters.tenantId,
        ...INSTANCE_SORT,
      }),
    placeholderData: keepPreviousData,
    refetchInterval: REFRESH_INTERVAL_MS,
    refetchOnWindowFocus: false,
    retry: 1,
  });

  const applyFilters = (event: FormEvent) => {
    event.preventDefault();
    setPageNumber(1);
    setFilters({ status: statusInput.trim(), tenantId: tenantInput.trim() });
  };
  const clearFilters = () => {
    setStatusInput("");
    setTenantInput("");
    setPageNumber(1);
    setFilters({ status: "", tenantId: "" });
  };

  return {
    summary,
    instances,
    pageNumber,
    filters,
    statusInput,
    tenantInput,
    setStatusInput,
    setTenantInput,
    setPageNumber,
    applyFilters,
    clearFilters,
  };
}

export function AiMonitoringPage() {
  const { t } = useTranslation("ai");
  const [providerInput, setProviderInput] = useState(DEFAULT_PROVIDER);
  const [providerId, setProviderId] = useState(DEFAULT_PROVIDER);
  const sandbox = useSandboxMonitoring();

  const balance = useQuery({
    queryKey: ["ai", "balance", providerId],
    queryFn: () => getProviderBalance(providerId),
    enabled: providerId.trim().length > 0,
    refetchInterval: REFRESH_INTERVAL_MS,
    refetchOnWindowFocus: false,
    retry: 1,
  });

  const usage = useQuery({
    queryKey: ["ai", "usage"],
    queryFn: getPlatformUsage,
    refetchInterval: REFRESH_INTERVAL_MS,
    refetchOnWindowFocus: false,
    retry: 1,
  });

  const isFetching = balance.isFetching || usage.isFetching || sandbox.summary.isFetching || sandbox.instances.isFetching;
  const refetchAll = () => {
    void balance.refetch();
    void usage.refetch();
    void sandbox.summary.refetch();
    void sandbox.instances.refetch();
  };
  const applyProvider = () => setProviderId(providerInput.trim() || DEFAULT_PROVIDER);

  const b = balance.data;
  const u = usage.data;

  return (
    <div className="space-y-8">
      <EntityPageHeader
        icon={Bot}
        title={t("title")}
        description={t("description", { seconds: REFRESH_INTERVAL_MS / 1000 })}
      >
        <Button variant="outline" size="sm" disabled={isFetching} onClick={refetchAll} className="flex-1 sm:flex-none">
          <RefreshCw className={cn("mr-1.5 h-3.5 w-3.5", isFetching && "animate-spin")} />
          {t("refresh")}
        </Button>
      </EntityPageHeader>

      <SandboxOperations monitoring={sandbox} />

      <SettingsSection title={t("provider.section")} description={t("provider.sectionDescription")}>
        <div className="mb-4 flex flex-col gap-2 sm:flex-row sm:items-center">
          <label className="meta text-[var(--color-muted-foreground)]" htmlFor="ai-provider-id">
            {t("provider.idLabel")}
          </label>
          <Input
            id="ai-provider-id"
            value={providerInput}
            onChange={(e) => setProviderInput(e.target.value)}
            onKeyDown={(e) => {
              if (e.key === "Enter") applyProvider();
            }}
            onBlur={applyProvider}
            placeholder={t("provider.placeholder")}
            className="sm:max-w-xs"
          />
          <Button variant="outline" size="sm" onClick={applyProvider}>
            {t("provider.query")}
          </Button>
        </div>

        {balance.isError ? (
          <ErrorBand kind="balance" message={describeError(balance.error)} />
        ) : balance.isLoading ? (
          <div className="py-6 text-sm text-[var(--color-muted-foreground)]">{t("provider.loading")}</div>
        ) : b ? (
          <>
            <StatStrip cols={4}>
              <Stat
                label={t("provider.available")}
                value={
                  <Badge variant={b.isAvailable ? "success" : "danger"}>
                    {b.isAvailable ? t("provider.availableYes") : t("provider.availableNo")}
                  </Badge>
                }
                tone={b.isAvailable ? "success" : "danger"}
              />
              <Stat label={t("provider.total")} value={`${b.currency} ${b.totalBalance}`} tone="signal" />
              <Stat label={t("provider.granted")} value={`${b.currency} ${b.grantedBalance}`} />
              <Stat label={t("provider.toppedUp")} value={`${b.currency} ${b.toppedUpBalance}`} />
            </StatStrip>
            <div className="mt-2 text-[12px] text-[var(--color-muted-foreground)]">
              {t("provider.retrievedAt", { time: new Date(b.retrievedAtUtc).toLocaleString() })}
            </div>
          </>
        ) : (
          <div className="py-6 text-sm text-[var(--color-muted-foreground)]">{t("provider.empty")}</div>
        )}
      </SettingsSection>

      <SettingsSection title={t("usage.section")} description={t("usage.sectionDescription")}>
        {usage.isError ? (
          <ErrorBand kind="usage" message={describeError(usage.error)} />
        ) : usage.isLoading ? (
          <div className="py-6 text-sm text-[var(--color-muted-foreground)]">{t("usage.loading")}</div>
        ) : u ? (
          <div className="space-y-6">
            <StatStrip cols={3}>
              <Stat label={t("usage.input")} value={fmt(u.totalInputTokens)} />
              <Stat label={t("usage.output")} value={fmt(u.totalOutputTokens)} />
              <Stat label={t("usage.cached")} value={fmt(u.totalCachedReadTokens)} />
            </StatStrip>

            <div>
              <div className="meta mb-2 text-[var(--color-muted-foreground)]">{t("usage.byModel")}</div>
              {u.byModel.length === 0 ? (
                <EmptyRow text={t("usage.empty")} />
              ) : (
                <UsageTable
                  head={t("usage.model")}
                  rows={u.byModel.map((m) => ({
                    key: m.model,
                    input: m.inputTokens,
                    output: m.outputTokens,
                    cached: m.cachedReadTokens,
                    calls: m.callCount,
                  }))}
                />
              )}
            </div>

            <div>
              <div className="meta mb-2 text-[var(--color-muted-foreground)]">{t("usage.byDay")}</div>
              {u.byDay.length === 0 ? (
                <EmptyRow text={t("usage.empty")} />
              ) : (
                <UsageTable
                  head={t("usage.date")}
                  rows={u.byDay.map((d) => ({
                    key: d.date.slice(0, 10),
                    input: d.inputTokens,
                    output: d.outputTokens,
                    cached: d.cachedReadTokens,
                    calls: d.callCount,
                  }))}
                />
              )}
            </div>
          </div>
        ) : null}
      </SettingsSection>
    </div>
  );
}

function SandboxOperations({ monitoring }: { monitoring: ReturnType<typeof useSandboxMonitoring> }) {
  const { t } = useTranslation("ai");
  const { summary } = monitoring;
  const data = summary.data;

  return (
    <div className="space-y-4">
      <SettingsSection
        icon={Boxes}
        title={t("sandbox.section")}
        description={t("sandbox.sectionDescription", { seconds: REFRESH_INTERVAL_MS / 1000 })}
      >
        {summary.isError ? (
          <ErrorBand kind={t("sandbox.section")} message={describeError(summary.error)} />
        ) : summary.isLoading ? (
          <LoadingRow label={t("sandbox.loading")} />
        ) : data ? (
          <div className="space-y-6">
            {!data.configured && (
              <div role="status" className="rounded-md border border-[var(--color-warning)]/40 bg-[var(--color-warning)]/10 px-3.5 py-2.5 text-sm text-[var(--color-warning)]">
                {t("sandbox.unconfigured")}
              </div>
            )}
            {data.stale && (
              <div role="status" className="rounded-md border border-[var(--color-warning)]/40 bg-[var(--color-warning)]/10 px-3.5 py-2.5 text-sm text-[var(--color-warning)]">
                {t("sandbox.stale")}
              </div>
            )}
            {data.partialErrors.length > 0 && (
              <div role="alert" className="rounded-md border border-[var(--color-destructive)]/40 bg-[var(--color-destructive)]/10 px-3.5 py-2.5 text-sm text-[var(--color-destructive)]">
                <p className="font-medium">{t("sandbox.partialFailures")}</p>
                <ul className="mt-1.5 list-inside list-disc space-y-0.5 font-mono text-xs">
                  {data.partialErrors.map((error, index) => <li key={`${error}-${index}`}>{error}</li>)}
                </ul>
              </div>
            )}

            <div className="grid gap-5 lg:grid-cols-[1fr_1fr]">
              <div>
                <h3 className="meta mb-2 text-[var(--color-muted-foreground)]">{t("sandbox.configuration")}</h3>
                <dl className="grid grid-cols-1 gap-x-4 gap-y-2 text-[13px] sm:grid-cols-2">
                  <Definition label={t("sandbox.backend")} value={data.backend} />
                  <Definition label={t("sandbox.domain")} value={data.domain} />
                  <Definition label={t("sandbox.apiUrl")} value={data.apiUrl} mono />
                  <Definition label={t("sandbox.template")} value={data.template} mono />
                </dl>
              </div>
              <div className="grid grid-cols-1 gap-2 sm:grid-cols-3">
                <StatusStat label={t("sandbox.configured")} status={data.configured ? "Ready" : "Unconfigured"} />
                <StatusStat label={t("sandbox.controlPlane")} status={data.controlPlaneState} />
                <StatusStat label={t("sandbox.inventory")} status={data.inventorySupport} />
              </div>
            </div>

            <div>
              <h3 className="meta mb-2 text-[var(--color-muted-foreground)]">{t("sandbox.quota")}</h3>
              <StatStrip cols={4}>
                <Stat label={t("sandbox.maxConcurrent")} value={quotaValue(t, data.quota.maxConcurrentInstances)} />
                <Stat label={t("sandbox.maxPaused")} value={quotaValue(t, data.quota.maxPausedInstances)} />
                <Stat label={t("sandbox.inUse")} value={quotaValue(t, data.quota.inUse)} />
                <Stat label={t("sandbox.pausedInUse")} value={quotaValue(t, data.quota.pausedInUse)} />
              </StatStrip>
            </div>

            <div>
              <h3 className="meta mb-2 text-[var(--color-muted-foreground)]">{t("sandbox.counts")}</h3>
              <StatStrip cols={4}>
                <Stat label={t("sandbox.total")} value={formatNumber(data.counts.total)} tone="signal" />
                <Stat label={t("sandbox.running")} value={formatNumber(data.counts.running)} tone="success" />
                <Stat label={t("sandbox.paused")} value={formatNumber(data.counts.paused)} />
                <Stat label={t("sandbox.failed")} value={formatNumber(data.counts.failed)} tone={data.counts.failed > 0 ? "danger" : "default"} />
              </StatStrip>
              <StatStrip cols={3} className="mt-3">
                <Stat label={t("sandbox.vendorOnly")} value={formatNumber(data.counts.vendorOnly)} tone={data.counts.vendorOnly > 0 ? "warning" : "default"} />
                <Stat label={t("sandbox.leaseOnly")} value={formatNumber(data.counts.leaseOnly)} tone={data.counts.leaseOnly > 0 ? "warning" : "default"} />
                <Stat label={t("sandbox.unknown")} value={formatNumber(data.counts.unknown)} tone={data.counts.unknown > 0 ? "warning" : "default"} />
              </StatStrip>
            </div>

            <div>
              <h3 className="meta mb-2 text-[var(--color-muted-foreground)]">{t("sandbox.jobs")}</h3>
              {data.jobs.length === 0 ? (
                <EmptyRow text={t("sandbox.noJobs")} />
              ) : (
                <div className="overflow-x-auto rounded-lg border border-[var(--color-border)]">
                  <table className="w-full min-w-[850px] text-[13px]">
                    <thead>
                      <tr className="border-b border-[var(--color-border)] text-left text-[var(--color-muted-foreground)]">
                        <th className="px-3 py-2 font-medium">{t("sandbox.jobName")}</th>
                        <th className="px-3 py-2 font-medium">{t("sandbox.jobState")}</th>
                        <th className="px-3 py-2 font-medium">{t("sandbox.lastStarted")}</th>
                        <th className="px-3 py-2 font-medium">{t("sandbox.lastSucceeded")}</th>
                        <th className="px-3 py-2 font-medium">{t("sandbox.lastFailed")}</th>
                        <th className="px-3 py-2 font-medium">{t("sandbox.lastError")}</th>
                      </tr>
                    </thead>
                    <tbody>
                      {data.jobs.map((job) => (
                        <tr key={job.name} className="border-b border-[var(--color-border)] last:border-0">
                          <td className="px-3 py-2 font-mono">{job.name}</td>
                          <td className="px-3 py-2"><StatusBadge status={job.state} /></td>
                          <td className="px-3 py-2">{heartbeatTime(t, job.lastStartedAtUtc)}</td>
                          <td className="px-3 py-2">{heartbeatTime(t, job.lastSucceededAtUtc)}</td>
                          <td className="px-3 py-2">{heartbeatTime(t, job.lastFailedAtUtc)}</td>
                          <td className="max-w-xs break-words px-3 py-2 text-xs text-[var(--color-muted-foreground)]">{job.lastError || t("sandbox.noError")}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
            </div>

            <p className="text-[12px] text-[var(--color-muted-foreground)]">
              {data.observedAtUtc
                ? t("sandbox.observedAt", { time: formatDateTime(data.observedAtUtc) })
                : t("sandbox.notObserved")}
            </p>
          </div>
        ) : null}
      </SettingsSection>

      <SandboxInstances monitoring={monitoring} />
    </div>
  );
}

function Definition({ label, value, mono = false }: { label: string; value: string | null; mono?: boolean }) {
  const { t } = useTranslation("ai");
  return (
    <div className="min-w-0">
      <dt className="text-[11px] text-[var(--color-muted-foreground)]">{label}</dt>
      <dd className={cn("mt-0.5 break-all text-[var(--color-foreground)]", mono && "font-mono text-xs")}>
        {value || t("sandbox.notAvailable")}
      </dd>
    </div>
  );
}

function quotaValue(t: TFunction<"ai">, value: number | null): string {
  return value === null ? t("sandbox.quotaUnknown") : formatNumber(value);
}

function StatusStat({ label, status }: { label: string; status: string }) {
  return (
    <div className="card-shell flex min-h-[96px] flex-col justify-between rounded-xl px-4 py-4">
      <div className="meta text-[var(--color-muted-foreground)]">{label}</div>
      <div className="mt-3"><StatusBadge status={status} /></div>
    </div>
  );
}

function StatusBadge({ status }: { status: string }) {
  const { t } = useTranslation("ai");
  return <Badge variant={statusTone(status)}>{statusLabel(t, status)}</Badge>;
}

function heartbeatTime(t: TFunction<"ai">, iso: string | null): string {
  return iso ? formatDateTime(iso) : t("sandbox.instances.never");
}

function SandboxInstances({ monitoring }: { monitoring: ReturnType<typeof useSandboxMonitoring> }) {
  const { t } = useTranslation("ai");
  const { instances } = monitoring;
  const data = instances.data;
  const items = data?.items ?? [];
  const hasFilters = Boolean(monitoring.filters.status || monitoring.filters.tenantId);

  return (
    <SettingsSection
      icon={Boxes}
      title={t("sandbox.instances.section")}
      description={t("sandbox.instances.description")}
      footer={
        <Button variant="outline" size="sm" disabled={instances.isFetching} onClick={() => void instances.refetch()}>
          <RefreshCw className={cn("mr-1.5 h-3.5 w-3.5", instances.isFetching && "animate-spin")} />
          {t("sandbox.instances.refresh")}
        </Button>
      }
    >
      <form onSubmit={monitoring.applyFilters}>
        <FilterBar
          trailing={
            hasFilters ? (
              <Button type="button" variant="ghost" size="sm" onClick={monitoring.clearFilters}>
                {t("sandbox.instances.clear")}
              </Button>
            ) : undefined
          }
        >
          <div className="min-w-[14rem] flex-1">
            <label className="mb-1 block text-xs text-[var(--color-muted-foreground)]" htmlFor="sandbox-status">
              {t("sandbox.instances.filterStatus")}
            </label>
            <Input
              id="sandbox-status"
              value={monitoring.statusInput}
              onChange={(event) => monitoring.setStatusInput(event.target.value)}
              placeholder={t("sandbox.instances.statusPlaceholder")}
              className="h-9 font-mono text-xs"
            />
          </div>
          <div className="min-w-[14rem] flex-1">
            <label className="mb-1 block text-xs text-[var(--color-muted-foreground)]" htmlFor="sandbox-tenant">
              {t("sandbox.instances.filterTenant")}
            </label>
            <Input
              id="sandbox-tenant"
              value={monitoring.tenantInput}
              onChange={(event) => monitoring.setTenantInput(event.target.value)}
              placeholder={t("sandbox.instances.tenantPlaceholder")}
              className="h-9 font-mono text-xs"
            />
          </div>
          <Button type="submit" variant="outline" size="sm" className="mt-5">
            {t("sandbox.instances.apply")}
          </Button>
        </FilterBar>
      </form>

      <div className="mt-4">
        {instances.isError ? (
          <ErrorBand kind={t("sandbox.instances.section")} message={describeError(instances.error)} />
        ) : instances.isLoading ? (
          <LoadingRow label={t("sandbox.instances.loading")} />
        ) : items.length === 0 ? (
          <EmptyState
            icon={Boxes}
            title={t("sandbox.instances.emptyTitle")}
            description={t("sandbox.instances.empty")}
          />
        ) : (
          <div className="overflow-x-auto rounded-lg border border-[var(--color-border)]">
            <table className="w-full min-w-[1500px] text-[13px]">
              <thead>
                <tr className="border-b border-[var(--color-border)] text-left text-[var(--color-muted-foreground)]">
                  <th className="px-3 py-2 font-medium">{t("sandbox.instances.instance")}</th>
                  <th className="px-3 py-2 font-medium">{t("sandbox.instances.tenant")}</th>
                  <th className="px-3 py-2 font-medium">{t("sandbox.instances.statuses")}</th>
                  <th className="px-3 py-2 font-medium">{t("sandbox.instances.created")}</th>
                  <th className="px-3 py-2 font-medium">{t("sandbox.instances.expires")}</th>
                  <th className="px-3 py-2 font-medium">{t("sandbox.instances.lastActivity")}</th>
                  <th className="px-3 py-2 text-right font-medium">{t("sandbox.instances.invocations")}</th>
                  <th className="px-3 py-2 text-right font-medium">{t("sandbox.instances.succeeded")}</th>
                  <th className="px-3 py-2 text-right font-medium">{t("sandbox.instances.attemptsFailed")}</th>
                  <th className="px-3 py-2 text-right font-medium">{t("sandbox.instances.p95")}</th>
                  <th className="px-3 py-2 text-right font-medium">{t("sandbox.instances.artifacts")}</th>
                </tr>
              </thead>
              <tbody>
                {items.map((instance) => <SandboxInstanceRow key={instance.instanceId} instance={instance} />)}
              </tbody>
            </table>
          </div>
        )}
      </div>

      {data && !instances.isError && (
        <Pagination
          page={data.pageNumber}
          totalPages={data.totalPages}
          totalCount={data.totalCount}
          shown={items.length}
          fetching={instances.isFetching}
          hasPrev={data.hasPrevious}
          hasNext={data.hasNext}
          onPrev={() => monitoring.setPageNumber(Math.max(1, monitoring.pageNumber - 1))}
          onNext={() => monitoring.setPageNumber(monitoring.pageNumber + 1)}
          noun={t("sandbox.instances.section")}
        />
      )}
    </SettingsSection>
  );
}

function SandboxInstanceRow({ instance }: { instance: AiSandboxInstanceDto }) {
  const { t } = useTranslation("ai");
  const date = (iso: string | null) => iso ? formatDateTime(iso) : t("sandbox.instances.never");
  return (
    <tr className="border-b border-[var(--color-border)] last:border-0 align-top">
      <td className="px-3 py-3">
        <div className="break-all font-mono text-xs font-medium">{instance.instanceId}</div>
        <div className="mt-1 text-[11px] text-[var(--color-muted-foreground)]">{instance.backend}{instance.template ? ` / ${instance.template}` : ""}</div>
        <div className="mt-1 break-all font-mono text-[10px] text-[var(--color-muted-foreground)]">
          {t("sandbox.instances.conversation")}: {instance.conversationId || t("sandbox.instances.none")}
        </div>
        <div className="break-all font-mono text-[10px] text-[var(--color-muted-foreground)]">
          {t("sandbox.instances.leaseId")}: {instance.leaseId || t("sandbox.instances.none")}
        </div>
      </td>
      <td className="px-3 py-3 font-mono text-xs">{instance.tenantId || t("sandbox.instances.unassigned")}</td>
      <td className="px-3 py-3">
        <div className="space-y-1.5 text-[11px]">
          <div><span className="mr-1.5 text-[var(--color-muted-foreground)]">{t("sandbox.instances.provider")}</span><StatusBadge status={instance.providerStatus} /></div>
          <div><span className="mr-1.5 text-[var(--color-muted-foreground)]">{t("sandbox.instances.lease")}</span><StatusBadge status={instance.leaseStatus} /></div>
          <div><span className="mr-1.5 text-[var(--color-muted-foreground)]">{t("sandbox.instances.reconciliation")}</span><StatusBadge status={instance.reconciliationStatus} /></div>
        </div>
      </td>
      <td className="whitespace-nowrap px-3 py-3 text-xs">{date(instance.createdAtUtc)}</td>
      <td className="whitespace-nowrap px-3 py-3 text-xs">{date(instance.expiresAtUtc)}</td>
      <td className="whitespace-nowrap px-3 py-3 text-xs">{date(instance.lastActivityAtUtc)}</td>
      <td className="px-3 py-3 text-right font-mono tabular-nums">{formatNumber(instance.invocationCount)}</td>
      <td className="px-3 py-3 text-right font-mono tabular-nums">{formatNumber(instance.succeededCount)}</td>
      <td className="px-3 py-3 text-right font-mono tabular-nums">{formatNumber(instance.failedCount)}</td>
      <td className="whitespace-nowrap px-3 py-3 text-right font-mono tabular-nums">{t("sandbox.instances.durationMs", { value: formatNumber(instance.p95DurationMs) })}</td>
      <td className="whitespace-nowrap px-3 py-3 text-right font-mono tabular-nums">{formatBytes(instance.artifactBytes)}</td>
    </tr>
  );
}

function EmptyRow({ text }: { text: string }) {
  return <div className="py-4 text-sm text-[var(--color-muted-foreground)]">{text}</div>;
}

function UsageTable({
  head,
  rows,
}: {
  head: string;
  rows: { key: string; input: number; output: number; cached: number; calls: number }[];
}) {
  const { t } = useTranslation("ai");
  return (
    <div className="overflow-x-auto rounded-lg border border-[var(--color-border)]">
      <table className="w-full text-[13px]">
        <thead>
          <tr className="border-b border-[var(--color-border)] text-left text-[var(--color-muted-foreground)]">
            <th className="px-3 py-2 font-medium">{head}</th>
            <th className="px-3 py-2 text-right font-medium">{t("usage.input")}</th>
            <th className="px-3 py-2 text-right font-medium">{t("usage.output")}</th>
            <th className="px-3 py-2 text-right font-medium">{t("usage.cached")}</th>
            <th className="px-3 py-2 text-right font-medium">{t("usage.calls")}</th>
          </tr>
        </thead>
        <tbody className="font-mono tabular-nums">
          {rows.map((r) => (
            <tr key={r.key} className="border-b border-[var(--color-border)] last:border-0">
              <td className="px-3 py-2">{r.key}</td>
              <td className="px-3 py-2 text-right">{fmt(r.input)}</td>
              <td className="px-3 py-2 text-right">{fmt(r.output)}</td>
              <td className="px-3 py-2 text-right">{fmt(r.cached)}</td>
              <td className="px-3 py-2 text-right">{fmt(r.calls)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}