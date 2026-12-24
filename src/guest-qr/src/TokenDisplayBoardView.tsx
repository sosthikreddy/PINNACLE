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

import { useEffect, useMemo, useRef, useState } from "react";
import { formatRsFromMinor } from "./posHelpers";
import { buildPosAuthHeaders, type LocalLicenseStatus, type TokenQueueItem } from "./types";

interface Props {
  license: LocalLicenseStatus | null;
  onBackToPos: () => void;
  ownerPin?: string;
  operatorToken?: string;
}

function playReadyChime() {
  try {
    const Ctx = window.AudioContext || (window as unknown as { webkitAudioContext: typeof AudioContext }).webkitAudioContext;
    if (!Ctx) return;
    const ctx = new Ctx();
    const osc = ctx.createOscillator();
    const gain = ctx.createGain();
    osc.type = "sine";
    osc.frequency.setValueAtTime(784, ctx.currentTime);
    osc.frequency.exponentialRampToValueAtTime(1046, ctx.currentTime + 0.16);
    gain.gain.setValueAtTime(0.12, ctx.currentTime);
    gain.gain.exponentialRampToValueAtTime(0.001, ctx.currentTime + 0.45);
    osc.connect(gain);
    gain.connect(ctx.destination);
    osc.start();
    osc.stop(ctx.currentTime + 0.46);
  } catch {
    // Ignore autoplay restrictions
  }
}

