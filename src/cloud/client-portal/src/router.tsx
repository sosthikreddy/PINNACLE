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

import React, { createContext, useCallback, useContext, useEffect, useState } from "react";

export type CustomerRoute =
  | "/"
  | "/features"
  | "/features/pos"
  | "/features/inventory"
  | "/features/billing"
  | "/features/multi-outlet"
  | "/integrations"
  | "/pricing"
  | "/about"
  | "/contact"
  | "/faq"
  | "/login"
  | "/signup"
  | "/verify"
  | "/signup-success"
  | "/portal/onboarding"
  | "/portal/dashboard"
  | "/portal/restaurant"
  | "/portal/outlets"
  | "/portal/subscription"
  | "/portal/billing"
  | "/portal/invoices"
  | "/portal/licenses"
  | "/portal/devices"
  | "/portal/downloads"
  | "/portal/settings"
  | "/portal/support";

interface RouterState {
  pathname: string;
  search: string;
  navigate: (to: string, opts?: { replace?: boolean }) => void;
  query: URLSearchParams;
}

const RouterContext = createContext<RouterState>({
  pathname: "/",
  search: "",
  navigate: () => undefined,
  query: new URLSearchParams()
});

function readLocation(): { pathname: string; search: string } {
  if (typeof window === "undefined") {
    return { pathname: "/", search: "" };
  }
  const clean = window.location.pathname.replace(/\/+$/, "") || "/";
  return { pathname: clean, search: window.location.search || "" };
}

export const CustomerRouterProvider: React.FC<{ children: React.ReactNode }> = ({ children }) => {
  const [loc, setLoc] = useState(readLocation);

  useEffect(() => {
    const onPop = () => setLoc(readLocation());
    window.addEventListener("popstate", onPop);
    return () => window.removeEventListener("popstate", onPop);
  }, []);

  const navigate = useCallback((to: string, opts?: { replace?: boolean }) => {
    const targetUrl = new URL(to, window.location.origin);
    const nextPath = targetUrl.pathname.replace(/\/+$/, "") || "/";
    const nextFull = `${nextPath}${targetUrl.search}`;

    if (opts?.replace) {
      window.history.replaceState({}, "", nextFull);
    } else {
      window.history.pushState({}, "", nextFull);
    }
    setLoc({ pathname: nextPath, search: targetUrl.search });
    window.scrollTo({ top: 0, behavior: "auto" });
  }, []);

  const query = new URLSearchParams(loc.search);

  return (
    <RouterContext.Provider value={{ pathname: loc.pathname, search: loc.search, navigate, query }}>
      {children}
    </RouterContext.Provider>
  );
};

export function useCustomerRouter(): RouterState {
  return useContext(RouterContext);
}

export const AppLink: React.FC<
  React.AnchorHTMLAttributes<HTMLAnchorElement> & { to: string; replace?: boolean }
> = ({ to, replace, onClick, children, ...rest }) => {
  const { navigate } = useCustomerRouter();
  return (
    <a
      href={to}
      onClick={(e) => {
        if (onClick) onClick(e);
        if (
          e.defaultPrevented ||
          e.button !== 0 ||
          e.metaKey ||
          e.ctrlKey ||
          e.shiftKey ||
          e.altKey
        ) {
          return;
        }
        e.preventDefault();
        navigate(to, { replace });
      }}
      {...rest}
    >
      {children}
    </a>
  );
};
