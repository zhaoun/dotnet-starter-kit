import { defineConfig, devices } from "@playwright/test";

// Route-mocked tests for the private entry. Keeping this suite outside ./tests means the ordinary SaaS
// Playwright run never tries to visit private-only routes against its own router.
export default defineConfig({
  testDir: "./tests-private",
  fullyParallel: true,
  forbidOnly: !!process.env.CI,
  retries: process.env.CI ? 2 : 0,
  workers: process.env.CI ? 2 : undefined,
  reporter: process.env.CI ? [["github"], ["html", { open: "never" }]] : "list",
  use: {
    baseURL: "http://localhost:5175",
    trace: "on-first-retry",
    storageState: {
      cookies: [],
      origins: [
        { origin: "http://localhost:5175", localStorage: [{ name: "fsh.dashboard.lng", value: "en-US" }] },
      ],
    },
    actionTimeout: 10_000,
    navigationTimeout: 15_000,
  },
  expect: { timeout: 10_000 },
  projects: [{ name: "chromium", use: { ...devices["Desktop Chrome"] } }],
  webServer: {
    command: "npm run dev:private",
    url: "http://localhost:5175",
    reuseExistingServer: !process.env.CI,
    timeout: 60_000,
    stdout: "ignore",
    stderr: "pipe",
  },
});
