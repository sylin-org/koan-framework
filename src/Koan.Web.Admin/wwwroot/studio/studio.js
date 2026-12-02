const studioRoot = document.body.dataset.studioRoot || '/_koan';

const state = {
  context: null,
  status: null,
  health: null,
  facts: null,
  factQuery: '',
  factPreset: '',
  entityQuery: '',
  capabilities: null,
  capabilitiesStatus: 0,
  capabilityQuery: '',
};

const byId = (id) => document.getElementById(id);

function el(tag, textContent, className) {
  const node = document.createElement(tag);
  if (textContent !== undefined && textContent !== null) {
    node.textContent = String(textContent);
  }
  if (className) {
    node.className = className;
  }
  return node;
}

function safeHref(value) {
  try {
    const url = new URL(String(value || ''), window.location.origin);
    return url.protocol === 'http:' || url.protocol === 'https:' ? url.pathname + url.search : null;
  } catch {
    return null;
  }
}

async function fetchJson(url) {
  const response = await fetch(url, {
    headers: { Accept: 'application/json' },
    cache: 'no-store',
    signal: AbortSignal.timeout(10_000),
  });
  return { ok: response.ok, status: response.status, data: response.ok ? await response.json() : null };
}

async function fetchText(url) {
  const response = await fetch(url, {
    cache: 'no-store',
    signal: AbortSignal.timeout(10_000),
  });
  return { ok: response.ok, status: response.status, text: response.ok ? await response.text() : '' };
}

/* --- Accessible tabs with roving tabindex + hidden="until-found" + beforematch --- */
function initTabs() {
  const tablist = document.querySelector('[role="tablist"]');
  const tabs = Array.from(tablist.querySelectorAll('[role="tab"]'));
  const panels = tabs.map((tab) => document.querySelector(`[aria-labelledby="${tab.id}"]`));

  function selectTab(nextTab, shouldFocus = false) {
    tabs.forEach((tab, index) => {
      const selected = tab === nextTab;
      tab.setAttribute('aria-selected', selected ? 'true' : 'false');
      tab.tabIndex = selected ? 0 : -1;
      const panel = panels[index];
      if (!panel) return;
      if (selected) {
        panel.removeAttribute('hidden');
      } else {
        panel.hidden = 'until-found';
      }
    });
    nextTab.scrollIntoView({ block: 'nearest', inline: 'nearest' });
    if (shouldFocus) nextTab.focus();
  }

  tablist.addEventListener('click', (event) => {
    const tab = event.target.closest('[role="tab"]');
    if (tab) selectTab(tab, true);
  });

  tablist.addEventListener('keydown', (event) => {
    const current = tabs.indexOf(document.activeElement);
    if (current < 0) return;
    let next = current;
    if (event.key === 'ArrowRight') next = (current + 1) % tabs.length;
    else if (event.key === 'ArrowLeft') next = (current - 1 + tabs.length) % tabs.length;
    else if (event.key === 'Home') next = 0;
    else if (event.key === 'End') next = tabs.length - 1;
    else return;
    event.preventDefault();
    selectTab(tabs[next], true);
  });

  panels.forEach((panel, index) => {
    panel?.addEventListener('beforematch', () => selectTab(tabs[index], false));
  });
}

/* --- Copy buttons using Invoker Commands with feature-detected fallback --- */
const copyTimers = new WeakMap();
let lastAnnouncement = '';

function reportCopy(button, ok) {
  const tip = button.nextElementSibling;
  clearTimeout(copyTimers.get(button));
  button.removeAttribute('data-copied');
  button.removeAttribute('data-failed');
  let message = ok ? 'Copied' : 'Copy failed';
  if (message === lastAnnouncement) message += '\u00A0';
  lastAnnouncement = message;
  tip.textContent = '';
  void button.offsetWidth;
  button.setAttribute(ok ? 'data-copied' : 'data-failed', '');
  requestAnimationFrame(() => {
    tip.textContent = message;
  });
  copyTimers.set(button, setTimeout(() => {
    button.removeAttribute('data-copied');
    button.removeAttribute('data-failed');
    tip.textContent = '';
  }, 2000));
}

