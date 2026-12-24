/*
 * Copyright (c) 2026 PINNACLE Software Technologies Pvt. Ltd. All Rights Reserved.
 * Proprietary and Confidential. This software, including its native executables, source code, database schemas,
 * Protobuf protocols, hardware driver abstractions, UI/UX designs, icons, documentation, and cryptographic
 * licensing mechanisms ("PINNACLE Platform"), is protected under applicable national copyright laws (including the
 * Indian Copyright Act, 1957, the U.S. Copyright Act / DMCA, and international treaties under the Berne
 * Convention and WIPO).
 *
 * Strict Prohibitions: Except as explicitly authorized in a signed commercial license agreement with PINNACLE,
 * no party may copy, reproduce, distribute, sublicense, rent, lease, decompile, disassemble, reverse-engineer,
 * bypass licensing/TPM/Ed25519 protections, scrape protocols, or create derivative works from any part of the
 * PINNACLE Platform. Unauthorized use, piracy, or infringement will be prosecuted to the fullest extent of civil and
 * criminal law.
 */

import http from "node:http";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const repoRoot = path.resolve(__dirname, "..");

const CLIENT_DIST = process.env.PINNACLE_CLIENT_DIST || path.join(repoRoot, "src", "cloud", "client-portal", "dist");
const ADMIN_DIST = process.env.PINNACLE_ADMIN_DIST || path.join(repoRoot, "src", "cloud", "admin-portal", "dist");
const CONTROL_PLANE_PORT = Number(process.env.PINNACLE_CONTROLPLANE_INTERNAL_PORT || 5050);
const LOCAL_QR_PORT = Number(process.env.PINNACLE_LOCAL_QR_PORT || 5080);
const EDGE_RELAY_PORT = Number(process.env.PINNACLE_EDGE_RELAY_PORT || 5090);
const CLIENT_GATEWAY_PORT = Number(process.env.PINNACLE_CLIENT_GATEWAY_PORT || 5000);
const ADMIN_GATEWAY_PORT = Number(process.env.PINNACLE_ADMIN_GATEWAY_PORT || 5500);

const MIME_TYPES = {
  ".html": "text/html; charset=utf-8",
  ".js": "application/javascript; charset=utf-8",
  ".mjs": "application/javascript; charset=utf-8",
  ".css": "text/css; charset=utf-8",
  ".json": "application/json; charset=utf-8",
  ".svg": "image/svg+xml",
  ".png": "image/png",
  ".ico": "image/x-icon",
  ".webp": "image/webp",
  ".txt": "text/plain; charset=utf-8",
  ".woff2": "font/woff2"
};

function serveSpaStatic(rootDir, urlPath, res, extraHeaders) {
  const safePath = decodeURIComponent(urlPath.split("?")[0]).replace(/^\/+/, "");
  let target = path.resolve(rootDir, safePath || "index.html");
  const rootResolved = path.resolve(rootDir);

  if (!target.startsWith(rootResolved)) {
    res.writeHead(403, extraHeaders);
    res.end("Forbidden");
    return;
  }

  if (!fs.existsSync(target) || fs.statSync(target).isDirectory()) {
    const ext = path.extname(target);
    if (ext && ext !== ".html") {
      res.writeHead(404, extraHeaders);
      res.end("Not Found");
      return;
    }
    target = path.join(rootResolved, "index.html");
  }

  if (!fs.existsSync(target)) {
    res.writeHead(404, extraHeaders);
    res.end("Missing static bundle: " + target);
    return;
  }

  const ext = path.extname(target).toLowerCase();
  const headers = {
    ...extraHeaders,
    "Content-Type": MIME_TYPES[ext] || "application/octet-stream"
  };
  res.writeHead(200, headers);
  fs.createReadStream(target).pipe(res);
}

function proxyRequest(req, res, targetPort, targetPath, extraReqHeaders = {}, extraResHeaders = {}) {
  const headers = {
    ...req.headers,
    host: req.headers.host || `127.0.0.1:${CLIENT_GATEWAY_PORT}`,
    "x-forwarded-proto": "http",
    "x-real-ip": req.socket.remoteAddress || "127.0.0.1",
    ...extraReqHeaders
  };

  const upstream = http.request(
    {
      hostname: "127.0.0.1",
      port: targetPort,
      path: targetPath,
      method: req.method,
      headers
    },
    (upRes) => {
      const mergedHeaders = { ...upRes.headers, ...extraResHeaders };
      res.writeHead(upRes.statusCode || 502, mergedHeaders);
      upRes.pipe(res);
    }
  );

  upstream.on("error", (err) => {
    if (!res.headersSent) {
      res.writeHead(502, { "Content-Type": "application/json", ...extraResHeaders });
    }
    res.end(JSON.stringify({ error: "UPSTREAM_UNAVAILABLE", message: err.message }));
  });

  req.pipe(upstream);
}

