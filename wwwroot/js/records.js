const UI = window.RecordsUI;
const { escapeHtml, getCsrfToken, readErrorMessage, postAction, showNotice, showError, errorMessage } = UI;

// The working table keeps its 3 per page; the full register shows 10.
const PAGE_SIZES = { working: 3, all: 10 };
const tableBody = document.getElementById('submissions-body');
const countBadge = document.getElementById('entry-count-badge');
const pageNumbers = document.getElementById('page-numbers');
const paginationStatus = document.getElementById('pagination-status');
const prevBtn = document.getElementById('prev-page-btn');
const nextBtn = document.getElementById('next-page-btn');
const filterForm = document.getElementById('records-filter');

let entries = [];
let currentPage = 1;
let filtersActive = false;

const role = tableBody.dataset.role;
const columns = tableBody.dataset.columns.split(',');
const divisionSelect = document.getElementById('filter-division');
const DIVISION_CODES = {
  'Office of the Provincial Director': 'OPD', 'Business Development Division': 'BDD',
  'Consumer Protection Division': 'CPD', 'Financial and Administrative Unit': 'FAU'
};

// "working" = Current Masterlist; "all" = every record this user may see.
const SCOPE_KEY = 'records-scope';
let scope = (() => {
  const asked = new URLSearchParams(window.location.search).get('scope');
  let saved = null;
  try { saved = sessionStorage.getItem(SCOPE_KEY); } catch (e) { /* storage blocked */ }
  const choice = asked || saved || (role === 'SuperAdmin' ? 'all' : 'working');
  return choice === 'all' ? 'all' : 'working';
})();
const pageSize = () => PAGE_SIZES[scope];

// The table starts with placeholder rows (from the page); they show again
// on every reload, so slow wifi never shows "No new records" by mistake.
const tableSkeletonHtml = tableBody.innerHTML;
let recordsLoading = false;

// "Couldn't load" message with a Try again button (styles in adminlayout.css).
function loadErrorHtml(what) {
  return `
    <div class="load-error" role="alert">
      <span class="material-symbols-outlined">error</span>
      <p>Couldn't load ${what}. Check your connection.</p>
      <button type="button" class="load-error-retry">Try again</button>
    </div>`;
}

// Entries after the Division filter (office-wide screen only).
function shownEntries() {
  const division = divisionSelect ? divisionSelect.value : '';
  return division ? entries.filter(e => (e.owningDepartment || '') === division) : entries;
}

function totalPages() {
  return Math.max(1, Math.ceil(shownEntries().length / pageSize()));
}

function accessToneClass(access) {
  switch ((access || '').trim().toLowerCase()) {
    case 'confidential': return 'access-confidential';
    case 'public record': return 'access-public';
    case 'exclusive': return 'access-exclusive';
    case 'dti only': return 'access-dti';
    default: return 'access-other';
  }
}

// Yellow and red come from the server (RetentionState); records whose
// retention no longer needs attention are shown without a colour.
function retentionHtml(data) {
  const state = data.retentionState;
  const tone = state === 'ended' ? 'rp1-due--ended' : state === 'due-soon' ? 'rp1-due--soon' : '';
  const note = state === 'ended' ? 'Retention ended' : state === 'due-soon' ? 'Ends within 6 months' : '';
  const text = escapeHtml(data.retentionPeriod);
  return `<span class="rp1-due ${tone}"><span class="rp1-due__date" title="${text}">${text}</span>` +
    (note ? `<span class="rp1-due__note">${note}</span>` : '') + '</span>';
}

function approvalHtml(data) {
  if (data.approvedByName) {
    return `<span class="approved-note">Approved by ${escapeHtml(data.approvedByName)}${data.approvedAt ? ' on ' + escapeHtml(data.approvedAt) : ''}</span>`;
  }
  return tableBody.dataset.canApprove === 'true'
    ? `<button type="button" class="btn btn-outline btn-small approve-btn" data-id="${data.recordId}">Approve<span class="visually-hidden"> ${escapeHtml(data.code)}</span></button>`
    : '<span class="rp1-muted">Not yet approved</span>';
}

