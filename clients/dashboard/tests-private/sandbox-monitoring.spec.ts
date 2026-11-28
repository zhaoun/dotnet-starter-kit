import { expect, test, type Page } from "@playwright/test";
import { mockJsonResponse, mockProblemDetails } from "../tests/helpers/api-mocks";
import { seedAuthedSession, TEST_USER } from "../tests/helpers/auth-seed";
import { installShellMocks, paged, SHELL_PERMISSIONS } from "../tests/helpers/shell-mocks";
import type { SandboxInstance, SandboxMonitoringSnapshot } from "../src/api/sandbox-monitoring";

const SUMMARY = "**/api/v1/system/sandbox";
const INSTANCES = "**/api/v1/system/sandbox/instances**";
const VIEW_PERMISSION = "Permissions.System.Sandbox.View";

const snapshot: SandboxMonitoringSnapshot = {
  configured: true,
  backend: "agsx",
  domain: "sandbox.example.test",
  apiUrl: "https://control.example.test",
  template: "agent-default",
  controlPlaneState: "Reachable",
  inventorySupport: "Supported",
  quota: { maxConcurrentInstances: 12, maxPausedInstances: 4, inUse: 3, pausedInUse: 1 },
  counts: { total: 9, running: 3, paused: 1, failed: 1, vendorOnly: 2, leaseOnly: 1, unknown: 1 },
  jobs: [{
    name: "SandboxMonitoringJob",
    state: "Healthy",
    lastStartedAtUtc: "2026-11-14T10:00:00Z",
    lastSucceededAtUtc: "2026-11-14T10:01:00Z",
    lastFailedAtUtc: "2026-11-14T09:00:00Z",
    lastError: "vendor inventory timed out",
  }],
  partialErrors: ["inventory-partial"],
  observedAtUtc: "2026-11-14T10:01:00Z",
  stale: true,
};

const instance: SandboxInstance = {
  instanceId: "sbx-123",
  tenantId: "acme",
  conversationId: "conversation-123",
  leaseId: "lease-123",
  backend: "agsx",
  template: "agent-default",
  providerStatus: "Running",
  leaseStatus: "Active",
  reconciliationStatus: "Matched",
  createdAtUtc: "2026-11-14T09:00:00Z",
  expiresAtUtc: "2026-11-14T11:00:00Z",
  lastActivityAtUtc: "2026-11-14T10:00:00Z",
  invocationCount: 8,
  succeededCount: 7,
  failedCount: 1,
  p95DurationMs: 840,
  artifactBytes: 2048,
};

test.beforeEach(async ({ page }) => {
  await seedAuthedSession(page, TEST_USER);
  await installShellMocks(page);
});

async function grantOwner(page: Page) {
  await mockJsonResponse(page, "**/api/v1/identity/permissions", [...SHELL_PERMISSIONS, VIEW_PERMISSION]);
}

async function mockHealthyPage(page: Page) {
  await grantOwner(page);
  await mockJsonResponse(page, SUMMARY, snapshot);
  await mockJsonResponse(page, INSTANCES, paged([instance], { totalCount: 41, totalPages: 3 }));
}

