// ==========================================================
// DTI Laguna OneLink — Super Admin Dashboard
// Division chips on the Task Ledger: show one division's cards
// (or all of them) and keep each column's count and link in step.
// Also: pagination for the Overdue Tasks and Employee Workload
// tables, so a busy office's full list doesn't dump hundreds of
// rows onto the page at once.
// ==========================================================
(function () {
    "use strict";

    var PAGE_SIZE = 10;

    // Generic row-set pager: give it the pager's DOM pieces once, then feed
    // it whichever rows are currently eligible to show (setItems) — it
    // decides which of those fit on the current page. A caller with its own
    // filter (e.g. the Workload division chips) hides ineligible rows itself
    // and only hands the paginator the rows that passed the filter, so the
    // two never fight over the same row's hidden state.
    function makePager(container, infoEl, prevBtn, nextBtn) {
        var page = 0;
        var items = [];

        function render() {
            var total = items.length;
            if (total <= PAGE_SIZE) {
                container.hidden = true;
                items.forEach(function (row) { row.hidden = false; });
                return;
            }

            var pageCount = Math.ceil(total / PAGE_SIZE);
            if (page >= pageCount) page = pageCount - 1;
            if (page < 0) page = 0;

            var start = page * PAGE_SIZE;
            var end = Math.min(start + PAGE_SIZE, total);
            items.forEach(function (row, i) { row.hidden = !(i >= start && i < end); });

            container.hidden = false;
            infoEl.textContent = "Showing " + (start + 1) + "–" + end + " of " + total;
            prevBtn.disabled = page === 0;
            nextBtn.disabled = page === pageCount - 1;
        }

        prevBtn.addEventListener("click", function () {
            if (page > 0) { page--; render(); }
        });
        nextBtn.addEventListener("click", function () {
            var pageCount = Math.ceil(items.length / PAGE_SIZE);
            if (page < pageCount - 1) { page++; render(); }
        });

        return {
            setItems: function (newItems) {
                items = newItems;
                page = 0;
                render();
            },
        };
    }

    // Task Ledger. Each column shows only the first few cards (data-limit) of
    // the chosen division; "View in Task Management" opens the full list. The
    // counts and links for every division come from the page (data-views), so
    // they cover all the work, not just the cards that were sent.
    document.addEventListener("DOMContentLoaded", function () {
        var board = document.getElementById("saBoard");
        if (!board) return;

        var limit = Number(board.dataset.limit) || 3;
        var grid = board.querySelector(".sa-board");
        var chips = Array.from(board.querySelectorAll(".sa-chip"));
        var emptyBox = document.getElementById("saBoardEmpty");
        var emptyText = document.getElementById("saBoardEmptyText");
        var showAll = document.getElementById("saBoardShowAll");
        var columns = Array.from(board.querySelectorAll(".sa-col")).map(function (col) {
            var views = {};
            try { views = JSON.parse(col.dataset.views || "{}"); } catch (e) { views = {}; }
            return { el: col, views: views, cards: Array.from(col.querySelectorAll(".kanban-card")) };
        });
        var STORAGE_KEY = "saBoardDivision";

        function apply(division) {
            var chosen = null;
            chips.forEach(function (chip) {
                var on = chip.dataset.division === division;
                chip.classList.toggle("is-active", on);
                chip.setAttribute("aria-pressed", on ? "true" : "false");
                if (on) chosen = chip;
            });

            var total = 0;
            columns.forEach(function (column) {
                var view = column.views[division] || { items: 0, tasks: 0, url: "" };
                total += view.items;

                var matched = 0;
                column.cards.forEach(function (card) {
                    var match = !division || card.dataset.division === division;
                    if (match) matched++;
                    card.hidden = !match || matched > limit;
                });

                var count = column.el.querySelector("[data-count]");
                if (count) count.textContent = String(view.items);

                var empty = column.el.querySelector(".sa-col__empty");
                if (empty) empty.hidden = view.items > 0;

                var more = column.el.querySelector(".sa-col__more");
                if (more) {
                    more.hidden = view.items <= limit;
                    more.href = view.url;
                    // The number is of tasks, which is what the list shows.
                    more.firstChild.textContent =
                        "View in Task Management (" + view.tasks + (view.tasks === 1 ? " task" : " tasks") + ") ";
                }
            });

            // Nothing at all for this choice: one message, not five empty columns.
            if (grid) grid.hidden = total === 0;
            if (emptyBox) emptyBox.hidden = total !== 0;
            if (emptyText) {
                emptyText.textContent = total !== 0 ? ""
                    : division ? "No work to show for " + (chosen ? chosen.dataset.short : division) + " right now."
                    : "No work to show yet.";
            }
            if (showAll) showAll.hidden = !(total === 0 && division);

            // Remember the choice for this tab, so live refreshes keep it.
            try { sessionStorage.setItem(STORAGE_KEY, division); } catch (e) { /* storage blocked */ }
        }

        chips.forEach(function (chip) {
            chip.addEventListener("click", function () { apply(chip.dataset.division); });
        });
        if (showAll) {
            showAll.addEventListener("click", function () {
                apply("");
                if (chips[0]) chips[0].focus(); // the button itself is now hidden
            });
        }

        var saved = "";
        try { saved = sessionStorage.getItem(STORAGE_KEY) || ""; } catch (e) { /* storage blocked */ }
        apply(saved && chips.some(function (c) { return c.dataset.division === saved; }) ? saved : "");
    });

    // Needs Attention (office-wide) table: same chip-filter pattern as
    // Employee Workload below. Every row is in the page; the first
    // data-limit rows of the chosen division show, so filtering by division
    // never hides items that simply fell outside the office-wide first rows.
    document.addEventListener("DOMContentLoaded", function () {
        var section = document.getElementById("saAttention");
        if (!section) return;
        var chips = Array.from(section.querySelectorAll(".sa-chip"));
        var rows = Array.from(section.querySelectorAll("tbody tr[data-division]"));
        if (!chips.length || !rows.length) return;

        var limit = Number(section.dataset.limit) || rows.length;
        var note = document.getElementById("saAttentionNote");

        function apply(division) {
            chips.forEach(function (chip) {
                var on = chip.dataset.division === division;
                chip.classList.toggle("is-active", on);
                chip.setAttribute("aria-pressed", on ? "true" : "false");
            });
            var matched = 0;
            rows.forEach(function (row) {
                var match = !division || row.dataset.division === division;
                if (match) matched++;
                row.hidden = !match || matched > limit;
            });
            if (note) {
                note.textContent = matched === 0 ? "Nothing needs attention in this division."
                    : matched > limit ? "Showing " + limit + " of " + matched + " work items."
                    : "Showing " + matched + (matched === 1 ? " work item." : " work items.");
            }
        }

        chips.forEach(function (chip) {
            chip.addEventListener("click", function () { apply(chip.dataset.division); });
        });
    });

    // Overdue Tasks table: no filter, just paginate the full row list.
    document.addEventListener("DOMContentLoaded", function () {
        var table = document.getElementById("saOverdueTable");
        var pagerEl = document.getElementById("saOverduePager");
        var infoEl = document.getElementById("saOverduePagerInfo");
        var prevBtn = document.getElementById("saOverduePrev");
        var nextBtn = document.getElementById("saOverdueNext");
        if (!table || !pagerEl || !infoEl || !prevBtn || !nextBtn) return;

        var rows = Array.from(table.querySelectorAll("tbody tr"));
        var pager = makePager(pagerEl, infoEl, prevBtn, nextBtn);
        pager.setItems(rows);
    });

    // Employee Workload table: same chip pattern as the board, filtering
    // table rows — now handing the surviving (division-matched) rows to the
    // pager instead of showing all of them at once.
    document.addEventListener("DOMContentLoaded", function () {
        var section = document.getElementById("saWorkload");
        if (!section) return;

        var chips = Array.from(section.querySelectorAll(".sa-chip"));
        var rows = Array.from(section.querySelectorAll("tbody tr[data-division]"));
        var emptyRow = section.querySelector(".sa-table__empty");
        if (!chips.length || !rows.length) return;

        var pagerEl = document.getElementById("saWorkloadPager");
        var infoEl = document.getElementById("saWorkloadPagerInfo");
        var prevBtn = document.getElementById("saWorkloadPrev");
        var nextBtn = document.getElementById("saWorkloadNext");
        var pager = pagerEl && infoEl && prevBtn && nextBtn
            ? makePager(pagerEl, infoEl, prevBtn, nextBtn)
            : null;

        function apply(division) {
            chips.forEach(function (chip) {
                var on = chip.dataset.division === division;
                chip.classList.toggle("is-active", on);
                chip.setAttribute("aria-pressed", on ? "true" : "false");
            });

            var matching = rows.filter(function (row) {
                return !division || row.dataset.division === division;
            });
            rows.forEach(function (row) {
                if (matching.indexOf(row) === -1) row.hidden = true;
            });
            if (emptyRow) emptyRow.hidden = matching.length > 0;

            if (pager) {
                pager.setItems(matching);
            } else {
                matching.forEach(function (row) { row.hidden = false; });
            }
        }

        chips.forEach(function (chip) {
            chip.addEventListener("click", function () { apply(chip.dataset.division); });
        });

        apply(""); // initial render: all divisions, page 1
    });

    // Collapsed-by-default sections (Employee Workload, Overdue Work Items,
    // Status Distribution):
    // toggling just flips the body's `hidden` attribute, which doesn't touch
    // the row-count-based pagers above — they already ran at DOMContentLoaded
    // regardless of whether their section happened to be visible yet.
    document.addEventListener("DOMContentLoaded", function () {
        document.querySelectorAll(".sa-collapse-toggle").forEach(function (btn) {
            var body = document.getElementById(btn.getAttribute("aria-controls"));
            if (!body) return;

            btn.addEventListener("click", function () {
                var expanded = btn.getAttribute("aria-expanded") === "true";
                btn.setAttribute("aria-expanded", expanded ? "false" : "true");
                body.hidden = expanded;
                // The button's own visible words are its accessible name.
                var text = btn.querySelector("[data-toggle-text]");
                if (text) text.textContent = expanded ? btn.dataset.show : btn.dataset.hide;
            });
        });
    });
})();
