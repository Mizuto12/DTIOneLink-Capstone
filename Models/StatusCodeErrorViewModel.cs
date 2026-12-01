namespace DTIOneLink.Models
{
    // Rendered by HomeController.StatusCodeError for any status-code response
    // that would otherwise reach the browser with an empty body (e.g. a plain
    // Forbid()/NotFound() from a controller) - see Program.cs's
    // UseStatusCodePagesWithReExecute. Deliberately minimal: a bare title,
    // heading, and safe way back, not a full branded error experience.
    public class StatusCodeErrorViewModel
    {
        public int Code { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
    }
}
