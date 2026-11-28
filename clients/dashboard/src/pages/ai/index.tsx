import { useEffect, useMemo, useReducer, useRef, useState, type FormEvent } from "react";
import type { ParseKeys } from "i18next";
import { useTranslation } from "react-i18next";
import {
  keepPreviousData,
  useMutation,
  useQuery,
  useQueryClient,
} from "@tanstack/react-query";
import { useVirtualizer } from "@tanstack/react-virtual";
import {
  Archive,
  ArchiveRestore,
  ArrowLeft,
  MoreHorizontal,
  Paperclip,
  Pencil,
  Plus,
  Send,
  Sparkles,
  Square,
  Trash2,
  X,
} from "lucide-react";
import { toast } from "sonner";
import {
  createAiConversation,
  deleteAiConversation,
  getAiConversation,
  getAiModels,
  getAiUsage,
  listAiMessages,
  getAiSandboxStatus,
  probeAiSandbox,
  searchAiConversations,
  runAiAgent,
  updateAiConversation,
  setAiConversationApprovalMode,
  type AiConversationDto,
  type AiConversationStatus,
  type AiApprovalMode,
  type AiMessageRole,
  type UpdateAiConversationInput,
} from "@/api/ai";
import { listMyFiles, type FileAssetDto } from "@/api/files";
import {
  agentRunReducer,
  approvalResume,
  initialAgentRunState,
  newRunInput,
  type AguiInterrupt,
  type RunAgentInput,
} from "@/api/agui";
import { useAuth } from "@/auth/use-auth";
import { Button } from "@/components/ui/button";
import { Badge } from "@/components/ui/badge";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import {
  Dialog,
  DialogBody,
  DialogClose,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu";
import { Input } from "@/components/ui/input";
import { Skeleton } from "@/components/ui/skeleton";
import {
  Combobox,
  EntityEmpty,
  EntityFilterPill,
  EntityPageHeader,
  EntityPager,
  EntityStatusBadge,
  ErrorBand,
  Field,
} from "@/components/list";
import { cn } from "@/lib/cn";
import { describe, formatNumber, formatRelative } from "@/lib/list-helpers";
import { sandboxStripState } from "./sandbox-strip";

// Mirrors the permissions the /api/v1/ai endpoints enforce server-side. View is basic (it gates
// the nav entry); Create/Update/Delete/Send/Usage are granted explicitly, so a reader may
// legitimately open this page and still not be allowed to post a prompt.
const AI_CREATE = "Permissions.Ai.Create";
const AI_UPDATE = "Permissions.Ai.Update";
const AI_DELETE = "Permissions.Ai.Delete";
const AI_SEND = "Permissions.Ai.Send";
const AI_APPROVE = "Permissions.Ai.Approve";
const AI_USAGE = "Permissions.Ai.Usage";
const AI_MONITOR = "Permissions.Ai.Monitor";

// The catalog keys are typed, so dynamic key building would not compile; the states are a closed
// set and mapping them keeps the linter and the catalog in agreement.
// The strip states a promise about latency and availability, not about the vendor. Resuming is not
// a wire value: it is what a parked environment looks like while the call that woke it runs.
const SANDBOX_VARIANT: Record<string, "success" | "warning" | "outline" | "info"> = {
  Ready: "success",
  Cold: "warning",
  Suspended: "info",
  Resuming: "info",
  Off: "outline",
};

const SANDBOX_LABEL: Record<string, ParseKeys<"ai">> = {
  Off: "sandboxStatus.Off",
  Ready: "sandboxStatus.Ready",
  Cold: "sandboxStatus.Cold",
  Suspended: "sandboxStatus.Suspended",
  Resuming: "sandboxStatus.Resuming",
};

const SANDBOX_HINT: Record<string, ParseKeys<"ai">> = {
  Off: "sandboxStatus.Off.hint",
  Ready: "sandboxStatus.Ready.hint",
  Cold: "sandboxStatus.Cold.hint",
  Suspended: "sandboxStatus.Suspended.hint",
  Resuming: "sandboxStatus.Resuming.hint",
};

const SUPPORT_VARIANT: Record<string, "success" | "warning" | "outline"> = {
  Supported: "success",
  Absent: "warning",
  Unknown: "outline",
};

const SUPPORT_LABEL: Record<string, ParseKeys<"ai">> = {
  Supported: "sandbox.support.Supported",
  Absent: "sandbox.support.Absent",
  Unknown: "sandbox.support.Unknown",
};

const SUPPORT_CONSEQUENCE: Record<string, ParseKeys<"ai">> = {
  Supported: "sandbox.consequence.Supported",
  Absent: "sandbox.consequence.Absent",
  Unknown: "sandbox.consequence.Unknown",
};

const CAPABILITY_LABEL: Record<string, ParseKeys<"ai">> = {
  Pause: "sandbox.capability.Pause",
  Snapshot: "sandbox.capability.Snapshot",
  StorageMounts: "sandbox.capability.StorageMounts",
  Persistent: "sandbox.capability.Persistent",
};

const PROBE_STATUS: Record<string, ParseKeys<"ai">> = {
  Unreachable: "sandbox.status.Unreachable",
  Rejected: "sandbox.status.Rejected",
  TemplateUnusable: "sandbox.status.TemplateUnusable",
  Ready: "sandbox.status.Ready",
};

const LIST_PAGE_SIZE = 20;
const MESSAGE_PAGE_SIZE = 50;
const USAGE_WINDOW_DAYS = 30;

// Typed against the enum rather than built as a template key, so a new member without a label
// stops compiling (same convention as lib/status-keys.ts).
const STATUS_KEY = {
  Active: "status.Active",
  Archived: "status.Archived",
} satisfies Record<AiConversationStatus, ParseKeys<"ai">>;

const ROLE_KEY = {
  User: "role.User",
  Assistant: "role.Assistant",
  Tool: "role.Tool",
  ApprovalRequest: "role.ApprovalRequest",
} satisfies Record<AiMessageRole, ParseKeys<"ai">>;

// ───────────────────────────────────────────────────────────────────────
//  Page — master (conversation list) + detail (chat pane), one route.
// ───────────────────────────────────────────────────────────────────────

export function AiPage() {
  const { t } = useTranslation("ai");
  const queryClient = useQueryClient();
  const { user, permissionsHydrated } = useAuth();
  const permissions = user?.permissions ?? [];
  const canCreate = permissionsHydrated && permissions.includes(AI_CREATE);
  const canUpdate = permissionsHydrated && permissions.includes(AI_UPDATE);
  const canDelete = permissionsHydrated && permissions.includes(AI_DELETE);

  const [search, setSearch] = useState("");
  const [debouncedSearch, setDebouncedSearch] = useState("");
  const [statusFilter, setStatusFilter] = useState<AiConversationStatus | null>(null);
  const [pageNumber, setPageNumber] = useState(1);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [renaming, setRenaming] = useState<AiConversationDto | null>(null);
  const [deleting, setDeleting] = useState<AiConversationDto | null>(null);

  useEffect(() => {
    const id = window.setTimeout(() => setDebouncedSearch(search.trim()), 300);
    return () => window.clearTimeout(id);
  }, [search]);

  // Back to page 1 when the effective search or filter changes — adjusted during render
  // against the previous inputs instead of in an effect (same pattern as tickets.tsx).
  const [pageResetKey, setPageResetKey] = useState({ debouncedSearch, statusFilter });
  if (
    pageResetKey.debouncedSearch !== debouncedSearch ||
    pageResetKey.statusFilter !== statusFilter
  ) {
    setPageResetKey({ debouncedSearch, statusFilter });
    setPageNumber(1);
  }

  const listQuery = useQuery({
    queryKey: ["ai-conversations", { pageNumber, search: debouncedSearch, status: statusFilter }],
    queryFn: () =>
      searchAiConversations({
        pageNumber,
        pageSize: LIST_PAGE_SIZE,
        search: debouncedSearch || undefined,
        status: statusFilter,
      }),
    placeholderData: keepPreviousData,
  });

  const createMutation = useMutation({
    mutationFn: () => createAiConversation(),
    // The new id comes back from the call, never from state a callback closed over.
    onSuccess: (id) => {
      toast.success(t("toast.created"));
      setSelectedId(id);
      void queryClient.invalidateQueries({ queryKey: ["ai-conversations"] });
    },
    onError: (error) => toast.error(describe(error)),
  });

  const updateMutation = useMutation({
    mutationFn: ({ id, input }: { id: string; input: UpdateAiConversationInput }) =>
      updateAiConversation(id, input),
    onSuccess: (_conversation, { id }) => {
      toast.success(t("toast.updated"));
      setRenaming(null);
      void queryClient.invalidateQueries({ queryKey: ["ai-conversations"] });
      void queryClient.invalidateQueries({ queryKey: ["ai-conversation", id] });
    },
    onError: (error) => toast.error(describe(error)),
  });

  const deleteMutation = useMutation({
    mutationFn: ({ id }: { id: string }) => deleteAiConversation(id),
    onSuccess: (_result, { id }) => {
      toast.success(t("toast.deleted"));
      setDeleting(null);
      setSelectedId((current) => (current === id ? null : current));
      void queryClient.invalidateQueries({ queryKey: ["ai-conversations"] });
    },
    onError: (error) => toast.error(describe(error)),
  });

  const data = listQuery.data;
  const items = data?.items ?? [];
  const searchActive = debouncedSearch.length > 0 || statusFilter !== null;

  return (
    <div className="space-y-4 sm:space-y-6">
      <EntityPageHeader
        icon={Sparkles}
        title={t("header.title")}
        description={t("header.description")}
        total={data?.totalCount ?? null}
      >
        {canCreate && (
          <Button
            onClick={() => createMutation.mutate()}
            disabled={createMutation.isPending}
            className="h-9 flex-1 gap-1.5 rounded-lg px-4 text-[13px] font-semibold sm:flex-none"
          >
            <Plus className="size-4" />
            {t("list.new")}
          </Button>
        )}
      </EntityPageHeader>

      <div className="grid items-start gap-4 lg:grid-cols-[minmax(0,20rem)_minmax(0,1fr)]">
        {/* Master — search, status filter, conversation list, token usage. Below lg the pane
            takes over once a conversation is open, same as the chat page's rail/pane split. */}
        <div className={cn("space-y-3", selectedId && "hidden lg:block")}>
          <Input
            value={search}
            onChange={(e) => setSearch(e.target.value)}
            placeholder={t("list.searchPlaceholder")}
            aria-label={t("list.searchPlaceholder")}
          />
          <EntityFilterPill<AiConversationStatus | null>
            label={t("list.filterStatus")}
            value={statusFilter}
            onChange={setStatusFilter}
            options={[
              { value: null, label: t("list.filterAll") },
              { value: "Active", label: t(STATUS_KEY.Active) },
              { value: "Archived", label: t(STATUS_KEY.Archived) },
            ]}
          />

          {listQuery.isLoading ? (
            <div className="space-y-2" role="status" aria-busy="true">
              <span className="sr-only">{t("list.loading")}</span>
              {[0, 1, 2, 3].map((i) => (
                <Skeleton key={i} className="h-16 w-full rounded-xl" />
              ))}
            </div>
          ) : items.length === 0 ? (
            <EntityEmpty
              icon={Sparkles}
              title={searchActive ? t("list.emptySearchTitle") : t("list.emptyTitle")}
              body={searchActive ? t("list.emptySearchBody") : t("list.emptyBody")}
              action={
                canCreate && !searchActive ? (
                  <Button
                    onClick={() => createMutation.mutate()}
                    disabled={createMutation.isPending}
                    className="h-9 rounded-lg px-4 text-[13px]"
                  >
                    <Plus className="mr-1.5 size-4" />
                    {t("list.emptyAction")}
                  </Button>
                ) : undefined
              }
            />
          ) : (
            <div>
              <ul className="space-y-2">
                {items.map((conversation) => (
                  <ConversationRow
                    key={conversation.id}
                    conversation={conversation}
                    selected={conversation.id === selectedId}
                    canUpdate={canUpdate}
                    canDelete={canDelete}
                    onSelect={setSelectedId}
                    onRename={setRenaming}
                    onDelete={setDeleting}
                    onToggleArchive={(c) =>
                      updateMutation.mutate({
                        id: c.id,
                        input: { status: c.status === "Active" ? "Archived" : "Active" },
                      })
                    }
                  />
                ))}
              </ul>
              <EntityPager
                page={data?.pageNumber ?? pageNumber}
                totalPages={Math.max(data?.totalPages ?? 1, 1)}
                hasPrev={data?.hasPrevious ?? false}
                hasNext={data?.hasNext ?? false}
                onPrev={() => setPageNumber((p) => Math.max(1, p - 1))}
                onNext={() => setPageNumber((p) => p + 1)}
              />
            </div>
          )}

          {listQuery.isError && <ErrorBand message={describe(listQuery.error)} />}

          <UsagePanel />
          <SandboxPanel />
        </div>

        {/* Detail — keyed by id so switching conversations resets the composer and stops
            any turn still streaming for the previous one. */}
        <div className={cn("min-w-0", !selectedId && "hidden lg:block")}>
          {/* Back lives out here, not in the pane, so it survives the pane's loading and
              error states — otherwise a failed read traps a phone user with the list hidden. */}
          {selectedId && (
            <Button
              variant="outline"
              size="sm"
              onClick={() => setSelectedId(null)}
              className="mb-2 gap-1.5 lg:hidden"
            >
              <ArrowLeft className="size-4" />
              {t("chat.backToList")}
            </Button>
          )}
          {selectedId ? (
            <ConversationPane key={selectedId} conversationId={selectedId} />
          ) : (
            <EntityEmpty
              icon={Sparkles}
              title={t("chat.pickTitle")}
              body={t("chat.pickBody")}
            />
          )}
        </div>
      </div>

      <RenameDialog
        conversation={renaming}
        pending={updateMutation.isPending}
        onClose={() => setRenaming(null)}
        onSave={(title) => {
          if (renaming) updateMutation.mutate({ id: renaming.id, input: { title } });
        }}
      />
      <DeleteDialog
        conversation={deleting}
        pending={deleteMutation.isPending}
        onClose={() => setDeleting(null)}
        onConfirm={() => {
          if (deleting) deleteMutation.mutate({ id: deleting.id });
        }}
      />
    </div>
  );
}

// ───────────────────────────────────────────────────────────────────────
//  Conversation row
// ───────────────────────────────────────────────────────────────────────

function ConversationRow({
  conversation,
  selected,
  canUpdate,
  canDelete,
  onSelect,
  onRename,
  onDelete,
  onToggleArchive,
}: {
  conversation: AiConversationDto;
  selected: boolean;
  canUpdate: boolean;
  canDelete: boolean;
  onSelect: (id: string) => void;
  onRename: (conversation: AiConversationDto) => void;
  onDelete: (conversation: AiConversationDto) => void;
  onToggleArchive: (conversation: AiConversationDto) => void;
}) {
  const { t } = useTranslation("ai");
  const title = conversation.title || t("list.untitled");
  const archived = conversation.status === "Archived";

  return (
    <li
      className={cn(
        "flex items-center gap-1 rounded-xl border bg-[var(--color-card)] p-1 shadow-xs transition-colors",
        selected
          ? "border-[oklch(from_var(--color-primary)_l_c_h_/_0.45)] bg-[oklch(from_var(--color-primary)_l_c_h_/_0.06)]"
          : "border-[var(--color-border)]",
      )}
    >
      <button
        type="button"
        onClick={() => onSelect(conversation.id)}
        aria-label={t("list.open", { title })}
        aria-current={selected}
        className="min-w-0 flex-1 cursor-pointer rounded-lg px-2 py-1.5 text-left outline-none focus-visible:ring-[3px] focus-visible:ring-[oklch(from_var(--color-ring)_l_c_h_/_0.4)]"
      >
        <span className="block truncate text-[13px] font-medium text-[var(--color-foreground)]">
          {title}
        </span>
        <span className="mt-1 flex items-center gap-2 text-[11px] text-[var(--color-muted-foreground)]">
          <EntityStatusBadge tone={archived ? "default" : "success"}>
            {t(STATUS_KEY[conversation.status])}
          </EntityStatusBadge>
          <span className="truncate">{t("list.messages", { count: conversation.messageCount })}</span>
          <span className="ml-auto shrink-0">
            {formatRelative(conversation.updatedAtUtc ?? conversation.createdAtUtc)}
          </span>
        </span>
      </button>

      {(canUpdate || canDelete) && (
        <DropdownMenu>
          <DropdownMenuTrigger asChild>
            <Button
              variant="ghost"
              size="icon-xs"
              aria-label={t("list.rowMenu")}
              title={t("list.rowMenu")}
            >
              <MoreHorizontal />
            </Button>
          </DropdownMenuTrigger>
          <DropdownMenuContent align="end">
            {canUpdate && (
              <DropdownMenuItem onSelect={() => onRename(conversation)}>
                <Pencil />
                {t("list.rename")}
              </DropdownMenuItem>
            )}
            {canUpdate && (
              <DropdownMenuItem onSelect={() => onToggleArchive(conversation)}>
                {archived ? <ArchiveRestore /> : <Archive />}
                {archived ? t("list.unarchive") : t("list.archive")}
              </DropdownMenuItem>
            )}
            {canUpdate && canDelete && <DropdownMenuSeparator />}
            {canDelete && (
              <DropdownMenuItem destructive onSelect={() => onDelete(conversation)}>
                <Trash2 />
                {t("list.delete")}
              </DropdownMenuItem>
            )}
          </DropdownMenuContent>
        </DropdownMenu>
      )}
    </li>
  );
}

// ───────────────────────────────────────────────────────────────────────
//  Chat pane — history, streaming answer, composer
// ───────────────────────────────────────────────────────────────────────

type ChatRow =
  | { key: string; kind: "text"; role: AiMessageRole; content: string; streaming?: boolean }
  | { key: string; kind: "tool"; name: string; args: string; result?: string }
  | {
      key: string;
      kind: "approval";
      interrupt: AguiInterrupt;
      toolName: string;
      args: Record<string, unknown>;
      decision?: { approved: boolean };
    };

/** Tool arguments arrive as a JSON string; a malformed one must not break the transcript. */
function parseArgs(raw: string | null | undefined): Record<string, unknown> {
  if (!raw) return {};
  try {
    const parsed: unknown = JSON.parse(raw);
    return parsed && typeof parsed === "object" ? (parsed as Record<string, unknown>) : {};
  } catch {
    return {};
  }
}

function ToolCallCard({ name, args, result }: { name: string; args: string; result?: string }) {
  const { t } = useTranslation("ai");
  return (
    <Card className="max-w-[85%]">
      <CardHeader className="pb-2">
        <CardTitle className="flex items-center gap-2 text-[12px]">
          <Badge variant="outline">{t("role.Tool")}</Badge>
          <span className="font-mono">{name}</span>
        </CardTitle>
      </CardHeader>
      <CardContent className="space-y-2 pt-0 text-[12px]">
        {args && (
          <details>
            <summary className="cursor-pointer opacity-70">{t("tool.arguments")}</summary>
            <pre className="mt-1 whitespace-pre-wrap break-words font-mono text-[11px]">{args}</pre>
          </details>
        )}
        {result !== undefined && (
          <p className="whitespace-pre-wrap break-words">
            <span className="font-semibold opacity-70">{t("tool.result")}: </span>
            {result}
          </p>
        )}
      </CardContent>
    </Card>
  );
}

function ApprovalCard({
  row,
  canApprove,
  busy,
  onResolve,
}: {
  row: Extract<ChatRow, { kind: "approval" }>;
  canApprove: boolean;
  busy: boolean;
  onResolve: (row: Extract<ChatRow, { kind: "approval" }>, approved: boolean) => void;
}) {
  const { t } = useTranslation("ai");
  const [confirmingDeny, setConfirmingDeny] = useState(false);
  return (
    <Card className="max-w-[85%] border-[var(--color-warning,#b45309)]">
      <CardHeader className="pb-2">
        <CardTitle className="flex items-center gap-2 text-[12px]">
          <Badge variant="outline">{t("role.ApprovalRequest")}</Badge>
          <span className="font-mono">{row.toolName}</span>
        </CardTitle>
      </CardHeader>
      <CardContent className="space-y-2 pt-0 text-[12px]">
        <p className="whitespace-pre-wrap break-words">{row.interrupt.message}</p>
        <pre className="whitespace-pre-wrap break-words rounded bg-[var(--color-muted)] p-2 font-mono text-[11px]">
          {JSON.stringify(row.args, null, 2)}
        </pre>
        {/* write_file creates a durable artifact, so the card shows what would be written. */}
        {row.decision ? (
          <p className="font-medium">
            {row.decision.approved ? t("approval.approved") : t("approval.denied")}
          </p>
        ) : canApprove ? (
          <div className="flex gap-2">
            <Button size="sm" disabled={busy} onClick={() => onResolve(row, true)}>
              {t("approval.approve")}
            </Button>
            <Button size="sm" variant="outline" disabled={busy} onClick={() => setConfirmingDeny(true)}>
              {t("approval.deny")}
            </Button>
          </div>
        ) : (
          <p className="opacity-70">{t("approval.noPermission")}</p>
        )}

        {/* Denying is irreversible for this run: the tool is told never to retry. Confirm first. */}
        {!row.decision && (
          <Dialog open={confirmingDeny} onOpenChange={setConfirmingDeny}>
            <DialogContent>
              <DialogHeader>
                <DialogTitle>{t("approval.denyTitle")}</DialogTitle>
                <DialogDescription>{t("approval.denyDescription", { tool: row.toolName })}</DialogDescription>
              </DialogHeader>
              <DialogFooter>
                <DialogClose asChild>
                  <Button type="button" variant="outline" disabled={busy}>
                    {t("approval.denyCancel")}
                  </Button>
                </DialogClose>
                <Button
                  type="button"
                  variant="destructive"
                  disabled={busy}
                  onClick={() => {
                    setConfirmingDeny(false);
                    onResolve(row, false);
                  }}
                >
                  {t("approval.denyConfirm")}
                </Button>
              </DialogFooter>
            </DialogContent>
          </Dialog>
        )}
      </CardContent>
    </Card>
  );
}

function ConversationPane({ conversationId }: { conversationId: string }) {
  const { t } = useTranslation("ai");
  const queryClient = useQueryClient();
  const { user, permissionsHydrated } = useAuth();
  const canSend = permissionsHydrated && (user?.permissions.includes(AI_SEND) ?? false);
  const canApprove = permissionsHydrated && (user?.permissions.includes(AI_APPROVE) ?? false);

  const conversationQuery = useQuery({
    queryKey: ["ai-conversation", conversationId],
    queryFn: () => getAiConversation(conversationId),
  });

  const approvalModeMutation = useMutation({
    mutationFn: (approvalMode: AiApprovalMode) =>
      setAiConversationApprovalMode(conversationId, approvalMode),
    onSuccess: (updated) => {
      queryClient.setQueryData(["ai-conversation", conversationId], updated);
      toast.success(t("chat.approvalMode.updated"));
    },
    onError: (error) => toast.error(describe(error)),
  });

  // The picker lists only what this user may use (server-filtered). The selection starts at the
  // conversation pin, then the marked default, then the first model; sending re-pins server-side.
  const modelsQuery = useQuery({ queryKey: ["ai-models"], queryFn: getAiModels });
  const models = modelsQuery.data ?? [];
  const [modelOverride, setModelOverride] = useState<string | null>(null);
  const selectedModel =
    modelOverride ??
    conversationQuery.data?.modelId ??
    models.find((m) => m.isDefault)?.id ??
    models[0]?.id ??
    null;

  // A referenced file is named in the message so the agent calls read_file with its id. The picker
  // only exists when the deployment actually has file tools; without a sandbox there is nothing to
  // attach and pretending otherwise would send the agent after a tool it does not have.
  const fileToolsEnabled = conversationQuery.data?.fileToolsEnabled ?? false;
  const [referencedFile, setReferencedFile] = useState<FileAssetDto | null>(null);
  const [pickerOpen, setPickerOpen] = useState(false);
  const filesQuery = useQuery({
    queryKey: ["ai-files"],
    queryFn: () => listMyFiles(1, 50),
    enabled: pickerOpen,
  });

  // Messages come back oldest first, so the newest turn is on the last page. Follow it until
  // the reader pages back through history on purpose; a completed turn returns to following.
  const lastPage = Math.max(
    1,
    Math.ceil((conversationQuery.data?.messageCount ?? 0) / MESSAGE_PAGE_SIZE),
  );
  const [pageOverride, setPageOverride] = useState<number | null>(null);
  const pageNumber = pageOverride ?? lastPage;

  const messagesQuery = useQuery({
    queryKey: ["ai-messages", conversationId, { pageNumber }],
    queryFn: () => listAiMessages(conversationId, { pageNumber, pageSize: MESSAGE_PAGE_SIZE }),
    enabled: conversationQuery.isSuccess,
    placeholderData: keepPreviousData,
  });

  const [draft, setDraft] = useState("");
  const [sentPrompt, setSentPrompt] = useState<string | null>(null);
  const [runState, dispatch] = useReducer(agentRunReducer, initialAgentRunState);
  const abortRef = useRef<AbortController | null>(null);

  // Navigating away or switching conversation closes the stream. The backend persists the
  // partial answer and the spend it already produced, so nothing is lost by not letting it finish.
  useEffect(() => () => abortRef.current?.abort(), []);

  const sendMutation = useMutation({
    mutationFn: ({ input, signal }: { input: RunAgentInput; signal: AbortSignal }) =>
      runAiAgent(input, {
        signal,
        onEvent: (event) => dispatch({ kind: "event", event }),
      }),
    onMutate: ({ input }) => {
      setSentPrompt(input.messages[0]?.content ?? null);
      dispatch({ kind: "start" });
    },
    onError: (error, { signal }) => {
      // Stop is the user's choice, not a failure — the partial answer is re-read below.
      if (!signal.aborted) dispatch({ kind: "fail", message: describe(error) });
    },
    onSettled: async () => {
      abortRef.current = null;
      setPageOverride(null);
      // Re-read the persisted turn before dropping the local echo, so the answer never blinks
      // out between the stream ending and the refetch landing. The conversation goes first:
      // its messageCount is what decides which page of messages holds the new turn.
      await queryClient.invalidateQueries({ queryKey: ["ai-conversation", conversationId] });
      await queryClient.invalidateQueries({ queryKey: ["ai-messages", conversationId] });
      setSentPrompt(null);
      dispatch({ kind: "settled" });
      void queryClient.invalidateQueries({ queryKey: ["ai-conversations"] });
    },
  });

  const startRun = (input: RunAgentInput) => {
    const controller = new AbortController();
    abortRef.current = controller;
    sendMutation.mutate({ input, signal: controller.signal });
  };

  const rows = useMemo<ChatRow[]>(() => {
    const liveInterruptIds = new Set(runState.interrupts.map((i) => i.id));
    const liveToolIds = new Set(runState.tools.map((t) => t.id));
    const approvalDecisions = new Map<string, { approved: boolean }>();
    const loaded: ChatRow[] = [];

    for (const m of messagesQuery.data?.items ?? []) {
      if (m.role !== "Tool" || !m.toolCallId || !m.payload) continue;
      const payload = parseArgs(m.payload);
      if (payload.kind === "approvalResponse" && typeof payload.approved === "boolean") {
        approvalDecisions.set(m.toolCallId, { approved: payload.approved });
      }
    }

    for (const m of messagesQuery.data?.items ?? []) {
      if (m.role === "ApprovalRequest" && m.payload) {
        const payload = parseArgs(m.payload);
        const interruptId = typeof payload.interruptId === "string" ? payload.interruptId : m.id;
        // The live interrupt already renders a card; do not show the persisted row twice.
        if (liveInterruptIds.has(interruptId)) continue;
        loaded.push({
          key: m.id,
          kind: "approval",
          interrupt: {
            id: interruptId,
            reason: "tool_call",
            message: m.content,
            toolCallId: m.toolCallId ?? "",
          },
          toolName: m.toolName ?? "tool",
          args: parseArgs(typeof payload.arguments === "string" ? payload.arguments : JSON.stringify(payload.arguments ?? {})),
          decision: m.toolCallId ? approvalDecisions.get(m.toolCallId) : undefined,
        });
      } else if (m.role === "Tool" && m.toolName) {
        // The live card for this call is still on screen (it survives settling while an approval is
        // pending), so do not render the persisted row twice.
        if (m.toolCallId && liveToolIds.has(m.toolCallId)) continue;
        loaded.push({ key: m.id, kind: "tool", name: m.toolName, args: m.content, result: undefined });
      } else {
        loaded.push({ key: m.id, kind: "text", role: m.role, content: m.content });
      }
    }

    // The prompt and its answer are persisted server-side; show them locally until the
    // refetch in onSettled replaces them with the stored rows.
    if (sentPrompt !== null) {
      loaded.push({ key: "pending-user", kind: "text", role: "User", content: sentPrompt });
    }

    for (const text of runState.texts) {
      loaded.push({ key: `live-${text.id}`, kind: "text", role: "Assistant", content: text.text, streaming: true });
    }

    for (const tool of runState.tools) {
      loaded.push({ key: `live-tool-${tool.id}`, kind: "tool", name: tool.name, args: tool.args, result: tool.result });
    }

    for (const interrupt of runState.interrupts) {
      const tool = runState.tools.find((x) => x.id === interrupt.toolCallId);
      loaded.push({
        key: `live-approval-${interrupt.id}`,
        kind: "approval",
        interrupt,
        toolName: tool?.name ?? "tool",
        args: parseArgs(tool?.args),
      });
    }

    return loaded;
  }, [messagesQuery.data, sentPrompt, runState]);

  const scrollRef = useRef<HTMLDivElement | null>(null);
  // React Compiler reports `incompatible-library` here and skips memoizing this component:
  // TanStack Virtual returns fresh functions each render, which is exactly what a virtualised
  // list needs. The same call in pages/chat/message-list.tsx sits inside forwardRef, which the
  // compiler skips outright, so the warning only surfaces on this plain component.
  const virtualizer = useVirtualizer({
    count: rows.length,
    getScrollElement: () => scrollRef.current,
    estimateSize: () => 96,
    overscan: 6,
  });

  // Land on the newest turn when the pane opens, then stay pinned while the answer streams —
  // but leave a reader who scrolled up to re-read history alone.
  const landedRef = useRef(false);
  useEffect(() => {
    const el = scrollRef.current;
    if (!el || rows.length === 0) return;
    const nearBottom = el.scrollHeight - el.scrollTop - el.clientHeight < 240;
    if (!landedRef.current || nearBottom) {
      landedRef.current = true;
      virtualizer.scrollToIndex(rows.length - 1, { align: "end" });
    }
  }, [rows.length, runState, virtualizer]);

  const onSubmit = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    const content = draft.trim();
    if (!content || !canSend || sendMutation.isPending) return;
    // The reference travels as text because AG-UI run input has no attachment slot; read_file takes
    // the id, so name it exactly and let the agent decide whether the turn needs it.
    const message = referencedFile
      ? `[file: ${referencedFile.id} "${referencedFile.originalFileName}"]\n${content}`
      : content;
    setDraft("");
    setReferencedFile(null);
    // Per-call data rides through mutate(arg), so two rapid sends can never share a controller.
    startRun(newRunInput(conversationId, message, selectedModel));
  };

  const resolveApproval = (row: Extract<ChatRow, { kind: "approval" }>, approved: boolean) => {
    if (!canApprove || sendMutation.isPending) return;
    const input = newRunInput(conversationId, "");
    input.messages = [];
    input.resume = [approvalResume(row.interrupt, row.toolName, row.args, approved)];
    startRun(input);
  };

  if (conversationQuery.isError) {
    return <ErrorBand message={describe(conversationQuery.error)} />;
  }

  const conversation = conversationQuery.data;
  if (!conversation) {
    return (
      <div className="rounded-xl border border-[var(--color-border)] bg-[var(--color-card)] p-4 shadow-xs">
        <Skeleton className="h-5 w-48" />
        <Skeleton className="mt-4 h-64 w-full rounded-lg" />
      </div>
    );
  }

  return (
    <section className="flex min-w-0 flex-col overflow-hidden rounded-xl border border-[var(--color-border)] bg-[var(--color-card)] shadow-xs">
      <header className="flex items-center gap-2 border-b border-[var(--color-border)] px-4 py-3">
        <Sparkles className="size-4 shrink-0 text-[var(--color-primary)]" />
        <h2 className="min-w-0 flex-1 truncate font-display text-[14px] font-semibold tracking-tight text-[var(--color-foreground)]">
          {conversation.title || t("list.untitled")}
        </h2>
        {models.length > 0 && (
          <Combobox
            label={t("chat.model.label")}
            value={selectedModel}
            onChange={setModelOverride}
            options={models.map((m) => ({
              value: m.id,
              label: m.displayName,
              hint: m.isDefault ? t("chat.model.defaultHint") : undefined,
            }))}
            placeholder={t("chat.model.placeholder")}
            variant="filter"
            align="end"
            disabled={sendMutation.isPending}
          />
        )}
        <Combobox
          label={t("chat.approvalMode.label")}
          value={conversation.approvalMode}
          onChange={(value) => approvalModeMutation.mutate(value as AiApprovalMode)}
          options={[
            {
              value: "AskEveryTime",
              label: t("chat.approvalMode.ask"),
              hint: t("chat.approvalMode.askHint"),
            },
            {
              value: "AutoApprove",
              label: t("chat.approvalMode.auto"),
              hint: t("chat.approvalMode.autoHint"),
            },
          ]}
          placeholder={t("chat.approvalMode.placeholder")}
          variant="filter"
          align="end"
          disabled={!canSend || sendMutation.isPending || approvalModeMutation.isPending}
        />
        <EntityStatusBadge tone={conversation.status === "Active" ? "success" : "default"}>
          {t(STATUS_KEY[conversation.status])}
        </EntityStatusBadge>
      </header>

      {messagesQuery.isLoading ? (
        <p className="px-4 py-16 text-center text-[12px] text-[var(--color-muted-foreground)]">
          {t("chat.loadingMessages")}
        </p>
      ) : rows.length === 0 ? (
        <EntityEmpty icon={Sparkles} title={t("chat.emptyTitle")} body={t("chat.emptyBody")} />
      ) : (
        <div
          ref={scrollRef}
          role="log"
          aria-live="polite"
          aria-relevant="additions"
          aria-label={t("chat.logAria")}
          className="h-[26rem] overflow-y-auto px-4 py-3"
        >
          {/* Live-only: a plain answer's reasoning is never persisted, so a reload cannot bring it
              back. Collapsed once there is a lot of it — the reader usually wants the answer. */}
          {runState.reasoning.length > 0 && (
            <details
              open
              className="mb-3 rounded-lg border border-dashed border-[var(--color-border)] px-3 py-2"
            >
              <summary className="cursor-pointer text-[10px] font-semibold uppercase tracking-wider text-[var(--color-muted-foreground)]">
                {t("chat.reasoning")}
              </summary>
              <p className="mt-1 whitespace-pre-wrap break-words text-[11px] leading-relaxed text-[var(--color-muted-foreground)]">
                {runState.reasoning.map((r) => r.text).join("")}
              </p>
            </details>
          )}

          <div style={{ height: virtualizer.getTotalSize(), position: "relative" }}>
            {virtualizer.getVirtualItems().map((virtualRow) => {
              const row = rows[virtualRow.index];
              if (!row) return null;
              return (
                <div
                  key={row.key}
                  data-index={virtualRow.index}
                  ref={virtualizer.measureElement}
                  className="pb-3"
                  style={{
                    position: "absolute",
                    top: 0,
                    left: 0,
                    right: 0,
                    transform: `translateY(${virtualRow.start}px)`,
                  }}
                >
                  {row.kind === "text" ? (
                    <div className={cn("flex", row.role === "User" ? "justify-end" : "justify-start")}>
                      <div
                        className={cn(
                          "max-w-[85%] rounded-xl px-3 py-2 text-[13px] leading-relaxed",
                          row.role === "User"
                            ? "bg-[var(--color-primary)] text-[var(--color-primary-foreground)]"
                            : "bg-[var(--color-muted)] text-[var(--color-foreground)]",
                        )}
                      >
                        <span className="mb-1 block text-[10px] font-semibold uppercase tracking-wider opacity-70">
                          {t(ROLE_KEY[row.role])}
                        </span>
                        <p className="whitespace-pre-wrap break-words">
                          {row.content || (row.streaming ? t("chat.thinking") : "")}
                        </p>
                      </div>
                    </div>
                  ) : row.kind === "tool" ? (
                    <ToolCallCard name={row.name} args={row.args} result={row.result} />
                  ) : (
                    <ApprovalCard
                      row={row}
                      canApprove={canApprove}
                      busy={sendMutation.isPending}
                      onResolve={resolveApproval}
                    />
                  )}
                </div>
              );
            })}
          </div>
        </div>
      )}

      {messagesQuery.isError && (
        <div className="px-4 pb-3">
          <ErrorBand message={describe(messagesQuery.error)} />
        </div>
      )}
      {(runState.error || runState.errorCode) && (
        <div className="px-4 pb-3">
          <ErrorBand message={runState.errorCode ? t("chat.empty_response") : (runState.error ?? "")} />
        </div>
      )}

      <form onSubmit={onSubmit} className="border-t border-[var(--color-border)] p-3">
        {canSend ? (
          <div className="flex flex-col gap-2">
            {referencedFile && (
              <div className="flex items-center gap-2">
                <span className="inline-flex items-center gap-1.5 rounded-md border border-[var(--color-border)] px-2 py-1 text-[12px]">
                  <Paperclip className="size-3" />
                  {referencedFile.originalFileName}
                  <button
                    type="button"
                    onClick={() => setReferencedFile(null)}
                    aria-label={t("chat.detachFile")}
                    title={t("chat.detachFile")}
                    className="rounded p-0.5 hover:bg-[var(--color-accent)]"
                  >
                    <X className="size-3" />
                  </button>
                </span>
              </div>
            )}
            {(() => {
              // The strip replaces the old all-or-nothing notice: the reader needs to know whether a
              // file operation is instant or costs a few seconds, and why. Resuming is derived from
              // the live run rather than sent by the server — see sandbox-strip.ts.
              const shown = sandboxStripState(conversation?.sandboxStatus ?? "Off", runState);
              return (
                <div className="flex items-start gap-2 text-[12px] leading-relaxed text-[var(--color-muted-foreground)]">
                  <Badge variant={SANDBOX_VARIANT[shown]}>{t(SANDBOX_LABEL[shown])}</Badge>
                  <span>{t(SANDBOX_HINT[shown])}</span>
                </div>
              );
            })()}
            <div className="flex items-end gap-2">
            {fileToolsEnabled && (
              <Button
                type="button"
                variant="outline"
                size="icon"
                onClick={() => setPickerOpen(true)}
                disabled={sendMutation.isPending}
                aria-label={t("chat.attachFile")}
                title={t("chat.attachFile")}
              >
                <Paperclip className="size-4" />
              </Button>
            )}
            <textarea
              value={draft}
              onChange={(e) => setDraft(e.target.value)}
              onKeyDown={(e) => {
                if (e.key === "Enter" && !e.shiftKey) {
                  e.preventDefault();
                  e.currentTarget.form?.requestSubmit();
                }
              }}
              rows={2}
              maxLength={8000}
              disabled={sendMutation.isPending}
              placeholder={t("chat.composerPlaceholder")}
              aria-label={t("chat.composerLabel")}
              className={cn(
                "flex max-h-40 min-h-[2.5rem] w-full resize-y rounded-lg border border-[var(--color-input)] bg-transparent px-3 py-2 text-sm shadow-xs",
                "placeholder:text-[var(--color-muted-foreground)]",
                "focus-visible:border-[var(--color-ring)] focus-visible:outline-none focus-visible:ring-[3px] focus-visible:ring-[oklch(from_var(--color-ring)_l_c_h_/_0.5)]",
                "disabled:cursor-not-allowed disabled:opacity-50",
              )}
            />
            {sendMutation.isPending ? (
              <Button
                type="button"
                variant="outline"
                size="icon"
                onClick={() => abortRef.current?.abort()}
                aria-label={t("chat.stop")}
                title={t("chat.stop")}
              >
                <Square className="size-4" />
              </Button>
            ) : (
              <Button
                type="submit"
                size="icon"
                disabled={!draft.trim()}
                aria-label={t("chat.send")}
                title={t("chat.send")}
              >
                <Send className="size-4" />
              </Button>
            )}
            </div>
          </div>
        ) : (
          <p className="text-[12px] leading-relaxed text-[var(--color-muted-foreground)]">
            <span className="font-semibold text-[var(--color-foreground)]">
              {t("chat.noSendTitle")}
            </span>{" "}
            {t("chat.noSendBody")}
          </p>
        )}
      </form>

      <Dialog open={pickerOpen} onOpenChange={setPickerOpen}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>{t("chat.pickerTitle")}</DialogTitle>
            <DialogDescription>{t("chat.pickerDescription")}</DialogDescription>
          </DialogHeader>
          <DialogBody>
            {filesQuery.isLoading && <Skeleton className="h-20 w-full" />}
            {filesQuery.isError && <ErrorBand message={describe(filesQuery.error)} />}
            <ul className="flex max-h-72 flex-col gap-1 overflow-y-auto">
              {(filesQuery.data ?? []).map((file) => (
                <li key={file.id}>
                  <button
                    type="button"
                    onClick={() => {
                      setReferencedFile(file);
                      setPickerOpen(false);
                    }}
                    className="flex w-full items-center justify-between rounded-md border border-[var(--color-border)] px-3 py-2 text-left text-sm hover:bg-[var(--color-accent)]"
                  >
                    <span className="truncate">{file.originalFileName}</span>
                    <span className="text-[11px] text-[var(--color-muted-foreground)]">
                      {file.contentType}
                    </span>
                  </button>
                </li>
              ))}
              {filesQuery.isSuccess && (filesQuery.data ?? []).length === 0 && (
                <li className="text-[12px] text-[var(--color-muted-foreground)]">
                  {t("chat.pickerEmpty")}
                </li>
              )}
            </ul>
          </DialogBody>
          <DialogFooter>
            <DialogClose asChild>
              <Button type="button" variant="outline">
                {t("chat.pickerCancel")}
              </Button>
            </DialogClose>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </section>
  );
}

