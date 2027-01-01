# Conversations (`fbmcp-messages`)

`real-estate/messages/` is a service of its own, `fbmcp-messages`: one process with its own PostgreSQL database `fbmcp_messages`, its own port (`5150`) and its own image. It keeps the conversations between the owners of houses and their guests on booking platforms. An owner reads the messages and writes the answers in `daph`.

The guest's name, the messages, the names of their files and the suggested answers are encrypted in its database, with keys that `fbmcp-crud-real-estate` cannot read ([architecture.md](../architecture.md)).

It does not call the platforms itself. The real-estate API does, and it knows the houses, stays and people ([real-estate-messages.md](./real-estate-messages.md)).

```mermaid
flowchart LR
    API["ConversationEndpoints<br/>/api/v1/conversations"]
    Writer["Writer<br/>sends one answer"]
    Worker["ReaderWorker<br/>every 2 seconds"]
    Reader["Reader<br/>reads what changed"]
    Drafts["DraftWorker, DraftWork<br/>one loop per model server"]
    Client["CrudClient"]
    DB[("PostgreSQL<br/>conversations, messages")]
    Crud["fbmcp-crud"]
    Model["model servers"]

    API --> DB
    API --> Writer
    API --> Client
    Writer --> DB
    Writer --> Client
    Worker --> Reader
    Reader --> DB
    Reader --> Client
    Drafts --> DB
    Drafts --> Client
    Drafts --> Model
    Client --> Crud
```

Sign-in, callers, the limit of calls and health checks come from [shared-hosting.md](./shared-hosting.md). Every call needs the role `viewer` and sees only the owner's own conversations; another owner's answers `404`. Conversations of houses that several people own belong to the id of that group. `CoOwnership` asks the real-estate API at each request which ids the user acts for; without an answer the user sees only their own. When a house gets other owners, `Reader` moves its conversations and encrypts them anew. The OpenAPI document is at `/openapi/messages.json`.

## Reading (`Reader`)

1. Every 2 seconds it asks `fbmcp-crud` which conversations changed, up to 20 at a time.
2. It reads the messages of each, the newest first, until it meets what it already has. The first time it reads all of them.
3. It tells `fbmcp-crud` that this version is saved. If reading failed, `fbmcp-crud` names the conversation again later.

An empty database asks for every conversation again. When a house is deleted, its conversations are deleted here. So are those of a guest whose details were deleted, and messages older than `Keeping:MessagesDays` ([real-estate-own-data.md](./real-estate-own-data.md)). A conversation that the platform no longer has stays readable, but closed.

Opening a conversation reads it again when that was last done more than a minute ago, so answers written in the platform's own app show too.

## Sending (`Writer`)

An answer is sent once:

1. The portal chooses an id for the message. The same id again does nothing.
2. The message is saved as `Sending`, then goes to `fbmcp-crud` with the owner's token.
3. The platform answers:
   - **Sent**: it becomes `Said`.
   - **Not sent**: it is removed and the owner sees why.
   - **No clear answer**: it becomes `Unsure`, and the conversation is read again after a minute, then every 5 minutes. When the message is there, it becomes `Said`. When it is not there after an hour, it becomes `NotSent`.

The same text cannot be sent again while it is `Sending` or `Unsure`. Nothing is sent again by itself.

A message counts as the owner's own when it has the same words, whatever the spaces and line ends, and is not older than the sent one by more than 10 minutes.

## Waiting for an Answer

A conversation waits when the guest wrote last, it is not closed, and the owner did not say that it needs no answer. A later message of the guest makes it wait again.

## Suggested Answers (`Drafts/`)

With `Ai:Url` a language model suggests an answer to what the guest wrote last. Nothing here can send it. An admin can switch this off for the whole installation (`GET`/`PUT /api/v1/ai/messages`, permission `ai.manage`); then no answer is suggested or shown.

1. Each model server has a loop that takes the newest message without a suggestion, at most 7 days old.
2. `fbmcp-crud` gives the stay and the facts that this guest may know.
3. **Understand**: the model names the language, whether someone could be hurt, and each thing the guest asks, with the fact that answers it, or that only the owner can.
4. **Write**: a second request gets each question with the fact that was named for it, and what is left open. It never sees the guest's words or another fact, so a door code that nobody asked for cannot be in the answer.
5. **Translate**: a third request puts the answer into English, unless it is English.