function actionsHtml(data) {
  const id = data.recordId;
  const code = escapeHtml(data.code);
  const buttons = [`<a class="btn btn-outline btn-small" href="/Records/Timeline/${id}">Details<span class="visually-hidden"> of ${code}</span></a>`];
  if (data.canEdit) {
    buttons.push(`<button type="button" class="btn btn-outline btn-small edit-record-btn" data-id="${id}">Edit<span class="visually-hidden"> ${code}</span></button>`);
  }
  if (data.canDispose) {
    (UI.NEXT_ACTIONS[data.recordStatus] || []).forEach(([action, label, title]) => {
      const danger = action === 'MarkDisposed' ? ' disposal-btn--danger' : '';
      buttons.push(`<button type="button" class="btn btn-outline btn-small disposal-btn${danger}" data-id="${id}" data-action="${action}"${title ? ` title="${escapeHtml(title)}"` : ''}>${label}<span class="visually-hidden"> ${code}</span></button>`);
    });
  }
  if (data.canEdit) {
    buttons.push(`<button type="button" class="btn btn-outline btn-small delete-record-btn" data-id="${id}">Delete<span class="visually-hidden"> ${code}</span></button>`);
  }
  return `<div class="row-actions">${buttons.join('')}</div>`;
}

const CELLS = {
  code: ['Code', d => `<a class="code-link" href="/Records/Timeline/${d.recordId}">${escapeHtml(d.code)}</a>`],
  division: ['Division', d => d.owningDepartment
    ? `<span class="rp1-tag" title="${escapeHtml(d.owningDepartment)}">${escapeHtml(DIVISION_CODES[d.owningDepartment] || d.owningDepartment)}</span>`
    : '<span class="rp1-muted">None</span>'],
  title: ['Title', d => escapeHtml(d.title)],
  medium: ['Medium', d => escapeHtml(d.medium)],
  location: ['Location', d => escapeHtml(d.location)],
  period: ['Period Covered', d => escapeHtml(d.periodCovered)],
  filing: ['Filing System', d => escapeHtml(d.filingSystem)],
  attachments: ['Attachments', d => `<a href="/Records/Timeline/${d.recordId}#attachments">${d.attachmentCount}<span class="visually-hidden"> attached to ${escapeHtml(d.code)}</span></a>`],
  access: ['Access Control', d => `<span class="badge ${accessToneClass(d.accessControl)}">${escapeHtml(d.accessControl)}</span>`],
  retention: ['Retention Due', retentionHtml],
  status: ['Status', d => UI.statusPillHtml(d.recordStatus)],
  approval: ['PD Approval', approvalHtml],
  actions: ['Actions', actionsHtml]
};

function emptyMessage() {
  if (filtersActive || (divisionSelect && divisionSelect.value)) return 'No records match your search.';
  return scope === 'all' ? 'There are no records you can see yet.' : 'No new records. Use Add Record to add one.';
}

// Build the visible row(s) for the current page
function renderRows() {
  tableBody.innerHTML = '';
  const legend = document.getElementById('retention-legend');
  const list = shownEntries();

  if (list.length === 0) {
    if (legend) legend.hidden = true;
    tableBody.innerHTML = `<tr class="empty-row"><td colspan="${columns.length}" class="empty-state">${emptyMessage()}</td></tr>`;
    return;
  }

  const start = (currentPage - 1) * pageSize();
  const pageEntries = list.slice(start, start + pageSize());

  pageEntries.forEach(data => {
    const row = document.createElement('tr');
    row.className = 'pill-row';
    row.dataset.recordId = data.recordId;
    // data-label: the column name, shown on phones where rows become cards.
    row.innerHTML = columns.map(key => {
      const [label, html] = CELLS[key];
      return `<td class="rp1-cell-${key}" data-label="${label}">${html(data)}</td>`;
    }).join('');
    tableBody.appendChild(row);
  });

  const find = id => entries.find(e => String(e.recordId) === String(id));
  // Runs a change, then reloads so every number and button comes from the server.
  const afterChange = changed => { if (changed) loadRecords(); };
  const wire = (selector, run) => tableBody.querySelectorAll(selector).forEach(btn =>
    btn.addEventListener('click', async () => {
      const data = find(btn.dataset.id);
      if (!data) return;
      btn.disabled = true;
      try { await run(data, btn); } finally { btn.disabled = false; }
    }));
  wire('.approve-btn', async d => afterChange(await UI.approve(d.recordId, d.code)));
  wire('.disposal-btn', async (d, btn) => afterChange(await UI.runDisposalAction(btn.dataset.action, d.recordId, d.code)));
  wire('.delete-record-btn', async d => afterChange(await UI.deleteRecord(d.recordId, d.code, d.attachmentCount)));
  wire('.edit-record-btn', d => recordForm.edit(d));

  if (legend) {
    legend.hidden = !pageEntries.some(e => e.retentionState === 'due-soon' || e.retentionState === 'ended');
  }
}

