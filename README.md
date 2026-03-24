# Postia — AI-Assisted Post Writer

Postia is an interactive AI-powered writing assistant for blog posts. Write in Markdown with a rich editor, and get real-time feedback from specialized AI agents that analyze your content for factual accuracy, writing style, structure, terminology consistency, and general improvements.

## Features

- **Three-pane editor layout**: Markdown editor (left), AI feedback panel (top-right), meta instructions (bottom-right)
- **6 specialized AI agents**: FactCheck, Style, Structure, Terminology, General Suggestion, Answering
- **Fan-out/fan-in orchestration**: All agents run concurrently for fast feedback
- **Meta instructions**: Guide the AI by adding contextual instructions (e.g., "This targets senior developers")
- **Answering agent**: Write anything in the meta panel — ask questions, request verification, or issue tasks (e.g., "Check the address", "Find the correct date") and get a grounded response
- **Apply replacements**: Agents suggest concrete text edits with Apply buttons to insert changes directly into the editor
- **Writing mode on start screen**: Choose your writing mode when creating a post; the editor pre-selects the matching intent
- **URL context fetching**: Add URLs in meta instructions — content is fetched (with body text fallback for JS-heavy pages) and provided as context to all agents
- **Blockquote protection**: Agents are instructed never to modify quoted text
- **Fact-checking with Tavily**: The FactCheck agent uses web search to verify claims
- **Smart feedback lifecycle**: Dismissed and applied suggestions are permanently suppressed; replaced suggestions can re-appear when conditions change
- **Auto-create posts**: Navigate to `/p/any-slug` to create a new post directly from the URL bar
- **File-based persistence**: Posts saved as JSON files, no database required
- **Dark theme UI**: Modern dark interface optimized for writing

## Architecture

```
Postia.slnx
├── src/Postia.Core/         # Domain models, interfaces, file persistence
├── src/Postia.Agents/       # AI agent definitions, orchestration, Tavily search
└── src/Postia.Web/
    ├── Postia.Web/          # Blazor server (SSR + Interactive Server)
    └── Postia.Web.Client/   # Blazor WebAssembly client
```

- **Postia.Core**: Domain models (`PostSession`, `FeedbackItem`, `MetaMessage`), service interfaces, `FilePostSessionService`
- **Postia.Agents**: Microsoft Agent Framework integration, 6 specialized `ChatClientAgent` instances, `AgentOrchestrationService`, Tavily search, URL content fetching
- **Postia.Web**: Blazor Web App with Auto interactivity, EasyMDE editor via JS interop, CSS Grid resizable panes

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- An OpenAI API key (or Azure OpenAI endpoint)
- A [Tavily API key](https://tavily.com) (for fact-checking)

## Setup

1. Clone the repository:

   ```bash
   git clone <repo-url>
   cd Postia
   ```

2. Set your API keys using user secrets:

   ```bash
   cd src/Postia.Web/Postia.Web
   dotnet user-secrets set "LLM:ApiKey" "your-openai-api-key"
   dotnet user-secrets set "Tavily:ApiKey" "your-tavily-api-key"
   ```

3. (Optional) For Azure OpenAI, also set:

   ```bash
   dotnet user-secrets set "LLM:Provider" "AzureOpenAI"
   dotnet user-secrets set "LLM:Endpoint" "https://your-resource.openai.azure.com"
   dotnet user-secrets set "LLM:Model" "your-deployment-name"
   ```

4. Run the application:

   ```bash
   dotnet run --project src/Postia.Web/Postia.Web
   ```

5. Open `https://localhost:5001` in your browser.

## Configuration

All settings are in `appsettings.json`:

| Key                  | Default          | Description                                |
| -------------------- | ---------------- | ------------------------------------------ |
| `LLM:Provider`       | `OpenAI`         | `OpenAI` or `AzureOpenAI`                  |
| `LLM:ApiKey`         |                  | Your API key                               |
| `LLM:Model`          | `gpt-4o-mini`    | Model/deployment name                      |
| `LLM:Endpoint`       |                  | Azure OpenAI endpoint (required for Azure) |
| `Tavily:ApiKey`      |                  | Tavily search API key                      |
| `Postia:PostsFolder` | `App_Data/Posts` | Where posts are stored                     |
| `Auth:Enabled`       | `false`          | Enable Google auth (stubbed)               |

## Technology Stack

- .NET 10 / Blazor Web App (Auto interactivity)
- Microsoft Agent Framework 1.0.0-rc4
- Microsoft.Extensions.AI (IChatClient abstraction)
- OpenAI / Azure OpenAI
- EasyMDE (Markdown editor via JS interop)
- Tavily REST API (fact-checking search)
- File-based JSON persistence

## License

MIT