test.describe("private Owner sandbox monitoring", () => {
  test("shows the permission-gated navigation entry, health, quota, jobs, partial failures and instances", async ({ page }) => {
    await mockHealthyPage(page);
    await page.goto("/system/sandbox");

    await expect(page.getByRole("heading", { name: "Sandbox monitoring", level: 1 })).toBeVisible();
    await expect(page.getByRole("link", { name: "Sandbox monitoring" })).toBeVisible();
    await expect(page.getByRole("heading", { name: "Deployment health" })).toBeVisible();
    await expect(page.getByText("sandbox.example.test")).toBeVisible();
    await expect(page.getByText("Stale snapshot")).toBeVisible();
    await expect(page.getByText("inventory-partial")).toBeVisible();
    await expect(page.getByRole("heading", { name: "SandboxMonitoringJob" })).toBeVisible();
    await expect(page.getByText("vendor inventory timed out")).toBeVisible();
    await expect(page.getByText("Reachable", { exact: true })).toBeVisible();
    await expect(page.getByText("Matched", { exact: true }).last()).toBeVisible();
    await expect(page.getByText("sbx-123").last()).toBeVisible();
    await expect(page.getByText("conversation-123").last()).toBeVisible();
    await expect(page.getByText("41 instances found")).toBeVisible();

    // The desktop table and mobile cards are alternative renderings; target the visible table row.
    const row = page.locator(".sandbox-instance-row");
    await expect(row).toContainText("840 ms");
    await expect(row).toContainText("2 KB");
  });

  test("sends camelCase filters and sort parameters, then paginates", async ({ page }) => {
    await grantOwner(page);
    await mockJsonResponse(page, SUMMARY, snapshot);
    const instanceRequests: URL[] = [];
    await page.route(INSTANCES, async (route) => {
      const url = new URL(route.request().url());
      instanceRequests.push(url);
      const pageNumber = Number(url.searchParams.get("pageNumber") ?? 1);
      await route.fulfill({
        status: 200,
        contentType: "application/json",
        body: JSON.stringify(paged([instance], { pageNumber, totalCount: 41, totalPages: 3 })),
      });
    });
    await page.goto("/system/sandbox");
    await expect(page.getByText("sbx-123").last()).toBeVisible();

    await page.getByLabel("Status", { exact: true }).fill("Running");
    await page.getByLabel("Tenant ID", { exact: true }).fill("acme");
    await page.getByRole("combobox", { name: "Sort by", exact: true }).selectOption("ExpiresAtUtc");
    await page.getByRole("combobox", { name: "Sort direction", exact: true }).selectOption("asc");
    await expect.poll(() => instanceRequests.some((url) =>
      url.searchParams.get("status") === "Running" &&
      url.searchParams.get("tenantId") === "acme" &&
      url.searchParams.get("sortBy") === "ExpiresAtUtc" &&
      url.searchParams.get("sortDir") === "asc",
    )).toBe(true);

    await page.getByRole("button", { name: "Next page" }).click();
    await expect(page.getByText("Page 2 of 3")).toBeVisible();
    expect(instanceRequests.some((url) => url.searchParams.get("pageNumber") === "2")).toBe(true);
  });

  test("hides navigation and makes no monitoring requests without the Owner permission", async ({ page }) => {
    await mockJsonResponse(page, "**/api/v1/identity/permissions", SHELL_PERMISSIONS);
    const monitoringRequests: string[] = [];
    page.on("request", (request) => {
      if (request.url().includes("/api/v1/system/sandbox")) monitoringRequests.push(request.url());
    });

    await page.goto("/system/sandbox");

    await expect(page.getByRole("heading", { name: "Owner permission required" })).toBeVisible();
    await expect(page.getByRole("link", { name: "Sandbox monitoring" })).toHaveCount(0);
    expect(monitoringRequests).toEqual([]);
  });

  test("renders API error states for both health and instance inventory", async ({ page }) => {
    await grantOwner(page);
    await mockProblemDetails(page, SUMMARY, 503, { detail: "Monitoring store unavailable" });
    await mockProblemDetails(page, INSTANCES, 503, { detail: "Inventory unavailable" });

    await page.goto("/system/sandbox");

    await expect(page.getByRole("heading", { name: "Could not load sandbox health." })).toBeVisible();
    await expect(page.getByRole("heading", { name: "Could not load sandbox instances." })).toBeVisible();
    await expect(page.getByText("Monitoring store unavailable")).toBeVisible();
    await expect(page.getByText("Inventory unavailable")).toBeVisible();
  });

  test("renders the unconfigured and empty states", async ({ page }) => {
    await grantOwner(page);
    await mockJsonResponse(page, SUMMARY, {
      ...snapshot,
      configured: false,
      backend: null,
      controlPlaneState: "Unconfigured",
      inventorySupport: "Absent",
      quota: { maxConcurrentInstances: null, maxPausedInstances: null, inUse: null, pausedInUse: null },
      counts: { total: 0, running: 0, paused: 0, failed: 0, vendorOnly: 0, leaseOnly: 0, unknown: 0 },
      jobs: [],
      partialErrors: [],
      observedAtUtc: null,
      stale: false,
    });
    await mockJsonResponse(page, INSTANCES, paged<SandboxInstance>([], { totalCount: 0 }));

    await page.goto("/system/sandbox");

    await expect(page.getByRole("heading", { name: "Sandbox is not configured" })).toBeVisible();
    await expect(page.getByText("Unknown / not published", { exact: true }).first()).toBeVisible();
    await expect(page.getByText("No sandbox jobs have reported a heartbeat.")).toBeVisible();
    await expect(page.getByRole("heading", { name: "No sandbox instances found" })).toBeVisible();
  });

  test("polls both read-only endpoints after 60 seconds", async ({ page }) => {
    await mockHealthyPage(page);
    await page.clock.install();
    await page.goto("/system/sandbox");
    await expect(page.getByText("sbx-123").last()).toBeVisible();

    const summaryPoll = page.waitForRequest((request) => new URL(request.url()).pathname === "/api/v1/system/sandbox");
    const instancesPoll = page.waitForRequest((request) => new URL(request.url()).pathname === "/api/v1/system/sandbox/instances");
    await page.clock.fastForward(60_100);
    await Promise.all([summaryPoll, instancesPoll]);
  });
});
