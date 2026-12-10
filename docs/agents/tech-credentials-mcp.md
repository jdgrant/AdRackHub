# AdRackHub tech, credentials, and MCP

Reference for an agent working in this repo. This file names hosts, files, and environment variables. It does not contain secret values. Do not copy passwords, API keys, or tokens into chat, commits, prompts, or new files. Say which variable or file to set.

## Stack

- .NET 8 / ASP.NET Core MVC, out-of-process hosting
- Entity Framework Core 8, SQL Server
- ASP.NET Core Identity (cookie, 8-hour sliding session)
- Bootstrap 5
- QuestPDF and PDFsharp for contracts, invoices, labels, rate sheets
- Google Sheets API for route stop sync
- Wave GraphQL for customers and invoices
- Mailgun for invoice email
- DataForSEO for geocoding and prospect hotel discovery
- ModelContextProtocol.AspNetCore 2.2 for the in-app MCP server

Local URL: `http://localhost:5281` (`Properties/launchSettings.json`, `ASPNETCORE_ENVIRONMENT=Development`).

Production URL: `https://hub.ad-rack.net` (`Wave:PublicBaseUrl`).

## Hosts

| What | Where |
| --- | --- |
| Web app | site4now. FTP host `win8120.site4now.net`, FTP user `adrackhub`. Override with `ADRACKHUB_FTP_HOST` and `ADRACKHUB_FTP_USER`. |
| FTP password | `ADRACKHUB_FTP_PASSWORD` only. Never hardcode it. |
| SQL Server | `SQL8002.site4now.net`, database `db_a8c24d_adrackhub`. Connection string key: `ConnectionStrings:DefaultConnection`. |
| Wave GraphQL | `https://gql.waveapps.com/graphql/public` |
| Wave OAuth | Authorize `https://api.waveapps.com/oauth2/authorize/`, token `https://api.waveapps.com/oauth2/token/` |
| Mailgun | API `https://api.mailgun.net`, SMTP `smtp.mailgun.org:587`, domain `ad-rack.net`, from `billing@ad-rack.net` |

Seed admin email in config: `Seed:AdminEmail` = `jon@ad-rack.net`. The password is not in git. Set it through Identity in the app.

## Where settings live

Config loads `appsettings.json`, then `appsettings.{Environment}.json`, then optional `appsettings.{Environment}.local.json`.

| File | Git | Use |
| --- | --- | --- |
| `src/AdRackHub/appsettings.json` | Tracked | Defaults and empty secret fields. Do not put new secrets here. Do not paste values from this file into a prompt. |
| `src/AdRackHub/appsettings.Development.json` | Tracked | Dev-only non-secrets. Deploy does not upload it. |
| `src/AdRackHub/appsettings.Development.local.json` | Ignored | Local Mailgun key, agent API key, DataForSEO login, and anything else that must not ship. |
| `src/AdRackHub/appsettings.Production.json` | Ignored | Lives on the server. Deploy never overwrites it. |
| `src/AdRackHub/google-service-account.json` | Ignored | Google Sheets service account. Path setting: `GoogleSheets:ServiceAccountJsonPath`. |
| `src/AdRackHub/App_Data/wave-poc-oauth.json` | Ignored | Wave session tokens on that machine. |
| `src/AdRackHub/App_Data/mcp-oauth-store.json` | Ignored | MCP OAuth clients, codes, and refresh tokens. |

Publish already excludes `appsettings.Production.json`, `appsettings.*.local.json`, `appsettings.Development.json`, upload folders, and `wave-poc-oauth.json`.

## Secret keys and environment variables

Leave the value empty in tracked JSON. Set it in a gitignored file or the environment.

