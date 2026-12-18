# Postia Architecture

## Overview

Postia is a three-tier Blazor Web Application with AI agent orchestration for interactive blog post writing assistance.

```
┌──────────────────────────────────────────────────────────┐
│                     Blazor Web App                        │
│  ┌──────────────┬───────────────┬──────────────────────┐ │
│  │  EasyMDE     │ Feedback      │ Meta Instructions     │ │
│  │  Editor      │ Panel         │ Panel                 │ │
│  │  (JS interop)│ (ranked list) │ (chat-like)           │ │
│  └──────────────┴───────────────┴──────────────────────┘ │
│                         │                                 │
│              ┌──────────┴──────────┐                      │
│              │ AgentOrchestration  │                      │
│              │    Service          │                      │
│              └──────────┬──────────┘                      │
│    ┌────────┬───────┬───┼───┬───────┬────────┐            │
│    ▼        ▼       ▼   ▼   ▼       ▼        ▼            │
│ FactCheck Style Structure Term. General  Answering        │
│  Agent   Agent   Agent  Agent  Agent     Agent            │
│    │                                       │              │
│    ▼                                       ▼              │
│ Tavily Search                      URL Content Fetch      │
│                                                           │
│              ┌──────────────────────┐                     │
│              │ FilePostSessionService│                    │
│              └──────────┬───────────┘                     │
│                         ▼                                 │
│                   JSON Files                              │
└──────────────────────────────────────────────────────────┘
```

## Project Structure

### Postia.Core

Domain models and persistence. No external dependencies beyond the BCL.

