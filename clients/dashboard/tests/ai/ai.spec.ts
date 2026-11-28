import { expect, test } from "@playwright/test";
import { mockJsonResponse } from "../helpers/api-mocks";
import { seedAuthedSession, TEST_USER } from "../helpers/auth-seed";
import { installShellMocks, paged, SHELL_PERMISSIONS } from "../helpers/shell-mocks";

// /ai is master-detail: a conversation list beside a chat pane. These two specs cover the read
// path and the create call only — the streaming turn (POST …/messages → text/event-stream) is
// deliberately not driven here, since installShellMocks aborts the shell's SSE transports and
// a mocked stream would assert the mock rather than the behaviour.

const AI_VIEW = "Permissions.Ai.View";
const AI_CREATE = "Permissions.Ai.Create";
const AI_UPDATE = "Permissions.Ai.Update";
const AI_SEND = "Permissions.Ai.Send";
const AI_APPROVE = "Permissions.Ai.Approve";
const AI_MONITOR = "Permissions.Ai.Monitor";

const CONVERSATION = {
  id: "c-1",
  title: "Quarter-end reporting",
  status: "Active",
  createdByUserId: "u-test-1",
  createdAtUtc: new Date(Date.now() - 60_000).toISOString(),
  updatedAtUtc: null,
  messageCount: 0,
  modelId: null,
  approvalMode: "AskEveryTime",
  fileToolsEnabled: true,
  sandboxStatus: "Ready",
};

const NEW_ID = "c-2";

const MODELS = [
  { id: "model-a", displayName: "Model A", capabilities: ["streaming"], isDefault: true },
  { id: "model-b", displayName: "Model B", capabilities: ["streaming"], isDefault: false },
];

const APPROVAL_REQUEST = {
  id: "m-approval",
  conversationId: "c-1",
  role: "ApprovalRequest",
  content: "Approval required for tool call: write_file",
  inputTokens: 0,
  outputTokens: 0,
  createdAtUtc: new Date().toISOString(),
  toolName: "write_file",
  toolCallId: "call-1",
  payload: JSON.stringify({
    kind: "approvalRequest",
    interruptId: "ficc_call-1",
    toolCallId: "call-1",
    arguments: { path: "a.txt" },
  }),
};

function approvalResponse(approved: boolean) {
  return {
    id: "m-decision",
    conversationId: "c-1",
    role: "Tool",
    content: `Approval ${approved ? "granted" : "denied"}: write_file`,
    inputTokens: 0,
    outputTokens: 0,
    createdAtUtc: new Date().toISOString(),
    toolName: "write_file",
    toolCallId: "call-1",
    payload: JSON.stringify({ kind: "approvalResponse", approved, reason: null }),
  };
}