| Setting | Environment fallback | What it unlocks |
| --- | --- | --- |
| `ConnectionStrings:DefaultConnection` | Standard ASP.NET env form `ConnectionStrings__DefaultConnection` | SQL Server |
| `Wave:AccessToken` | — | Static Wave token if used. Prefer the OAuth session in `wave-poc-oauth.json` after an admin connects on the Billing page. |
| `Wave:ClientId`, `Wave:ClientSecret` | — | Wave OAuth app |
| `Wave:BusinessId` | — | Wave business |
| `WaveSync:InboundWebhookSecret` | — | Inbound Wave webhook |
| `Mailgun:ApiKey` | `MAILGUN_API_KEY`, then `ADRACKHUB_MAILGUN_API_KEY` | Invoice email. Tracked file stays empty. Refresh production with `scripts/publish-production-secrets.py`. |
| `Mailgun:SmtpUser` | — | `billing@ad-rack.net` |
| `DataForSEO:Login`, `DataForSEO:Password` | — | Geocoding and hotel discovery |
| `GoogleSheets:SpreadsheetId` | — | Route sheet workbook |
| `AgentApi:ApiKey` | `AgentApi__ApiKey` or `ADRACKHUB_AGENT_API_KEY` | REST agent API. Empty key makes data routes return HTTP 503. Docs and OpenAPI stay public. |
| `AgentApi:CanManageInvoiceReminderTemplate` | `ADRACKHUB_AGENT_CAN_MANAGE_INVOICE_REMINDER_TEMPLATE=true` | Lets the agent save the reminder template. Default is read and render only. |
| `ADRACKHUB_FTP_PASSWORD` | — | `scripts/deploy-production.py` and `scripts/publish-production-secrets.py` |
| `MCP_AUTH_TOKEN` | — | Bearer token for the **queue** HTTP MCP. Not the Hub agent key. |
| `AGENT_QUEUE_DB` | — | SQLite path for the queue. Default `mcp/agent-queue/data/queue.sqlite`. |

Wave invoice copy (from address, subject, memo, company block) is in the `Wave` section and in `WaveOptions` defaults. Payment address on invoices is the Pewee Valley office.

## Two different MCP servers

Do not mix these up. They use different tokens.

### 1. Hub MCP, inside the ASP.NET app

This is the Ad-Rack plugin. Server name `Ad-Rack`.

- Production: `https://hub.ad-rack.net/mcp`
- Local: `http://localhost:5281/mcp`
- Transport: Streamable HTTP, stateless sessions
- Auth: OAuth 2.1 authorization code with PKCE (`S256`). The resource owner signs in as an **Admin** Hub user and clicks Allow.
- Scopes: `customers:read`, `customers:write`, plus `openid` and `email`
- Bearer scheme name is the MCP handler, not the REST API key

Discovery:

- `GET /.well-known/oauth-protected-resource`
- `GET /.well-known/oauth-protected-resource/mcp`
- `GET /.well-known/oauth-authorization-server`

Endpoints:

- `GET/POST /oauth/authorize`
- `POST /oauth/token` (authorization code and refresh token; public client, `token_endpoint_auth_methods_supported: none`)
- `POST /oauth/register`
- `GET /oauth/userinfo`

ChatGPT Work setup: Plugins → Add custom MCP server → name Ad-Rack → server URL `{base}/mcp` → Authentication OAuth → sign in as an admin.

Gemini app setup: gemini.google.com → Settings → Connected apps → Add a custom app → server URL `{base}/mcp`. Leave advanced credentials empty so Gemini registers itself, then sign in as an admin and choose Allow. The same link works in the Gemini mobile app. Redirects under `https://oauth-redirect.googleusercontent.com/r` and `/a` (plus the sandbox and test hosts) are allowed. A refresh keeps the same refresh token and extends its 30-day lifetime. An omitted `resource` means `{base}/mcp`.

Tools (`AgentMcpTools`): `search_customers`, `get_customer`, `create_customer`, `update_customer`, `add_contact`, `update_contact`, `create_activity`, `list_activities`, `billing_due`, `billing_outstanding`, `billing_forecast`, `contract_end_dates`, `invoice_reminder_template`, `search_stops`, `list_visits`, `log_stop_visit`.

Read tools need `customers:read`. Writes need `customers:write`. There is no delete tool.

Human-readable instructions: `{base}/docs/agent.html` (`AgentDocsController` / `AgentApiGuide`). OpenAPI for a Custom GPT action: `{base}/api/agent/openapi.json`.

### 2. Agent queue, the Node process

