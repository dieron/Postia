using Microsoft.Extensions.AI;
using OpenAI;
using Postia.Agents.Services;
using Postia.Core.Services;
using Postia.Web.Components;

var builder = WebApplication.CreateBuilder(args);

// Blazor
builder.Services.AddRazorComponents()
	.AddInteractiveServerComponents()
	.AddInteractiveWebAssemblyComponents();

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

if (app.Environment.IsDevelopment())
{
	app.UseWebAssemblyDebugging();
}
else
{
	app.UseExceptionHandler("/Error", createScopeForErrors: true);
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
	.AddInteractiveServerRenderMode()
	.AddInteractiveWebAssemblyRenderMode()
	.AddAdditionalAssemblies(typeof(Postia.Web.Client._Imports).Assembly);

app.Run();