- **Models/**: `PostSession`, `FeedbackItem`, `MetaMessage`, `TextSpan`, `UserPreferences`, `ApiToken`, enums (`FeedbackType`, `FeedbackStatus`)
- **Services/**: `IPostSessionService`, `ISearchService`, `FilePostSessionService`, `SearchResult`, `IApiTokenStore`, `FileApiTokenStore` (API tokens as SHA-256 hashes in one JSON file)

### Postia.Agents

AI agent definitions and orchestration using Microsoft Agent Framework.

- **Agents/**: System prompt constants for each specialized agent (FactCheck, Style, Structure, Terminology, General, Answer)
- **Services/**: `AgentOrchestrationService`, `TavilySearchService`, `IAgentOrchestrationService`
- **Tools/**: `TavilySearchTool` (wraps search as an `AIFunction`)
- **AgentContext.cs**: Immutable context record passed to all agents — includes `MarkupContent`, `ActiveMetaMessages`, `DismissedFeedback`, `UserPreferences`, `ReferencedContent`, `Questions`
- **AgentFeedbackOutput.cs**: Structured output schema for agent responses — includes `OriginalText` / `ReplacementText` for apply-able suggestions
- **AgentPromptBuilder.cs**: Builds per-agent user prompt with context sections (instructions, referenced URLs, questions, dismissed history, post content)

### Postia.Web

Blazor Web App with Interactive Server rendering for the editor.

- **Components/Pages/**: `Home.razor` (post listing/creation with writing mode selector), `Editor.razor` (three-pane editor)
- **Components/Pages/**: `PostEditor.razor`, `FeedbackPanel.razor`, `MetaChatPanel.razor`
- **Components/Pages/**: `ApiTokens.razor` (`/settings/api-tokens`: create and revoke API tokens)
- **Api/**: the `/api/v1` JSON endpoints (`ApiEndpoints`), the bearer-token authentication handler, `AccessSettings` (auth switch and email allowlist) and the API's problem-JSON error handler
- **wwwroot/js/**: EasyMDE JS interop module

## Agent System

### Orchestration Pattern

The `AgentOrchestrationService` creates `ChatClientAgent` instances for each enabled agent type and runs them concurrently using `Task.WhenAll`. Each agent uses `RunAsync<AgentFeedbackOutput>()` for structured JSON output.

### Agent Types

| Agent       | FeedbackType | Tools         | Focus                                    |
| ----------- | ------------ | ------------- | ---------------------------------------- |
| FactCheck   | FactCheck    | Tavily search | Factual accuracy                         |
| Style       | Style        | None          | Clarity, tone, concision                 |
| Structure   | Structure    | None          | Organization, flow                       |
| Terminology | Terminology  | None          | Term consistency                         |
| General     | General      | None          | Overall improvements                     |
| Answering   | Answer       | None          | Answers author questions from meta panel |

### Agent Context

Each agent receives:

- The full Markdown content
- Active meta instructions (user guidance), also injected into each agent's system prompt
- Per-agent dismissed feedback history (only items of the same `FeedbackType`)
- User preferences (which agents/types are enabled)
- Referenced content fetched from URLs found in meta messages, plus content the caller already has (the API passes the text of the page the browser extension runs on; URLs provided this way are not fetched again)
- Active meta messages exposed as "Author Messages" for the Answering agent (other agents receive them as system-prompt directives)

### Dismissed Feedback & Re-suggestion

Feedback items have a lifecycle controlled by `FeedbackStatus`:

- **Active**: Currently displayed to the user
- **Dismissed**: User explicitly dismissed via the X button — permanently suppressed
- **Applied**: User applied the replacement — permanently suppressed
- **Resolved**: Marked as resolved

When the user requests new feedback, all `Active` items are removed (not dismissed). Only items explicitly `Dismissed` or `Applied` by the user are sent as "do not repeat" context to agents. This means suggestions that were merely replaced by a new batch remain eligible for re-suggestion if conditions change (e.g., a meta instruction is removed).

Dismissed items are deduplicated by normalized summary and capped at 20 per agent type.

### Blockquote Protection

Agents are instructed (via system prompt suffix and output format rules) never to suggest changes to blockquoted text (lines starting with `>`).

### URL Content Fetching

When meta messages contain URLs, the orchestration service extracts them and fetches HTML content via `IHttpClientFactory`. Extraction uses a layered strategy:

1. `<title>` tag
2. `og:description` / `twitter:description` meta tags
3. Standard `<meta name="description">` fallback
4. **Body text fallback**: when meta tags yield fewer than 100 characters, scripts/styles are stripped and visible body text is extracted (capped at 3 000 chars)

This ensures content is retrieved even from sites that rely on JavaScript rendering with minimal static meta tags. Fetched content is passed to all agents as `ReferencedContent` context.

### Answering Agent

Whenever there are any active meta messages, an Answering agent is dynamically added to the agent pool. It handles:

- **Questions** — meta messages ending with `?`
- **Verification tasks** — e.g., "Check the address", "Confirm the date"
- **Research requests** — e.g., "Find the official name"
- **Any other instruction** that warrants a concrete response

The agent uses a dedicated prompt path: it receives meta messages framed as "Author Messages — Evaluate and Respond" (not as directives to obey), skips the system-prompt meta injection applied to other agents, and uses a separate `AnswerOutputFormatInstructions` that encourages responses rather than suppressing them. Answer-type feedback items bypass the dismissed filter.

## Data Flow

1. User writes in EasyMDE editor
2. After 1.5s debounce, content saved to JSON file
3. User clicks "Get Feedback"
4. `AgentOrchestrationService` extracts URLs from meta messages and fetches content
5. Agents are built based on user preferences; if any active meta messages exist, the Answering agent is added
6. Meta instructions injected into each non-Answer agent's system prompt; blockquote protection injected into all agents
7. All agents run concurrently against the LLM
8. Results merged, ranked by importance, limited to `MaxFeedbackItems`
9. Feedback displayed in the panel — dismissible, filterable, and with Apply buttons for replacements

### Apply Replacement Flow

1. Agents produce `OriginalText` / `ReplacementText` pairs for concrete edit suggestions
2. FeedbackPanel shows an Apply button when `HasReplacement` is true
3. Clicking Apply calls `PostEditor.ApplyReplacementAsync()` via JS interop to replace text in the editor
4. The feedback item is marked as `Applied` and persisted

### API Feedback Flow

`POST /api/v1/feedback` (see the README for the request and response) builds an in-memory `PostSession` from the request and calls the same `RequestFeedbackAsync` as the editor. Nothing is saved:

1. The request is validated first; the orchestrator, and with it the LLM clients, is only resolved afterwards
2. `instructions` become active meta messages, `dismissed` become `Dismissed` / `Applied` feedback items
3. `page` (URL, title, rendered text trimmed to 8 000 chars) is passed as provided content, keyed by its URL
4. The returned items are mapped to DTOs with string enum values

The endpoint is rate-limited per token (`Api:FeedbackRequestsPerMinute`, fixed one-minute window) and accepts bodies up to 1 MB. API requests skip the HTML status-code pages and the `/Error` page: errors come back as problem JSON.

### Browser Extension

`extension/` holds a Manifest V3 extension for Chrome (side panel) and Firefox (sidebar), built from one source by `extension/build.mjs`. It holds no site access at install time:

1. Clicking the toolbar button (or the shortcut) opens the panel and grants `activeTab` for that tab
2. **Get feedback** injects `captureDraft` into the page: it finds the focused text field or `contenteditable` editor (through same-origin frames and shadow roots), or else the selection, and the text around it
3. The panel posts that to `/api/v1/feedback` with the token from the settings page; the server's address is an optional host permission granted in the settings page
4. **Apply** injects `applySuggestion`, which replaces `originalText` in the same field via `execCommand('insertText')`, so the page's editor sees a normal edit
5. Applied and dismissed suggestions are kept per draft (page URL) and sent back with the next request

See `extension/README.md` for installing, permissions and tests.

### Auto-Create Posts

Navigating to `/p/{new-slug}` automatically creates a blank post if one doesn't exist, enabling quick post creation from the URL bar.

## Deployment

### Docker

The multi-stage `Dockerfile` builds in the SDK image and copies only the publish output into the slim `aspnet:10.0` runtime image.

**Critical:** `dotnet publish` must **not** use `--no-restore` even when a preceding `dotnet restore` layer exists. `Microsoft.AspNetCore.App.Internal.Assets` is a framework pack resolved by `ProcessFrameworkReferences` during the build phase — not a regular NuGet package. `--no-restore` skips this phase, so the pack is never downloaded and `blazor.web.js` is never staged into the publish output. Without `blazor.web.js` the Blazor circuit never attaches, causing interactive forms to fall back to plain HTML `POST` which hits antiforgery middleware and returns 400.

Two Docker volumes are required:

| Volume        | Mount path    | Purpose                                                            |
| ------------- | ------------- | ------------------------------------------------------------------ |
| `postia-data` | `/data/posts` | Post JSON files                                                    |
| `postia-keys` | `/data/keys`  | ASP.NET Data Protection keys (antiforgery tokens survive restarts) and API tokens (`api-tokens.json`) |

Environment variables (`docker-compose.yml` reads them from `.env`):

| Variable                       | Purpose                                                              |
| ------------------------------ | -------------------------------------------------------------------- |
| `LLM__ApiKey`                  | OpenAI / Azure OpenAI key                                            |
| `LLM__Provider`                | `OpenAI` (default) or `AzureOpenAI`                                  |
| `LLM__Model`                   | Model name / deployment name                                         |
| `LLM__Endpoint`                | Azure OpenAI endpoint                                                |
| `Tavily__ApiKey`               | Tavily search key                                                    |
| `PORT`                         | Host port to forward to container port 8080                          |
| `Auth__Enabled`                | `true` to enable Google OAuth gate                                   |
| `Auth__Google__ClientId`       | Google OAuth client ID                                               |
| `Auth__Google__ClientSecret`   | Google OAuth client secret                                           |
| `Auth__AllowedEmails__0`       | First allowed email (repeat for more)                                |
| `Auth__AllowedBaseUrls__0`     | First base URL registered in Google Console (repeat for more)        |
| `Api__FeedbackRequestsPerMinute` | Feedback API calls allowed per token per minute (default 10)       |

### Reverse proxy / Synology

The app calls `UseForwardedHeaders` with all known-network restrictions cleared, so it correctly reads `X-Forwarded-For` / `X-Forwarded-Proto` from any upstream proxy without IP allow-listing.

Antiforgery cookies are configured with `SecurePolicy = SameAsRequest` and `SameSite = Lax` so they work over plain HTTP in LAN environments where HTTPS termination happens at the proxy.

Proxy settings that matter (named as in Nginx Proxy Manager; the nginx directives are the same elsewhere):

- **WebSocket support on.** The editor's Blazor circuit runs over a WebSocket.
- **A longer read timeout for the API.** `POST /api/v1/feedback` is one HTTP request that waits for every agent, web searches and the judge included. Nginx Proxy Manager cuts requests off after 90 s, which a long text with fact-checking can exceed (the client then sees a 504). In the proxy host's **Advanced** tab:

  ```nginx
  proxy_read_timeout 180s;
  proxy_send_timeout 180s;
  ```

- **No basic-auth access list in front of `/api`.** It uses the same `Authorization` header as API tokens, and the browser extension can't send it. Protect the API with Postia's own sign-in (`Auth:Enabled`), which makes every API call need a token.
- **Force SSL, and HSTS if the hostname will stay HTTPS-only.** API tokens travel in a header. HSTS is sticky: browsers refuse plain HTTP for that hostname for as long as the header says.
- **A stable upstream name.** Point the proxy at a fixed container name (for example `--name postia`) rather than a generated one, so redeploys don't break it.
- No CORS headers and no larger body limit are needed: the extension calls the API with its host permission, and the API caps bodies at 1 MB itself.

### Systemd (bare-metal)

See `deploy/postia.service` for a hardened systemd unit (no new privileges, private tmp). Configuration is read from an `EnvironmentFile` at `/etc/postia/postia.env`.

## Access Control

Google OAuth access control is an optional gate that restricts the entire application to a configurable allowlist of Google email addresses.

### How it works

- Controlled by `Auth:Enabled` (`false` by default — no auth required).
- When enabled, all Blazor pages carrying `[Authorize]` challenge unauthenticated visitors.
- The cookie authentication handler's `OnRedirectToLogin` override sends them straight to `/auth/google` (bypassing the default `/Account/Login` path that would 404).
- After Google completes the OAuth flow, `OnTicketReceived` checks the returned email (whitespace-trimmed, case-insensitive) against `Auth:AllowedEmails`. Non-listed accounts are redirected to `/access-denied?email=<address>`, which shows the specific denied email and a "Try a different account" link.
- Authenticated, allowed users get a persistent auth cookie (`postia.auth`) and the header shows their name and a sign-out button.

### Multi-domain OAuth (`Auth:AllowedBaseUrls`)

When `Auth:AllowedBaseUrls` is set, Postia overrides `redirect_uri` in the Google OAuth redirect to match the base URL the user is currently accessing the app from. This lets you register multiple base URLs in Google Console (e.g. `http://local-postia.example.com:8321/signin-google` and `http://postia.example.com/signin-google`) and have them all work simultaneously without reconfiguring anything.

If the incoming request base doesn't match any allowlisted URL, the first entry is used as a fallback. If `AllowedBaseUrls` is empty, the default ASP.NET Core redirect_uri construction is used.

### API tokens

The `/api/v1` endpoints use their own authentication scheme (`ApiToken`) and never accept the auth cookie, so a page on another site can't use a signed-in browser to call them.

- Signed-in users create and revoke tokens at `/settings/api-tokens` (linked as **API tokens** in the header). A token is `postia_` followed by 32 random bytes in base64url; it is shown once.
- `FileApiTokenStore` keeps each token's SHA-256 hash, name, owner email, prefix and created / last-used times in `{Postia:KeysFolder}/api-tokens.json`. Last-used is written at most every 5 minutes per token.
- `ApiTokenAuthenticationHandler` reads `Authorization: Bearer …`, looks the hash up, and also checks that the owner is still in `Auth:AllowedEmails`. Failures return `401` problem JSON with `WWW-Authenticate: Bearer`.
- With `Auth:Enabled` off the `Api` policy allows everyone, matching the pages; the token page then explains that no token is needed.

### Key endpoints

| Endpoint                   | Method | Description                                   |
| -------------------------- | ------ | --------------------------------------------- |
| `/auth/google?returnUrl=…` | GET    | Initiates Google OAuth challenge              |
| `/signin-google`           | GET    | Google OAuth callback (handled automatically) |
| `/auth/logout`             | POST   | Signs out and redirects to `/`                |
| `/access-denied`           | GET    | Shown when email is not in allowlist          |
| `/settings/api-tokens`     | GET    | Create and revoke API tokens                  |
| `/api/v1/*`                | —      | JSON API, bearer token when auth is on        |

### Configuration

```json
"Auth": {
  "Enabled": true,
  "AllowedEmails": ["alice@gmail.com", "bob@example.com"],
  "AllowedBaseUrls": ["http://postia.example.com", "http://local-postia.example.com:8321"],
  "Google": {
    "ClientId": "…",
    "ClientSecret": "…"
  }
}
```

For Docker/systemd deployments use the double-underscore env var form: `Auth__Enabled`, `Auth__AllowedEmails__0`, `Auth__AllowedBaseUrls__0`, `Auth__Google__ClientId`, `Auth__Google__ClientSecret`.
