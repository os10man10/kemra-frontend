import { useEffect, useState } from "react";
import { Link } from "react-router-dom";
import { FiArrowLeft, FiUsers } from "react-icons/fi";
import {
  ADMIN_PERMISSIONS,
  createAdminUser,
  disableAdminUser,
  enableAdminUser,
  grantRolePermissions,
  listAdminUsers,
  resetAdminUserPassword,
  revokeRolePermissions,
  setAdminUserRoles,
} from "../../services/adminUsers";
import "./AdminPage.css";
import "./AdminUsersPage.css";

const emptyCreateForm = { email: "", password: "", roleName: "", permissions: [] };

function AdminUsersPage() {
  const [users, setUsers] = useState([]);
  const [isLoading, setIsLoading] = useState(true);
  const [loadError, setLoadError] = useState("");
  const [form, setForm] = useState(emptyCreateForm);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [busyId, setBusyId] = useState(null);
  const [roleEdits, setRoleEdits] = useState({});
  const [permRole, setPermRole] = useState("");
  const [permSelection, setPermSelection] = useState([]);

  useEffect(() => {
    const controller = new AbortController();
    listAdminUsers({ signal: controller.signal })
      .then((items) => { if (!controller.signal.aborted) setUsers(items); })
      .catch((loadError) => { if (!controller.signal.aborted) setLoadError(loadError.message || "Admin users could not be loaded."); })
      .finally(() => { if (!controller.signal.aborted) setIsLoading(false); });
    return () => controller.abort();
  }, []);

  const runAction = async (key, action, successMessage) => {
    setBusyId(key);
    setError("");
    setNotice("");
    try {
      const result = await action();
      setNotice(successMessage);
      return result;
    } catch (actionError) {
      setError(actionError.message || "The action could not be completed.");
      return null;
    } finally {
      setBusyId(null);
    }
  };

  const reload = async () => {
    try { setUsers(await listAdminUsers()); } catch { /* surfaced by the action error above */ }
  };

  const togglePermission = (permission) => {
    setForm((current) => ({
      ...current,
      permissions: current.permissions.includes(permission)
        ? current.permissions.filter((p) => p !== permission)
        : [...current.permissions, permission],
    }));
  };

  const toggleSelection = (permission) => {
    setPermSelection((current) => current.includes(permission)
      ? current.filter((p) => p !== permission)
      : [...current, permission]);
  };

  const handleCreate = async (event) => {
    event.preventDefault();
    const created = await runAction("create", () => createAdminUser({
      email: form.email.trim(),
      password: form.password,
      roleName: form.roleName.trim(),
      permissions: form.permissions,
    }), "Admin user created.");
    if (created) {
      setForm(emptyCreateForm);
      await reload();
    }
  };

  const handleToggleEnabled = async (user) => {
    const disabling = user.isEnabled;
    const action = disabling ? "disable" : "enable";
    if (!window.confirm(`${disabling ? "Disable" : "Enable"} ${user.email}?`)) return;
    const result = await runAction(`${action}-${user.id}`,
      () => (disabling ? disableAdminUser(user.id) : enableAdminUser(user.id)),
      `Admin user ${disabling ? "disabled" : "enabled"}.`);
    if (result) await reload();
  };

  const handleResetPassword = async (user) => {
    const newPassword = window.prompt(`New password for ${user.email} (minimum 12 characters):`);
    if (!newPassword) return;
    const confirmPassword = window.prompt("Confirm the new password:");
    if (confirmPassword !== newPassword) {
      setError("Passwords do not match.");
      return;
    }
    if (!window.confirm(`Reset the password for ${user.email}? Existing sessions will be invalidated.`)) return;
    const result = await runAction(`reset-${user.id}`,
      () => resetAdminUserPassword(user.id, newPassword),
      `Password reset for ${user.email}. Existing sessions were invalidated.`);
    if (result) await reload();
  };

  const handleSaveRoles = async (user) => {
    const roles = (roleEdits[user.id] ?? user.roles.join(", "))
      .split(",").map((r) => r.trim()).filter(Boolean);
    const result = await runAction(`roles-${user.id}`,
      () => setAdminUserRoles(user.id, roles), "Roles updated.");
    if (result) await reload();
  };

  const handleGrant = async () => {
    const result = await runAction("grant",
      () => grantRolePermissions(permRole.trim(), permSelection), "Permissions granted.");
    if (result) await reload();
  };

  const handleRevoke = async () => {
    if (!window.confirm(`Revoke ${permSelection.length} permission(s) from role ${permRole}?`)) return;
    const result = await runAction("revoke",
      () => revokeRolePermissions(permRole.trim(), permSelection), "Permissions revoked.");
    if (result) await reload();
  };

  return (
    <div className="admin-users-page">
      <Link className="admin-users-back" to="/admin"><FiArrowLeft aria-hidden="true" /> Back to dashboard</Link>
      <header className="admin-users-heading">
        <p className="admin-eyebrow">Access control</p>
        <h1><FiUsers aria-hidden="true" /> Admin users</h1>
        <p>Manage administrator accounts, roles, and permissions. The server enforces all rules; this screen only displays server decisions.</p>
      </header>

      {error && <p className="admin-users-error" role="alert">{error}</p>}
      {notice && <p className="admin-users-feedback" role="status">{notice}</p>}

      <section className="admin-panel" aria-labelledby="admin-users-create-title">
        <h2 id="admin-users-create-title">Create admin user</h2>
        <form onSubmit={handleCreate}>
          <label>
            Email
            <input type="email" required value={form.email}
              onChange={(e) => setForm({ ...form, email: e.target.value })} />
          </label>
          <label>
            Password
            <input type="password" required minLength={12} value={form.password}
              onChange={(e) => setForm({ ...form, password: e.target.value })} />
          </label>
          <label>
            Initial role
            <input type="text" required value={form.roleName} placeholder="e.g. Support"
              onChange={(e) => setForm({ ...form, roleName: e.target.value })} />
          </label>
          <fieldset>
            <legend>Permissions for the initial role</legend>
            {ADMIN_PERMISSIONS.map((permission) => (
              <label key={permission}>
                <input type="checkbox" checked={form.permissions.includes(permission)}
                  onChange={() => togglePermission(permission)} /> {permission}
              </label>
            ))}
          </fieldset>
          <button type="submit" disabled={busyId === "create"}>{busyId === "create" ? "Creating…" : "Create user"}</button>
        </form>
      </section>

      <section className="admin-panel" aria-labelledby="admin-users-list-title">
        <h2 id="admin-users-list-title">Existing admin users</h2>
        {isLoading && <p role="status">Loading admin users…</p>}
        {loadError && <p className="admin-users-error" role="alert">{loadError}</p>}
        {!isLoading && !loadError && users.length === 0 && <p>No admin users found.</p>}
        {!isLoading && users.map((user) => (
          <article key={user.id} className="admin-user-row">
            <div>
              <strong>{user.email}</strong>
              <span>{user.isEnabled ? "Enabled" : "Disabled"}</span>
              <span>Roles: {user.roles.join(", ") || "—"}</span>
              <span>Permissions: {user.permissions.join(", ") || "—"}</span>
            </div>
            <label>
              Roles (comma-separated)
              <input type="text" value={roleEdits[user.id] ?? user.roles.join(", ")}
                onChange={(e) => setRoleEdits({ ...roleEdits, [user.id]: e.target.value })} />
            </label>
            <button type="button" disabled={busyId === `roles-${user.id}`}
              onClick={() => handleSaveRoles(user)}>Save roles</button>
            <button type="button" disabled={busyId === `disable-${user.id}` || busyId === `enable-${user.id}`}
              onClick={() => handleToggleEnabled(user)}>
              {user.isEnabled ? "Disable" : "Enable"}
            </button>
            <button type="button" disabled={busyId === `reset-${user.id}`}
              onClick={() => handleResetPassword(user)}>
              Reset password
            </button>
          </article>
        ))}
      </section>

      <section className="admin-panel" aria-labelledby="admin-users-perms-title">
        <h2 id="admin-users-perms-title">Role permissions</h2>
        <label>
          Role name
          <input type="text" value={permRole} onChange={(e) => setPermRole(e.target.value)} />
        </label>
        <fieldset>
          <legend>Permissions</legend>
          {ADMIN_PERMISSIONS.map((permission) => (
            <label key={permission}>
              <input type="checkbox" checked={permSelection.includes(permission)}
                onChange={() => toggleSelection(permission)} /> {permission}
            </label>
          ))}
        </fieldset>
        <button type="button" disabled={!permRole.trim() || permSelection.length === 0 || busyId === "grant"}
          onClick={handleGrant}>Grant selected</button>
        <button type="button" disabled={!permRole.trim() || permSelection.length === 0 || busyId === "revoke"}
          onClick={handleRevoke}>Revoke selected</button>
      </section>
    </div>
  );
}

export default AdminUsersPage;
