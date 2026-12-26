import type { NextConfig } from "next";

// Inside Docker the backend is reachable at http://backend:8080; locally at :5080.
const backend = process.env.BACKEND_INTERNAL_URL ?? "http://localhost:5080";

const nextConfig: NextConfig = {
  output: "standalone",
  // Gzip stays on for pages and scripts. The API sends "no-transform" with every event stream,
  // because gzip would hold a streamed answer back until it is complete.
  experimental: {
    // The proxy drops a request after 30 idle seconds by default. Loading a big model, or reading
    // a long prompt before the first token, takes longer. 0 does not mean "off" here.
    proxyTimeout: 30 * 60 * 1000,
    // Rewrites pass on only this much of a request body (10 MB by default) and keep it in memory.
    // Documents may be 32 MB. Do not raise it for model files: they would have to fit in memory.
    proxyClientMaxBodySize: "33mb",
  },
  // Tailwind v4 is a Turbopack loader, not a PostCSS plugin. Without this rule
  // `@theme` and every utility class are passed through untouched.
  turbopack: {
    rules: {
      "*.css": {
        loaders: ["@tailwindcss/turbopack"],
        as: "*.css",
      },
    },
  },
  async rewrites() {
    return [
      { source: "/api/:path*", destination: `${backend}/api/:path*` },
      { source: "/v1/:path*", destination: `${backend}/v1/:path*` },
    ];
  },
  async headers() {
    return [
      {
        source: "/:path*",
        headers: [
          // No other site may show the console in a frame and trick somebody into pressing its buttons.
          { key: "X-Frame-Options", value: "DENY" },
          { key: "X-Content-Type-Options", value: "nosniff" },
          { key: "Referrer-Policy", value: "same-origin" },
        ],
      },
      {
        source: "/api/:path*",
        headers: [{ key: "Cache-Control", value: "no-store" }],
      },
    ];
  },
};

export default nextConfig;