// ───────────────────────────────────────────────────────────────────────
//  Token usage — optional, gated on Permissions.Ai.Usage
// ───────────────────────────────────────────────────────────────────────

function UsagePanel() {
  const { t } = useTranslation("ai");
  const { user, permissionsHydrated } = useAuth();
  // Mounts beside the page's own list rather than behind its nav gate, so it must not poll
  // (and 403) for a user who was never granted Usage.
  const canUsage = permissionsHydrated && (user?.permissions.includes(AI_USAGE) ?? false);
  const query = useQuery({
    queryKey: ["ai-usage", { days: USAGE_WINDOW_DAYS }],
    // The window is computed when the query runs, not during render.
    queryFn: () =>
      getAiUsage({
        fromUtc: new Date(Date.now() - USAGE_WINDOW_DAYS * 24 * 60 * 60 * 1000).toISOString(),
      }),
    enabled: canUsage,
  });

  if (!canUsage) return null;

  const usage = query.data;
  const hasUsage = usage !== undefined && usage.totalInputTokens + usage.totalOutputTokens > 0;

  return (
    <div className="rounded-xl border border-[var(--color-border)] bg-[var(--color-card)] p-3 shadow-xs">
      <p className="text-[11px] font-semibold uppercase tracking-wider text-[var(--color-muted-foreground)]">
        {t("usage.title")}
      </p>
      {query.isLoading ? (
        <Skeleton className="mt-2 h-9 w-full" />
      ) : hasUsage ? (
        <dl className="mt-2 grid grid-cols-3 gap-2">
          <UsageStat label={t("usage.input")} value={usage.totalInputTokens} />
          <UsageStat label={t("usage.output")} value={usage.totalOutputTokens} />
          <UsageStat label={t("usage.cached")} value={usage.totalCachedReadTokens} />
        </dl>
      ) : (
        <p className="mt-1 text-[12px] text-[var(--color-muted-foreground)]">{t("usage.empty")}</p>
      )}
    </div>
  );
}

