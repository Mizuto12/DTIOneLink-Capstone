// Digital Locker (Views/Records/FileBrowser.cshtml) — personal folder
// organization over the real RecordAttachments list. Folders are private to
// the signed-in user (LockerFolders.UserId) and never change who can see or
// download a file; they only change how *you* group the files you can
// already see.

const lockerRoot = document.getElementById('locker-root');
const lockerGrid = document.getElementById('locker-grid');
const lockerEmpty = document.getElementById('locker-empty');
const lockerFolderStrip = document.getElementById('locker-folder-strip');
const lockerSearch = document.getElementById('locker-search');
const canUpload = lockerRoot && lockerRoot.dataset.canUpload === 'true';

// Source of truth for folder names/ids — NOT scraped from per-card <select>
// elements, since a user with zero files has zero cards and would then
// never see a folder they just created (a real bug caught in live
// verification). Kept in sync on every create/rename/delete below.
let folders = [];
try { folders = JSON.parse(lockerRoot?.dataset.folders || '[]'); } catch { folders = []; }

let activeFolder = ''; // '' = all files, 'unfiled' = no folder, else a folder id (string)

function getCsrfToken() {
  const form = document.getElementById('locker-af-form');
  const input = form && form.querySelector('input[name="__RequestVerificationToken"]');
  return input ? input.value : '';
}

function escapeHtml(value) {
  const div = document.createElement('div');
  div.textContent = value ?? '';
  return div.innerHTML;
}

async function postJson(url, body) {
  const res = await fetch(url, {
    method: 'POST',
    headers: { 'Content-Type': 'application/x-www-form-urlencoded', 'X-CSRF-TOKEN': getCsrfToken() },
    body: new URLSearchParams(body),
  });
  let data = null;
  try { data = await res.json(); } catch { /* no body */ }
  if (!res.ok) {
    throw new Error((data && data.message) || `Request failed (${res.status}).`);
  }
  return data;
}

function allCards() {
  return lockerGrid ? Array.from(lockerGrid.querySelectorAll('.file-card')) : [];
}

function folderCounts() {
  const counts = { all: 0, unfiled: 0 };
  allCards().forEach(card => {
    counts.all++;
    const fid = card.dataset.folderId;
    if (!fid) { counts.unfiled++; return; }
    counts[fid] = (counts[fid] || 0) + 1;
  });
  return counts;
}

const fileCount = n => `${n} file${n === 1 ? '' : 's'}`;
const icon = name => `<span class="material-symbols-outlined" aria-hidden="true">${name}</span>`;

// The top level: folders as a list with name and date modified, like a file
// manager. Inside a folder: the way back, and which folder is open.
function renderFolderStrip() {
  if (!lockerFolderStrip) return;
  const counts = folderCounts();
  if (activeFolder && activeFolder !== 'unfiled' && !folders.some(f => f.id === activeFolder)) activeFolder = '';

  if (activeFolder) {
    const open = folders.find(f => f.id === activeFolder);
    const name = open ? open.name : 'Unfiled';
    lockerFolderStrip.innerHTML = `
      <div class="locker-path">
        <button type="button" class="btn btn-outline btn-small" data-folder-key="">${icon('arrow_back')} All folders</button>
        <h4 class="locker-files-title">${open ? '<span class="material-symbols-outlined locker-folder-icon" aria-hidden="true">folder</span>' : ''}${escapeHtml(name)}
          <span>${fileCount(counts[activeFolder] || 0)}</span></h4>
      </div>`;
    return;
  }

  const sorted = folders.slice().sort((a, b) => a.name.localeCompare(b.name, undefined, { numeric: true, sensitivity: 'base' }));
  const list = sorted.length
    ? `<table class="locker-folders">
         <caption class="visually-hidden">Your folders</caption>
         <thead><tr><th scope="col">Name</th><th scope="col">Date modified</th><th scope="col"><span class="visually-hidden">Actions</span></th></tr></thead>
         <tbody>${sorted.map(f => `
           <tr data-folder-row="${f.id}">
             <td><button type="button" class="locker-folder-open" data-folder-key="${f.id}">
               <span class="material-symbols-outlined locker-folder-icon" aria-hidden="true">folder</span>
               <span class="locker-folder-name">${escapeHtml(f.name)}</span>
               <span class="locker-folder-count">${fileCount(counts[f.id] || 0)}</span></button></td>
             <td class="locker-folder-date">${escapeHtml(f.modified)}</td>
             <td class="locker-folder-actions">
               <button type="button" class="btn btn-outline btn-small" data-rename-folder="${f.id}">Rename<span class="visually-hidden"> folder ${escapeHtml(f.name)}</span></button>
               <button type="button" class="btn btn-outline btn-small" data-delete-folder="${f.id}">Delete<span class="visually-hidden"> folder ${escapeHtml(f.name)}</span></button>
             </td>
           </tr>`).join('')}
         </tbody>
       </table>`
    : '<p class="locker-no-folders">No folders yet. Use New Folder to make one.</p>';
  const dragHint = sorted.length && counts.all
    ? '<p class="locker-drag-hint">To move a file, drag it onto a folder or use its Folder menu.</p>' : '';

  // Files not in any folder can be listed on their own.
  const unfiled = folders.length && counts.unfiled
    ? `<button type="button" class="locker-link" data-folder-key="unfiled">Show only unfiled files (${counts.unfiled})</button>` : '';
  lockerFolderStrip.innerHTML = `${list}${dragHint}
    <div class="locker-path"><h4 class="locker-files-title">All files <span>${fileCount(counts.all)}</span></h4>${unfiled}</div>`;
}

