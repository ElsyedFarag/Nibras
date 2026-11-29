/// <reference types="vitest" />
import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

// الواجهة تُخدم من أصل واحد مع /api عبر الوكيل، فيصل كوكي التجديد (SameSite=Strict) دون CORS.
const target = process.env.NIBRAS_API ?? "https://localhost:63304";

export default defineConfig({
  plugins: [react()],
  server: { port: 5173, proxy: { "/api": { target, changeOrigin: true, secure: false } } },
  test: { environment: "jsdom", globals: true, setupFiles: ["./src/test/setup.ts"], css: false, testTimeout: 20000 }
});
