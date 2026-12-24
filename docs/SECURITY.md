# Security

What this application defends against, where each control lives, and what is deliberately out of
scope.

---

## Threat model

This is a personal-data application. Someone's bank exports, medical notes and private documents
go into it. The consequences of a failure are not "an outage" — they are a person's private
information reaching someone else.

The threats that follow from that, in the order they matter:

1. **One user reading another's data.** The primary risk. Every other control exists to support
   this one.
2. **A malicious upload** — a renamed binary reaching a parser, a file name escaping a directory,
   a file large enough to exhaust disk or memory.
3. **Credential theft** — a stolen token, a guessable password, a leaked API key.
4. **Information disclosure through errors** — a stack trace, a connection string, or a 403 that
   confirms an identifier exists.

---

## 1. Data isolation

Enforced at four independent layers. Any one of them failing is not sufficient to leak data.

### The token is the only source of identity

`CurrentUserAccessor` reads the `sub` claim from the token ASP.NET Core has just cryptographically
verified. No route parameter, query string or request body can assert an identity — there is no
code path that accepts one.

Inbound claim mapping is switched off, so the claim read is the claim in the token rather than a
silently rewritten legacy URI.

### Every query is scoped to that identity

`IDatasetRepository.GetQueryableAsync(ids, userId)` is the single gate every retrieval path goes
through. It returns the subset of the requested ids that exist, belong to this user, and are ready
to query. `RetrievalService` searches that intersection and nothing else.

A request naming someone else's dataset produces an empty scope, and **no query is issued at all**.
The unit test asserts the search index was never *called* — a service that searched and then
filtered would already have read another user's content out of the database.

### An unscoped search is not expressible

```csharp
if (datasetIds.Count == 0)
{
    throw new ArgumentException(
        "Retrieval must be scoped to at least one dataset; a global search over user data is not permitted.");
}
```

`IChunkSearchIndex` has exactly one method and it takes `ChunkSearchQuery`. There is no
"search everything" overload to reach for, and `ArchitectureTests` asserts the interface's shape
so one cannot be added quietly.

`DocumentChunk` also denormalises `DatasetId`, so every retrieval query filters on dataset in its
own `WHERE` clause rather than relying on a join a future refactor might drop.

### Authentication is the default

```csharp
services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
```

Every endpoint requires authentication unless it opts out with `[AllowAnonymous]`. Defaulting the
other way means a new controller is public until somebody remembers to protect it.

### Verified

- Unit: another user's dataset id never reaches the index; a mixed request searches only the owned
  subset; `EnsureOwnedBy` rejects a foreign user.
- Integration, over HTTP against a real database: a second account cannot list, read, poll, delete
  or query the first account's datasets or conversations, and asking about a foreign dataset id
  returns none of its content — while the owner's identical question does return it, so the test
  cannot pass for the wrong reason.

---

## 2. Uploads

### Four checks, before a byte is stored

| Check | Catches |
| --- | --- |
| Size, against `MaxFileSizeInBytes` | Disk and memory exhaustion |
| File-name sanitisation | Path traversal, log forging |
| Extension allow-list | Formats with no importer |
| Magic bytes | A renamed binary wearing a text extension |

The client-supplied `Content-Type` is cross-checked but never trusted on its own. It is trivially
forged; the leading bytes are a property of the content itself.

```csharp
".pdf" => header.StartsWith("%PDF-"u8),
".docx" or ".xlsx" => header.StartsWith("PK"u8),
_ => IsPlausibleText(header),   // rejects a NUL byte in the first eight
```

### File names never reach a path

`SanitiseFileName` discards any directory component rather than escaping it, strips control
characters, replaces invalid characters and truncates the stem while keeping the extension.

That is defence in depth rather than the barrier. The real control is that **staged files are named
from the dataset id**:

```csharp
var path = Path.Combine(root, $"{datasetId:N}.bin");
```

A client-supplied name is never used to construct a path, so there is nothing for a traversal
sequence to act on. The resolved path is verified to be under the staging root regardless.

### Size is enforced three times

Kestrel's `MaxRequestBodySize` rejects an oversized body before any application code runs; the
multipart parser has its own limit; the validator is the authority. The controller also rejects an
oversized upload before buffering it, so a large file is not written to disk only to be refused.

Uploads above 2 MB spill to a temporary file opened with `FileOptions.DeleteOnClose`, so several
concurrent large uploads are not held in memory and nothing is left behind when a request faults.

### Uploaded files are never executed

They are parsed as data, by libraries chosen for that purpose, on a background worker. No path
invokes a shell, a process, or a dynamic loader with uploaded content.

### Verified

Unit tests cover empty files, oversized files, unsupported extensions, missing extensions, an ELF
header behind a `.csv`, a non-PDF behind a `.pdf`, four path-traversal shapes, control characters
and over-long names. Integration tests assert the same over HTTP, including that
`../../../../etc/passwd.csv` is stored as `passwd.csv`.

---

## 3. Credentials and secrets

### Passwords

ASP.NET Core Identity's `PasswordHasher<T>`: PBKDF2-HMAC-SHA512, random per-password salt, high
iteration count, parameters embedded in the hash. Not hand-rolled.

The stored format carries a version marker, so raising the iteration count later is a configuration
change and existing hashes keep verifying —
`PasswordVerificationOutcome.SuccessRehashNeeded` upgrades a user's hash on their next successful
sign-in.

