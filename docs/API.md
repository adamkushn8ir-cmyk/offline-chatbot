# API reference

Base path `/api`. All request and response bodies are JSON unless stated otherwise. In
Development an interactive version is at `/swagger`.

---

## Authentication

Every endpoint requires a bearer token except `POST /api/auth/register`, `POST /api/auth/login`
and `GET /api/system/health`. Authentication is the default: a fallback authorisation policy
requires an authenticated user everywhere, and anonymous access is opt-in per endpoint.

```http
Authorization: Bearer <accessToken>
```

The token carries the user's id, email and display name — nothing else. No dataset or
conversation identifier appears in it, because authorisation is decided per request against the
database. A stale token can never widen access.

---

## Errors

Every failure returns the same shape, so a client has one error path to write.

```json
{
  "code": "DATASET_NOT_FOUND",
  "message": "The requested dataset could not be found.",
  "errors": null,
  "traceId": "00-435772b8feab17a739095786f08ffc46-699521917bc51ba5-00"
}
```

| Field | Meaning |
| --- | --- |
| `code` | Stable machine-readable code. Branch on this. |
| `message` | Safe to show a user verbatim. Never contains a path, a stack trace or SQL. |
| `errors` | Per-field messages. Present only for validation failures. |
| `traceId` | Correlates the response with the server log entry that has the technical detail. |

### Codes

| Code | Status | Meaning |
| --- | --- | --- |
| `VALIDATION_FAILED` | 400 | One or more fields are invalid; see `errors`. |
| `UNAUTHENTICATED` | 401 | No token, or it has expired. |
| `INVALID_CREDENTIALS` | 401 | Sign-in failed. Identical for a wrong password and an unknown address. |
| `FORBIDDEN` | 403 | Authenticated but not permitted. |
| `DATASET_NOT_FOUND` | 404 | No such dataset **for this user**. |
| `CONVERSATION_NOT_FOUND` | 404 | No such conversation for this user. |
| `CONFLICT` | 409 | Duplicate content. |
| `EMAIL_ALREADY_REGISTERED` | 409 | That address already has an account. |
| `FILE_TOO_LARGE` | 413 | Above the configured upload limit. |
| `UNSUPPORTED_FILE_TYPE` | 400 | No importer for that extension. |
| `EMPTY_FILE` | 400 | Zero bytes. |
| `INVALID_FILE_CONTENT` | 400 | The bytes do not match the extension. |
| `IMPORT_FAILED` | 422 | The file parsed but yielded nothing usable. |
| `RATE_LIMITED` | 429 | Too many requests; see `Retry-After`. |
| `CHAT_PROVIDER_FAILED` | 503 | Every provider failed, including the offline one. |
| `UNEXPECTED_ERROR` | 500 | Logged server-side with the trace id. |

> A request for another user's resource returns **404, never 403**. A 403 would confirm the
> identifier exists.

---

## Rate limits

| Policy | Limit | Partitioned by |
| --- | --- | --- |
| Authentication | 10 / minute | client address |
| Chat | 30 / minute | user id |
| Upload | 10 / minute | user id |

Authentication is partitioned by address because there is no user yet. The others are partitioned
by user, so one busy account cannot exhaust another's allowance and a shared NAT address does not
throttle everybody behind it.

---

## Auth

### `POST /api/auth/register`

Anonymous · rate-limited.

```json
{ "email": "alice@example.com", "password": "a-sufficiently-long-password", "displayName": "Alice" }
```

Passwords must be at least 12 characters. Length is the only rule — composition rules measurably
push people towards weaker passwords.

**201**

```json
{
  "userId": "019fe108-88bb-71e1-8d4e-478401cbd0d6",
  "email": "alice@example.com",
  "displayName": "Alice",
  "accessToken": "eyJhbGciOiJIUzI1NiIs…",
  "expiresAt": "2026-08-08T23:01:00.837096+00:00"
}
```

**409** `EMAIL_ALREADY_REGISTERED` · **400** `VALIDATION_FAILED`

### `POST /api/auth/login`

Anonymous · rate-limited. Same response shape as register.

**401** `INVALID_CREDENTIALS` — identical code and message whether the address is unknown or the
password is wrong. An unknown address also spends the same hashing effort, so response timing
does not reveal which addresses have accounts.

### `GET /api/auth/me`

