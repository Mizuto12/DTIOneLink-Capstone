// ==========================================================
// DTI Laguna OneLink — Record Details page actions
// Shared behaviour: records-common.js. After any change the page reloads,
// so every status, button and history line comes from the server.
// ==========================================================
(function () {
  'use strict';

  const UI = window.RecordsUI;
  const root = document.getElementById('record-details');
  const id = Number(root.dataset.recordId);
  const code = root.dataset.code;
  const record = JSON.parse(document.getElementById('record-data').textContent);
  const reload = changed => { if (changed) window.location.reload(); };
  const on = (elementId, run) => {
    const button = document.getElementById(elementId);
    if (!button) return;
    button.addEventListener('click', async () => {
      button.disabled = true;
      try { await run(); } finally { button.disabled = false; }
    });
  };

  const pill = document.getElementById('record-status-pill');
  pill.title = UI.STATUS_HELP[root.dataset.status] || '';

  // Only the moves allowed from this status (never a free status picker).
  const actions = document.getElementById('record-lifecycle-actions');
  if (actions) {
    (UI.NEXT_ACTIONS[root.dataset.status] || []).forEach(([action, label, title]) => {
      const button = document.createElement('button');
      button.type = 'button';
      button.className = 'btn ' + (action === 'MarkDisposed' ? 'btn-outline rp1-btn-danger' : 'btn-outline');
      button.dataset.action = action;
      button.textContent = label;
      if (title) button.title = title;
      button.addEventListener('click', async () => {
        button.disabled = true;
        try { reload(await UI.runDisposalAction(action, id, code)); } finally { button.disabled = false; }
      });
      actions.appendChild(button);
    });
  }

  on('record-approve-btn', async () => reload(await UI.approve(id, code)));
  on('record-delete-btn', async () => {
    if (await UI.deleteRecord(id, code, Number(root.dataset.attachmentCount))) {
      window.location.href = '/Records';
    }
  });

  // A short pause so the success message is seen before the reload.
  const form = UI.createRecordForm({ onSaved: () => window.setTimeout(() => window.location.reload(), 900) });
  on('record-edit-btn', () => form.edit(record));

  // ---------- Attachments ----------
  // The same size and type rules as the server (ProofFileValidator), checked
  // first for a faster answer. The server checks again, including contents.
  const input = document.getElementById('record-upload-input');
  const status = document.getElementById('record-upload-status');
  const say = (text, isError) => {
    status.textContent = text;
    status.classList.toggle('is-error', Boolean(isError));
  };

  on('record-upload-btn', () => input.click());
  if (input) {
    input.addEventListener('change', async () => {
      const file = input.files && input.files[0];
      if (!file) return;
      const extension = file.name.slice(file.name.lastIndexOf('.')).toLowerCase();
      const problem = file.size === 0 ? 'The selected file is empty.'
        : file.size > 10 * 1024 * 1024 ? 'File must be 10 MB or smaller.'
        : !['.pdf', '.docx', '.xlsx', '.jpg', '.jpeg', '.png'].includes(extension) ? 'Only PDF, DOCX, XLSX, JPG, and PNG files are allowed.'
        : null;
      if (problem) {
        say(problem, true);
        input.value = '';
        return;
      }
      say('Attaching ' + file.name + '...');
      const body = new FormData();
      body.append('recordId', String(id));
      body.append('file', file);
      body.append('__RequestVerificationToken', UI.getCsrfToken());
      try {
        const res = await fetch('/Records/UploadAttachment', { method: 'POST', body });
        if (!res.ok) throw new Error(await UI.readErrorMessage(res));
        window.location.reload();
      } catch (err) {
        say(UI.errorMessage(err), true);
      } finally {
        input.value = '';
      }
    });
  }

  document.querySelectorAll('[data-delete-file]').forEach(button => button.addEventListener('click', async () => {
    const confirmed = await UI.showNotice({
      tone: 'error', icon: 'warning', title: 'Remove this file?', file: button.dataset.fileName,
      message: 'The file is removed from this record. This cannot be undone.',
      okText: 'Remove', cancelText: 'Cancel'
    });
    if (!confirmed) return;
    try {
      await UI.postAction('/Records/DeleteAttachment?id=' + encodeURIComponent(button.dataset.deleteFile));
      window.location.reload();
    } catch (err) {
      UI.showError('Couldn’t remove the file', UI.errorMessage(err));
    }
  }));
})();
