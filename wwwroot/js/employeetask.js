// ==========================================================================
// Laguna Governance – Task Management page behavior
// ==========================================================================
document.addEventListener('DOMContentLoaded', function () {
    initMobileSidebar();
    initNewTaskButton();
    initFilterButton();
    initViewSwitch();
    initStatusFilterFromQuery();
    initTaskSearch();
    initTaskCardNavigation();
    initDeleteCompletedTask();
    initCompletedColumnMenu();
});

/**
 * P13.2.1: switches Task Management between the List and Board (Kanban)
 * views, matching the prototype's own List/Board toggle on
 * employee-tasks.html. Both views are rendered server-side from the same
 * five status groups; this only shows/hides which one is visible — it
 * never touches task data, status, or assignment. Remembered per tab
 * (sessionStorage), same pattern as the Admin/SuperAdmin dashboard's own
 * Gantt/Kanban toggle (dashboard.js's initLedgerViewToggle).
 */
function initViewSwitch() {
    var listBtn = document.getElementById('tmBtnListView');
    var boardBtn = document.getElementById('tmBtnBoardView');
    var listView = document.getElementById('tmListView');
    var boardView = document.getElementById('tmBoardView');

    if (!listBtn || !boardBtn || !listView || !boardView) {
        return;
    }

    function showList() {
        listView.classList.remove('is-hidden');
        boardView.classList.add('is-hidden');
        listBtn.classList.add('is-active');
        listBtn.setAttribute('aria-selected', 'true');
        boardBtn.classList.remove('is-active');
        boardBtn.setAttribute('aria-selected', 'false');
    }

    function showBoard() {
        boardView.classList.remove('is-hidden');
        listView.classList.add('is-hidden');
        boardBtn.classList.add('is-active');
        boardBtn.setAttribute('aria-selected', 'true');
        listBtn.classList.remove('is-active');
        listBtn.setAttribute('aria-selected', 'false');
    }

    var VIEW_KEY = 'employee-task-view';
    function remember(view) {
        try { sessionStorage.setItem(VIEW_KEY, view); } catch (e) { /* storage blocked */ }
    }

    listBtn.addEventListener('click', function () { showList(); remember('list'); });
    boardBtn.addEventListener('click', function () { showBoard(); remember('board'); });

    var saved = null;
    try { saved = sessionStorage.getItem(VIEW_KEY); } catch (e) { /* storage blocked */ }
    if (saved === 'board') {
        showBoard();
    } else {
        showList();
    }
}

/**
 * P13.2: filters the visible .due-row items by task title as the user
 * types in #tmSearch, matching the approved prototype's search-as-you-type
 * behavior on its own task list. Hides non-matching rows and their whole
 * section when every row in it is hidden, so an empty section doesn't sit
 * there with just a heading and a count. Does not touch task data or
 * server-side filtering — purely a client-side show/hide over what the
 * server already rendered.
 *
 * A row/card already hidden by the status filter above (is-status-hidden,
 * from a dashboard KPI tile's ?status=) stays excluded from a section's
 * visible count here too, so typing a search term never "resurrects" a
 * section the status filter deliberately emptied.
 */
function initTaskSearch() {
    var input = document.getElementById('tmSearch');
    if (!input) {
        return;
    }

    var sections = document.querySelectorAll('.task-management .due-panel');
    // P13.2.1: the Board view's Kanban columns go through the same query,
    // so switching views never loses or ignores the current search text.
    var columns = document.querySelectorAll('.task-management .kanban-column');

    input.addEventListener('input', function () {
        var query = input.value.trim().toLowerCase();

        sections.forEach(function (section) {
            var rows = section.querySelectorAll('.due-row');
            var visibleCount = 0;

            rows.forEach(function (row) {
                var titleEl = row.querySelector('.due-row__title');
                var title = titleEl ? titleEl.textContent.toLowerCase() : '';
                var matches = query === '' || title.indexOf(query) !== -1;
                row.classList.toggle('is-search-hidden', !matches);
                if (matches && !row.classList.contains('is-status-hidden')) {
                    visibleCount += 1;
                }
            });

            section.style.display = visibleCount === 0 ? 'none' : '';
        });

        columns.forEach(function (column) {
            var cards = column.querySelectorAll('.kanban-card');
            var visibleCount = 0;

            cards.forEach(function (card) {
                var titleEl = card.querySelector('.kanban-card__title');
                var title = titleEl ? titleEl.textContent.toLowerCase() : '';
                var matches = query === '' || title.indexOf(query) !== -1;
                card.classList.toggle('is-search-hidden', !matches);
                if (matches && !card.classList.contains('is-status-hidden')) {
                    visibleCount += 1;
                }
            });

            column.style.display = visibleCount === 0 ? 'none' : '';
        });
    });
}

