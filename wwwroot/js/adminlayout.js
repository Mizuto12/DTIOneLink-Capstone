// ==========================================================
// DTI Laguna OneLink — Admin Shell JS
// (shared by AdminLayout.cshtml, SuperAdminLayout.cshtml, EmployeeLayout.cshtml)
// ==========================================================
(function () {
    "use strict";

    document.addEventListener("DOMContentLoaded", function () {

        // ── Table row click ripple ─────────────────────────
        document.querySelectorAll(".table-row-track").forEach(function (row) {
            row.addEventListener("click", function () {
                row.style.opacity = "0.5";
                setTimeout(function () {
                    row.style.opacity = "";
                }, 200);
            });
        });

        // ── Stat counter animation ─────────────────────────
        document.querySelectorAll(".stat-counter").forEach(function (el) {
            var start    = parseInt(el.dataset.start || "0", 10);
            var end      = parseInt(el.dataset.end   || "0", 10);
            var duration = 2000;
            var steps    = end - start;
            if (steps <= 0) { el.textContent = end.toLocaleString(); return; }
            var stepTime = Math.floor(duration / steps);

            var timer = setInterval(function () {
                start += 1;
                el.textContent = start.toLocaleString();
                if (start >= end) clearInterval(timer);
            }, stepTime);
        });

        // ── Notifications ──────────────────────────────────
        var notifBtn   = document.getElementById("notifBtn");
        var notifPanel = document.getElementById("notifPanel");
        var notifBadge = document.getElementById("notifBadge");
        var notifList  = document.getElementById("notifList");
        var markAllBtn = document.getElementById("markAllRead");

        // Loaded from /Notifications/List — never seeded locally.
        // { id, message, time, unread, link }
        var notifications = [];

        // The layout starts the list with placeholder rows; they stay until the
        // first load finishes, so slow wifi never shows "No notifications".
        var loaded = false;
        var skeletonHtml = notifList ? notifList.innerHTML : "";

        // The last list is kept for this browser tab, so moving between
        // modules shows the bell and its count right away instead of
        // blinking while the fresh list loads. Keyed by user, so someone
        // signing in after another person never sees their notifications.
        var cacheKey = "notifications:" + ((notifBtn && notifBtn.dataset.userId) || "");

        function saveCache() {
            try { sessionStorage.setItem(cacheKey, JSON.stringify(notifications)); } catch (e) { /* storage blocked */ }
        }

        function readCache() {
            try {
                var cached = JSON.parse(sessionStorage.getItem(cacheKey));
                return Array.isArray(cached) ? cached : null;
            } catch (e) {
                return null;
            }
        }

        function getCsrfToken() {
            var input = document.querySelector('input[name="__RequestVerificationToken"]');
            return input ? input.value : "";
        }

        function formatTime(value) {
            var d = new Date(value);
            if (isNaN(d.getTime())) return "";
            var mins = Math.floor((Date.now() - d.getTime()) / 60000);
            if (mins < 1) return "Just now";
            if (mins < 60) return mins + " min ago";
            var hrs = Math.floor(mins / 60);
            if (hrs < 24) return hrs + " hr ago";
            return d.toLocaleDateString(undefined, { month: "short", day: "numeric", year: "numeric" });
        }

        function unreadCount() {
            return notifications.filter(function (n) { return n.unread; }).length;
        }

        function updateBadge() {
            if (!notifBadge) return;
            var count = unreadCount();
            if (count > 0) {
                notifBadge.textContent = count > 99 ? "99+" : String(count);
                notifBadge.classList.remove("hidden");
            } else {
                notifBadge.classList.add("hidden");
            }
            // The badge's digits are aria-hidden (see _AppTopbar.cshtml — its
            // text isn't part of the button's accessible name, which axe-core
            // flags as label-content-name-mismatch), so the unread count is
            // announced here instead.
            if (notifBtn) {
                notifBtn.setAttribute("aria-label", count > 0 ? "Notifications, " + count + " unread" : "Notifications");
            }
        }

        // Builds one notification row using DOM APIs only. All user-controlled
        // text (message, time) is set via textContent, never innerHTML — a
        // notification message can never be interpreted as markup.
        function buildNotifItem(n) {
            var item = document.createElement("div");
            item.className = "notif-item" + (n.unread ? " unread" : "");
            item.dataset.id = String(n.id);

            var avatar = document.createElement("div");
            avatar.className = "notif-avatar";
            var avatarIcon = document.createElement("span");
            avatarIcon.className = "material-symbols-outlined";
            avatarIcon.textContent = "notifications";
            avatar.appendChild(avatarIcon);

            var body = document.createElement("div");
            body.className = "notif-body";

            var text = document.createElement("p");
            text.className = "notif-text";
            text.textContent = n.message;
            body.appendChild(text);

            var time = document.createElement("span");
            time.className = "notif-time";
            time.textContent = formatTime(n.time);
            body.appendChild(time);

            var dismissBtn = document.createElement("button");
            dismissBtn.className = "notif-dismiss";
            dismissBtn.type = "button";
            dismissBtn.setAttribute("aria-label", "Dismiss");
            var dismissIcon = document.createElement("span");
            dismissIcon.className = "material-symbols-outlined";
            dismissIcon.textContent = "close";
            dismissBtn.appendChild(dismissIcon);

            item.appendChild(avatar);
            item.appendChild(body);
            item.appendChild(dismissBtn);

            dismissBtn.addEventListener("click", function (e) {
                e.stopPropagation();
                dismissNotification(n.id);
            });

            item.addEventListener("click", function (e) {
                if (e.target.closest(".notif-dismiss")) return;
                openNotification(n.id);
            });

            return item;
        }

        function renderNotifications() {
            if (!notifList || !loaded) return;
            notifList.textContent = ""; // clears safely — no innerHTML

            if (notifications.length === 0) {
                var empty = document.createElement("div");
                empty.className = "notif-empty";
                var icon = document.createElement("span");
                icon.className = "material-symbols-outlined";
                icon.textContent = "notifications_off";
                var p = document.createElement("p");
                p.textContent = "No current notifications";
                empty.appendChild(icon);
                empty.appendChild(p);
                notifList.appendChild(empty);
            } else {
                notifications.forEach(function (n) {
                    notifList.appendChild(buildNotifItem(n));
                });
            }

            updateBadge();
            saveCache();
        }

        function markReadOnServer(id) {
            return fetch("/Notifications/MarkRead?id=" + encodeURIComponent(id), {
                method: "POST",
                headers: { "X-CSRF-TOKEN": getCsrfToken() }
            });
        }

        function openNotification(id) {
            var notif = notifications.find(function (n) { return n.id === id; });
            if (!notif) return;

            if (notif.unread) {
                notif.unread = false;
                renderNotifications();
                markReadOnServer(id).catch(function () { /* local state already updated */ });
            }

            // Only navigate to a same-origin relative path ("/something"), never
            // "//host/..." (protocol-relative) or an absolute external URL — a
            // notification's Link is treated as untrusted data, not a trusted redirect.
            var target = notif.link;
            if (target && target.indexOf("/") === 0 && target.indexOf("//") !== 0) {
                window.location.href = target;
            }
        }

        function dismissNotification(id) {
            notifications = notifications.filter(function (n) { return n.id !== id; });
            renderNotifications();
            fetch("/Notifications/Dismiss?id=" + encodeURIComponent(id), {
                method: "POST",
                headers: { "X-CSRF-TOKEN": getCsrfToken() }
            }).catch(function () { /* local state already updated */ });
        }

        function markAllRead() {
            notifications.forEach(function (n) { n.unread = false; });
            renderNotifications();
            fetch("/Notifications/MarkAllRead", {
                method: "POST",
                headers: { "X-CSRF-TOKEN": getCsrfToken() }
            }).catch(function () { /* local state already updated */ });
        }

        // Shown only if the very first load fails; after that a failed
        // refresh just keeps the list already on screen.
        function renderLoadError() {
            notifList.textContent = "";
            var box = document.createElement("div");
            box.className = "load-error";
            var icon = document.createElement("span");
            icon.className = "material-symbols-outlined";
            icon.textContent = "error";
            var p = document.createElement("p");
            p.textContent = "Couldn't load notifications. Check your connection.";
            var retry = document.createElement("button");
            retry.type = "button";
            retry.className = "load-error-retry";
            retry.textContent = "Try again";
            retry.addEventListener("click", function (e) {
                e.stopPropagation();
                notifList.innerHTML = skeletonHtml;
                loadNotifications();
            });
            box.appendChild(icon);
            box.appendChild(p);
            box.appendChild(retry);
            notifList.appendChild(box);
        }

        function loadNotifications() {
            if (notifList) notifList.setAttribute("aria-busy", "true");
            fetch("/Notifications/List")
                .then(function (r) { return r.ok ? r.json() : Promise.reject(r.status); })
                .then(function (data) {
                    loaded = true;
                    notifications = data.map(function (n) {
                        return {
                            id: n.id,
                            message: n.text,
                            time: n.time,
                            unread: n.unread,
                            link: n.link || null
                        };
                    });
                    renderNotifications();
                })
                .catch(function () {
                    if (!notifList) return;
                    if (loaded) renderNotifications();
                    else renderLoadError();
                })
                .then(function () {
                    if (notifList) notifList.removeAttribute("aria-busy");
                });
        }

        function openPanel() {
            if (notifPanel) {
                notifPanel.classList.add("open");
                if (notifBtn) notifBtn.setAttribute("aria-expanded", "true");
            }
        }

        function closePanel() {
            if (notifPanel) {
                notifPanel.classList.remove("open");
                if (notifBtn) notifBtn.setAttribute("aria-expanded", "false");
            }
        }

        function togglePanel() {
            if (notifPanel && notifPanel.classList.contains("open")) {
                closePanel();
            } else {
                // Cycle 12: toggleProfile() already closes notifPanel before
                // opening — this direction only worked as a side effect of
                // the shared outside-click handler, not an explicit call.
                // Made symmetric so "only one open" doesn't silently depend
                // on that handler firing first.
                if (profileDropdown && profileDropdown.classList.contains("open")) {
                    closeProfile();
                }
                openPanel();
            }
        }

        if (notifBtn) {
            notifBtn.addEventListener("click", function (e) {
                e.stopPropagation();
                togglePanel();
            });
        }

        if (markAllBtn) {
            markAllBtn.addEventListener("click", function (e) {
                e.stopPropagation();
                markAllRead();
            });
        }

        document.addEventListener("click", function (e) {
            if (notifPanel && notifPanel.classList.contains("open")) {
                if (!notifPanel.contains(e.target) && e.target !== notifBtn && !(notifBtn && notifBtn.contains(e.target))) {
                    closePanel();
                }
            }
        });

        document.addEventListener("keydown", function (e) {
            if (e.key === "Escape" && notifPanel && notifPanel.classList.contains("open")) {
                closePanel();
            }
        });

        var cached = readCache();
        if (cached) {
            notifications = cached;
            loaded = true;
            renderNotifications();
        }
        updateBadge();
        setInterval(loadNotifications, 60000); // refresh every minute
        // live-refresh.js fires this as soon as a notification arrives.
        document.addEventListener("live:notifications", loadNotifications);
        loadNotifications();   // then fill in from the database

        // ── Profile dropdown (unchanged) ───────────────────
        var profileTrigger  = document.getElementById("profileTrigger");
        var profileDropdown = document.getElementById("profileDropdown");

        function openProfile() {
            if (profileDropdown) {
                profileDropdown.classList.add("open");
            if (profileTrigger) {
                profileTrigger.classList.add("active");
                profileTrigger.setAttribute("aria-expanded", "true");
            }
            }
        }

        function closeProfile() {
            if (profileDropdown) {
                profileDropdown.classList.remove("open");
            if (profileTrigger) {
                profileTrigger.classList.remove("active");
                profileTrigger.setAttribute("aria-expanded", "false");
            }
            }
        }

        function toggleProfile() {
            if (profileDropdown && profileDropdown.classList.contains("open")) {
                closeProfile();
            } else {
                if (notifPanel && notifPanel.classList.contains("open")) {
                    closePanel();
                }
                openProfile();
            }
        }

        if (profileTrigger) {
            profileTrigger.addEventListener("click", function (e) {
                e.stopPropagation();
                toggleProfile();
            });
            // Cycle 12: profileTrigger was a plain, non-interactive <div> with
            // no tabindex — unreachable by keyboard at all, so Sign Out (the
            // only way to end a session) had no keyboard path on any page.
            // Now focusable (tabindex="0" role="button" in the markup); a
            // real <button> would get this for free, but changing the
            // element type risks existing CSS selectors scoped to the div.
            profileTrigger.addEventListener("keydown", function (e) {
                if (e.key === "Enter" || e.key === " ") {
                    e.preventDefault();
                    e.stopPropagation();
                    toggleProfile();
                }
            });
        }

        document.addEventListener("click", function (e) {
            if (profileDropdown && profileDropdown.classList.contains("open")) {
                if (!profileDropdown.contains(e.target) && e.target !== profileTrigger && !profileTrigger.contains(e.target)) {
                    closeProfile();
                }
            }
        });

        document.addEventListener("keydown", function (e) {
            if (e.key === "Escape" && profileDropdown && profileDropdown.classList.contains("open")) {
                closeProfile();
            }
        });

    });

})(); 
// ── Slide-out menu (tablets and phones) ───────────────────
// Below 1024px wide the sidebar is hidden off-screen (adminlayout.css);
// the menu button in the top bar slides it in over the page.
(function () {
    "use strict";

    document.addEventListener("DOMContentLoaded", function () {
        var menuBtn = document.getElementById("menuBtn");
        var sidebar = document.getElementById("sidebar");
        var scrim   = document.getElementById("sidebarScrim");
        if (!menuBtn || !sidebar) return;

        function isOpen() { return sidebar.classList.contains("open"); }

        function openMenu() {
            sidebar.classList.add("open");
            if (scrim) scrim.hidden = false;
            menuBtn.setAttribute("aria-expanded", "true");
            menuBtn.setAttribute("aria-label", "Close menu");
            var current = sidebar.querySelector(".nav-item.active") || sidebar.querySelector(".nav-item");
            if (current) current.focus();
        }

        function closeMenu(returnFocus) {
            if (!isOpen()) return;
            sidebar.classList.remove("open");
            if (scrim) scrim.hidden = true;
            menuBtn.setAttribute("aria-expanded", "false");
            menuBtn.setAttribute("aria-label", "Open menu");
            if (returnFocus) menuBtn.focus();
        }

        menuBtn.addEventListener("click", function (e) {
            e.stopPropagation();
            if (isOpen()) closeMenu(true); else openMenu();
        });
        if (scrim) scrim.addEventListener("click", function () { closeMenu(false); });

        document.addEventListener("keydown", function (e) {
            if (e.key === "Escape") closeMenu(true);
        });

        // Picking a page closes the menu (the page then loads).
        sidebar.querySelectorAll("a").forEach(function (link) {
            link.addEventListener("click", function () { closeMenu(false); });
        });

        // Turning a tablet to landscape (sidebar always shown) resets it.
        var wide = window.matchMedia("(min-width: 1025px)");
        var onChange = function () { if (wide.matches) closeMenu(false); };
        if (wide.addEventListener) wide.addEventListener("change", onChange);
        else if (wide.addListener) wide.addListener(onChange);
    });
})();
