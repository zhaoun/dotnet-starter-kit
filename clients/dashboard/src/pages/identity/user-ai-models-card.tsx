import { useMemo, useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { toast } from "sonner";
import { Sparkles } from "lucide-react";
import { getUserAiModels, updateUserAiModels } from "@/api/ai";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Skeleton } from "@/components/ui/skeleton";
import { Switch } from "@/components/ui/switch";
import { EntityDetailSection, ErrorBand } from "@/components/list";
import { describe } from "@/lib/list-helpers";

/**
 * UserAiModelsCard — tenant-admin editor for one user's model access.
 *
 * Mirrors the roles card's staged-toggle pattern: switches edit a pending map, nothing persists
 * until Save. The catalog is the tenant's effective set — the server rejects anything beyond it.
 * No saved row means the user inherits the tenant's models; saving an empty selection disables AI.
 */
export function UserAiModelsCard({ userId }: { userId: string }) {
  const { t } = useTranslation("identity");
  const queryClient = useQueryClient();

  const queryKey = useMemo(
    () => ["identity", "users", userId, "ai-models"] as const,
    [userId],
  );

  const modelsQuery = useQuery({
    queryKey,
    queryFn: () => getUserAiModels(userId),
    enabled: !!userId,
  });

  const [pending, setPending] = useState<Map<string, boolean>>(new Map());

  // Clear staged toggles only when navigating to a different user, not on background refetches.
  const [pendingFor, setPendingFor] = useState(userId);
  if (pendingFor !== userId) {
    setPendingFor(userId);
    setPending(new Map());
  }

  const data = modelsQuery.data;
  const catalog = useMemo(() => data?.catalog ?? [], [data]);
  const allowed = useMemo(() => new Set(data?.allowedModels ?? []), [data]);

  const effective = (id: string) => (pending.has(id) ? !!pending.get(id) : allowed.has(id));

  const dirtyIds = useMemo(
    () =>
      catalog
        .filter((item) => pending.has(item.id) && pending.get(item.id) !== allowed.has(item.id))
        .map((item) => item.id),
    [catalog, pending, allowed],
  );
  const isDirty = dirtyIds.length > 0;
  const effectiveCount = catalog.filter((item) => effective(item.id)).length;

  const toggle = (id: string) =>
    setPending((prev) => {
      const next = new Map(prev);
      next.set(id, !(next.has(id) ? !!next.get(id) : allowed.has(id)));
      return next;
    });

  const save = useMutation({
    // Per-call payload through mutate(arg) — never read staged state inside the callback.
    mutationFn: (allowedModels: string[]) => updateUserAiModels(userId, { allowedModels }),
    onSuccess: () => {
      toast.success(t("aiModels.updated"));
      setPending(new Map());
      void queryClient.invalidateQueries({ queryKey });
    },
    onError: (err) => toast.error(t("aiModels.updateFailed"), { description: describe(err) }),
  });

  return (
    <EntityDetailSection
      title={t("aiModels.title")}
      icon={Sparkles}
      description={t("aiModels.description")}
      action={
        isDirty ? (
          <Badge variant="warning">{t("aiModels.pending", { count: dirtyIds.length })}</Badge>
        ) : data?.isInherited ? (
          <Badge variant="outline">{t("aiModels.inherited")}</Badge>
        ) : undefined
      }
      padded={false}
      footer={
        catalog.length > 0 ? (
          <div className="flex items-center justify-end gap-2">
            <Button
              variant="outline"
              size="sm"
              onClick={() => setPending(new Map())}
              disabled={!isDirty || save.isPending}
            >
              {t("aiModels.discard")}
            </Button>
            <Button
              size="sm"
              onClick={() =>
                save.mutate(catalog.filter((item) => effective(item.id)).map((item) => item.id))
              }
              disabled={!isDirty || save.isPending}
            >
              {save.isPending ? t("aiModels.saving") : t("aiModels.save")}
            </Button>
          </div>
        ) : undefined
      }
    >
      {modelsQuery.isLoading ? (
        <div className="space-y-3 p-5">
          <Skeleton className="h-12 w-full rounded-md" />
          <Skeleton className="h-12 w-full rounded-md" />
        </div>
      ) : modelsQuery.isError ? (
        <div className="p-5">
          <ErrorBand message={describe(modelsQuery.error)} />
        </div>
      ) : catalog.length === 0 ? (
        <div className="p-5 text-sm text-[var(--color-muted-foreground)]">
          {t("aiModels.emptyCatalog")}
        </div>
      ) : (
        <>
          <ul>
            {catalog.map((item) => {
              const isOn = effective(item.id);
              const dirty = pending.has(item.id) && pending.get(item.id) !== allowed.has(item.id);
              return (
                <li
                  key={item.id}
                  className="flex items-center justify-between gap-3 border-b border-[var(--color-border)] px-5 py-3.5 last:border-b-0 transition-colors hover:bg-[var(--color-accent)]"
                >
                  <div className="min-w-0">
                    <div className="flex items-center gap-2">
                      <span className="text-sm font-medium tracking-tight">{item.displayName}</span>
                      <span className="font-mono text-[11px] text-[var(--color-muted-foreground)]">
                        {item.id}
                      </span>
                      {!item.isConfigured && (
                        <Badge variant="outline">{t("aiModels.notConfigured")}</Badge>
                      )}
                      {dirty && (
                        <span
                          className="inline-block h-1.5 w-1.5 rounded-full bg-[var(--color-warning)]"
                          aria-label={t("aiModels.modified")}
                        />
                      )}
                    </div>
                  </div>
                  <Switch
                    checked={isOn}
                    onCheckedChange={() => toggle(item.id)}
                    aria-label={t("aiModels.toggleAria", { name: item.displayName })}
                  />
                </li>
              );
            })}
          </ul>
          {effectiveCount === 0 && (
            <div className="border-t border-[var(--color-border)] px-5 py-3 text-[12.5px] text-[var(--color-warning)]">
              {t("aiModels.disabledWarning")}
            </div>
          )}
        </>
      )}
    </EntityDetailSection>
  );
}