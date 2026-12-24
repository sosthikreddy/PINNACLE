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

import { buildPosAuthHeaders } from "./types";

/**
 * Downloads protected POS CSV/XML/JSON exports using authenticated headers (`X-Owner-Pin` / `x-pinnacle-operator-token`)
 * so browser downloads never hit HTTP 401 on protected endpoints.
 */
export async function downloadAuthenticatedPosFile(
  url: string,
  fallbackFilename: string,
  ownerPin: string,
  operatorToken?: string
): Promise<{ ok: boolean; error?: string }> {
  try {
    const resp = await fetch(url, {
      method: "GET",
      headers: buildPosAuthHeaders(ownerPin, operatorToken)
    });
    if (!resp.ok) {
      const errJson = await resp.json().catch(() => ({} as Record<string, string>));
      return { ok: false, error: errJson.message || errJson.code || `HTTP ${resp.status} while downloading ${fallbackFilename}` };
    }

    const blob = await resp.blob();
    const disp = resp.headers.get("Content-Disposition") ?? "";
    const match = /filename="?([^";]+)"?/i.exec(disp);
    const filename = match?.[1] ?? fallbackFilename;

    const blobUrl = URL.createObjectURL(blob);
    const a = document.createElement("a");
    a.href = blobUrl;
    a.download = filename;
    document.body.appendChild(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(blobUrl), 1500);
    return { ok: true };
  } catch (err) {
    return { ok: false, error: err instanceof Error ? err.message : "Network error during download." };
  }
}

export function formatRsFromMinor(minor: number): string {
  const n = Number.isFinite(minor) ? minor / 100 : 0;
  return `₹${n.toLocaleString("en-IN", { minimumFractionDigits: 2, maximumFractionDigits: 2 })}`;
}