function legacyCopy(text) {
  const previousFocus = document.activeElement;
  const field = Object.assign(document.createElement('textarea'), { value: text });
  field.setAttribute('readonly', '');
  field.style.cssText = 'position:fixed;inset-block-start:0;opacity:0';
  document.body.append(field);
  field.select();
  try {
    return document.execCommand('copy');
  } finally {
    field.remove();
    previousFocus?.focus({ preventScroll: true });
  }
}

async function copyTarget(button, target) {
  const value = target.matches('input, textarea') ? target.value : target.innerText.trim();
  if (!value) return;
  try {
    if (navigator.clipboard?.writeText) {
      await navigator.clipboard.writeText(value);
    } else if (!legacyCopy(value)) {
      throw new Error('Clipboard unavailable');
    }
    reportCopy(button, true);
  } catch {
    if (legacyCopy(value)) {
      reportCopy(button, true);
    } else {
      reportCopy(button, false);
    }
  }
}

function initCopyButtons() {
  if ('CommandEvent' in window) {
    document.addEventListener('command', (event) => {
      if (event.command.startsWith('--copy')) {
        copyTarget(event.source, event.target);
      }
    }, true);
  } else {
    document.addEventListener('click', (event) => {
      if (event.defaultPrevented) return;
      const button = event.target.closest('button[command^="--copy"]');
      if (!button) return;
      const target = document.getElementById(button.getAttribute('commandfor'));
      if (target) copyTarget(button, target);
    });
  }
}

const svgNs = 'http://www.w3.org/2000/svg';

function svgIcon(className, children) {
  const svg = document.createElementNS(svgNs, 'svg');
  for (const [name, value] of Object.entries({
    class: className, width: '16', height: '16', viewBox: '0 0 24 24',
    fill: 'none', stroke: 'currentColor', 'stroke-width': '2', 'aria-hidden': 'true',
  })) {
    svg.setAttribute(name, value);
  }
  for (const [tag, attributes] of children) {
    const child = document.createElementNS(svgNs, tag);
    for (const [name, value] of Object.entries(attributes)) child.setAttribute(name, value);
    svg.append(child);
  }
  return svg;
}

/* Builds the same copy control the static markup uses: a --copy invoker bound to a target id, plus its status tip. */
function copyControl(targetId, label) {
  const wrapper = el('span', null, 'copy');
  const button = el('button', null, 'copy-button');
  button.type = 'button';
  button.setAttribute('command', '--copy');
  button.setAttribute('commandfor', targetId);
  button.setAttribute('aria-label', label);
  button.append(
    svgIcon('icon-copy', [
      ['rect', { x: '9', y: '9', width: '13', height: '13', rx: '2' }],
      ['path', { d: 'M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1' }],
    ]),
    svgIcon('icon-check', [['polyline', { points: '20 6 9 17 4 12' }]]),
    el('span', 'Copy'),
  );
  const tip = el('span', null, 'tip');
  tip.setAttribute('role', 'status');
  wrapper.append(button, tip);
  return wrapper;
}

/* --- Theme selector --- */
function initTheme() {
  const select = byId('theme-select');
  const saved = localStorage.getItem('koan.studio.theme') || 'system';
  select.value = saved;
  applyTheme(saved);
  select.addEventListener('change', () => {
    localStorage.setItem('koan.studio.theme', select.value);
    applyTheme(select.value);
  });
}

function applyTheme(mode) {
  if (mode === 'light' || mode === 'dark') {
    document.documentElement.dataset.theme = mode;
  } else {
    delete document.documentElement.dataset.theme;
  }
}

/* --- Rendering --- */
function renderHeaderKpis() {
  const envName = state.context?.environment?.environmentName || 'Development';
  const healthOverall = state.health?.overall || state.status?.health?.overall || 'Unknown';
  const entities = state.context?.entities || [];
  const machineCount = entities.reduce((acc, e) => acc + (e.stateMachines?.length || 0), 0);
  const factCount = state.facts?.facts?.length || 0;

  byId('kpi-environment').textContent = envName;
  byId('kpi-health').textContent = healthOverall;
  byId('kpi-entities').textContent = String(entities.length);
  byId('kpi-machines').textContent = String(machineCount);
  byId('kpi-facts').textContent = String(factCount);
  byId('overview-captured').textContent = state.context?.capturedAtUtc
    ? `Captured ${new Date(state.context.capturedAtUtc).toLocaleTimeString()}`
    : '';
}

