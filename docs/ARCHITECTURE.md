# Architecture

This document explains how the application is put together and, more usefully, why it is put
together that way. Decisions that could reasonably have gone the other way are recorded with the
reasoning.

---

## 1. Layers

```
┌──────────────────────────────────────────────────────────────┐
│ Chatbot.Web        Angular 22, standalone components, signals │
└───────────────────────────┬──────────────────────────────────┘
                            │ HTTP + bearer token
┌───────────────────────────▼──────────────────────────────────┐
│ Chatbot.Api        Controllers, middleware, auth, rate limits │
└───────────┬───────────────────────────────┬──────────────────┘
            │                               │
┌───────────▼──────────────┐   ┌────────────▼──────────────────┐
│ Chatbot.Application      │◄──│ Chatbot.Infrastructure        │
│ Use cases, abstractions  │   │ EF Core, providers, parsers   │
└───────────┬──────────────┘   └────────────┬──────────────────┘
            │                               │
┌───────────▼───────────────────────────────▼──────────────────┐
│ Chatbot.Domain     Entities, invariants, no dependencies      │
└──────────────────────────────────────────────────────────────┘
```

**Domain** holds entities and the rules that must always be true of them. It references nothing —
not EF Core, not ASP.NET Core, not any provider SDK. `ArchitectureTests` asserts this against the
compiled assembly, because layering erodes one convenient `using` at a time and a reviewer will
not catch every instance.

**Application** holds the use cases and declares, as interfaces, everything it needs from the
outside world: `IChatProvider`, `IChunkSearchIndex`, `IDataImporter`, `IDatasetRepository`,
`IEmbeddingGenerator`, `IClock`. It never names a concrete implementation.

**Infrastructure** implements those interfaces. Every type in it is `internal`; the only public
surface is `AddInfrastructure()`, the single place abstractions are bound to implementations.

**Api** is a thin translation layer: HTTP in, command out, DTO back. No business logic lives in a
controller. `Program.cs` is the only file that knows Infrastructure exists.

### Why the dependency inversion is worth the indirection

The concrete payoff is visible in the tests. `ChatService` — provider selection, retrieval, the
offline fallback, citation handling — is fully tested with no database, no web host and no
network. The offline-fallback test constructs a provider that fails mid-call, which is awkward to
arrange against a real HTTP client and trivial against an interface.

---

## 2. The domain model

```
User ──┬── Dataset ──── Document ──── DocumentChunk
       └── Conversation ──── Message ──── MessageCitation
```

Entities have private setters and static factory methods. State changes go through named methods
(`MarkProcessing`, `MarkReady`, `MarkFailed`, `AddAssistantMessage`) that enforce the invariant
rather than through property assignment.

`IClock` is injected rather than `DateTimeOffset.UtcNow` being called directly, so tests assert
exact timestamps instead of tolerating drift.

### Two rules that live in the entity rather than in a service

**`Message.FromAssistant` downgrades the origin when there are no citations.** An assistant
message claiming `AnswerOrigin.ImportedData` with an empty citation list is rejected — it becomes
`GeneralKnowledge`. Claiming "this came from your data" with nothing to point at is precisely the
dishonesty this application exists to avoid, and putting the rule in the constructor makes it a guarantee
rather than a convention that a future caller might forget.

**`DocumentChunk` denormalises `DatasetId`.** A chunk already reaches its dataset through its
document, so the column is redundant. It exists so that every retrieval query filters on dataset
in its own `WHERE` clause, without a join that a future refactor could drop. The isolation
guarantee should not depend on a join being remembered.

### One status field, not two

A dataset could carry both a `Status` and a `ProcessingStatus`. Two fields that must always agree
is a bug waiting to happen — the first time one is updated and the other is not, the
UI and the retrieval gate disagree about whether a dataset is usable.

