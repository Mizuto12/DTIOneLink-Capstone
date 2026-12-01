// ==========================================================
// DTI Laguna OneLink — Task Calendar JS (P16.2)
// Read-only: the only interaction this page offers is navigating to a
// real task's details page (never editing, dragging, or rescheduling
// anything) and switching between the Month and Agenda views.
// ==========================================================
(function () {
    "use strict";

    document.addEventListener("DOMContentLoaded", function () {

        // ── Event click/keyboard navigation (same pattern as
        //    tasks-index.js's .task-row) ─────────────────────
        document.querySelectorAll(".calendar-event[data-href], .calendar-agenda-row[data-href]").forEach(function (row) {
            row.addEventListener("click", function (event) {
                if (row.dataset.href && !event.target.closest("a, button")) {
                    window.location.href = row.dataset.href;
                }
            });

            row.addEventListener("keydown", function (event) {
                if (event.key !== "Enter" && event.key !== " ") return;
                if (!row.dataset.href || event.target.closest("a, button")) return;
                event.preventDefault();
                window.location.href = row.dataset.href;
            });
        });

        // ── Month / Agenda view toggle ───────────────────────
        var viewButtons = document.querySelectorAll(".calendar-view-btn");
        var panels = document.querySelectorAll("[data-view-panel]");

        viewButtons.forEach(function (btn) {
            btn.addEventListener("click", function () {
                var targetView = btn.dataset.view;

                viewButtons.forEach(function (b) {
                    b.classList.toggle("active", b === btn);
                    b.setAttribute("aria-selected", b === btn ? "true" : "false");
                });

                panels.forEach(function (panel) {
                    // The empty-state panel is tagged data-view-panel="month"
                    // too, so it still only shows under Month.
                    panel.hidden = panel.dataset.viewPanel !== targetView;
                });

                try {
                    sessionStorage.setItem("dti-calendar-view", targetView);
                } catch (e) {
                    // Private browsing / storage disabled — just skip remembering it.
                }
            });
        });

        // Restore the last-used view for this browser tab, if any.
        try {
            var savedView = sessionStorage.getItem("dti-calendar-view");
            if (savedView === "agenda") {
                var agendaBtn = document.querySelector('.calendar-view-btn[data-view="agenda"]');
                if (agendaBtn) agendaBtn.click();
            }
        } catch (e) {
            // Ignore — default (Month) view stands.
        }
    });
})();