function renderOverview() {
  const badges = byId('readiness-badges');
  const links = byId('quick-links');
  const metrics = byId('runtime-metrics');

  const overall = state.health?.overall || 'Unknown';
  const healthClass = overall.toLowerCase() === 'healthy' ? 'ok'
    : overall.toLowerCase() === 'degraded' ? 'warn'
    : overall.toLowerCase() === 'unhealthy' ? 'danger' : '';

  const badgeNodes = [el('span', `Overall: ${overall}`, `pill ${healthClass}`.trim())];
  for (const comp of state.health?.components || []) {
    const cls = String(comp.status || '').toLowerCase() === 'healthy' ? 'ok'
      : String(comp.status || '').toLowerCase() === 'degraded' ? 'warn' : 'danger';
    badgeNodes.push(el('span', `${comp.component}: ${comp.status}`, `pill ${cls}`));
  }
  badges.replaceChildren(...badgeNodes);

  const ep = state.context?.endpoints || {};
  const linkItems = [
    ['Admin Dashboard', ep.adminUiUrl],
    ['Admin Status JSON', ep.adminStatusUrl],
    ['Admin Health JSON', ep.adminHealthUrl],
    ['Runtime Facts JSON', ep.factsUrl],
    ['OpenAPI JSON', ep.openApiUrl],
    ['Swagger UI', ep.swaggerUrl],
    ['MCP Map JSON', ep.mcpMapUrl],
    ['Client ESM', ep.clientMjsUrl],
    ['Client Types (.d.ts)', ep.clientDtsUrl],
  ];

  const linkNodes = [];
  for (const [label, url] of linkItems) {
    const href = safeHref(url);
    if (!href) continue;
    const anchor = el('a', label, 'pill-link');
    anchor.href = href;
    anchor.rel = 'noreferrer';
    linkNodes.push(anchor);
  }
  links.replaceChildren(...linkNodes);

  const runtime = state.status?.runtime;
  const tileData = [
    ['Modules', String(state.status?.modules?.length ?? 0)],
    ['Process', runtime?.process?.name ? `${runtime.process.name} (PID ${runtime.process.processId})` : '—'],
    ['Framework', runtime?.machine?.frameworkDescription || '—'],
    ['GC Mode', runtime?.garbageCollector ? (runtime.garbageCollector.isServerGc ? 'Server' : 'Workstation') : '—'],
  ];
  const tileNodes = tileData.map(([label, value]) => {
    const tile = el('div', null, 'metric-tile');
    tile.append(el('span', label), el('strong', value));
    return tile;
  });
  metrics.replaceChildren(...tileNodes);
}

function factMatchesPreset(fact, preset) {
  if (!preset) return true;
  const haystack = `${fact.code} ${fact.subject} ${fact.summary} ${fact.source} ${fact.reasonCode}`.toLowerCase();
  if (preset === 'provider') {
    return haystack.includes('provider') || haystack.includes('adapter') || haystack.includes('election');
  }
  if (preset === 'ai') {
    return haystack.includes('ai') || haystack.includes('ollama') || haystack.includes('openai') || haystack.includes('embedding');
  }
  return haystack.includes(preset.toLowerCase());
}

