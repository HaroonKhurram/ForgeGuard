import { useState } from 'react';
import { loginRequest } from '../lib/apiClient.js';
import { ForgeGuardMark, IconActivity, IconEye, IconEyeOff, IconLock, IconMail, IconShield } from './Icons.jsx';

export const ROLE_QUICK_EMAILS = [
  { role: 'Operator', email: 'operator@forgeguard.local' },
  { role: 'Maintenance Engineer', email: 'engineer@forgeguard.local' },
  { role: 'Admin', email: 'admin@forgeguard.local' },
];

export function getDemoEmailForRole(role) {
  return ROLE_QUICK_EMAILS.find((r) => r.role === role)?.email ?? '';
}

function PumpBlueprintIllustration() {
  return (
    <svg
      viewBox="0 0 380 210"
      fill="none"
      aria-hidden="true"
      className="login-blueprint-svg"
    >
      {/* Subtle blueprint dimension guides */}
      <path d="M36 168H344M54 32V178" stroke="rgba(147, 197, 253, 0.2)" strokeDasharray="4 4" />
      {/* Skid baseplate */}
      <rect x="66" y="142" width="248" height="18" rx="4" stroke="#60A5FA" strokeWidth="1.5" fill="rgba(59, 130, 246, 0.08)" />
      <rect x="78" y="136" width="224" height="6" rx="2" stroke="#93C5FD" strokeWidth="1.2" />
      {/* Electric drive motor (right) */}
      <rect x="176" y="66" width="114" height="66" rx="10" stroke="#93C5FD" strokeWidth="1.6" fill="rgba(37, 99, 235, 0.12)" />
      <path d="M194 74V124M208 74V124M222 74V124M236 74V124M250 74V124M264 74V124" stroke="#60A5FA" strokeWidth="1.2" opacity="0.85" />
      {/* Terminal box */}
      <rect x="214" y="46" width="36" height="20" rx="3" stroke="#93C5FD" strokeWidth="1.4" fill="rgba(59, 130, 246, 0.16)" />
      {/* Shaft & coupling */}
      <rect x="142" y="90" width="34" height="18" rx="2" stroke="#BFDBFE" strokeWidth="1.4" />
      <rect x="152" y="108" width="18" height="28" rx="2" stroke="#60A5FA" strokeWidth="1.3" />
      {/* Volute scroll casing (left) */}
      <circle cx="112" cy="98" r="36" stroke="#93C5FD" strokeWidth="1.7" fill="rgba(59, 130, 246, 0.15)" />
      <circle cx="112" cy="98" r="22" stroke="#60A5FA" strokeWidth="1.3" strokeDasharray="3 3" />
      <circle cx="112" cy="98" r="8" stroke="#DBEAFE" strokeWidth="1.5" />
      {/* Impeller blades */}
      <path d="M112 78V118M92 98H132M98 84L126 112M126 84L98 112" stroke="#93C5FD" strokeWidth="1.2" opacity="0.85" />
      {/* Vertical discharge nozzle + flange */}
      <rect x="98" y="34" width="28" height="30" stroke="#93C5FD" strokeWidth="1.5" fill="rgba(37, 99, 235, 0.12)" />
      <rect x="88" y="28" width="48" height="7" rx="2" stroke="#DBEAFE" strokeWidth="1.5" />
      {/* Suction flange */}
      <rect x="66" y="84" width="14" height="28" rx="2" stroke="#DBEAFE" strokeWidth="1.5" />
    </svg>
  );
}

