using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Diagnostics;
using DTIOneLink.Models;

namespace DTIOneLink.Controllers
{
    public class HomeController(ILogger<HomeController> logger, IWebHostEnvironment env) : Controller
    {
        public IActionResult Index()
        {
            return Content("Logged in successfully. Replace this with your actual dashboard view.");
        }

        // Reached only via Program.cs's UseStatusCodePagesWithReExecute, for a
        // response that would otherwise leave the browser with an empty body
        // and no <title>/lang (e.g. a controller's plain Forbid()/NotFound()).
        // Deliberately doesn't say anything the original controller action
        // didn't already decide - this only adds presentation, never changes
        // which status code was chosen or reveals whether a specific resource
        // exists.
        [Route("Home/StatusCodeError/{code:int}")]
        public IActionResult StatusCodeError(int code)
        {
            var (title, message) = code switch
            {
                403 => ("Access Denied", "You don't have permission to view this page."),
                404 => ("Page Not Found", "The page you're looking for doesn't exist or may have been moved."),
                401 => ("Sign-in Required", "Please sign in to continue."),
                _ => ("Something Went Wrong", "Please try again, or contact your administrator if the problem continues.")
            };

            // Re-asserted explicitly: UseStatusCodePagesWithReExecute already
            // restores the original status code after this action runs, but
            // setting it here too means this page is never accidentally
            // served as a 200 even if that middleware behavior ever changes.
            Response.StatusCode = code;
            return View(new StatusCodeErrorViewModel { Code = code, Title = title, Message = message });
        }

        public IActionResult Error()
        {
            var error = HttpContext.Features.Get<IExceptionHandlerFeature>()?.Error;
            if (error != null)
            {
                logger.LogError(error, "Unhandled exception reached the error page.");

                // Temporary diagnostic, same pattern/reasoning as Program.cs's
                // database-update-error.txt: the host has stdout logging
                // disabled (publish/web.config is regenerated fresh by every
                // `dotnet publish`, always defaulting to stdoutLogEnabled=
                // "false"), so logger.LogError above currently goes nowhere
                // anyone can read. Overwritten on each new error, not
                // appended, so this never grows unbounded; remove once the
                // real cause behind whatever is being chased right now is
                // found and fixed, same as the ErrorLogs table before it
                // (see commit 45820fb).
                try
                {
                    var errorFile = Path.Combine(env.ContentRootPath, "App_Data", "last-error.txt");
                    Directory.CreateDirectory(Path.GetDirectoryName(errorFile)!);
                    System.IO.File.WriteAllText(errorFile,
                        $"{DateTime.UtcNow:u}\nPath: {HttpContext.Features.Get<IExceptionHandlerPathFeature>()?.Path}\n\n{error}");
                }
                catch { /* logging above is enough if the folder is read-only */ }
            }

            // Never echo error.Message to the browser: it can carry SQL/server
            // internals. Log it above instead, same as every other controller.
            // Reuses StatusCodeError's view/markup (title/lang/h1/main already
            // correct there) instead of the old plain-text body, which had none.
            Response.StatusCode = StatusCodes.Status500InternalServerError;
            return View("StatusCodeError", new StatusCodeErrorViewModel
            {
                Code = StatusCodes.Status500InternalServerError,
                Title = "Something Went Wrong",
                Message = "An unexpected error occurred. Please try again, or contact your administrator if the problem continues."
            });
        }
    }
}