Minimum 12 characters, maximum 256. Length is the only rule.

### No user enumeration

Signing in with an unregistered address performs a verification against a decoy hash with the same
cost parameters, so response timing does not reveal which addresses have accounts. The status code,
error code and message are identical for a wrong password and an unknown address.

### Tokens

JWT signed with HMAC-SHA256. Issuer, audience, lifetime and signature are all validated; clock skew
is reduced to 30 seconds.

The token carries the user's id, email and display name — nothing else. No dataset or conversation
identifier appears in it, because authorisation is decided per request against the database. A
stale token cannot widen access.

The signing key has **no default anywhere in the code**. The API throws at start-up with a message
pointing at `.env.example` if it is missing, so a deployment cannot ship with a known key.

### Secrets never reach the client

The Anthropic API key, the JWT signing key and the database connection string have no
representation in any response, in the Angular bundle, or in any log statement. `/api/system/status`
returns limits and connectivity only, and an integration test asserts its body contains none of
`apiKey`, `signingKey`, `connectionString`, `password` or `baseUrl`.

Configuration comes from environment variables or user secrets. `.env` is git-ignored and
`.dockerignore`d; `.env.example` contains placeholders only.

### Token storage — a stated trade-off

The token is held in `localStorage` so a page reload does not sign the user out. That makes it
readable by any script running on the origin.

It is acceptable here because the application serves no third-party script, sets a strict CORS
policy and a strict CSP, and the token carries identity only — never authorisation. An httpOnly
cookie plus a refresh-token flow would be the right call the moment any of those changes.

---

## 4. Errors and logging

### Nothing technical is returned

Expected failures derive from `ApplicationErrorException` and carry a message written for a user,
returned verbatim. Everything else becomes:

```json
{ "code": "UNEXPECTED_ERROR", "message": "Something went wrong. The problem has been logged.", "traceId": "…" }
```

An unrecognised exception's own message is never returned — it might contain a connection string, a
file path, or a provider's response body.

**No stack trace is serialised in any environment.** A developer has the trace id in the response
and the full detail in the log; a debug-only branch here is exactly the kind of thing that survives
into production by accident.

### 404 rather than 403

A request for another user's resource returns 404. A 403 confirms the identifier exists.

### Never logged

Passwords, API keys, access tokens, full imported documents, and any other secret. Serilog is
configured to write request metadata only, and no log statement anywhere in the codebase takes one
of those values as an argument. Uploaded content appears in logs only as counts and identifiers.

Control characters are stripped from file names before they can reach a log line, so a crafted name
cannot forge a log entry.

---

## 5. Transport and browser

### CORS

An explicit origin allow-list with no wildcard option. The client is served from a known origin in
every supported configuration, so a wildcard would buy nothing and would permit any site to call
the API with a user's token attached. Only `Authorization` and `Content-Type` are allowed, and only
the five methods the API actually uses.

### Rate limiting

| Policy | Limit | Partitioned by |
| --- | --- | --- |
| Authentication | 10 / minute | client address |
| Chat | 30 / minute | user id |
| Upload | 10 / minute | user id |

Three buckets rather than one, because the things worth limiting fail differently: authentication
is the target of credential guessing, chat is the expensive path, uploads consume disk. A single
global limit would have to be loose enough for the busiest of the three and would protect none of
them.

`QueueLimit` is zero — a limit is a hard stop. A queued chat request just times out somewhere less
visible.

### Response headers and CSP

nginx sets `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy:
same-origin` and a strict CSP: `default-src 'self'`, no inline script, `frame-ancestors 'none'`.

The application renders user-imported text. Angular escapes interpolated content and the API
returns JSON only, but a strict policy means a mistake in either does not become an executed
script. A frontend test asserts that an excerpt containing `<img onerror=…>` renders as text, so a
future refactor to `innerHTML` fails visibly.

### SQL injection

All database access goes through EF Core with parameterised queries. The two places raw SQL appears
— the full-text query and the vector scan — use parameters for every value, and `CA2100` is
configured as a build error.

---

## 6. What leaves the server

Offline, nothing does. Importing, indexing, searching and working out figures are always local.

When an online AI provider is configured and reachable, each question sends it:

- the question itself
- the passages or worked-out rows that matched it, never the whole file
- the recent messages in that conversation

To keep everything on the server, leave `ANTHROPIC_API_KEY` empty. The app says this where files are
imported, when an account is created, and in Settings while online.

---

## 7. Out of scope

Stated plainly rather than left implied:

- **TLS termination.** Handled by a reverse proxy in front of this application. The compose file
  serves HTTP on localhost.
- **Multi-tenant hardening beyond per-user isolation.** There are no organisations, roles or shared
  datasets.
- **Token revocation.** Tokens carry a `jti` so a deny-list could be added, but none exists.
  Mitigated by a bounded lifetime (12 hours by default).
- **At-rest encryption.** Delegated to the database and the filesystem.
- **Audit logging.** Operational logging exists; a tamper-evident audit trail does not.
- **Uploaded-content scanning.** Files are validated structurally, not scanned for malware. They
  are never executed, and a document containing a malicious payload for a *different* application
  would pass through as text.

---

## 8. Reporting

This is a demonstration application. If you find a vulnerability, open an issue describing the
impact — but do not include real personal data in the report.