/**
 * Impeccable-critique fix (P1): the Dashboard's "Your Overview" KPI tiles
 * (To do / In progress / Completed / Overdue) previously all linked here
 * with no distinguishing query param, so every tile landed on the same
 * unfiltered page despite looking like a filtered shortcut. This reads
 * `?status=` (todo | in-progress | completed | overdue) from the URL and
 * pre-applies it to the same five status groups the List/Board views
 * already render server-side (due-panel[data-status-key] /
 * kanban-column--KEY) — no new grouping logic, no new controller action.
 * No/invalid `status` -> page behaves exactly as before (shows everything),
 * so reaching this page from the sidebar is unaffected.
 */
function initStatusFilterFromQuery() {
    var VALID_STATUSES = ['todo', 'in-progress', 'completed', 'overdue'];
    var STATUS_LABELS = {
        'todo': 'To do',
        'in-progress': 'In progress',
        'completed': 'Completed',
        'overdue': 'Overdue'
    };

    var params = new URLSearchParams(window.location.search);
    var status = params.get('status');
    if (!status || VALID_STATUSES.indexOf(status) === -1) {
        return;
    }

    // "Overdue" isn't one of the five workflow status groups — it's the
    // same cross-status signal already rendered inline on a row/card (the
    // red "Overdue" status-pill, only ever rendered on a To Do/In Progress
    // item per TaskManagement.cshtml's existing IsOverdueTask checks), so
    // filtering to it means "rows carrying that pill," not a status-group
    // match.
    function matchesFilter(item, sectionKey) {
        if (status === 'overdue') {
            return !!item.querySelector('.status-pill.overdue');
        }
        return sectionKey === status;
    }

    var totalVisible = 0;

    document.querySelectorAll('.task-management .due-panel').forEach(function (panel) {
        var sectionKey = panel.getAttribute('data-status-key');
        var visibleCount = 0;
        panel.querySelectorAll('.due-row').forEach(function (row) {
            var matches = matchesFilter(row, sectionKey);
            row.classList.toggle('is-status-hidden', !matches);
            if (matches) {
                visibleCount += 1;
            }
        });
        panel.style.display = visibleCount === 0 ? 'none' : '';
        totalVisible += visibleCount;
    });

    document.querySelectorAll('.task-management .kanban-column').forEach(function (column) {
        var keyMatch = /kanban-column--([a-z-]+)/.exec(column.className);
        var sectionKey = keyMatch ? keyMatch[1] : null;
        var visibleCount = 0;
        column.querySelectorAll('.kanban-card').forEach(function (card) {
            var matches = matchesFilter(card, sectionKey);
            card.classList.toggle('is-status-hidden', !matches);
            if (matches) {
                visibleCount += 1;
            }
        });
        column.style.display = visibleCount === 0 ? 'none' : '';
    });

    renderStatusFilterBanner(STATUS_LABELS[status] || status, totalVisible);
}

/**
 * The dismissible banner that tells the viewer a filter from the dashboard
 * is active, with a plain link back to the unfiltered page (clearing
 * `?status=` entirely — the same URL the sidebar's own "Task Management"
 * link already points to).
 */
function renderStatusFilterBanner(label, visibleCount) {
    var container = document.querySelector('.task-management');
    var anchor = document.querySelector('.task-management .tm-toolbar') || container.firstElementChild;
    if (!container || !anchor) {
        return;
    }

    var banner = document.createElement('div');
    banner.className = 'tm-filter-banner';
    banner.setAttribute('role', 'status');

    var text = document.createElement('span');
    text.textContent = visibleCount === 0
        ? 'No tasks match "' + label + '" right now.'
        : 'Showing: ' + label;
    banner.appendChild(text);

    var clearLink = document.createElement('a');
    clearLink.className = 'tm-filter-banner__clear';
    clearLink.href = window.location.pathname;
    clearLink.textContent = 'Clear filter';
    banner.appendChild(clearLink);

    anchor.parentNode.insertBefore(banner, anchor);
}

/**
 * The Completed column's "..." menu. Opens/closes on click, closes on an
 * outside click or Escape, and asks for confirmation (with the number of
 * tasks) before "Delete all completed tasks" is submitted.
 */
