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
- **Google OAuth access control**: Restrict access to a configurable allowlist of Google accounts
- **HTTP API for a browser extension**: A token-protected JSON endpoint runs the same agents on any text, optionally with the text of the page the author is on
- **Chrome and Firefox extension**: Get feedback on what you're writing anywhere (mail, social posts, comments) in a side panel, and apply suggestions in the page. See [extension/README.md](extension/README.md)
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

4. (Optional) Enable Google OAuth access control:

   Create an OAuth 2.0 Client ID at [console.cloud.google.com](https://console.cloud.google.com) → APIs & Services → Credentials. Add one authorized redirect URI per domain you access the app from (e.g. `http://localhost:5001/signin-google`).

   ```bash
   dotnet user-secrets set "Auth:Enabled" "true"
   dotnet user-secrets set "Auth:Google:ClientId" "your-client-id"
   dotnet user-secrets set "Auth:Google:ClientSecret" "your-client-secret"
   dotnet user-secrets set "Auth:AllowedEmails:0" "you@gmail.com"
   # Optional: lock redirect_uri to a specific base URL (useful when behind a reverse proxy)
   dotnet user-secrets set "Auth:AllowedBaseUrls:0" "http://localhost:5001"
   ```

5. Run the application:

   ```bash
   dotnet run --project src/Postia.Web/Postia.Web
   ```

6. Open `https://localhost:5001` in your browser.

## Configuration

All settings are in `appsettings.json`:

| Key                        | Default          | Description                                                                                  |
| -------------------------- | ---------------- | -------------------------------------------------------------------------------------------- |
| `LLM:Provider`             | `OpenAI`         | `OpenAI` or `AzureOpenAI`                                                                    |
| `LLM:ApiKey`               |                  | Your API key                                                                                 |
| `LLM:Model`                | `gpt-6.2-sol`    | Model/deployment name used by the feedback agents                                            |
| `LLM:JudgeModel`           | `gpt-6.1-terra`  | Cheaper model/deployment for the dedup judge (falls back to `LLM:Model` when empty)          |
| `LLM:Endpoint`             |                  | Azure OpenAI endpoint (required for Azure)                                                   |
| `Tavily:ApiKey`            |                  | Tavily search API key; when set, the fact-check and answering agents can search the web      |
| `Postia:PostsFolder`       | `App_Data/Posts` | Where post JSON files are stored                                                             |
| `Postia:KeysFolder`        | `App_Data/Keys`  | Where Data Protection keys and API tokens (`api-tokens.json`) are stored                     |
| `Auth:Enabled`             | `false`          | Set to `true` to enable Google OAuth                                                         |
| `Auth:AllowedEmails`       | `[]`             | Array of Google email addresses allowed in                                                   |
| `Auth:AllowedBaseUrls`     | `[]`             | Base URLs registered in Google Console (e.g. `http://postia.example.com`) — enables multi-domain OAuth |
| `Auth:Google:ClientId`     |                  | Google OAuth client ID                                                                       |
| `Auth:Google:ClientSecret` |                  | Google OAuth client secret                                                                   |
| `Api:FeedbackRequestsPerMinute` | `10`        | How many `/api/v1/feedback` calls one API token (or, with auth off, one IP address) may make per minute |

## HTTP API

Postia has a small JSON API under `/api/v1` for the browser extension (or any other client). It runs the same agents as the editor, but nothing is saved: each request carries the text and anything the author has already dismissed.

**Authentication.** With `Auth:Enabled` on, every call needs a personal API token in the `Authorization: Bearer postia_…` header. Sign in, choose **API tokens** in the header (`/settings/api-tokens`), and create one per browser or device. Postia stores only a SHA-256 hash of each token, so it is shown once. A token stops working when you revoke it or when its owner is removed from `Auth:AllowedEmails`. With auth off, the API is as open as the rest of the app and needs no token.

| Endpoint            | Method | Description                                                                  |
| ------------------- | ------ | ---------------------------------------------------------------------------- |
| `/api/v1/me`        | GET    | Checks the server address and token; returns `authEnabled`, `email`, `tokenName` |
| `/api/v1/intents`   | GET    | Lists the writing modes (`intent`, `label`, `description`)                   |
| `/api/v1/feedback`  | POST   | Runs the agents on the text and returns suggestions                          |

`POST /api/v1/feedback` takes:

```json
{
  "text": "Hi Sam, I checked teh numbers and they look fine.",
  "intent": "email",
  "instructions": ["Keep it short", "Is Q3 the right quarter?"],
  "page": { "url": "https://mail.example.com/compose", "title": "Compose", "text": "Sam wrote: can you check the Q3 numbers?" },
  "dismissed": [{ "type": "Style", "summary": "Add a greeting", "details": "", "applied": false }],
  "maxItems": 5
}
```

Only `text` is required. `intent` is a writing mode name, matched case-insensitively with or without dashes (`Email`, `social-media-post`); it defaults to `BlogPost`. `instructions` play the role of the editor's meta instructions, including URL fetching and the answering agent. `page` is what the extension sees in the browser, so it works for pages behind a login that the server could not fetch; its text is trimmed to 8,000 characters. Send `dismissed` (and applied) suggestions back so they aren't repeated.

The response is `{ "items": [ … ] }`, where each item has `id`, `type` (`FactCheck`, `Style`, `Structure`, `Terminology`, `General` or `Answer`), `summary`, `details`, `importance`, `sourceAgent`, `originalText`, `replacementText` and an optional `span` (`start`, `length` in the text as sent). Apply a suggestion by replacing `originalText` with `replacementText`.

Errors are [problem details](https://www.rfc-editor.org/rfc/rfc9457) JSON: `400` with per-field `errors` for a bad request, `401` for a missing or invalid token, `413` for a body over 1 MB, and `429` with `Retry-After` when the rate limit is hit. Limits: text up to 50,000 characters, up to 20 instructions of 2,000 characters each, up to 50 dismissed suggestions, `maxItems` 1–20.

The [browser extension](extension/README.md) in this repository is the reference client. A browser extension should call the API from its background script or side panel, which may make cross-origin requests to the hosts it has permission for. Content scripts are bound by the page's CORS rules, and the API sends no CORS headers.

## Docker Deployment

### Quick start (Docker Compose)

1. Copy `.env.example` to `.env` and fill in your API keys:

   ```bash
   cp .env.example .env
   # edit .env — set LLM__ApiKey and Tavily__ApiKey
   ```

2. Build and start:

   ```bash
   docker compose up -d --build
   ```

3. Open `http://localhost:8321` (or whatever `PORT` you set in `.env`).

Posts are stored in a named Docker volume (`postia-data`). Data Protection keys and API tokens (`api-tokens.json`) are persisted in a separate volume (`postia-keys`) so antiforgery tokens and API tokens survive container restarts.

### Synology NAS (Container Manager)

Build the image locally, push or export it, then import through Container Manager. Use the same environment variables as in `.env.example`. Mount two volumes: one for `/data/posts` and one for `/data/keys`.

Behind a reverse proxy such as Nginx Proxy Manager, turn on WebSocket support (the editor needs it) and raise the read timeout to about 180 seconds for the API. See [Reverse proxy](docs/ARCHITECTURE.md#reverse-proxy--synology) for the full list.

### Systemd service (bare-metal / VPS)

See `deploy/postia.service` and `deploy/postia.env.example` for a ready-to-use systemd unit. Basic setup:

```bash
# Publish the app
dotnet publish src/Postia.Web/Postia.Web -c Release -o /opt/postia

# Create service user and directories
useradd -r -s /bin/false postia
mkdir -p /var/lib/postia/posts /var/lib/postia/keys
chown -R postia:postia /var/lib/postia /opt/postia

# Install config
cp deploy/postia.env.example /etc/postia/postia.env
# edit /etc/postia/postia.env

# Install and enable the service
cp deploy/postia.service /etc/systemd/system/postia.service
systemctl daemon-reload && systemctl enable --now postia
```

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