| What the guest wrote | What the owner gets |
| --- | --- |
| Asks something that a fact answers | `ready`: the answer, each question with its fact, and warnings |
| Asks only what no fact answers | `yours`: the questions, without an answer |
| Writes about a danger | `yours`, and the conversation is `urgent` until it is answered |
| Asks nothing | Nothing |

- An answer with a link, an e-mail address or a phone number that is not in the facts used is not shown, nor is one that mixes scripts, such as an Arabic word in a Greek text.
- Warnings point out money, cancelling, codes, and a number that is not in the facts, the stay or the message.
- A new message makes the suggestion out of date. When the conversation is opened, the facts and the stay are compared with those it was written from. If they changed, it is written again.
- What the model answers wrongly in form is tried 3 times. While a server is down, its loop waits a minute and the others go on.

## Tables

- `conversations`: the channel manager's id, the owner, the house, the platform, the guest's name there, when each side last wrote, when the owner last opened it (`seen_at`) or said that no answer is needed (`done_at`), and when to read it again (`read_again_at`). It also holds the suggested answer (`draft`), which message it answers (`draft_for`), and whether the guest writes about a danger (`urgent`).
- `messages`: who wrote it (`Guest`, `Owner`, `Platform`), the text, the time, its files as the channel manager names them, the stay a guest asks about, and its state (`Said`, `Sending`, `Unsure`, `NotSent`). `(conversation_id, external_id)` is unique.

The stay and the person are not stored. `fbmcp-crud` is asked for them each time, so a change there shows at once.

## Several Copies

A PostgreSQL advisory lock lets one copy read at a time. Reading and sending lock the row of the conversation before they save. A suggested answer is claimed for 20 minutes (`FOR UPDATE SKIP LOCKED`), and no connection is held while the model works.

## API (`/api/v1/conversations`)

| Call | Operation | What it does |
| --- | --- | --- |
| `GET /` | `listConversations` | `waiting`, `houseId`, `bookingId`, `page`, `pageSize` (1 to 200, default 50). The latest first. |
| `GET /summary` | `getMessagesSummary` | Whether messages are read at all, how many conversations wait, how many of them are urgent, and how many there are. |
| `POST /check` | `checkMessages` | Asks the platforms for news. |
| `GET /{id}` | `getConversation` | The newest `count` messages (1 to 1000, default 100), how many there are, and the suggested answer. |
| `POST /{id}/opened` | `openConversation` | The owner looks at it. |
| `POST /{id}/done` | `markConversationDone` | No answer is needed. |
| `POST /{id}/messages` | `writeMessage` | Sends the text, at most 10,000 characters. `409` says why it was not sent. |
| `GET /{id}/messages/{messageId}/files/{number}` | `getMessageFile` | A file of a message, passed on from the platform and not stored. |

When `fbmcp-crud` cannot be reached, the conversations can still be read, without their stay.

## Settings

| Key | Default | Notes |
| --- | --- | --- |
| `ConnectionStrings:Database` | `Host=localhost;Database=fbmcp_messages;Username=fbmcp_messages_app` | Its own database, with the account for signed-in users. |
| `ConnectionStrings:Worker` | `Host=localhost;Database=fbmcp_messages;Username=fbmcp_messages_worker` | The same database, with the account for background work. |
| `Crud:BaseUrl` | `https://localhost:5130` | The real-estate API. |
| `Accounts:Url` | `""` | `fbmcp-accounts`, which says whose conversations to delete. Empty: nobody deletes an account here. |
| `Keeping:MessagesDays` | `365` | How long messages are kept, from 1 to 36500 days. |
| `Ai:Url` | `""` | OpenAI-compatible server, without `/v1`, whose model suggests answers. Several are separated by commas and share the work. Empty: nothing is suggested. |
| `Ai:Model`, `Ai:Key` | `reviews-reply`, `""` | The model's name there, and the Bearer token it asks for. |

The model servers get the messages, the dates of the stay and the facts about the house, never the guest's name as the platform gives it. They can only return text.

## Tests

`real-estate/messages/tests/` runs against PostgreSQL (`FBMCP_CRUD_TEST_POSTGRES`) and a stand-in for the real-estate API. `SeparateOwnersTests` makes every call as another owner; a call that is missing there fails the test. `DraftModelTests` asks a real model about made-up messages when `FBMCP_MESSAGES_AI_URL`, `FBMCP_MESSAGES_CASES` and `FBMCP_MESSAGES_DRAFTS_OUT` are set.
