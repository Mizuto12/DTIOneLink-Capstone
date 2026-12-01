/* ==========================================================================
   AdminDashboard — Script
   Interactions for the content rendered inside <main class="main-content">.
   Topbar/sidebar behavior (profile dropdown, notif bell) stays in
   adminlayout.js — not duplicated here.
   ========================================================================== */

document.addEventListener("DOMContentLoaded", () => {
  initLedgerViewToggle();
  initGanttPaging();
  initGanttBarLabelFit();
  initTodoAdd();
  initTodoSummaryToggle();
  initTaskNavigation();

  // TODO: fetch and render announcements into the announcements widget
});

/**
 * Hides a Gantt bar's inline label when it doesn't actually fit, instead of
 * letting CSS text-overflow:ellipsis silently truncate it to something like
 * "Ove…" — a confusing fragment, not a status. The Razor-side width% gate
 * (_DashboardContent.cshtml) already skips rendering the label for bars so
 * narrow no text could ever fit; this is the safety net for the border case
 * that gate can't predict — a bar that passes the percentage check but,
 * once actually laid out, still doesn't have enough real pixels for its own
 * specific text (longer status words, a 3-digit progress value, a narrower
 * viewport). Measuring the real scrollWidth vs. clientWidth catches that
 * regardless of why it happened, instead of guessing a bigger percentage
 * that would just move the same problem to a different task. The full text
 * is never lost either way: it's always in the bar's title tooltip and the
 * row's aria-label.
 */
function initGanttBarLabelFit() {
  const labels = document.querySelectorAll("#ganttView .gantt-bar__label");
  if (!labels.length) return;

  function fit() {
    labels.forEach((label) => {
      label.classList.remove("is-overflow-hidden");
      if (label.scrollWidth > label.clientWidth + 1) {
        label.classList.add("is-overflow-hidden");
      }
    });
  }

  fit();
  // The Gantt pager swaps which rows are visible (display toggled), and a
  // narrower bar can become wide enough to fit — or vice versa — depending
  // on which rows share the page, so re-check after paging and on resize.
  document.getElementById("ganttPager")?.addEventListener("click", () => requestAnimationFrame(fit));
  window.addEventListener("resize", () => requestAnimationFrame(fit));
  // P13.3.1: when the page lands on Board (Kanban) first — e.g. Task
  // Management's List/Board/Timeline switcher linking here with
  // ?view=kanban — #ganttView starts display:none, so this initial fit()
  // measures every label's clientWidth/scrollWidth as 0 and never flags an
  // overflow. Switching to Timeline afterward via initLedgerViewToggle's
  // button only toggled visibility; it never re-ran this measurement, so a
  // borderline-width bar (passed the Razor widthPctValue>=7 gate but whose
  // real text still doesn't fit) could keep an un-clipped, unmeasured label
  // indefinitely. Re-running fit() once the Gantt view actually becomes
  // visible closes that gap without guessing a percentage.
  document.getElementById("btnGanttView")?.addEventListener("click", () => requestAnimationFrame(fit));
}

/**
 * Shows the Gantt rows 4 at a time, with Previous / Next buttons.
 * The pager stays hidden when everything fits on one page.
 */
function initGanttPaging() {
  const PAGE_SIZE = 4;
  const rows = Array.from(document.querySelectorAll("#ganttView .gantt-row"));
  const pager = document.getElementById("ganttPager");
  const info = document.getElementById("ganttPagerInfo");
  const prevBtn = document.getElementById("ganttPrev");
  const nextBtn = document.getElementById("ganttNext");
  if (!pager || !info || !prevBtn || !nextBtn || rows.length <= PAGE_SIZE) return;

  const pageCount = Math.ceil(rows.length / PAGE_SIZE);
  let page = 0;

  function show() {
    const start = page * PAGE_SIZE;
    const end = Math.min(start + PAGE_SIZE, rows.length);
    rows.forEach((row, i) => { row.hidden = i < start || i >= end; });
    info.textContent = `Showing ${start + 1}–${end} of ${rows.length} tasks`;
    prevBtn.disabled = page === 0;
    nextBtn.disabled = page === pageCount - 1;
  }

  prevBtn.addEventListener("click", () => { if (page > 0) { page--; show(); } });
  nextBtn.addEventListener("click", () => { if (page < pageCount - 1) { page++; show(); } });

  pager.hidden = false;
  show();
}

