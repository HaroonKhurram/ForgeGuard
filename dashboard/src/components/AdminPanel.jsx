import { useEffect, useState } from 'react';
import {
  createUser,
  deleteThreshold,
  deleteUser,
  fetchThresholds,
  fetchUsers,
  updateUser,
  upsertThreshold,
} from '../lib/apiClient.js';
import { IconEdit, IconPlus, IconTrash } from './Icons.jsx';

const ROLES = ['Operator', 'Maintenance Engineer', 'Admin'];

export default function AdminPanel({ baseUrl, token, currentUser, tab, onUnauthorized }) {
  const [users, setUsers] = useState([]);
  const [thresholds, setThresholds] = useState([]);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');

  const [showCreateForm, setShowCreateForm] = useState(false);
  const [newName, setNewName] = useState('');
  const [newEmail, setNewEmail] = useState('');
  const [newRole, setNewRole] = useState('Operator');
  const [newPassword, setNewPassword] = useState('');

  const [editingUser, setEditingUser] = useState(null);
  const [editName, setEditName] = useState('');
  const [editRole, setEditRole] = useState('Operator');
  const [editPassword, setEditPassword] = useState('');
  const [confirmDeleteId, setConfirmDeleteId] = useState(null);

  const [edits, setEdits] = useState({});

  async function loadAll() {
    setError('');
    try {
      const [u, t] = await Promise.all([
        fetchUsers(baseUrl, token, onUnauthorized),
        fetchThresholds(baseUrl, token, onUnauthorized),
      ]);
      setUsers(u ?? []);
      setThresholds(t ?? []);
      const map = {};
      for (const row of t ?? []) {
        map[row.sensorId] = {
          warningLimit: row.warningLimit >= 0 ? String(row.warningLimit) : '',
          criticalLimit: row.criticalLimit >= 0 ? String(row.criticalLimit) : '',
          cooldownSeconds: String(row.cooldownSeconds ?? 30),
        };
      }
      setEdits(map);
    } catch (err) {
      setError(err.message || 'Failed to load admin configuration.');
    }
  }

  useEffect(() => {
    loadAll();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [tab]);

  async function handleCreateUser(e) {
    e.preventDefault();
    setError('');
    setNotice('');
    try {
      await createUser(
        baseUrl,
        token,
        { name: newName, email: newEmail, role: newRole, password: newPassword },
        onUnauthorized,
      );
      setNewName('');
      setNewEmail('');
      setNewPassword('');
      setNewRole('Operator');
      setShowCreateForm(false);
      setNotice('User account created.');
      await loadAll();
    } catch (err) {
      setError(err.message);
    }
  }

  function startEditUser(u) {
    setShowCreateForm(false);
    setConfirmDeleteId(null);
    setEditingUser(u);
    setEditName(u.name);
    setEditRole(u.role);
    setEditPassword('');
  }

  async function handleUpdateUser(e) {
    e.preventDefault();
    if (!editingUser) return;
    setError('');
    setNotice('');
    try {
      const payload = {
        name: editName,
        role: editRole,
        ...(editPassword ? { password: editPassword } : {}),
      };
      await updateUser(baseUrl, token, editingUser.userId, payload, onUnauthorized);
      setEditingUser(null);
      setEditPassword('');
      setNotice(`Updated account for ${editingUser.email}.`);
      await loadAll();
    } catch (err) {
      setError(err.message);
    }
  }

  async function handleDeleteUser(userId) {
    setError('');
    setNotice('');
    try {
      await deleteUser(baseUrl, token, userId, onUnauthorized);
      setConfirmDeleteId(null);
      setNotice('User account deleted.');
      await loadAll();
    } catch (err) {
      setError(err.message);
    }
  }

  async function handleSaveThreshold(sensorId) {
    setError('');
    setNotice('');
    const row = edits[sensorId];
    if (!row || row.warningLimit === '' || row.criticalLimit === '') {
      setError('Enter both Warning Limit and Critical Limit before saving.');
      return;
    }
    try {
      await upsertThreshold(
        baseUrl,
        token,
        sensorId,
        {
          warningLimit: Number(row.warningLimit),
          criticalLimit: Number(row.criticalLimit),
          cooldownSeconds: Number(row.cooldownSeconds || 30),
        },
        onUnauthorized,
      );
      setNotice('Threshold saved — active immediately for the next incoming sensor reading.');
      await loadAll();
    } catch (err) {
      setError(err.message);
    }
  }

  async function handleClearThreshold(sensorId) {
    setError('');
    setNotice('');
    try {
      await deleteThreshold(baseUrl, token, sensorId, onUnauthorized);
      setNotice('Limit cleared (no limit = no threshold alert for this sensor).');
      await loadAll();
    } catch (err) {
      setError(err.message);
    }
  }

  return (
    <div style={{ display: 'grid', gap: '18px' }}>
      {error && (
        <div className="alert-banner alert-banner-error" role="alert">
          <span>{error}</span>
        </div>
      )}
      {notice && (
        <div className="alert-banner alert-banner-success" role="status">
          <span>{notice}</span>
        </div>
      )}

      {tab === 'users' && (
        <section className="frost-card" aria-label="Manage users">
          <header className="card-header">
            <div className="card-title-group">
              <h2>Manage Users</h2>
              <p className="card-subtitle">
                Role-based access control accounts stored in SQLite APP_USER
              </p>
            </div>
            <button
              type="button"
              className="btn-primary"
              onClick={() => {
                setEditingUser(null);
                setShowCreateForm((prev) => !prev);
              }}
            >
              <IconPlus size={15} />
              <span>{showCreateForm ? 'Close Form' : 'Add User'}</span>
            </button>
          </header>

          {showCreateForm && (
            <form className="inline-form-card filter-bar" onSubmit={handleCreateUser}>
              <label>
                <span>Full Name</span>
                <input
                  className="control-input"
                  required
                  value={newName}
                  onChange={(e) => setNewName(e.target.value)}
                  placeholder="Amaan Mohsin"
                />
              </label>
              <label>
                <span>Email Address</span>
                <input
                  type="email"
                  className="control-input"
                  required
                  value={newEmail}
                  onChange={(e) => setNewEmail(e.target.value)}
                  placeholder="user@forgeguard.local"
                />
              </label>
              <label>
                <span>Role</span>
                <select
                  className="control-select"
                  value={newRole}
                  onChange={(e) => setNewRole(e.target.value)}
                >
                  {ROLES.map((r) => (
                    <option key={r} value={r}>
                      {r}
                    </option>
                  ))}
                </select>
              </label>
              <label>
                <span>Password</span>
                <input
                  type="password"
                  className="control-input"
                  required
                  value={newPassword}
                  onChange={(e) => setNewPassword(e.target.value)}
                  placeholder="Set password"
                />
              </label>
              <button type="submit" className="btn-primary">
                Create Account
              </button>
              <button
                type="button"
                className="btn-secondary"
                onClick={() => setShowCreateForm(false)}
              >
                Cancel
              </button>
            </form>
          )}

          {editingUser && (
            <form className="inline-form-card filter-bar" onSubmit={handleUpdateUser}>
              <label>
                <span>Editing</span>
                <input className="control-input" value={editingUser.email} disabled />
              </label>
              <label>
                <span>Full Name</span>
                <input
                  className="control-input"
                  required
                  value={editName}
                  onChange={(e) => setEditName(e.target.value)}
                />
              </label>
              <label>
                <span>Role</span>
                <select
                  className="control-select"
                  value={editRole}
                  onChange={(e) => setEditRole(e.target.value)}
                >
                  {ROLES.map((r) => (
                    <option key={r} value={r}>
                      {r}
                    </option>
                  ))}
                </select>
              </label>
              <label>
                <span>New Password (optional)</span>
                <input
                  type="password"
                  className="control-input"
                  value={editPassword}
                  onChange={(e) => setEditPassword(e.target.value)}
                  placeholder="Leave blank to keep"
                />
              </label>
              <button type="submit" className="btn-primary">
                Save Changes
              </button>
              <button
                type="button"
                className="btn-secondary"
                onClick={() => setEditingUser(null)}
              >
                Cancel
              </button>
            </form>
          )}

          <div className="table-wrap">
            <table className="data-table">
              <thead>
                <tr>
                  <th>Name</th>
                  <th>Email</th>
                  <th>Role</th>
                  <th>Actions</th>
                </tr>
              </thead>
              <tbody>
                {users.map((u) => {
                  const isSelf = String(u.userId) === String(currentUser?.userId);
                  const confirming = confirmDeleteId === u.userId;
                  return (
                    <tr key={u.userId}>
                      <td>
                        <strong>{u.name}</strong>
                      </td>
                      <td>{u.email}</td>
                      <td>
                        <span className="role-badge">{u.role}</span>
                      </td>
                      <td>
                        <div className="actions-cell">
                          <button
                            type="button"
                            className="btn-secondary"
                            onClick={() => startEditUser(u)}
                          >
                            <IconEdit size={14} />
                            <span>Edit</span>
                          </button>

                          {!confirming ? (
                            <button
                              type="button"
                              className="btn-danger-outline"
                              disabled={isSelf}
                              title={isSelf ? 'Cannot delete your active session account' : 'Delete user'}
                              onClick={() => setConfirmDeleteId(u.userId)}
                            >
                              <IconTrash size={14} />
                              <span>Delete</span>
                            </button>
                          ) : (
                            <>
                              <button
                                type="button"
                                className="btn-danger-outline"
                                onClick={() => handleDeleteUser(u.userId)}
                              >
                                Confirm Delete
                              </button>
                              <button
                                type="button"
                                className="btn-secondary"
                                onClick={() => setConfirmDeleteId(null)}
                              >
                                Cancel
                              </button>
                            </>
                          )}
                        </div>
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        </section>
      )}

      {tab === 'thresholds' && (
        <section className="frost-card" aria-label="Configure thresholds">
          <header className="card-header">
            <div className="card-title-group">
              <h2>Configure Sensor Thresholds</h2>
              <p className="card-subtitle">
                Fast-tier upper limits per pump sensor · Clearing a limit disables threshold alerts (no limit = no threshold alert)
              </p>
            </div>
          </header>

          <div className="table-wrap">
            <table className="data-table">
              <thead>
                <tr>
                  <th>Machine</th>
                  <th>Sensor</th>
                  <th>Policy State</th>
                  <th>Warning Limit</th>
                  <th>Critical Upper Limit</th>
                  <th>Cooldown (s)</th>
                  <th>Actions</th>
                </tr>
              </thead>
              <tbody>
                {thresholds.map((t) => {
                  const hasRule = t.warningLimit >= 0 && t.criticalLimit >= 0;
                  const e = edits[t.sensorId] ?? {
                    warningLimit: '',
                    criticalLimit: '',
                    cooldownSeconds: '30',
                  };
                  return (
                    <tr key={t.sensorId}>
                      <td>
                        <strong className="kpi-pump-id">{t.machineId}</strong>
                      </td>
                      <td>
                        {t.sensorType} <span className="note">({t.unit})</span>
                      </td>
                      <td>
                        {hasRule ? (
                          <span className="status-pill status-Normal">
                            <span className="status-dot" aria-hidden="true" />
                            Active
                          </span>
                        ) : (
                          <span className="status-pill status-SensorOffline">
                            <span className="status-dot" aria-hidden="true" />
                            No limit (disabled)
                          </span>
                        )}
                      </td>
                      <td>
                        <input
                          type="number"
                          step="0.1"
                          min="0"
                          className="table-num"
                          placeholder="—"
                          value={e.warningLimit}
                          onChange={(ev) =>
                            setEdits((p) => ({
                              ...p,
                              [t.sensorId]: { ...e, warningLimit: ev.target.value },
                            }))
                          }
                        />
                      </td>
                      <td>
                        <input
                          type="number"
                          step="0.1"
                          min="0"
                          className="table-num"
                          placeholder="—"
                          value={e.criticalLimit}
                          onChange={(ev) =>
                            setEdits((p) => ({
                              ...p,
                              [t.sensorId]: { ...e, criticalLimit: ev.target.value },
                            }))
                          }
                        />
                      </td>
                      <td>
                        <input
                          type="number"
                          min="0"
                          className="table-num"
                          value={e.cooldownSeconds}
                          onChange={(ev) =>
                            setEdits((p) => ({
                              ...p,
                              [t.sensorId]: { ...e, cooldownSeconds: ev.target.value },
                            }))
                          }
                        />
                      </td>
                      <td>
                        <div className="actions-cell">
                          <button
                            type="button"
                            className="btn-primary"
                            style={{ padding: '7px 12px', fontSize: '0.8rem' }}
                            onClick={() => handleSaveThreshold(t.sensorId)}
                          >
                            Save Limit
                          </button>
                          <button
                            type="button"
                            className="btn-secondary"
                            style={{ padding: '7px 11px', fontSize: '0.8rem' }}
                            onClick={() => handleClearThreshold(t.sensorId)}
                          >
                            Clear Limit
                          </button>
                        </div>
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        </section>
      )}
    </div>
  );
}