// Build the numbered page buttons, truncating with "..." for long ranges
function renderPageNumbers() {
  pageNumbers.innerHTML = '';
  const total = totalPages();

  function makeBtn(num) {
    const btn = document.createElement('button');
    btn.type = 'button';
    btn.className = 'page-btn' + (num === currentPage ? ' active' : '');
    btn.textContent = num;
    btn.addEventListener('click', () => goToPage(num));
    pageNumbers.appendChild(btn);
  }

  function makeEllipsis() {
    const span = document.createElement('button');
    span.type = 'button';
    span.className = 'page-btn ellipsis';
    span.textContent = '...';
    span.disabled = true;
    pageNumbers.appendChild(span);
  }

  if (total <= 5) {
    for (let i = 1; i <= total; i++) makeBtn(i);
    return;
  }

  makeBtn(1);
  if (currentPage > 3) makeEllipsis();

  const rangeStart = Math.max(2, currentPage - 1);
  const rangeEnd = Math.min(total - 1, currentPage + 1);
  for (let i = rangeStart; i <= rangeEnd; i++) makeBtn(i);

  if (currentPage < total - 2) makeEllipsis();
  makeBtn(total);
}

function goToPage(num) {
  if (recordsLoading) return;
  const total = totalPages();
  currentPage = Math.min(Math.max(1, num), total);
  render();
}

function render() {
  const total = totalPages();
  if (currentPage > total) currentPage = total;

  renderRows();
  renderPageNumbers();

  paginationStatus.textContent = `Page ${currentPage} of ${total}`;
  prevBtn.disabled = currentPage === 1;
  nextBtn.disabled = currentPage === total;

  const count = shownEntries().length;
  const shownOnPage = count === 0 ? 0 : Math.min(currentPage * pageSize(), count) - (currentPage - 1) * pageSize();
  countBadge.textContent = `Showing ${shownOnPage} of ${count} ${count === 1 ? 'entry' : 'entries'}`;
  updateSaveMasterlistButton();
}

prevBtn.addEventListener('click', () => goToPage(currentPage - 1));
nextBtn.addEventListener('click', () => goToPage(currentPage + 1));

// Current toolbar values as query-string params (empty ones omitted).
// The server applies these filters and the access rules.
function currentFilterParams() {
  const params = new URLSearchParams();
  if (!filterForm) return params;
  new FormData(filterForm).forEach((value, key) => {
    const trimmed = String(value).trim();
    if (trimmed) params.append(key, trimmed);
  });
  return params;
}

// The tiles show the same numbers as the dashboard's Records Overview: they
// come from the same endpoint and do not change with the search.
async function loadMetrics() {
  try {
    const res = await fetch('/Records/Overview');
    if (!res.ok) return;
    const counts = await res.json();
    [['records-metric-total', counts.total], ['records-metric-due-soon', counts.dueSoon],
     ['records-metric-overdue', counts.overdue], ['records-metric-masterlists', counts.savedMasterlists]]
      .forEach(([id, value]) => { document.getElementById(id).textContent = String(value); });
  } catch (err) {
    console.error(err); // a failure here must never block the table itself
  }
}

function fillDivisions() {
  if (!divisionSelect) return;
  const chosen = divisionSelect.value;
  const names = [...new Set(entries.map(e => e.owningDepartment).filter(Boolean))].sort();
  divisionSelect.innerHTML = '<option value="">All Divisions</option>' +
    names.map(n => `<option value="${escapeHtml(n)}">${escapeHtml(n)}</option>`).join('');
  divisionSelect.value = names.includes(chosen) ? chosen : '';
}

// Load records from the database, applying any toolbar filters
async function loadRecords() {
  recordsLoading = true;
  tableBody.innerHTML = tableSkeletonHtml;
  tableBody.setAttribute('aria-busy', 'true');
  const legend = document.getElementById('retention-legend');
  if (legend) legend.hidden = true;
  try {
    const params = currentFilterParams();
    filtersActive = [...params.keys()].length > 0;
    if (scope === 'all') params.set('scope', 'all');
    const query = params.toString();
    const res = await fetch('/Records/GetAll' + (query ? `?${query}` : ''));
    if (!res.ok) throw new Error('Failed to load records');
    entries = await res.json();
    fillDivisions();
    // Start on page 1 so the first-logged records show first.
    currentPage = 1;
    recordsLoading = false;
    render();
    loadMetrics(); // fire-and-forget; never blocks the table's own render
  } catch (err) {
    console.error(err);
    recordsLoading = false;
    tableBody.innerHTML = `<tr class="empty-row"><td colspan="${columns.length}" class="empty-state">${loadErrorHtml('records')}</td></tr>`;
    tableBody.querySelector('.load-error-retry').addEventListener('click', loadRecords);
  } finally {
    tableBody.removeAttribute('aria-busy');
  }
}

