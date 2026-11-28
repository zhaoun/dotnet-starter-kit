import { expect, test, type Page } from "@playwright/test";
import { seedAuthedSession, TEST_USER } from "../helpers/auth-seed";
import { ADMIN_PERMS, installAdminShellMocks } from "../helpers/shell-mocks";
import { mockJsonResponse, mockProblemDetails } from "../helpers/api-mocks";

const EXTENSIONS_URL = "**/api/v1/ai/operator/extensions";
const TOGGLE_URL = "**/api/v1/ai/operator/extensions/*/enabled";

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
      inputs: ["ticket.subject", "ticket.body"],
      outputs: ["ticket.category", "ticket.priority"],
      environment: ["production"],
      permissions: ["Permissions.Tickets.View"],
      tools: ["ticket.search"],
      skill: "support-triage",
      scripts: ["classify.py"],
      steps: ["read", "classify", "propose"],
      validation: ["schema", "grounding"],
      recovery: "Return the ticket to manual review.",
      autonomy: "Propose only",
    },
  ],
};

async function bootstrap(page: Page, permissions: readonly string[] = ADMIN_PERMS) {
  await seedAuthedSession(page, { ...TEST_USER, permissions: [...permissions] });
  await installAdminShellMocks(page, permissions);
}

test.describe("AI extensions", () => {
  test("lists built-in packages and their complete capability contracts", async ({ page }) => {
    await bootstrap(page);
    await mockJsonResponse(page, EXTENSIONS_URL, [EXTENSION]);

    await page.goto("/ai/extensions");

    const main = page.getByRole("main");
    await expect(main.getByRole("heading", { name: "AI Extensions", exact: true })).toBeVisible();
    await expect(main.getByRole("heading", { name: "Ticket Triage" })).toBeVisible();
    await expect(main.getByText(EXTENSION.description)).toBeVisible();
    await expect(main.getByText("Version 1.4.0")).toBeVisible();
    await expect(main.getByText("Built-in", { exact: true })).toBeVisible();
    await expect(main.getByText("Disabled", { exact: true })).toBeVisible();
    await expect(main.getByRole("switch", { name: "Enable or disable Ticket Triage" })).not.toBeChecked();
    await expect(main.getByText("sha256:abc123", { exact: true })).toBeVisible();

    for (const label of [
      "Triggers", "Inputs", "Outputs", "Environment", "Permissions", "Tools", "Skill",
      "Scripts", "Steps", "Validation", "Recovery", "Autonomy",
    ]) {
      await expect(main.getByText(label, { exact: true })).toBeVisible();
    }
    for (const value of [
      "ticket.created", "ticket.subject", "ticket.category", "production", "ticket.search",
      "support-triage", "classify.py", "grounding", "Propose only",
    ]) {
      await expect(main.getByText(value, { exact: true })).toBeVisible();
    }
  });

  test("enables an extension, shows saving state, and invalidates the list", async ({ page }) => {
    await bootstrap(page);
    const items = structuredClone([EXTENSION]);
    const requests: { enabled: boolean }[] = [];
    let release!: () => void;
    const gate = new Promise<void>((resolve) => { release = resolve; });
    await page.route(EXTENSIONS_URL, async (route) => {
      await route.fulfill({ json: items });
    });
    await page.route(TOGGLE_URL, async (route) => {
      const body = route.request().postDataJSON() as { enabled: boolean };
      requests.push(body);
      await gate;
      items[0] = { ...items[0], enabled: body.enabled };
      await route.fulfill({ json: items[0] });
    });

    await page.goto("/ai/extensions");
    const toggle = page.getByRole("switch", { name: "Enable or disable Ticket Triage" });
    await toggle.click();

    await expect(page.getByText("Saving Ticket Triage…", { exact: true })).toBeVisible();
    await expect(toggle).toBeDisabled();
    release();

    await expect(toggle).toBeChecked();
    await expect(page.getByText("Enabled", { exact: true })).toBeVisible();
    await expect(page.getByText("Ticket Triage enabled.", { exact: true })).toBeVisible();
    expect(requests).toEqual([{ enabled: true }]);
  });

  test("keeps the current state and surfaces the API error when disabling fails", async ({ page }) => {
    await bootstrap(page);
    await mockJsonResponse(page, EXTENSIONS_URL, [{ ...EXTENSION, enabled: true }]);
    await mockProblemDetails(page, TOGGLE_URL, 409, {
      title: "Conflict",
      detail: "This extension is required by the active runtime.",
    });

    await page.goto("/ai/extensions");
    const toggle = page.getByRole("switch", { name: "Enable or disable Ticket Triage" });
    await expect(toggle).toBeChecked();
    await toggle.click();

    await expect(page.getByText("This extension is required by the active runtime.", { exact: true })).toBeVisible();
    await expect(toggle).toBeChecked();
    await expect(page.getByText("Enabled", { exact: true })).toBeVisible();
  });

  test("renders loading, empty, and error states", async ({ page }) => {
    await bootstrap(page);
    let release!: () => void;
    const gate = new Promise<void>((resolve) => { release = resolve; });
    await page.route(EXTENSIONS_URL, async (route) => {
      await gate;
      await route.fulfill({ json: [] });
    });
    await page.goto("/ai/extensions");
    await expect(page.getByRole("status", { name: "Loading extensions…" })).toBeVisible();
    release();
    await expect(page.getByRole("heading", { name: "No extensions available" })).toBeVisible();

    await mockProblemDetails(page, EXTENSIONS_URL, 503, { detail: "Extension registry is unavailable." });
    await page.reload();
    await expect(page.getByText("Extension registry is unavailable.", { exact: true })).toBeVisible({ timeout: 15_000 });
    await expect(page.getByRole("button", { name: "Try again" })).toBeVisible();
  });

  test("hides navigation and blocks the route without ManageExtensions", async ({ page }) => {
    const permissions = ADMIN_PERMS.filter((permission) => permission !== "Permissions.Ai.ManageExtensions");
    await bootstrap(page, permissions);
    let extensionRequests = 0;
    await page.route(EXTENSIONS_URL, async (route) => {
      extensionRequests += 1;
      await route.fulfill({ json: [] });
    });

    await page.goto("/ai/extensions");

    await expect(page.getByRole("heading", { name: "You don't hold the permissions to view this surface." })).toBeVisible();
    await expect(page.getByRole("link", { name: "Extensions", exact: true })).toHaveCount(0);
    expect(extensionRequests).toBe(0);
  });
});