function renderFacts() {
  const tbody = byId('facts-body');
  const empty = byId('facts-empty');
  const facts = state.facts?.facts || [];

  if (!state.facts) {
    tbody.replaceChildren();
    empty.textContent = 'Runtime facts endpoint (/.well-known/Koan/facts) is unavailable or returned non-200.';
    empty.hidden = false;
    return;
  }

  const query = state.factQuery.trim().toLowerCase();
  const filtered = facts.filter((fact) => {
    if (!factMatchesPreset(fact, state.factPreset)) return false;
    if (!query) return true;
    return [fact.code, fact.state, fact.subject, fact.summary, fact.source, fact.reasonCode, fact.correction]
      .some((v) => String(v || '').toLowerCase().includes(query));
  });

  if (filtered.length === 0) {
    tbody.replaceChildren();
    empty.textContent = facts.length === 0 ? 'No runtime facts recorded yet.' : 'No runtime facts match this filter.';
    empty.hidden = false;
    return;
  }

  empty.hidden = true;
  const rows = filtered.map((fact) => {
    const tr = document.createElement('tr');
    const codeTd = document.createElement('td');
    codeTd.append(el('code', fact.code));

    const stateTd = document.createElement('td');
    const stateText = String(fact.state || 'Observed');
    const stateClass = stateText === 'Degraded' || stateText === 'Failed' ? 'danger'
      : stateText === 'Fallback' ? 'warn' : 'ok';
    stateTd.append(el('span', stateText, `pill ${stateClass}`));

    const subjectTd = document.createElement('td');
    subjectTd.append(el('code', fact.subject));

    const summaryTd = document.createElement('td');
    summaryTd.append(el('div', fact.summary));
    if (fact.correction) {
      summaryTd.append(el('div', `Fix: ${fact.correction}`, 'muted'));
    }

    tr.append(codeTd, stateTd, subjectTd, summaryTd, el('td', fact.source), el('td', fact.reasonCode));
    return tr;
  });
  tbody.replaceChildren(...rows);
}

function renderEntities() {
  const container = byId('entities-container');
  const entities = state.context?.entities || [];
  const query = state.entityQuery.trim().toLowerCase();

  const visible = entities.filter((entity) => {
    if (!query) return true;
    const tokens = [
      entity.entityName,
      entity.fullName,
      entity.keyType,
      ...(entity.parentRelationships || []).flatMap((p) => [p.propertyName, p.parentType, p.onDelete]),
      ...(entity.sensitiveFields || []).flatMap((f) => [f.name, f.wirePolicy, f.category]),
      ...(entity.stateMachines || []).flatMap((sm) => [
        sm.statePropertyName,
        ...sm.transitions.flatMap((t) => [t.verb, t.to, t.access, ...(t.from || [])]),
      ]),
    ];
    return tokens.some((v) => String(v || '').toLowerCase().includes(query));
  });

  if (visible.length === 0) {
    container.replaceChildren(el('p', entities.length === 0
      ? 'No concrete Koan Entity types were discovered.'
      : 'No entities match this filter.', 'empty'));
    return;
  }

  const cards = visible.map((entity) => {
    const card = el('article', null, 'entity-card');

    const head = el('div', null, 'card-head');
    const titleBox = document.createElement('div');
    titleBox.append(el('h3', entity.entityName), el('p', entity.fullName, 'muted'));
    const badges = el('div', null, 'badge-row');
    badges.append(el('span', `Key: ${entity.keyType}`, 'pill'));
    if (entity.isSoftDelete) badges.append(el('span', 'SoftDelete', 'pill'));
    if (entity.isAudited) badges.append(el('span', 'Audited', 'pill'));
    head.append(titleBox, badges);
    card.append(head);

    if (entity.parentRelationships?.length) {
      const sec = el('div', null, 'entity-section');
      sec.append(el('h4', 'Parent Relationships'));
      const row = el('div', null, 'badge-row');
      for (const edge of entity.parentRelationships) {
        row.append(el('span', `${edge.propertyName} -> ${edge.parentType} (OnDelete: ${edge.onDelete})`, 'pill'));
      }
      sec.append(row);
      card.append(sec);
    }

    if (entity.hasRenamedMembers && entity.renamedAliases?.length) {
      const sec = el('div', null, 'entity-section');
      sec.append(el('h4', 'Renamed Aliases'));
      const row = el('div', null, 'badge-row');
      for (const alias of entity.renamedAliases) {
        row.append(el('span', `${alias.propertyName} <- ${(alias.priorNames || []).join(', ')}`, 'pill'));
      }
      sec.append(row);
      card.append(sec);
    }

    if (entity.sensitiveFields?.length) {
      const sec = el('div', null, 'entity-section');
      sec.append(el('h4', 'Sensitive Fields (Metadata Only)'));
      const row = el('div', null, 'badge-row');
      for (const field of entity.sensitiveFields) {
        const flags = [field.category || 'privileged', field.wirePolicy, field.encryptAtRest ? 'EncryptAtRest' : 'Plaintext'];
        const cls = field.wirePolicy === 'WriteOnly' ? 'danger' : 'warn';
        row.append(el('span', `${field.name}: ${flags.join(' · ')}`, `pill ${cls}`));
      }
      sec.append(row);
      card.append(sec);
    }

    if (entity.stateMachines?.length) {
      for (const sm of entity.stateMachines) {
        const sec = el('div', null, 'entity-section');
        sec.append(el('h4', `Lifecycle.States · ${sm.statePropertyName} (${sm.stateType})`));
        if (sm.initialStates?.length) {
          const initRow = el('div', null, 'badge-row');
          initRow.append(el('span', `Initial: ${sm.initialStates.join(', ')}`, 'pill ok'));
          sec.append(initRow);
        }

        const wrapper = el('div', null, 'table-wrapper');
        wrapper.tabIndex = 0;
        wrapper.setAttribute('role', 'region');
        wrapper.setAttribute('aria-label', `${entity.entityName} ${sm.statePropertyName} transitions`);
        const table = document.createElement('table');
        const thead = document.createElement('thead');
        const hr = document.createElement('tr');
        for (const h of ['From', 'Verb', 'To', 'Access', 'Guard']) {
          const th = el('th', h);
          th.scope = 'col';
          hr.append(th);
        }
        thead.append(hr);

        const tbody = document.createElement('tbody');
        for (const t of sm.transitions || []) {
          const tr = document.createElement('tr');
          const verbTd = document.createElement('td');
          verbTd.append(el('code', t.verb));
          tr.append(
            el('td', (t.from || []).join(', ')),
            verbTd,
            el('td', t.to),
            el('td', t.access || 'open'),
            el('td', t.hasGuard ? 'Yes' : 'No'),
          );
          tbody.append(tr);
        }
        table.append(thead, tbody);
        wrapper.append(table);
        sec.append(wrapper);
        card.append(sec);
      }
    }

    return card;
  });

  container.replaceChildren(...cards);
}

