namespace DTIOneLink.Models
{
    // Shared shape rendered by Views/Shared/_TaskCalendarGrid.cshtml for
    // every role. Each role's own controller (Tasks for Admin/SuperAdmin,
    // Employee for Employee) builds one of these from whatever task query
    // already scopes that role's visible tasks — the partial itself has no
    // scoping logic of its own, it only draws what it's given.
    public class CalendarMonthViewModel
    {
        public int Year { get; set; }
        public int Month { get; set; }

        public List<CalendarEventViewModel> Events { get; set; } = new();

        // Which controller/action built this (used only to build the
        // Prev/Next/Today links back to the same page).
        public string ControllerName { get; set; } = "Tasks";
        public string ActionName { get; set; } = "Calendar";

        public DateTime MonthStart => new(Year, Month, 1);
        public string MonthLabel => MonthStart.ToString("MMMM yyyy");
    }
}
