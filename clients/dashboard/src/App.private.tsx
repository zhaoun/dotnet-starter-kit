import { RouterProvider } from "react-router-dom";
import { QueryClientProvider } from "@tanstack/react-query";
import { queryClient } from "@/lib/query-client";
import { AuthProvider } from "@/auth/auth-context";
import { ThemeProvider } from "@/components/theme/theme-provider";
import { CommandPaletteProvider } from "@/components/command-palette/command-palette";
import { FshToaster } from "@/components/fsh-toaster";
import { router } from "@/routes.private";

/**
 * The private edition's provider tree — identical to <App /> except for the router it hands to
 * RouterProvider. Keeping the providers duplicated here (rather than parameterising App with a router)
 * is what lets the private bundle exclude every route the SaaS entry statically reaches; a shared App
 * would import the shared route table and pull the billing screens back in.
 */
export function App() {
  return (
    <ThemeProvider>
      <QueryClientProvider client={queryClient}>
        <AuthProvider>
          <CommandPaletteProvider>
            <RouterProvider router={router} />
            <FshToaster />
          </CommandPaletteProvider>
        </AuthProvider>
      </QueryClientProvider>
    </ThemeProvider>
  );
}