const LOCAL_SPA_PREFIXES = ["/guest", "/menu-studio", "/local-pos", "/direct-order", "/install-apps"];

const clientServer = http.createServer((req, res) => {
  const rawUrl = req.url || "/";
  const qIdx = rawUrl.indexOf("?");
  const pathname = qIdx >= 0 ? rawUrl.slice(0, qIdx) : rawUrl;
  const search = qIdx >= 0 ? rawUrl.slice(qIdx) : "";

  const secHeaders = {
    "X-Content-Type-Options": "nosniff",
    "X-Frame-Options": "DENY",
    "Referrer-Policy": "strict-origin-when-cross-origin"
  };

  if (pathname === "/api/v1/admin" || pathname.startsWith("/api/v1/admin/")) {
    res.writeHead(404, secHeaders);
    res.end();
    return;
  }

  if (pathname.startsWith("/downloads/") || pathname.startsWith("/apks/")) {
    res.writeHead(403, secHeaders);
    res.end();
    return;
  }

  if (pathname === "/owner-dashboard" || pathname.startsWith("/owner-dashboard/")) {
    res.writeHead(302, { ...secHeaders, Location: "/portal/dashboard" });
    res.end();
    return;
  }

  for (const prefix of LOCAL_SPA_PREFIXES) {
    if (pathname === prefix) {
      res.writeHead(301, { ...secHeaders, Location: `${prefix}/${search}` });
      res.end();
      return;
    }
    if (pathname.startsWith(`${prefix}/`)) {
      const stripped = pathname.slice(prefix.length) || "/";
      proxyRequest(req, res, LOCAL_QR_PORT, stripped + search, {}, secHeaders);
      return;
    }
  }

  if (
    pathname.startsWith("/api/guest/") ||
    pathname.startsWith("/api/outlet/") ||
    pathname.startsWith("/api/local-pos/") ||
    pathname.startsWith("/api/direct-order/") ||
    pathname.startsWith("/api/staff/")
  ) {
    proxyRequest(req, res, LOCAL_QR_PORT, rawUrl, {}, secHeaders);
    return;
  }

  if (pathname === "/relay" || pathname.startsWith("/relay/")) {
    const stripped = pathname === "/relay" ? "/" : pathname.slice("/relay".length);
    proxyRequest(req, res, EDGE_RELAY_PORT, stripped + search, {}, secHeaders);
    return;
  }

  if (
    pathname === "/health" ||
    pathname.startsWith("/api/v1/")
  ) {
    proxyRequest(
      req,
      res,
      CONTROL_PLANE_PORT,
      rawUrl,
      { "x-pinnacle-zone": "public-client" },
      secHeaders
    );
    return;
  }

  serveSpaStatic(CLIENT_DIST, rawUrl, res, secHeaders);
});

const adminServer = http.createServer((req, res) => {
  const rawUrl = req.url || "/";
  const qIdx = rawUrl.indexOf("?");
  const pathname = qIdx >= 0 ? rawUrl.slice(0, qIdx) : rawUrl;

  const secHeaders = {
    "X-Content-Type-Options": "nosniff",
    "X-Frame-Options": "DENY",
    "Referrer-Policy": "no-referrer"
  };

  if (
    pathname === "/health" ||
    pathname.startsWith("/api/v1/admin") ||
    pathname.startsWith("/api/v1/catalog") ||
    pathname.startsWith("/api/v1/public") ||
    pathname.startsWith("/api/v1/onboarding")
  ) {
    proxyRequest(
      req,
      res,
      CONTROL_PLANE_PORT,
      rawUrl,
      { "x-pinnacle-zone": "isolated-admin" },
      secHeaders
    );
    return;
  }

  serveSpaStatic(ADMIN_DIST, rawUrl, res, secHeaders);
});

clientServer.listen(CLIENT_GATEWAY_PORT, "127.0.0.1", () => {
  console.log(`PINNACLE Client & Guest Gateway listening on http://127.0.0.1:${CLIENT_GATEWAY_PORT}`);
});

adminServer.listen(ADMIN_GATEWAY_PORT, "127.0.0.1", () => {
  console.log(`PINNACLE Isolated Admin Gateway listening on http://127.0.0.1:${ADMIN_GATEWAY_PORT}`);
});
