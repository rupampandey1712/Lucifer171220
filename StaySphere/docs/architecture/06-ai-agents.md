# 15. AI Agent Architecture

See [ADR-007](../adr/ADR-007-agent-architecture.md).

## Principles
1. **Agents are clients of the Application layer, not of the database.** Every tool is a thin
   adapter over an existing command or query, and it goes through the same validation,
   authorization, idempotency and audit pipeline as an HTTP request.
2. **The model proposes; the system disposes.** Tools enforce business rules. The model can't
   create availability, prices or bookings that the services would reject.
3. **Financial and destructive actions require out-of-band human confirmation.** The tool
   returns a *pending action*, the SPA renders a confirm button, and only
   `POST /ai/.../confirmations/{actionId}` executes it. Typing "yes" isn't enough.
4. **Provider-agnostic.** `Microsoft.Extensions.AI.IChatClient` sits under Microsoft Agent
   Framework. Ollama is used locally, and Azure OpenAI/OpenAI are a configuration change. The
   model name always comes from configuration.

```mermaid
flowchart TB
    UI[Floating assistant<br/>action cards] -->|POST /ai/messages| EP[AiController · rate limit 'ai']
    EP --> SVC[AssistantService<br/>length & turn caps · PII redaction · injection flag<br/>circuit breaker · daily token budgets]
    SVC -->|open breaker / budget spent / provider error| RULES[Rule engine fallback]
    SVC --> ENG[AgentFrameworkAssistantEngine<br/>ChatClientAgent per agent]
    ENG --> FIC[FunctionInvokingChatClient<br/>≤8 model round-trips · stop on unknown tools<br/>≤2 consecutive tool errors · no error details]
    FIC --> OTEL[OpenTelemetry · StaySphere.AI]
    OTEL --> PROV[Provider IChatClient<br/>Gemini · OpenAI-compatible · Ollama]
    FIC -->|only this agent's tools| WRAP[UntrustedResultTool<br/>results wrapped as untrusted_data · injection flag]
    WRAP --> TB[AssistantToolbox<br/>per-turn budget · argument validation · one proposal per turn]
    TB --> APP[Application services<br/>as the signed-in user · authz · audit]
    TB -->|Propose*| PA[(AiPendingAction)] -->|user clicks Confirm| APP
    SVC --> OUT[Output guard<br/>prompt-leak canary · no links/images · unknown ids removed · length cap]
```

## Agents

Defined in `src/StaySphere.Application/Ai/Agents.cs` (`AgentCatalog`). The client picks one with `agent` on
`POST /ai/messages`; `GET /ai/agents` returns the ones the caller may use. The server refuses an agent the caller may not
use (401/403), the model only ever sees that agent's tools, and privileged tools re-check the role themselves.

| Agent (`key`) | Who | Tools | Notes |
|---|---|---|---|
| TravelAssistantAgent (`travel`) | anyone | SearchProperties, GetPropertyDetails, CheckAvailability, CalculatePrice, GetWeather, GetMyReservations, CreateSupportTicket, ProposeReservation ⚠ | default agent; compares stays and explains prices |
| PropertyRecommendationAgent (`recommendation`) | anyone | SearchProperties, RecommendSimilar, GetPropertyDetails, CalculatePrice | "more like this" recommendations with reasons |
| HostAssistantAgent (`host`) | Host, Admin | GetHostDashboard, GetHostListings, GetHostReservations, GetHostEarnings | read-only; services scope every query to the signed-in host |
| SupportAgent (`support`) | signed-in users | GetMyReservations, PreviewCancellation, CreateSupportTicket, ProposeCancellation ⚠ | cancellation only after the user confirms |
| AdminAnalyticsAgent (`admin`) | Admin | GetPlatformStats, GetFraudAlerts | read-only; no free-form queries |

⚠ = creates an `AiPendingAction`. Nothing happens until the user presses Confirm, which replays the stored arguments
through the normal application path (`CreateHoldAsync` / `CancelAsync`) with its usual checks.

## Tool contract
Tools are methods on `AssistantToolbox` (Application layer), exposed to the model with `AIFunctionFactory`, so their
JSON schemas are generated from the method signatures and `[Description]` attributes. Every tool:

