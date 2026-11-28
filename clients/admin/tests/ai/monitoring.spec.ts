import { expect, test } from "@playwright/test";
import { seedAuthedSession, TEST_USER } from "../helpers/auth-seed";
import { installAdminShellMocks, ADMIN_PERMS, paged } from "../helpers/shell-mocks";
import { mockJsonResponse, mockProblemDetails } from "../helpers/api-mocks";

const BALANCE = {
  providerId: "deepseek",
  isAvailable: true,
  currency: "CNY",
  totalBalance: "110.00",
  grantedBalance: "10.00",
  toppedUpBalance: "100.00",
  retrievedAtUtc: "2026-06-15T12:00:00Z",
};

const USAGE = {
  fromUtc: "2026-05-16T12:00:00Z",
  toUtc: "2026-06-15T12:00:00Z",
  totalInputTokens: 150,
  totalOutputTokens: 15,
  totalCachedReadTokens: 5,
  byModel: [{ model: "deepseek-chat", inputTokens: 150, outputTokens: 15, cachedReadTokens: 5, callCount: 2 }],
  byDay: [
    { date: "2026-06-13T00:00:00Z", inputTokens: 50, outputTokens: 5, cachedReadTokens: 0, callCount: 1 },
    { date: "2026-06-14T00:00:00Z", inputTokens: 100, outputTokens: 10, cachedReadTokens: 5, callCount: 1 },
  ],
};

const SANDBOX = {
  configured: true,
  backend: "agsx",
  domain: "sandbox.example.com",
  apiUrl: "https://sandbox.example.com/control-plane",
  template: "python-3.12",
  controlPlaneState: "Reachable",
  inventorySupport: "Supported",
  quota: { maxConcurrentInstances: 50, maxPausedInstances: 20, inUse: 7, pausedInUse: 2 },
  counts: { total: 12, running: 7, paused: 2, failed: 1, vendorOnly: 1, leaseOnly: 1, unknown: 0 },
  jobs: [{
    name: "sandbox-monitoring",
    state: "Healthy",
    lastStartedAtUtc: "2026-06-15T11:59:00Z",
    lastSucceededAtUtc: "2026-06-15T11:59:30Z",
    lastFailedAtUtc: null,
    lastError: null,
  }],
  partialErrors: [],
  observedAtUtc: "2026-06-15T12:00:00Z",
  stale: false,
};

const INSTANCE = {
  instanceId: "sbx-001",
  tenantId: "tenant-acme",
  conversationId: "9a278cb3-89f0-43ee-b553-c392278bb7b6",
  leaseId: "a1390340-d331-40d8-883d-9483fa94f940",
  backend: "agsx",
  template: "python-3.12",
  providerStatus: "Running",
  leaseStatus: "Active",
  reconciliationStatus: "Matched",
  createdAtUtc: "2026-06-15T11:00:00Z",
  expiresAtUtc: "2026-06-15T13:00:00Z",
  lastActivityAtUtc: "2026-06-15T11:58:00Z",
  invocationCount: 8,
  succeededCount: 7,
  failedCount: 1,
  p95DurationMs: 245,
  artifactBytes: 2048,
};

test.beforeEach(async ({ page }) => {
  await seedAuthedSession(page, { ...TEST_USER, permissions: [...ADMIN_PERMS] });
  await installAdminShellMocks(page);
  await mockJsonResponse(page, "**/api/v1/ai/providers/deepseek/balance", BALANCE);
  await mockJsonResponse(page, "**/api/v1/ai/usage/platform", USAGE);
  await mockJsonResponse(page, "**/api/v1/ai/operator/sandbox", SANDBOX);
  await mockJsonResponse(page, "**/api/v1/ai/operator/sandbox/instances?**", paged([INSTANCE]));
});

