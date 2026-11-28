/**
 * Koan 2.0 Side Rail Component
 * Light Configuration Card (Koan.AI.Web per-verb switchboard + active pillars)
 * Dark Slate Backend Activity Card (AiReceipt telemetry, readiness/facts, Koan mechanics, live event stream)
 */

import { escapeHtml } from '../utils/html.js';

const ENDPOINT_LABELS = {
  'anthropic-cli': 'Claude CLI',
  'claude': 'Claude CLI',
  'claude-cli': 'Claude CLI',
  'openai-cli': 'Codex CLI',
  'codex': 'Codex CLI',
  'codex-cli': 'Codex CLI',
  'gemini-cli': 'Gemini / Agy CLI',
  'comfyui': 'ComfyUI',
  'onnx': 'ONNX Local',
  'ollama': 'Ollama',
  'ollama-local': 'Ollama',
  'anthropic': 'Anthropic API',
  'openai': 'OpenAI API',
  'gemini': 'Gemini API'
};

export class SideRail {
  constructor(app) {
    this.app = app;
    this.appShell = document.getElementById('appShell');
    this.rail = document.getElementById('inspectorRail');
    this.toggleBtn = document.getElementById('railToggleBtn');
    this.collapsed = false;

    this.aiSources = {
      activeChatSource: null,
      activeEmbedSource: null,
      activeImageSource: null,
      activeImagineSource: null,
      activeGlobalSource: null,
      capabilitySelections: {},
      endpoints: []
    };
    this.aiHealth = null;
    this.aiSourceError = '';
    this.selectingAiSource = false;

    this.koanFacts = { complete: false, facts: [] };
    this.healthReady = { status: '', components: [] };
    this.aiActivity = { latestReceipt: null, history: [] };
    this.eventLog = [];

    this.unreadyDrawerOpen = false;
    this.factsDrawerOpen = false;
    this.mechanicsDrawerOpen = false;
  }

  async init() {
    if (!this.rail) return;

    this.setupToggle();
    window.addEventListener('snapvault:backend-event', (event) => {
      this.handleBackendEvent(event.detail);
    });

    this.render();
    this.logEvent('Side Rail attached · probing /ai/sources, /.well-known/Koan/facts, /health/ready');

    await Promise.allSettled([
      this.loadAiSources(),
      this.loadKoanFacts(),
      this.loadAiActivity()
    ]);
  }

  setupToggle() {
    if (!this.toggleBtn || !this.appShell) return;
    this.toggleBtn.addEventListener('click', () => {
      this.collapsed = !this.collapsed;
      this.appShell.classList.toggle('inspector-collapsed', this.collapsed);
      this.toggleBtn.setAttribute('aria-expanded', String(!this.collapsed));
      this.toggleBtn.textContent = this.collapsed ? 'Show Side Rail' : 'Hide Side Rail';
    });
  }

  endpointLabel(ep) {
    if (!ep) return '';
    const id = String(ep.id || '').toLowerCase();
    return ENDPOINT_LABELS[id] || ep.name || ep.id || '';
  }

  endpointLabelById(id) {
    if (!id) return '';
    const lower = String(id).toLowerCase();
    const match = (this.aiSources.endpoints || []).find(
      (ep) => String(ep.id || '').toLowerCase() === lower
    );
    return match ? this.endpointLabel(match) : (ENDPOINT_LABELS[lower] || id);
  }

  functionalEndpoints() {
    return (this.aiSources.endpoints || []).filter(
      (ep) => String(ep.state || '').toLowerCase() === 'functional'
    );
  }

  unreadyEndpoints() {
    return (this.aiSources.endpoints || []).filter(
      (ep) => String(ep.state || '').toLowerCase() !== 'functional'
    );
  }

  supportsCap(ep, names) {
    const caps = (ep && ep.capabilities) || [];
    return caps.some((c) => names.includes(String(c || '').toLowerCase()));
  }

  supportsChat(ep) {
    return this.supportsCap(ep, ['chat']);
  }