function applyFilters() {
  const q = (lockerSearch?.value || '').trim().toLowerCase();
  renderFolderStrip();
  let visible = 0;
  allCards().forEach(card => {
    const matchesSearch = !q || (card.dataset.search || '').includes(q);
    const fid = card.dataset.folderId;
    const matchesFolder = !activeFolder || (activeFolder === 'unfiled' ? !fid : fid === activeFolder);
    const show = matchesSearch && matchesFolder;
    card.hidden = !show;
    if (show) visible++;
  });
  if (lockerEmpty) {
    // With no files at all the page already says so.
    lockerEmpty.hidden = visible > 0 || (!activeFolder && !allCards().length);
    lockerEmpty.textContent = q ? 'No files match your search.'
      : activeFolder === 'unfiled' ? 'Every file is in a folder.'
      : 'This folder is empty. To add a file, choose this folder in the file’s Folder menu.';
  }
}

function setActiveFolder(key) {
  const left = activeFolder;
  activeFolder = key;
  applyFilters();
  // The list was redrawn, so put keyboard focus somewhere sensible.
  const target = key ? lockerFolderStrip.querySelector('[data-folder-key=""]')
    : lockerFolderStrip.querySelector(`[data-folder-key="${left}"]`);
  target?.focus();
}

// ── Folder create / rename ──────────────────────────────────────────────

const folderDialog = document.getElementById('locker-folder-dialog');
const folderForm = document.getElementById('locker-folder-form');
const folderNameInput = document.getElementById('locker-folder-name-input');
const folderDialogTitle = document.getElementById('locker-folder-dialog-title');
let renamingFolderId = null;

function openFolderDialog(renameId, currentName) {
  renamingFolderId = renameId || null;
  folderDialogTitle.textContent = renameId ? 'Rename Folder' : 'New Folder';
  folderNameInput.value = currentName || '';
  folderDialog.showModal();
  folderNameInput.focus();
}

document.getElementById('locker-new-folder-btn')?.addEventListener('click', () => openFolderDialog(null, ''));
document.getElementById('locker-folder-cancel-btn')?.addEventListener('click', () => folderDialog.close());

folderForm?.addEventListener('submit', async e => {
  e.preventDefault();
  const name = folderNameInput.value.trim();
  if (!name) return;
  try {
    if (renamingFolderId) {
      const result = await postJson('/Records/RenameLockerFolder', { id: renamingFolderId, name });
      const f = folders.find(x => x.id === String(renamingFolderId));
      if (f) { f.name = result.name; f.modified = result.modified; }
      document.querySelectorAll(`.locker-folder-select option[value="${renamingFolderId}"], #locker-upload-folder-select option[value="${renamingFolderId}"]`)
        .forEach(opt => { opt.textContent = name; });
      window.showToast && window.showToast(`Folder renamed to "${name}".`, { tone: 'success' });
    } else {
      const result = await postJson('/Records/CreateLockerFolder', { name });
      const id = String(result.id);
      folders.push({ id, name: result.name, modified: result.modified });
      document.querySelectorAll('.locker-folder-select, #locker-upload-folder-select').forEach(sel => {
        const opt = document.createElement('option');
        opt.value = id;
        opt.textContent = result.name;
        sel.appendChild(opt);
      });
      window.showToast && window.showToast(`Folder "${result.name}" created.`, { tone: 'success' });
    }
    folderDialog.close();
    applyFilters();
  } catch (err) {
    window.showToast && window.showToast(err.message, { tone: 'error' });
  }
});