They are modelled instead as a single `DatasetProcessingStatus` (`Uploaded → Processing → Ready | Failed`)
plus a nullable `FailureReason`. Everything the two fields were to convey is still expressible,
and it cannot become self-contradictory.

---

## 3. Retrieval

### Dataset scoping is structural

`ChunkSearchQuery` throws in its constructor if the dataset id set is empty:

```csharp
if (datasetIds.Count == 0)
{
    throw new ArgumentException(
        "Retrieval must be scoped to at least one dataset; a global search over user data is not permitted.");
}
```

`IChunkSearchIndex` has exactly one method, and it takes that type. There is no "search
everything" overload to call by accident, and `ArchitectureTests` asserts the interface's shape so
one cannot be added quietly.

Before any search runs, `RetrievalService` intersects the requested ids with
`IDatasetRepository.GetQueryableAsync(ids, userId)` — the subset that exists, belongs to this user
and is ready. A request naming someone else's dataset produces an empty scope and no query is
issued at all. The unit test asserts the index was never *called*, not merely that the result was
empty: a service that searched first and filtered afterwards would already have read another
user's content out of the database.

### Hybrid search, and why

Retrieval merges two independent rankings:

1. **Lexical** — PostgreSQL full-text search over a generated `tsvector` column with a GIN index,
   using `websearch_to_tsquery` and `ts_rank`.
2. **Vector** — cosine similarity against stored embeddings.

The reason for both is the embedder. The default `LocalHashingEmbeddingGenerator` uses the hashing
trick over word unigrams, bigrams and character trigrams. It is deterministic, fast, needs no
model file and no network — which is what makes a genuinely offline dataset question possible —
but it is *lexical*, not semantic. On its own it will not connect "energy costs" to "electricity
bill".

That gap is bridged by `QueryExpansionLexicon`, a small curated list of related words. The full-text
half runs twice: once for the question as asked, then once for any of its words or their relatives.
The second set of results only ever fills in *behind* the first, so a related word can surface a row
but can never outrank a literal match.

Full-text search covers exact terms and stemming; the vector half adds fuzzy overlap and
robustness to typos. Neither alone is adequate.

The two rankings are merged with **Reciprocal Rank Fusion** (damping 60), which combines rankings
without needing their scores to be on a comparable scale — `ts_rank` and cosine similarity are
not.

> **A bug worth recording.** RRF scores are small: with damping 60, the theoretical maximum is
> `2/61 ≈ 0.033`. The configured `MinimumScore` of `0.05` would therefore have filtered out
> *every* result. Fused scores are now normalised against that theoretical maximum, so the
> threshold means what it appears to mean. This was caught by reasoning about the number rather
> than by a test, which is why it is written down here.

### Choosing the dataset automatically

With nothing picked by hand, `DatasetRouter` works out which of the user's own files a question is
about. Each dataset gets a small profile at import - its column names, headings and most frequent
words - and routing scores **coverage**: how much of the question that profile accounts for.

- A fraction rather than a count, so a five-row file and a million-row file compare fairly and a
  fixed threshold means "this file does not look relevant".
- A word every file contains settles nothing and is weighted down at query time.
- Compound questions are split and each half is routed separately.
- The scope it proposes goes through the same ownership gate as a hand-picked one. A scoring bug can
  send a question to the wrong file of the user's own. It cannot send it to anybody else's.

### Exact figures

Search returns the closest few rows. That is right for quoting and wrong for arithmetic: a total that
omits the rows search missed looks authoritative and is false. So a question asking for a total,
average, median, count, highest or lowest is handled by `DatasetCalculator`, which reads **every** row
of the table. It can give that figure for each group of rows (by category, by month, by any column),
say which group is highest, set two periods side by side, and narrow to a run of months or to amounts
past a limit.

Reading the question and doing the sum are kept apart. `CalculationRequest` turns wording into a
request without looking at any file: the kind of figure, the period, the grouping word, the limit, and
the words left over. `DatasetCalculator` then has to account for every one of those against a real
table: the grouping word must be exactly one column, the leftover words must each match rows or a
column, the dates must be in one column. If any part cannot be accounted for, there is no figure.

