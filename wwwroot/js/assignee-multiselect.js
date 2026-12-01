// Typeable, chip-based combo box for the Assignees field on Task Edit
// (Admin assigning employees to a Department Directive). The real
// <input type="checkbox" name="AddAssigneeIds"> elements stay in the DOM,
// visually hidden, and are what actually drives form submission and
// server-side validation exactly as before — this script only manages
// the chips, the typeahead panel, and keyboard navigation on top of them.
// Typing never creates an assignment by itself: only checking one of
// these real checkboxes (via click or Enter on a highlighted option) does.
(function () {
    'use strict';

    function initAssigneeSelect(root) {
        var combo = root.querySelector('[data-assignee-combo]');
        var input = root.querySelector('[data-assignee-input]');
        var panel = root.querySelector('[data-assignee-panel]');
        var optionsContainer = root.querySelector('[data-assignee-options]');
        var emptyMsg = root.querySelector('[data-assignee-empty]');
        var liveRegion = root.parentElement ? root.parentElement.querySelector('[data-assignee-live]') : null;
        var summary = root.parentElement ? root.parentElement.querySelector('[data-assignee-summary]') : null;
        // AddAssigneeIds (what this picker controls) is only the people being
        // newly ADDED — the task may already have other assignees, saved
        // separately, that this picker never represents or touches. The
        // summary must never imply "no one selected" means "unassigned"
        // when existingCount > 0 (see TasksController.Edit POST: the real
        // total is currentAssigneeIds.Concat(addIds), and validation only
        // fails when THAT combined total is zero).
        var existingCount = parseInt(root.getAttribute('data-existing-assignee-count') || '0', 10) || 0;

        if (!combo || !input || !panel || !optionsContainer) return;

        function options() {
            return Array.prototype.slice.call(optionsContainer.querySelectorAll('[data-assignee-option]'));
        }
        function checkboxOf(opt) {
            return opt.querySelector('input[type="checkbox"]');
        }

        var highlightedId = null; // currently-highlighted option's element id, for aria-activedescendant
        var selectionOrder = []; // option element ids, in the order they were selected — for Backspace

        function isOpen() {
            return !panel.hasAttribute('hidden');
        }

        // The panel is CSS-positioned absolute by default, but its nearest
        // "card" ancestor (.et-workspace) has overflow:hidden for its
        // rounded corners, which also clips anything inside that tries to
        // extend past the card. Fixed positioning, placed via the combo's
        // own on-screen rect, escapes that regardless of page/scroll.
        function positionPanel() {
            var rect = combo.getBoundingClientRect();
            panel.style.position = 'fixed';
            panel.style.top = (rect.bottom + 6) + 'px';
            panel.style.left = rect.left + 'px';
            panel.style.width = rect.width + 'px';
        }

        function openPanel() {
            if (isOpen()) return;
            positionPanel();
            panel.removeAttribute('hidden');
            input.setAttribute('aria-expanded', 'true');
            root.classList.add('is-open');
            document.addEventListener('click', onDocumentClick, true);
            window.addEventListener('scroll', positionPanel, true);
            window.addEventListener('resize', positionPanel);
        }

        function closePanel() {
            if (!isOpen()) return;
            panel.setAttribute('hidden', '');
            input.setAttribute('aria-expanded', 'false');
            input.removeAttribute('aria-activedescendant');
            root.classList.remove('is-open');
            highlightedId = null;
            document.removeEventListener('click', onDocumentClick, true);
            window.removeEventListener('scroll', positionPanel, true);
            window.removeEventListener('resize', positionPanel);
        }

        function onDocumentClick(evt) {
            // Clicking outside closes the dropdown WITHOUT removing any
            // existing selections — selection only ever changes via the
            // checkboxes themselves (click/Enter), never by this handler.
            if (!root.contains(evt.target)) {
                closePanel();
            }
        }

        function visibleOptions() {
            return options().filter(function (opt) { return !opt.hidden; });
        }

        function setHighlight(optOrNull) {
            options().forEach(function (opt) { opt.classList.remove('is-highlighted'); });
            if (optOrNull) {
                optOrNull.classList.add('is-highlighted');
                highlightedId = optOrNull.id;
                input.setAttribute('aria-activedescendant', optOrNull.id);
                optOrNull.scrollIntoView({ block: 'nearest' });
            } else {
                highlightedId = null;
                input.removeAttribute('aria-activedescendant');
            }
        }

        function announce(message) {
            if (liveRegion) liveRegion.textContent = message;
        }

        // An option is a candidate to show only while its checkbox is
        // unchecked (checked ones become chips instead) AND its name
        // matches whatever's currently typed.
        function filterOptions(query) {
            var q = query.trim().toLowerCase();
            var visibleCount = 0;
            var firstVisible = null;
            options().forEach(function (opt) {
                var cb = checkboxOf(opt);
                var name = opt.getAttribute('data-name') || '';
                var matches = name.indexOf(q) !== -1;
                var show = !cb.checked && matches;
                opt.hidden = !show;
                if (show) {
                    visibleCount++;
                    if (!firstVisible) firstVisible = opt;
                }
            });
            if (emptyMsg) emptyMsg.hidden = visibleCount !== 0;
            setHighlight(firstVisible);
        }

        function renderChips() {
            // Remove any chips rendered on a previous pass, then re-add one
            // per checked checkbox, in selectionOrder (falling back to DOM
            // order for anything checked before this script ever ran, e.g.
            // a redisplayed form after a validation error).
            Array.prototype.slice.call(combo.querySelectorAll('[data-assignee-chip]')).forEach(function (chip) {
                chip.remove();
            });

            var checkedOpts = options().filter(function (opt) { return checkboxOf(opt).checked; });
            // Make sure every checked option has an entry in selectionOrder
            // (covers server-rendered checked state on first load).
            checkedOpts.forEach(function (opt) {
                if (selectionOrder.indexOf(opt.id) === -1) selectionOrder.push(opt.id);
            });
            selectionOrder = selectionOrder.filter(function (id) {
                return checkedOpts.some(function (opt) { return opt.id === id; });
            });

            selectionOrder.forEach(function (id) {
                var opt = document.getElementById(id);
                if (!opt) return;
                var name = opt.getAttribute('data-display-name') || '';
                var chip = document.createElement('span');
                chip.className = 'assignee-chip';
                chip.setAttribute('data-assignee-chip', '');
                chip.setAttribute('data-for-option', id);

                var label = document.createElement('span');
                label.className = 'assignee-chip-label';
                label.textContent = name;
                chip.appendChild(label);

                var remove = document.createElement('button');
                remove.type = 'button';
                remove.className = 'assignee-chip-remove';
                remove.setAttribute('aria-label', 'Remove ' + name);
                remove.innerHTML = '<span class="material-symbols-outlined" aria-hidden="true">close</span>';
                remove.addEventListener('click', function (evt) {
                    evt.stopPropagation();
                    deselect(opt);
                    input.focus();
                });
                chip.appendChild(remove);

                combo.insertBefore(chip, input);
            });

            input.placeholder = selectionOrder.length ? 'Add another person' : 'Type a name to search';
            updateSummary();
        }

        // "Who's being assigned, how many, which divisions" at a glance —
        // without this, confirming a multi-person selection means reading
        // every chip individually (Recognition Rather Than Recall).
        function updateSummary() {
            if (!summary) return;
            var selected = selectionOrder
                .map(function (id) { return document.getElementById(id); })
                .filter(Boolean);

            if (selected.length === 0) {
                summary.textContent = existingCount > 0
                    ? 'No new people added. ' + existingCount + ' ' + (existingCount === 1 ? 'person is' : 'people are') + ' already assigned to this task.'
                    : 'No one selected yet — this task won’t be assigned until you add at least one person.';
                return;
            }

            var divisions = [];
            selected.forEach(function (opt) {
                var d = opt.getAttribute('data-division');
                if (d && divisions.indexOf(d) === -1) divisions.push(d);
            });
            var who = selected.length === 1
                ? (selected[0].getAttribute('data-display-name') || '1 person')
                : selected.length + ' people';
            var scope = divisions.length > 1
                ? ' across ' + divisions.length + ' divisions (' + divisions.join(', ') + ')'
                : (divisions.length === 1 ? ' — ' + divisions[0] : '');

            if (existingCount > 0) {
                var total = existingCount + selected.length;
                summary.textContent = who + ' being added' + scope + ' — ' + existingCount +
                    ' already assigned (' + total + ' total once saved).';
            } else {
                summary.textContent = who + ' selected' + scope + '.';
            }
        }

        function select(opt) {
            var cb = checkboxOf(opt);
            if (cb.checked) return;
            cb.checked = true;
            opt.setAttribute('aria-selected', 'true');
            if (selectionOrder.indexOf(opt.id) === -1) selectionOrder.push(opt.id);
            announce((opt.getAttribute('data-display-name') || '') + ' added as an assignee.');
            renderChips();
            input.value = '';
            filterOptions('');
        }

        function deselect(opt) {
            var cb = checkboxOf(opt);
            cb.checked = false;
            opt.setAttribute('aria-selected', 'false');
            selectionOrder = selectionOrder.filter(function (id) { return id !== opt.id; });
            announce((opt.getAttribute('data-display-name') || '') + ' removed.');
            renderChips();
            filterOptions(input.value);
        }

        input.addEventListener('focus', function () {
            openPanel();
            filterOptions(input.value);
        });

        input.addEventListener('input', function () {
            if (!isOpen()) openPanel();
            filterOptions(input.value);
        });

        input.addEventListener('keydown', function (evt) {
            var visible;
            switch (evt.key) {
                case 'ArrowDown':
                    evt.preventDefault();
                    if (!isOpen()) { openPanel(); filterOptions(input.value); return; }
                    visible = visibleOptions();
                    if (!visible.length) return;
                    var currentIndexDown = visible.findIndex(function (o) { return o.id === highlightedId; });
                    setHighlight(visible[(currentIndexDown + 1) % visible.length]);
                    break;
                case 'ArrowUp':
                    evt.preventDefault();
                    if (!isOpen()) return;
                    visible = visibleOptions();
                    if (!visible.length) return;
                    var currentIndexUp = visible.findIndex(function (o) { return o.id === highlightedId; });
                    setHighlight(visible[(currentIndexUp - 1 + visible.length) % visible.length]);
                    break;
                case 'Enter':
                    evt.preventDefault();
                    if (highlightedId) {
                        var opt = document.getElementById(highlightedId);
                        if (opt) select(opt);
                    }
                    break;
                case 'Escape':
                    if (isOpen()) {
                        evt.stopPropagation();
                        closePanel();
                    }
                    break;
                case 'Backspace':
                    if (input.value === '' && selectionOrder.length > 0) {
                        var lastOpt = document.getElementById(selectionOrder[selectionOrder.length - 1]);
                        if (lastOpt) deselect(lastOpt);
                    }
                    break;
            }
        });

        options().forEach(function (opt) {
            var cb = checkboxOf(opt);
            opt.addEventListener('click', function (evt) {
                evt.preventDefault();
                select(opt);
                input.focus();
            });
            cb.addEventListener('change', function () {
                opt.setAttribute('aria-selected', cb.checked ? 'true' : 'false');
            });
        });

        // Clicking inside the combo (but not on a chip's remove button)
        // focuses the input, same as clicking anywhere in an email
        // client's "To:" field.
        combo.addEventListener('click', function (evt) {
            if (evt.target === input) return;
            input.focus();
        });

        // Initial render — picks up pre-checked boxes from a redisplayed
        // form after a validation error.
        renderChips();
    }

    function init() {
        var roots = document.querySelectorAll('[data-assignee-select]');
        Array.prototype.forEach.call(roots, initAssigneeSelect);
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', init);
    } else {
        init();
    }
})();