/* --- Capabilities & Needs (outcome catalog vs. composed modules) --- */
const capabilityStatusClass = { active: 'ok', partial: 'warn', available: '' };

function recipeMatches(recipe, intent, query) {
  if (!query) return true;
  return [
    intent?.title, intent?.need, recipe.id, recipe.title, recipe.domain, recipe.status,
    recipe.getsYou, recipe.worksIf, ...(recipe.packages || []).map((p) => p.id),
  ].some((v) => String(v || '').toLowerCase().includes(query));
}

function snippetBlock(id, heading, text, copyLabel) {
  const block = el('section', null, 'capability-snippet');
  const head = el('div', null, 'card-head');
  head.append(el('h5', heading), copyControl(id, copyLabel));
  const pre = el('pre');
  pre.tabIndex = 0;
  const code = el('code', text);
  code.id = id;
  pre.append(code);
  block.append(head, pre);
  return block;
}

function renderRecipe(recipe, intentId) {
  const card = el('article', null, 'entity-card capability-recipe');
  const key = `${intentId}-${recipe.id}`;
  const headingId = `cap-recipe-${key}`;
  card.setAttribute('aria-labelledby', headingId);

  const head = el('div', null, 'card-head');
  const titleBox = document.createElement('div');
  const title = el('h4', recipe.title);
  title.id = headingId;
  titleBox.append(title, el('p', recipe.path, 'muted'));
  const status = String(recipe.status || 'available');
  head.append(titleBox, el('span', status, `pill ${capabilityStatusClass[status] ?? ''}`.trim()));
  card.append(head);

  if (recipe.getsYou) card.append(el('p', recipe.getsYou));
  if (recipe.worksIf) card.append(el('p', `Works if: ${recipe.worksIf}`, 'muted'));

  if (recipe.packages?.length) {
    const row = el('ul', null, 'badge-row module-list');
    row.setAttribute('aria-label', `${recipe.title} packages`);
    for (const pkg of recipe.packages) {
      row.append(el('li', `${pkg.id}${pkg.active ? ' (active)' : ''}`, `pill ${pkg.active ? 'ok' : ''}`.trim()));
    }
    card.append(row);
  }

  if (recipe.install?.length) {
    card.append(snippetBlock(`cap-install-${key}`, 'Install', recipe.install.join('\n'), `Copy install commands for ${recipe.title}`));
  }
  card.append(snippetBlock(`cap-prompt-${key}`, 'Agent prompt', recipe.agentPrompt || '', `Copy agent prompt for ${recipe.title}`));
  return card;
}

