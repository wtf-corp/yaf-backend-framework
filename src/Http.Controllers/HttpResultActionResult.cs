using Microsoft.AspNetCore.Mvc;
using HttpResult = Microsoft.AspNetCore.Http.IResult;

namespace YAF.Http.Controllers;

// The typed results of HttpResultMapper implement IResult, not IActionResult (research §3); this runs one in an MVC action, so that a
// controller writes the response a minimal API endpoint writes, with the JSON options of minimal APIs.
internal sealed class HttpResultActionResult(HttpResult result) : IActionResult
{
    public Task ExecuteResultAsync(ActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return result.ExecuteAsync(context.HttpContext);
    }
}