// Add / Edit use the shared dialog (records-common.js).
const recordForm = UI.createRecordForm({
  onSaved(saved, isEditing) {
    // A new record joins the table the user is looking at; jump to it.
    loadRecords().then(() => {
      if (isEditing || !saved || !saved.recordId) return;
      const index = shownEntries().findIndex(e => e.recordId === saved.recordId);
      if (index >= 0) goToPage(Math.floor(index / pageSize()) + 1);
    });
  }
});
document.getElementById('add-record-btn').addEventListener('click', () => recordForm.open());

// Current Masterlist / All Records.
const scopeButtons = [...document.querySelectorAll('[data-scope]')];
function applyScope() {
  const all = scope === 'all';
  scopeButtons.forEach(b => {
    b.classList.toggle('is-active', b.dataset.scope === scope);
    b.setAttribute('aria-pressed', b.dataset.scope === scope ? 'true' : 'false');
  });
  document.getElementById('records-list-title').textContent = all ? 'All Records' : 'Current Masterlist';
  document.getElementById('records-list-desc').textContent = all
    ? 'Every record you can see, including records already saved in a masterlist.'
    : "Records you've logged, added since your last saved masterlist.";
  // Saving applies to the Current Masterlist only.
  document.getElementById('save-masterlist-btn').hidden = all;
}
scopeButtons.forEach(b => b.addEventListener('click', () => {
  scope = b.dataset.scope;
  try { sessionStorage.setItem(SCOPE_KEY, scope); } catch (e) { /* storage blocked */ }
  applyScope();
  loadRecords();
}));
applyScope();
if (divisionSelect) divisionSelect.addEventListener('change', () => { currentPage = 1; render(); });

// A queued record synced successfully in the background (offline-sync.js) —
// reload the list so it appears without the user having to refresh manually.
window.addEventListener('dti-offline-record-synced', () => {
  loadRecords();
});

if (filterForm) {
  filterForm.addEventListener('submit', (e) => {
    e.preventDefault();
    loadRecords();
  });
  // The reset event fires before the fields are cleared, so reload after.
  filterForm.addEventListener('reset', () => {
    setTimeout(loadRecords, 0);
  });
}

// ---------- Upload File ----------
// Attaches a file to an existing record. The list of records comes from the
// server, so only records this person may attach to are offered.
const uploadFileBtn = document.getElementById('upload-file-btn');
const uploadDialog = document.getElementById('upload-file-dialog');

if (uploadFileBtn && uploadDialog) {
  const form = document.getElementById('upload-file-form');
  const recordSelect = document.getElementById('upload-file-record');
  const fileInput = document.getElementById('upload-file-input');
  const errorText = document.getElementById('upload-file-error');
  const confirmBtn = document.getElementById('upload-file-confirm');

  const showUploadError = message => {
    errorText.textContent = message;
    errorText.hidden = !message;
  };
  const setOptions = (records, placeholder) => {
    recordSelect.innerHTML = '';
    recordSelect.appendChild(new Option(placeholder, ''));
    records.forEach(r => recordSelect.appendChild(new Option(`${r.code} \u2014 ${r.title}`, r.recordId)));
  };

  uploadFileBtn.addEventListener('click', async () => {
    form.reset();
    showUploadError('');
    setOptions([], 'Loading\u2026');
    confirmBtn.disabled = true;
    uploadDialog.showModal();
    try {
      const res = await fetch('/Records/ManageableRecords');
      if (!res.ok) throw new Error(await readErrorMessage(res));
      const records = await res.json();
      setOptions(records, records.length ? 'Choose a record' : 'No records yet');
      if (!records.length) showUploadError('Add a record first, then attach a file to it.');
      confirmBtn.disabled = records.length === 0;
    } catch (err) {
      setOptions([], 'Could not load records');
      showUploadError(errorMessage(err));
    }
  });
  document.getElementById('upload-file-cancel').addEventListener('click', () => uploadDialog.close());

  form.addEventListener('submit', async e => {
    e.preventDefault();
    const file = fileInput.files[0];
    if (!recordSelect.value || !file) return;
    const recordName = recordSelect.options[recordSelect.selectedIndex].text;
    const body = new FormData();
    body.append('recordId', recordSelect.value);
    body.append('file', file);
    showUploadError('');
    confirmBtn.disabled = true;
    confirmBtn.textContent = 'Uploading\u2026';
    try {
      const res = await fetch('/Records/UploadAttachment', {
        method: 'POST', headers: { 'X-CSRF-TOKEN': getCsrfToken() }, body
      });
      if (!res.ok) throw new Error(await readErrorMessage(res));
      uploadDialog.close();
      await loadRecords();
      await showNotice({
        tone: 'success', icon: 'check_circle', title: 'File uploaded', file: file.name,
        message: `Attached to ${recordName}. You can also find it in the Digital Locker.`
      });
    } catch (err) {
      showUploadError(errorMessage(err));
    } finally {
      confirmBtn.disabled = false;
      confirmBtn.textContent = 'Upload';
    }
  });
}