function packagePills(label, packages) {
  const sec = el('div', null, 'entity-section');
  sec.append(el('h4', label));
  const row = el('ul', null, 'badge-row module-list');
  row.setAttribute('aria-label', label);
  for (const id of packages) row.append(el('li', id, 'pill'));
  if (!packages.length) row.append(el('li', 'None', 'pill'));
  sec.append(row);
  return sec;
}

function renderCapabilities() {
  const statusLine = byId('capabilities-status');
  const modulesList = byId('active-modules');
  const container = byId('capabilities-intents');
  const data = state.capabilities;

  if (!data) {
    statusLine.textContent = `Capabilities endpoint returned HTTP ${state.capabilitiesStatus || 'error'}.`;
    modulesList.replaceChildren();
    byId('active-modules-count').textContent = '0';
    container.replaceChildren();
    return;
  }

  const modules = data.activeModules || [];
  byId('active-modules-count').textContent = String(modules.length);
  modulesList.replaceChildren(...modules.map((name) => el('li', name, 'pill ok')));

  const recipes = data.recipes || [];
  if (!data.catalogAvailable) {
    statusLine.textContent = `Outcome catalog unavailable: ${data.catalogProblem || 'not embedded in this build.'}`;
  } else {
    const counts = recipes.reduce((acc, r) => ({ ...acc, [r.status]: (acc[r.status] || 0) + 1 }), {});
    statusLine.textContent = `${recipes.length} recipes · ${counts.active || 0} active · ${counts.partial || 0} partial · ${counts.available || 0} available`;
  }

  const query = state.capabilityQuery.trim().toLowerCase();
  const recipesById = new Map(recipes.map((r) => [r.id, r]));
  const cards = [];
  for (const intent of data.intents || []) {
    const intentRecipes = (intent.recipes || [])
      .map((id) => recipesById.get(id))
      .filter((recipe) => recipe && recipeMatches(recipe, intent, query));
    if (query && intentRecipes.length === 0) continue;

    const card = el('article', null, 'card capability-intent');
    const headingId = `cap-intent-${intent.id}`;
    card.setAttribute('aria-labelledby', headingId);
    const head = el('div', null, 'card-head');
    const titleBox = document.createElement('div');
    const title = el('h3', intent.title);
    title.id = headingId;
    titleBox.append(title, el('p', intent.need, 'muted'));
    head.append(titleBox, el('span', `${intentRecipes.length} recipe(s)`, 'pill'));
    card.append(head);

    const stacks = el('div', null, 'section-grid');
    stacks.append(
      packagePills('Recommended Default Stack', intent.defaultStack || []),
      packagePills('Additional Supported Engines', intent.additionalEngines || []),
    );
    card.append(stacks);

    const grid = el('div', null, 'entity-grid');
    grid.append(...intentRecipes.map((recipe) => renderRecipe(recipe, intent.id)));
    card.append(grid);
    cards.push(card);
  }

  if (cards.length === 0) {
    container.replaceChildren(el('p', recipes.length === 0
      ? 'No outcome recipes are available in this build.'
      : 'No needs or recipes match this filter.', 'empty'));
    return;
  }
  container.replaceChildren(...cards);
}

async function refreshCapabilities() {
  const url = state.context?.endpoints?.capabilitiesUrl || `${studioRoot}/studio/capabilities`;
  const res = await fetchJson(url).catch(() => ({ ok: false, status: 0, data: null }));
  state.capabilities = res.data;
  state.capabilitiesStatus = res.status;
  renderCapabilities();
}

