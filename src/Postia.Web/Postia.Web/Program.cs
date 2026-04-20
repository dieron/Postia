using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.AI;
using OpenAI;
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
var allowedEmails = builder.Configuration.GetSection("Auth:AllowedEmails").Get<string[]>() ?? [];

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
			options.Events.OnTicketReceived = ctx =>
			{
				var email = ctx.Principal?.FindFirstValue(ClaimTypes.Email) ?? "";
				if (!allowedEmails.Contains(email, StringComparer.OrdinalIgnoreCase))
					ctx.Fail("Email not in allowlist.");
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

builder.Services.AddAuthorization();
builder.Services.AddCascadingAuthenticationState();

// Post persistence
var postsFolder = builder.Configuration.GetValue<string>("Postia:PostsFolder") ?? "App_Data/Posts";
builder.Services.AddSingleton<IPostSessionService>(new FilePostSessionService(postsFolder));

// Tavily search
var tavilyApiKey = builder.Configuration["Tavily:ApiKey"] ?? string.Empty;
builder.Services.AddHttpClient<TavilySearchService>();
builder.Services.AddSingleton<ISearchService>(sp =>
	new TavilySearchService(sp.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(TavilySearchService)), tavilyApiKey));

// LLM chat client
var llmProvider = builder.Configuration["LLM:Provider"] ?? "OpenAI";
var llmApiKey = builder.Configuration["LLM:ApiKey"] ?? string.Empty;
var llmModel = builder.Configuration["LLM:Model"] ?? "gpt-4o-mini";

if (llmProvider.Equals("AzureOpenAI", StringComparison.OrdinalIgnoreCase))
{
	var endpoint = builder.Configuration["LLM:Endpoint"] ?? throw new InvalidOperationException("LLM:Endpoint is required for AzureOpenAI");
	builder.Services.AddSingleton<IChatClient>(sp =>
	{
		var client = new Azure.AI.OpenAI.AzureOpenAIClient(new Uri(endpoint), new System.ClientModel.ApiKeyCredential(llmApiKey));
		return client.GetChatClient(llmModel).AsIChatClient();
	});
}
else
{
	builder.Services.AddSingleton<IChatClient>(sp =>
	{
		var client = new OpenAIClient(llmApiKey);
		return client.GetChatClient(llmModel).AsIChatClient();
	});
}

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

if (authEnabled)
{
	app.UseAuthentication();
	app.UseAuthorization();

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