Returns the signed-in user, for restoring a session from a stored token.

```json
{ "userId": "019fe108-…", "email": "alice@example.com", "displayName": "Alice" }
```

---

## Datasets

### `GET /api/datasets`

Returns this user's datasets, newest first. Never anyone else's.

```json
[
  {
    "id": "019fe1ff-ca82-7de4-aab4-599832b2f44f",
    "name": "Reading log",
    "description": "Books I finished",
    "originalFileName": "books.csv",
    "fileType": "Csv",
    "fileSizeBytes": 428,
    "contentKind": "Records",
    "processingStatus": "Ready",
    "recordCount": 5,
    "documentCount": 1,
    "chunkCount": 5,
    "failureReason": null,
    "isQueryable": true,
    "createdAt": "2026-08-08T15:31:04.9Z",
    "updatedAt": "2026-08-08T15:31:05.1Z"
  }
]
```

`isQueryable` is the flag to drive the UI from: it is true only when the dataset is `Ready` **and**
has at least one indexed chunk. A `Ready` dataset with nothing indexed would appear selectable and
answer nothing.

### `POST /api/datasets`

`multipart/form-data` · rate-limited.

| Part | Required | Notes |
| --- | --- | --- |
| `file` | yes | The upload. |
| `name` | no | Defaults to the file name without its extension. |
| `description` | no | |

**202 Accepted** — not 201. The dataset exists but is not yet queryable; calling it "created"
would invite the client to treat it as ready.

```json
{
  "datasetId": "019fe1ff-ca82-7de4-aab4-599832b2f44f",
  "status": "Uploaded",
  "message": "Upload accepted. Processing has started."
}
```

Poll `GET /api/datasets/{id}/status` for progress.

**Validation.** Four independent checks run before a byte is stored: size, a sanitised file name,
an extension allow-list, and the file's own leading bytes. The declared `Content-Type` is
cross-checked but never trusted on its own — it is client-supplied and trivially forged.

Supported: `.csv` `.tsv` `.json` `.jsonl` `.ndjson` `.txt` `.md` `.markdown` `.pdf` `.docx`
`.xlsx`

**400** `EMPTY_FILE` `UNSUPPORTED_FILE_TYPE` `INVALID_FILE_CONTENT` · **409** `CONFLICT` (same
content already imported, detected by SHA-256 so renaming does not get around it) · **413**
`FILE_TOO_LARGE`

### `GET /api/datasets/{id}`

**404** `DATASET_NOT_FOUND` if it does not exist *or* belongs to someone else.

### `GET /api/datasets/{id}/status`

Lightweight polling payload.

```json
{
  "id": "019fe1ff-…",
  "processingStatus": "Ready",
  "recordCount": 5,
  "documentCount": 1,
  "chunkCount": 5,
  "failureReason": null,
  "isQueryable": true,
  "updatedAt": "2026-08-08T15:31:05.1Z"
}
```

`processingStatus`: `Uploaded` → `Processing` → `Ready` | `Failed`. On `Failed`, `failureReason`
explains why in terms a user can act on.

### `PUT /api/datasets/{id}`

```json
{ "name": "Reading log 2026", "description": "Updated" }
```

### `DELETE /api/datasets/{id}`

**204**. Removes the dataset with its documents, chunks and embeddings. Retrieval stops returning
its content immediately.

---

## Chat

### `POST /api/chat`

Rate-limited.

```json
{
  "message": "Which book did I finish in one sitting?",
  "datasetIds": ["019fe1ff-ca82-7de4-aab4-599832b2f44f"],
  "conversationId": null,
  "mode": "Auto"
}
```

`mode` is `Auto` (the default: work out which dataset the question is about), `Dataset` (search my
data whatever it scores) or `General` (leave my data out of it). Naming `datasetIds` skips automatic
selection.

`datasetIds` and `mode` are **preferences, not permissions**. The server intersects the ids with
the datasets this user owns and re-derives the mode from what retrieval actually returned, so
neither field can widen access or misstate an answer's origin.

Omit `conversationId` to start a new thread.

**200**