// ---------- Import Masterlist ----------
// Lets a user upload a masterlist .xlsx file (in the same layout this system
// exports) and have its rows become real records, instead of retyping each
// one by hand. Every row goes through the exact same validation as the
// single-entry form (TryInsertRecord server-side) — bulk data gets no looser
// or stricter rules than manual entry.
const importMasterlistBtn = document.getElementById('import-masterlist-btn');
const importMasterlistInput = document.getElementById('import-masterlist-input');

if (importMasterlistBtn && importMasterlistInput) {
  importMasterlistBtn.addEventListener('click', () => importMasterlistInput.click());

  importMasterlistInput.addEventListener('change', async () => {
    const file = importMasterlistInput.files[0];
    if (!file) return;

    const originalContent = importMasterlistBtn.innerHTML;
    importMasterlistBtn.innerHTML = '<span class="material-symbols-outlined animate-spin">sync</span> Importing...';
    importMasterlistBtn.disabled = true;

    const formData = new FormData();
    formData.append('file', file);

    try {
      const res = await fetch('/Records/ImportMasterlist', {
        method: 'POST',
        headers: { 'X-CSRF-TOKEN': getCsrfToken() },
        body: formData
      });

      if (!res.ok) {
        throw new Error(await readErrorMessage(res));
      }

      const result = await res.json();
      await loadRecords();

      const skippedSteps = (result.skipped || []).map(s => `Row ${s.row}: ${s.reason}`);
      await showNotice({
        tone: result.truncated || (result.skipped && result.skipped.length) ? 'warning' : 'success',
        icon: result.truncated || (result.skipped && result.skipped.length) ? 'warning' : 'check_circle',
        title: 'Import complete',
        message: (result.truncated ? `${result.message} ` : '') +
          `Imported ${result.imported.length} record${result.imported.length === 1 ? '' : 's'}.` +
          (skippedSteps.length ? ` ${skippedSteps.length} row${skippedSteps.length === 1 ? '' : 's'} were skipped:` : ''),
        steps: skippedSteps
      });
    } catch (err) {
      showError('Import not completed', errorMessage(err));
    } finally {
      importMasterlistBtn.innerHTML = originalContent;
      importMasterlistBtn.disabled = false;
      importMasterlistInput.value = '';
    }
  });
}

// ---------- Save Masterlist ----------
// Saves every record on the table (all of the user's new records, whatever
// the search shows) into one Excel masterlist, downloads it, and clears the
// table. The records stay in the system; the file is listed under Saved
// Masterlists so it can be downloaded again.
const saveMasterlistBtn = document.getElementById('save-masterlist-btn');
const masterlistDialog = document.getElementById('masterlist-dialog');
const masterlistForm = document.getElementById('masterlist-form');
const masterlistSummary = document.getElementById('masterlist-dialog-summary');
const masterlistConfirmBtn = document.getElementById('masterlist-confirm-btn');
const masterlistList = document.getElementById('masterlist-list');
const masterlistSkeletonHtml = masterlistList ? masterlistList.innerHTML : '';
const masterlistDialogTitle = document.getElementById('masterlist-dialog-title');
const saveMasterlistLabel = document.getElementById('save-masterlist-label');
const openBanner = document.getElementById('open-masterlist-banner');
const openName = document.getElementById('open-masterlist-name');
const stopAddingBtn = document.getElementById('stop-adding-btn');
let masterlistsAvailable = false;
// The saved masterlist reopened with "Add Records" ({ id, fileName }), or null.
let openMasterlist = null;

