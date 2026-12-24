# Offline Chatbot

[![Tests](https://github.com/adamkushn8ir-cmyk/offline-chatbot/actions/workflows/tests.yml/badge.svg)](https://github.com/adamkushn8ir-cmyk/offline-chatbot/actions/workflows/tests.yml)

![Asking what was spent on groceries: the chat shows the exact total and the rows it came from](docs/images/chat.png)

Import your own files — spreadsheets, exports, documents — and ask questions about them in plain
language. Every answer that draws on your data says exactly which row or page it came from, and
the whole thing keeps working when you have no internet connection.

Offline is not a degraded mode here. Importing, indexing, searching and answering from your own
files all run locally with no network call of any kind. A connection only adds the ability to
answer general-knowledge questions that have nothing to do with your data.

---

## What it does

- **Import** CSV, TSV, JSON, JSON Lines, TXT, Markdown, PDF, DOCX and XLSX.
- **Index** each file into retrievable chunks that remember where they came from — the row
  number, the page number, the section heading.
- **Answer** questions against the datasets you select, and cite the passages used.
- **Find the right file itself.** Ask a question and it works out which of your files it is about,
  then tells you why it chose that one.
- **Work out exact figures.** Totals, averages, counts, highest and lowest come from every matching
  row, not just the closest few. If a figure can't be certain, it shows the rows instead.
- **Say what it did.** Every reply is labelled: online or offline, from your data or from general
  knowledge. An answer that used no data of yours shows no sources, rather than a plausible one.
- **Isolate** your data completely. A dataset belongs to one account, and no request from anyone
  else can reach it — enforced in the query, not just in the UI.

## What it deliberately does not do

- Store your API key, database password or any other secret in the browser.
- Search across accounts. Every search names the datasets it covers, and all of them must be yours;
  the code has no way to express an unscoped search.
- Invent a citation. A source appears only if the retrieval stage genuinely returned it.

---

## Quick start

### Prerequisites

- [.NET SDK 10](https://dotnet.microsoft.com/download)
- [Node.js 22+](https://nodejs.org)
- PostgreSQL 17 (a container is the easiest route — see below)

### 1. Configure

```bash
cp .env.example .env
```

Then edit `.env`. Two values need generating; the file explains each one:

```bash
openssl rand -base64 24   # POSTGRES_PASSWORD
openssl rand -base64 48   # CHATBOT_JWT_SIGNING_KEY
```

Leave `ANTHROPIC_API_KEY` empty if you want to run fully offline. That is a supported
configuration, not a limitation — every dataset feature still works.

### 2. Run it

#### With Docker Compose

```bash
docker compose up --build
```

Open <http://localhost:4200>.

#### Locally, without containers

Start PostgreSQL however you prefer. A throwaway container is the least intrusive:

```bash
docker run -d --name chatbot-db \
  -e POSTGRES_DB=chatbot -e POSTGRES_USER=chatbot -e POSTGRES_PASSWORD=local-dev-password \
  -p 55432:5432 postgres:17-alpine
```

Then, in one terminal:

```bash
export ConnectionStrings__Postgres="Host=localhost;Port=55432;Database=chatbot;Username=chatbot;Password=local-dev-password"
export Authentication__Jwt__SigningKey="$(openssl rand -base64 48)"
dotnet run --project src/Chatbot.Api
```

and in another:

```bash
cd src/Chatbot.Web
npm install
npm start
```

Open <http://localhost:4200>. The dev server proxies `/api` to the backend, so the browser only
ever talks to one origin.

The API applies its own migrations on start-up, so there is no separate database step.

### 3. Try it

1. Create an account.
2. Go to **Data** and import a file — a bank export or any CSV works well.
3. Wait for it to reach **Ready** (a few seconds for a normal file).
4. Go to **Chat** and ask something about it, such as *"What did I spend on groceries in January?"*

Every answer grounded in your file lists its sources underneath. Click one to see the exact text
it came from.

---

## How it is put together

```
Angular (src/Chatbot.Web)
      │  HTTPS, bearer token
      ▼
Chatbot.Api ──────► Chatbot.Application ──────► Chatbot.Domain
      │                     ▲
      └── Chatbot.Infrastructure ──┘
                  │
     PostgreSQL · AI providers · file parsers
```

Dependencies point inwards only. The domain knows nothing about EF Core, ASP.NET Core, PostgreSQL
or any AI provider, and a test asserts that rather than trusting it.

Full detail, and the reasoning behind the choices that could reasonably have gone another way, is
in [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

---

## Documentation

| Document | What it covers |
| --- | --- |
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | Layering, the retrieval design, provider selection, and the trade-offs behind each |
| [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md) | Running, testing, migrations, and day-to-day workflow |
| [docs/API.md](docs/API.md) | Every endpoint, its payloads and its error codes |
| [docs/SECURITY.md](docs/SECURITY.md) | The threat model, what is enforced where, and what is out of scope |

---

## Tests

```bash
dotnet test                                  # 144 unit + 20 integration
cd src/Chatbot.Web && npm test -- --watch=false   # 37 frontend
```

The integration suite drives the full stack over HTTP against a real PostgreSQL — including the
background import worker. It starts its own container by default; set `CHATBOT_TEST_POSTGRES` to
a connection string to use a database you already have instead, and Docker is not needed at all.
Nothing else in the project requires Docker.

---

## Configuration

Everything is configurable through environment variables or `appsettings.json`. See
[.env.example](.env.example) for the complete list with explanations.

The settings worth knowing about:

| Variable | Default | Purpose |
| --- | --- | --- |
| `ANTHROPIC_API_KEY` | *(empty)* | Enables online answers. Empty means offline-only, which is fully supported. |
| `CHATBOT_LOCAL_ENABLED` | `false` | Use a local OpenAI-compatible model server (Ollama, llama.cpp, LM Studio, vLLM) for offline answers. |
| `CHATBOT_MAX_UPLOAD_BYTES` | `26214400` | Upload ceiling, enforced in three independent places. |
| `CHATBOT_JWT_SIGNING_KEY` | *(required)* | Signs session tokens. No default exists anywhere; the API refuses to start without it. |

With no local model configured, offline answers come from a built-in extractive responder: it
finds the passages that match your question and quotes them verbatim. Less fluent than a model,
but it never states anything your files do not say.