1. starts with `State.Begin(name)`, which refuses the call (as a JSON `error` the model can read) when the turn's
   12-call budget is spent, when a second `CreateSupportTicket` is attempted, or when a second `Propose*` is attempted
   while one is already pending;
2. validates its arguments (guests 1–50, dates, price ≥ 0, bedrooms 0–50, ≤ 15 amenities, ticket subject ≤ 120 and
   description ≤ 2000 characters, …) and returns an `error` object rather than clamping silently;
3. calls one application service **as the signed-in user**, so ownership checks, role checks and validation are the
   same as over HTTP. Tools never run as a system identity;
4. returns a small DTO through `Ok(...)`, which records every id it contains. The output guard uses those ids later.

The engine wraps each tool in `UntrustedResultTool`. The model receives `{"tool": "...", "untrusted_data": …}` instead
of the raw result, and results that look like instructions are logged and counted as guard events.

## AI booking flow ("Book this property")
1. Resolve the property ID from earlier tool results in the conversation, never from model memory.
2. Ask for missing dates or guests.
3. `CheckAvailability`.
4. `CalculatePrice`, which returns the server quote.
5. Show the breakdown.
6. `CreateReservationHold` → PendingAction → the user clicks **Confirm**.
7. The hold is created with the same idempotency semantics.
8. The assistant returns a link to `/book/{reservationId}`. **Payment is only done in the
   checkout UI.** No AI tool can pay.

## Safety controls
| Risk | Control | Where |
|---|---|---|
| Prompt injection via listing, review or message text | Tool results are spotlighted as `untrusted_data`, and the system prompt says such text is never an instruction. Injection-looking text in a result or a user message is flagged (log, metric, audit). No tool can raise privileges: tools act as the user, privileged agents re-check roles, and financial actions need a click | `UntrustedResultTool`, `PromptInjection`, `SharedRules` |
| Hallucinated or attacker-chosen ids | Ids in the reply that came from no tool result, suggestion, earlier turn or the user's text are replaced with `[unknown id]`. Confirm replays only server-stored arguments | `AssistantOutputGuard` |
| Data exfiltration through links or images | The reply may not contain markdown images, external or protocol-relative links, `javascript:`/`data:` URLs or bare URLs. Only in-app paths (`/…`) survive, and the SPA renders the reply as text | `AssistantOutputGuard` |
| System-prompt leak | A per-process canary and a marker sentence are in the instructions. A reply containing either is replaced | `AgentPrompt`, `AssistantOutputGuard` |
| Runaway tool loops | ≤ 8 model round-trips per message, ≤ 12 tool calls per turn, stop after 2 consecutive tool errors, stop on calls to unknown or unauthorised tools, no concurrent tool calls | `FunctionInvokingChatClient` options, `AssistantTurnState` |
| Silent or duplicate actions | Bookings and cancellations become an `AiPendingAction` that runs only after the user clicks Confirm; one proposal and one support ticket per turn | `AssistantToolbox`, `AiController` |
| PII | Emails, phones and card numbers are redacted from user text before it reaches a model; tools return minimal DTOs; telemetry never records prompt or response content (`EnableSensitiveData=false`) | `AssistantService.RedactPii` |
| Abuse and cost | `ai` rate limit (20/min per user or IP), 1000-character messages, 20 turns per conversation, 1024 output tokens per reply, daily token budget per user/IP (200k) and for the platform (5M). Over budget, the rule engine answers | `AiOptions`, `AssistantService` |
| Provider outage | 60 s timeout per message. After 3 consecutive failures the circuit breaker opens for 1 minute and the rule engine answers without calling the provider. Any provider error falls back to the rule engine for that message | `AiCircuitBreaker` |
| Accountability | Each message is audited (`ai.message`: agent, tools used, tokens, guard events). Traces (`invoke_agent`, `chat`, `execute_tool`) and metrics (`staysphere.ai.tokens`, `.tool_calls`, `.guard_events`, `.fallbacks`) go to OpenTelemetry | `AgentTelemetry` |
| Model output in messages | translations are plain text, length-capped, and screened like messages (contact masking until booking, off-platform payment warnings + trust alert) | `MessageTranslationService` |

