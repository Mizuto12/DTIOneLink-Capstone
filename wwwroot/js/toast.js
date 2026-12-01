// ==========================================================================
// Shared toast notification system (P8 — new shared infrastructure).
//
// window.showToast(message, opts) shows a non-blocking, auto-dismissing
// notification. Distinct from window.showNotice() (Views/Shared/
// _NoticeDialog.cshtml / notice-dialog.js), which stays the dialog used for
// confirmations and anything requiring a decision — toasts never replace a
// confirmation dialog and are only for ambient success/error/warning/info
// feedback about something that already happened.
//
// showToast(message, { tone: 'success'|'error'|'warning'|'info', title,
//   duration, dismissible })
//   - tone defaults to 'info'.
//   - duration (ms) defaults by tone (errors/warnings linger longer than
//     success/info); pass 0 to keep the toast until the user dismisses it.
//   - dismissible defaults to true (close button shown); set false to hide
//     the close button for a toast meant to be read-only informational.
// Returns the toast's DOM element (callers may call .remove() on it, or use
// the returned dismiss() function, to close it early).
// ==========================================================================
(function () {
    var ICONS = { success: 'check_circle', error: 'error', warning: 'warning', info: 'info' };
    var DEFAULT_DURATION = { success: 4000, info: 4000, warning: 6000, error: 7000 };
    var MAX_VISIBLE = 4;

    function host() {
        var el = document.getElementById('toast-host');
        if (!el) {
            el = document.createElement('div');
            el.id = 'toast-host';
            el.setAttribute('role', 'status');
            el.setAttribute('aria-live', 'polite');
            document.body.appendChild(el);
        }
        return el;
    }

    function dismiss(node) {
        if (!node || node.dataset.leaving) return;
        node.dataset.leaving = 'true';
        var done = function () { node.remove(); };
        node.addEventListener('animationend', done, { once: true });
        setTimeout(done, 250); // fallback if reduced-motion skips the animation
    }

    function showToast(message, opts) {
        opts = opts || {};
        var tone = ['success', 'error', 'warning', 'info'].indexOf(opts.tone) !== -1 ? opts.tone : 'info';
        var dismissible = opts.dismissible !== false;
        var duration = typeof opts.duration === 'number' ? opts.duration : DEFAULT_DURATION[tone];

        var hostEl = host();
        // Avoid uncontrolled stacking: drop the oldest once at the cap.
        while (hostEl.children.length >= MAX_VISIBLE) {
            dismiss(hostEl.firstElementChild);
        }

        var node = document.createElement('div');
        node.className = 'toast';
        node.setAttribute('role', tone === 'error' ? 'alert' : 'status');
        node.dataset.tone = tone;

        var icon = document.createElement('span');
        icon.className = 'toast-icon material-symbols-outlined';
        icon.setAttribute('aria-hidden', 'true');
        icon.textContent = opts.icon || ICONS[tone];
        node.appendChild(icon);

        var body = document.createElement('div');
        body.className = 'toast-body';
        if (opts.title) {
            var titleEl = document.createElement('p');
            titleEl.className = 'toast-title';
            titleEl.textContent = opts.title;
            body.appendChild(titleEl);
        }
        var msgEl = document.createElement('p');
        msgEl.className = 'toast-message';
        msgEl.textContent = message || '';
        body.appendChild(msgEl);
        node.appendChild(body);

        if (dismissible) {
            var closeBtn = document.createElement('button');
            closeBtn.type = 'button';
            closeBtn.className = 'toast-close';
            closeBtn.setAttribute('aria-label', 'Dismiss notification');
            closeBtn.innerHTML = '<span class="material-symbols-outlined" aria-hidden="true">close</span>';
            closeBtn.addEventListener('click', function () { dismiss(node); });
            node.appendChild(closeBtn);
        }

        hostEl.appendChild(node);

        if (duration > 0) {
            setTimeout(function () { dismiss(node); }, duration);
        }

        return node;
    }

    window.showToast = showToast;
    window.dismissToast = dismiss;
})();