// Reloads the table (clearing any search) and the saved list.
function refreshAll() {
  if (filterForm) filterForm.reset(); // its reset handler reloads the table
  else loadRecords();
  loadMasterlists();
}

// Banner and button wording for "adding to a saved masterlist" vs a new one.
function applyOpenState() {
  const isOpen = openMasterlist !== null;
  if (openBanner) openBanner.hidden = !isOpen;
  if (openName) openName.textContent = isOpen ? openMasterlist.fileName : '';
  if (saveMasterlistLabel) saveMasterlistLabel.textContent = isOpen ? 'Update Masterlist' : 'Save Masterlist';
}

function showActionError(err) {
  showError('Something went wrong', errorMessage(err));
}

// Enabled when there is something to save. While a search is active the
// table may hide some new records, so the button stays usable and the
// server decides.
function updateSaveMasterlistButton() {
  if (!saveMasterlistBtn) return;
  saveMasterlistBtn.disabled = !masterlistsAvailable || scope === 'all' || (!filtersActive && entries.length === 0);
}

function fillSignatories(values) {
  const v = values || {};
  masterlistForm.elements['preparedByName'].value = v.preparedByName || '';
  masterlistForm.elements['preparedByPosition'].value = v.preparedByPosition || '';
  masterlistForm.elements['reviewedByName'].value = v.reviewedByName || '';
  masterlistForm.elements['reviewedByPosition'].value = v.reviewedByPosition || '';
  masterlistForm.elements['notedByName'].value = v.notedByName || '';
  masterlistForm.elements['notedByPosition'].value = v.notedByPosition || '';
}

function renderMasterlists(items) {
  masterlistList.innerHTML = '';
  if (!items.length) {
    masterlistList.innerHTML = '<li class="masterlist-empty">No saved masterlists yet.</li>';
    return;
  }
  items.forEach(item => {
    const li = document.createElement('li');
    const recordWord = item.recordCount === 1 ? 'record' : 'records';
    const addButton = item.isOpen
      ? ''
      : `<button class="btn btn-outline" type="button" data-add-records="${item.id}">
           <span class="material-symbols-outlined">edit_note</span> Add Records
         </button>`;
    li.innerHTML = `
      <div class="masterlist-info">
        <span class="xlsx-chip"><span class="material-symbols-outlined" aria-hidden="true">description</span>XLSX</span>
        <div>
          <div class="masterlist-name" data-name-text>${escapeHtml(item.fileName)}${item.isOpen ? '<span class="masterlist-open-tag">Adding records</span>' : ''}</div>
          <div class="masterlist-meta">Last saved ${escapeHtml(item.savedAt)} · ${item.recordCount} ${recordWord}</div>
        </div>
      </div>
      <div class="masterlist-actions">
        <button class="btn btn-icon" type="button" data-rename="${item.id}" aria-label="Rename ${escapeHtml(item.fileName)}" title="Rename">
          <span class="material-symbols-outlined">edit</span>
        </button>
        <button class="btn btn-icon" type="button" data-print="${item.id}" aria-label="Print ${escapeHtml(item.fileName)}" title="Print">
          <span class="material-symbols-outlined">print</span>
        </button>
        <div class="actions-divider" aria-hidden="true"></div>
        ${addButton}
        <a class="btn btn-primary" href="/Records/DownloadMasterlist?id=${encodeURIComponent(item.id)}" data-download="${item.id}">
          <span class="material-symbols-outlined">download</span> Download
        </a>
      </div>`;
    const add = li.querySelector('[data-add-records]');
    if (add) add.addEventListener('click', () => reopenMasterlist(item));
    const rename = li.querySelector('[data-rename]');
    if (rename) rename.addEventListener('click', () => openRenameMasterlist(item));
    const print = li.querySelector('[data-print]');
    if (print) print.addEventListener('click', () => printSavedMasterlist(item.id));
    const download = li.querySelector('[data-download]');
    // Chrome/Edge: let the user pick where to save instead of it silently
    // landing in Downloads. The href stays as a plain-download fallback for
    // browsers without the File System Access API (Firefox, Safari).
    if (download && supportsSaveFilePicker) {
      download.addEventListener('click', e => {
        e.preventDefault();
        downloadMasterlistWithPicker(item.id, item.fileName);
      });
    }
    masterlistList.appendChild(li);
  });
}