/**
 * Switches the Global Task Ledger between the Gantt view and the Kanban
 * view. Mirrors the markup rendered by _DashboardContent.cshtml:
 *   #btnGanttView / #btnKanbanView  — the pill toggle buttons
 *   #ganttView    / #kanbanView     — the two view containers
 */
function initLedgerViewToggle() {
  const ganttBtn = document.getElementById("btnGanttView");
  const kanbanBtn = document.getElementById("btnKanbanView");
  const ganttView = document.getElementById("ganttView");
  const kanbanView = document.getElementById("kanbanView");

  if (!ganttBtn || !kanbanBtn || !ganttView || !kanbanView) return;

  function showGantt() {
    ganttView.classList.remove("is-hidden");
    kanbanView.classList.add("is-hidden");
    ganttBtn.classList.add("is-active");
    ganttBtn.setAttribute("aria-selected", "true");
    kanbanBtn.classList.remove("is-active");
    kanbanBtn.setAttribute("aria-selected", "false");
  }

  function showKanban() {
    kanbanView.classList.remove("is-hidden");
    ganttView.classList.add("is-hidden");
    kanbanBtn.classList.add("is-active");
    kanbanBtn.setAttribute("aria-selected", "true");
    ganttBtn.classList.remove("is-active");
    ganttBtn.setAttribute("aria-selected", "false");
  }

  // Remembered for this tab, so a live refresh keeps the chosen view.
  const VIEW_KEY = "dashboard-ledger-view";
  function remember(view) {
    try { sessionStorage.setItem(VIEW_KEY, view); } catch (e) { /* storage blocked */ }
  }

  ganttBtn.addEventListener("click", () => { showGantt(); remember("gantt"); });
  kanbanBtn.addEventListener("click", () => { showKanban(); remember("kanban"); });

  // Task Management's List view links here with ?view=kanban|gantt so its
  // own three-way List/Board/Timeline switcher actually lands on the
  // matching tab here, instead of always landing on whichever view was
  // last remembered for this tab (or the gantt default). Takes priority
  // over the remembered choice since it reflects what the person just
  // clicked; falls back to the remembered choice when there's no query
  // param (e.g. navigating here from the sidebar instead of the switcher).
  const requestedView = new URLSearchParams(window.location.search).get("view");
  let saved = null;
  try { saved = sessionStorage.getItem(VIEW_KEY); } catch (e) { /* storage blocked */ }
  const effectiveView = requestedView === "kanban" || requestedView === "gantt" ? requestedView : saved;
  if (effectiveView === "kanban") {
    showKanban();
    remember("kanban");
  } else if (effectiveView === "gantt") {
    showGantt();
    remember("gantt");
  }
}

/**
 * Placeholder hook for adding a to-do item.
 */
function initTodoAdd() {
  const addBtn = document.querySelector(".widget__add-btn");
  if (!addBtn) return;

  addBtn.addEventListener("click", () => {
    // TODO: open "add to-do" input / modal and append to `.todo-list`
    console.log("Add to-do clicked.");
  });
}

/**
 * Toggles the collapsible "N tasks due" summary in the To-do widget.
 */
function initTodoSummaryToggle() {
  const toggle = document.getElementById("todoSummaryToggle");
  const chevronBtn = document.getElementById("todoSummaryChevron");
  const list = document.getElementById("todoList");

  if (!list || (!toggle && !chevronBtn)) return;

  function toggleList() {
    const isOpen = list.style.display !== "none";
    list.style.display = isOpen ? "none" : "block";
    if (chevronBtn) chevronBtn.classList.toggle("open", !isOpen);
  }

  if (toggle) toggle.addEventListener("click", toggleList);
  if (chevronBtn) chevronBtn.addEventListener("click", toggleList);
}

/**
 * Clicking (or pressing Enter/Space on) a Gantt row or Kanban card opens
 * that task's detail view. (cursor: pointer is set in admindashboard.css.)
 */
function initTaskNavigation() {
  const clickableRows = document.querySelectorAll(
    ".gantt-row[data-href], .kanban-card[data-href], .attention-row[data-href]"
  );

  clickableRows.forEach((el) => {
    el.addEventListener("click", () => {
      const href = el.getAttribute("data-href");
      if (href) window.location.href = href;
    });

    el.addEventListener("keydown", (event) => {
      if (event.key !== "Enter" && event.key !== " ") return;
      event.preventDefault();
      const href = el.getAttribute("data-href");
      if (href) window.location.href = href;
    });
  });
}