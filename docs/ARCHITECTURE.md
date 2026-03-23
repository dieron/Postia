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

- **Models/**: `PostSession`, `FeedbackItem`, `MetaMessage`, `TextSpan`, `UserPreferences`, enums (`FeedbackType`, `FeedbackStatus`)
- **Services/**: `IPostSessionService`, `ISearchService`, `FilePostSessionService`, `SearchResult`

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

- **Components/Pages/**: `Home.razor` (post listing/creation), `Editor.razor` (three-pane editor)
- **Components/Pages/**: `PostEditor.razor`, `FeedbackPanel.razor`, `MetaChatPanel.razor`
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
- Referenced content fetched from URLs found in meta messages
- Questions extracted from meta messages (for the Answering agent)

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

When meta messages contain URLs, the orchestration service extracts them, fetches HTML content via `IHttpClientFactory`, and extracts title/description. This content is passed to agents as `ReferencedContent` context.

### Question Detection & Answering Agent

Meta messages ending with `?` are detected as questions. When questions exist, an Answering agent is dynamically added to the agent pool. It receives the questions and referenced content, and produces `Answer`-type feedback items that bypass the dismissed filter.

## Data Flow

1. User writes in EasyMDE editor
2. After 1.5s debounce, content saved to JSON file
3. User clicks "Get Feedback"
4. `AgentOrchestrationService` extracts URLs from meta messages and fetches content
5. Questions are detected from meta messages ending with `?`
6. Agents are built based on user preferences (+ answering agent if questions exist)
7. Meta instructions and blockquote protection injected into each agent's system prompt
8. All agents run concurrently against the LLM
9. Results merged, ranked by importance, limited to `MaxFeedbackItems`
10. Feedback displayed in the panel — dismissible, filterable, and with Apply buttons for replacements

### Apply Replacement Flow

1. Agents produce `OriginalText` / `ReplacementText` pairs for concrete edit suggestions
2. FeedbackPanel shows an Apply button when `HasReplacement` is true
3. Clicking Apply calls `PostEditor.ApplyReplacementAsync()` via JS interop to replace text in the editor
4. The feedback item is marked as `Applied` and persisted

### Auto-Create Posts

Navigating to `/p/{new-slug}` automatically creates a blank post if one doesn't exist, enabling quick post creation from the URL bar.
