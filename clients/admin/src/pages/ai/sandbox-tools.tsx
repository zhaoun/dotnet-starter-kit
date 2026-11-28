import { useState } from "react";
import { useFieldArray, useForm, useWatch } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { z } from "zod";
import { useTranslation } from "react-i18next";
import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Boxes, LoaderCircle, Pencil, Plus, RefreshCw, Trash2 } from "lucide-react";
import { toast } from "sonner";
import {
  createAiSandboxTool,
  deleteAiSandboxTool,
  getAiSandboxTools,
  updateAiSandboxTool,
  type AiSandboxToolDto,
} from "@/api/ai-sandbox-tools";
import { describeError } from "@/lib/api-client";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { ConfirmDialog } from "@/components/ui/confirm-dialog";
import {
  Dialog,
  DialogBody,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Select } from "@/components/ui/select";
import { Skeleton } from "@/components/ui/skeleton";
import { Switch } from "@/components/ui/switch";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table";
import { EntityPageHeader, ErrorBand, Field } from "@/components/list";

const TOOL_TYPES = ["code-interpreter", "custom", "browser", "aio", "osworld", "mobile", "swebench", "android-world", "waa"] as const;
const NETWORK_MODES = ["SANDBOX", "VPC", "PUBLIC"] as const;

type PortForm = { name: string; port: number; protocol: "TCP" | "UDP" };
type TagForm = { key: string; value: string };

type ToolForm = {
  toolName: string;
  toolType: string;
  description: string;
  defaultTimeoutSeconds: number;
  networkMode: string;
  image: string;
  imageRegistryType: string;
  command: string;
  args: string;
  environment: string;
  cpu: string;
  memory: string;
  storage: string;
  persistent: boolean;
  roleArn: string;
  ports: PortForm[];
  probeEnabled: boolean;
  probePath: string;
  probePort: number;
  probeScheme: "HTTP" | "HTTPS";
  readyTimeoutMs: number;
  probeTimeoutMs: number;
  probePeriodMs: number;
  failureThreshold: number;
  tags: TagForm[];
};

