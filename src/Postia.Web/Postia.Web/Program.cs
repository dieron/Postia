using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.AI;
using OpenAI;
using Postia.Agents;
using Postia.Agents.Services;
using Postia.Core.Models;
using Postia.Core.Services;
using Postia.Web.Components;

var builder = WebApplication.CreateBuilder(args);

// Blazor
builder.Services.AddRazorComponents()
	.AddInteractiveServerComponents()
	.AddInteractiveWebAssemblyComponents();

// Antiforgery — must work over plain HTTP (no HTTPS in Docker/LAN deployments).
builder.Services.AddAntiforgery(options =>
{
	options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
	options.Cookie.SameSite = SameSiteMode.Lax;
});

// Data Protection — persist keys so antiforgery tokens survive container restarts.
var keysFolder = builder.Configuration.GetValue<string>("Postia:KeysFolder") ?? "App_Data/Keys";
builder.Services.AddDataProtection()
	.PersistKeysToFileSystem(new DirectoryInfo(keysFolder))
	.SetApplicationName("postia");

// Authentication
var authEnabled = builder.Configuration.GetValue<bool>("Auth:Enabled");
var allowedEmails = (builder.Configuration.GetSection("Auth:AllowedEmails").Get<string[]>() ?? [])
	.Select(e => e.Trim())
	.Where(e => e.Length > 0)
	.ToArray();

if (authEnabled)
{
	builder.Services
		.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
		.AddCookie(options =>
		{
			options.Cookie.Name = "postia.auth";
			options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
			options.Cookie.SameSite = SameSiteMode.Lax;
			options.Events.OnRedirectToLogin = ctx =>
			{
				var returnUrl = Uri.EscapeDataString(ctx.Properties.RedirectUri ?? "/");
				ctx.Response.Redirect($"/auth/google?returnUrl={returnUrl}");
				return Task.CompletedTask;
			};
		})
		.AddGoogle(options =>
		{
			options.ClientId = builder.Configuration["Auth:Google:ClientId"]
				?? throw new InvalidOperationException("Auth:Google:ClientId is required when Auth:Enabled is true.");
			options.ClientSecret = builder.Configuration["Auth:Google:ClientSecret"]
				?? throw new InvalidOperationException("Auth:Google:ClientSecret is required when Auth:Enabled is true.");

			// Build the redirect_uri from the incoming request host (already resolved by
			// UseForwardedHeaders), but only if it matches one of Auth:AllowedBaseUrls.
			// This lets multiple domains (e.g. local + reverse-proxy) work simultaneously
			// as long as each is registered in Google Console.
			var allowedBaseUrls = (builder.Configuration.GetSection("Auth:AllowedBaseUrls").Get<string[]>() ?? [])
				.Select(u => u.TrimEnd('/'))
				.Where(u => u.Length > 0)
				.ToArray();

			if (allowedBaseUrls.Length > 0)
			{
				options.Events.OnRedirectToAuthorizationEndpoint = ctx =>
				{
					var req = ctx.HttpContext.Request;
					var requestBase = $"{req.Scheme}://{req.Host}";
					// Pick the allowlisted base URL that matches the current request, or fall back to the first.
					var chosenBase = allowedBaseUrls
						.FirstOrDefault(u => string.Equals(u, requestBase, StringComparison.OrdinalIgnoreCase))
						?? allowedBaseUrls[0];
					var callbackUri = chosenBase + ctx.Options.CallbackPath;
					var ub = new UriBuilder(ctx.RedirectUri);
					var query = System.Web.HttpUtility.ParseQueryString(ub.Query);
					query["redirect_uri"] = callbackUri;
					ub.Query = query.ToString();
					ctx.Response.Redirect(ub.Uri.AbsoluteUri);
					return Task.CompletedTask;
				};
			}

			options.Events.OnTicketReceived = ctx =>
			{
				var email = (ctx.Principal?.FindFirstValue(ClaimTypes.Email) ?? "").Trim();
				if (!allowedEmails.Contains(email, StringComparer.OrdinalIgnoreCase))
				{
					ctx.Response.Redirect($"/access-denied?email={Uri.EscapeDataString(email)}");
					ctx.HandleResponse();
				}
				return Task.CompletedTask;
			};
			options.Events.OnRemoteFailure = ctx =>
			{
				ctx.Response.Redirect("/access-denied");
				ctx.HandleResponse();
				return Task.CompletedTask;
			};
		});

}
else
{
	// Pages carry [Authorize], so authentication services must exist even with auth off.
	builder.Services.AddAuthentication();
}