export function TokenDisplayBoardView({ license, onBackToPos, ownerPin, operatorToken }: Props) {
  const [tokens, setTokens] = useState<TokenQueueItem[]>([]);
  const [businessDate, setBusinessDate] = useState<string>("");
  const [streamState, setStreamState] = useState<"SSE_LIVE" | "POLL_FALLBACK" | "OFFLINE">("POLL_FALLBACK");
  const [soundEnabled, setSoundEnabled] = useState(true);
  const [opErr, setOpErr] = useState("");
  const soundRef = useRef(soundEnabled);

  useEffect(() => {
    soundRef.current = soundEnabled;
  }, [soundEnabled]);

  async function loadSnapshot(signalClosed?: { current: boolean }) {
    try {
      const resp = await fetch("/api/local-pos/tokens");
      if (!resp.ok) return;
      const json = (await resp.json()) as { businessDate?: string; tokens?: TokenQueueItem[] };
      if (signalClosed?.current) return;
      if (json.businessDate) setBusinessDate(json.businessDate);
      if (Array.isArray(json.tokens)) setTokens(json.tokens);
    } catch {
      if (!signalClosed?.current) setStreamState("OFFLINE");
    }
  }

  useEffect(() => {
    const closed = { current: false };
    let source: EventSource | null = null;
    let pollTimer: number | null = null;

    void loadSnapshot(closed);

    if (typeof EventSource !== "undefined") {
      source = new EventSource("/api/local-pos/tokens/stream");
      source.onopen = () => {
        if (!closed.current) setStreamState("SSE_LIVE");
      };
      source.onerror = () => {
        if (!closed.current) setStreamState("POLL_FALLBACK");
      };
      source.addEventListener("snapshot", (ev) => {
        try {
          const json = JSON.parse((ev as MessageEvent).data) as { businessDate?: string; tokens?: TokenQueueItem[] };
          if (closed.current) return;
          setStreamState("SSE_LIVE");
          if (json.businessDate) setBusinessDate(json.businessDate);
          if (Array.isArray(json.tokens)) setTokens(json.tokens);
        } catch {
          // Ignore malformed frame
        }
      });
      source.addEventListener("token_update", (ev) => {
        try {
          const updated = JSON.parse((ev as MessageEvent).data) as TokenQueueItem;
          if (closed.current) return;
          if (updated.status === "READY" && soundRef.current) {
            playReadyChime();
          }
          setTokens((prev) => {
            const without = prev.filter((t) => t.tokenId !== updated.tokenId);
            if (updated.status === "COLLECTED") return without;
            return [...without, updated].sort((a, b) => a.tokenNumber - b.tokenNumber);
          });
        } catch {
          // Ignore malformed frame
        }
      });
    } else {
      pollTimer = window.setInterval(() => void loadSnapshot(closed), 3000);
    }

    return () => {
      closed.current = true;
      source?.close();
      if (pollTimer !== null) window.clearInterval(pollTimer);
    };
  }, []);

  async function advanceTokenStatus(tokenId: string, nextStatus: "READY" | "COLLECTED") {
    if (!ownerPin && !operatorToken) return;
    setOpErr("");
    try {
      const resp = await fetch(`/api/local-pos/tokens/${tokenId}/status`, {
        method: "POST",
        headers: buildPosAuthHeaders(ownerPin ?? "", operatorToken),
        body: JSON.stringify({ nextStatus })
      });
      if (!resp.ok) {
        const d = await resp.json().catch(() => ({}));
        setOpErr(d.message || d.code || "Could not update token status.");
        return;
      }
      await loadSnapshot();
    } catch {
      setOpErr("Could not reach token queue endpoint.");
    }
  }

  const readyTokens = useMemo(() => tokens.filter((t) => t.status === "READY"), [tokens]);
  const preparingTokens = useMemo(() => tokens.filter((t) => t.status === "PREPARING"), [tokens]);
  const canOperate = Boolean(ownerPin || operatorToken);

  return (
    <div style={{ display: "grid", gap: 16 }}>
      {opErr && <div className="pnc-toast pnc-toast-danger">{opErr}</div>}

      <section className="pnc-card">
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 12 }}>
          <div>
            <h1 style={{ margin: 0, fontSize: 22 }}>
              {license?.outletName ?? "PINNACLE Counter"} &mdash; Customer Pickup Token Display
            </h1>
            <div style={{ fontSize: 13, color: "var(--pnc-text-muted)", marginTop: 4 }}>
              Live Customer Pickup Screen &bull; Business Date: <strong>{businessDate || "Today"}</strong>
            </div>
          </div>
          <div style={{ display: "flex", gap: 8, alignItems: "center", flexWrap: "wrap" }}>
            <span className={`pnc-badge ${streamState === "SSE_LIVE" ? "pnc-badge-emerald" : "pnc-badge-gold"}`}>
              {streamState === "SSE_LIVE" ? "LIVE PUSH (SSE)" : streamState === "POLL_FALLBACK" ? "AUTO-SYNC" : "OFFLINE"}
            </span>
            <button type="button" className="pnc-btn pnc-btn-sm" onClick={() => setSoundEnabled(!soundEnabled)}>
              Chime: {soundEnabled ? "ON" : "OFF"}
            </button>
            <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-primary" onClick={onBackToPos}>
              Back to Register
            </button>
          </div>
        </div>
      </section>

      <div className="pnc-token-split">
        <section className="pnc-token-col-ready">
          <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", marginBottom: 14 }}>
            <div>
              <h2 style={{ margin: 0, color: "var(--pnc-emerald)", fontSize: 20 }}>READY FOR PICKUP</h2>
              <small style={{ color: "var(--pnc-text-muted)" }}>Please collect your order at the pickup counter</small>
            </div>
            <span className="pnc-badge pnc-badge-emerald" style={{ fontSize: 14 }}>{readyTokens.length}</span>
          </div>

          {readyTokens.length === 0 ? (
            <p style={{ color: "var(--pnc-text-muted)", padding: "36px 0", textAlign: "center", margin: 0 }}>
              No completed tokens awaiting counter handoff.
            </p>
          ) : (
            <div style={{ display: "grid", gap: 10 }}>
              {readyTokens.map((tok) => (
                <div
                  key={tok.tokenId}
                  style={{
                    padding: 14,
                    borderRadius: 12,
                    border: "1px solid rgba(5, 150, 105, 0.3)",
                    background: "var(--pnc-emerald-soft)",
                    display: "flex",
                    justifyContent: "space-between",
                    alignItems: "center",
                    flexWrap: "wrap",
                    gap: 10
                  }}
                >
                  <div style={{ display: "flex", alignItems: "center", gap: 14 }}>
                    <div className="pnc-mono" style={{ fontSize: 30, fontWeight: 800, color: "var(--pnc-emerald)" }}>
                      {tok.tokenDisplayNumber}
                    </div>
                    <div>
                      <strong>{tok.invoiceNumber ? `Invoice ${tok.invoiceNumber}` : "Ready at Counter"}</strong>
                      {tok.grandTotalMinor ? <div className="pnc-mono" style={{ fontSize: 12.5 }}>{formatRsFromMinor(tok.grandTotalMinor)}</div> : null}
                    </div>
                  </div>
                  <div style={{ display: "flex", gap: 8, alignItems: "center" }}>
                    <span className="pnc-badge pnc-badge-emerald">Ready</span>
                    {canOperate && (
                      <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-primary" onClick={() => void advanceTokenStatus(tok.tokenId, "COLLECTED")}>
                        Mark Collected
                      </button>
                    )}
                  </div>
                </div>
              ))}
            </div>
          )}
        </section>

        <section className="pnc-token-col-prep">
          <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", marginBottom: 14 }}>
            <div>
              <h2 style={{ margin: 0, color: "var(--pnc-accent)", fontSize: 20 }}>PREPARING IN KITCHEN</h2>
              <small style={{ color: "var(--pnc-text-muted)" }}>Your order is being freshly prepared</small>
            </div>
            <span className="pnc-badge pnc-badge-gold" style={{ fontSize: 14 }}>{preparingTokens.length}</span>
          </div>

          {preparingTokens.length === 0 ? (
            <p style={{ color: "var(--pnc-text-muted)", padding: "36px 0", textAlign: "center", margin: 0 }}>
              Kitchen queue is currently caught up.
            </p>
          ) : (
            <div className="pnc-grid-2">
              {preparingTokens.map((tok) => (
                <div
                  key={tok.tokenId}
                  style={{
                    padding: 14,
                    borderRadius: 12,
                    border: "1px solid var(--pnc-border)",
                    background: "var(--pnc-surface-low)",
                    display: "flex",
                    justifyContent: "space-between",
                    alignItems: "center",
                    gap: 8
                  }}
                >
                  <div>
                    <div className="pnc-mono" style={{ fontSize: 24, fontWeight: 800 }}>
                      {tok.tokenDisplayNumber}
                    </div>
                    <small style={{ color: "var(--pnc-text-muted)" }}>In Progress</small>
                  </div>
                  {canOperate ? (
                    <button type="button" className="pnc-btn pnc-btn-sm pnc-btn-emerald" onClick={() => void advanceTokenStatus(tok.tokenId, "READY")}>
                      Mark Ready
                    </button>
                  ) : (
                    <span className="pnc-badge pnc-badge-gold">Preparing</span>
                  )}
                </div>
              ))}
            </div>
          )}
        </section>
      </div>
    </div>
  );
}