  supportsUnderstand(ep) {
    return this.supportsCap(ep, ['jsonschema', 'understand']);
  }

  supportsImagine(ep) {
    return this.supportsCap(ep, ['imagine']);
  }

  chatEndpoints() {
    return this.functionalEndpoints().filter((ep) => this.supportsChat(ep));
  }

  understandEndpoints() {
    const schemaEps = this.functionalEndpoints().filter((ep) => this.supportsUnderstand(ep));
    return schemaEps.length ? schemaEps : this.chatEndpoints();
  }

  imagineEndpoints() {
    return this.functionalEndpoints().filter((ep) => this.supportsImagine(ep));
  }

  unreadyImagineEndpoints() {
    return this.unreadyEndpoints().filter((ep) => this.supportsImagine(ep));
  }

  passiveEndpoints() {
    return this.functionalEndpoints().filter(
      (ep) => !this.supportsChat(ep) && !this.supportsImagine(ep)
    );
  }

  activeUnderstandSource() {
    const sel = this.aiSources.capabilitySelections || {};
    return sel.JsonSchema || sel.Understand || this.aiSources.activeChatSource || null;
  }

  activeImagineSource() {
    return this.aiSources.activeImagineSource || this.aiSources.activeImageSource || null;
  }

  isUnderstandPinned() {
    const sel = this.aiSources.capabilitySelections || {};
    return !!(sel.JsonSchema || sel.Understand);
  }

  isImaginePinned() {
    const sel = this.aiSources.capabilitySelections || {};
    return !!(sel.Imagine || sel.Image);
  }

  isEndpointActive(ep) {
    if (!ep) return false;
    const id = String(ep.id || '').toLowerCase();
    const globalSel = this.aiSources.activeGlobalSource;
    const chatSel = this.aiSources.activeChatSource;
    return (globalSel && globalSel.toLowerCase() === id) ||
      (chatSel && chatSel.toLowerCase() === id);
  }

  isUnderstandActive(ep) {
    if (!ep) return false;
    const active = this.activeUnderstandSource();
    return !!(active && active.toLowerCase() === String(ep.id || '').toLowerCase());
  }

  isImagineActive(ep) {
    if (!ep) return false;
    const id = String(ep.id || '').toLowerCase();
    const active = this.activeImagineSource();
    if (active && active.toLowerCase() === id) return true;
    const sel = this.aiSources.capabilitySelections || {};
    const pinned = sel.Imagine || sel.Image;
    return !!(pinned && pinned.toLowerCase() === id);
  }

  hasExplicitAiSelection() {
    if (this.aiSources.activeGlobalSource) return true;
    if (this.aiSources.capabilitySelections && Object.keys(this.aiSources.capabilitySelections).length > 0) {
      return true;
    }
    return (this.aiSources.endpoints || []).some((ep) => !!ep.isSelected);
  }

  async loadAiSources() {
    try {
      const [sourcesRes, healthRes] = await Promise.allSettled([
        fetch('/ai/sources', { headers: { Accept: 'application/json' } }),
        fetch('/ai/health', { headers: { Accept: 'application/json' } })
      ]);

      if (sourcesRes.status === 'fulfilled' && sourcesRes.value.ok) {
        this.aiSources = (await sourcesRes.value.json()) || { endpoints: [] };
        this.aiSourceError = '';
      } else {
        this.aiSourceError = 'Unable to inspect /ai/sources.';
      }

      if (healthRes.status === 'fulfilled' && healthRes.value.ok) {
        this.aiHealth = await healthRes.value.json();
      }
    } catch {
      this.aiSourceError = 'Unable to inspect /ai/sources.';
    }
    this.render();
  }

