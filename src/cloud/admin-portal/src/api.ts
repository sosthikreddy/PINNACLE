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

export type AdminFetch = (path: string, init?: { method?: string; body?: unknown }) => Promise<Response>;

export type Notify = (tone: "ok" | "danger", text: string) => void;

export function createAdminFetch(token: string, onUnauthorized: () => void): AdminFetch {
  return async (path, init) => {
    const resp = await fetch(path, {
      method: init?.method ?? "GET",
      headers: {
        Authorization: `Bearer ${token}`,
        ...(init?.body !== undefined ? { "Content-Type": "application/json" } : {})
      },
      body: init?.body !== undefined ? JSON.stringify(init.body) : undefined
    });
    if (resp.status === 401) onUnauthorized();
    return resp;
  };
}

export async function readJson<T>(resp: Response): Promise<T> {
  try {
    return (await resp.json()) as T;
  } catch {
    return {} as T;
  }
}

export function errorMessage(ex: unknown): string {
  return ex instanceof Error ? ex.message : String(ex);
}
