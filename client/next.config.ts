import type { NextConfig } from "next";
import { loadEnvConfig } from "@next/env";
import path from "path";

// Load centralized root .env
loadEnvConfig(path.resolve(__dirname, ".."));
loadEnvConfig(process.cwd());

const nextConfig: NextConfig = {
  output: "standalone",
  // Next's built-in gzip buffers the whole response before sending it, which
  // breaks long-lived streams (SSE build/deploy logs never flush). Nginx (or
  // the platform we deploy behind) handles compression for everything else.
  compress: false,
  // The dev-mode route indicator (bottom-left corner badge) overlaps real
  // page content on narrow viewports (e.g. the mobile "Projects" heading) —
  // it's dev-only tooling, not part of the shipped product, so turn it off
  // rather than let it visually collide with the UI during local testing.
  devIndicators: false,
  poweredByHeader: false,
  async headers() {
    return [
      {
        source: "/:path*",
        headers: [
          { key: "Strict-Transport-Security", value: "max-age=31536000; includeSubDomains" },
          { key: "X-Frame-Options", value: "DENY" },
          { key: "X-Content-Type-Options", value: "nosniff" },
          { key: "Referrer-Policy", value: "strict-origin-when-cross-origin" },
          { key: "Permissions-Policy", value: "camera=(), microphone=(), geolocation=()" },
        ],
      },
    ];
  },
};

export default nextConfig;
