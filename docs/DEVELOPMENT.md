# Development

Everything you need to run, test and change this application.

---

## Prerequisites

| Tool | Version | Notes |
| --- | --- | --- |
| .NET SDK | 10.0 | `dotnet --version` |
| Node.js | 22+ | `node --version` |
| PostgreSQL | 17 | A container is easiest; see below |
| Docker | any recent | Needed for the integration tests, optional otherwise |

---

## First run

### 1. Secrets

```bash
cp .env.example .env
```

Generate the two values that need it:

```bash
openssl rand -base64 24    # POSTGRES_PASSWORD
openssl rand -base64 48    # CHATBOT_JWT_SIGNING_KEY
```

There is no default signing key anywhere in the code. The API throws at start-up with a message
pointing at `.env.example` if it is missing — a deployment cannot accidentally ship with a known
key.

### 2. Database

```bash
docker run -d --name chatbot-db \
  -e POSTGRES_DB=chatbot \
  -e POSTGRES_USER=chatbot \
  -e POSTGRES_PASSWORD=local-dev-password \
  -p 55432:5432 \
  postgres:17-alpine
```

Port 55432 rather than 5432, so it cannot collide with a PostgreSQL you already have installed.

### 3. Backend

```bash
export ConnectionStrings__Postgres="Host=localhost;Port=55432;Database=chatbot;Username=chatbot;Password=local-dev-password"
export Authentication__Jwt__SigningKey="$(openssl rand -base64 48)"
export ASPNETCORE_ENVIRONMENT=Development

dotnet run --project src/Chatbot.Api
```

Listens on <http://localhost:5027>. Swagger is at `/swagger` in Development only — in Production
it would be an inventory of the attack surface offered to anyone who asks.

Migrations are applied on start-up.

#### User secrets instead of environment variables

For a machine you use every day, user secrets keep credentials out of your shell history:

```bash
cd src/Chatbot.Api
dotnet user-secrets set "ConnectionStrings:Postgres" "Host=localhost;Port=55432;Database=chatbot;Username=chatbot;Password=local-dev-password"
dotnet user-secrets set "Authentication:Jwt:SigningKey" "$(openssl rand -base64 48)"
dotnet user-secrets set "Ai:Online:ApiKey" "sk-ant-..."
```

### 4. Frontend

```bash
cd src/Chatbot.Web
npm install
npm start
```

Serves <http://localhost:4200> and proxies `/api` to `localhost:5027` via `proxy.conf.json`. The
browser therefore only ever talks to one origin, and no API address is baked into the bundle.

---

## Everyday commands

### Backend

```bash
dotnet build                          # 0 warnings is the standard; warnings are errors
dotnet test                           # unit + integration
dotnet test tests/Chatbot.UnitTests   # unit only, ~1 s, no Docker needed
dotnet format --verify-no-changes     # formatting check
```

### Frontend

```bash
cd src/Chatbot.Web
npm start                       # dev server with API proxy
npm run build                   # production build
npm test -- --watch=false       # vitest, single run
npx prettier --write .          # format
```

---

## Testing

| Suite | Count | Runtime | Needs |
| --- | --- | --- | --- |
| `Chatbot.UnitTests` | 144 | ~1 s | nothing |
| `Chatbot.IntegrationTests` | 20 | ~6 s | PostgreSQL (a container by default) |
| `Chatbot.Web` (vitest) | 37 | ~1 s | nothing |

### Running the integration suite without Docker

By default the fixture starts its own PostgreSQL container through Testcontainers, which needs no
setup. Where Docker is unavailable or unwanted, point it at an existing database instead:

```bash
createdb -h localhost -U chatbot chatbot_tests

CHATBOT_TEST_POSTGRES="Host=localhost;Port=5432;Database=chatbot_tests;Username=chatbot;Password=local-dev-password" \
  dotnet test tests/Chatbot.IntegrationTests
```

Use a database dedicated to tests. The suite migrates it on start-up and leaves its data behind;
tests stay independent by registering a fresh account each rather than by resetting the schema.

### What the unit tests cover

- **Dataset isolation** — that a foreign dataset id never reaches the search index, asserted on
  the *call*, not just the result.
- **Upload validation** — size, extension allow-list, magic bytes, and file-name sanitisation
  including path traversal.
- **Chunking** — row numbers preserved one-per-chunk, page boundaries never merged, overlap.
- **Importers** — CSV row numbering, blank headers, ragged rows, record limits; JSON arrays,
  wrapper objects and JSON Lines; Markdown headings.
- **Embeddings** — determinism, unit length, batch ordering, and that related text outranks
  unrelated text.
- **Provider selection and the offline fallback** — including an online provider that fails
  mid-call.
- **Automatic dataset selection** — a corpus of four files and the questions a person would ask of
  them, including ones that belong to no file at all.
- **Exact figures** — totals, averages, counts and extremes, and just as many questions the
  calculator must decline.
- **Domain honesty rules** — an assistant message cannot claim imported data with no citations.
- **Architecture** — the domain references no framework; the application references no concrete
  provider; `IChunkSearchIndex` has no unscoped overload.

