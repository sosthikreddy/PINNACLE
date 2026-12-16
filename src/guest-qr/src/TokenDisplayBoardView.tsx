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
import { formatMoneyMajor, type LocalLicenseStatus, type TokenQueueItem } from "./types";

interface Props {
  license: LocalLicenseStatus | null;
  onBackToPos: () => void;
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
    // Ignore autoplay blocks
  }
}

export function TokenDisplayBoardView({ license, onBackToPos }: Props) {
  const [tokens, setTokens] = useState<TokenQueueItem[]>([]);
  const [businessDate, setBusinessDate] = useState<string>("");
  const [streamState, setStreamState] = useState<"SSE_LIVE" | "POLL_FALLBACK" | "OFFLINE">("POLL_FALLBACK");
  const [soundEnabled, setSoundEnabled] = useState(true);
  const soundRef = useRef(soundEnabled);

  useEffect(() => {
    soundRef.current = soundEnabled;
  }, [soundEnabled]);

  useEffect(() => {
    let closed = false;
    let source: EventSource | null = null;
    let pollTimer: number | null = null;

    async function loadSnapshot() {
      try {
        const resp = await fetch("/api/local-pos/tokens");
        if (!resp.ok) return;
        const json = (await resp.json()) as { businessDate?: string; tokens?: TokenQueueItem[] };
        if (closed) return;
        if (json.businessDate) setBusinessDate(json.businessDate);
        if (Array.isArray(json.tokens)) setTokens(json.tokens);
      } catch {
        if (!closed) setStreamState("OFFLINE");
      }
    }

    void loadSnapshot();

    if (typeof EventSource !== "undefined") {
      source = new EventSource("/api/local-pos/tokens/stream");
      source.onopen = () => {
        if (!closed) setStreamState("SSE_LIVE");
      };
      source.onerror = () => {
        if (!closed) setStreamState("POLL_FALLBACK");
      };
      source.addEventListener("snapshot", (ev) => {
        try {
          const json = JSON.parse((ev as MessageEvent).data) as { businessDate?: string; tokens?: TokenQueueItem[] };
          if (closed) return;
          setStreamState("SSE_LIVE");
          if (json.businessDate) setBusinessDate(json.businessDate);
          if (Array.isArray(json.tokens)) setTokens(json.tokens);
        } catch {
          // Ignore
        }
      });
      source.addEventListener("token_update", (ev) => {
        try {
          const updated = JSON.parse((ev as MessageEvent).data) as TokenQueueItem;
          if (closed) return;
          if (updated.status === "READY" && soundRef.current) {
            playReadyChime();
          }
          setTokens((prev) => {
            const without = prev.filter((t) => t.tokenId !== updated.tokenId);
            if (updated.status === "COLLECTED") return without;
            return [...without, updated].sort((a, b) => a.tokenNumber - b.tokenNumber);
          });
        } catch {
          // Ignore
        }
      });
    } else {
      pollTimer = window.setInterval(() => void loadSnapshot(), 3000);
    }

    return () => {
      closed = true;
      source?.close();
      if (pollTimer !== null) window.clearInterval(pollTimer);
    };
  }, []);

  const readyTokens = useMemo(() => tokens.filter((t) => t.status === "READY"), [tokens]);
  const preparingTokens = useMemo(() => tokens.filter((t) => t.status === "PREPARING"), [tokens]);

  return (
    <div className="pnc-animate-in">
      <section className="pnc-card" style={{ marginBottom: 16 }}>
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: 12 }}>
          <div>
            <h1 style={{ margin: 0, fontSize: 22 }}>
              {license?.outletName ?? "PINNACLE Counter"} &mdash; Order Token Display
            </h1>
            <div style={{ fontSize: 13, color: "var(--pnc-text-muted)", marginTop: 4 }}>
              Route: <code>/local-pos/token-display</code> &bull; Business Date: <strong>{businessDate || "Today"}</strong>
            </div>
          </div>
          <div style={{ display: "flex", gap: 8, alignItems: "center", flexWrap: "wrap" }}>
            <span className={`pnc-badge ${streamState === "SSE_LIVE" ? "pnc-badge-active" : "pnc-badge-accent"}`}>
              <span className="pnc-dot-pulse" />
              {streamState === "SSE_LIVE" ? "LIVE PUSH (SSE)" : streamState === "POLL_FALLBACK" ? "AUTO-SYNC" : "OFFLINE"}
            </span>
            <button type="button" className="pnc-btn" onClick={() => setSoundEnabled(!soundEnabled)}>
              Chime: {soundEnabled ? "ON" : "OFF"}
            </button>
            <button type="button" className="pnc-btn" onClick={onBackToPos}>Back to Register</button>
          </div>
        </div>
      </section>

      <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fit, minmax(320px, 1fr))", gap: 18 }}>
        {/* READY FOR PICKUP */}
        <section className="pnc-card" style={{ borderColor: "var(--pnc-emerald)" }}>
          <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", marginBottom: 14 }}>
            <h2 style={{ margin: 0, color: "var(--pnc-emerald)" }}>READY FOR PICKUP</h2>
            <span className="pnc-badge pnc-badge-active">{readyTokens.length} Ready</span>
          </div>
          {readyTokens.length === 0 ? (
            <p style={{ color: "var(--pnc-text-muted)", padding: "24px 0", textAlign: "center" }}>
              No completed orders waiting at the counter right now.
            </p>
          ) : (
            <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fill, minmax(135px, 1fr))", gap: 12 }}>
              {readyTokens.map((tok) => (
                <div
                  key={tok.tokenId}
                  style={{
                    padding: 16,
                    borderRadius: 16,
                    textAlign: "center",
                    background: "var(--pnc-emerald-soft)",
                    border: "2px solid var(--pnc-emerald)"
                  }}
                >
                  <div style={{ fontSize: 38, fontWeight: 900, letterSpacing: 1, color: "var(--pnc-emerald)" }}>
                    {tok.tokenDisplayNumber}
                  </div>
                  <div style={{ fontSize: 11.5, color: "var(--pnc-text-secondary)", marginTop: 4 }}>
                    {tok.invoiceNumber ?? "Order"}
                    {tok.grandTotalMinor ? ` • INR ${formatMoneyMajor(tok.grandTotalMinor)}` : ""}
                  </div>
                </div>
              ))}
            </div>
          )}
        </section>

        {/* PREPARING IN KITCHEN */}
        <section className="pnc-card">
          <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center", marginBottom: 14 }}>
            <h2 style={{ margin: 0, color: "var(--pnc-accent)" }}>PREPARING</h2>
            <span className="pnc-badge pnc-badge-accent">{preparingTokens.length} Active</span>
          </div>
          {preparingTokens.length === 0 ? (
            <p style={{ color: "var(--pnc-text-muted)", padding: "24px 0", textAlign: "center" }}>
              Kitchen queue is currently clear.
            </p>
          ) : (
            <div style={{ display: "grid", gridTemplateColumns: "repeat(auto-fill, minmax(120px, 1fr))", gap: 12 }}>
              {preparingTokens.map((tok) => (
                <div
                  key={tok.tokenId}
                  style={{
                    padding: 14,
                    borderRadius: 14,
                    textAlign: "center",
                    background: "var(--pnc-surface-muted)",
                    border: "1px solid var(--pnc-border)"
                  }}
                >
                  <div style={{ fontSize: 30, fontWeight: 800, color: "var(--pnc-text)" }}>
                    {tok.tokenDisplayNumber}
                  </div>
                  <div style={{ fontSize: 11, color: "var(--pnc-text-muted)", marginTop: 4 }}>
                    {tok.invoiceNumber ?? "Preparing"}
                  </div>
                </div>
              ))}
            </div>
          )}
        </section>
      </div>
    </div>
  );
}
