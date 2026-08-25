import { defineConfig } from "vitest/config";
import react from "@vitejs/plugin-react";

// Dev-server proxy target is env-overridable rather than a bare literal —
// defaults to the docker-compose api service's published port (5000:8080),
// which is what every doc in this repo documents as the API's base URL.
const devProxyTarget = process.env.VITE_DEV_PROXY_TARGET ?? "http://localhost:5000";

export default defineConfig({
  plugins: [react()],
  server: {
    proxy: {
      "/api": {
        target: devProxyTarget,
        changeOrigin: true,
        rewrite: (path) => path.replace(/^\/api/, ""),
      },
    },
  },
  test: {
    globals: true,
    environment: "jsdom",
    setupFiles: "./src/test-setup.ts",
  },
});