### What the integration tests cover

They start a real PostgreSQL container via Testcontainers and drive the whole stack over HTTP,
including the background import worker. They run with **no AI provider configured and no network
access**, deliberately: the offline path is the one that must always work.

- Import a CSV, wait for it to become queryable, ask a question, verify the citation names the
  correct row.
- Conversations reload with their citations intact.
- Deleting a dataset removes it from retrieval.
- Duplicate uploads are rejected by content hash.
- Unsafe uploads are rejected with messages containing no paths or stack traces.
- One user cannot see, read, delete or query another's datasets or conversations.
- Every data route requires authentication.
- Failed sign-in reveals nothing about whether an account exists.

### Running a single test

```bash
dotnet test --filter "FullyQualifiedName~DatasetIsolation"
cd src/Chatbot.Web && npm test -- --watch=false chat.store
```

---

## Migrations

The design-time factory lives in Infrastructure, so the tooling never needs to start the API:

```bash
# Add a migration after changing an entity or a configuration
dotnet ef migrations add DescribeTheChange \
  -p src/Chatbot.Infrastructure -s src/Chatbot.Infrastructure -o Persistence/Migrations

# Inspect the SQL before trusting it
dotnet ef migrations script -p src/Chatbot.Infrastructure -s src/Chatbot.Infrastructure

# Apply by hand (the API also does this on start-up)
CHATBOT_DESIGNTIME_CONNECTION="Host=localhost;Port=55432;Database=chatbot;Username=chatbot;Password=local-dev-password" \
  dotnet ef database update -p src/Chatbot.Infrastructure -s src/Chatbot.Infrastructure

# Undo the last one, if it has not been applied
dotnet ef migrations remove -p src/Chatbot.Infrastructure -s src/Chatbot.Infrastructure
```

Generated migration files are excluded from style and micro-performance analysers in
`.editorconfig` — hand-editing them to satisfy those rules would be undone by the next scaffold.
Correctness and security analysers still apply, and the SQL is reviewed by hand.

---

## Code standards

Enforced by the build, not by review:

- `TreatWarningsAsErrors` — a warning fails the build.
- `Nullable enable` — no `!` without a reason written next to it.
- `AnalysisLevel latest-Recommended` — the full recommended analyser set.
- `IDE0005` as an error — an unused `using` fails the build.
- TypeScript `strict` plus `strictTemplates`, `noUnusedLocals`, `noUnusedParameters`, no `any`.

Rules that are switched off are switched off *with a reason written beside them* in
`.editorconfig`. `CA1848` and `CA1873` (logging source generators) are off because the logging
volume here does not justify the ceremony; `CA2007` is off because this is not a library.

### Comments

Comments explain *why*, never *what*. A comment restating the code is deleted. The ones worth
writing record a decision, a trade-off, or a failure mode that is not visible from the code —
for example why the fused retrieval scores are normalised, or why staged files are named from a
generated id rather than the upload's name.

---

## Adding things

### A file format

1. Add an importer in `src/Chatbot.Infrastructure/Import/Importers/` implementing `IDataImporter`.
2. Register it in `DependencyInjection.AddImport`.
3. If the format has a magic-byte signature, add it to `UploadValidator.MatchesExpectedContent`.
4. Add tests in `tests/Chatbot.UnitTests/Import/ImporterTests.cs`.

The validator's allow-list and the client's "supported formats" list both derive from the
registry, so neither needs touching.

### An AI provider

1. Implement `IChatProvider` (or `IOnlineChatProvider` / `IOfflineChatProvider`) in
   `src/Chatbot.Infrastructure/Ai/Providers/`.
2. Add its options class and register it.
3. `IsAvailableAsync` must be cheap and must never throw — cache the probe result.

`ChatProviderSelector` and `ChatService` need no changes.

### An endpoint

1. Add the use case to `Chatbot.Application` behind an interface.
2. Add a thin controller action that maps request to command and result to DTO.
3. Add the contract to `src/Chatbot.Api/Contracts/ApiContracts.cs`.
4. Document it in [API.md](API.md).

Controllers hold no business logic. If a controller needs an `if` about domain state, that `if`
belongs in the application layer.

---

## Troubleshooting

**`The 'Postgres' connection string is not configured`** — the environment variable or user secret
is missing. `ConnectionStrings__Postgres` uses a double underscore.

**`Authentication:Jwt:SigningKey is not configured`** — set `CHATBOT_JWT_SIGNING_KEY`, at least 32
characters. There is no default by design.

**A dataset stays in `Processing`** — check the API logs. The worker records the failure on the
dataset itself, and the UI shows `FailureReason`. If the process was restarted mid-import the
dataset stays in `Processing`; delete and re-import it.

**Integration tests fail to start** — Docker must be running. On Colima or Podman, set
`DOCKER_HOST` so Testcontainers can find the socket.

**The connectivity badge says offline with a working connection** — expected when no
`ANTHROPIC_API_KEY` is set. `/api/system/status` distinguishes the two: `internetReachable: true,
isOnline: false` means no provider is configured, and the Settings page says so in words.
