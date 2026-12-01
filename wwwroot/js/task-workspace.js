// Shared by the task pages: "Show all history entries".
(function () {
    'use strict';
    document.addEventListener('click', function (e) {
        var button = e.target.closest('[data-history-all]');
        if (!button) return;
        var list = button.previousElementSibling;
        var open = button.getAttribute('aria-expanded') !== 'true';
        list.querySelectorAll('[data-history-extra]').forEach(function (item) { item.hidden = !open; });
        button.setAttribute('aria-expanded', String(open));
        if (!button.dataset.label) button.dataset.label = button.textContent;
        button.textContent = open ? 'Show fewer entries' : button.dataset.label;
    });
})();
