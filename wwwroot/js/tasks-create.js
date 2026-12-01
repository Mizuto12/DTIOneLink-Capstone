// ==========================================================
// DTI Laguna OneLink — Create Task JS
// ==========================================================
(function () {
    "use strict";

    var modal    = document.getElementById("createTaskModal");
    var taskForm = document.getElementById("taskForm");

    // A native modal dialog sits above everything (top bar and sidebar
    // included) and dims the real Task Management list behind it.
    if (modal && typeof modal.showModal === "function") {
        modal.showModal();
    } else if (modal) {
        modal.setAttribute("open", ""); // very old browsers: shown, not modal
    }

    // ── Close: animate out, then back to Task Management ──
    function closeModal() {
        if (!modal) return;
        var box = modal.querySelector(".modal");
        if (box) box.classList.add("closing");
        setTimeout(function () {
            window.location.href = modal.dataset.closeUrl || "/Tasks";
        }, 150);
    }

    // ── Submit handler — intercept for loading state ──────
    if (taskForm) {
        taskForm.addEventListener("submit", function (event) {
            // The Whole Office confirmation holds the submit back; showing
            // "Creating..." then would leave the button stuck after Cancel.
            if (event.defaultPrevented) return;
            var btn = document.getElementById("createBtn");
            if (!btn) return;

            var spinIcon = document.createElement("span");
            spinIcon.className = "material-symbols-outlined spin";
            spinIcon.textContent = "refresh";
            btn.innerHTML = "";
            btn.appendChild(spinIcon);
            btn.appendChild(document.createTextNode(" Creating..."));
            btn.disabled = true;
        });

        // The browser's Back button can restore this page exactly as it was
        // left; Create must not stay stuck on "Creating...".
        var createBtn = document.getElementById("createBtn");
        var createLabel = createBtn ? createBtn.innerHTML : "";
        window.addEventListener("pageshow", function (e) {
            if (!e.persisted || !createBtn) return;
            createBtn.innerHTML = createLabel;
            createBtn.disabled = false;
            delete taskForm.dataset.wholeOfficeConfirmed;
        });
    }

    // ── Close on a click outside the form ─────────────────
    // The dialog fills the screen, so a click on it (not on .modal) is a
    // click on the dimmed area around the form. Only while nothing has been
    // typed, so a stray click never throws away a half-filled form.
    // Coming back with errors means the form already holds their entries.
    var touched = !!document.querySelector("#createTaskModal .validation-summary");
    if (taskForm) {
        taskForm.addEventListener("input", function () { touched = true; });
        taskForm.addEventListener("change", function () { touched = true; });
    }
    if (modal) {
        modal.addEventListener("click", function (e) {
            if (e.target === modal && !touched) closeModal();
        });

        // ── Close on Escape (the browser fires "cancel") ──
        // A stray key press must not throw away a half-filled form, so ask
        // first once anything has been entered. Cancel and the close button
        // are deliberate and close straight away.
        modal.addEventListener("cancel", function (e) {
            if (e.target !== modal) return;
            e.preventDefault();
            if (!touched || typeof window.showNotice !== "function") {
                closeModal();
                return;
            }
            window.showNotice({
                tone: "warning",
                icon: "warning",
                title: "Discard this task?",
                message: "What you've entered has not been saved.",
                okText: "Discard",
                cancelText: "Keep editing"
            }).then(function (discard) {
                if (discard) closeModal();
            });
        });
    }

})();
