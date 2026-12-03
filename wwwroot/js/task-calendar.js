// ==========================================================
// DTI Laguna OneLink — reusable compact task calendar.
// Same calendar the Employee Dashboard introduced (employee-dashboard.js),
// generalized so Admin and SuperAdmin dashboards can show their own
// role-scoped version of it: a blue dot marks each day with a task due, and
// selecting a day lists the tasks due then. No expanded/full
// view here — Admin and SuperAdmin already have a full Task Management
// view elsewhere, so this stays compact-only.
//
// Markup contract, one instance per [data-task-calendar] container:
//   <section data-task-calendar data-today="yyyy-MM-dd" data-task-source="idOfJsonScript">
//     <div class="ed-cal"> ...month/year selects, nav buttons, .ed-cal__grid, Today button... </div>
//     <div class="ed-day-panel"></div>
//   </section>
//   <script type="application/json" id="idOfJsonScript">[...]</script>
// Task item shape matches #edTaskData on Views/Employee/Index.cshtml:
// { id, title, subtask, due, statusLabel, overdue, completed, priority, url }
// With data-completed-url on the container, the completed tasks are also
// listed under the day panel (data-completed-note says which are included).
// Optional, opt-in with data-cal-enhanced on the container (Employee
// Dashboard only; Admin/SuperAdmin behave as before):
//   - a count badge on days with 2+ deadlines, red when any is overdue
//   - one tab stop for the grid, plus Home/End and PageUp/PageDown
//   - changing month also moves the selected day into that month
//   - each day-panel row shows its due date and a "View details" cue
// An .ed-cal__caption element, if present, is kept on the shown month.
// The day panel lists every task due that date (not filtered to one status) —
// each row shows its own status badge so a glance at the panel tells you
// what's already done vs. still outstanding for that day.
// ==========================================================
(function () {
    "use strict";

    var MONTHS = ["January", "February", "March", "April", "May", "June",
        "July", "August", "September", "October", "November", "December"];
    var WEEKDAYS = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];

    document.addEventListener("DOMContentLoaded", function () {
        document.querySelectorAll("[data-task-calendar]").forEach(initCalendar);
    });

    function initCalendar(root) {
        var cal = root.querySelector(".ed-cal");
        var panel = root.querySelector(".ed-day-panel");
        if (!cal || !panel) return;

        var sourceEl = document.getElementById(root.dataset.taskSource || "");
        var tasks = [];
        try {
            tasks = JSON.parse((sourceEl && sourceEl.textContent) || "[]");
        } catch (e) {
            tasks = [];
        }

        var todayKey = root.dataset.today || keyOf(new Date());
        var today = parseKey(todayKey);
        var byDue = groupBy(tasks, "due");

        var viewYear = today.getFullYear();
        var viewMonth = today.getMonth();
        var selectedKey = todayKey;
        var enhanced = root.hasAttribute("data-cal-enhanced");

        var years = tasks.reduce(function (acc, t) {
            if (t.due) acc.push(+t.due.slice(0, 4));
            return acc;
        }, [today.getFullYear()]);
        var firstYear = Math.min.apply(null, years) - 1;
        var lastYear = Math.max.apply(null, years) + 2;

        setUpCalendar();
        render();
        renderCompleted();

        // The finished tasks, listed under the selected day so they are
        // visible without clicking through dates. Only pages that give a
        // data-completed-url have it.
        function renderCompleted() {
            var allUrl = root.dataset.completedUrl;
            if (!allUrl) return;
            var limit = 3;
            var done = tasks.filter(function (t) { return t.completed; })
                .sort(function (a, b) { return b.due.localeCompare(a.due); });

            var box = document.createElement("div");
            box.className = "ed-done";

            var head = document.createElement("h3");
            head.className = "ed-done__title";
            head.textContent = "Completed tasks (" + done.length + ")";
            box.appendChild(head);

            if (root.dataset.completedNote) {
                var note = document.createElement("p");
                note.className = "ed-done__note";
                note.textContent = root.dataset.completedNote;
                box.appendChild(note);
            }

            if (!done.length) {
                var empty = document.createElement("p");
                empty.className = "ed-done__empty";
                empty.textContent = "No completed tasks yet.";
                box.appendChild(empty);
            } else {
                var list = document.createElement("ul");
                list.className = "ed-done__list";
                done.slice(0, limit).forEach(function (t) { list.appendChild(doneItem(t)); });
                box.appendChild(list);
            }

            var all = document.createElement("a");
            all.className = "ed-done__all";
            all.href = allUrl;
            all.textContent = "View all completed tasks \u2192";
            box.appendChild(all);
            root.appendChild(box);
        }

        function doneItem(t) {
            var li = document.createElement("li");
            var a = document.createElement("a");
            a.className = "ed-done__item";
            a.href = t.url;

            var icon = document.createElement("span");
            icon.className = "material-symbols-outlined ed-done__icon";
            icon.setAttribute("aria-hidden", "true");
            icon.textContent = "check_circle";
            a.appendChild(icon);

            var text = document.createElement("span");
            text.className = "ed-done__text";
            var name = document.createElement("span");
            name.className = "ed-done__name";
            name.textContent = t.subtask ? t.title + " \u2014 " + t.subtask : t.title;
            text.appendChild(name);
            var d = parseKey(t.due);
            var when = document.createElement("span");
            when.className = "ed-done__due";
            when.textContent = "Due " + MONTHS[d.getMonth()] + " " + d.getDate() + ", " + d.getFullYear();
            text.appendChild(when);
            a.appendChild(text);

            li.appendChild(a);
            return li;
        }

        function setUpCalendar() {
            var monthSel = cal.querySelector(".ed-cal__month");
            var yearSel = cal.querySelector(".ed-cal__year");
            MONTHS.forEach(function (name, i) { monthSel.appendChild(new Option(name, String(i))); });
            for (var y = firstYear; y <= lastYear; y++) yearSel.appendChild(new Option(String(y), String(y)));

            cal.querySelectorAll(".ed-cal__nav").forEach(function (btn) {
                btn.addEventListener("click", function () { shiftMonth(+btn.dataset.step); });
            });
            monthSel.addEventListener("change", function () { showMonth(viewYear, +monthSel.value); });
            yearSel.addEventListener("change", function () { showMonth(+yearSel.value, viewMonth); });
            cal.querySelector(".ed-cal__today").addEventListener("click", function () {
                viewYear = today.getFullYear();
                viewMonth = today.getMonth();
                select(todayKey);
            });
        }

        function shiftMonth(delta) {
            var d = new Date(viewYear, viewMonth + delta, 1);
            if (d.getFullYear() < firstYear || d.getFullYear() > lastYear) return;
            showMonth(d.getFullYear(), d.getMonth());
        }

        function showMonth(year, month) {
            viewYear = year;
            viewMonth = month;
            if (enhanced) selectedKey = defaultKeyFor(year, month);
            render();
        }

        // Which day to select when a month is opened: today if it is in
        // that month, else the first day with a deadline, else the 1st.
        function defaultKeyFor(year, month) {
            var prefix = year + "-" + pad(month + 1) + "-";
            if (todayKey.indexOf(prefix) === 0) return todayKey;
            var dueKeys = Object.keys(byDue).filter(function (k) { return k.indexOf(prefix) === 0; }).sort();
            return dueKeys[0] || prefix + "01";
        }

        function select(key, focusAfter) {
            selectedKey = key;
            render();
            if (focusAfter) {
                var btn = cal.querySelector('[data-date="' + key + '"]');
                if (btn) btn.focus();
            }
        }

        function render() {
            renderCalendar();
            renderPanel();
        }

        function renderCalendar() {
            cal.querySelector(".ed-cal__month").value = String(viewMonth);
            cal.querySelector(".ed-cal__year").value = String(viewYear);
            var caption = cal.querySelector(".ed-cal__caption");
            var captionText = MONTHS[viewMonth] + " " + viewYear;
            if (caption && caption.textContent !== captionText) caption.textContent = captionText;
            var grid = cal.querySelector(".ed-cal__grid");
            grid.textContent = "";

            eachCell(viewYear, viewMonth, function (key, day, weekday) {
                if (!key) {
                    var blank = document.createElement("span");
                    blank.className = "ed-day is-blank";
                    blank.setAttribute("aria-hidden", "true");
                    grid.appendChild(blank);
                    return;
                }
                var due = byDue[key] || [];

                var btn = document.createElement("button");
                btn.type = "button";
                btn.className = "ed-day";
                btn.dataset.date = key;
                if (key === todayKey) btn.classList.add("is-today");
                if (key === selectedKey) btn.classList.add("is-selected");
                btn.setAttribute("aria-pressed", key === selectedKey ? "true" : "false");

                var num = document.createElement("span");
                num.className = "ed-day__num";
                num.textContent = day;
                btn.appendChild(num);

                var dot = document.createElement("span");
                dot.className = "ed-day__dot" + (due.length ? " is-due" : "");
                dot.setAttribute("aria-hidden", "true");
                var lateCount = due.filter(function (t) { return t.overdue; }).length;
                if (enhanced) {
                    if (lateCount) dot.classList.add("is-overdue");
                    if (due.length > 1) {
                        dot.classList.add("is-multi");
                        // Drawn by CSS, so the button's text stays just the day number
                        // and matches its accessible name.
                        dot.dataset.count = due.length > 9 ? "9+" : String(due.length);
                    }
                    btn.tabIndex = key === selectedKey ? 0 : -1;
                }
                btn.appendChild(dot);

                var label = WEEKDAYS[weekday] + ", " + MONTHS[viewMonth] + " " + day + ", " + viewYear;
                if (key === todayKey) label += ", today";
                if (due.length) label += ", " + due.length + (due.length === 1 ? " task" : " tasks") + " due";
                if (enhanced && lateCount) label += ", " + lateCount + " overdue";
                btn.setAttribute("aria-label", label);
                btn.title = label;

                // Re-render destroys and rebuilds every day button, so a
                // keyboard activation (Enter/Space dispatches a native click
                // on a <button>) would otherwise drop focus back to <body>.
                // Always re-focusing the newly-rendered same-date cell costs
                // nothing for a mouse click (same visual position) and keeps
                // keyboard selection usable.
                btn.addEventListener("click", function () { select(key, true); });
                btn.addEventListener("keydown", onDayKey);
                grid.appendChild(btn);
            });
        }

        function onDayKey(e) {
            var d = parseKey(e.currentTarget.dataset.date);
            var steps = { ArrowLeft: -1, ArrowRight: 1, ArrowUp: -7, ArrowDown: 7 }[e.key];
            if (enhanced && e.key === "Home") steps = -d.getDay();
            if (enhanced && e.key === "End") steps = 6 - d.getDay();
            var months = enhanced ? { PageUp: -1, PageDown: 1 }[e.key] : undefined;
            if (steps === undefined && !months) return;
            e.preventDefault();
            if (months) {
                // Same day number in the other month, clamped to its length.
                var length = new Date(d.getFullYear(), d.getMonth() + months + 1, 0).getDate();
                d = new Date(d.getFullYear(), d.getMonth() + months, Math.min(d.getDate(), length));
            } else {
                d.setDate(d.getDate() + steps);
            }
            if (d.getFullYear() < firstYear || d.getFullYear() > lastYear) return;
            viewYear = d.getFullYear();
            viewMonth = d.getMonth();
            select(keyOf(d), true);
        }

        function renderPanel() {
            var d = parseKey(selectedKey);
            panel.textContent = "";

            var title = document.createElement("p");
            title.className = "ed-day-panel__date";
            title.textContent = WEEKDAYS[d.getDay()] + ", " + MONTHS[d.getMonth()] + " " + pad(d.getDate()) + ", " + d.getFullYear() +
                (selectedKey === todayKey ? " (Today)" : "");
            panel.appendChild(title);

            var due = byDue[selectedKey] || [];
            if (!due.length) {
                var empty = document.createElement("p");
                empty.className = "ed-day-panel__empty";
                var emptyIcon = document.createElement("span");
                emptyIcon.className = "material-symbols-outlined";
                emptyIcon.setAttribute("aria-hidden", "true");
                emptyIcon.textContent = "event_busy";
                empty.appendChild(emptyIcon);
                empty.appendChild(document.createTextNode("No task deadlines on this date."));
                panel.appendChild(empty);
                return;
            }

            var list = document.createElement("ul");
            list.className = "ed-day-list";
            due.forEach(function (t) { list.appendChild(dayItem(t)); });
            panel.appendChild(list);
        }

        function dayItem(t) {
            var li = document.createElement("li");
            var a = document.createElement("a");
            a.className = "ed-day-item";
            a.href = t.url;

            var name = document.createElement("span");
            name.className = "ed-day-item__name";
            if (t.overdue) {
                var dot = document.createElement("span");
                dot.className = "ed-overdue-dot";
                dot.setAttribute("role", "img");
                dot.setAttribute("aria-label", "Overdue task");
                dot.title = "Overdue task";
                name.appendChild(dot);
            }
            name.appendChild(document.createTextNode(t.title));
            a.appendChild(name);

            if (t.subtask) {
                var sub = document.createElement("span");
                sub.className = "ed-day-item__sub";
                sub.textContent = "Subtask: " + t.subtask;
                a.appendChild(sub);
            }

            var meta = document.createElement("span");
            meta.className = "ed-day-item__meta";
            if (t.priority) {
                var prio = document.createElement("span");
                prio.textContent = t.priority + " priority";
                meta.appendChild(prio);
            }
            if (t.statusLabel) {
                var badge = document.createElement("span");
                badge.className = "ed-day-item__badge" + (t.overdue ? " is-overdue" : "");
                badge.textContent = t.statusLabel;
                meta.appendChild(badge);
            }
            if (meta.childNodes.length) a.appendChild(meta);

            if (enhanced) {
                var d = parseKey(t.due);
                var foot = document.createElement("span");
                foot.className = "ed-day-item__foot";
                var when = document.createElement("span");
                when.textContent = "Due " + MONTHS[d.getMonth()] + " " + d.getDate() + ", " + d.getFullYear();
                foot.appendChild(when);
                var open = document.createElement("span");
                open.className = "ed-day-item__open";
                open.textContent = "View details \u2192";
                foot.appendChild(open);
                a.appendChild(foot);
            }

            li.appendChild(a);
            return li;
        }
    }

    // ── Helpers ─────────────────────────────────────────────────
    function eachCell(year, month, fn) {
        var first = new Date(year, month, 1).getDay();
        var days = new Date(year, month + 1, 0).getDate();
        var cells = Math.ceil((first + days) / 7) * 7;
        for (var i = 0; i < cells; i++) {
            var day = i - first + 1;
            if (day < 1 || day > days) fn(null, null, i % 7);
            else fn(keyOf(new Date(year, month, day)), day, i % 7);
        }
    }

    function groupBy(list, field) {
        var map = {};
        list.forEach(function (t) {
            if (!t[field]) return;
            (map[t[field]] = map[t[field]] || []).push(t);
        });
        return map;
    }

    function keyOf(d) { return d.getFullYear() + "-" + pad(d.getMonth() + 1) + "-" + pad(d.getDate()); }

    function parseKey(key) {
        var p = String(key).split("-");
        return new Date(+p[0], +p[1] - 1, +p[2]);
    }

    function pad(n) { return n < 10 ? "0" + n : String(n); }
})();
