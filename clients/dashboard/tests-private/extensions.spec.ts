import { expect, test, type Page } from "@playwright/test";
import { mockJsonResponse, mockProblemDetails } from "../tests/helpers/api-mocks";
import { seedAuthedSession, TEST_USER } from "../tests/helpers/auth-seed";
import { installShellMocks, SHELL_PERMISSIONS } from "../tests/helpers/shell-mocks";

const MANAGE_EXTENSIONS = "Permissions.System.AiExtensions.Manage";
const EXTENSIONS_URL = "**/api/v1/system/extensions";
const TOGGLE_URL = "**/api/v1/system/extensions/*/enabled";

const EXTENSION = {
  id: "builtin.triage",
  name: "Ticket Triage",
  version: "1.4.0",
  description: "Classifies incoming tickets and proposes a routed response.",
  enabled: false,
  builtIn: true,
  fingerprint: "sha256:abc123",
  updatedAtUtc: "2026-06-15T12:00:00Z",
  capabilities: [
    {
      id: "ticket.classify",
      kind: "workflow",
      triggers: ["ticket.created"],
      inputs: ["ticket.subject"],
      outputs: ["ticket.category"],
      environment: ["production"],
      permissions: ["Permissions.Tickets.View"],
      tools: ["ticket.search"],
      skill: "support-triage",
      scripts: ["classify.py"],
      steps: ["read", "classify"],
      validation: ["schema"],
      recovery: "Return to manual review.",
      autonomy: "Propose only",
    },
  ],
};

test.beforeEach(async ({ page }) => {
  await seedAuthedSession(page, TEST_USER);
  await installShellMocks(page);
});

async function grantManagePermission(page: Page) {
  await mockJsonResponse(page, "**/api/v1/identity/permissions", [...SHELL_PERMISSIONS, MANAGE_EXTENSIONS]);
}

async function mockExtensionApi(page: Page) {
  const items = structuredClone([EXTENSION]);
  const requests: { enabled: boolean }[] = [];
  await page.route(EXTENSIONS_URL, async (route) => {
    expect(route.request().method()).toBe("GET");
    await route.fulfill({ json: items });
  });
  await page.route(TOGGLE_URL, async (route) => {
    expect(route.request().method()).toBe("PUT");
    const body = route.request().postDataJSON() as { enabled: boolean };
    requests.push(body);
    const extensionId = decodeURIComponent(new URL(route.request().url()).pathname.split("/").at(-2)!);
    const updated = { ...items.find((item) => item.id === extensionId)!, enabled: body.enabled };
    items[items.findIndex((item) => item.id === extensionId)] = updated;
    await route.fulfill({ json: updated });
  });
  return { requests };
}

test.describe("private AI extensions", () => {
  test("lists extension packages and capability contracts for an Owner", async ({ page }) => {
    await grantManagePermission(page);
    await mockJsonResponse(page, EXTENSIONS_URL, [EXTENSION]);

    await page.goto("/system/extensions");

    const main = page.getByRole("main");
    await expect(main.getByRole("heading", { name: "AI Extensions", exact: true })).toBeVisible();
    await expect(main.getByRole("heading", { name: "Ticket Triage" })).toBeVisible();
    await expect(main.getByText("Version 1.4.0")).toBeVisible();
    await expect(main.getByText("Disabled", { exact: true })).toBeVisible();
    await expect(main.getByText("ticket.created", { exact: true })).toBeVisible();
    await expect(main.getByText("support-triage", { exact: true })).toBeVisible();
    await expect(main.getByText("Propose only", { exact: true })).toBeVisible();
    await expect(page.getByRole("link", { name: "Extensions", exact: true })).toBeVisible();
  });

  test("enables and disables an extension through the locked API contract", async ({ page }) => {
    await grantManagePermission(page);
    const { requests } = await mockExtensionApi(page);

    await page.goto("/system/extensions");
    const toggle = page.getByRole("switch", { name: "Enable or disable Ticket Triage" });
    await toggle.click();
    await expect(toggle).toBeChecked();
    await expect(page.getByText("Ticket Triage enabled.", { exact: true })).toBeVisible();

    await toggle.click();
    await expect(toggle).not.toBeChecked();
    await expect(page.getByText("Ticket Triage disabled.", { exact: true })).toBeVisible();
    expect(requests).toEqual([{ enabled: true }, { enabled: false }]);
  });

  test("surfaces a save error without changing the switch", async ({ page }) => {
    await grantManagePermission(page);
    await mockJsonResponse(page, EXTENSIONS_URL, [{ ...EXTENSION, enabled: true }]);
    await mockProblemDetails(page, TOGGLE_URL, 409, { detail: "This extension cannot be disabled." });

    await page.goto("/system/extensions");
    const toggle = page.getByRole("switch", { name: "Enable or disable Ticket Triage" });
    await expect(toggle).toBeChecked();
    await toggle.click();

    await expect(page.getByText("This extension cannot be disabled.", { exact: true })).toBeVisible();
    await expect(toggle).toBeChecked();
  });

  test("does not request or render extensions without the Owner permission", async ({ page }) => {
    let extensionRequests = 0;
    await page.route(EXTENSIONS_URL, async (route) => {
      extensionRequests += 1;
      await route.fulfill({ json: [EXTENSION] });
    });

    await page.goto("/system/extensions");

    await expect(page.getByRole("heading", { name: "AI Extensions", exact: true })).toHaveCount(0);
    await expect(page.getByText("Ticket Triage", { exact: true })).toHaveCount(0);
    await expect(page.getByRole("link", { name: "Extensions", exact: true })).toHaveCount(0);
    expect(extensionRequests).toBe(0);
  });

  test("loads the lazy Chinese catalog for the private route", async ({ page }) => {
    await grantManagePermission(page);
    await mockJsonResponse(page, EXTENSIONS_URL, [EXTENSION]);

    await page.goto("/system/extensions?culture=zh-CN");

    await expect(page.getByRole("heading", { name: "AI 扩展", exact: true })).toBeVisible();
    await expect(page.getByText("触发器", { exact: true })).toBeVisible();
    await expect(page.getByRole("switch", { name: "启用或停用 Ticket Triage" })).toBeVisible();
  });
});
