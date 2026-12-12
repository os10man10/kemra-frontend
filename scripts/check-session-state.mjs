// Plain Node checks (no test framework) for the session probe. Run with:
// node scripts/check-session-state.mjs
import assert from "node:assert/strict";
import { getSession } from "../src/services/auth.js";
import { classifySession, SESSION_UNAVAILABLE_MESSAGE } from "../src/auth/sessionState.js";

const ANONYMOUS = { status: "anonymous", error: null, roles: [], permissions: [] };
const AUTHENTICATED = { status: "authenticated", error: null, roles: [], permissions: [] };
const UNAVAILABLE = { status: "unavailable", error: SESSION_UNAVAILABLE_MESSAGE, roles: [], permissions: [] };

function fakeResponse(status, body) {
  return {
    status,
    ok: status >= 200 && status < 300,
    text: async () => body,
  };
}

async function withFetch(implementation, run) {
  const originalFetch = globalThis.fetch;
  globalThis.fetch = implementation;
  try {
    return await run();
  } finally {
    globalThis.fetch = originalFetch;
  }
}

/** Runs the same sequence as AuthContext: getSession() then classifySession(). */
async function probeWith(implementation) {
  return withFetch(implementation, async () => {
    try {
      return classifySession(await getSession(), null);
    } catch (error) {
      return classifySession(null, error);
    }
  });
}

function probeResponse(status, body) {
  return probeWith(async () => fakeResponse(status, body));
}

// 401 is the only confirmed-anonymous response, and getSession() must return plain null.
assert.equal(
  await withFetch(async () => fakeResponse(401, ""), () => getSession()),
  null,
  "getSession() returns null only for HTTP 401",
);
assert.deepEqual(await probeResponse(401, ""), ANONYMOUS, "401 -> anonymous");

assert.deepEqual(
  await probeResponse(200, '{"authenticated":true}'),
  AUTHENTICATED,
  "a valid 200 payload keeps the admin session",
);

assert.deepEqual(
  await probeResponse(200, '{"authenticated":true,"roles":["Owner"],"permissions":["catalog.read","orders.update"]}'),
  { status: "authenticated", error: null, roles: ["Owner"], permissions: ["catalog.read", "orders.update"] },
  "roles/permissions from the session payload are carried through",
);

assert.deepEqual(
  await probeResponse(200, ""),
  UNAVAILABLE,
  "an empty 200 must not be treated as anonymous",
);
assert.deepEqual(
  await probeResponse(200, "not-json"),
  UNAVAILABLE,
  "an invalid JSON 200 must not be treated as anonymous",
);
assert.deepEqual(
  await probeResponse(200, '{"authenticated":false}'),
  UNAVAILABLE,
  "authenticated:false must not be treated as anonymous",
);

assert.deepEqual(
  await probeResponse(502, '{"status":502,"detail":"connect ECONNREFUSED 127.0.0.1:5080"}'),
  UNAVAILABLE,
  "502 -> unavailable, with no connection detail in the UI message",
);
assert.deepEqual(
  await probeWith(async () => {
    throw new Error("Failed to fetch");
  }),
  UNAVAILABLE,
  "network failure -> unavailable",
);

assert.deepEqual(
  classifySession(undefined, null),
  UNAVAILABLE,
  "a missing payload is never anonymous",
);
assert.ok(
  !SESSION_UNAVAILABLE_MESSAGE.includes("127.0.0.1") &&
    !SESSION_UNAVAILABLE_MESSAGE.includes("ECONNREFUSED"),
  "the displayed message must not expose connection details",
);

console.log(
  "PASS session probe: 401 -> anonymous; 200 authenticated:true -> authenticated; " +
    "empty/invalid/false 200, 502 and network failure -> unavailable",
);