  async selectAiSource(payload, description) {
    if (this.selectingAiSource) return;
    this.selectingAiSource = true;
    this.aiSourceError = '';
    this.render();

    try {
      const res = await fetch('/ai/sources/select', {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json',
          Accept: 'application/json'
        },
        body: JSON.stringify(payload)
      });

      const body = await res.json().catch(() => null);
      if (!res.ok) {
        this.aiSourceError = body?.detail || body?.title || body?.error || `HTTP ${res.status}: unable to update AI source.`;
        this.logEvent(`AI switch failed: ${this.aiSourceError}`);
      } else {
        this.aiSources = body || this.aiSources;
        this.aiSourceError = '';
        this.logEvent(description);
      }
    } catch {
      this.aiSourceError = 'Unable to reach /ai/sources/select.';
    } finally {
      this.selectingAiSource = false;
      this.render();
    }
  }

  async loadKoanFacts() {
    const [factsRes, readyRes] = await Promise.allSettled([
      fetch('/.well-known/Koan/facts', { headers: { Accept: 'application/json' } }),
      fetch('/health/ready', { headers: { Accept: 'application/json' } })
    ]);

    if (factsRes.status === 'fulfilled' && factsRes.value.ok) {
      this.koanFacts = (await factsRes.value.json()) || { complete: false, facts: [] };
    }

    if (readyRes.status === 'fulfilled') {
      const data = await readyRes.value.json().catch(() => null);
      this.healthReady = data || { status: readyRes.value.ok ? 'healthy' : 'degraded', components: [] };
    } else {
      this.healthReady = { status: 'degraded', components: [] };
    }

    this.render();
  }

  async loadAiActivity() {
    try {
      const res = await fetch('/api/photos/ai-activity', { headers: { Accept: 'application/json' } });
      if (res.ok) {
        this.aiActivity = (await res.json()) || { latestReceipt: null, history: [] };
        this.render();
      }
    } catch {
      // Non-fatal if endpoint is temporarily unavailable
    }
  }

  pillarProvider(kind, fallback) {
    const facts = (this.koanFacts && this.koanFacts.facts) || [];
    const targetSubjects = kind === 'data'
      ? ['data:default']
      : kind === 'vector'
        ? ['vector:default', 'vector']
        : kind === 'storage'
          ? ['storage', 'storage:default', 'storage:cold']
          : ['media', 'media:default'];

    const match = facts.find((f) => {
      const sub = String(f.subject || '').toLowerCase();
      const code = String(f.code || '').toLowerCase();
      return targetSubjects.includes(sub) ||
        (kind === 'vector' && (code.includes('vector') || sub.includes('sqlitevec'))) ||
        (kind === 'storage' && code.includes('storage')) ||
        (kind === 'media' && code.includes('media'));
    });

    if (match && match.summary) {
      const m = match.summary.match(/\b(sqlite-vec|sqlitevec|sqlite|duckdb|postgres|postgresql|mongodb|mongo|redis|local|inmemory|in-process|skiasharp|sixlabors|imagesharp)\b/i);
      if (m) {
        const token = m[1].toLowerCase();
        if (token === 'sqlitevec') return 'sqlite-vec';
        if (token === 'mongodb') return 'mongo';
        return token;
      }
    }
    return fallback;
  }

  formatLatency(latency) {
    if (latency === null || latency === undefined) return '—';
    if (typeof latency === 'number') {
      return latency < 1000 ? `${Math.round(latency)} ms` : `${(latency / 1000).toFixed(2)} s`;
    }
    if (typeof latency === 'string') {
      const parts = latency.split(':');
      if (parts.length === 3) {
        const secs = parseFloat(parts[2]) + (parseInt(parts[1], 10) * 60) + (parseInt(parts[0], 10) * 3600);
        if (!Number.isNaN(secs)) {
          const ms = secs * 1000;
          return ms < 1000 ? `${Math.round(ms)} ms` : `${secs.toFixed(2)} s`;
        }
      }
      return latency;
    }
    return '—';
  }

  formatTimestamp(iso) {
    if (!iso) return '';
    try {
      return new Date(iso).toLocaleTimeString([], { hour12: false, hour: '2-digit', minute: '2-digit', second: '2-digit' });
    } catch {
      return '';
    }
  }

  logEvent(message) {
    const stamp = new Date().toLocaleTimeString([], { hour12: false, hour: '2-digit', minute: '2-digit', second: '2-digit' });
    this.eventLog.unshift(`${stamp}  ${message}`);
    if (this.eventLog.length > 80) {
      this.eventLog.length = 80;
    }
    const streamEl = document.getElementById('railEventStream');
    if (streamEl) {
      streamEl.textContent = this.eventLog.join('\n');
    }
  }

  handleBackendEvent(detail) {
    if (!detail) return;
    switch (detail.kind) {
      case 'upload-queued':
        this.logEvent(`Upload queued: ${detail.count} photo(s) · batch ${detail.batchId}`);
        break;
      case 'job-progress':
        this.logEvent(`Job [${detail.stage}] ${detail.fileName} (${detail.status})`);
        break;
      case 'job-completed':
        this.logEvent(`Job completed: ${detail.successCount} succeeded, ${detail.failureCount} failed`);
        void this.loadAiActivity();
        break;
      case 'critique':
        this.logEvent(`Ai.Understand<PhotoCritique> (${detail.style || 'auto'}) on ${detail.photoId}${detail.tokensUsed ? ` · ${detail.tokensUsed} tok` : ''}`);
        void this.loadAiActivity();
        break;
      case 'critique-queued':
        this.logEvent(`Durable reanalysis queued for photo ${detail.photoId}`);
        break;
      case 'critique-error':
        this.logEvent(`AI critique failed on ${detail.photoId}: ${detail.message || 'error'}`);
        break;
      case 'restyle':
        this.logEvent(`PhotoRestyle (Ai.Imagine) created ${detail.fileName || detail.resultId || 'asset'} from ${detail.photoId}`);
        void this.loadAiActivity();
        break;
      case 'restyle-error':
        this.logEvent(`PhotoRestyle unavailable for ${detail.photoId}: ${detail.message || 'error'}`);
        break;
      case 'search':
        this.logEvent(`Search "${detail.query}" (alpha=${Number(detail.alpha ?? 0.5).toFixed(2)})`);
        void this.loadAiActivity();
        break;
      default:
        if (detail.message) {
          this.logEvent(detail.message);
        }
        break;
    }
  }

  renderSwitchboardHtml() {
    const functional = this.functionalEndpoints();
    const unready = this.unreadyEndpoints();
    const chatEps = this.chatEndpoints();
    const understandEps = this.understandEndpoints();
    const imagineEps = this.imagineEndpoints();
    const unreadyImagine = this.unreadyImagineEndpoints();
    const passiveEps = this.passiveEndpoints();
    const understandActive = this.activeUnderstandSource();
    const imagineActive = this.activeImagineSource();

    const summaryBadges = [];
    if (this.aiSources.activeChatSource) {
      summaryBadges.push(`<span class="rail-badge">Brain: ${escapeHtml(this.endpointLabelById(this.aiSources.activeChatSource))}</span>`);
    }
    if (understandActive) {
      summaryBadges.push(`<span class="rail-badge">Understand: ${escapeHtml(this.endpointLabelById(understandActive))}${this.isUnderstandPinned() ? ' (pinned)' : ' (auto)'}</span>`);
    }
    if ((this.aiSources.endpoints || []).length > 0) {
      summaryBadges.push(imagineActive
        ? `<span class="rail-badge">Restyle: ${escapeHtml(this.endpointLabelById(imagineActive))}${this.isImaginePinned() ? ' (pinned)' : ' (auto)'}</span>`
        : `<span class="rail-badge warn">Restyle: unready</span>`);
    }
    if (this.aiSources.activeEmbedSource) {
      summaryBadges.push(`<span class="rail-badge">Embed: ${escapeHtml(this.endpointLabelById(this.aiSources.activeEmbedSource))}</span>`);
    }
    if ((this.aiSources.endpoints || []).length === 0) {
      summaryBadges.push('<span class="rail-muted">Probing startup AI endpoints…</span>');
    }

    const brainRow = chatEps.length > 0
      ? `
        <div class="ai-runtime-row">
          <span class="ai-runtime-row-label">AI Brain (Ai)</span>
          <div class="ai-runtime-pills">
            ${chatEps.map((ep) => `
              <button type="button"
                      class="runtime-pill ${this.isEndpointActive(ep) ? 'active' : ''}"
                      data-action="select-brain"
                      data-source-id="${escapeHtml(ep.id)}"
                      ${this.selectingAiSource ? 'disabled' : ''}
                      title="${escapeHtml(ep.detail || ep.name || ep.id)}">
                <span>${escapeHtml(this.endpointLabel(ep))} ✓</span>
              </button>
            `).join('')}
          </div>
        </div>
      `
      : '';

    const understandRow = understandEps.length > 0
      ? `
        <div class="ai-runtime-row">
          <span class="ai-runtime-row-label">Critique (Ai.Understand)</span>
          <div class="ai-runtime-pills">
            ${understandEps.length > 1
              ? understandEps.map((ep) => {
                  const active = this.isUnderstandActive(ep);
                  const sub = active ? (this.isUnderstandPinned() ? 'pinned' : 'auto') : 'schema';
                  return `
                    <button type="button"
                            class="runtime-pill ${active ? 'active' : ''}"
                            data-action="select-understand"
                            data-source-id="${escapeHtml(ep.id)}"
                            ${this.selectingAiSource ? 'disabled' : ''}
                            title="${escapeHtml(ep.detail || ep.name || ep.id)}">
                      <span>${escapeHtml(this.endpointLabel(ep))} ✓</span>
                      <span class="caps">${escapeHtml(sub)}</span>
                    </button>
                  `;
                }).join('')
              : `<span class="runtime-pill passive">Follows AI Brain (${escapeHtml(this.endpointLabelById(understandActive))}) ✓</span>`
            }
          </div>
        </div>
      `
      : '';

    const restyleRow = (this.aiSources.endpoints || []).length > 0
      ? `
        <div class="ai-runtime-row">
          <span class="ai-runtime-row-label">Restyle (Ai.Imagine)</span>
          <div class="ai-runtime-pills">
            ${imagineEps.length > 0
              ? imagineEps.map((ep) => {
                  const active = this.isImagineActive(ep);
                  const sub = active ? (this.isImaginePinned() ? 'pinned' : 'auto') : 'Imagine';
                  return `
                    <button type="button"
                            class="runtime-pill ${active ? 'active' : ''}"
                            data-action="select-imagine"
                            data-source-id="${escapeHtml(ep.id)}"
                            ${this.selectingAiSource ? 'disabled' : ''}
                            title="${escapeHtml(ep.detail || `${ep.name} (Imagine)`)}">
                      <span>${escapeHtml(this.endpointLabel(ep))} ✓</span>
                      <span class="caps">${escapeHtml(sub)}</span>
                    </button>
                  `;
                }).join('')
              : `
                <span class="rail-muted">No Imagine runtime active</span>
                ${unreadyImagine.map((ep) => `
                  <span class="runtime-pill unready" title="${escapeHtml(ep.detail || ep.setupHint || 'Not configured')}">
                    ${escapeHtml(this.endpointLabel(ep))} (${escapeHtml(ep.setupHint || 'not configured')})
                  </span>
                `).join('')}
              `
            }
          </div>
        </div>
      `
      : '';

    const passiveRow = passiveEps.length > 0
      ? `
        <div class="ai-runtime-row">
          <span class="ai-runtime-row-label">Embed &amp; Rerank</span>
          <div class="ai-runtime-pills">
            ${passiveEps.map((ep) => {
              const caps = (ep.capabilities || []).join('/');
              return `
                <span class="runtime-pill passive" title="${escapeHtml(ep.detail || `${ep.name} (${caps})`)}">
                  <span>${escapeHtml(this.endpointLabel(ep))} ✓</span>
                  ${caps ? `<span class="caps">(${escapeHtml(caps)})</span>` : ''}
                </span>
              `;
            }).join('')}
          </div>
        </div>
      `
      : '';

    const unreadyDrawer = unready.length > 0
      ? `
        <details id="railUnreadyDrawer" ${this.unreadyDrawerOpen ? 'open' : ''}>
          <summary>Show ${unready.length} unavailable endpoint${unready.length === 1 ? '' : 's'}</summary>
          <div class="ai-unready-drawer">
            ${unready.map((ep) => `
              <span class="runtime-pill unready" title="${escapeHtml(ep.detail || ep.setupHint || ep.state)}">
                <strong>${escapeHtml(this.endpointLabel(ep))}</strong>
                <span class="caps">[${escapeHtml(ep.state)}]</span>
                ${ep.setupHint ? `<span class="caps">· ${escapeHtml(ep.setupHint)}</span>` : ''}
              </span>
            `).join('')}
          </div>
        </details>
      `
      : '';

    const noFunctionalNotice = (this.aiSources.endpoints || []).length > 0 && functional.length === 0
      ? '<p class="rail-muted">No AI runtimes active yet. Uploads and recipes run locally; configure a provider below to enable vision or restyling.</p>'
      : '';

    return `
      <div class="ai-switchboard">
        <div class="ai-runtime-summary">${summaryBadges.join('')}</div>
        ${noFunctionalNotice}
        ${brainRow}
        ${understandRow}
        ${restyleRow}
        ${passiveRow}
        ${this.aiSourceError ? `<p class="ai-error-note">${escapeHtml(this.aiSourceError)}</p>` : ''}
        ${unreadyDrawer}
      </div>
    `;
  }

  renderTelemetryHtml() {
    const latest = this.aiActivity?.latestReceipt || null;
    const history = this.aiActivity?.history || [];

    if (!latest) {
      return `
        <div class="receipt-summary-card">
          <p class="rail-muted">No AI receipts recorded yet. Trigger Critique, Restyle (Ai.Imagine), or Semantic Search to inspect live <code>AiReceipt</code> telemetry.</p>
        </div>
      `;
    }

    const r = latest.receipt || {};
    const steps = r.steps || [];

    return `
      <div class="receipt-summary-card">
        <div class="receipt-meta-row">
          <strong>${escapeHtml(latest.action || 'AI Operation')}</strong>
          <span class="rail-muted">${escapeHtml(this.formatTimestamp(latest.timestampUtc))}</span>
        </div>
        <div class="receipt-kv-grid">
          <span>Provider: <code>${escapeHtml(r.provider || 'auto')}</code></span>
          <span>Model: <code>${escapeHtml(r.model || 'default')}</code></span>
          <span>Tokens: <strong>${r.tokensIn ?? 0}→${r.tokensOut ?? 0}</strong></span>
          <span>Latency: <strong>${escapeHtml(this.formatLatency(r.latency))}</strong></span>
        </div>
        ${steps.length > 0 ? `
          <ul class="receipt-steps-list">
            ${steps.map((s) => `
              <li class="receipt-step-item">
                <span>${escapeHtml(s.name || s.kind || 'Step')} <code>${escapeHtml(s.kind || '')}</code></span>
                <span class="rail-muted">${escapeHtml(s.provider || '—')}${s.model ? ` / ${escapeHtml(s.model)}` : ''} · ${escapeHtml(this.formatLatency(s.latency))}</span>
              </li>
            `).join('')}
          </ul>
        ` : ''}
      </div>
      ${history.length > 1 ? `
        <ul class="receipt-history-list" aria-label="Recent AI receipt history">
          ${history.slice(0, 8).map((entry) => {
            const er = entry.receipt || {};
            const tokens = (er.tokensIn ?? 0) + (er.tokensOut ?? 0);
            return `
              <li class="receipt-history-item">
                <span><code>${escapeHtml(entry.action)}</code>${entry.photoId ? ` · ${escapeHtml(entry.photoId.slice(0, 8))}` : ''}</span>
                <span class="rail-muted">${escapeHtml(er.provider || 'auto')} · ${tokens} tok · ${escapeHtml(this.formatLatency(er.latency))}</span>
              </li>
            `;
          }).join('')}
        </ul>
      ` : ''}
    `;
  }

  render() {
    if (!this.rail) return;

    const readyStatus = String(this.healthReady?.status || 'checking…');
    const readyClass = readyStatus.toLowerCase() === 'healthy'
      ? 'healthy'
      : readyStatus.toLowerCase() === 'degraded'
        ? 'degraded'
        : '';
    const factsList = (this.koanFacts && this.koanFacts.facts) || [];
    const components = (this.healthReady && this.healthReady.components) || [];

    const dataProvider = this.pillarProvider('data', 'sqlite');
    const vectorProvider = this.pillarProvider('vector', 'sqlite-vec');
    const storageProvider = this.pillarProvider('storage', 'local');
    const mediaProvider = this.pillarProvider('media', 'in-process');

    const streamText = this.eventLog.length > 0
      ? this.eventLog.join('\n')
      : 'Events appear here as you upload photos, stream job progress, run AI critique/restyle, search, or switch providers.';

    this.rail.innerHTML = `
      <section class="rail-config-pane" aria-label="Configuration">
        <div class="rail-pane-header">
          <div class="rail-pane-title-group">
            <h2>Configuration</h2>
            <span class="rail-pane-subtitle">AI Switchboard &amp; Pillars</span>
          </div>
          <div class="rail-header-actions">
            ${this.hasExplicitAiSelection() ? '<button type="button" class="rail-btn" id="railAiResetBtn">Reset</button>' : ''}
            <button type="button" class="rail-btn" id="railAiRefreshBtn">Refresh</button>
          </div>
        </div>

        ${this.renderSwitchboardHtml()}

        <div class="rail-section">
          <h3 class="rail-kicker">Active Pillar Providers</h3>
          <div class="pillar-row">
            <span class="pillar-pill">Data: ${escapeHtml(dataProvider)}</span>
            <span class="pillar-pill">Vector: ${escapeHtml(vectorProvider)}</span>
            <span class="pillar-pill">Storage: ${escapeHtml(storageProvider)}</span>
            <span class="pillar-pill">Media: ${escapeHtml(mediaProvider)}</span>
          </div>
          <p class="rail-pillar-note">
            <code>Koan:Providers:Data</code>, <code>:Vector</code>, <code>:Storage</code>, and <code>:Media</code> follow the same switchboard pattern as <code>Koan:Providers:Ai</code>.
          </p>
        </div>
      </section>

      <section class="rail-backend-pane" aria-label="Backend Activity">
        <div class="rail-pane-header">
          <h2>Backend Activity</h2>
          <span class="rail-status-pill ${escapeHtml(readyClass)}">${escapeHtml(readyStatus)}${this.aiHealth?.adapters !== undefined ? ` · ${this.aiHealth.adapters} AI` : ''}</span>
        </div>

        <div class="rail-section">
          <h3 class="rail-kicker">Latest AiReceipt &amp; Telemetry</h3>
          ${this.renderTelemetryHtml()}
        </div>

        <div class="rail-section">
          <details id="railFactsDrawer" ${this.factsDrawerOpen ? 'open' : ''}>
            <summary>Runtime Facts &amp; Readiness (/.well-known/Koan/facts)</summary>
            <div class="health-row">
              <span class="health-pill ${escapeHtml(readyClass)}">/health/ready: ${escapeHtml(readyStatus)}</span>
              <span class="health-pill">Facts: ${factsList.length}</span>
              <button type="button" class="rail-btn-dark" id="railFactsRefreshBtn">Refresh</button>
            </div>
            ${components.length > 0 ? `
              <div class="health-row">
                ${components.map((comp) => `
                  <span class="health-pill ${escapeHtml(String(comp.state || '').toLowerCase())}">${escapeHtml(comp.name)}: ${escapeHtml(comp.state)}</span>
                `).join('')}
              </div>
            ` : ''}
            ${factsList.length > 0 ? `
              <ul class="facts-list">
                ${factsList.slice(0, 10).map((fact) => `
                  <li><code>${escapeHtml(fact.code)}</code> · ${escapeHtml(fact.summary)}</li>
                `).join('')}
              </ul>
            ` : ''}
          </details>
        </div>

        <div class="rail-section">
          <details id="railMechanicsDrawer" ${this.mechanicsDrawerOpen ? 'open' : ''}>
            <summary>Under the Hood · Koan 2.0 Mechanics</summary>
            <ul>
              <li><code>PhotoAsset : MediaEntity</code> · local storage, vector index, &amp; structural <code>AfterRemove</code> cleanup</li>
              <li><code>[MediaRecipe]</code> (<code>PhotoRecipes</code>) · on-demand cached gallery derivations</li>
              <li><code>PhotoCritique</code> · structured <code>Ai.Understand&lt;PhotoCritique&gt;</code> with locked holds</li>
              <li><code>PhotoRestyle : AiImage&lt;PhotoAsset&gt;</code> · editorial restyles via <code>Ai.Imagine</code></li>
              <li><code>PhotoProcessingJob</code> · durable studio-carrying ingest &amp; SSE progress stream</li>
              <li><code>SnapVaultContextContributor</code> · client proofing grant isolation</li>
            </ul>
          </details>
        </div>

        <div class="rail-section">
          <h3 class="rail-kicker">Live Backend Event Stream</h3>
          <pre class="log-panel" role="region" aria-label="Backend event stream" tabindex="0"><code id="railEventStream">${escapeHtml(streamText)}</code></pre>
        </div>
      </section>
    `;

    this.attachRenderedListeners();
  }

  attachRenderedListeners() {
    const refreshBtn = document.getElementById('railAiRefreshBtn');
    if (refreshBtn) {
      refreshBtn.addEventListener('click', () => {
        void Promise.allSettled([this.loadAiSources(), this.loadAiActivity()]);
      });
    }

    const resetBtn = document.getElementById('railAiResetBtn');
    if (resetBtn) {
      resetBtn.addEventListener('click', () => {
        void this.selectAiSource({ reset: true }, 'Reset AI runtime selection to automatic priority election.');
      });
    }

    const factsRefreshBtn = document.getElementById('railFactsRefreshBtn');
    if (factsRefreshBtn) {
      factsRefreshBtn.addEventListener('click', () => {
        void this.loadKoanFacts();
      });
    }

    this.rail.querySelectorAll('[data-action="select-brain"]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const sourceId = btn.getAttribute('data-source-id');
        if (!sourceId) return;
        void this.selectAiSource(
          { source: sourceId },
          `Switched AI Brain (Ai) to ${this.endpointLabelById(sourceId)} (${sourceId}).`
        );
      });
    });

    this.rail.querySelectorAll('[data-action="select-understand"]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const sourceId = btn.getAttribute('data-source-id');
        if (!sourceId) return;
        void this.selectAiSource(
          { source: sourceId, capability: 'Understand' },
          `Pinned Critique (Ai.Understand) to ${this.endpointLabelById(sourceId)} (${sourceId}).`
        );
      });
    });

    this.rail.querySelectorAll('[data-action="select-imagine"]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const sourceId = btn.getAttribute('data-source-id');
        if (!sourceId) return;
        void this.selectAiSource(
          { source: sourceId, capability: 'Imagine' },
          `Pinned Restyle (Ai.Imagine) to ${this.endpointLabelById(sourceId)} (${sourceId}).`
        );
      });
    });

    const unreadyDrawer = document.getElementById('railUnreadyDrawer');
    if (unreadyDrawer) {
      unreadyDrawer.addEventListener('toggle', () => {
        this.unreadyDrawerOpen = unreadyDrawer.open;
      });
    }

    const factsDrawer = document.getElementById('railFactsDrawer');
    if (factsDrawer) {
      factsDrawer.addEventListener('toggle', () => {
        this.factsDrawerOpen = factsDrawer.open;
      });
    }

    const mechanicsDrawer = document.getElementById('railMechanicsDrawer');
    if (mechanicsDrawer) {
      mechanicsDrawer.addEventListener('toggle', () => {
        this.mechanicsDrawerOpen = mechanicsDrawer.open;
      });
    }
  }
}
