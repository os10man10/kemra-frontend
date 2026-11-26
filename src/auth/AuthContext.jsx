import { useCallback, useEffect, useState } from "react";
import { getSession } from "../services/auth";
import { classifySession } from "./sessionState";
import { AuthContext } from "./sessionContext";

// Session state lives only in memory. A reload re-checks the cookie via /session;
// nothing is written to localStorage or sessionStorage.
async function readSessionState() {
  try {
    const session = await getSession();
    return classifySession(session, null);
  } catch (requestError) {
    // getSession throws only for non-401 responses or a failed network request.
    return classifySession(null, requestError);
  }
}

export function AuthProvider({ children }) {
  const [status, setStatus] = useState("checking");
  const [error, setError] = useState(null);

  const applySession = useCallback((next) => {
    setStatus(next.status);
    setError(next.error);
  }, []);

  const refreshSession = useCallback(async () => {
    setStatus("checking");
    setError(null);
    const next = await readSessionState();
    applySession(next);
    return next.status === "authenticated";
  }, [applySession]);

  useEffect(() => {
    let active = true;
    // Await the network probe before applying state; no synchronous setState in the effect.
    void readSessionState().then((next) => {
      if (active) applySession(next);
    });
    return () => {
      active = false;
    };
  }, [applySession]);

  const markAuthenticated = useCallback(() => {
    setStatus("authenticated");
    setError(null);
  }, []);

  const markAnonymous = useCallback(() => {
    setStatus("anonymous");
    setError(null);
  }, []);

  return (
    <AuthContext.Provider value={{ status, error, refreshSession, markAuthenticated, markAnonymous }}>
      {children}
    </AuthContext.Provider>
  );
}
