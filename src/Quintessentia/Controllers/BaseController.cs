using Microsoft.AspNetCore.Mvc;
using Quintessentia.Models;

namespace Quintessentia.Controllers
{
    /// <summary>
    /// Base controller providing shared functionality for all controllers.
    /// </summary>
    public abstract class BaseController : Controller
    {
        /// <summary>
        /// Creates a consistent error result for the controller.
        /// </summary>
        protected IActionResult CreateErrorResult(string message, int statusCode = StatusCodes.Status400BadRequest)
        {
            Response.StatusCode = statusCode;
            return View("Error", new ErrorViewModel { Message = message });
        }

        protected static string ProcessingError(Exception exception) => exception switch
        {
            InvalidDataException => "That link returned a web page or an empty file. Please use a direct MP3 link.",
            HttpRequestException => "Failed to download the audio. Please check the URL and try again.",
            OperationCanceledException => "Processing timed out. Please try again.",
            _ => "An error occurred while processing the audio. Please try again."
        };
    }
}
