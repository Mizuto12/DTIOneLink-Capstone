(function () {
  const root = document.getElementById('reports-root');
  const isEmployee = root.dataset.role === 'Employee';

  // How each category is shown. "cards" is the prototype's Active Tasks
  // layout; every other category is a table. Preview = how many a section
  // shows under "All Categories"; page = how many per page on its own.
  const HISTORY = {
    category: 'Task History', title: isEmployee ? 'My Activity' : 'Task History',
    columns: ['Activity', 'When'], preview: 5, page: 10
  };
  const ACTIVE = { category: 'Active Tasks', cards: true, preview: 4, page: 8 };
  const table = (category, first, detail) => ({ category, columns: [first, detail, 'Last activity'], preview: 5, page: 10 });
  const SECTIONS = [
    // The Employee prototype leads with the person's own activity.
    ...(isEmployee ? [HISTORY, ACTIVE] : [ACTIVE, HISTORY]),
    table('Completed Tasks', 'Task', 'Status'),
    table('Retained', 'Record', 'Retention'),
    table('Archived', 'Record', 'Retention'),
    table('Disposed', 'Record', 'Retention')
  ];

  const BADGES = {
    'Overdue': 'rpp1-badge--danger', 'Retention ended': 'rpp1-badge--danger',
    'At risk': 'rpp1-badge--warning', 'Disposal due soon': 'rpp1-badge--warning',
    'Completed': 'rpp1-badge--done'
  };

  const $ = id => document.getElementById(id);
  const listEl = $('report-list');
  const statusEl = $('pagination-status');
  const pagerEl = $('pagination-controls');
  const searchInput = $('report-search');
  const categorySelect = $('category-select');
  const periodSelect = $('period-select');
  const periodMonths = $('period-months');
  const periodCustom = $('period-custom');
  const periodFrom = $('period-from');
  const periodTo = $('period-to');
  const periodSummary = $('period-summary');
  const periodReset = $('period-reset');
  const clearBtn = $('filters-clear');
  const historyNote = $('history-note');

  // The page starts with placeholder rows; they stay until the data arrives,
  // so slow wifi never shows "No reports yet" for reports still loading.
  const skeletonHtml = listEl.innerHTML;

  let reports = [];
  let summary = null;
  let loaded = false;
  let currentPage = 1;
  // The period the lists were loaded with. Export uses this, never dates
  // typed into the custom range but not applied.
  let appliedPeriod = null;
  let appliedChoice = 'all';
  let requestNo = 0;

  const escapeHtml = value => String(value ?? '').replace(/[&<>"']/g,
    c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const slug = text => text.toLowerCase().replace(/\s+/g, '-');
  const searchTerm = () => searchInput.value.trim();
  const category = () => categorySelect.value;

  // ---------- Filtering ----------
  function matching() {
    const term = searchTerm().toLowerCase();
    return reports.filter(r =>
      (category() === 'All Categories' || r.category === category()) &&
      (term === '' || [r.title, r.owner, r.id, r.tag].some(v => (v || '').toLowerCase().includes(term))));
  }

  // ---------- Summary band ----------
  // Task figures are counted from the period's list itself, so they always
  // agree with it; decision figures come from /Reports/Summary.
  function renderMetrics() {
    const count = test => reports.filter(test).length;
    const values = {
      completed: loaded ? count(r => r.category === 'Completed Tasks') : null,
      active: loaded ? count(r => r.category === 'Active Tasks') : null,
      overdue: loaded ? count(r => r.category === 'Active Tasks' && r.badge === 'Overdue') : null,
      atrisk: loaded ? count(r => r.category === 'Active Tasks' && r.badge === 'At risk') : null,
      approvals: summary ? summary.approvals : null,
      returns: summary ? summary.returns : null
    };
    root.querySelectorAll('[data-metric]').forEach(el => {
      const v = values[el.dataset.metric];
      el.textContent = v === null || v === undefined ? '–' : v;
    });
  }

  function listedHistory() { return reports.filter(r => r.category === 'Task History').length; }
  function historyTotal() { return Math.max(summary ? summary.historyTotal : 0, listedHistory()); }

  function renderHistoryNote() {
    const capped = loaded && summary && summary.historyTotal > listedHistory();
    historyNote.hidden = !capped;
    historyNote.textContent = capped
      ? `This page lists and searches the newest ${listedHistory()} of ${summary.historyTotal} history entries. Export Excel includes all of them. Choose a shorter period to see older ones here.`
      : '';
  }

  // ---------- Rows ----------
  const subLine = (...parts) => `<span class="rpp1-sub">${parts.filter(Boolean).map(escapeHtml).join(' · ')}</span>`;
  const badge = text => `<span class="rpp1-badge ${BADGES[text] || ''}">${escapeHtml(text)}</span>`;

  function card(r) {
    const flagged = !!r.badge;
    return `
      <li class="rpp1-card" data-report-id="${escapeHtml(r.id)}">
        ${flagged ? badge(r.badge) : ''}
        <h4>${escapeHtml(r.title)}</h4>
        ${subLine(r.owner, r.tag === r.badge ? null : r.tag)}
        <span class="rpp1-sub">${escapeHtml(r.id)} · ${escapeHtml(r.time)}</span>
      </li>`;
  }

  function historyRow(r) {
    // A history title is "Task name — what happened", or "What happened: Task name".
    const cut = r.title.indexOf(' — ');
    const title = cut > -1
      ? `<strong>${escapeHtml(r.title.slice(0, cut))}</strong> — ${escapeHtml(r.title.slice(cut + 3))}`
      : `<strong>${escapeHtml(r.title)}</strong>`;
    // An Employee's list holds only their own entries, so no name is needed.
    return `
      <tr data-report-id="${escapeHtml(r.id)}">
        <td>${title}${subLine(isEmployee ? null : r.owner, r.tag)}</td>
        <td class="rpp1-when">${escapeHtml(r.time)}</td>
      </tr>`;
  }

  function itemRow(r) {
    const detail = r.badge && r.badge === r.tag ? badge(r.badge)
      : r.tag === 'Completed' ? badge(r.tag)
      : `${escapeHtml(r.tag || '—')}${r.badge ? ' ' + badge(r.badge) : ''}`;
    return `
      <tr data-report-id="${escapeHtml(r.id)}">
        <td><strong>${escapeHtml(r.title)}</strong>${subLine(r.owner, r.id)}</td>
        <td>${detail}</td>
        <td class="rpp1-when">${escapeHtml(r.time)}</td>
      </tr>`;
  }

  function section(def, items, shown, total) {
    const id = 'rpp1-' + slug(def.category);
    const el = document.createElement('section');
    el.className = 'rpp1-section';
    el.dataset.category = def.category;
    el.setAttribute('aria-labelledby', id);
    const body = def.cards
      ? `<ul class="rpp1-cards">${shown.map(card).join('')}</ul>`
      : `<div class="rpp1-table-wrap">
           <table class="rpp1-table rpp1-table--${def.columns.length}">
             <caption class="visually-hidden">${escapeHtml(def.title || def.category)}</caption>
             <thead><tr>${def.columns.map(c => `<th scope="col">${c}</th>`).join('')}</tr></thead>
             <tbody>${shown.map(def === HISTORY ? historyRow : itemRow).join('')}</tbody>
           </table>
         </div>`;
    el.innerHTML = `
      <div class="rpp1-section__head">
        <h3 id="${id}">${escapeHtml(def.title || def.category)}</h3>
        <span class="rpp1-count">${total}</span>
      </div>
      ${body}`;
    return el;
  }

  // ---------- Rendering ----------
  function emptyState(message) {
    const el = document.createElement('div');
    el.className = 'rpp1-empty';
    el.innerHTML = `<span class="material-symbols-outlined" aria-hidden="true">inbox</span><p>${escapeHtml(message)}</p>`;
    return el;
  }

  function pageButton(label, content, page, disabled, current) {
    const b = document.createElement('button');
    b.type = 'button';
    b.className = 'rpp1-page' + (current ? ' is-current' : '');
    b.setAttribute('aria-label', label);
    if (current) b.setAttribute('aria-current', 'page');
    b.innerHTML = content;
    b.disabled = disabled;
    b.addEventListener('click', () => {
      currentPage = page;
      render();
      // Keep keyboard users on the pager after it is redrawn.
      const again = pagerEl.querySelector(`[aria-label="${label}"]:not(:disabled)`) || pagerEl.querySelector('.is-current');
      if (again) again.focus();
    });
    return b;
  }

  function renderPager(totalPages) {
    pagerEl.innerHTML = '';
    if (totalPages < 2) return;
    const icon = name => `<span class="material-symbols-outlined" aria-hidden="true">${name}</span>`;
    pagerEl.appendChild(pageButton('Previous page', icon('chevron_left'), currentPage - 1, currentPage === 1));
    // First, last, and the pages around the current one.
    let last = 0;
    for (let n = 1; n <= totalPages; n++) {
      if (n !== 1 && n !== totalPages && Math.abs(n - currentPage) > 1) continue;
      if (last && n - last > 1) pagerEl.insertAdjacentHTML('beforeend', '<span class="rpp1-gap" aria-hidden="true">…</span>');
      pagerEl.appendChild(pageButton(`Page ${n}`, String(n), n, false, n === currentPage));
      last = n;
    }
    pagerEl.appendChild(pageButton('Next page', icon('chevron_right'), currentPage + 1, currentPage === totalPages));
  }

  const totalFor = (def, items) =>
    // History may be longer than what the page lists (see the note above it).
    def === HISTORY && !searchTerm() ? historyTotal() : items.length;

  function render() {
    updateClear();
    if (!loaded) return; // keep the placeholders (or the error) on screen
    renderMetrics();
    renderHistoryNote();
    const filtered = matching();
    listEl.innerHTML = '';
    pagerEl.innerHTML = '';

    if (filtered.length === 0) {
      const message = reports.length === 0
        ? (appliedPeriod ? 'No activity in this period.' : 'No reports yet.')
        : 'No reports match your search or filter.';
      listEl.appendChild(emptyState(message));
      statusEl.textContent = 'Showing 0 reports';
      return;
    }

    if (category() === 'All Categories') {
      let sections = 0;
      SECTIONS.forEach(def => {
        const items = filtered.filter(r => r.category === def.category);
        if (!items.length) return;
        sections++;
        const el = section(def, items, items.slice(0, def.preview), totalFor(def, items));
        if (items.length > def.preview) {
          const more = document.createElement('button');
          more.type = 'button';
          more.className = 'rpp1-link rpp1-more';
          // "All" would be wrong when the page lists only the newest history.
          const capped = def === HISTORY && totalFor(def, items) > items.length;
          more.textContent = `View ${capped ? 'the newest' : 'all'} ${items.length} in ${def.title || def.category}`;
          more.addEventListener('click', () => {
            categorySelect.value = def.category;
            onFilterChange();
            categorySelect.focus();
          });
          el.appendChild(more);
        }
        listEl.appendChild(el);
      });
      statusEl.textContent = `${filtered.length} report${filtered.length === 1 ? '' : 's'} in ${sections} categor${sections === 1 ? 'y' : 'ies'}`;
      return;
    }

    const def = SECTIONS.find(s => s.category === category());
    const totalPages = Math.max(1, Math.ceil(filtered.length / def.page));
    currentPage = Math.min(Math.max(1, currentPage), totalPages);
    const start = (currentPage - 1) * def.page;
    listEl.appendChild(section(def, filtered, filtered.slice(start, start + def.page), totalFor(def, filtered)));
    renderPager(totalPages);
    statusEl.textContent = `Showing ${start + 1}–${Math.min(start + def.page, filtered.length)} of ${filtered.length} reports · Page ${currentPage} of ${totalPages}`;
  }

  // ---------- Filters ----------
  function updateClear() {
    clearBtn.hidden = !searchTerm() && category() === 'All Categories' && periodSelect.value === 'all';
  }

  function onFilterChange() {
    currentPage = 1;
    rememberFilters();
    render();
  }

  searchInput.addEventListener('input', onFilterChange);
  categorySelect.addEventListener('change', onFilterChange);

  // Keeps the choices in the address, so a refresh (or a live update) keeps them.
  function rememberFilters() {
    const url = new URL(window.location.href);
    ['period', 'from', 'to', 'category', 'q'].forEach(k => url.searchParams.delete(k));
    if (appliedChoice !== 'all') url.searchParams.set('period', appliedChoice);
    if (appliedChoice === 'custom' && appliedPeriod) {
      url.searchParams.set('from', appliedPeriod.from);
      url.searchParams.set('to', appliedPeriod.to);
    }
    if (category() !== 'All Categories') url.searchParams.set('category', category());
    if (searchTerm()) url.searchParams.set('q', searchTerm());
    history.replaceState(null, '', url);
  }

  function restoreFilters() {
    const params = new URLSearchParams(window.location.search);
    const wanted = params.get('category');
    if (wanted && [...categorySelect.options].some(o => o.value === wanted)) categorySelect.value = wanted;
    searchInput.value = params.get('q') || '';
    const value = params.get('period');
    if (!value || ![...periodSelect.options].some(o => o.value === value && !o.disabled)) return;
    periodSelect.value = value;
    if (value === 'custom') {
      periodFrom.value = params.get('from') || '';
      periodTo.value = params.get('to') || '';
      periodCustom.hidden = false;
    }
  }

  // ---------- Period ----------
  // Dates are Philippine calendar dates (yyyy-mm-dd), whatever the device's
  // own time zone, to match the office's day.
  const MONTH_NAMES = ['January', 'February', 'March', 'April', 'May', 'June', 'July',
    'August', 'September', 'October', 'November', 'December'];

  function manilaToday() {
    // en-CA formats as yyyy-mm-dd.
    const s = new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Manila' }).format(new Date());
    const [y, m, d] = s.split('-').map(Number);
    return { y, m, d };
  }
  const pad = n => String(n).padStart(2, '0');
  const iso = (y, m, d) => `${y}-${pad(m)}-${pad(d)}`;
  const lastDay = (y, m) => new Date(Date.UTC(y, m, 0)).getUTCDate(); // m is 1-12
  function monthRange(y, m) {
    return { from: iso(y, m, 1), to: iso(y, m, lastDay(y, m)), label: `${MONTH_NAMES[m - 1]} ${y}` };
  }
  function prettyDate(value) {
    const [y, m, d] = value.split('-').map(Number);
    return `${MONTH_NAMES[m - 1].slice(0, 3)} ${d}, ${y}`;
  }

  // January–December of the current year. Months still to come are shown but
  // can't be picked.
  (function fillMonths() {
    const t = manilaToday();
    periodMonths.label = String(t.y);
    for (let m = 1; m <= 12; m++) {
      const opt = document.createElement('option');
      opt.value = `${t.y}-${pad(m)}`;
      opt.textContent = `${MONTH_NAMES[m - 1]} ${t.y}`;
      if (m > t.m) opt.disabled = true;
      periodMonths.appendChild(opt);
    }
  })();

  // { from, to, label } for the current choice, or null for All time.
  function chosenPeriod() {
    const value = periodSelect.value;
    const t = manilaToday();
    if (value === 'last-30') {
      // Today and the 29 days before it.
      const start = new Date(Date.UTC(t.y, t.m - 1, t.d - 29));
      return {
        from: iso(start.getUTCFullYear(), start.getUTCMonth() + 1, start.getUTCDate()),
        to: iso(t.y, t.m, t.d), label: 'the last 30 days'
      };
    }
    if (/^\d{4}-\d{2}$/.test(value)) { const [y, m] = value.split('-').map(Number); return monthRange(y, m); }
    if (value === 'custom' && periodFrom.value && periodTo.value) {
      return { from: periodFrom.value, to: periodTo.value,
        label: `${prettyDate(periodFrom.value)} to ${prettyDate(periodTo.value)}` };
    }
    return null;
  }

  function showPeriodSummary() {
    periodSummary.textContent = appliedPeriod ? `Showing activity in ${appliedPeriod.label}.` : 'Showing all activity.';
    periodReset.hidden = !appliedPeriod;
  }

  function onPeriodChange() {
    const custom = periodSelect.value === 'custom';
    periodCustom.hidden = !custom;
    if (custom) {
      if (!periodFrom.value || !periodTo.value) {
        // Start the custom range at this month, ready to adjust.
        const t = manilaToday();
        periodFrom.value = periodFrom.value || iso(t.y, t.m, 1);
        periodTo.value = periodTo.value || iso(t.y, t.m, t.d);
      }
      updateClear();
      periodFrom.focus();
      return; // waits for Apply
    }
    loadReports();
  }

  function showAllTime() {
    periodSelect.value = 'all';
    onPeriodChange();
    periodSelect.focus();
  }

  periodSelect.addEventListener('change', onPeriodChange);
  periodReset.addEventListener('click', showAllTime);
  clearBtn.addEventListener('click', () => {
    searchInput.value = '';
    categorySelect.value = 'All Categories';
    const reload = appliedPeriod !== null;
    periodSelect.value = 'all';
    periodCustom.hidden = true;
    periodFrom.value = periodTo.value = '';
    if (reload) loadReports(); else onFilterChange();
    searchInput.focus();
  });
  periodCustom.addEventListener('submit', (e) => {
    e.preventDefault();
    if (periodFrom.value > periodTo.value) {
      periodTo.setCustomValidity('The end date must be on or after the start date.');
      periodTo.reportValidity();
      return;
    }
    loadReports();
  });
  [periodFrom, periodTo].forEach(el => el.addEventListener('input', () => periodTo.setCustomValidity('')));

  // ---------- Export ----------
  // The workbook holds the period, category and search shown now. The server
  // applies them itself to the viewer's authorized data.
  $('export-btn').addEventListener('click', () => {
    const url = new URL('/Reports/Export', window.location.origin);
    if (appliedPeriod) {
      url.searchParams.set('from', appliedPeriod.from);
      url.searchParams.set('to', appliedPeriod.to);
    }
    if (category() !== 'All Categories') url.searchParams.set('category', category());
    if (searchTerm()) url.searchParams.set('q', searchTerm());
    window.location.href = url.toString();
  });

  // ---------- Load from the server ----------
  // ReportsController returns only what this user is allowed to see.
  function renderLoadError(error) {
    const signedOut = error && error.status === 401;
    listEl.innerHTML = `
      <div class="rpp1-empty load-error" role="alert">
        <span class="material-symbols-outlined" aria-hidden="true">error</span>
        <p>${escapeHtml((error && error.message) || "Couldn't load reports. Check your connection.")}</p>
        ${signedOut ? '<a class="rpp1-btn" href="/Account/Login">Sign in</a>'
          : '<button type="button" class="rpp1-btn load-error-retry">Try again</button>'}
      </div>`;
    const retry = listEl.querySelector('.load-error-retry');
    if (retry) retry.addEventListener('click', loadReports);
    statusEl.textContent = '';
  }

  async function getJson(path, period) {
    const url = new URL(path, window.location.origin);
    if (period) {
      url.searchParams.set('from', period.from);
      url.searchParams.set('to', period.to);
    }
    const res = await fetch(url, { headers: { 'Accept': 'application/json' }, credentials: 'same-origin' });
    if (!res.ok) {
      const body = await res.json().catch(() => null);
      throw { status: res.status, message: body && body.message };
    }
    return res.json();
  }

  async function loadReports() {
    appliedPeriod = chosenPeriod();
    appliedChoice = appliedPeriod ? periodSelect.value : 'all';
    const mine = ++requestNo; // a slower, older request must not overwrite a newer one

    loaded = false;
    summary = null;
    reports = [];
    currentPage = 1;
    rememberFilters();
    showPeriodSummary();
    updateClear();
    renderMetrics();
    historyNote.hidden = true;
    pagerEl.innerHTML = '';
    listEl.innerHTML = skeletonHtml;
    listEl.setAttribute('aria-busy', 'true');
    statusEl.textContent = 'Loading reports...';

    try {
      const [data, figures] = await Promise.all([
        getJson('/Reports/Data', appliedPeriod),
        // The lists still show if only the figures can't be read.
        getJson('/Reports/Summary', appliedPeriod).catch(() => null)
      ]);
      if (mine !== requestNo) return;
      reports = Array.isArray(data) ? data : [];
      summary = figures;
      loaded = true;
      render();
    } catch (error) {
      if (mine === requestNo) renderLoadError(error);
    } finally {
      if (mine === requestNo) listEl.removeAttribute('aria-busy');
    }
  }

  restoreFilters();
  loadReports();
})();
