# Offline Chatbot

[![Tests](https://github.com/adamkushn8ir-cmyk/offline-chatbot/actions/workflows/tests.yml/badge.svg)](https://github.com/adamkushn8ir-cmyk/offline-chatbot/actions/workflows/tests.yml)

**Ask your own files questions, with no internet connection. Every answer shows the rows it came from.**

<img src="docs/images/demo.webp" alt="Asking what was spent on groceries in May: the answer is 158.44, with the four rows it was added up from. Then asking 'Can I have a dog?', answered from the tenancy agreement" width="100%">

Nobody picked a file in that clip. The first question went to a spreadsheet of expenses and the second to a tenancy agreement, because the app worked out which one each was about.

The green highlight is the whole idea. Anything highlighted came out of your own files. Press a source to see the original words.

## Exact figures, not guesses

<img src="docs/images/answer.webp" alt="Total Amount: 158.44 from 4 rows, with the four rows in a table" width="100%">

Language models are bad at adding up. So totals, averages, medians, counts, highest and lowest are calculated from every matching row, and the rows are listed underneath so you can check. If a figure can't be certain, it shows you the rows and leaves the figure out.

## Break it down, then keep asking

<img src="docs/images/follow.webp" alt="Asking what was spent the most on: a bar for each category, with Utilities picked out. Pressing 'And by month?' splits the same question by month. Then 'Compare March and April' gives both totals and the gap between them" width="100%">

"What did I spend the most on?" gets a bar for every category. Press **And by month?** and the same question is split by month. Then "Compare March and April", which never says what to compare, because the conversation already has.

<table>
<tr>
<td width="50%"><img src="docs/images/most.webp" alt="Highest total Amount by Category: Utilities, 1,028.77 of 3,097.68, with a bar for each of five categories"></td>
<td width="50%"><img src="docs/images/compare.webp" alt="Total Amount, April against March: 12.71 lower, minus 2.3%, with a bar for each month"></td>
</tr>
<tr>
<td><b>Groups.</b> By category, merchant, month or any other column.</td>
<td><b>Two periods.</b> Side by side, with the gap between them.</td>
</tr>
</table>

| Ask | It works out |
|---|---|
| What did I spend the most on? | A total for each category, and which is highest |
| How much did I spend each month? | A figure for every month, in order |
| What did I spend on groceries by merchant? | The same, for any column in the file |
| Compare March and April spending | Both totals, the difference and the percentage |
| What did I spend between March and May? | A run of months. Also "since March", "last month", "this year" |
| How many purchases were over £100? | Only the rows past a limit |
| What is the median amount? | The middle value |
| And in June? &nbsp;·&nbsp; What about transport? | The last question again, with that one thing changed |

Under an answer are the follow-ups that file can certainly take. Each one is checked before it is offered.

The rule from before still holds. "Last week", "the most and the least", a month with no rows to compare against: anything that can't be read with certainty gets no figure.

## What it does

<table>
<tr>
<td width="50%"><img src="docs/images/lease.webp" alt="Can I have a dog? answered with a quote from the tenancy agreement"></td>
<td width="50%"><img src="docs/images/data.webp" alt="The data page, with three imported files ready"></td>
</tr>
<tr>
<td><b>Quotes your documents.</b> With no AI model set up, it finds the passage and gives it to you word for word.</td>
<td><b>Reads what you have.</b> CSV, TSV, JSON, JSON Lines, TXT, Markdown, PDF, DOCX and XLSX.</td>
</tr>
<tr>
<td><img src="docs/images/longest.webp" alt="What was my longest distance? answered 16.1 km from a training log"></td>
<td><img src="docs/images/phone.webp" alt="The grocery answer on a phone-sized screen"></td>
</tr>
<tr>
<td><b>Finds the right file.</b> It says which one it chose. Tick a file yourself if you'd rather decide.</td>
<td><b>Works on a phone.</b> The same screens, one column.</td>
</tr>
</table>

- **Says where an answer came from.** Every reply is labelled: from your data or general knowledge, online or offline.
- **Never invents a source.** One appears only if the search really returned it.
- **Keeps accounts apart.** A file belongs to one account, and that's enforced in the database query as well as on the screen.
- **Works without a connection.** Importing, searching and working out figures never touch the network. If you add an AI provider, it writes fuller answers and takes general questions, and is sent the question, the parts of your files that match it and the recent chat. Leave the key empty and nothing leaves your server.

## How a question is answered

```mermaid
flowchart TD
    Q([Your question]) --> R{Which file<br>is it about?}
    R -->|none of them| S[Say so]
    R -->|this one| K{Does it need<br>a figure?}
    K -->|yes| C[Work it out from<br>every matching row]
    K -->|no| P[Find the closest<br>passages]
    C --> A([Answer, with its rows])
    P --> M{Is a model<br>available?}
    M -->|yes| W[Write an answer<br>from the passages]
    M -->|no| X[Quote them<br>word for word]
    W --> A
    X --> A
```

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
2. Go to **Data** and import a file. There are three to play with in [`samples/`](samples).
3. Wait for it to reach **Ready** (a few seconds for a normal file).
4. Go to **Chat** and ask something about it, such as *"What did I spend on groceries in May?"*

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
dotnet test                                  # 221 unit + 22 integration
cd src/Chatbot.Web && npm test -- --watch=false   # 54 frontend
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

The typefaces are Figtree, Barlow Condensed and Geist Mono, each under the SIL Open Font License: [FONTS.txt](FONTS.txt).

---

<sub>More of my projects, all built to the same look: [FrontierForge](https://github.com/adamkushn8ir-cmyk/frontierforge) · [Nightshift](https://github.com/adamkushn8ir-cmyk/nightshift) · [Lodestone](https://github.com/adamkushn8ir-cmyk/lodestone) · [Yardstick](https://github.com/adamkushn8ir-cmyk/yardstick) · [Tidemark](https://github.com/adamkushn8ir-cmyk/tidemark) · [Baseline Studio](https://github.com/adamkushn8ir-cmyk/baseline-studio)</sub>
