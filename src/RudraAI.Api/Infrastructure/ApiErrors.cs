using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.WebUtilities;

namespace RudraAI.Api.Infrastructure;

/// <summary>
/// Gives every failed request a readable JSON body: `message` for the console, the OpenAI
/// `error` object for /v1. Exception details only go to the log.
/// </summary>
internal static class ApiErrors
{
    public static void UseApiErrors(this IApplicationBuilder app)
    {
        // The middleware logs the exception itself, with its stack trace.
        app.UseExceptionHandler(new ExceptionHandlerOptions
        {
            StatusCodeSelector = ex => ex is BadHttpRequestException bad
                ? bad.StatusCode
                : StatusCodes.Status500InternalServerError,
            ExceptionHandler = context => WriteAsync(context)
        });

        // Responses that carry a status only, such as 401 from the authorization middleware.
        app.UseStatusCodePages(context => WriteAsync(context.HttpContext));
    }

    public static Task WriteAsync(HttpContext context, string? message = null)
    {
        var status = context.Response.StatusCode;
        var openAi = IsOpenAi(context);
        message ??= DefaultMessage(status, openAi);

        return openAi
            ? context.Response.WriteAsJsonAsync(new { error = OpenAiError(status, message) })
            : context.Response.WriteAsJsonAsync(new { message });
    }

    /// <summary>The standard validation problem, plus a message that names the fields.</summary>
    public static IActionResult InvalidModel(ActionContext context)
    {
        var problem = context.HttpContext.RequestServices.GetRequiredService<ProblemDetailsFactory>()
            .CreateValidationProblemDetails(context.HttpContext, context.ModelState);

        var bodyParameters = context.ActionDescriptor.Parameters.Select(p => p.Name).ToHashSet();
        var fields = context.ModelState
            .Where(entry => entry.Value is { Errors.Count: > 0 } && !bodyParameters.Contains(entry.Key))
            .Select(entry => entry.Key.TrimStart('$', '.'))
            .Where(name => name.Length > 0)
            .ToList();

        var message = fields.Count == 0
            ? "The request body is missing or not valid JSON."
            : $"Missing or not valid: {string.Join(", ", fields)}.";

        problem.Extensions["message"] = message;
        if (IsOpenAi(context.HttpContext))
            problem.Extensions["error"] = OpenAiError(StatusCodes.Status400BadRequest, message);

        return new BadRequestObjectResult(problem) { ContentTypes = { "application/problem+json" } };
    }

    private static bool IsOpenAi(HttpContext context) => context.Request.Path.StartsWithSegments("/v1");

    private static object OpenAiError(int status, string message) => new
    {
        message,
        type = status switch
        {
            StatusCodes.Status429TooManyRequests => "rate_limit_error",
            >= 500 => "server_error",
            _ => "invalid_request_error"
        }
    };

    private static string DefaultMessage(int status, bool openAi) => status switch
    {
        StatusCodes.Status401Unauthorized => openAi ? "Missing or invalid API key." : "Please sign in.",
        StatusCodes.Status403Forbidden => "You are not allowed to do this.",
        StatusCodes.Status404NotFound => "Not found.",
        StatusCodes.Status413PayloadTooLarge => "The request is too large.",
        >= 500 => "Something went wrong on the server. See the backend log for details.",
        _ => ReasonPhrases.GetReasonPhrase(status) is { Length: > 0 } reason ? reason + "." : "The request failed."
    };
}