lockerFolderStrip?.addEventListener('click', async e => {
  const chipBtn = e.target.closest('[data-folder-key]');
  const renameBtn = e.target.closest('[data-rename-folder]');
  const deleteBtn = e.target.closest('[data-delete-folder]');
  if (chipBtn) { setActiveFolder(chipBtn.dataset.folderKey); return; }
  if (renameBtn) {
    const id = renameBtn.dataset.renameFolder;
    const f = folders.find(x => x.id === id);
    openFolderDialog(id, f ? f.name : '');
    return;
  }
  if (deleteBtn) {
    const id = deleteBtn.dataset.deleteFolder;
    const f = folders.find(x => x.id === id);
    const name = f ? f.name : 'this folder';
    const confirmed = await window.showNotice({
      tone: 'danger', icon: 'delete', title: 'Delete Folder',
      message: `Delete "${name}"? Files inside it become Unfiled — no files are deleted.`,
      okText: 'Delete', cancelText: 'Cancel',
    });
    if (!confirmed) return;
    try {
      await postJson('/Records/DeleteLockerFolder', { id });
      folders = folders.filter(x => x.id !== id);
      document.querySelectorAll('.locker-folder-select, #locker-upload-folder-select').forEach(sel2 => {
        sel2.querySelector(`option[value="${id}"]`)?.remove();
      });
      allCards().forEach(card => { if (card.dataset.folderId === id) card.dataset.folderId = ''; });
      if (activeFolder === id) activeFolder = '';
      window.showToast && window.showToast(`Folder "${name}" deleted.`, { tone: 'success' });
      applyFilters();
    } catch (err) {
      window.showToast && window.showToast(err.message, { tone: 'error' });
    }
  }
});

// ── Move a file to a folder ─────────────────────────────────────────────

// Used by both the Folder menu on each file and drag and drop.
async function moveFile(card, folderId) {
  const attachmentId = card.dataset.attachmentId;
  const sel = card.querySelector('.locker-folder-select');
  try {
    const moved = await postJson('/Records/MoveAttachmentToFolder', { attachmentId, folderId });
    (moved.touched || []).forEach(t => {
      const f = folders.find(x => x.id === String(t.id));
      if (f) f.modified = t.modified;
    });
    card.dataset.folderId = folderId;
    if (sel) sel.value = folderId;
    const name = folders.find(f => f.id === folderId)?.name;
    window.showToast && window.showToast(folderId ? `File moved to "${name}".` : 'File removed from its folder.', { tone: 'success' });
    applyFilters();
  } catch (err) {
    if (sel) sel.value = card.dataset.folderId; // show where the file really is
    window.showToast && window.showToast(err.message, { tone: 'error' });
  }
}

lockerGrid?.addEventListener('change', e => {
  const sel = e.target.closest('.locker-folder-select');
  if (sel) moveFile(sel.closest('.file-card'), sel.value);
});

// ── Drag a file onto a folder ───────────────────────────────────────────
// A mouse shortcut only: the Folder menu does the same by keyboard or touch.

const DRAG_TYPE = 'text/x-locker-file';
let draggedCard = null;

allCards().forEach(card => { card.draggable = true; });

const dropRow = e => draggedCard ? e.target.closest('[data-folder-row]') : null;
const clearDropTarget = () => lockerFolderStrip?.querySelectorAll('.is-drop-target')
  .forEach(row => row.classList.remove('is-drop-target'));

lockerGrid?.addEventListener('dragstart', e => {
  // Links inside a card keep their own dragging.
  if (!e.target.classList?.contains('file-card')) return;
  draggedCard = e.target;
  e.dataTransfer.setData(DRAG_TYPE, draggedCard.dataset.attachmentId);
  e.dataTransfer.effectAllowed = 'move';
  draggedCard.classList.add('is-dragging');
});