/* --- Typed client SDK snippets (types download + Vite proxy), bound to this host's origin --- */
function renderClientSdkSnippets(dtsUrl) {
  const origin = window.location.origin;
  const dtsHref = new URL(dtsUrl, origin).href;

  byId('client-dts-download').textContent = `curl -s ${dtsHref} -o src/koan-client.d.ts`;
  byId('client-vite-proxy').textContent = [
    '// vite.config.ts',
    "import { defineConfig } from 'vite';",
    '',
    'export default defineConfig({',
    '  server: {',
    '    proxy: {',
    `      '/api': '${origin}',`,
    `      '/_koan': '${origin}',`,
    '    },',
    '  },',
    '});',
  ].join('\n');
}

async function refreshClientSurface() {
  const mjsUrl = state.context?.endpoints?.clientMjsUrl || '/_koan/client.mjs';
  const dtsUrl = state.context?.endpoints?.clientDtsUrl || '/_koan/client.d.ts';

  byId('client-import-snippet').textContent = `import { koan } from '${mjsUrl}';`;
  renderClientSdkSnippets(dtsUrl);

  const [dtsRes, mjsRes] = await Promise.all([
    fetchText(dtsUrl).catch(() => ({ ok: false, status: 0, text: '' })),
    fetchText(mjsUrl).catch(() => ({ ok: false, status: 0, text: '' })),
  ]);

  const badge = byId('client-status-badge');
  if (mjsRes.ok && dtsRes.ok) {
    badge.textContent = 'Active';
    badge.className = 'pill ok';
  } else {
    badge.textContent = `Unavailable (${mjsRes.status || dtsRes.status || 'network'})`;
    badge.className = 'pill warn';
  }

  byId('client-dts-preview').textContent = dtsRes.ok
    ? dtsRes.text
    : `// ${dtsUrl} returned HTTP ${dtsRes.status || 'error'} (client generator endpoint not mounted).`;

  byId('client-mjs-preview').textContent = mjsRes.ok
    ? mjsRes.text
    : `// ${mjsUrl} returned HTTP ${mjsRes.status || 'error'} (client generator endpoint not mounted).`;
}

async function refreshSurfaces() {
  const openApiUrl = state.context?.endpoints?.openApiUrl || '/openapi/v1.json';
  const swaggerUrl = state.context?.endpoints?.swaggerUrl || '/swagger';
  const mcpMapUrl = state.context?.endpoints?.mcpMapUrl || '/mcp/map.json';

  const swaggerLink = byId('swagger-link');
  const safeSwagger = safeHref(swaggerUrl);
  if (safeSwagger) swaggerLink.href = safeSwagger;

  const [openApiRes, mcpRes] = await Promise.all([
    fetchJson(openApiUrl).catch(() => ({ ok: false, status: 0, data: null })),
    fetchJson(mcpMapUrl).catch(() => ({ ok: false, status: 0, data: null })),
  ]);

  const openApiBody = byId('openapi-body');
  const openApiStatus = byId('openapi-status');
  if (!openApiRes.ok || !openApiRes.data) {
    openApiStatus.textContent = `${openApiUrl} returned HTTP ${openApiRes.status || 'error'} (Koan.Web.OpenApi not composed or disabled).`;
    openApiBody.replaceChildren();
  } else {
    const doc = openApiRes.data;
    const paths = doc.paths || {};
    const rows = [];
    for (const [pathKey, operations] of Object.entries(paths)) {
      for (const [method, op] of Object.entries(operations || {})) {
        if (typeof op !== 'object' || op === null) continue;
        const tr = document.createElement('tr');
        const methodTd = document.createElement('td');
        methodTd.append(el('span', method.toUpperCase(), 'pill'));
        const pathTd = document.createElement('td');
        pathTd.append(el('code', pathKey));
        tr.append(methodTd, pathTd, el('td', op.summary || op.operationId || ''));
        rows.push(tr);
      }
    }
    openApiStatus.textContent = `${doc.info?.title || 'OpenAPI'} ${doc.info?.version || ''} · ${rows.length} operations`;
    openApiBody.replaceChildren(...rows);
  }

  const mcpStatus = byId('mcp-status');
  const mcpBadge = byId('mcp-transport-badge');
  const mcpContainer = byId('mcp-tools-container');
  if (!mcpRes.ok || !mcpRes.data) {
    mcpBadge.textContent = `Unavailable (${mcpRes.status || 'error'})`;
    mcpBadge.className = 'pill warn';
    mcpStatus.textContent = `${mcpMapUrl} returned HTTP ${mcpRes.status || 'error'} (Koan.Mcp not composed or disabled).`;
    mcpContainer.replaceChildren();
  } else {
    const mcp = mcpRes.data;
    const transport = mcp.transport || {};
    mcpBadge.textContent = transport.streamableHttp ? `HTTP ${transport.httpRoute || '/mcp'}` : 'STDIO';
    mcpBadge.className = 'pill ok';
    const entityCount = mcp.entities?.length || 0;
    const customCount = mcp.customTools?.length || 0;
    mcpStatus.textContent = `${mcp.identity?.name || 'Koan MCP'} · ${entityCount} entity toolset(s), ${customCount} custom tool(s)`;

    const cards = [];
    for (const group of mcp.entities || []) {
      const box = el('div', null, 'entity-card');
      box.append(el('h3', `${group.name} (${(group.tools || []).length} tools)`));
      const toolRow = el('div', null, 'badge-row');
      for (const tool of group.tools || []) {
        toolRow.append(el('span', tool.name, 'pill'));
      }
      box.append(toolRow);
      cards.push(box);
    }
    if (customCount > 0) {
      const box = el('div', null, 'entity-card');
      box.append(el('h3', `Custom & AI Tools (${customCount})`));
      const toolRow = el('div', null, 'badge-row');
      for (const tool of mcp.customTools || []) {
        toolRow.append(el('span', tool.name, 'pill'));
      }
      box.append(toolRow);
      cards.push(box);
    }
    mcpContainer.replaceChildren(...cards);
  }
}