The governing rule is that a wrong figure is worse than no figure. The calculator declines, and the
question goes to ordinary search instead, whenever:

- a word in the question matches nothing in the file, or uses a qualifier it does not understand
  ("last week", "except", "trend");
- a qualifier it does understand is used another way: "last month" is a date, "my last purchase"
  is not;
- the question asks to group by something that is not a column, or to compare a period that has no
  rows, which may be missing from the file rather than empty;
- two columns could both be the one meant;
- amounts are in more than one currency;
- dates such as `04/01/2026` cannot be pinned to day-first or month-first;
- the file was too large to import or read in full.

What it does answer always says which rows were counted and what was left out. Online, the figure is
handed to the model as a finished result with an instruction to repeat it exactly and never to add up
search results itself.

### Looking through payments

Three questions ask for no figure: what is paid every month, what was charged twice, and what cost
more than usual. They are answered by the same calculator under the same rule. Each answer is a
statement about the rows that is true by construction, and says in its first line what was looked for:

- **Paid every month**: one charge to a payee in each month, for three months or more with none
  missed, the days all within a week of one another. The amount is not part of the rule, because an
  electricity bill is a monthly payment whatever it comes to. A payee with no charge in the file's last
  month is reported as stopped, with the month it was last paid, unless its day in that month has not
  come round yet.
- **Charged twice**: the same payee, the same amount, the same day.
- **More than usual**: for a payee with four charges or more, a charge over one and a half times the
  median and more than three median absolute deviations above it. Both tests are needed. The first
  alone flags every payee whose prices vary; the second alone flags a penny on a fixed subscription.

The table has to say who was paid, when, and how much, in one column each. Banks rarely make that
simple, so three things are settled before giving up. A running balance is set aside. Where money out
and money in have a column each, the payments are the column going out, and beside "Local amount" the
payment is the column plainly called "Amount". Where there is a "Name" and a "Description", the payee
is the name, since a card machine's description changes from one charge to the next and would make one
payee look like several. The account's own name is on every row and is nobody paid. Past that, two
columns that could each be the payee or the amount mean no answer, as with any other figure. Money
coming in is left out: whichever sign most rows carry is taken as spending.

A figure that can be worked out still comes first, so "what did I pay in subscriptions in May?" is a
total. A question that narrows to a month, or that could be two of the three, is not guessed at.

"Was I charged twice?" has no word in common with any row, so there is nothing for the router to match
it to. For these questions the router is given what such a file must hold instead of the question:
money paid, a column of payees, or a description. A file with only a description is selected too, and
is then ruled out by having no payments in it.

### Follow-up questions

"And in June?" is not a question on its own. The calculator is given the conversation's earlier
questions and replays them in order: each one either starts a new request or changes the standing
one, and anything that is not a calculation clears it. What a follow-up does not mention is kept, so
after "What did I spend on groceries in May?" it means groceries, in June. Three things keep this from
answering questions nobody asked:

