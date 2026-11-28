import { useTranslation } from "react-i18next";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { LoaderCircle, PackageOpen, Puzzle } from "lucide-react";
import { toast } from "sonner";
import {
  getExtensions,
  setExtensionEnabled,
  type ExtensionCapabilityDto,
  type ExtensionDto,
} from "@/api/extensions";
import { useAuth } from "@/auth/use-auth";
import { ApiRequestError } from "@/lib/api-client";
import { Badge } from "@/components/ui/badge";
import { Switch } from "@/components/ui/switch";
import {
  EntityEmpty,
  EntityListCard,
  EntityListLoading,
  EntityPageHeader,
  EntityStatusBadge,
  ErrorBand,
} from "@/components/list";

const MANAGE_EXTENSIONS = "Permissions.System.AiExtensions.Manage";
const QUERY_KEY = ["system", "extensions"] as const;

const LIST_LABELS = {
  triggers: "capability.triggers",
  inputs: "capability.inputs",
  outputs: "capability.outputs",
  environment: "capability.environment",
  permissions: "capability.permissions",
  tools: "capability.tools",
  scripts: "capability.scripts",
  steps: "capability.steps",
  validation: "capability.validation",
} as const;

type ListField = keyof typeof LIST_LABELS;

export function ExtensionsPage() {
  const { t } = useTranslation("extensions");
  const { user, permissionsHydrated } = useAuth();
  const queryClient = useQueryClient();
  const canManage = permissionsHydrated && (user?.permissions.includes(MANAGE_EXTENSIONS) ?? false);
  const query = useQuery({ queryKey: QUERY_KEY, queryFn: getExtensions, enabled: canManage });
  const extensions = query.data ?? [];

  const mutation = useMutation({
    mutationFn: ({ extensionId, enabled }: { extensionId: string; enabled: boolean }) =>
      setExtensionEnabled(extensionId, { enabled }),
    onSuccess: (updated, { extensionId }) => {
      queryClient.setQueryData<ExtensionDto[]>(QUERY_KEY, (current) =>
        current?.map((extension) => (extension.id === extensionId ? updated : extension)),
      );
      void queryClient.invalidateQueries({ queryKey: QUERY_KEY });
      toast.success(t(updated.enabled ? "enabledToast" : "disabledToast", { name: updated.name }));
    },
    onError: (error) => {
      toast.error(apiErrorMessage(error, t("saveError")));
    },
  });

  if (!permissionsHydrated) {
    return (
      <div role="status" aria-busy="true" aria-label={t("loading")}>
        <LoaderCircle className="size-5 animate-spin" aria-hidden />
        <span className="sr-only">{t("loading")}</span>
      </div>
    );
  }
  if (!canManage) return null;

  return (
    <div className="space-y-6">
      <EntityPageHeader icon={Puzzle} title={t("title")} description={t("description")} />

      {query.isLoading ? (
        <EntityListLoading rows={3} desktopColumns="grid-cols-1" />
      ) : query.isError ? (
        <ErrorBand message={apiErrorMessage(query.error, t("loadError"))} />
      ) : extensions.length === 0 ? (
        <EntityEmpty icon={PackageOpen} title={t("emptyTitle")} body={t("emptyDescription")} />
      ) : (
        <div className="space-y-4">
          {extensions.map((extension) => {
            const isSaving = mutation.isPending && mutation.variables?.extensionId === extension.id;
            return (
              <EntityListCard key={extension.id} className="space-y-5 p-5">
                <div className="flex flex-col gap-4 sm:flex-row sm:items-start sm:justify-between">
                  <div className="min-w-0 space-y-2">
                    <div className="flex flex-wrap items-center gap-2">
                      <h2 className="break-words text-lg font-semibold">{extension.name}</h2>
                      <EntityStatusBadge tone={extension.enabled ? "success" : "default"} withDot>
                        {t(extension.enabled ? "enabled" : "disabled")}
                      </EntityStatusBadge>
                      {extension.builtIn && <Badge variant="outline">{t("builtIn")}</Badge>}
                    </div>
                    <p className="max-w-3xl text-sm text-[var(--color-muted-foreground)]">{extension.description}</p>
                    <div className="flex flex-wrap gap-x-4 gap-y-1 text-xs text-[var(--color-muted-foreground)]">
                      <span>{t("version", { version: extension.version })}</span>
                      <span>{t("updatedAt", { date: extension.updatedAtUtc ?? t("notUpdated") })}</span>
                    </div>
                  </div>
                  <div className="flex shrink-0 items-center gap-3">
                    {isSaving && (
                      <span role="status" className="flex items-center gap-1.5 text-xs text-[var(--color-muted-foreground)]">
                        <LoaderCircle className="size-3.5 animate-spin" aria-hidden />
                        {t("saving", { name: extension.name })}
                      </span>
                    )}
                    <Switch
                      checked={extension.enabled}
                      disabled={mutation.isPending}
                      onCheckedChange={(enabled) => mutation.mutate({ extensionId: extension.id, enabled })}
                      aria-label={t("toggle", { name: extension.name })}
                    />
                  </div>
                </div>

                <dl className="grid gap-2 border-t border-[var(--color-border)] pt-4 text-xs sm:grid-cols-[auto_1fr]">
                  <dt className="font-medium text-[var(--color-muted-foreground)]">{t("extensionId")}</dt>
                  <dd className="break-all font-mono">{extension.id}</dd>
                  <dt className="font-medium text-[var(--color-muted-foreground)]">{t("fingerprint")}</dt>
                  <dd className="break-all font-mono">{extension.fingerprint}</dd>
                </dl>

                <CapabilityContracts capabilities={extension.capabilities} />
              </EntityListCard>
            );
          })}
        </div>
      )}
    </div>
  );
}