// ---------- Download: let the user choose where to save (Chrome/Edge) ----------
// The File System Access API cannot reveal or open a file's location in
// Explorer (no browser exposes real filesystem paths to a web page) — it can
// only let the user pick a save destination up front, which is what this does.
const supportsSaveFilePicker = typeof window.showSaveFilePicker === 'function';

async function downloadMasterlistWithPicker(id, fileName) {
  const url = `/Records/DownloadMasterlist?id=${encodeURIComponent(id)}`;
  try {
    const res = await fetch(url);
    if (!res.ok) throw new Error(await readErrorMessage(res));
    const blob = await res.blob();
    const handle = await window.showSaveFilePicker({
      suggestedName: fileName,
      types: [{
        description: 'Excel Workbook',
        accept: { 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet': ['.xlsx'] }
      }]
    });
    const writable = await handle.createWritable();
    await writable.write(blob);
    await writable.close();
  } catch (err) {
    if (err && err.name === 'AbortError') return; // user closed the picker
    window.location.href = url; // picker failed for some other reason — fall back
  }
}

// ---------- Rename Masterlist ----------
// A small dialog (same pattern as Save Masterlist) so renaming never has to
// fight for space inside the narrow Saved Masterlists row.
const renameDialog = document.getElementById('rename-masterlist-dialog');
const renameForm = document.getElementById('rename-masterlist-form');
const renameInput = document.getElementById('rename-masterlist-input');
let renamingItem = null;

function openRenameMasterlist(item) {
  if (!renameDialog) return;
  renamingItem = item;
  const baseName = item.fileName.replace(/\.xlsx$/i, '');
  renameInput.value = baseName;
  renameDialog.showModal();
  renameInput.focus();
  renameInput.select();
}

if (renameDialog && renameForm) {
  document.getElementById('rename-cancel-btn').addEventListener('click', () => renameDialog.close());

  renameForm.addEventListener('submit', async e => {
    e.preventDefault();
    if (!renamingItem) return;
    const newBaseName = renameInput.value.trim();
    if (!newBaseName) { renameInput.focus(); return; }
    const newFileName = newBaseName.toLowerCase().endsWith('.xlsx') ? newBaseName : `${newBaseName}.xlsx`;

    const confirmBtn = document.getElementById('rename-confirm-btn');
    const original = confirmBtn.innerHTML;
    confirmBtn.innerHTML = `<span class="material-symbols-outlined animate-spin">sync</span> Saving...`;
    confirmBtn.disabled = true;
    try {
      const res = await fetch(`/Records/RenameMasterlist?id=${encodeURIComponent(renamingItem.id)}`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': getCsrfToken() },
        body: JSON.stringify({ fileName: newFileName })
      });
      if (!res.ok) throw new Error(await readErrorMessage(res));
      renameDialog.close();
      loadMasterlists();
    } catch (err) {
      showError('Could not rename file', errorMessage(err));
    } finally {
      confirmBtn.innerHTML = original;
      confirmBtn.disabled = false;
    }
  });
}

// Loads the saved list and pre-fills the signature names from the last save.
async function loadMasterlists() {
  masterlistList.innerHTML = masterlistSkeletonHtml;
  masterlistList.setAttribute('aria-busy', 'true');
  try {
    const res = await fetch('/Records/Masterlists');
    if (!res.ok) throw new Error('Failed to load saved masterlists');
    const data = await res.json();
    masterlistsAvailable = data.available === true;
    openMasterlist = data.openMasterlist || null;
    applyOpenState();
    renderMasterlists(data.items || []);
    fillSignatories(data.signatories);
    if (saveMasterlistBtn && !masterlistsAvailable) {
      saveMasterlistBtn.title = 'Saving masterlists is not set up yet. Please contact the administrator.';
    }
    updateSaveMasterlistButton();
  } catch (err) {
    console.error(err);
    masterlistList.innerHTML = `<li class="masterlist-empty">${loadErrorHtml('saved masterlists')}</li>`;
    masterlistList.querySelector('.load-error-retry').addEventListener('click', loadMasterlists);
  } finally {
    masterlistList.removeAttribute('aria-busy');
  }
}