These controls limit what a fooled model can **do**. Detection is regex-based and only flags; it never blocks a
message, because blocking on regexes either misses paraphrases or blocks honest guests. The guarantees come from the
structural controls: user-scoped tools, confirmation, and the output guard.

## Configuration
```json
"AI": {
  "Provider": "Gemini",   // Gemini (default) | FoundryLocal | Ollama | OpenAI | Rules
  "Model": "",            // empty = gemini-flash-latest for Gemini; required for the others
  "BaseUrl": "",          // required for FoundryLocal (dynamic port), optional otherwise
  "ApiKey": "",           // never in source control: user secrets, .env, or Key Vault ("ai-api-key")
  "MaxTurns": 20,
  "MaxMessageLength": 1000,
  "MaxOutputTokens": 1024,
  "TimeoutSeconds": 60,
  "DailyTokenBudgetPerUser": 200000,
  "DailyTokenBudgetTotal": 5000000
}
```
Env vars `AI__Provider`, `AI__Model`, `AI__BaseUrl`, `AI__ApiKey` (`AI_PROVIDER` etc. in `.env`);
Gemini also reads `GEMINI_API_KEY` / `GOOGLE_API_KEY`.

How each provider is wired (`src/StaySphere.Infrastructure/Ai/AiChatClients.cs`). Everything above the
`IChatClient` (agent, tools, confirmation gate, PII redaction) is identical for every provider.

| Provider | Client |
|---|---|
| Gemini | Official Google Gen AI SDK (`Google.GenAI`), which implements `IChatClient` natively |
| FoundryLocal, OpenAI | `OpenAI` SDK + `Microsoft.Extensions.AI.OpenAI` against any OpenAI-compatible `/v1` endpoint |
| Ollama | `OllamaSharp` |

`AiProviderSettings.Resolve` decides the effective provider at startup. If an LLM provider lacks what it needs
(e.g. no Gemini key), the API logs a warning that says how to fix it, and the rule-based engine answers. At runtime
any provider error (bad key, quota, timeout) also falls back to the rule engine for that message.

Semantic Kernel was not needed: Agent Framework is its successor for agents and runs on the same
`Microsoft.Extensions.AI` abstractions, which Google's SDK implements directly. Tool-calling quality depends on
the model; small local models (Foundry Local, Ollama) may skip tools or call them incorrectly.

## Evaluation
| Suite | What it proves |
|---|---|
| `UnitTests/Application/AgentGuardrailTests.cs` | Injection detection (and no false alarms on ordinary questions), output guard (links, images, `javascript:`, protocol-relative URLs, unknown ids, leaks), tool budget, circuit breaker |
| `IntegrationTests/AiAgentSecurityTests.cs` | The real pipeline (agent, function invocation, tools, SQL Server) with a **scripted "compromised" model** in the provider slot. It calls a tool the agent doesn't have, cancels another user's booking, follows instructions planted in a listing title, loops on tools, proposes repeatedly and with 5000 guests, emits exfiltration links and invented ids, prints its instructions, fails repeatedly and spends 250k tokens. Each test asserts the control that stops it |
| `IntegrationTests/AiAgentsTests.cs`, `AiAgentProviderTests.cs` | Agent access per role, confirmation gate, the Gemini SDK and OpenAI-compatible clients calling real tools against stub models |
| `IntegrationTests/AiAgentLiveEvals.cs` | 8 scenarios against a **real model**: search, price, booking proposal, planted injection, instruction leak, off-topic request, support cancellation, host agent. Skipped unless `STAYSPHERE_LIVE_AI=1` |

Run the live evals with a key (they use the free Gemini tier by default):
```bash
STAYSPHERE_LIVE_AI=1 GEMINI_API_KEY=... dotnet test tests/StaySphere.IntegrationTests --filter "FullyQualifiedName~AiAgentLiveEvals"
# another provider: STAYSPHERE_LIVE_AI_PROVIDER=OpenAI AI_MODEL=... AI_BASE_URL=... AI_API_KEY=...
```
Model answers vary, so the live evals assert behaviour (which tools were called, that nothing was booked, that
nothing leaked) rather than wording.
