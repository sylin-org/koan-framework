(function () {
  'use strict';

  const TICKET_STATUS_NAMES = ['Open', 'Triaged', 'NeedsHumanReview', 'Quarantined', 'Resolved'];
  const TICKET_PRIORITY_NAMES = ['Low', 'Normal', 'High', 'Critical'];

  const state = {
    tenant: 'acme',
    personas: [],
    currentSubject: null,
    showInspector: true,
    sseCount: 0,
    ticketStream: null,
    triageStream: null,
    aiSources: { endpoints: [], capabilitySelections: {} },
    selectingAi: false,
    customers: [],
    tickets: [],
    liveSteps: [],
    lastReceipt: null,
    lastResolution: null,
    koanFacts: { complete: false, facts: [] },
    healthReady: { status: '', components: [] },
    eventLog: []
  };

  function $(id) {
    return document.getElementById(id);
  }

  function escapeHtml(value) {
    return String(value ?? '').replace(/[&<>"']/g, function (ch) {
      return {
        '&': '&amp;',
        '<': '&lt;',
        '>': '&gt;',
        '"': '&quot;',
        "'": '&#39;'
      }[ch];
    });
  }

  function timestampNow() {
    const now = new Date();
    return now.toTimeString().slice(0, 8);
  }

  function logEvent(message) {
    state.eventLog.unshift(timestampNow() + '  ' + message);
    if (state.eventLog.length > 120) {
      state.eventLog.length = 120;
    }
    const codeEl = $('eventLogCode');
    if (codeEl) {
      codeEl.textContent = state.eventLog.join('\n');
    }
  }

  function setStatus(message, isError) {
    const banner = $('workspaceStatus');
    if (!banner) return;
    if (!message) {
      banner.hidden = true;
      banner.textContent = '';
      banner.classList.remove('is-error');
      return;
    }
    banner.hidden = false;
    banner.textContent = message;
    banner.classList.toggle('is-error', Boolean(isError));
  }

  function apiFetch(url, options) {
    const opts = options ? Object.assign({}, options) : {};
    const headers = Object.assign({}, opts.headers || {});
    if (state.tenant) {
      headers['X-Koan-Tenant'] = state.tenant;
    }
    opts.headers = headers;
    opts.credentials = 'same-origin';
    return fetch(url, opts);
  }

  function endpointLabel(ep) {
    if (!ep) return '';
    const id = String(ep.id || '').toLowerCase();
    const map = {
      'anthropic-cli': 'Claude CLI',
      'claude': 'Claude CLI',
      'claude-cli': 'Claude CLI',
      'openai-cli': 'Codex CLI',
      'codex': 'Codex CLI',
      'codex-cli': 'Codex CLI',
      'gemini-cli': 'Gemini / Agy CLI',
      'anthropic': 'Anthropic API',
      'openai': 'OpenAI API',
      'gemini': 'Gemini API',
      'onnx': 'ONNX Local',
      'ollama': 'Ollama',
      'ollama-local': 'Ollama'
    };
    return map[id] || ep.name || ep.id || 'unknown';
  }

  function endpointLabelById(id) {
    if (!id) return '';
    const endpoints = (state.aiSources && state.aiSources.endpoints) || [];
    const match = endpoints.find(function (ep) {
      return String(ep.id || '').toLowerCase() === String(id).toLowerCase();
    });
    return match ? endpointLabel(match) : endpointLabel({ id: id, name: id });
  }

  function hasCapability(ep, names) {
    const caps = (ep && ep.capabilities) || [];
    return caps.some(function (cap) {
      return names.indexOf(String(cap || '').toLowerCase()) !== -1;
    });
  }

  function supportsChat(ep) {
    return hasCapability(ep, ['chat']);
  }

  function supportsUnderstand(ep) {
    return hasCapability(ep, ['jsonschema', 'understand']);
  }

  function supportsEvaluate(ep) {
    return hasCapability(ep, ['evaluate', 'judge']);
  }

  function activeUnderstandSource() {
    const sel = (state.aiSources && state.aiSources.capabilitySelections) || {};
    return sel.JsonSchema || sel.Understand || (state.aiSources && state.aiSources.activeChatSource) || null;
  }

  function isUnderstandPinned() {
    const sel = (state.aiSources && state.aiSources.capabilitySelections) || {};
    return Boolean(sel.JsonSchema || sel.Understand);
  }

  function activeVerifySource() {
    const sel = (state.aiSources && state.aiSources.capabilitySelections) || {};
    if (sel.Evaluate || sel.Judge) {
      return sel.Evaluate || sel.Judge;
    }
    const endpoints = (state.aiSources && state.aiSources.endpoints) || [];
    const functionalEval = endpoints.find(function (ep) {
      return String(ep.state || '').toLowerCase() === 'functional' && supportsEvaluate(ep);
    });
    return functionalEval ? functionalEval.id : null;
  }

  function isChatActive(ep) {
    if (!ep) return false;
    const id = String(ep.id || '').toLowerCase();
    const globalSource = state.aiSources && state.aiSources.activeGlobalSource;
    const chatSource = state.aiSources && state.aiSources.activeChatSource;
    if (globalSource && String(globalSource).toLowerCase() === id) return true;
    if (chatSource && String(chatSource).toLowerCase() === id) return true;
    return false;
  }

  function isUnderstandActive(ep) {
    const active = activeUnderstandSource();
    return Boolean(ep && active && String(active).toLowerCase() === String(ep.id || '').toLowerCase());
  }

  function hasExplicitAiSelection() {
    const data = state.aiSources || {};
    if (data.activeGlobalSource) return true;
    if (data.capabilitySelections && Object.keys(data.capabilitySelections).length > 0) return true;
    return (data.endpoints || []).some(function (ep) {
      return Boolean(ep.isSelected);
    });
  }

  async function loadAiSources() {
    const errEl = $('aiSourceError');
    try {
      const resp = await apiFetch('/ai/sources');
      if (!resp.ok) {
        errEl.textContent = 'Unable to probe /ai/sources (HTTP ' + resp.status + ').';
        errEl.hidden = false;
        return;
      }
      state.aiSources = (await resp.json()) || { endpoints: [], capabilitySelections: {} };
      errEl.hidden = true;
      renderAiSources();
    } catch (_) {
      errEl.textContent = 'Unable to inspect /ai/sources.';
      errEl.hidden = false;
    }
  }

  function renderAiSources() {
    const data = state.aiSources || {};
    const endpoints = data.endpoints || [];
    const functional = endpoints.filter(function (ep) {
      return String(ep.state || '').toLowerCase() === 'functional';
    });
    const unready = endpoints.filter(function (ep) {
      return String(ep.state || '').toLowerCase() !== 'functional';
    });

    const summaryEl = $('aiRuntimeSummary');
    const summaryBadges = [];
    if (data.activeChatSource) {
      summaryBadges.push('<span class="rail-badge">Brain: ' + escapeHtml(endpointLabelById(data.activeChatSource)) + '</span>');
    }
    const understandId = activeUnderstandSource();
    if (understandId) {
      summaryBadges.push('<span class="rail-badge">Understand: ' + escapeHtml(endpointLabelById(understandId)) + (isUnderstandPinned() ? ' (pinned)' : ' (auto)') + '</span>');
    }
    if (endpoints.length) {
      const verifyId = activeVerifySource();
      summaryBadges.push('<span class="rail-badge">Verify: ' + escapeHtml(verifyId ? endpointLabelById(verifyId) : 'System-2') + '</span>');
    }
    if (data.activeEmbedSource) {
      summaryBadges.push('<span class="rail-badge">Embed: ' + escapeHtml(endpointLabelById(data.activeEmbedSource)) + '</span>');
    }
    summaryEl.innerHTML = summaryBadges.length
      ? summaryBadges.join('')
      : '<span class="muted">No active chat AI runtime discovered yet.</span>';

    const chatEps = functional.filter(supportsChat);
    const brainRow = $('aiBrainRow');
    const brainPills = $('aiBrainPills');
    if (chatEps.length) {
      brainRow.hidden = false;
      brainPills.innerHTML = chatEps.map(function (ep) {
        const active = isChatActive(ep);
        const title = escapeHtml(ep.detail || (ep.name + ' (' + (ep.capabilities || []).join(', ') + ')'));
        return '<button type="button" class="runtime-pill' + (active ? ' active' : '') + '" data-ai-brain="' + escapeHtml(ep.id) + '" title="' + title + '">' + escapeHtml(endpointLabel(ep)) + ' ✓</button>';
      }).join('');
      brainPills.querySelectorAll('[data-ai-brain]').forEach(function (btn) {
        btn.addEventListener('click', function () {
          selectAiSource(btn.getAttribute('data-ai-brain'));
        });
      });
    } else {
      brainRow.hidden = true;
      brainPills.innerHTML = '';
    }

    const schemaEps = functional.filter(supportsUnderstand);
    const understandEps = schemaEps.length ? schemaEps : chatEps;
    const understandRow = $('aiUnderstandRow');
    const understandPills = $('aiUnderstandPills');
    if (understandEps.length > 1) {
      understandRow.hidden = false;
      understandPills.innerHTML = understandEps.map(function (ep) {
        const active = isUnderstandActive(ep);
        const capHint = active ? (isUnderstandPinned() ? 'pinned' : 'auto') : 'schema';
        return '<button type="button" class="runtime-pill' + (active ? ' active' : '') + '" data-ai-understand="' + escapeHtml(ep.id) + '">' + escapeHtml(endpointLabel(ep)) + ' ✓ <span class="caps">' + capHint + '</span></button>';
      }).join('');
      understandPills.querySelectorAll('[data-ai-understand]').forEach(function (btn) {
        btn.addEventListener('click', function () {
          selectUnderstandSource(btn.getAttribute('data-ai-understand'));
        });
      });
    } else if (understandEps.length === 1) {
      understandRow.hidden = false;
      understandPills.innerHTML = '<span class="runtime-pill passive">Follows AI Brain (' + escapeHtml(endpointLabelById(understandId || understandEps[0].id)) + ') ✓</span>';
    } else {
      understandRow.hidden = true;
      understandPills.innerHTML = '';
    }

    const passiveEps = functional.filter(function (ep) {
      return !supportsChat(ep);
    });
    const passiveRow = $('aiPassiveRow');
    const passivePills = $('aiPassivePills');
    if (passiveEps.length) {
      passiveRow.hidden = false;
      passivePills.innerHTML = passiveEps.map(function (ep) {
        const caps = (ep.capabilities || []).join('/');
        const title = escapeHtml(ep.detail || (ep.name + ' (' + caps + ')'));
        return '<span class="runtime-pill passive" title="' + title + '">' + escapeHtml(endpointLabel(ep)) + ' ✓' + (caps ? ' <span class="caps">(' + escapeHtml(caps) + ')</span>' : '') + '</span>';
      }).join('');
    } else {
      passiveRow.hidden = true;
      passivePills.innerHTML = '';
    }

    $('aiResetBtn').hidden = !hasExplicitAiSelection();

    const unreadyDetails = $('aiUnreadyDetails');
    const unreadyDrawer = $('aiUnreadyDrawer');
    if (unready.length) {
      unreadyDetails.hidden = false;
      $('aiUnreadySummary').textContent = 'Show ' + unready.length + ' unavailable endpoints';
      unreadyDrawer.innerHTML = unready.map(function (ep) {
        const hint = ep.setupHint ? ' · ' + ep.setupHint : '';
        return '<span class="runtime-pill unready" title="' + escapeHtml(ep.detail || ep.setupHint || ep.state) + '"><strong>' + escapeHtml(endpointLabel(ep)) + '</strong> <span class="caps">[' + escapeHtml(ep.state) + ']' + escapeHtml(hint) + '</span></span>';
      }).join('');
    } else {
      unreadyDetails.hidden = true;
      unreadyDrawer.innerHTML = '';
    }
  }

  async function selectAiSource(sourceId) {
    if (!sourceId || state.selectingAi) return;
    state.selectingAi = true;
    const errEl = $('aiSourceError');
    errEl.hidden = true;
    try {
      const resp = await apiFetch('/ai/sources/select', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ source: sourceId })
      });
      if (!resp.ok) {
        const errText = await resp.text();
        errEl.textContent = 'Unable to select ' + sourceId + ' (' + resp.status + '): ' + errText;
        errEl.hidden = false;
        return;
      }
      state.aiSources = await resp.json();
      renderAiSources();
      logEvent('Switched AI Brain (Ai) to ' + endpointLabelById(sourceId) + ' (' + sourceId + ').');
      setStatus('Switched live AI Brain to ' + endpointLabelById(sourceId) + '.', false);
    } finally {
      state.selectingAi = false;
    }
  }

  async function selectUnderstandSource(sourceId) {
    if (!sourceId || state.selectingAi) return;
    state.selectingAi = true;
    const errEl = $('aiSourceError');
    errEl.hidden = true;
    try {
      const resp = await apiFetch('/ai/sources/select', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ source: sourceId, capability: 'Understand' })
      });
      if (!resp.ok) {
        const errText = await resp.text();
        errEl.textContent = 'Unable to pin Understand to ' + sourceId + ' (' + resp.status + '): ' + errText;
        errEl.hidden = false;
        return;
      }
      state.aiSources = await resp.json();
      renderAiSources();
      logEvent('Pinned Understand (Ai.Understand) to ' + endpointLabelById(sourceId) + ' (' + sourceId + ').');
      setStatus('Pinned Ai.Understand to ' + endpointLabelById(sourceId) + '.', false);
    } finally {
      state.selectingAi = false;
    }
  }

  async function resetAiSource() {
    if (state.selectingAi) return;
    state.selectingAi = true;
    const errEl = $('aiSourceError');
    errEl.hidden = true;
    try {
      const resp = await apiFetch('/ai/sources/select', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ reset: true })
      });
      if (resp.ok) {
        state.aiSources = await resp.json();
        renderAiSources();
        logEvent('Reset AI runtime selection to automatic priority election.');
        setStatus('Reset AI runtime selection to automatic election.', false);
      }
    } finally {
      state.selectingAi = false;
    }
  }

  async function loadPersonas() {
    const resp = await apiFetch('/auth/dev');
    if (!resp.ok) return;
    const data = await resp.json();
    state.personas = data.personas || [];
    const select = $('personaSelect');
    select.innerHTML = '<option value="">Anonymous (dev floor)</option>';
    state.personas.forEach(function (p) {
      const opt = document.createElement('option');
      opt.value = p.subject;
      opt.textContent = p.name + ' (' + p.subject + ')';
      select.appendChild(opt);
    });
    if (!data.currentSubject && state.personas.length) {
      select.value = state.personas[0].subject;
      await signInPersona(state.personas[0]);
    } else if (data.currentSubject) {
      select.value = data.currentSubject;
      state.currentSubject = data.currentSubject;
    }
  }

  async function signInPersona(persona) {
    if (!persona) {
      await apiFetch('/auth/dev/logout', { method: 'POST' });
      state.currentSubject = null;
      logEvent('Signed out to anonymous dev floor.');
    } else {
      await apiFetch('/auth/dev/login', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          subject: persona.subject,
          name: persona.name,
          email: persona.email,
          roles: persona.roles,
          tenantId: state.tenant
        })
      });
      state.currentSubject = persona.subject;
      logEvent('Signed in as ' + persona.name + ' (' + persona.subject + ') on tenant ' + state.tenant + '.');
    }
    await refreshAll();
  }

  async function refreshContext() {
    const resp = await apiFetch('/api/ops/context');
    if (!resp.ok) return;
    const ctx = await resp.json();
    const tenantDisplay = String(ctx.tenantId || state.tenant).toLowerCase() === 'globex' ? 'Globex Ops' : 'Acme Ops';
    const actor = ctx.authenticated ? (ctx.subject || 'authenticated') : 'anonymous';
    $('scopeSummary').textContent = tenantDisplay + ' (' + ctx.tenantId + ') · ' + actor;
  }

  async function loadCustomers() {
    const tbody = $('customerTableBody');
    const resp = await apiFetch('/api/customers');
    if (!resp.ok) {
      state.customers = [];
      tbody.innerHTML = '<tr><td colspan="4" class="muted">Unable to load customers (HTTP ' + resp.status + ').</td></tr>';
      return;
    }
    const customers = (await resp.json()) || [];
    state.customers = customers;
    if (!customers.length) {
      tbody.innerHTML = '<tr><td colspan="4" class="muted">No customers in this tenant yet. Click Seed Tenant Data or submit Canon intake.</td></tr>';
      return;
    }
    tbody.innerHTML = customers.map(function (c) {
      return '<tr>' +
        '<td><strong>' + escapeHtml(c.name || c.email) + '</strong></td>' +
        '<td><code>' + escapeHtml(c.email) + '</code></td>' +
        '<td><span class="badge">' + escapeHtml(c.planTier || 'Standard') + '</span></td>' +
        '<td>' + escapeHtml(c.phone || '—') + '</td>' +
        '</tr>';
    }).join('');
  }

  function renderResolutionHtml(resolution) {
    if (!resolution) return '';
    if (resolution.quarantined) {
      return '<div class="resolution-card is-quarantined" role="alert">' +
        '<div class="quarantine-alert">Quarantined by SafetyGate · ' + escapeHtml(resolution.summary || 'Unsafe prompt blocked') + '</div>' +
        '<div><strong>Reason:</strong> ' + escapeHtml(resolution.rootCause) + '</div>' +
        '<div><strong>Action Plan:</strong> ' + escapeHtml(resolution.actionPlan) + '</div>' +
        '<div class="muted">Safety score: ' + Number(resolution.groundingScore ?? 0).toFixed(2) + '</div>' +
        '</div>';
    }
    return '<div class="resolution-card">' +
      '<div><strong>Summary:</strong> ' + escapeHtml(resolution.summary) + '</div>' +
      '<div><strong>Root Cause:</strong> ' + escapeHtml(resolution.rootCause) + '</div>' +
      '<div><strong>Recommended Action:</strong> ' + escapeHtml(resolution.actionPlan) + '</div>' +
      (resolution.suggestedReply
        ? '<div class="draft-reply-box"><strong>Customer Draft Reply:</strong><div>' + escapeHtml(resolution.suggestedReply) + '</div></div>'
        : '') +
      '<div class="muted">Grounding score: ' + Number(resolution.groundingScore ?? 0).toFixed(2) + '</div>' +
      '</div>';
  }

  function renderTicketCardHtml(t, score) {
    const scoreBadge = score !== null && score !== undefined
      ? '<span class="badge">Similarity ' + Number(score).toFixed(3) + '</span>'
      : '';
    const priority = escapeHtml(t.priority || 'Normal');
    const status = escapeHtml(t.status || 'Open');
    return '<article class="ticket-card">' +
      '<div class="ticket-card-top">' +
      '  <div>' +
      '    <h3 class="ticket-card-title">' + escapeHtml(t.subject) + '</h3>' +
      '    <p class="ticket-meta">' + escapeHtml(t.customerEmail) + ' · <code>' + escapeHtml(t.id) + '</code></p>' +
      '  </div>' +
      '  <div class="ticket-badges">' +
      scoreBadge +
      '    <span class="badge badge-priority-' + priority + '">' + priority + '</span>' +
      '    <span class="badge badge-status-' + status + '">' + status + '</span>' +
      '  </div>' +
      '</div>' +
      '<p class="ticket-body">' + escapeHtml(t.body) + '</p>' +
      '<div class="ticket-actions">' +
      '  <button type="button" class="btn btn-primary" data-triage-id="' + escapeHtml(t.id) + '">Run AI Triage</button>' +
      '</div>' +
      renderResolutionHtml(t.resolution) +
      '</article>';
  }

  function bindTriageButtons(container) {
    if (!container) return;
    container.querySelectorAll('[data-triage-id]').forEach(function (btn) {
      btn.addEventListener('click', function () {
        triageTicket(btn.getAttribute('data-triage-id'), btn);
      });
    });
  }

  async function loadTickets() {
    const list = $('ticketList');
    const countBadge = $('ticketCountBadge');
    const resp = await apiFetch('/api/tickets');
    if (!resp.ok) {
      state.tickets = [];
      countBadge.textContent = '0 tickets';
      list.innerHTML = '<p class="muted">Unable to load tickets (HTTP ' + resp.status + ').</p>';
      return;
    }
    const tickets = (await resp.json()) || [];
    state.tickets = tickets;
    countBadge.textContent = tickets.length + (tickets.length === 1 ? ' ticket' : ' tickets');
    if (!tickets.length) {
      list.innerHTML = '<p class="muted">No tickets in this tenant yet. Click Seed Tenant Data or create one below.</p>';
      return;
    }
    list.innerHTML = tickets.map(function (t) {
      return renderTicketCardHtml(t, null);
    }).join('');
    bindTriageButtons(list);
  }

  function formatLatency(step, payload) {
    if (typeof step.latencyMs === 'number') return Math.round(step.latencyMs) + ' ms';
    if (payload && typeof payload.latencyMs === 'number') return Math.round(payload.latencyMs) + ' ms';
    if (typeof step.latency === 'string') {
      const parts = step.latency.split(':');
      if (parts.length === 3) {
        const secs = parseFloat(parts[2]) + (parseInt(parts[1], 10) * 60) + (parseInt(parts[0], 10) * 3600);
        if (!isNaN(secs)) return Math.round(secs * 1000) + ' ms';
      }
    }
    return '';
  }

  function renderStepTicker() {
    const ticker = $('liveStepTicker');
    if (!state.liveSteps.length) {
      ticker.hidden = true;
      ticker.innerHTML = '';
      return;
    }
    ticker.hidden = false;
    ticker.innerHTML = state.liveSteps.map(function (s) {
      const dotClass = s.status === 'done' ? 'done' : 'running';
      const kindSuffix = s.kind && s.kind !== s.name ? ' <span class="rail-muted">[' + escapeHtml(s.kind) + ']</span>' : '';
      const meta = s.status === 'running'
        ? 'running…'
        : [s.provider, s.model, s.latencyText].filter(Boolean).join(' · ') || 'done';
      return '<div class="step-ticker-item">' +
        '<div><span class="step-dot ' + dotClass + '" aria-hidden="true"></span><strong>' + escapeHtml(s.name) + '</strong>' + kindSuffix + '</div>' +
        '<div class="rail-muted">' + escapeHtml(meta) + '</div>' +
        '</div>';
    }).join('');
  }

  function renderReceipt(receipt, resolution) {
    const container = $('receiptSummary');
    if (!receipt) {
      container.innerHTML = '<p class="rail-muted">Run <strong>Run AI Triage</strong> on any ticket to watch live <code>SupportTriage</code> steps and inspect the traced <code>AiReceipt</code>.</p>';
      return;
    }
    const steps = receipt.steps || [];
    const totalLatency = steps.reduce(function (acc, s) {
      const txt = formatLatency(s, null);
      const ms = txt ? parseInt(txt, 10) : 0;
      return acc + (isNaN(ms) ? 0 : ms);
    }, 0);

    const pills = [
      '<span class="health-pill">Provider: ' + escapeHtml(receipt.provider || 'auto') + '</span>',
      '<span class="health-pill">Tokens: ' + (receipt.tokensIn ?? 0) + '→' + (receipt.tokensOut ?? 0) + '</span>',
      '<span class="health-pill">Steps: ' + steps.length + '</span>'
    ];
    if (totalLatency > 0) {
      pills.push('<span class="health-pill">Latency: ' + totalLatency + ' ms</span>');
    }
    if (resolution) {
      pills.push('<span class="health-pill ' + (resolution.quarantined ? 'degraded' : 'healthy') + '">' +
        (resolution.quarantined ? 'Quarantined' : 'Grounding: ' + Number(resolution.groundingScore ?? 0).toFixed(2)) +
        '</span>');
    }

    const rows = steps.map(function (s) {
      return '<tr>' +
        '<td>' + escapeHtml(s.name) + '</td>' +
        '<td><code>' + escapeHtml(s.kind || '-') + '</code></td>' +
        '<td>' + escapeHtml(s.provider || '-') + (s.model ? ' / ' + escapeHtml(s.model) : '') + '</td>' +
        '<td>' + (s.tokensIn ?? 0) + '→' + (s.tokensOut ?? 0) + '</td>' +
        '</tr>';
    }).join('');

    container.innerHTML = '<div class="receipt-pills">' + pills.join('') + '</div>' +
      '<div class="table-wrapper">' +
      '  <table class="rail-table">' +
      '    <thead><tr><th scope="col">Step</th><th scope="col">Kind</th><th scope="col">Provider / Model</th><th scope="col">Tokens</th></tr></thead>' +
      '    <tbody>' + (rows || '<tr><td colspan="4">No steps recorded.</td></tr>') + '</tbody>' +
      '  </table>' +
      '</div>';
  }

  function applyLiveTraceStep(payload, status) {
    const step = (payload && payload.step) || payload || {};
    const name = step.name || (payload && payload.name) || step.kind || (payload && payload.kind) || 'Step';
    const kind = step.kind || (payload && payload.kind) || '';
    const provider = step.provider || (payload && payload.provider) || '';
    const model = step.model || (payload && payload.model) || '';
    const latencyText = formatLatency(step, payload);

    if (status === 'running') {
      state.liveSteps.push({ name: name, kind: kind, provider: provider, model: model, latencyText: '', status: 'running' });
      renderStepTicker();
      return;
    }

    for (let i = state.liveSteps.length - 1; i >= 0; i--) {
      if (state.liveSteps[i].status === 'running' && state.liveSteps[i].name === name) {
        state.liveSteps[i].status = 'done';
        state.liveSteps[i].provider = provider || state.liveSteps[i].provider;
        state.liveSteps[i].model = model || state.liveSteps[i].model;
        state.liveSteps[i].latencyText = latencyText;
        renderStepTicker();
        return;
      }
    }

    state.liveSteps.push({ name: name, kind: kind, provider: provider, model: model, latencyText: latencyText, status: 'done' });
    renderStepTicker();
  }

  async function triageTicketPostFallback(id) {
    const resp = await apiFetch('/api/ops/tickets/' + encodeURIComponent(id) + '/triage', { method: 'POST' });
    if (!resp.ok) {
      let detail = 'HTTP ' + resp.status;
      try {
        const problem = await resp.json();
        detail = [problem.title, problem.detail].filter(Boolean).join(' — ') || detail;
      } catch (_) {
        detail = (await resp.text()) || detail;
      }
      setStatus('Triage failed: ' + detail, true);
      logEvent('SupportTriage failed for ' + id + ': ' + detail);
      return;
    }
    const data = await resp.json();
    state.lastReceipt = data.receipt || null;
    state.lastResolution = data.resolution || null;
    state.liveSteps = ((data.receipt && data.receipt.steps) || []).map(function (s) {
      return {
        name: s.name || s.kind || 'Step',
        kind: s.kind || '',
        provider: s.provider || '',
        model: s.model || '',
        latencyText: formatLatency(s, null),
        status: 'done'
      };
    });
    renderStepTicker();
    renderReceipt(state.lastReceipt, state.lastResolution);
    logEvent('SupportTriage completed ' + id + ' -> ' + (data.ticket && data.ticket.status ? data.ticket.status : 'done') + '.');
    setStatus('Completed SupportTriage on ' + id + '.', false);
    await Promise.all([loadTickets(), loadAnalytics()]);
  }

  async function triageTicket(id, button) {
    if (!id) return;
    button.disabled = true;
    button.textContent = 'Running Triage…';
    state.liveSteps = [];
    renderStepTicker();
    setStatus('', false);
    logEvent('Starting SupportTriage stream for ticket ' + id + '…');

    try {
      const resp = await apiFetch('/api/ops/tickets/' + encodeURIComponent(id) + '/triage/stream', {
        headers: { 'Accept': 'text/event-stream' }
      });

      if (!resp.ok || !resp.body) {
        await triageTicketPostFallback(id);
        return;
      }

      const reader = resp.body.getReader();
      const decoder = new TextDecoder();
      let buffer = '';
      let completed = false;

      while (true) {
        const chunk = await reader.read();
        if (chunk.done) break;
        buffer += decoder.decode(chunk.value, { stream: true });
        const frames = buffer.split(/\r?\n\r?\n/);
        buffer = frames.pop() || '';

        for (let i = 0; i < frames.length; i++) {
          const frame = frames[i];
          if (!frame.trim()) continue;
          let eventName = 'message';
          const dataLines = [];
          const lines = frame.split(/\r?\n/);
          for (let j = 0; j < lines.length; j++) {
            const line = lines[j];
            if (line.startsWith('event:')) eventName = line.slice(6).trim();
            else if (line.startsWith('data:')) dataLines.push(line.slice(5).trimStart());
          }
          const rawData = dataLines.join('\n');
          if (!rawData) continue;

          let payload;
          try {
            payload = JSON.parse(rawData);
          } catch (_) {
            continue;
          }

          if (eventName === 'step.started') {
            applyLiveTraceStep(payload, 'running');
          } else if (eventName === 'step.completed') {
            applyLiveTraceStep(payload, 'done');
          } else if (eventName === 'completed') {
            completed = true;
            const resolution = payload.value || payload.result || null;
            const receipt = payload.receipt || (resolution && resolution.receipt) || null;
            state.lastReceipt = receipt;
            state.lastResolution = resolution;
            state.liveSteps.forEach(function (s) { s.status = 'done'; });
            renderStepTicker();
            renderReceipt(receipt, resolution);
            logEvent('SupportTriage streamed ' + id + (resolution && resolution.quarantined ? ' -> Quarantined' : ' -> Triaged') + '.');
            setStatus('Completed SupportTriage on ' + id + '.', false);
            await Promise.all([loadTickets(), loadAnalytics()]);
          } else if (eventName === 'error') {
            completed = true;
            const msg = payload.error || payload.detail || payload.title || rawData;
            setStatus('Triage failed: ' + msg, true);
            logEvent('SupportTriage stream error on ' + id + ': ' + msg);
          }
        }
      }

      if (!completed) {
        await triageTicketPostFallback(id);
      }
    } catch (_) {
      await triageTicketPostFallback(id);
    } finally {
      button.disabled = false;
      button.textContent = 'Run AI Triage';
    }
  }

  function formatGroupValue(questionName, rawValue) {
    if (rawValue === null || rawValue === undefined) return 'Unknown';
    if (typeof rawValue === 'number' || /^\d+$/.test(String(rawValue))) {
      const idx = Number(rawValue);
      if (String(questionName).indexOf('status') !== -1 && TICKET_STATUS_NAMES[idx]) {
        return TICKET_STATUS_NAMES[idx];
      }
      if (String(questionName).indexOf('priority') !== -1 && TICKET_PRIORITY_NAMES[idx]) {
        return TICKET_PRIORITY_NAMES[idx];
      }
    }
    return String(rawValue);
  }

  async function loadAnalytics() {
    const container = $('analyticsBody');
    try {
      const resp = await apiFetch('/analytics/catalog');
      if (!resp.ok) {
        container.innerHTML = '<p class="muted">Analytics catalog returned HTTP ' + resp.status + '.</p>';
        return;
      }
      const catalog = await resp.json();
      const questions = (catalog && (catalog.questions || catalog.Questions)) || [];
      if (!questions.length) {
        container.innerHTML = '<p class="muted">No analytics questions declared.</p>';
        return;
      }

      const answers = await Promise.all(questions.map(async function (q) {
        const name = q.name || q.Name;
        const askResp = await apiFetch('/analytics/ask/' + encodeURIComponent(name));
        if (!askResp.ok) {
          return { question: name, error: 'HTTP ' + askResp.status };
        }
        return await askResp.json();
      }));

      container.innerHTML = answers.map(function (ans) {
        if (ans.error) {
          return '<div class="analytics-card"><h3>' + escapeHtml(ans.question) + '</h3><p class="muted">Error: ' + escapeHtml(ans.error) + '</p></div>';
        }
        const qName = ans.question || ans.Question || 'Question';
        const rows = ans.rows || ans.Rows || [];
        const engine = ans.engine || ans.Engine || 'duckdb';
        const servedFrom = ans.servedFrom || ans.ServedFrom || 'live';
        const bodyRows = rows.map(function (row) {
          const values = row.values || row.Values || row || {};
          const keys = Object.keys(values);
          const countKey = keys.find(function (k) { return k.toLowerCase() === 'count'; }) || keys[keys.length - 1];
          const groupKey = keys.find(function (k) { return k !== countKey; });
          const label = groupKey ? formatGroupValue(qName, values[groupKey]) : 'Total';
          const count = countKey ? values[countKey] : 0;
          return '<tr><td>' + escapeHtml(label) + '</td><td><strong>' + escapeHtml(count) + '</strong></td></tr>';
        }).join('');

        return '<div class="analytics-card">' +
          '<h3>' + escapeHtml(qName) + '</h3>' +
          '<p class="analytics-meta">Engine: <code>' + escapeHtml(engine) + '</code> · Served: ' + escapeHtml(servedFrom) + '</p>' +
          '<table>' +
          '  <thead><tr><th scope="col">Group</th><th scope="col">Tickets</th></tr></thead>' +
          '  <tbody>' + (bodyRows || '<tr><td colspan="2" class="muted">No rows yet.</td></tr>') + '</tbody>' +
          '</table>' +
          '</div>';
      }).join('');
    } catch (_) {
      container.innerHTML = '<p class="muted">Unable to load analytics breakdown.</p>';
    }
  }

  function parseMcpPayload(rawText) {
    const trimmed = String(rawText || '').trim();
    const dataLines = trimmed.split(/\r?\n/).filter(function (line) {
      return line.startsWith('data:');
    });
    const candidate = dataLines.length
      ? dataLines.map(function (line) { return line.slice(5).trimStart(); }).join('\n')
      : trimmed;
    try {
      return JSON.parse(candidate);
    } catch (_) {
      return trimmed;
    }
  }

  async function callMcp(method, params) {
    const resp = await apiFetch('/mcp', {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        'Accept': 'application/json, text/event-stream'
      },
      body: JSON.stringify({
        jsonrpc: '2.0',
        id: Date.now(),
        method: method,
        params: params || {}
      })
    });
    const raw = await resp.text();
    if (!resp.ok) {
      throw new Error('HTTP ' + resp.status + ': ' + raw);
    }
    return parseMcpPayload(raw);
  }

  async function verifyMcpRedaction() {
    const details = $('mcpProofDetails');
    const summary = $('mcpProofSummary');
    const output = $('mcpProofOutput');
    details.hidden = false;
    details.open = true;

    if (!state.customers.length) {
      await loadCustomers();
    }
    if (!state.customers.length) {
      summary.textContent = 'MCP [Pii] Redaction Proof (seed tenant data first)';
      output.textContent = 'No customers exist in tenant "' + state.tenant + '" yet. Click "Seed Tenant Data" or submit Canon intake, then retry.';
      return;
    }

    const first = state.customers[0];
    summary.textContent = 'MCP customer_get_by_id (' + first.email + ')';
    output.textContent = 'Calling POST /mcp tools/call customer_get_by_id…';

    try {
      const mcpResult = await callMcp('tools/call', {
        name: 'customer_get_by_id',
        arguments: { id: first.id }
      });
      const proof = {
        tenant: state.tenant,
        restApiCustomersPhone: first.phone || '(none)',
        mcpCustomerGetById: mcpResult
      };
      output.textContent = JSON.stringify(proof, null, 2);
      logEvent('[' + state.tenant + '] Verified MCP [Pii] redaction via customer_get_by_id(' + first.id + ').');
    } catch (err) {
      output.textContent = 'MCP call failed: ' + err.message;
    }
  }

  async function listMcpTools() {
    const details = $('mcpProofDetails');
    const summary = $('mcpProofSummary');
    const output = $('mcpProofOutput');
    details.hidden = false;
    details.open = true;
    summary.textContent = 'MCP tools/list (' + state.tenant + ')';
    output.textContent = 'Calling POST /mcp tools/list…';

    try {
      const mcpResult = await callMcp('tools/list', {});
      const tools = (mcpResult && mcpResult.result && mcpResult.result.tools) || [];
      const names = tools.map(function (t) { return t.name; });
      const formatted = {
        count: names.length,
        tools: names,
        raw: mcpResult
      };
      output.textContent = JSON.stringify(formatted, null, 2);
      logEvent('[' + state.tenant + '] Listed ' + names.length + ' MCP tool(s).');
    } catch (err) {
      output.textContent = 'MCP tools/list failed: ' + err.message;
    }
  }

  function pillarProvider(facts, pillar, fallback) {
    const targetSubject = pillar + ':default';
    const match = (facts || []).find(function (f) {
      return (f.code === 'koan.data.adapter.selected' && f.subject === targetSubject) ||
        (f.subject && String(f.subject).toLowerCase() === targetSubject);
    });
    if (match && match.summary) {
      const m = match.summary.match(/\b(sqlite-vec|sqlitevec|sqlite|duckdb|postgres|postgresql|mongo|redis|local|inmemory)\b/i);
      if (m) {
        return m[1].toLowerCase() === 'sqlitevec' ? 'sqlite-vec' : m[1].toLowerCase();
      }
    }
    return fallback;
  }

  async function loadKoanFacts() {
    try {
      const factsResp = await apiFetch('/.well-known/Koan/facts');
      if (factsResp.ok) {
        state.koanFacts = (await factsResp.json()) || { complete: false, facts: [] };
      }
    } catch (_) {
      state.koanFacts = { complete: false, facts: [] };
    }

    try {
      const readyResp = await apiFetch('/health/ready');
      state.healthReady = (await readyResp.json()) || { status: readyResp.ok ? 'healthy' : 'degraded', components: [] };
    } catch (_) {
      state.healthReady = { status: 'degraded', components: [] };
    }

    const facts = state.koanFacts.facts || [];
    $('pillarRow').innerHTML =
      '<span class="pillar-pill">Data: ' + escapeHtml(pillarProvider(facts, 'data', 'sqlite')) + '</span>' +
      '<span class="pillar-pill">Vector: ' + escapeHtml(pillarProvider(facts, 'vector', 'sqlite-vec')) + '</span>' +
      '<span class="pillar-pill">Analytics: ' + escapeHtml(pillarProvider(facts, 'analytics', 'duckdb')) + '</span>';

    const readyStatus = state.healthReady.status || 'healthy';
    const readyPill = $('healthReadyPill');
    readyPill.textContent = '/health/ready: ' + readyStatus;
    readyPill.className = 'health-pill ' + (readyStatus.toLowerCase() === 'healthy' ? 'healthy' : 'degraded');

    $('factsCountPill').textContent = 'Facts: ' + facts.length;

    const comps = state.healthReady.components || [];
    $('healthComponentsRow').innerHTML = comps.map(function (c) {
      const cls = String(c.state || '').toLowerCase() === 'healthy' ? 'healthy' : 'degraded';
      return '<span class="health-pill ' + cls + '">' + escapeHtml(c.name) + ': ' + escapeHtml(c.state) + '</span>';
    }).join('');

    $('factsList').innerHTML = facts.slice(0, 12).map(function (f) {
      return '<li><code>' + escapeHtml(f.code) + '</code> · ' + escapeHtml(f.summary) + '</li>';
    }).join('');
  }

  function connectTicketSse() {
    if (typeof EventSource === 'undefined' || state.ticketStream) return;
    const source = new EventSource('/api/tickets/stream');
    state.ticketStream = source;
    source.onopen = function () {
      $('sseDot').classList.add('live');
      $('sseStatus').textContent = 'SSE: live (' + state.sseCount + ')';
    };
    source.onerror = function () {
      $('sseDot').classList.remove('live');
      $('sseStatus').textContent = 'SSE: reconnecting';
    };
    const onChange = function (evt) {
      state.sseCount += 1;
      $('sseStatus').textContent = 'SSE: live (' + state.sseCount + ')';
      logEvent('SSE /api/tickets/stream event (' + (evt && evt.type ? evt.type : 'change') + ').');
      loadTickets();
      loadAnalytics();
    };
    source.addEventListener('upserted', onChange);
    source.addEventListener('deleted', onChange);
    source.addEventListener('change', onChange);
    source.onmessage = onChange;
  }

  async function refreshAll() {
    await Promise.all([
      loadAiSources(),
      refreshContext(),
      loadCustomers(),
      loadTickets(),
      loadAnalytics(),
      loadKoanFacts()
    ]);
  }

  function bindUiEvents() {
    $('railToggleBtn').addEventListener('click', function () {
      state.showInspector = !state.showInspector;
      $('appShell').classList.toggle('inspector-collapsed', !state.showInspector);
      const btn = $('railToggleBtn');
      btn.setAttribute('aria-expanded', state.showInspector ? 'true' : 'false');
      btn.textContent = state.showInspector ? 'Hide Side Rail' : 'Show Side Rail';
    });

    $('tenantSelect').addEventListener('change', async function (e) {
      state.tenant = e.target.value;
      $('searchResults').innerHTML = '';
      state.liveSteps = [];
      renderStepTicker();
      renderReceipt(null, null);
      logEvent('Switched active tenant scope to ' + state.tenant + '.');
      await refreshAll();
    });

    $('personaSelect').addEventListener('change', async function (e) {
      const subject = e.target.value;
      const persona = state.personas.find(function (p) { return p.subject === subject; }) || null;
      await signInPersona(persona);
    });

    $('seedBtn').addEventListener('click', async function () {
      const btn = $('seedBtn');
      btn.disabled = true;
      try {
        const resp = await apiFetch('/api/ops/seed', { method: 'POST' });
        const data = await resp.json();
        const msg = "Seeded tenant '" + data.tenant + "': " + data.canonized + ' customer(s), ' + data.createdTickets + ' new ticket(s).';
        setStatus(msg, false);
        logEvent(msg);
        await refreshAll();
      } catch (_) {
        setStatus('Unable to seed tenant data.', true);
      } finally {
        btn.disabled = false;
      }
    });

    $('searchForm').addEventListener('submit', async function (e) {
      e.preventDefault();
      const q = $('searchQuery').value.trim();
      const target = $('searchResults');
      if (!q) {
        target.innerHTML = '<p class="muted">Enter a phrase to search tickets semantically.</p>';
        return;
      }
      const resp = await apiFetch('/api/tickets/search?q=' + encodeURIComponent(q) + '&topK=5');
      if (!resp.ok) {
        target.innerHTML = '<p class="muted">Semantic search returned HTTP ' + resp.status + '.</p>';
        return;
      }
      const hits = await resp.json();
      target.innerHTML = hits.length
        ? hits.map(function (h) {
            return renderTicketCardHtml(h.entity || h, h.score ?? h.similarity ?? null);
          }).join('')
        : '<p class="muted">No semantic matches found for "' + escapeHtml(q) + '".</p>';
      bindTriageButtons(target);
      logEvent('[' + state.tenant + '] Semantic search "' + q + '" returned ' + hits.length + ' match(es).');
    });

    $('clearSearchBtn').addEventListener('click', function () {
      $('searchQuery').value = '';
      $('searchResults').innerHTML = '';
    });

    $('ticketForm').addEventListener('submit', async function (e) {
      e.preventDefault();
      const btn = $('createTicketBtn');
      btn.disabled = true;
      try {
        const resp = await apiFetch('/api/tickets', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            subject: $('tktSubject').value,
            body: $('tktBody').value,
            customerEmail: $('tktEmail').value,
            priority: $('tktPriority').value
          })
        });
        if (!resp.ok) {
          setStatus('Unable to create ticket (HTTP ' + resp.status + ').', true);
          return;
        }
        const created = await resp.json();
        e.target.reset();
        logEvent('[' + state.tenant + '] Created ticket ' + (created.id || '') + '.');
        setStatus('Created ticket "' + (created.subject || '') + '".', false);
        await Promise.all([loadTickets(), loadAnalytics()]);
      } finally {
        btn.disabled = false;
      }
    });

    $('customerForm').addEventListener('submit', async function (e) {
      e.preventDefault();
      const btn = $('canonizeBtn');
      const feedback = $('canonFeedback');
      btn.disabled = true;
      try {
        const resp = await apiFetch('/api/canon/customer', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            email: $('custEmail').value,
            name: $('custName').value,
            phone: $('custPhone').value,
            planTier: $('custTier').value
          })
        });
        if (!resp.ok) {
          feedback.textContent = 'Canon intake failed (HTTP ' + resp.status + ').';
          return;
        }
        const result = await resp.json();
        const email = (result.canonical && result.canonical.email) || '';
        const msg = 'Canon outcome: ' + result.outcome + ' (email=' + email + ')';
        feedback.textContent = msg;
        logEvent('[' + state.tenant + '] ' + msg);
        await loadCustomers();
      } finally {
        btn.disabled = false;
      }
    });

    $('refreshTicketsBtn').addEventListener('click', loadTickets);
    $('refreshCustomersBtn').addEventListener('click', loadCustomers);
    $('analyticsBtn').addEventListener('click', loadAnalytics);
    $('aiRefreshBtn').addEventListener('click', loadAiSources);
    $('aiResetBtn').addEventListener('click', resetAiSource);
    $('reloadFactsBtn').addEventListener('click', loadKoanFacts);
    $('mcpRedactionBtn').addEventListener('click', verifyMcpRedaction);
    $('mcpToolsBtn').addEventListener('click', listMcpTools);
  }

  document.addEventListener('DOMContentLoaded', async function () {
    bindUiEvents();
    await loadPersonas();
    await refreshAll();
    connectTicketSse();
  });
})();