function apiErrorMessage(error: unknown, fallback: string): string {
  return error instanceof ApiRequestError
    ? error.problem?.detail ?? error.problem?.title ?? error.message
    : fallback;
}

function CapabilityContracts({ capabilities }: { capabilities: ExtensionCapabilityDto[] }) {
  const { t } = useTranslation("extensions");
  if (capabilities.length === 0) {
    return <p className="text-sm text-[var(--color-muted-foreground)]">{t("noCapabilities")}</p>;
  }

  return (
    <section className="space-y-4 border-t border-[var(--color-border)] pt-4" aria-label={t("capabilityContract")}>
      <h3 className="text-sm font-semibold">{t("capabilityContract")}</h3>
      {capabilities.map((capability) => (
        <div key={capability.id} className="space-y-3 rounded-lg bg-[var(--color-muted)]/40 p-4">
          <div className="flex flex-wrap items-center gap-2">
            <h4 className="break-all font-mono text-sm font-medium">{capability.id}</h4>
            <Badge variant="outline">{capability.kind}</Badge>
          </div>
          <dl className="grid gap-x-4 gap-y-3 sm:grid-cols-2">
            {(Object.keys(LIST_LABELS) as ListField[]).map((field) => (
              <ContractField key={field} label={t(LIST_LABELS[field])} values={capability[field]} />
            ))}
            <ContractField label={t("capability.skill")} values={[capability.skill]} />
            <ContractField label={t("capability.recovery")} values={[capability.recovery]} />
            <ContractField label={t("capability.autonomy")} values={[capability.autonomy]} />
          </dl>
        </div>
      ))}
    </section>
  );
}

function ContractField({ label, values }: { label: string; values: string[] }) {
  const { t } = useTranslation("extensions");
  const present = values.filter((value) => value.trim().length > 0);
  return (
    <div className="min-w-0 space-y-1.5">
      <dt className="text-[11px] font-semibold uppercase tracking-wide text-[var(--color-muted-foreground)]">{label}</dt>
      <dd className="flex flex-wrap gap-1.5">
        {present.length === 0 ? (
          <span className="text-xs text-[var(--color-muted-foreground)]">{t("none")}</span>
        ) : (
          present.map((value, index) => (
            <span key={`${value}-${index}`} className="max-w-full break-words rounded border border-[var(--color-border)] bg-[var(--color-card)] px-2 py-0.5 font-mono text-[11px]">
              {value}
            </span>
          ))
        )}
      </dd>
    </div>
  );
}
