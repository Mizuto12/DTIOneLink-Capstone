// Edit Task: reassigning current people, knowing about unsaved changes, and
// saving once.
(function () {
    'use strict';

    // Reassign / Undo for a current assignee. The select is disabled (so not
    // sent) unless that row is being reassigned.
    document.querySelectorAll('[data-reassign-toggle]').forEach(function (btn) {
        btn.addEventListener('click', function () {
            var row = btn.closest('[data-current-assignee]');
            var panel = row.querySelector('[data-reassign-panel]');
            var select = row.querySelector('[data-reassign-select]');
            var opening = panel.hidden;
            panel.hidden = !opening;
            select.disabled = !opening;
            if (!opening) select.value = '';
            row.classList.toggle('is-reassigning', opening);
            btn.textContent = opening ? 'Undo' : 'Reassign';
            btn.setAttribute('aria-expanded', opening ? 'true' : 'false');
            if (opening) select.focus();
            check();
        });
    });

    var form = document.getElementById('editTaskForm');
    if (!form) return;
    var note = document.getElementById('etDirtyNote');
    var save = form.querySelector('button[type="submit"]');
    var saveLabel = save.innerHTML;
    var leavingOnPurpose = false;

    function snapshot() {
        return Array.from(new FormData(form).entries())
            .filter(function (e) { return e[0] !== '__RequestVerificationToken'; })
            .map(function (e) { return e[0] + '=' + e[1]; }).sort().join('&');
    }
    // A page that came back with errors already holds changes that are not saved.
    var initial = null;
    var rejected = !!document.querySelector('.input-validation-error, .validation-summary-errors');
    var dirty = rejected;

    function check() {
        if (initial === null) return;
        dirty = rejected || snapshot() !== initial;
        note.textContent = dirty ? 'You have unsaved changes.' : 'Nothing changes until you save.';
    }
    // After the other page scripts have set up their fields.
    window.addEventListener('load', function () { initial = snapshot(); check(); });

    form.addEventListener('input', check);
    form.addEventListener('change', check);
    // The people picker and "Use this" change values from their own clicks.
    form.addEventListener('click', function () { setTimeout(check, 0); });
    form.addEventListener('keyup', check);

    form.addEventListener('submit', function (e) {
        if (e.defaultPrevented) return;
        if (form.dataset.sending === 'true') { e.preventDefault(); return; }
        form.dataset.sending = 'true';
        leavingOnPurpose = true;
        save.disabled = true;
        save.textContent = 'Saving…';
    });

    // Coming back with the browser's Back button must not leave Save stuck.
    window.addEventListener('pageshow', function (e) {
        if (!e.persisted) return;
        delete form.dataset.sending;
        leavingOnPurpose = false;
        save.disabled = false;
        save.innerHTML = saveLabel;
    });

    // Cancel is the person's own choice to discard. Any other way of leaving
    // (a link, posting a comment, closing the tab) asks first.
    form.querySelector('[data-cancel]').addEventListener('click', function () { leavingOnPurpose = true; });
    window.addEventListener('beforeunload', function (e) {
        if (!dirty || leavingOnPurpose) return;
        e.preventDefault();
        e.returnValue = '';
    });
})();