Code: `mcp/agent-queue/`. This queue stores work. It does not update the Hub by itself.

Cursor stdio (see `mcp/agent-queue/cursor.mcp.json` and the local `.cursor/mcp.json`, which is gitignored):

```json
{
  "mcpServers": {
    "agent-queue": {
      "command": "node",
      "args": ["mcp/agent-queue/dist/stdio.js"],
      "env": {
        "AGENT_QUEUE_DB": "mcp/agent-queue/data/queue.sqlite"
      }
    }
  }
}
```

Run it:

```bash
cd mcp/agent-queue
npm install
npm test
npm run build
npm start
```

Remote HTTP: `MCP_AUTH_TOKEN=... npm run start:http` → `http://127.0.0.1:8765/mcp`. `GET /health` is open. The same actions are in `openapi.yaml` for a Custom GPT action.

| Tool | Who |
| --- | --- |
| `enqueue_prospect` | Any client, when the user says add a prospect |
| `enqueue_hub_task` | Any client. Account defaults to `Ad-rack` |
| `enqueue_general_item` | Any client, for anything else |
| `claim_next_task`, `complete_task`, `fail_task` | ChatGPT worker only |
| `list_queue` | Audit |

Client instructions: `mcp/agent-queue/CLIENT_PROMPT.md`. Worker instructions: `mcp/agent-queue/WORKER_PROMPT.md`. The worker calls the Hub at `https://hub.ad-rack.net` with the **Hub** agent key (`Authorization: Bearer`), which is not `MCP_AUTH_TOKEN`.

## REST agent API

Base: `{host}/api/agent`. Separate from MCP OAuth.

```
Authorization: Bearer <AgentApi:ApiKey>
```

or `X-AdRackHub-Api-Key`. Do not put the key in the URL.

| Result | Meaning |
| --- | --- |
| 401 | Missing or wrong key |
| 503 | `AgentApi:ApiKey` is not configured |
| 405 | DELETE. The API cannot delete. |
| 403 | Saving the invoice reminder template while the manage flag is off |

Main routes: `GET/POST /api/agent/customers`, `GET/PATCH /api/agent/customers/{id}`, contact add and update, `GET/POST /api/agent/activities`, billing reads, stop search, visit list, and `POST` log visit. Details are in `AgentApiGuide` so they stay in sync with `/docs/agent.html`.

## Identity

Roles in `AppRoles`: `Dashboard`, `Customers`, `RoutesStops`, `Admin`. Admin satisfies every policy. Cookie login is `/Account/Login`. MCP OAuth reuses that login and then issues its own bearer tokens.

Password rules: length 8, digit, upper, lower. Non-alphanumeric is not required. Email must be unique. Account confirmation is off.

## Deploy path

1. Commit and push `src/` and `scripts/`.
2. `cd src/AdRackHub && dotnet publish -c Release -o ../../publish`
3. `python3 scripts/deploy-production.py` using `ADRACKHUB_FTP_PASSWORD`.

Skipped on upload: `appsettings.Production.json`, `appsettings.Development.json`, `wave-poc-oauth.json`, everything under `App_Data/` and `Data/Uploads/`, and non-Windows runtime folders. The script creates empty `App_Data/Uploads/brochures`, `invoices`, `visits`, and `logs` if needed.

A locked DLL means recycle the site4now app pool and upload again.

## Local data the agent must not ship

Ignored or server-only:

- `src/AdRackHub/Data/Uploads/`, `App_Data/Uploads/`, `Data/Uploads/`
- `Data/Scans/`, `src/AdRackHub/Data/Scans/Batch-*/`
- `src/AdRackHub/Data/Imports/.contract-ocr-cache.json`
- `mcp/agent-queue/data/*.sqlite`
- `.cursor/` (rules under `.cursor/rules/` are the project’s agent rules; `mcp.json` is this machine’s Cursor MCP config)

Brochure bytes on production are the live library. A deploy or a local sync must not overwrite them. Download scripts exist (`scripts/download-production-brochures.py`, `scripts/upload-missing-brochures.py`, `scripts/upload-ky-brochure-pngs.py`) and should be used only when the user asks.
