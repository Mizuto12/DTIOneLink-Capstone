// Received Tasks: plain client-side text filter over the already-rendered
// rows. No server round-trip — this page has no pagination to preserve
// (see ReceivedTasks.cshtml's comment for why this differs from Tasks/Index).
(function () {
  var input = document.getElementById('receivedTasksSearch');
  var table = document.getElementById('receivedTasksTable');
  var noMatchRow = document.getElementById('receivedTasksNoMatch');
  if (!input || !table) return;

  var rows = Array.prototype.slice.call(table.querySelectorAll('tbody tr[data-search]'));
  if (rows.length === 0) return;

  input.addEventListener('input', function () {
    var term = input.value.trim().toLowerCase();
    var visibleCount = 0;
    rows.forEach(function (row) {
      var matches = term === '' || row.getAttribute('data-search').indexOf(term) !== -1;
      row.hidden = !matches;
      if (matches) visibleCount++;
    });
    if (noMatchRow) noMatchRow.hidden = visibleCount !== 0;
  });
})();