export default function LoginView({
  baseUrl,
  onBaseUrlChange,
  showDevOverride,
  onLoginSuccess,
  fetchImpl = fetch,
}) {
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [showPassword, setShowPassword] = useState(false);
  const [error, setError] = useState('');
  const [submitting, setSubmitting] = useState(false);

  function handleRoleConvenienceSelect(role) {
    // Convenience-only: populates email address and never prefills, stores, or alters passwords or RBAC.
    const demoEmail = getDemoEmailForRole(role);
    if (demoEmail) setEmail(demoEmail);
  }

  async function handleSubmit(e) {
    e.preventDefault();
    setError('');
    setSubmitting(true);
    try {
      const data = await loginRequest(baseUrl, email, password, fetchImpl);
      onLoginSuccess(data);
    } catch (err) {
      setError(err.message || 'Invalid email or password.');
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <main className="login-viewport">
      <div className="login-glass-frame" aria-label="Sign in">
        <div className="login-split-grid">
          {/* Left Blueprint Showcase Pane */}
          <section className="login-blueprint-pane" aria-hidden="true">
            <div className="login-bp-brand">
              <div className="brand-glow-badge">
                <ForgeGuardMark size={30} />
              </div>
              <div>
                <div className="login-bp-title">ForgeGuard</div>
                <div className="login-bp-sub">
                  Real-Time Industrial Anomaly Detection &amp; Digital Twin
                </div>
              </div>
            </div>

            <div className="login-bp-visual">
              <PumpBlueprintIllustration />
            </div>

            <div className="login-capability-strip">
              <div className="capability-item">
                <span className="capability-icon"><IconActivity size={15} /></span>
                <span className="capability-title">Live Telemetry</span>
                <span className="capability-caption">Pump vibration &amp; temp</span>
              </div>
              <div className="capability-item">
                <span className="capability-icon"><IconShield size={15} /></span>
                <span className="capability-title">Risk Detection</span>
                <span className="capability-caption">Early anomaly warnings</span>
              </div>
              <div className="capability-item">
                <span className="capability-icon"><IconLock size={15} /></span>
                <span className="capability-title">Role Security</span>
                <span className="capability-caption">3 scoped workspaces</span>
              </div>
            </div>
          </section>

          {/* Right Frosted-White Form Pane */}
          <section className="login-form-pane">
            <header className="login-form-head">
              <h1>Welcome back</h1>
              <p>Sign in with your assigned role account to continue.</p>
            </header>

            <div className="role-segmented" role="group" aria-label="Quick-fill demo role email">
              {ROLE_QUICK_EMAILS.map((item) => {
                const active = email.trim().toLowerCase() === item.email;
                return (
                  <button
                    key={item.role}
                    type="button"
                    aria-pressed={active}
                    onClick={() => handleRoleConvenienceSelect(item.role)}
                  >
                    {item.role}
                  </button>
                );
              })}
            </div>

            <form className="login-form" onSubmit={handleSubmit}>
              <label className="field-label">
                <span>Email Address</span>
                <div className="input-with-icon">
                  <span className="input-leading-icon">
                    <IconMail size={17} />
                  </span>
                  <input
                    type="email"
                    required
                    autoComplete="username"
                    value={email}
                    onChange={(e) => setEmail(e.target.value)}
                    placeholder="name@forgeguard.local"
                  />
                </div>
              </label>

              <label className="field-label">
                <span>Password</span>
                <div className="input-with-icon">
                  <span className="input-leading-icon">
                    <IconLock size={17} />
                  </span>
                  <input
                    type={showPassword ? 'text' : 'password'}
                    required
                    autoComplete="current-password"
                    value={password}
                    onChange={(e) => setPassword(e.target.value)}
                    placeholder="Enter your password"
                  />
                  <button
                    type="button"
                    className="password-toggle"
                    aria-label={showPassword ? 'Hide password' : 'Show password'}
                    onClick={() => setShowPassword((prev) => !prev)}
                  >
                    {showPassword ? <IconEyeOff size={17} /> : <IconEye size={17} />}
                  </button>
                </div>
              </label>

              {showDevOverride && (
                <details className="dev-override">
                  <summary>Developer Backend URL</summary>
                  <input
                    type="url"
                    className="control-input"
                    value={baseUrl}
                    onChange={(e) => onBaseUrlChange(e.target.value)}
                    placeholder="http://127.0.0.1:5050"
                  />
                </details>
              )}

              {error && (
                <div className="alert-banner alert-banner-error" role="alert">
                  <span>{error}</span>
                </div>
              )}

              <button type="submit" className="btn-primary login-submit" disabled={submitting}>
                {submitting && <span className="spinner" aria-hidden="true" />}
                <span>{submitting ? 'Signing in…' : 'Sign In →'}</span>
              </button>
            </form>

            <p className="login-helper">
              Forgot credentials? Contact your System Administrator.
            </p>
          </section>
        </div>
      </div>
    </main>
  );
}
