import { useCallback, useEffect, useRef, useState } from "react";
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
  const [roles, setRoles] = useState([]);
  const [permissions, setPermissions] = useState([]);
  // Monotonic request sequence: only the newest session read may commit state.
  const requestSequence = useRef(0);

  const applySession = useCallback((next) => {
    setStatus(next.status);
    setError(next.error);
    setRoles(next.roles || []);
    setPermissions(next.permissions || []);
  }, []);

  const refreshSession = useCallback(async () => {
    const requestId = ++requestSequence.current;
    setStatus("checking");
    setError(null);
    const next = await readSessionState();
    const isLatest = requestId === requestSequence.current;
    if (isLatest) applySession(next);
    return isLatest && next.status === "authenticated";
  }, [applySession]);

  useEffect(() => {
    const requestId = ++requestSequence.current;
    // Await the network probe; an older initial check can never overwrite login/logout
    // or a later refresh. A late response after unmount is ignored too.
    void readSessionState().then((next) => {
      if (requestId === requestSequence.current) applySession(next);
    });
    return () => {
      requestSequence.current += 1;
    };
  }, [applySession]);

  const markAnonymous = useCallback(() => {
    requestSequence.current += 1; // invalidate any in-flight session read
    setStatus("anonymous");
    setError(null);
    setRoles([]);
    setPermissions([]);
  }, []);

  return (
    <AuthContext.Provider value={{ status, error, roles, permissions, refreshSession, markAnonymous }}>
      {children}
    </AuthContext.Provider>
  );
}