test.describe("AI monitoring", () => {
  test("renders provider balance and platform usage", async ({ page }) => {
    await mockJsonResponse(page, "**/api/v1/ai/providers/deepseek/balance", BALANCE);
    await mockJsonResponse(page, "**/api/v1/ai/usage/platform", USAGE);

    await page.goto("/ai/monitoring");

    const main = page.getByRole("main");
    await expect(main.getByRole("heading", { name: "AI Monitoring", exact: true })).toBeVisible({ timeout: 10_000 });

    // Balance cards: the vendor's decimal strings are shown verbatim with the currency.
    await expect(main.getByText("CNY 110.00", { exact: true })).toBeVisible();
    await expect(main.getByText("CNY 10.00", { exact: true })).toBeVisible();
    await expect(main.getByText("Available", { exact: true })).toBeVisible();

    // Platform usage: the model row and the KPI labels.
    await expect(main.getByText("deepseek-chat", { exact: true })).toBeVisible();
    const kpiLabel = (text: string) => main.locator("div.meta", { hasText: text });
    await expect(kpiLabel("Input tokens")).toBeVisible();
    await expect(kpiLabel("Output tokens")).toBeVisible();
  });

  test("surfaces a localized balance error when the provider is not configured", async ({ page }) => {
    await mockProblemDetails(page, "**/api/v1/ai/providers/deepseek/balance", 400, {
      title: "Bad Request",
      detail: "AI provider 'deepseek' is not configured. Set its endpoint and API key before monitoring it.",
    });
    await mockJsonResponse(page, "**/api/v1/ai/usage/platform", USAGE);

    await page.goto("/ai/monitoring");

    const main = page.getByRole("main");
    await expect(main.getByRole("heading", { name: "AI Monitoring", exact: true })).toBeVisible({ timeout: 10_000 });
    await expect(
      main.getByText("AI provider 'deepseek' is not configured. Set its endpoint and API key before monitoring it."),
    ).toBeVisible({ timeout: 10_000 });
  });

  test("renders sandbox configuration, health, quotas, heartbeats and instances", async ({ page }) => {
    await page.goto("/ai/monitoring");

    const main = page.getByRole("main");
    const sandbox = main.getByRole("heading", { name: "Sandbox operations", exact: true }).locator("..").locator("..");
    await expect(sandbox.getByText("sandbox.example.com", { exact: true })).toBeVisible();
    await expect(sandbox.getByText("https://sandbox.example.com/control-plane", { exact: true })).toBeVisible();
    await expect(sandbox.getByText("Reachable", { exact: true }).first()).toBeVisible();
    await expect(sandbox.getByText("Supported", { exact: true })).toBeVisible();
    await expect(sandbox.getByText("50", { exact: true })).toBeVisible();
    await expect(sandbox.getByText("sandbox-monitoring", { exact: true })).toBeVisible();
    await expect(sandbox.getByText("Healthy", { exact: true })).toBeVisible();
    await expect(sandbox.getByText(/^Observed /)).toBeVisible();

    const instances = main.getByRole("heading", { name: "Sandbox instances", exact: true }).locator("..").locator("..");
    await expect(instances.getByText("sbx-001", { exact: true })).toBeVisible();
    await expect(instances.getByText("tenant-acme", { exact: true })).toBeVisible();
    await expect(instances.getByText("Matched", { exact: true })).toBeVisible();
    await expect(instances.getByText("245 ms", { exact: true })).toBeVisible();
    await expect(instances.getByText("2 KB", { exact: true })).toBeVisible();
  });

  test("distinguishes an unconfigured stale sandbox from request errors and shows its empty inventory", async ({ page }) => {
    await mockJsonResponse(page, "**/api/v1/ai/operator/sandbox", {
      ...SANDBOX,
      configured: false,
      backend: null,
      domain: null,
      apiUrl: null,
      template: null,
      controlPlaneState: "Unconfigured",
      inventorySupport: "Absent",
      quota: { maxConcurrentInstances: null, maxPausedInstances: null, inUse: null, pausedInUse: null },
      counts: { total: 0, running: 0, paused: 0, failed: 0, vendorOnly: 0, leaseOnly: 0, unknown: 0 },
      jobs: [],
      partialErrors: ["snapshot-unavailable"],
      observedAtUtc: null,
      stale: true,
    });
    await mockJsonResponse(page, "**/api/v1/ai/operator/sandbox/instances?**", paged([]));

    await page.goto("/ai/monitoring");

    const main = page.getByRole("main");
    await expect(main.getByText("Sandbox is not configured. Deployment details and inventory are unavailable until an operator configures a backend.")).toBeVisible();
    await expect(main.getByText("This snapshot is stale. Counts, quotas and job heartbeats may no longer reflect the current deployment.")).toBeVisible();
    await expect(main.getByText("Unconfigured", { exact: true }).first()).toBeVisible();
    await expect(main.getByText("Unknown / not published", { exact: true }).first()).toBeVisible();
    await expect(main.getByText("No snapshot has been observed yet.")).toBeVisible();
    await expect(main.getByRole("heading", { name: "No sandbox instances", exact: true })).toBeVisible();
    await expect(main.getByRole("alert").filter({ hasText: "Unable to load sandbox" })).toHaveCount(0);
  });

  test("surfaces partial collection failures and failed job heartbeats without hiding available data", async ({ page }) => {
    await mockJsonResponse(page, "**/api/v1/ai/operator/sandbox", {
      ...SANDBOX,
      stale: true,
      partialErrors: ["vendor-inventory-timeout", "quota-unavailable"],
      jobs: [{
        name: "sandbox-reconciliation",
        state: "Failed",
        lastStartedAtUtc: "2026-06-15T11:50:00Z",
        lastSucceededAtUtc: "2026-06-15T11:40:00Z",
        lastFailedAtUtc: "2026-06-15T11:51:00Z",
        lastError: "vendor inventory request timed out",
      }],
    });

    await page.goto("/ai/monitoring");

    const main = page.getByRole("main");
    await expect(main.getByText("Some sandbox data could not be collected. The available results are shown below.")).toBeVisible();
    await expect(main.getByText("vendor-inventory-timeout", { exact: true })).toBeVisible();
    await expect(main.getByText("quota-unavailable", { exact: true })).toBeVisible();
    await expect(main.getByText("sandbox-reconciliation", { exact: true })).toBeVisible();
    await expect(main.getByText("vendor inventory request timed out", { exact: true })).toBeVisible();
    await expect(main.getByText("12", { exact: true })).toBeVisible();
  });

  test("applies PascalCase status and tenant filters, resets pagination and fetches the next page", async ({ page }) => {
    const requests: URL[] = [];
    await page.route("**/api/v1/ai/operator/sandbox/instances?**", async (route) => {
      const url = new URL(route.request().url());
      requests.push(url);
      const pageNumber = Number(url.searchParams.get("PageNumber"));
      await route.fulfill({
        status: 200,
        contentType: "application/json",
        body: JSON.stringify(paged(
          [{ ...INSTANCE, instanceId: pageNumber === 1 ? "sbx-filtered-1" : "sbx-filtered-2" }],
          { pageNumber, pageSize: 20, totalCount: 21 },
        )),
      });
    });

    await page.goto("/ai/monitoring");
    const main = page.getByRole("main");
    await expect(main.getByText("sbx-filtered-1", { exact: true })).toBeVisible();

    await main.getByLabel("Status", { exact: true }).fill("Failed");
    await main.getByLabel("Tenant id", { exact: true }).fill("tenant-acme");
    await main.getByRole("button", { name: "Apply filters", exact: true }).click();
    await expect.poll(() => requests.length).toBeGreaterThan(1);

    let url = requests.at(-1)!;
    expect(url.searchParams.get("PageNumber")).toBe("1");
    expect(url.searchParams.get("PageSize")).toBe("20");
    expect(url.searchParams.get("Status")).toBe("Failed");
    expect(url.searchParams.get("TenantId")).toBe("tenant-acme");
    expect(url.searchParams.get("SortBy")).toBe("CreatedAtUtc");
    expect(url.searchParams.get("SortDir")).toBe("desc");

    await main.getByRole("button", { name: "Next", exact: true }).click();
    await expect(main.getByText("sbx-filtered-2", { exact: true })).toBeVisible();
    await expect.poll(() => requests.length).toBeGreaterThan(2);
    url = requests.at(-1)!;
    expect(url.searchParams.get("PageNumber")).toBe("2");
    expect(url.searchParams.get("Status")).toBe("Failed");
    expect(url.searchParams.get("TenantId")).toBe("tenant-acme");

    await main.getByRole("button", { name: "Clear filters", exact: true }).click();
    await expect(main.getByText("sbx-filtered-1", { exact: true })).toBeVisible();
    await expect(main.getByLabel("Status", { exact: true })).toHaveValue("");
    await expect(main.getByLabel("Tenant id", { exact: true })).toHaveValue("");
  });

  test("keeps sandbox summary and instance errors separate from empty results", async ({ page }) => {
    await mockProblemDetails(page, "**/api/v1/ai/operator/sandbox", 503, {
      title: "Service Unavailable",
      detail: "Sandbox monitoring store is unavailable.",
    });
    await mockProblemDetails(page, "**/api/v1/ai/operator/sandbox/instances?**", 503, {
      title: "Service Unavailable",
      detail: "Sandbox instance inventory is unavailable.",
    });

    await page.goto("/ai/monitoring");
    const main = page.getByRole("main");
    await expect(main.getByText("Sandbox monitoring store is unavailable.", { exact: true })).toBeVisible();
    await expect(main.getByText("Sandbox instance inventory is unavailable.", { exact: true })).toBeVisible();
    await expect(main.getByRole("heading", { name: "No sandbox instances", exact: true })).toHaveCount(0);
  });

  test("polls sandbox monitoring and instances every sixty seconds and supports manual refresh", async ({ page }) => {
    await page.clock.install();
    let summaryRequests = 0;
    let instanceRequests = 0;
    await page.route("**/api/v1/ai/operator/sandbox", async (route) => {
      summaryRequests += 1;
      await route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(SANDBOX) });
    });
    await page.route("**/api/v1/ai/operator/sandbox/instances?**", async (route) => {
      instanceRequests += 1;
      await route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(paged([INSTANCE])) });
    });

    await page.goto("/ai/monitoring");
    const main = page.getByRole("main");
    await expect(main.getByText("sbx-001", { exact: true })).toBeVisible();
    expect(summaryRequests).toBe(1);
    expect(instanceRequests).toBe(1);

    await page.clock.fastForward(60_001);
    await expect.poll(() => summaryRequests).toBeGreaterThanOrEqual(2);
    await expect.poll(() => instanceRequests).toBeGreaterThanOrEqual(2);

    await main.getByRole("button", { name: "Refresh instances", exact: true }).click();
    await expect.poll(() => instanceRequests).toBeGreaterThanOrEqual(3);
  });

  test("requires both MonitorPlatform and MonitorSandboxes for the monitoring route", async ({ page }) => {
    const perms = ADMIN_PERMS.filter((permission) => permission !== "Permissions.Ai.MonitorSandboxes");
    await seedAuthedSession(page, { ...TEST_USER, permissions: perms });
    await installAdminShellMocks(page, perms);

    await page.goto("/ai/monitoring");
    await expect(page.getByText("Permissions.Ai.MonitorSandboxes", { exact: true })).toBeVisible();
    await expect(page.getByRole("heading", { name: "AI Monitoring", exact: true })).toHaveCount(0);
  });
});