builder.Services.AddAuthorization(options =>
{
	// With auth off, let everyone through [Authorize] instead of challenging a scheme that isn't there.
	if (!authEnabled)
		options.DefaultPolicy = new AuthorizationPolicyBuilder().RequireAssertion(_ => true).Build();
});
builder.Services.AddCascadingAuthenticationState();

// Post persistence
var postsFolder = builder.Configuration.GetValue<string>("Postia:PostsFolder") ?? "App_Data/Posts";
builder.Services.AddSingleton<IPostSessionService>(new FilePostSessionService(postsFolder));

// Tavily search
var tavilyApiKey = builder.Configuration["Tavily:ApiKey"] ?? string.Empty;
builder.Services.AddHttpClient<TavilySearchService>();
builder.Services.AddSingleton<ISearchService>(sp =>
	new TavilySearchService(sp.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(TavilySearchService)), tavilyApiKey));

// LLM chat clients
// LLM:Model runs the feedback agents; LLM:JudgeModel (defaults to LLM:Model) runs the
// cheaper dedup/compliance judge. For Azure OpenAI both are deployment names.
var llmProvider = builder.Configuration["LLM:Provider"] ?? "OpenAI";
var llmApiKey = builder.Configuration["LLM:ApiKey"] ?? string.Empty;
var llmModel = builder.Configuration["LLM:Model"] ?? "gpt-6.2-sol";
var llmJudgeModel = builder.Configuration["LLM:JudgeModel"] is { Length: > 0 } judgeModel ? judgeModel : llmModel;

// Clients are created on first use, so the app still starts when no API key is configured.
IChatClient createChatClient(string model)
{
	if (llmProvider.Equals("AzureOpenAI", StringComparison.OrdinalIgnoreCase))
	{
		var endpoint = builder.Configuration["LLM:Endpoint"] ?? throw new InvalidOperationException("LLM:Endpoint is required for AzureOpenAI");
		var azureClient = new Azure.AI.OpenAI.AzureOpenAIClient(new Uri(endpoint), new System.ClientModel.ApiKeyCredential(llmApiKey));
		return azureClient.GetChatClient(model).AsIChatClient();
	}
	return new OpenAIClient(llmApiKey).GetChatClient(model).AsIChatClient();
}

// Agents may call tools (web search), so their client runs the function-invocation loop.
builder.Services.AddSingleton<IChatClient>(sp =>
	createChatClient(llmModel)
		.AsBuilder()
		.UseFunctionInvocation(sp.GetRequiredService<ILoggerFactory>(), c => c.MaximumIterationsPerRequest = 5)
		.Build(sp));
builder.Services.AddKeyedSingleton<IChatClient>(ChatClientKeys.Judge, (_, _) => createChatClient(llmJudgeModel));

// Agent orchestration
var intentConfigDir = Path.Combine(AppContext.BaseDirectory, "IntentConfigs");
builder.Services.AddSingleton(sp =>
	new WritingIntentConfigService(intentConfigDir, sp.GetRequiredService<ILoggerFactory>().CreateLogger<WritingIntentConfigService>()));
builder.Services.AddSingleton<IAgentOrchestrationService, AgentOrchestrationService>();

var app = builder.Build();

// Support reverse proxies and Docker/NAT port mapping (e.g. Synology).
var forwardedOptions = new ForwardedHeadersOptions
{
	ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
};
forwardedOptions.KnownIPNetworks.Clear();
forwardedOptions.KnownProxies.Clear();
app.UseForwardedHeaders(forwardedOptions);

if (app.Environment.IsDevelopment())
{
	app.UseWebAssemblyDebugging();
}
else
{
	app.UseExceptionHandler("/Error", createScopeForErrors: true);
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

app.UseAuthentication();
app.UseAuthorization();

if (authEnabled)
{
	// Trigger Google OAuth challenge
	app.MapGet("/auth/google", async (HttpContext ctx, string? returnUrl) =>
	{
		var props = new AuthenticationProperties { RedirectUri = returnUrl ?? "/" };
		await ctx.ChallengeAsync(GoogleDefaults.AuthenticationScheme, props);
	}).AllowAnonymous();

	// Sign out
	app.MapPost("/auth/logout", async (HttpContext ctx) =>
	{
		await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
		return Results.Redirect("/");
	});
}

app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
	.AddInteractiveServerRenderMode()
	.AddInteractiveWebAssemblyRenderMode()
	.AddAdditionalAssemblies(typeof(Postia.Web.Client._Imports).Assembly);

app.Run();