test.describe("ai assistant (/ai)", () => {
  test.beforeEach(async ({ page }) => {
    await seedAuthedSession(page, TEST_USER);
    await installShellMocks(page);
    // View is basic, Create/Send are explicit grants — re-mock after the shell defaults so the
    // nav entry and the page's controls appear.
    await mockJsonResponse(page, "**/api/v1/identity/permissions", [
      ...SHELL_PERMISSIONS,
      AI_VIEW,
      AI_CREATE,
      AI_UPDATE,
      AI_SEND,
      AI_APPROVE,
      AI_MONITOR,
    ]);
    // Broad glob first, per-conversation reads after it (Playwright matches most-recent first).
    await mockJsonResponse(page, "**/api/v1/ai/conversations**", paged([CONVERSATION]));
    await mockJsonResponse(page, "**/api/v1/ai/conversations/c-1", CONVERSATION);
    await mockJsonResponse(page, "**/api/v1/ai/conversations/c-1/messages**", paged([]));
    await mockJsonResponse(page, "**/api/v1/ai/models", MODELS);
    await mockJsonResponse(page, "**/api/v1/ai/sandbox", {
      configured: true,
      backend: "agsx",
      domain: "ap-guangzhou.tencentags.com",
      apiUrl: "https://api.ap-guangzhou.tencentags.com",
      template: "code-test",
      capabilities: {
        items: [],
        maxConcurrentInstances: 50,
        maxTimeoutSeconds: 300,
      },
    });
  });

  test("renders the mocked conversation list and opens the selected conversation", async ({ page }) => {
    await page.goto("/ai");

    await expect(page.getByRole("heading", { name: "AI assistant", level: 1 })).toBeVisible();
    const row = page.getByRole("button", { name: "Open Quarter-end reporting" });
    await expect(row).toBeVisible();

    await row.click();

    await expect(
      page.getByRole("heading", { name: "Quarter-end reporting", level: 2 }),
    ).toBeVisible();
    await expect(page.getByRole("heading", { name: "No messages yet" })).toBeVisible();
    // Send was granted, so the composer is live rather than the read-only notice.
    await expect(page.getByRole("textbox", { name: "Message" })).toBeEnabled();
    await expect(page.getByText("Read-only access")).toHaveCount(0);
  });

  test("creating a conversation POSTs to the AI endpoint and selects the returned id", async ({ page }) => {
    // 201 with a bare JSON string carrying the new Guid. mockJsonResponse sends a string body
    // verbatim, so hand it the JSON document itself. Registered last so it wins for POST; a GET
    // falls through to the list mock above.
    await mockJsonResponse(page, "**/api/v1/ai/conversations**", JSON.stringify(NEW_ID), {
      method: "POST",
      status: 201,
    });
    await mockJsonResponse(page, "**/api/v1/ai/conversations/c-2", {
      ...CONVERSATION,
      id: NEW_ID,
      title: "",
    });
    await mockJsonResponse(page, "**/api/v1/ai/conversations/c-2/messages**", paged([]));

    const created = page.waitForRequest(
      (r) => r.method() === "POST" && new URL(r.url()).pathname === "/api/v1/ai/conversations",
    );

    await page.goto("/ai");
    await page.getByRole("button", { name: "New conversation" }).click();

    const request = await created;
    expect(request.postDataJSON()).toEqual({ title: null, approvalMode: "AskEveryTime" });
    expect(request.headers()["accept-language"]).toBeTruthy();

    // The id from the response becomes the open conversation; its empty title falls back.
    await expect(
      page.getByRole("heading", { name: "Untitled conversation", level: 2 }),
    ).toBeVisible();
    await expect(page.getByText("Conversation started.")).toBeVisible();
  });

  test("model picker starts at the default and sends the chosen modelId in the run input", async ({ page }) => {
    // The request body is the contract under test. The stream is a minimal RUN_FINISHED so the
    // run settles. Registered after the beforeEach GET mocks so this POST wins.
    const turn = page.waitForRequest(
      (r) => r.method() === "POST" && new URL(r.url()).pathname === "/api/v1/ai/agent",
    );
    await page.route("**/api/v1/ai/agent", async (route) => {
      if (route.request().method() !== "POST") {
        await route.fallback();
        return;
      }
      await route.fulfill({
        status: 200,
        headers: { "Content-Type": "text/event-stream" },
        body: 'data: {"type":"TEXT_MESSAGE_CONTENT","messageId":"m1","delta":"done"}\n\ndata: {"type":"RUN_FINISHED","threadId":"c-1","runId":"r1","outcome":{"type":"success"}}\n\n',
      });
    });

    await page.goto("/ai");
    await page.getByRole("button", { name: "Open Quarter-end reporting" }).click();

    const picker = page.getByRole("button", { name: "Model", exact: true });
    await expect(picker).toBeVisible();
    // The filter trigger renders its label uppercased ("MODEL: MODEL A").
    await expect(picker).toContainText(/Model A/i);

    await picker.click();
    await page.getByRole("menuitemradio", { name: /Model B/i }).click();
    await expect(picker).toContainText(/Model B/i);

    await page.getByRole("textbox", { name: "Message" }).fill("hi");
    await page.getByRole("button", { name: "Send" }).click();

    const request = await turn;
    const body = request.postDataJSON() as { threadId: string; modelId: string; messages: { role: string; content: string }[] };
    expect(body.threadId).toBe("c-1");
    expect(body.modelId).toBe("model-b");
    expect(body.messages).toEqual([{ id: expect.any(String), role: "user", content: "hi" }]);
    // Load-bearing: without this Accept header AuditHttpMiddleware buffers the whole stream.
    expect(request.headers()["accept"]).toBe("text/event-stream");
  });

  test("approval mode picker persists the conversation setting", async ({ page }) => {
    await mockJsonResponse(page, "**/api/v1/identity/permissions", [
      ...SHELL_PERMISSIONS,
      AI_VIEW,
      AI_CREATE,
      AI_SEND,
      AI_APPROVE,
      AI_MONITOR,
    ]);
    const updated = { ...CONVERSATION, approvalMode: "AutoApprove" };
    await mockJsonResponse(page, "**/api/v1/ai/conversations/c-1/approval-mode", updated, { method: "PUT" });
    const changed = page.waitForRequest(
      (r) => r.method() === "PUT" && new URL(r.url()).pathname === "/api/v1/ai/conversations/c-1/approval-mode",
    );

    await page.goto("/ai");
    await page.getByRole("button", { name: "Open Quarter-end reporting" }).click();

    const picker = page.getByRole("button", { name: /Approvals/i });
    await expect(picker).toContainText(/Ask every time/i);
    await picker.click();
    await page.getByRole("menuitemradio", { name: /Auto approve/i }).click();

    expect((await changed).postDataJSON()).toEqual({ approvalMode: "AutoApprove" });
    await expect(page.getByText("Approval mode updated.")).toBeVisible();
    await expect(picker).toContainText(/Auto approve/i);
  });

  test("an empty successful finish keeps a visible error after settling", async ({ page }) => {
    await page.route("**/api/v1/ai/agent", async (route) => {
      if (route.request().method() !== "POST") {
        await route.fallback();
        return;
      }
      await route.fulfill({
        status: 200,
        headers: { "Content-Type": "text/event-stream" },
        body: 'data: {"type":"RUN_FINISHED","threadId":"c-1","runId":"r1","outcome":{"type":"success"}}\n\n',
      });
    });

    await page.goto("/ai");
    await page.getByRole("button", { name: "Open Quarter-end reporting" }).click();
    const settledReads = Promise.all([
      page.waitForRequest(
        (r) => r.method() === "GET" && new URL(r.url()).pathname === "/api/v1/ai/conversations/c-1",
      ),
      page.waitForRequest(
        (r) => r.method() === "GET" && new URL(r.url()).pathname === "/api/v1/ai/conversations/c-1/messages",
      ),
    ]);
    await page.getByRole("textbox", { name: "Message" }).fill("hi");
    await page.getByRole("button", { name: "Send" }).click();

    await settledReads;
    await expect(
      page.getByText("The assistant ended without a final response. Please try again or continue in a new message."),
    ).toBeVisible();
  });

  test("an interrupt outcome renders an approval card and approving sends a resume entry", async ({ page }) => {
    const messages = [APPROVAL_REQUEST];
    await page.route("**/api/v1/ai/conversations/c-1/messages**", async (route) => {
      if (route.request().method() !== "GET") {
        await route.fallback();
        return;
      }
      await route.fulfill({
        status: 200,
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(paged(messages)),
      });
    });
    await page.route("**/api/v1/ai/agent", async (route) => {
      if (route.request().method() !== "POST") {
        await route.fallback();
        return;
      }
      const body = route.request().postDataJSON() as { resume?: unknown[] };
      // First run suspends on an approval; the continuation finishes.
      const stream = body.resume
        ? 'data: {"type":"TEXT_MESSAGE_CONTENT","messageId":"m2","delta":"done"}\n\ndata: {"type":"RUN_FINISHED","threadId":"c-1","runId":"r2","outcome":{"type":"success"}}\n\n'
        : [
            'data: {"type":"TOOL_CALL_START","toolCallId":"call-1","toolCallName":"write_file"}',
            'data: {"type":"TOOL_CALL_ARGS","toolCallId":"call-1","delta":"{\\"path\\":\\"a.txt\\"}"}',
            'data: {"type":"RUN_FINISHED","threadId":"c-1","runId":"r1","outcome":{"type":"interrupt","interrupts":[{"id":"ficc_call-1","reason":"tool_call","message":"Approval required for tool call: write_file","toolCallId":"call-1"}]}}',
          ].join("\n\n") + "\n\n";
      if (body.resume) messages.push(approvalResponse(true));
      await route.fulfill({
        status: 200,
        headers: { "Content-Type": "text/event-stream" },
        body: stream,
      });
    });

    await page.goto("/ai");
    await page.getByRole("button", { name: "Open Quarter-end reporting" }).click();
    await page.getByRole("textbox", { name: "Message" }).fill("write a.txt");

    const resumed = page.waitForRequest(
      (r) =>
        r.method() === "POST" &&
        new URL(r.url()).pathname === "/api/v1/ai/agent" &&
        Boolean((r.postDataJSON() as { resume?: unknown[] }).resume),
    );

    await page.getByRole("button", { name: "Send" }).click();

    await expect(page.getByText("Approval required for tool call: write_file")).toBeVisible();
    await page.getByRole("button", { name: "Approve", exact: true }).click();

    const request = await resumed;
    const body = request.postDataJSON() as {
      resume: {
        interruptId: string;
        status: string;
        toolCallId: string;
        payload: { approved: boolean; toolCall: { arguments: Record<string, unknown> } };
      }[];
    };
    expect(body.resume).toHaveLength(1);
    expect(body.resume[0].interruptId).toBe("ficc_call-1");
    expect(body.resume[0].status).toBe("resolved");
    expect(body.resume[0].toolCallId).toBe("call-1");
    expect(body.resume[0].payload.approved).toBe(true);
    // Regression: settling into an approval used to clear the tool calls, which silently emptied
    // the arguments the resume payload sends back.
    expect(body.resume[0].payload.toolCall.arguments).toEqual({ path: "a.txt" });

    await expect(page.getByText("Approved", { exact: true })).toBeVisible();
    await expect(page.getByRole("button", { name: "Approve", exact: true })).toHaveCount(0);
    await expect(page.getByRole("button", { name: "Deny", exact: true })).toHaveCount(0);
  });

  test("without the Approve permission the card explains instead of offering buttons", async ({ page }) => {
    await mockJsonResponse(page, "**/api/v1/identity/permissions", [
      ...SHELL_PERMISSIONS,
      AI_VIEW,
      AI_CREATE,
      AI_UPDATE,
      AI_SEND,
    ]);
    await page.route("**/api/v1/ai/agent", async (route) => {
      if (route.request().method() !== "POST") {
        await route.fallback();
        return;
      }
      await route.fulfill({
        status: 200,
        headers: { "Content-Type": "text/event-stream" },
        body: 'data: {"type":"RUN_FINISHED","threadId":"c-1","runId":"r1","outcome":{"type":"interrupt","interrupts":[{"id":"ficc_call-1","reason":"tool_call","message":"Approval required for tool call: write_file","toolCallId":"call-1"}]}}\n\n',
      });
    });

    await page.goto("/ai");
    await page.getByRole("button", { name: "Open Quarter-end reporting" }).click();
    await page.getByRole("textbox", { name: "Message" }).fill("write a.txt");
    await page.getByRole("button", { name: "Send" }).click();

    await expect(page.getByText("Approval required for tool call: write_file")).toBeVisible();
    await expect(page.getByRole("button", { name: "Approve", exact: true })).toHaveCount(0);
    await expect(page.getByText(/Resolve AI approvals/)).toBeVisible();
  });

  test("a persisted approval row renders a card after reload and resumes from its interrupt id", async ({ page }) => {
    // Manual acceptance item: after a reload the live RUN_FINISHED event is gone, so the card must
    // be rebuildable from the transcript alone — the interrupt id lives in the row's payload.
    await mockJsonResponse(page, "**/api/v1/ai/conversations/c-1/messages**", paged([
      {
        id: "m-approval",
        conversationId: "c-1",
        role: "ApprovalRequest",
        content: "Approval required for tool call: write_file",
        inputTokens: 0,
        outputTokens: 0,
        createdAtUtc: new Date().toISOString(),
        toolName: "write_file",
        toolCallId: "call-1",
        payload: JSON.stringify({
          kind: "approvalRequest",
          interruptId: "ficc_call-1",
          toolCallId: "call-1",
          arguments: { path: "a.txt", content: "hello" },
        }),
      },
    ]));

    const resumed = page.waitForRequest(
      (r) =>
        r.method() === "POST" &&
        new URL(r.url()).pathname === "/api/v1/ai/agent" &&
        Boolean((r.postDataJSON() as { resume?: unknown[] }).resume),
    );
    await page.route("**/api/v1/ai/agent", async (route) => {
      if (route.request().method() !== "POST") {
        await route.fallback();
        return;
      }
      await route.fulfill({
        status: 200,
        headers: { "Content-Type": "text/event-stream" },
        body: 'data: {"type":"RUN_FINISHED","threadId":"c-1","runId":"r2","outcome":{"type":"success"}}\n\n',
      });
    });

    await page.goto("/ai");
    await page.getByRole("button", { name: "Open Quarter-end reporting" }).click();

    await expect(page.getByText("Approval required for tool call: write_file")).toBeVisible();
    await expect(page.getByText(/a\.txt/)).toBeVisible();
    await page.getByRole("button", { name: "Approve", exact: true }).click();

    const request = await resumed;
    const body = request.postDataJSON() as {
      resume: { interruptId: string; toolCallId: string; payload: { approved: boolean; toolCall: { name: string } } }[];
    };
    expect(body.resume[0].interruptId).toBe("ficc_call-1");
    expect(body.resume[0].toolCallId).toBe("call-1");
    expect(body.resume[0].payload.approved).toBe(true);
    expect(body.resume[0].payload.toolCall.name).toBe("write_file");
  });

  test("tool progress renders and denying asks for confirmation before sending a cancelled resume", async ({ page }) => {
    const messages = [APPROVAL_REQUEST];
    await page.route("**/api/v1/ai/conversations/c-1/messages**", async (route) => {
      if (route.request().method() !== "GET") {
        await route.fallback();
        return;
      }
      await route.fulfill({
        status: 200,
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(paged(messages)),
      });
    });
    await page.route("**/api/v1/ai/agent", async (route) => {
      if (route.request().method() !== "POST") {
        await route.fallback();
        return;
      }
      const body = route.request().postDataJSON() as { resume?: { status: string }[] };
      const stream = body.resume
        ? 'data: {"type":"TEXT_MESSAGE_CONTENT","messageId":"m2","delta":"done"}\n\ndata: {"type":"RUN_FINISHED","threadId":"c-1","runId":"r2","outcome":{"type":"success"}}\n\n'
        : [
            'data: {"type":"TOOL_CALL_START","toolCallId":"call-1","toolCallName":"write_file"}',
            'data: {"type":"TOOL_CALL_ARGS","toolCallId":"call-1","delta":"{\\"path\\":\\"a.txt\\"}"}',
            'data: {"type":"TOOL_CALL_END","toolCallId":"call-1"}',
            'data: {"type":"RUN_FINISHED","threadId":"c-1","runId":"r1","outcome":{"type":"interrupt","interrupts":[{"id":"ficc_call-1","reason":"tool_call","message":"Approval required for tool call: write_file","toolCallId":"call-1"}]}}',
          ].join("\n\n") + "\n\n";
      if (body.resume) messages.push(approvalResponse(false));
      await route.fulfill({
        status: 200,
        headers: { "Content-Type": "text/event-stream" },
        body: stream,
      });
    });

    await page.goto("/ai");
    await page.getByRole("button", { name: "Open Quarter-end reporting" }).click();
    await page.getByRole("textbox", { name: "Message" }).fill("write a.txt");
    await page.getByRole("button", { name: "Send" }).click();

    // Tool progress: the call card shows the tool name and its streamed arguments.
    await expect(page.getByText("write_file").first()).toBeVisible();
    await expect(page.getByText("Arguments")).toBeVisible();

    const denied = page.waitForRequest(
      (r) =>
        r.method() === "POST" &&
        new URL(r.url()).pathname === "/api/v1/ai/agent" &&
        Boolean((r.postDataJSON() as { resume?: unknown[] }).resume),
    );

    await page.getByRole("button", { name: "Deny", exact: true }).click();
    // Denying is irreversible for the run, so it must not fire on the first click.
    await expect(page.getByRole("heading", { name: "Deny this tool call?" })).toBeVisible();
    await page.getByRole("button", { name: "Deny", exact: true }).last().click();

    const request = await denied;
    const body = request.postDataJSON() as { resume: { status: string; payload: { approved: boolean } }[] };
    expect(body.resume[0].status).toBe("cancelled");
    expect(body.resume[0].payload.approved).toBe(false);

    await expect(page.getByText("Denied", { exact: true })).toBeVisible();
    await expect(page.getByRole("button", { name: "Approve", exact: true })).toHaveCount(0);
    await expect(page.getByRole("button", { name: "Deny", exact: true })).toHaveCount(0);
  });

  test("hides the model picker when no models are granted", async ({ page }) => {
    await mockJsonResponse(page, "**/api/v1/ai/models", []);

    await page.goto("/ai");
    await page.getByRole("button", { name: "Open Quarter-end reporting" }).click();
    await expect(
      page.getByRole("heading", { name: "Quarter-end reporting", level: 2 }),
    ).toBeVisible();

    await expect(page.getByRole("button", { name: "Model", exact: true })).toHaveCount(0);
  });

  test("naming a referenced file puts its id in the message the agent receives", async ({ page }) => {
    await mockJsonResponse(page, "**/api/v1/files/mine**", [
      {
        id: "file-1",
        ownerType: "User",
        ownerId: "u-test-1",
        originalFileName: "quarterly.xlsx",
        contentType: "text/plain",
        sizeBytes: 12,
        visibility: "Private",
        status: "Uploaded",
        scanStatus: 1,
        createdAtUtc: new Date().toISOString(),
        publicUrl: null,
        createdByUserId: "u-test-1",
      },
    ]);
    const turn = page.waitForRequest(
      (r) =>
        r.method() === "POST" &&
        new URL(r.url()).pathname === "/api/v1/ai/agent",
    );
    await page.route("**/api/v1/ai/agent", async (route) => {
      if (route.request().method() !== "POST") {
        await route.fallback();
        return;
      }
      await route.fulfill({
        status: 200,
        headers: { "Content-Type": "text/event-stream" },
        body: 'data: {"type":"RUN_FINISHED","threadId":"c-1","runId":"r1","outcome":{"type":"success"}}\n\n',
      });
    });

    await page.goto("/ai");
    await page.getByRole("button", { name: "Open Quarter-end reporting" }).click();
    await page.getByRole("button", { name: "Attach a file" }).click();
    await page.getByRole("button", { name: /quarterly\.xlsx/ }).click();

    // The reference is shown so the reader can see what the agent will look at, and can drop it.
    await expect(page.getByText("quarterly.xlsx")).toBeVisible();

    await page.getByRole("textbox", { name: "Message" }).fill("summarise this file");
    await page.getByRole("button", { name: "Send" }).click();

    const request = await turn;
    const body = request.postDataJSON() as { messages: { content: string }[] };
    expect(body.messages[0].content).toContain('[file: file-1 "quarterly.xlsx"]');
    expect(body.messages[0].content).toContain("summarise this file");
  });

  test("hides the file picker and says so when the deployment has no sandbox", async ({ page }) => {
    await mockJsonResponse(page, "**/api/v1/ai/conversations/c-1", {
      ...CONVERSATION,
      fileToolsEnabled: false,
      sandboxStatus: "Off",
    });

    await page.goto("/ai");
    await page.getByRole("button", { name: "Open Quarter-end reporting" }).click();

    await expect(page.getByRole("button", { name: "Attach a file" })).toHaveCount(0);
    await expect(page.getByText("cannot read or write files")).toBeVisible();
  });

  test("the operator sees the sandbox capability picture and what a probe found", async ({ page }) => {
    // The three-state verdict is the point: an undocumented capability must read as Unknown, not
    // as working, so a backend switch is judged on differences rather than on hope.
    await mockJsonResponse(page, "**/api/v1/ai/sandbox", {
      configured: true,
      backend: "agsx",
      domain: "ap-guangzhou.tencentags.com",
      apiUrl: "https://api.ap-guangzhou.tencentags.com",
      template: "code-xxx",
      capabilities: {
        items: [
          { name: "Pause", support: "Supported" },
          { name: "Snapshot", support: "Unknown" },
        ],
        maxConcurrentInstances: 50,
        maxTimeoutSeconds: 300,
      },
    });
    await mockJsonResponse(page, "**/api/v1/ai/sandbox/probe", {
      status: "Ready",
      diagnostics: ["Created sandbox sbx-1"],
      gaps: [{ capability: "Snapshot", declared: "Supported", observed: "Unknown" }],
    }, { method: "POST" });

    await page.goto("/ai");

    await expect(page.getByRole("heading", { name: "Sandbox", level: 2 })).toBeVisible();
    await expect(page.getByText("ap-guangzhou.tencentags.com")).toBeVisible();
    await expect(page.getByText("Pause and resume")).toBeVisible();
    // Unknown is surfaced with its consequence, not hidden behind a green check.
    await expect(page.getByText("unverified")).toBeVisible();

    await page.getByRole("button", { name: "Test connection" }).click();
    await expect(page.getByText("The sandbox accepted a create and a release.")).toBeVisible();
    await expect(page.getByText(/1 capability mismatch/)).toBeVisible();
  });

  test("the sandbox panel stays hidden without the Monitor permission", async ({ page }) => {
    // Re-mock the permission list without Monitor; the most recent route wins, so the panel must
    // stay mounted-off rather than rendering an empty card for a reader who cannot act on it.
    await mockJsonResponse(page, "**/api/v1/identity/permissions", [
      ...SHELL_PERMISSIONS,
      AI_VIEW,
      AI_CREATE,
      AI_UPDATE,
      AI_SEND,
      AI_APPROVE,
    ]);

    await page.goto("/ai");
    await expect(page.getByRole("heading", { name: "Sandbox", level: 2 })).toHaveCount(0);
  });

  test("live reasoning is shown while the answer is still empty", async ({ page }) => {
    // REASONING_* arrives from the model and no server switch suppresses it. Rendering it is the
    // difference between a reader watching a blank bubble and one seeing the agent think.
    const turn = page.waitForRequest(
      (r) => r.method() === "POST" && new URL(r.url()).pathname === "/api/v1/ai/agent",
    );
    await page.route("**/api/v1/ai/agent", async (route) => {
      if (route.request().method() !== "POST") {
        await route.fallback();
        return;
      }
      await route.fulfill({
        status: 200,
        headers: { "Content-Type": "text/event-stream" },
        body: [
          'data: {"type":"RUN_STARTED","threadId":"c-1","runId":"r1"}',
          'data: {"type":"REASONING_MESSAGE_CONTENT","delta":"Let me work out the total first."}',
          'data: {"type":"TEXT_MESSAGE_CONTENT","messageId":"m1","delta":"The total is 42."}',
          'data: {"type":"RUN_FINISHED","threadId":"c-1","runId":"r1","outcome":{"type":"success"}}',
          "",
        ].join("\n\n"),
      });
    });

    await page.goto("/ai");
    await page.getByRole("button", { name: "Open Quarter-end reporting" }).click();
    await page.getByRole("textbox", { name: "Message" }).fill("what is the total?");
    await page.getByRole("button", { name: "Send" }).click();

    await turn;
    await expect(page.getByText("Let me work out the total first.")).toBeVisible();
    await expect(page.getByText("The total is 42.")).toBeVisible();
  });

  test("the strip states what file work costs right now", async ({ page }) => {
    // The strip is a promise about latency, not about the vendor: cold means the first file
    // operation builds the environment, and the reader should know that before asking for one.
    await mockJsonResponse(page, "**/api/v1/ai/conversations/c-1", {
      ...CONVERSATION,
      sandboxStatus: "Cold",
    });

    await page.goto("/ai");
    await page.getByRole("button", { name: "Open Quarter-end reporting" }).click();

    await expect(page.getByText("Environment starts on demand")).toBeVisible();
    await expect(page.getByText(/costs a few seconds/)).toBeVisible();
    // Cold is not broken: the picker is still offered, it will just cost time.
    await expect(page.getByRole("button", { name: "Attach a file" })).toBeVisible();
  });

  test("a parked environment says so before anything is asked of it", async ({ page }) => {
    // Parked is not broken either: the workspace is kept and the compute stopped. The reader should
    // know the next file operation pays a wake-up — and that the picker is still offered.
    await mockJsonResponse(page, "**/api/v1/ai/conversations/c-1", {
      ...CONVERSATION,
      sandboxStatus: "Suspended",
    });

    await page.goto("/ai");
    await page.getByRole("button", { name: "Open Quarter-end reporting" }).click();

    await expect(page.getByText("Environment suspended")).toBeVisible();
    await expect(page.getByText(/wakes it up/)).toBeVisible();
    await expect(page.getByRole("button", { name: "Attach a file" })).toBeVisible();
  });
});