function initCompletedColumnMenu() {
    var btn = document.getElementById('completedMenuBtn');
    var panel = document.getElementById('completedMenu');

    if (!btn || !panel) {
        return;
    }

    function setOpen(open) {
        panel.hidden = !open;
        btn.setAttribute('aria-expanded', open ? 'true' : 'false');
        if (open) {
            var first = panel.querySelector('button');
            if (first) {
                first.focus();
            }
        }
    }

    btn.addEventListener('click', function (event) {
        event.stopPropagation();
        setOpen(panel.hidden);
    });

    document.addEventListener('click', function (event) {
        if (!panel.hidden && !panel.contains(event.target) && event.target !== btn) {
            setOpen(false);
        }
    });

    document.addEventListener('keydown', function (event) {
        if (event.key === 'Escape' && !panel.hidden) {
            setOpen(false);
            btn.focus();
        }
    });

    var form = panel.querySelector('.delete-all-form');
    if (form) {
        form.addEventListener('submit', function (event) {
            if (form.dataset.confirmed === 'true') {
                return;
            }
            event.preventDefault();

            var count = form.getAttribute('data-count') || 'all';
            var noun = count === '1' ? 'completed task' : 'completed tasks';
            window.showNotice({
                tone: 'danger',
                icon: 'delete_forever',
                title: 'Permanently delete ' + count + ' ' + noun + '?',
                message: 'This removes them for everyone, including their proof files, comments, and history. This cannot be undone.',
                okText: 'Delete',
                cancelText: 'Cancel'
            }).then(function (ok) {
                if (ok) {
                    form.dataset.confirmed = 'true';
                    form.requestSubmit ? form.requestSubmit() : form.submit();
                }
            });
        });
    }
}

/**
 * Toggles the sidebar visibility on small screens when the
 * hamburger button in the top nav is clicked.
 */
function initMobileSidebar() {
    var menuBtn = document.querySelector('.mobile-menu-btn');
    var sidebar = document.querySelector('.sidebar');

    if (!menuBtn || !sidebar) {
        return;
    }

    menuBtn.addEventListener('click', function () {
        var isOpen = sidebar.classList.toggle('is-open');
        sidebar.style.display = isOpen ? 'flex' : 'none';
    });
}

/**
 * Sends the user to the Create task page.
 */
function initNewTaskButton() {
    var newTaskBtn = document.querySelector('[data-action="new-task"]');

    if (!newTaskBtn) {
        return;
    }

    newTaskBtn.addEventListener('click', function () {
        var url = newTaskBtn.getAttribute('data-url');
        if (url) {
            window.location.href = url;
        }
    });
}

/**
 * Placeholder hook for the Filter button. Wire this up to
 * show/hide a filter panel or apply query-string filters as needed.
 */
function initFilterButton() {
    var filterBtn = document.querySelector('[data-action="filter"]');

    if (!filterBtn) {
        return;
    }

    filterBtn.addEventListener('click', function () {
        document.dispatchEvent(new CustomEvent('tasks:filter-toggle'));
    });
}

/**
 * Clicking (or pressing Enter/Space on) a due-date row opens that
 * task's detail view. A click on the delete button, or the Resubmit
 * link on a Returned row, is excluded so it doesn't also trigger
 * row navigation racing against its own destination.
 */
function initTaskCardNavigation() {
    var rows = document.querySelectorAll('.due-row[data-href], .kanban-card[data-href]');

    function isOwnAction(target) {
        return target.closest('.task-delete-form') || target.closest('.action-btn');
    }

    rows.forEach(function (row) {
        row.addEventListener('click', function (event) {
            if (isOwnAction(event.target)) {
                return;
            }
            var href = row.getAttribute('data-href');
            if (href) {
                window.location.href = href;
            }
        });

        row.addEventListener('keydown', function (event) {
            if (event.key !== 'Enter' && event.key !== ' ') {
                return;
            }
            if (isOwnAction(event.target)) {
                return;
            }
            event.preventDefault();
            var href = row.getAttribute('data-href');
            if (href) {
                window.location.href = href;
            }
        });
    });
}

/**
 * Delete button on a Completed card. Asks for confirmation (the delete is
 * permanent and removes the task for everyone), then submits the card's own
 * form to /Employee/Delete, which re-checks everything on the server.
 */
function initDeleteCompletedTask() {
    var forms = document.querySelectorAll('.task-delete-form');

    forms.forEach(function (form) {
        form.addEventListener('submit', function (event) {
            if (form.dataset.confirmed === 'true') {
                return;
            }
            event.preventDefault();

            var name = form.getAttribute('data-task-name') || 'this task';
            window.showNotice({
                tone: 'danger',
                icon: 'delete',
                title: 'Permanently delete "' + name + '"?',
                message: 'This removes the task for everyone, including its proof files, comments, and history. This cannot be undone.',
                okText: 'Delete',
                cancelText: 'Cancel'
            }).then(function (ok) {
                if (ok) {
                    form.dataset.confirmed = 'true';
                    form.requestSubmit ? form.requestSubmit() : form.submit();
                }
            });
        });
    });
}
