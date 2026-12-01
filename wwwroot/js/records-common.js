// ==========================================================
// DTI Laguna OneLink — shared Records behaviour
// Used by the Records workspace (records.js) and Record Details
// (record-details.js): messages, disposal actions, PD approval,
// delete, and the Add / Edit record form.
// The server decides who may do what; these only show the choices
// it allows and report its answers.
// ==========================================================
(function () {
  'use strict';

  const el = id => document.getElementById(id);

  function escapeHtml(value) {
    const div = document.createElement('div');
    div.textContent = value ?? '';
    return div.innerHTML.replace(/"/g, '&quot;');
  }

  // Sent as the header Program.cs configures (X-CSRF-TOKEN).
  function getCsrfToken() {
    const input = document.querySelector('input[name="__RequestVerificationToken"]');
    return input ? input.value : '';
  }

  // The server's JSON { message } when there is one, otherwise a plain
  // explanation by status (an expired anti-forgery token is an empty 400).
  async function readErrorMessage(res) {
    const body = await res.json().catch(() => null);
    if (body && typeof body.message === 'string' && body.message.trim()) return body.message;
    switch (res.status) {
      case 400: return 'The page is out of date. Please refresh the page and try again.';
      case 401: return 'Your session has expired. Please log in again.';
      case 403: return 'Your account is not allowed to do this.';
      case 409: return 'That Code already exists. Please use a different Code.';
      default: return 'Unable to save the record. Please contact the administrator.';
    }
  }

  async function postAction(url) {
    const res = await fetch(url, { method: 'POST', headers: { 'X-CSRF-TOKEN': getCsrfToken() } });
    if (!res.ok) throw new Error(await readErrorMessage(res));
    return res.json();
  }

  // ---------- In-page notice (replaces the browser's alert/confirm) ----------
  // Resolves true when OK is pressed. Leave cancelText out for a single button.
  function showNotice(opts) {
    const dialog = el('notice-dialog');
    if (!dialog) {
      const text = [opts.title, opts.message].filter(Boolean).join('\n\n');
      return Promise.resolve(opts.cancelText ? confirm(text) : (alert(text), true));
    }
    const setText = (id, value) => {
      const node = el(id);
      node.textContent = value || '';
      node.hidden = !value;
    };
    dialog.dataset.tone = opts.tone || 'info';
    el('notice-icon').textContent = opts.icon || 'info';
    el('notice-title').textContent = opts.title || '';
    setText('notice-file', opts.file);
    setText('notice-message', opts.message);
    setText('notice-note', opts.note);

    const steps = el('notice-steps');
    steps.innerHTML = '';
    (opts.steps || []).forEach((step, i) => {
      const li = document.createElement('li');
      const num = document.createElement('span');
      num.className = 'notice-step-num';
      num.textContent = String(i + 1);
      li.appendChild(num);
      li.appendChild(document.createTextNode(step));
      steps.appendChild(li);
    });
    steps.hidden = !(opts.steps && opts.steps.length);

    const okBtn = el('notice-ok');
    const cancelBtn = el('notice-cancel');
    okBtn.textContent = opts.okText || 'OK';
    cancelBtn.textContent = opts.cancelText || 'Cancel';
    cancelBtn.hidden = !opts.cancelText;

    return new Promise(resolve => {
      let result = false;
      const finish = value => { result = value; dialog.close(); };
      const onOk = () => finish(true);
      const onCancel = () => finish(false);
      const onBackdrop = e => { if (e.target === dialog) finish(false); };
      const onClose = () => {
        okBtn.removeEventListener('click', onOk);
        cancelBtn.removeEventListener('click', onCancel);
        dialog.removeEventListener('click', onBackdrop);
        resolve(result);
      };
      okBtn.addEventListener('click', onOk);
      cancelBtn.addEventListener('click', onCancel);
      dialog.addEventListener('click', onBackdrop);
      dialog.addEventListener('close', onClose, { once: true });
      dialog.showModal();
      okBtn.focus();
    });
  }

  function errorMessage(err) {
    return err instanceof TypeError
      ? 'Unable to reach the server. Please check your connection and try again.'
      : err.message;
  }

  function showError(title, message) {
    return showNotice({ tone: 'danger', icon: 'error', title, message, okText: 'OK' });
  }

  // ---------- Disposal lifecycle (Services/RecordDisposalWorkflow.cs) ----------
  const NAP = 'NAP = National Archives of the Philippines';

  // What each status means, shown as a tooltip on every status.
  const STATUS_HELP = {
    'Retention': 'Being kept for its required retention period.',
    'Disposal': 'Due, or nearly due, for disposal review (set automatically as the retention period nears its end, or by hand). No disposal request has been filed yet.',
    'Disposal Requested': 'A request to dispose of this record has been submitted.',
    'Awaiting NAP Authority': 'Waiting for the National Archives of the Philippines (NAP) to authorize disposal.',
    'Authorized for Disposal': 'The National Archives of the Philippines (NAP) has authorized disposal. The record has not been disposed of yet.',
    'Disposed': 'Disposed of under an authorized disposal. This cannot be undone.',
    'Archived': 'Kept for its permanent value instead of being disposed of. It can be restored to Retention.'
  };

  // The server's allowed moves from each status, in the order shown.
  const NEXT_ACTIONS = {
    'Retention': [['MarkForDisposal', 'Mark for Disposal'], ['MarkArchived', 'Archive']],
    'Disposal': [['MarkDisposalRequested', 'Mark Disposal Requested'], ['MarkArchived', 'Archive']],
    'Disposal Requested': [['MarkAwaitingNapAuthority', 'Mark Awaiting NAP Authority', NAP], ['MarkArchived', 'Archive']],
    'Awaiting NAP Authority': [['MarkAuthorizedForDisposal', 'Mark Authorized for Disposal', NAP], ['MarkArchived', 'Archive']],
    'Authorized for Disposal': [['MarkDisposed', 'Mark Disposed'], ['MarkArchived', 'Archive']],
    'Disposed': [],
    'Archived': [['RestoreToRetention', 'Restore to Retention']]
  };

  const statusSlug = status => (status || 'Retention').toLowerCase().trim().replace(/\s+/g, '-');

  function statusPillHtml(status) {
    const value = status || 'Retention';
    return `<span class="status-pill status-${escapeHtml(statusSlug(value))}" title="${escapeHtml(STATUS_HELP[value] || '')}">${escapeHtml(value)}</span>`;
  }

  // Asks for the NAP authority reference (required here, notes optional).
  // Resolves null when cancelled.
  function askAuthority(code) {
    const dialog = el('authorize-dialog');
    const form = el('authorize-form');
    const reference = el('authorize-reference');
    const error = el('authorize-error');
    form.reset();
    error.hidden = true;
    reference.removeAttribute('aria-invalid');
    el('authorize-code').textContent = code;
    return new Promise(resolve => {
      let result = null;
      const onSubmit = e => {
        e.preventDefault();
        if (!reference.value.trim()) {
          error.hidden = false;
          reference.setAttribute('aria-invalid', 'true');
          reference.focus();
          return;
        }
        result = { authorityReference: reference.value.trim(), notes: el('authorize-notes').value.trim() };
        dialog.close();
      };
      const onCancel = () => dialog.close();
      const onClose = () => {
        form.removeEventListener('submit', onSubmit);
        el('authorize-cancel').removeEventListener('click', onCancel);
        resolve(result);
      };
      form.addEventListener('submit', onSubmit);
      el('authorize-cancel').addEventListener('click', onCancel);
      dialog.addEventListener('close', onClose, { once: true });
      dialog.showModal();
      reference.focus();
    });
  }

  // Runs one disposal move. Resolves true when the record changed.
  async function runDisposalAction(action, id, code) {
    const params = new URLSearchParams({ id });
    if (action === 'MarkAuthorizedForDisposal') {
      const authority = await askAuthority(code);
      if (!authority) return false;
      params.set('authorityReference', authority.authorityReference);
      params.set('notes', authority.notes);
    }
    if (action === 'MarkDisposed') {
      const confirmed = await showNotice({
        tone: 'error', icon: 'warning', title: 'Mark this record disposed?', file: code,
        message: 'This permanently disposes of the record. Unlike every other status, there is no way back from Disposed.',
        okText: 'Mark Disposed', cancelText: 'Cancel'
      });
      if (!confirmed) return false;
    }
    try {
      await postAction(`/Records/${action}?${params.toString()}`);
      return true;
    } catch (err) {
      await showError('Couldn’t update the record', errorMessage(err));
      return false;
    }
  }

  // The Provincial Director's sign-off. Separate from NAP disposal authority.
  async function approve(id, code) {
    const confirmed = await showNotice({
      tone: 'info', icon: 'check_circle', title: 'Approve this record?', file: code,
      message: 'This signs off on the record as the Provincial Director. It is not the National Archives authority to dispose of it.',
      okText: 'Approve', cancelText: 'Cancel'
    });
    if (!confirmed) return false;
    try {
      await postAction(`/Records/Approve?id=${encodeURIComponent(id)}`);
      return true;
    } catch (err) {
      await showError('Couldn’t approve the record', errorMessage(err));
      return false;
    }
  }

  async function deleteRecord(id, code, attachmentCount) {
    const files = attachmentCount > 0
      ? ` and its ${attachmentCount} attached ${attachmentCount === 1 ? 'file' : 'files'}`
      : '';
    const confirmed = await showNotice({
      tone: 'error', icon: 'warning', title: 'Delete this record?', file: code,
      message: `This permanently removes the record${files}. This cannot be undone.`,
      okText: 'Delete', cancelText: 'Cancel'
    });
    if (!confirmed) return false;
    try {
      await postAction(`/Records/Delete?id=${encodeURIComponent(id)}`);
      return true;
    } catch (err) {
      await showError('Couldn’t delete the record', errorMessage(err));
      return false;
    }
  }

  // ---------- Add / Edit record form (Views/Records/_RecordDialogs.cshtml) ----------
  const OTHER_VALUE = '__other__';

  function createRecordForm(options) {
    const dialog = el('record-dialog');
    const form = el('new-entry-form');
    const summary = el('record-error-summary');
    const summaryList = el('record-error-list');
    const submitBtn = el('entry-form-submit-btn');
    let editingId = null;
    let busy = false;

    const otherSelects = [...form.querySelectorAll('select[data-other-input]')];
    const otherInputFor = select => el(select.dataset.otherInput);

    function syncOtherInput(select, focus) {
      const input = otherInputFor(select);
      const isOther = select.value === OTHER_VALUE;
      input.hidden = !isOther;
      if (!isOther) input.value = '';
      else if (focus) input.focus();
    }
    otherSelects.forEach(select => select.addEventListener('change', () => syncOtherInput(select, true)));

    // A stored value may be one of the choices, or typed text.
    function setChoiceField(select, value) {
      const isStandard = [...select.options].some(o => o.value === value);
      select.value = isStandard ? value : OTHER_VALUE;
      syncOtherInput(select, false);
      if (!isStandard) otherInputFor(select).value = value || '';
    }

    const chosenValue = select => (select.value === OTHER_VALUE ? otherInputFor(select).value : select.value || '').trim();

    function clearErrors() {
      summary.hidden = true;
      summaryList.innerHTML = '';
      form.querySelectorAll('[data-field]').forEach(field => {
        field.classList.remove('is-invalid');
        field.querySelector('[data-msg]').textContent = '';
        field.querySelectorAll('input, select').forEach(i => i.removeAttribute('aria-invalid'));
      });
    }

    function fieldError(name, message) {
      const field = form.querySelector(`[data-field="${name}"]`);
      field.classList.add('is-invalid');
      field.querySelector('[data-msg]').textContent = message;
      field.querySelectorAll('input:not([hidden]), select').forEach(i => i.setAttribute('aria-invalid', 'true'));
      return { name, message };
    }

    function showSummary(items) {
      summaryList.innerHTML = '';
      items.forEach(item => {
        const li = document.createElement('li');
        li.textContent = item.message;
        summaryList.appendChild(li);
      });
      summary.hidden = false;
      summary.focus();
    }

    // Checked before anything is sent; the server checks everything again.
    function validate() {
      clearErrors();
      const value = name => form.elements[name].value.trim();
      const errors = [];
      if (!value('code')) errors.push(fieldError('code', 'Enter the record code.'));
      if (!value('title')) errors.push(fieldError('title', 'Enter the title of the record.'));
      if (!chosenValue(form.elements['medium'])) errors.push(fieldError('medium', 'Choose a medium, or choose Other and type it.'));
      if (!value('location')) errors.push(fieldError('location', 'Enter where the record is kept.'));
      if (!chosenValue(form.elements['filing'])) errors.push(fieldError('filing', 'Choose a filing system, or choose Other and type it.'));
      if (!value('periodFrom')) errors.push(fieldError('periodFrom', 'Choose the start date.'));
      if (!value('periodTo')) errors.push(fieldError('periodTo', 'Choose the end date.'));
      else if (value('periodFrom') && value('periodTo') < value('periodFrom')) errors.push(fieldError('periodTo', 'The end date must be on or after the start date.'));
      if (!chosenValue(form.elements['access'])) errors.push(fieldError('access', 'Choose the access control, or choose Other and type it.'));
      if (!value('retention')) errors.push(fieldError('retention', 'Choose the retention due date.'));
      if (errors.length) showSummary(errors);
      return errors.length === 0;
    }

    function setButton(icon, text) {
      submitBtn.innerHTML = `<span class="material-symbols-outlined" aria-hidden="true">${icon}</span> ${text}`;
    }

    function open(record) {
      form.reset();
      otherSelects.forEach(select => syncOtherInput(select, false));
      clearErrors();
      editingId = record ? record.recordId : null;
      el('record-dialog-title').textContent = record ? 'Edit Record' : 'Add New Record';
      el('record-dialog-desc').textContent = record
        ? `Correcting ${record.code}. Required fields are marked *.`
        : 'Required fields are marked *.';
      setButton('save', record ? 'Save Changes' : 'Save Record');
      submitBtn.disabled = false;
      if (record) {
        ['code', 'title', 'location'].forEach(name => { form.elements[name].value = record[name] || ''; });
        // Older records can hold free-text Period Covered ("2023-2024") that
        // date pickers can't show; those dates must be chosen on edit.
        const period = /^(\d{4}-\d{2}-\d{2}) to (\d{4}-\d{2}-\d{2})$/.exec(record.periodCovered || '');
        form.elements['periodFrom'].value = period ? period[1] : '';
        form.elements['periodTo'].value = period ? period[2] : '';
        // Older records hold a duration ("5 Years") here; use its due date.
        form.elements['retention'].value = /^\d{4}-\d{2}-\d{2}$/.test(record.retentionPeriod)
          ? record.retentionPeriod
          : (record.retentionDueDate || '');
        setChoiceField(form.elements['medium'], record.medium);
        setChoiceField(form.elements['filing'], record.filingSystem);
        setChoiceField(form.elements['access'], record.accessControl);
      }
      dialog.showModal();
      form.elements['code'].focus();
    }

    // Editing clears a PD approval (RecordsController.Update): say so first.
    async function edit(record) {
      if (record.approvedByName) {
        const confirmed = await showNotice({
          tone: 'warning', icon: 'info', title: 'Editing clears the existing PD approval', file: record.code,
          message: `This record was approved by ${record.approvedByName}. The approval applies to the current details. Saving a change clears it, and the record will need to be approved again.`,
          okText: 'Continue to Edit', cancelText: 'Cancel'
        });
        if (!confirmed) return;
      }
      open(record);
    }

    form.addEventListener('submit', async e => {
      e.preventDefault();
      if (busy || !validate()) return;
      const isEditing = editingId != null;
      const payload = {
        code: form.elements['code'].value.trim(),
        title: form.elements['title'].value.trim(),
        medium: chosenValue(form.elements['medium']),
        location: form.elements['location'].value.trim(),
        periodCovered: `${form.elements['periodFrom'].value} to ${form.elements['periodTo'].value}`,
        filingSystem: chosenValue(form.elements['filing']),
        accessControl: chosenValue(form.elements['access']),
        retentionPeriod: form.elements['retention'].value.trim()
      };
      if (isEditing) payload.recordId = editingId;

      busy = true;
      submitBtn.disabled = true;
      setButton('sync', isEditing ? 'Saving...' : 'Recording...');
      try {
        const res = await fetch(isEditing ? '/Records/Update' : '/Records/Save', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': getCsrfToken() },
          body: JSON.stringify(payload)
        });
        if (!res.ok) throw new Error(await readErrorMessage(res));
        const saved = await res.json();
        dialog.close();
        if (window.showToast) window.showToast(isEditing ? 'Record updated.' : 'Record saved.', { type: 'success' });
        options.onSaved(saved, isEditing);
      } catch (err) {
        // Offline: keep a NEW record to send later (offline-sync.js replays it
        // as a normal save). Edits are never queued: they depend on what the
        // server holds now.
        if (!isEditing && err instanceof TypeError && window.DTIOffline) {
          window.DTIOffline.queueRecord(payload);
          dialog.close();
          await showNotice({ tone: 'info', icon: 'pending', title: 'Saved offline', message: 'You are offline. This record will be sent automatically when the connection returns.', okText: 'OK' });
        } else {
          // Everything typed stays in the form.
          showSummary([{ message: errorMessage(err) }]);
          setButton('save', isEditing ? 'Save Changes' : 'Save Record');
        }
      } finally {
        busy = false;
        submitBtn.disabled = false;
      }
    });

    form.addEventListener('input', e => {
      const field = e.target.closest('[data-field]');
      if (field && field.classList.contains('is-invalid')) {
        field.classList.remove('is-invalid');
        field.querySelector('[data-msg]').textContent = '';
        e.target.removeAttribute('aria-invalid');
      }
    });
    el('entry-form-cancel-btn').addEventListener('click', () => dialog.close());
    el('record-dialog-close').addEventListener('click', () => dialog.close());

    return { open: () => open(null), edit };
  }

  window.RecordsUI = {
    escapeHtml, getCsrfToken, readErrorMessage, postAction, showNotice, showError, errorMessage,
    STATUS_HELP, NEXT_ACTIONS, statusPillHtml, runDisposalAction, approve, deleteRecord, createRecordForm
  };
})();