async function refreshAll() {
  const notice = byId('studio-notice');
  const refreshBtn = byId('refresh-all');
  notice.hidden = true;
  refreshBtn.disabled = true;

  try {
    const ctxUrl = `${studioRoot}/studio/context`;
    const ctxRes = await fetchJson(ctxUrl);
    if (!ctxRes.ok || !ctxRes.data) {
      throw new Error(ctxRes.status === 401 || ctxRes.status === 403
        ? 'Your authenticated user does not satisfy the Koan Admin policy.'
        : `Studio context request failed (${ctxRes.status}).`);
    }

    state.context = ctxRes.data;
    const ep = state.context.endpoints;

    const [statusRes, healthRes, factsRes] = await Promise.all([
      fetchJson(ep.adminStatusUrl).catch(() => ({ ok: false, data: null })),
      fetchJson(ep.adminHealthUrl).catch(() => ({ ok: false, data: null })),
      fetchJson(ep.factsUrl).catch(() => ({ ok: false, data: null })),
    ]);

    state.status = statusRes.data;
    state.health = healthRes.data;
    state.facts = factsRes.data;

    renderHeaderKpis();
    renderOverview();
    renderFacts();
    renderEntities();

    await Promise.all([refreshClientSurface(), refreshSurfaces(), refreshCapabilities()]);
  } catch (error) {
    notice.textContent = error instanceof Error ? error.message : String(error);
    notice.hidden = false;
  } finally {
    refreshBtn.disabled = false;
  }
}

function initFilters() {
  byId('facts-filter').addEventListener('input', (event) => {
    state.factQuery = event.target.value;
    renderFacts();
  });

  document.querySelector('.chip-bar').addEventListener('click', (event) => {
    const chip = event.target.closest('button[data-fact-preset]');
    if (!chip) return;
    for (const item of document.querySelectorAll('button[data-fact-preset]')) {
      item.setAttribute('aria-pressed', item === chip ? 'true' : 'false');
    }
    state.factPreset = chip.dataset.factPreset || '';
    renderFacts();
  });

  byId('entities-filter').addEventListener('input', (event) => {
    state.entityQuery = event.target.value;
    renderEntities();
  });

  byId('capabilities-filter').addEventListener('input', (event) => {
    state.capabilityQuery = event.target.value;
    renderCapabilities();
  });

  byId('refresh-all').addEventListener('click', refreshAll);
}

initTheme();
initTabs();
initCopyButtons();
initFilters();
refreshAll();