function UsageStat({ label, value }: { label: string; value: number }) {
  return (
    <div className="min-w-0">
      <dt className="truncate text-[10px] uppercase tracking-wider text-[var(--color-muted-foreground)]">
        {label}
      </dt>
      <dd className="font-mono text-[13px] tabular-nums text-[var(--color-foreground)]">
        {formatNumber(value)}
      </dd>
    </div>
  );
}

// ───────────────────────────────────────────────────────────────────────
//  Editors
// ───────────────────────────────────────────────────────────────────────

function RenameDialog({
  conversation,
  pending,
  onClose,
  onSave,
}: {
  conversation: AiConversationDto | null;
  pending: boolean;
  onClose: () => void;
  onSave: (title: string) => void;
}) {
  const { t } = useTranslation("ai");
  const [title, setTitle] = useState("");

  // Seed the field from whichever conversation opened the dialog — adjusted during render
  // against the previous id rather than in an effect.
  const id = conversation?.id ?? null;
  const [prevId, setPrevId] = useState<string | null>(null);
  if (prevId !== id) {
    setPrevId(id);
    setTitle(conversation?.title ?? "");
  }

  return (
    <Dialog open={conversation !== null} onOpenChange={(open) => !open && onClose()}>
      <DialogContent>
        <form
          onSubmit={(e) => {
            e.preventDefault();
            if (title.trim()) onSave(title.trim());
          }}
        >
          <DialogHeader>
            <DialogTitle>{t("rename.title")}</DialogTitle>
            <DialogDescription>{t("rename.description")}</DialogDescription>
          </DialogHeader>
          <DialogBody>
            <Field id="ai-conversation-title" label={t("rename.label")} required>
              <Input
                id="ai-conversation-title"
                value={title}
                onChange={(e) => setTitle(e.target.value)}
                placeholder={t("rename.placeholder")}
                maxLength={200}
                autoFocus
                required
              />
            </Field>
          </DialogBody>
          <DialogFooter>
            <DialogClose asChild>
              <Button type="button" variant="outline" disabled={pending}>
                {t("rename.cancel")}
              </Button>
            </DialogClose>
            <Button type="submit" disabled={!title.trim() || pending}>
              {t("rename.save")}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}

function DeleteDialog({
  conversation,
  pending,
  onClose,
  onConfirm,
}: {
  conversation: AiConversationDto | null;
  pending: boolean;
  onClose: () => void;
  onConfirm: () => void;
}) {
  const { t } = useTranslation("ai");
  return (
    <Dialog open={conversation !== null} onOpenChange={(open) => !open && onClose()}>
      <DialogContent>
        <DialogHeader>
          <DialogTitle>{t("delete.title")}</DialogTitle>
          <DialogDescription>
            {t("delete.description", { title: conversation?.title ?? "" })}
          </DialogDescription>
        </DialogHeader>
        <DialogFooter>
          <DialogClose asChild>
            <Button type="button" variant="outline" disabled={pending}>
              {t("delete.cancel")}
            </Button>
          </DialogClose>
          <Button type="button" variant="destructive" disabled={pending} onClick={onConfirm}>
            {t("delete.confirm")}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}

// ───────────────────────────────────────────────────────────────────────
//  Sandbox capability picture — operator-facing, gated on Permissions.Ai.Monitor
//
//  The point is the three-state verdict. A capability the vendor has not documented is shown as
//  unknown, not as working, so a backend switch is judged on differences rather than on hope.
// ───────────────────────────────────────────────────────────────────────

function SandboxPanel() {
  const { t } = useTranslation("ai");
  const { user, permissionsHydrated } = useAuth();
  const canMonitor = permissionsHydrated && (user?.permissions.includes(AI_MONITOR) ?? false);

  const status = useQuery({
    queryKey: ["ai-sandbox"],
    queryFn: getAiSandboxStatus,
    enabled: canMonitor,
  });

  const probe = useMutation({
    mutationFn: (signal?: AbortSignal) => probeAiSandbox(signal),
  });

  if (!canMonitor) return null;

  const sandbox = status.data;
  const items = sandbox?.capabilities.items ?? [];

  return (
    <section className="mt-3 rounded-xl border border-[var(--color-border)] bg-[var(--color-card)] p-4 shadow-xs">
      <h2 className="text-sm font-semibold">{t("sandbox.title")}</h2>

      {!sandbox?.configured && (
        <p className="mt-2 text-[12px] text-[var(--color-muted-foreground)]">{t("sandbox.notConfigured")}</p>
      )}

      {sandbox?.configured && (
        <>
          <dl className="mt-2 grid grid-cols-2 gap-x-4 gap-y-1 text-[12px]">
            <dt className="text-[var(--color-muted-foreground)]">{t("sandbox.backend")}</dt>
            <dd>{sandbox.backend}</dd>
            <dt className="text-[var(--color-muted-foreground)]">{t("sandbox.domain")}</dt>
            <dd className="truncate">{sandbox.domain}</dd>
            <dt className="text-[var(--color-muted-foreground)]">{t("sandbox.template")}</dt>
            <dd className="truncate">{sandbox.template}</dd>
            <dt className="text-[var(--color-muted-foreground)]">{t("sandbox.maxTimeout")}</dt>
            <dd>{sandbox.capabilities.maxTimeoutSeconds ?? t("sandbox.unpublished")}</dd>
          </dl>

          <ul className="mt-3 flex flex-col gap-1">
            {items.map((item) => (
              <li key={item.name} className="flex items-center gap-2 text-[12px]">
                <Badge variant={SUPPORT_VARIANT[item.support]}>
                  {t(SUPPORT_LABEL[item.support])}
                </Badge>
                <span>
                  {CAPABILITY_LABEL[item.name] ? t(CAPABILITY_LABEL[item.name]) : item.name}
                </span>
                <span className="text-[var(--color-muted-foreground)]">
                  {t(SUPPORT_CONSEQUENCE[item.support])}
                </span>
              </li>
            ))}
          </ul>

          <Button
            type="button"
            variant="outline"
            size="sm"
            className="mt-3"
            disabled={probe.isPending}
            onClick={() => probe.mutate(undefined)}
          >
            {probe.isPending ? t("sandbox.probing") : t("sandbox.probe")}
          </Button>

          {probe.isError && <ErrorBand message={describe(probe.error)} />}

          {probe.data && (
            <div className="mt-3 rounded-md border border-[var(--color-border)] p-2">
              <p className="text-[12px] font-semibold">
                {t(PROBE_STATUS[probe.data.status])}
              </p>
              <ul className="mt-1 flex flex-col gap-0.5">
                {probe.data.diagnostics.map((line) => (
                  <li key={line} className="text-[11px] text-[var(--color-muted-foreground)]">{line}</li>
                ))}
              </ul>
              {probe.data.gaps.length > 0 && (
                <p className="mt-2 text-[11px]">
                  {t("sandbox.gaps", { count: probe.data.gaps.length })}
                </p>
              )}
            </div>
          )}
        </>
      )}
    </section>
  );
}