lockerGrid?.addEventListener('dragend', () => {
  draggedCard?.classList.remove('is-dragging');
  draggedCard = null;
  clearDropTarget();
});

['dragenter', 'dragover'].forEach(type => lockerFolderStrip?.addEventListener(type, e => {
  const row = dropRow(e);
  if (!row) return;
  e.preventDefault(); // allows the drop
  e.dataTransfer.dropEffect = 'move';
  if (!row.classList.contains('is-drop-target')) {
    clearDropTarget();
    row.classList.add('is-drop-target');
  }
}));

lockerFolderStrip?.addEventListener('dragleave', e => {
  const row = e.target.closest?.('[data-folder-row]');
  if (row && !row.contains(e.relatedTarget)) row.classList.remove('is-drop-target');
});

lockerFolderStrip?.addEventListener('drop', e => {
  const row = dropRow(e);
  if (!row) return;
  e.preventDefault();
  clearDropTarget();
  const card = draggedCard;
  const folderId = row.dataset.folderRow;
  card.classList.remove('is-dragging');
  draggedCard = null; // the card may be hidden before dragend arrives
  if (card.dataset.folderId === folderId) {
    window.showToast && window.showToast('The file is already in that folder.');
    return;
  }
  moveFile(card, folderId);
});

// ── Search ───────────────────────────────────────────────────────────────

lockerSearch?.addEventListener('input', applyFilters);

// ── Upload ───────────────────────────────────────────────────────────────

if (canUpload) {
  const uploadDialog = document.getElementById('locker-upload-dialog');
  const uploadForm = document.getElementById('locker-upload-form');
  const uploadRecordSelect = document.getElementById('locker-upload-record-select');
  const uploadFileInput = document.getElementById('locker-upload-file-input');
  const uploadFolderSelect = document.getElementById('locker-upload-folder-select');
  const uploadError = document.getElementById('locker-upload-error');

  document.getElementById('locker-upload-btn')?.addEventListener('click', async () => {
    uploadError.hidden = true;
    uploadFileInput.value = '';
    uploadRecordSelect.innerHTML = '<option value="">Loading…</option>';
    uploadDialog.showModal();
    try {
      const records = await (await fetch('/Records/ManageableRecords')).json();
      uploadRecordSelect.innerHTML = records.length
        ? records.map(r => `<option value="${r.recordId}">${escapeHtml(r.code)} — ${escapeHtml(r.title)}</option>`).join('')
        : '<option value="">No records available</option>';
    } catch {
      uploadRecordSelect.innerHTML = '<option value="">Could not load records</option>';
    }
  });
  document.getElementById('locker-upload-cancel-btn')?.addEventListener('click', () => uploadDialog.close());

  uploadForm?.addEventListener('submit', async e => {
    e.preventDefault();
    const recordId = uploadRecordSelect.value;
    const file = uploadFileInput.files[0];
    if (!recordId || !file) return;
    const body = new FormData();
    body.append('recordId', recordId);
    body.append('file', file);
    body.append('__RequestVerificationToken', getCsrfToken());
    try {
      const res = await fetch('/Records/UploadAttachment', { method: 'POST', headers: { 'X-CSRF-TOKEN': getCsrfToken() }, body });
      const data = await res.json().catch(() => null);
      if (!res.ok) throw new Error((data && data.message) || 'Upload failed.');
      const folderId = uploadFolderSelect.value;
      uploadDialog.close();
      // File it into the chosen folder with the same action the folder menu
      // on each file uses. The upload itself already succeeded.
      if (folderId) {
        try {
          await postJson('/Records/MoveAttachmentToFolder', { attachmentId: data.id, folderId });
        } catch (moveError) {
          await window.showNotice({
            tone: 'warning', icon: 'warning', title: 'Uploaded, but not put in the folder',
            message: `"${file.name}" was uploaded. ${moveError.message} You can choose its folder on the file.`, okText: 'OK',
          });
        }
      }
      // The new file needs a page reload to appear with all its details.
      window.location.reload();
    } catch (err) {
      uploadError.textContent = err.message;
      uploadError.hidden = false;
    }
  });
}

applyFilters();