- Words that narrow the rows are taken from a follow-up only when it is worded as one ("what about
  transport?"). "Who is Priya?" straight after a total is a new subject, not the total for Priya.
- A follow-up goes to the files the previous answer came from, through the same ownership gate as
  files ticked by hand, and is reported as `Continued`. Matching "and by month?" against every file
  afresh would send it to whichever one happens to say "month".
- The follow-ups suggested under an answer are each worked out against the table before being
  offered, and a test asks every one of them.

Nothing about this is stored. The standing request is rebuilt from the messages each time, so a
conversation reopened next week continues the same way.

### Upgrade path

`ExhaustiveVectorScanLimit` (default 5000) bounds the vector scan. Above it, the vector half
degrades to re-ranking the lexical candidates rather than scanning every chunk.

For a larger corpus the right move is `pgvector` with an HNSW index, and the shape of
`IChunkSearchIndex` does not change: it is one more implementation behind the same interface. That
is deliberately not done here — it adds a required extension to the database image for a benefit
that only appears at a scale a personal dataset does not reach.

---

## 4. Chunking

Two strategies, chosen per segment rather than per file:

- **A segment with a row number becomes its own chunk.** Merging two spreadsheet rows would make
  `sales.csv - Row 143` a lie: the cited chunk would contain part of row 144. Precise row
  citations are most of the value of importing a table, so they are not traded for packing
  efficiency.
- **Prose is packed to a target size with overlap**, breaking on a paragraph boundary where
  possible and a sentence boundary otherwise.

Packing never spans a page or section change. A chunk's page number therefore always refers to
text genuinely on that page.

---

## 5. Chat providers

```csharp
public interface IChatProvider
{
    string Name { get; }
    Task<bool> IsAvailableAsync(CancellationToken cancellationToken);
    Task<ChatResponse> GenerateResponseAsync(ChatRequest request, CancellationToken cancellationToken);
}
```

| Implementation | Role |
| --- | --- |
| `AnthropicChatProvider` | Online. Official Anthropic SDK, model `claude-opus-5`. |
| `LocalModelChatProvider` | Any OpenAI-compatible server: llama.cpp, Ollama, LM Studio, vLLM. |
| `ExtractiveOfflineChatProvider` | No model at all. Ranks the retrieved passages and quotes them. |
| `CompositeOfflineChatProvider` | Tries the local model, falls back to extractive. |

`ChatProviderSelector` prefers online when it is genuinely reachable. Availability is cached and
single-flighted so a probe does not run per request.

### The fallback is the interesting part

Selection is a *preference*, not a guarantee — connectivity can disappear between the availability
probe and the call. `ChatService.GenerateWithFallbackAsync` catches any failure from an online
provider and retries on the offline one, rebuilding the prompt from the same retrieved context so
the fallback answer stays grounded in exactly the same sources.

The mode recorded on the message is what *actually* served it. A request that asked for online and
was served offline is stored and displayed as offline.

`ExtractiveOfflineChatProvider` is always available and cannot fail — it needs nothing but the
passages already in memory. That is what makes "the application always answers" true rather than
aspirational.

### Two notes on the Anthropic provider

- **No sampling parameters are sent.** Claude Opus 5 rejects `temperature`, `top_p` and `top_k`
  with a 400. `ChatOptions.Temperature` exists for providers that accept it and is deliberately
  not forwarded here.
- **`stop_reason: "refusal"` is handled explicitly** and surfaced as a normal message rather than
  as an error.

---

## 6. Import pipeline

```
Upload → Validate → Stage → Queue → Extract → Chunk → Embed → Index → Ready
         (request)                  (background worker)
```

The HTTP request ends at *Queue*. Everything after it runs on a `BackgroundService` reading from a
bounded `System.Threading.Channels` channel, so a large file does not hold a request open and a
browser timeout cannot abandon a half-finished import.

The channel is **bounded** (1000) with `FullMode.Wait`. Back-pressure is the point: an unbounded
queue trades a visible slowdown for an eventual out-of-memory failure.

Processing is **sequential**. Importing is CPU- and memory-heavy — parsing, chunking, embedding —
and running several at once on one machine makes every import slower without finishing any sooner.
Because the queue sits behind `IImportScheduler`, moving to an out-of-process worker later changes
nothing above that interface.

Each dataset is processed in its own DI scope. A single long-lived `DbContext` would accumulate
tracked state across every import the process ever ran.

### One importer per format

`IDataImporter` has `CanHandle(extension)` and `ImportAsync(stream, ct)`. `ImporterRegistry`
resolves by extension. Adding a format means adding a class and one registration line — there is
no central `switch` to grow, and the upload validator's allow-list and the client's "supported
formats" list both follow automatically from the registry.

---

## 7. Frontend

Angular 22: standalone components, signals throughout, zoneless change detection, `strict` and
`strictTemplates` on. No `any` anywhere.

State lives in four injectable stores holding signals — `AuthStore`, `SystemStore`,
`DatasetStore`, `ChatStore`. `ApiClient` is the only place in the application that performs HTTP,
and it rejects with a normalised `ApiError` so no component ever handles an `HttpErrorResponse`.

### Connectivity is two signals, not one

`navigator.onLine` reacts instantly when a cable is pulled but says nothing about whether the AI
provider is reachable. The server knows that, but only when asked. So browser events drive an
immediate refresh, and a 20-second poll covers what the browser cannot see: an expired key, a
provider outage, a captive portal that keeps the interface "up".

`isOnline` is the conjunction. The browser is authoritative in the negative direction — no cached
server answer can make the application online when the machine has no network.

`/api/system/status` returns `isOnline` and `internetReachable` separately, because the two
differ meaningfully: internet up but not online means no provider is configured, which is a
deployment choice rather than a fault, and the UI words it differently.

### Polling only while something is happening

`DatasetStore` starts a poller when a dataset is uploaded or found mid-import, and stops it the
moment the dataset reaches `Ready` or `Failed`. An idle datasets page makes no requests at all.
A 10-minute ceiling stops a stuck import polling forever.

---

## 8. Security summary

Detail is in [SECURITY.md](SECURITY.md). The three structural points:

1. **Identity comes only from a verified token.** `CurrentUserAccessor` reads the `sub` claim from
   the token ASP.NET Core has just validated. No route, query string or request body can assert an
   identity.
2. **Authentication is the default.** A fallback authorisation policy requires an authenticated
   user on every endpoint; anonymous access is opt-in via `[AllowAnonymous]`. A new controller is
   protected before anyone remembers to protect it.
3. **Secrets never reach the client.** The API key, the signing key and the connection string have
   no representation in any response. An integration test asserts the status endpoint's body
   contains none of them.

---

## 9. Decisions and trade-offs

| Decision | Alternative | Why |
| --- | --- | --- |
| Feature-hashing embeddings | Sentence-transformers via ONNX | No model file, no download, no network; keeps "offline" literal. Traded semantic recall, recovered by hybrid search. |
| Full-text + vector via RRF | Vector only | The local embedder is lexical, so a vector-only search would be worse than plain keyword matching for exact terms. |
| `real[]` column, no pgvector | pgvector + HNSW | Avoids requiring an extension for a benefit that appears only at a scale a personal dataset does not reach. Documented upgrade path. |
| Migrate on start-up | Separate migration step | Single-instance application; `docker compose up` must work from a clean checkout. Off by default is wrong here, so it is on and clearly flagged as unsafe for multiple instances. |
| Token in `localStorage` | httpOnly cookie | Survives a reload without a refresh-token flow. Acceptable because the token carries identity only — never authorisation — so a stale one cannot widen access, and the app serves no third-party script. A cookie would be the right call the moment either changes. |
| Decline a doubtful calculation | Best guess with a caveat | A figure gets copied somewhere without its caveat. Falling back to quoted rows is still useful and cannot be wrong. |
| Bounded in-process queue | Redis / a real broker | One machine, one user. The abstraction makes replacing it a registration change. |
| Sequential import | Parallel workers | Import is CPU-bound; concurrency on one machine makes every import slower without finishing any sooner. |
| 404 for another user's resource | 403 | A 403 confirms the id exists. |

---

## 10. Where the seams are

If this were to grow, these are the places designed to be replaced without touching anything
above them:

- `IEmbeddingGenerator` — swap in a real embedding model.
- `IChunkSearchIndex` — swap in pgvector, or an external vector database.
- `IChatProvider` — add a provider; selection logic is unchanged.
- `IDataImporter` — add a format.
- `IImportScheduler` — move import out of process.
- `IUploadStagingStore` — move staged uploads to object storage.