// "Add Records": puts a saved masterlist's records back on the table so new
// ones can be added; Update Masterlist then saves one updated file.
async function reopenMasterlist(item) {
  const newCount = openMasterlist ? 0 : entries.length;
  const ok = await showNotice({
    tone: 'info',
    icon: 'folder_open',
    title: 'Add records to this masterlist?',
    file: item.fileName,
    steps: [
      'Its saved records will appear on the table.',
      'Add your new records using the form.',
      'Click Update Masterlist to save the updated file.'
    ],
    note: (newCount > 0 || filtersActive)
      ? 'The new records already on your table will be added to this masterlist too.'
      : '',
    okText: 'Add Records',
    cancelText: 'Cancel'
  });
  if (!ok) return;
  try {
    await postAction(`/Records/ReopenMasterlist?id=${encodeURIComponent(item.id)}`);
    try { sessionStorage.setItem(SCOPE_KEY, 'working'); } catch (e) { /* storage blocked */ }
    window.location.href = '/Records?scope=working';
  } catch (err) {
    showActionError(err);
  }
}

if (stopAddingBtn) {
  stopAddingBtn.addEventListener('click', async () => {
    try {
      await postAction('/Records/CloseMasterlist');
      refreshAll();
    } catch (err) {
      showActionError(err);
    }
  });
}

if (saveMasterlistBtn && masterlistDialog) {
  saveMasterlistBtn.addEventListener('click', () => {
    const n = entries.length;
    if (openMasterlist) {
      masterlistDialogTitle.textContent = 'Update Masterlist';
      masterlistSummary.textContent = `This saves "${openMasterlist.fileName}" again with your new records added, and clears the table. The old file is replaced by the updated one.`;
      masterlistConfirmBtn.lastChild.textContent = ' Update and Download';
    } else {
      masterlistDialogTitle.textContent = 'Save Masterlist';
      masterlistSummary.textContent = filtersActive
        ? 'This saves ALL your new records (not only the ones your search shows) into an Excel file and clears the table. The records stay saved in the system.'
        : `This saves the ${n} ${n === 1 ? 'record' : 'records'} on the table into an Excel file and clears the table. The records stay saved in the system.`;
      masterlistConfirmBtn.lastChild.textContent = ' Save and Download';
    }
    masterlistDialog.showModal();
  });

  document.getElementById('masterlist-cancel-btn').addEventListener('click', () => masterlistDialog.close());

  masterlistForm.addEventListener('submit', async (e) => {
    e.preventDefault();

    const original = masterlistConfirmBtn.innerHTML;
    masterlistConfirmBtn.innerHTML = `<span class="material-symbols-outlined animate-spin">sync</span> Saving...`;
    masterlistConfirmBtn.disabled = true;

    const payload = {};
    new FormData(masterlistForm).forEach((value, key) => { payload[key] = String(value).trim(); });

    try {
      const res = await fetch('/Records/SaveMasterlist', {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json',
          'X-CSRF-TOKEN': getCsrfToken()
        },
        body: JSON.stringify(payload)
      });
      if (!res.ok) {
        throw new Error(await readErrorMessage(res));
      }
      const saved = await res.json();

      masterlistDialog.close();
      // Start the download, then show the cleared table and the new file.
      window.location.href = `/Records/DownloadMasterlist?id=${encodeURIComponent(saved.masterlistId)}`;
      refreshAll();
    } catch (err) {
      showError('Masterlist not saved', errorMessage(err));
    } finally {
      masterlistConfirmBtn.innerHTML = original;
      masterlistConfirmBtn.disabled = false;
    }
  });
}

// A Saved Masterlists row's print icon: loads a server-built PDF of that
// file (Services/RecordMasterlistPdf.cs mirrors the Excel layout exactly)
// into a hidden iframe and triggers the browser's print dialog directly,
// instead of opening a new tab the user has to print from themselves.
function printSavedMasterlist(id) {
  const url = `/Records/PrintMasterlist?id=${encodeURIComponent(id)}`;
  const iframe = document.createElement('iframe');
  iframe.style.position = 'fixed';
  iframe.style.right = '0';
  iframe.style.bottom = '0';
  iframe.style.width = '0';
  iframe.style.height = '0';
  iframe.style.border = '0';
  iframe.src = url;
  iframe.onload = () => {
    try {
      iframe.contentWindow.focus();
      iframe.contentWindow.print();
    } catch {
      window.open(url, '_blank'); // fallback if the browser blocks printing from the iframe
    }
  };
  document.body.appendChild(iframe);
  // No reliable cross-browser "print dialog closed" event for a PDF inside
  // an iframe, so just clean it up well after the dialog would be done.
  window.setTimeout(() => iframe.remove(), 60000);
}

loadMasterlists();
loadRecords();