export function AiSandboxToolsPage() {
  const { t } = useTranslation("ai");
  const queryClient = useQueryClient();
  const [pageNumber, setPageNumber] = useState(1);
  const [search, setSearch] = useState("");
  const [toolType, setToolType] = useState("");
  const [editor, setEditor] = useState<AiSandboxToolDto | "new" | null>(null);
  const [deleting, setDeleting] = useState<AiSandboxToolDto | null>(null);

  const query = useQuery({
    queryKey: ["ai", "operator", "sandbox-tools", { pageNumber, search, toolType }],
    queryFn: () => getAiSandboxTools({ pageNumber, search, toolType }),
    placeholderData: keepPreviousData,
  });

  const remove = useMutation({
    mutationFn: (toolId: string) => deleteAiSandboxTool(toolId),
    onSuccess: async () => {
      setDeleting(null);
      await queryClient.invalidateQueries({ queryKey: ["ai", "operator", "sandbox-tools"] });
      toast.success(t("sandboxTools.deleted"));
    },
    onError: (error) => toast.error(describeError(error)),
  });

  const tools = query.data?.items ?? [];
  const totalPages = query.data?.totalPages ?? 1;

  return (
    <div className="space-y-6">
      <EntityPageHeader
        icon={Boxes}
        title={t("sandboxTools.title")}
        description={t("sandboxTools.description")}
      >
        <Button onClick={() => setEditor("new")}>
          <Plus className="mr-1.5 size-4" />
          {t("sandboxTools.create")}
        </Button>
      </EntityPageHeader>

      <Card>
        <CardContent className="flex flex-col gap-3 pt-6 sm:flex-row sm:items-end">
          <Field id="sandbox-tool-search" label={t("sandboxTools.search")} className="flex-1">
            <Input
              id="sandbox-tool-search"
              value={search}
              placeholder={t("sandboxTools.searchPlaceholder")}
              onChange={(event) => {
                setSearch(event.target.value);
                setPageNumber(1);
              }}
            />
          </Field>
          <Field id="sandbox-tool-type" label={t("sandboxTools.type")}>
            <Select
              value={toolType}
              onChange={(value) => {
                setToolType(value);
                setPageNumber(1);
              }}
              placeholder={t("sandboxTools.allTypes")}
              options={TOOL_TYPES.map((value) => ({ value, label: value }))}
            />
          </Field>
          <Button variant="outline" onClick={() => void query.refetch()} disabled={query.isFetching}>
            <RefreshCw className={query.isFetching ? "mr-1.5 size-4 animate-spin" : "mr-1.5 size-4"} />
            {t("sandboxTools.refresh")}
          </Button>
        </CardContent>
      </Card>

      {query.isLoading ? (
        <div role="status" aria-busy="true" aria-label={t("sandboxTools.loading")} className="space-y-3">
          <span className="sr-only">{t("sandboxTools.loading")}</span>
          {Array.from({ length: 4 }, (_, index) => <Skeleton key={index} className="h-16 w-full rounded-xl" />)}
        </div>
      ) : query.isError ? (
        <div className="space-y-3">
          <ErrorBand message={describeError(query.error)} />
          <Button variant="outline" size="sm" onClick={() => void query.refetch()}>{t("sandboxTools.retry")}</Button>
        </div>
      ) : tools.length === 0 ? (
        <Card>
          <CardContent className="py-16 text-center">
            <Boxes className="mx-auto mb-3 size-8 text-[var(--color-muted-foreground)]" aria-hidden />
            <h2 className="text-base font-semibold">{t("sandboxTools.emptyTitle")}</h2>
            <p className="mt-1 text-sm text-[var(--color-muted-foreground)]">{t("sandboxTools.emptyDescription")}</p>
          </CardContent>
        </Card>
      ) : (
        <Card>
          <CardContent className="px-0 pt-0">
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>{t("sandboxTools.name")}</TableHead>
                  <TableHead>{t("sandboxTools.type")}</TableHead>
                  <TableHead>{t("sandboxTools.status")}</TableHead>
                  <TableHead>{t("sandboxTools.network")}</TableHead>
                  <TableHead>{t("sandboxTools.timeout")}</TableHead>
                  <TableHead>{t("sandboxTools.usage")}</TableHead>
                  <TableHead className="text-right">{t("sandboxTools.actions")}</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {tools.map((tool) => (
                  <TableRow key={tool.toolId}>
                    <TableCell>
                      <div className="font-medium">{tool.toolName}</div>
                      <div className="max-w-xs truncate font-mono text-[11px] text-[var(--color-muted-foreground)]" title={tool.toolId}>{tool.toolId}</div>
                      {tool.description && <div className="mt-1 max-w-sm text-xs text-[var(--color-muted-foreground)]">{tool.description}</div>}
                    </TableCell>
                    <TableCell><Badge variant="outline">{tool.toolType}</Badge></TableCell>
                    <TableCell>
                      <Badge variant={tool.status === "ACTIVE" ? "success" : tool.status === "FAILED" ? "danger" : "default"}>{tool.status}</Badge>
                      {tool.statusReason && <div className="mt-1 max-w-xs text-xs text-[var(--color-destructive)]">{tool.statusReason}</div>}
                    </TableCell>
                    <TableCell>{tool.networkMode ?? "—"}</TableCell>
                    <TableCell>{tool.defaultTimeoutSeconds ? `${tool.defaultTimeoutSeconds}s` : "—"}</TableCell>
                    <TableCell>{tool.isConfigured ? <Badge variant="info">{t("sandboxTools.configured")}</Badge> : "—"}</TableCell>
                    <TableCell>
                      <div className="flex justify-end gap-2">
                        <Button variant="ghost" size="sm" onClick={() => setEditor(tool)} aria-label={t("sandboxTools.edit", { name: tool.toolName })}>
                          <Pencil className="size-4" />
                        </Button>
                        <Button variant="ghost" size="sm" onClick={() => setDeleting(tool)} aria-label={t("sandboxTools.delete", { name: tool.toolName })}>
                          <Trash2 className="size-4 text-[var(--color-destructive)]" />
                        </Button>
                      </div>
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </CardContent>
        </Card>
      )}

      {totalPages > 1 && (
        <div className="flex items-center justify-end gap-2">
          <Button variant="outline" size="sm" disabled={pageNumber <= 1} onClick={() => setPageNumber((value) => value - 1)}>{t("sandboxTools.previous")}</Button>
          <span className="text-xs text-[var(--color-muted-foreground)]">{pageNumber} / {totalPages}</span>
          <Button variant="outline" size="sm" disabled={pageNumber >= totalPages} onClick={() => setPageNumber((value) => value + 1)}>{t("sandboxTools.next")}</Button>
        </div>
      )}

      <ToolEditor
        key={editor === "new" ? "new" : editor?.toolId ?? "closed"}
        tool={editor === "new" ? null : editor}
        open={editor !== null}
        onClose={() => setEditor(null)}
        onSaved={async () => {
          setEditor(null);
          await queryClient.invalidateQueries({ queryKey: ["ai", "operator", "sandbox-tools"] });
        }}
      />

      <ConfirmDialog
        open={deleting !== null}
        onOpenChange={(open) => !open && setDeleting(null)}
        title={t("sandboxTools.deleteTitle")}
        description={t("sandboxTools.deleteDescription", { name: deleting?.toolName ?? "" })}
        confirmLabel={t("sandboxTools.deleteConfirm")}
        destructive
        pending={remove.isPending}
        onConfirm={() => deleting && remove.mutate(deleting.toolId)}
      />
    </div>
  );
}

function ToolEditor({ tool, open, onClose, onSaved }: {
  tool: AiSandboxToolDto | null;
  open: boolean;
  onClose: () => void;
  onSaved: () => Promise<void>;
}) {
  const { t } = useTranslation("ai");
  const isEdit = tool !== null;
  const schema = z.object({
    toolName: z.string().min(1).max(50).regex(/^[A-Za-z0-9_-]+$/),
    toolType: z.string().min(1),
    description: z.string().max(200),
    defaultTimeoutSeconds: z.number().int().min(300).max(86400),
    networkMode: z.string().min(1),
    image: z.string().max(500),
    imageRegistryType: z.string().max(30),
    command: z.string().max(500),
    args: z.string().max(2000),
    environment: z.string().max(4000),
    cpu: z.string().max(20),
    memory: z.string().max(20),
    storage: z.string().max(20),
    persistent: z.boolean(),
    roleArn: z.string().max(256),
    ports: z.array(z.object({
      name: z.string().min(1).max(50),
      port: z.number().int().min(1).max(65535),
      protocol: z.enum(["TCP", "UDP"]),
    })).max(20),
    probeEnabled: z.boolean(),
    probePath: z.string().min(1).max(200),
    probePort: z.number().int().min(1).max(65535),
    probeScheme: z.enum(["HTTP", "HTTPS"]),
    readyTimeoutMs: z.number().int().min(1000).max(30000),
    probeTimeoutMs: z.number().int().min(100).max(30000),
    probePeriodMs: z.number().int().min(100).max(30000),
    failureThreshold: z.number().int().min(1).max(100),
    tags: z.array(z.object({ key: z.string().min(1).max(64), value: z.string().max(256) })).max(20),
  }).superRefine((values, context) => {
    if (values.toolType === "custom"
      && ["personal", "enterprise"].includes(values.imageRegistryType)
      && !values.roleArn.trim()) {
      context.addIssue({ code: z.ZodIssueCode.custom, path: ["roleArn"], message: t("sandboxTools.roleArnRequired") });
    }
    if (values.toolType === "custom" && !values.probeEnabled) {
      context.addIssue({ code: z.ZodIssueCode.custom, path: ["probeEnabled"], message: t("sandboxTools.probeRequired") });
    }
  });
  const form = useForm<ToolForm>({
    resolver: zodResolver(schema),
    defaultValues: {
      toolName: tool?.toolName ?? "",
      toolType: tool?.toolType ?? "code-interpreter",
      description: tool?.description ?? "",
      defaultTimeoutSeconds: tool?.defaultTimeoutSeconds ?? 300,
      networkMode: tool?.networkMode ?? "SANDBOX",
      image: tool?.image ?? "",
      imageRegistryType: tool?.imageRegistryType ?? "personal",
      command: tool?.command ?? "",
      args: tool?.args.join("\n") ?? "",
      environment: JSON.stringify(tool?.environment ?? {}, null, 2),
      cpu: tool?.cpu ?? "",
      memory: tool?.memory ?? "",
      storage: tool?.storage ?? "",
      persistent: tool?.persistent ?? false,
      roleArn: tool?.roleArn ?? "",
      ports: tool?.ports.length ? tool.ports.map((port) => ({ ...port, protocol: port.protocol as "TCP" | "UDP" })) : [{ name: "envd", port: 49983, protocol: "TCP" }],
      probeEnabled: tool ? tool.probe !== null : true,
      probePath: tool?.probe?.path ?? "/health",
      probePort: tool?.probe?.port ?? 49983,
      probeScheme: (tool?.probe?.scheme ?? "HTTP") as "HTTP" | "HTTPS",
      readyTimeoutMs: tool?.probe?.readyTimeoutMs ?? 30000,
      probeTimeoutMs: tool?.probe?.probeTimeoutMs ?? 3000,
      probePeriodMs: tool?.probe?.probePeriodMs ?? 1000,
      failureThreshold: tool?.probe?.failureThreshold ?? 5,
      tags: tool ? Object.entries(tool.tags).map(([key, value]) => ({ key, value })) : [],
    },
  });
  const portFields = useFieldArray({ control: form.control, name: "ports" });
  const tagFields = useFieldArray({ control: form.control, name: "tags" });
  const selectedType = useWatch({ control: form.control, name: "toolType" });
  const selectedNetwork = useWatch({ control: form.control, name: "networkMode" });
  const selectedRegistry = useWatch({ control: form.control, name: "imageRegistryType" });
  const persistent = useWatch({ control: form.control, name: "persistent" });
  const probeEnabled = useWatch({ control: form.control, name: "probeEnabled" });
  const selectedProbeScheme = useWatch({ control: form.control, name: "probeScheme" });
  const watchedPorts = useWatch({ control: form.control, name: "ports" });

  const save = useMutation({
    mutationFn: async (values: ToolForm) => {
      let environment: Record<string, string> = {};
      if (values.environment.trim()) {
        try {
          const parsed: unknown = JSON.parse(values.environment);
          if (parsed === null || Array.isArray(parsed) || typeof parsed !== "object") {
            throw new Error(t("sandboxTools.environmentInvalid"));
          }
          environment = parsed as Record<string, string>;
        } catch {
          throw new Error(t("sandboxTools.environmentInvalid"));
        }
      }
      const tags = Object.fromEntries(values.tags.map((tag) => [tag.key.trim(), tag.value]));
      const probe = values.probeEnabled
        ? {
            path: values.probePath,
            port: values.probePort,
            scheme: values.probeScheme,
            readyTimeoutMs: values.readyTimeoutMs,
            probeTimeoutMs: values.probeTimeoutMs,
            probePeriodMs: values.probePeriodMs,
            successThreshold: 1,
            failureThreshold: values.failureThreshold,
          }
        : null;
      const payload = {
        description: values.description || null,
        networkMode: values.networkMode,
        ...(values.toolType === "custom" || tool?.image
          ? {
              image: values.image || null,
              imageRegistryType: values.imageRegistryType || null,
              command: values.command || null,
              args: values.args.split("\n").map((value) => value.trim()).filter(Boolean),
              environment,
              cpu: values.cpu || null,
              memory: values.memory || null,
              storage: values.storage || null,
              ports: values.ports,
              probe,
              tags,
            }
          : {}),
      };
      if (tool) return updateAiSandboxTool(tool.toolId, payload);
      return createAiSandboxTool({
        ...payload,
        toolName: values.toolName,
        toolType: values.toolType,
        defaultTimeoutSeconds: values.defaultTimeoutSeconds,
        persistent: values.persistent,
        roleArn: values.roleArn || null,
      });
    },
    onSuccess: async () => {
      toast.success(t(isEdit ? "sandboxTools.updated" : "sandboxTools.created"));
      await onSaved();
    },
    onError: (error) => toast.error(error instanceof Error && error.message === t("sandboxTools.environmentInvalid") ? error.message : describeError(error)),
  });

  return (
    <Dialog open={open} onOpenChange={(value) => !value && onClose()}>
      <DialogContent size="xl">
        <DialogHeader>
          <DialogTitle>{t(isEdit ? "sandboxTools.editTitle" : "sandboxTools.createTitle")}</DialogTitle>
          <DialogDescription>{t("sandboxTools.editorDescription")}</DialogDescription>
        </DialogHeader>
        <form onSubmit={form.handleSubmit((values) => save.mutate(values))} noValidate>
          <DialogBody className="space-y-5">
            <div className="grid gap-4 sm:grid-cols-2">
              <Field id="tool-name" label={t("sandboxTools.name")} required error={form.formState.errors.toolName?.message}>
                <Input id="tool-name" disabled={isEdit} {...form.register("toolName")} />
              </Field>
              <Field id="tool-type" label={t("sandboxTools.type")} required error={form.formState.errors.toolType?.message}>
                <Select value={selectedType} onChange={(value) => form.setValue("toolType", value)} options={TOOL_TYPES.map((value) => ({ value, label: value }))} />
              </Field>
              <Field id="tool-description" label={t("sandboxTools.descriptionLabel")} error={form.formState.errors.description?.message}>
                <Input id="tool-description" {...form.register("description")} />
              </Field>
              <Field id="tool-network" label={t("sandboxTools.network")} required error={form.formState.errors.networkMode?.message}>
                <Select value={selectedNetwork} onChange={(value) => form.setValue("networkMode", value)} options={NETWORK_MODES.map((value) => ({ value, label: value }))} />
              </Field>
              {!isEdit && (
                <Field id="tool-timeout" label={t("sandboxTools.timeout")} required error={form.formState.errors.defaultTimeoutSeconds?.message}>
                  <Input id="tool-timeout" type="number" min={300} max={86400} {...form.register("defaultTimeoutSeconds", { valueAsNumber: true })} />
                </Field>
              )}
              {!isEdit && (
                <div className="flex items-center gap-3 self-end pb-2">
                  <Switch id="tool-persistent" checked={persistent} onCheckedChange={(value) => form.setValue("persistent", value)} />
                  <Label htmlFor="tool-persistent">{t("sandboxTools.persistent")}</Label>
                </div>
              )}
            </div>

            {(selectedType === "custom" || tool?.image) && (
              <div className="space-y-4 border-t border-[var(--color-border)] pt-4">
                <h3 className="text-sm font-semibold">{t("sandboxTools.customTitle")}</h3>
                <div className="grid gap-4 sm:grid-cols-2">
                  <Field id="tool-image" label={t("sandboxTools.image")} error={form.formState.errors.image?.message}>
                    <Input id="tool-image" placeholder="ccr.ccs.tencentyun.com/example/runtime:v1" {...form.register("image")} />
                  </Field>
                  <Field id="tool-registry" label={t("sandboxTools.registry")} error={form.formState.errors.imageRegistryType?.message}>
                    <Select value={selectedRegistry} onChange={(value) => form.setValue("imageRegistryType", value)} options={[{ value: "personal", label: "personal" }, { value: "enterprise", label: "enterprise" }, { value: "custom", label: "custom" }]} />
                  </Field>
                  <Field id="tool-role-arn" label={t("sandboxTools.roleArn")} hint={t("sandboxTools.roleArnHint")} error={form.formState.errors.roleArn?.message}>
                    <Input id="tool-role-arn" disabled={isEdit} placeholder="qcs::cam::uin/100000000000:roleName/AGSImagePullRole" {...form.register("roleArn")} />
                  </Field>
                  <Field id="tool-command" label={t("sandboxTools.command")} error={form.formState.errors.command?.message}>
                    <Input id="tool-command" {...form.register("command")} />
                  </Field>
                  <Field id="tool-args" label={t("sandboxTools.args")} hint={t("sandboxTools.argsHint")} error={form.formState.errors.args?.message}>
                    <textarea
                      id="tool-args"
                      rows={3}
                      className="w-full rounded-lg border border-[var(--color-input)] bg-transparent px-3 py-2 text-sm shadow-xs outline-none focus-visible:border-[var(--color-ring)] focus-visible:ring-[3px] focus-visible:ring-[oklch(from_var(--color-ring)_l_c_h_/_0.5)]"
                      {...form.register("args")}
                    />
                  </Field>
                  <Field id="tool-cpu" label="CPU" error={form.formState.errors.cpu?.message}>
                    <Input id="tool-cpu" placeholder="2" {...form.register("cpu")} />
                  </Field>
                  <Field id="tool-memory" label={t("sandboxTools.memory")} error={form.formState.errors.memory?.message}>
                    <Input id="tool-memory" placeholder="2000Mi" {...form.register("memory")} />
                  </Field>
                  <Field id="tool-storage" label={t("sandboxTools.storage")} error={form.formState.errors.storage?.message}>
                    <Input id="tool-storage" placeholder="1Gi" {...form.register("storage")} />
                  </Field>
                </div>
                <Field id="tool-env" label={t("sandboxTools.environment")} hint={t("sandboxTools.environmentHint")} error={form.formState.errors.environment?.message}>
                  <Input id="tool-env" className="font-mono text-xs" {...form.register("environment")} />
                </Field>

                <section className="space-y-3 border-t border-[var(--color-border)] pt-4">
                  <div className="flex items-center justify-between gap-3">
                    <h4 className="text-sm font-semibold">{t("sandboxTools.ports")}</h4>
                    <Button type="button" variant="outline" size="sm" onClick={() => portFields.append({ name: "", port: 8080, protocol: "TCP" })}>
                      <Plus className="mr-1.5 size-4" />
                      {t("sandboxTools.addPort")}
                    </Button>
                  </div>
                  {portFields.fields.map((field, index) => (
                    <div key={field.id} className="grid gap-3 sm:grid-cols-[1fr_120px_120px_auto]">
                      <Field id={`tool-port-name-${index}`} label={t("sandboxTools.portName")} error={form.formState.errors.ports?.[index]?.name?.message}>
                        <Input id={`tool-port-name-${index}`} {...form.register(`ports.${index}.name`)} />
                      </Field>
                      <Field id={`tool-port-number-${index}`} label={t("sandboxTools.portNumber")} error={form.formState.errors.ports?.[index]?.port?.message}>
                        <Input id={`tool-port-number-${index}`} type="number" min={1} max={65535} {...form.register(`ports.${index}.port`, { valueAsNumber: true })} />
                      </Field>
                      <Field id={`tool-port-protocol-${index}`} label={t("sandboxTools.protocol")} error={form.formState.errors.ports?.[index]?.protocol?.message}>
                        <Select value={watchedPorts[index]?.protocol ?? "TCP"} onChange={(value) => form.setValue(`ports.${index}.protocol`, value === "UDP" ? "UDP" : "TCP")} options={[{ value: "TCP", label: "TCP" }, { value: "UDP", label: "UDP" }]} />
                      </Field>
                      <Button type="button" variant="ghost" size="sm" className="self-end" onClick={() => portFields.remove(index)} aria-label={t("sandboxTools.remove")}>
                        <Trash2 className="size-4 text-[var(--color-destructive)]" />
                      </Button>
                    </div>
                  ))}
                </section>

                <section className="space-y-3 border-t border-[var(--color-border)] pt-4">
                  <div className="flex items-center justify-between gap-3">
                    <h4 className="text-sm font-semibold">{t("sandboxTools.probe")}</h4>
                    <Switch id="tool-probe-enabled" checked={probeEnabled} onCheckedChange={(value) => form.setValue("probeEnabled", value)} />
                  </div>
                  {probeEnabled && (
                    <div className="grid gap-4 sm:grid-cols-2">
                      <Field id="tool-probe-path" label={t("sandboxTools.probePath")} error={form.formState.errors.probePath?.message}>
                        <Input id="tool-probe-path" {...form.register("probePath")} />
                      </Field>
                      <Field id="tool-probe-port" label={t("sandboxTools.probePort")} error={form.formState.errors.probePort?.message}>
                        <Input id="tool-probe-port" type="number" min={1} max={65535} {...form.register("probePort", { valueAsNumber: true })} />
                      </Field>
                      <Field id="tool-probe-scheme" label={t("sandboxTools.probeScheme")} error={form.formState.errors.probeScheme?.message}>
                        <Select value={selectedProbeScheme ?? "HTTP"} onChange={(value) => form.setValue("probeScheme", value === "HTTPS" ? "HTTPS" : "HTTP")} options={[{ value: "HTTP", label: "HTTP" }, { value: "HTTPS", label: "HTTPS" }]} />
                      </Field>
                      <Field id="tool-ready-timeout" label={t("sandboxTools.readyTimeout")} error={form.formState.errors.readyTimeoutMs?.message}>
                        <Input id="tool-ready-timeout" type="number" min={1000} max={30000} {...form.register("readyTimeoutMs", { valueAsNumber: true })} />
                      </Field>
                      <Field id="tool-probe-timeout" label={t("sandboxTools.probeTimeout")} error={form.formState.errors.probeTimeoutMs?.message}>
                        <Input id="tool-probe-timeout" type="number" min={100} max={30000} {...form.register("probeTimeoutMs", { valueAsNumber: true })} />
                      </Field>
                      <Field id="tool-probe-period" label={t("sandboxTools.probePeriod")} error={form.formState.errors.probePeriodMs?.message}>
                        <Input id="tool-probe-period" type="number" min={100} max={30000} {...form.register("probePeriodMs", { valueAsNumber: true })} />
                      </Field>
                      <Field id="tool-failure-threshold" label={t("sandboxTools.failureThreshold")} error={form.formState.errors.failureThreshold?.message}>
                        <Input id="tool-failure-threshold" type="number" min={1} max={100} {...form.register("failureThreshold", { valueAsNumber: true })} />
                      </Field>
                    </div>
                  )}
                </section>

                <section className="space-y-3 border-t border-[var(--color-border)] pt-4">
                  <div className="flex items-center justify-between gap-3">
                    <h4 className="text-sm font-semibold">{t("sandboxTools.tags")}</h4>
                    <Button type="button" variant="outline" size="sm" onClick={() => tagFields.append({ key: "", value: "" })}>
                      <Plus className="mr-1.5 size-4" />
                      {t("sandboxTools.addTag")}
                    </Button>
                  </div>
                  {tagFields.fields.map((field, index) => (
                    <div key={field.id} className="grid gap-3 sm:grid-cols-[1fr_1fr_auto]">
                      <Field id={`tool-tag-key-${index}`} label={t("sandboxTools.tagKey")} error={form.formState.errors.tags?.[index]?.key?.message}>
                        <Input id={`tool-tag-key-${index}`} {...form.register(`tags.${index}.key`)} />
                      </Field>
                      <Field id={`tool-tag-value-${index}`} label={t("sandboxTools.tagValue")} error={form.formState.errors.tags?.[index]?.value?.message}>
                        <Input id={`tool-tag-value-${index}`} {...form.register(`tags.${index}.value`)} />
                      </Field>
                      <Button type="button" variant="ghost" size="sm" className="self-end" onClick={() => tagFields.remove(index)} aria-label={t("sandboxTools.remove")}>
                        <Trash2 className="size-4 text-[var(--color-destructive)]" />
                      </Button>
                    </div>
                  ))}
                </section>
              </div>
            )}
          </DialogBody>
          <DialogFooter>
            <Button type="button" variant="outline" onClick={onClose} disabled={save.isPending}>{t("sandboxTools.cancel")}</Button>
            <Button type="submit" disabled={save.isPending}>
              {save.isPending && <LoaderCircle className="mr-1.5 size-4 animate-spin" />}
              {t(save.isPending ? "sandboxTools.saving" : "sandboxTools.save")}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}