```json
{
  "conversationId": "019fe1ff-…",
  "conversationTitle": "Which book did I finish in one sitting?",
  "messageId": "019fe1ff-…",
  "content": "…",
  "modelUsed": "local/extractive-v1",
  "mode": "Offline",
  "origin": "ImportedData",
  "isOnline": false,
  "citations": [
    {
      "datasetId": "019fe1ff-…",
      "datasetName": "Reading log",
      "documentId": "019fe1ff-…",
      "chunkId": "019fe1ff-…",
      "sourceFile": "books.csv",
      "pageNumber": null,
      "rowNumber": 2,
      "sectionTitle": null,
      "excerpt": "Title: Piranesi; Author: Susanna Clarke; Year: 2020; …",
      "display": "books.csv - Row 2"
    }
  ],
  "routing": {
    "reason": "UserSelected",
    "considered": [
      { "datasetId": "019fe1ff-…", "datasetName": "Reading log", "score": 1, "selected": true, "matchedTerms": [] }
    ]
  },
  "createdAt": "2026-08-08T15:31:12.3Z",
  "suggestions": []
}
```

| Field | Values | Meaning |
| --- | --- | --- |
| `mode` | `General` `Dataset` `Offline` | How the answer was produced — not what was requested. |
| `origin` | `GeneralKnowledge` `ImportedData` `Both` | What it was grounded in. |
| `isOnline` | boolean | Whether an online provider actually served it. |
| `modelUsed` | text | What produced the wording. `local/calculator-v1` marks a figure worked out from every matching row. |
| `routing.reason` | `UserSelected` `Matched` `Continued` `GeneralRequested` `NoDatasetsAvailable` `NoRelevantDataset` | Why that scope was searched. `Continued` means the question followed on from the one before, so it went to the same files. |
| `suggestions` | array of strings | Follow-up questions that would certainly be answered if sent next in the same conversation. Empty unless the answer was a calculated one. |

`citations` contains one entry per passage that was genuinely retrieved and placed in the model's
context. An answer with no retrieved context returns an **empty array** — never a plausible source.
The client renders these verbatim and never constructs one.

> On a very small dataset every chunk may be retrieved, so the citation list can be as long as the
> file. That is accurate rather than noisy: all of those passages really were in the context the
> answer was produced from.

**503** `CHAT_PROVIDER_FAILED` — every provider failed, including the offline one. Rare: the
built-in extractive responder needs nothing but the passages already in memory.

---

## Conversations

### `GET /api/conversations?skip=0&take=25`

`take` is clamped to 100. A client asking for more gets a big page rather than a 400.

```json
{
  "items": [
    {
      "id": "019fe1ff-…",
      "title": "Which book did I finish in one sitting?",
      "createdAt": "2026-08-08T15:31:12.1Z",
      "updatedAt": "2026-08-08T15:31:12.3Z",
      "messageCount": 2,
      "activeDatasetIds": ["019fe1ff-…"]
    }
  ],
  "total": 1,
  "skip": 0,
  "take": 25
}
```

### `GET /api/conversations/{id}`

Full history with citations, oldest message first. Citations are persisted alongside each message,
so reopening a thread shows exactly the sources the answer was given with — not a fresh, possibly
different, search.

### `PUT /api/conversations/{id}`

```json
{ "title": "Reading notes" }
```

### `DELETE /api/conversations/{id}`

**204**. Removes the conversation and its messages.

---

## System

### `GET /api/system/health`

**Anonymous** — a health check that needs a token is useless to a container runtime. It therefore
returns booleans and nothing else: no versions, no hostnames, no error text.

```json
{ "status": "healthy", "database": true, "isOnline": true }
```

**503** when the database is unreachable. Connectivity is reported but never affects the verdict:
this application is designed to work with no internet, so treating offline as unhealthy would be
wrong.

### `GET /api/system/status`

```json
{
  "isOnline": false,
  "internetReachable": true,
  "supportedFileExtensions": [".csv", ".docx", ".json", ".jsonl", ".markdown", ".md", ".ndjson", ".pdf", ".tsv", ".txt", ".xlsx"],
  "maxUploadSizeInBytes": 26214400,
  "maxMessageLength": 8000
}
```

`isOnline` and `internetReachable` are separate because they differ meaningfully. Internet up but
`isOnline: false` means no online provider is configured — a deployment choice, not a fault, and
the UI words it differently.

Nothing about provider configuration appears here: no API key, no model endpoint, no connection
string. An integration test asserts the response body contains none of them.

Requires authentication. The limits are not secret, but an unauthenticated endpoint that performs
a network probe is a free amplification primitive.
