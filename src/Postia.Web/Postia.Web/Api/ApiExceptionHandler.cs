using Microsoft.AspNetCore.Diagnostics;

namespace Postia.Web.Api;

/// <summary>
/// Answers unhandled API errors with problem JSON instead of the HTML error page.
/// Other requests fall through to the "/Error" page.
/// </summary>
public sealed class ApiExceptionHandler(ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
	public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
	{
		// By now the middleware has rewritten Request.Path to "/Error"; the feature keeps the original.
		var path = new PathString(context.Features.Get<IExceptionHandlerFeature>()?.Path ?? context.Request.Path);
		if (!path.StartsWithSegments("/api"))
			return false;

		logger.LogError(exception, "Unhandled API error on {Path}", path);
		await Results.Problem(
			statusCode: StatusCodes.Status500InternalServerError,
			title: "Something went wrong on the Postia server.")
			.ExecuteAsync(context);
		return true;
	}
}
