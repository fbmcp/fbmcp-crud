# Guests' Messages

`real-estate/src/Fbmcp.Crud.RealEstate.Api/Messages/` and `Channels/ChannelMessages.cs` pass the conversations with guests between Channex and `fbmcp-messages`. `fbmcp-messages` keeps what was said. This API keeps only which conversations there are, because it is the only service that calls Channex and the only one that knows whose house it is.

It is on by default and needs `Channex:ApiKey`. `Channex:Messages=false` switches it off.

## Data Model

`message_threads` has one row per conversation: `Id` (Channex's), `HouseId`, `BookingExternalId`, `Seen` (what its entry looked like in Channex's list), `Version` and `TakenVersion`, `Gone`, `Attempts` and `RetryAt`. A conversation is news while `Version` is greater than `TakenVersion`. It holds no words of a guest.

## How News Arrives

- **Webhook**: `message`, `message_thread_booking_assigned` and `inquiry` raise the version of the conversation they name.
- **Daily look**: `ChannelMessages` reads the list of each house once a day, an hour after an account was linked, and when the owner asks. It raises the version of each conversation whose entry changed.
- **Deleted house**: its conversations are marked `Gone`, so `fbmcp-messages` deletes what it kept.

A failure at Channex's messages pauses only the calls about messages. Nights, prices and bookings go on.

## Endpoints

None of them is in the OpenAPI document: only `fbmcp-messages` calls them.

### Signed-in owner (`/api/v1/message-threads`)

`fbmcp-messages` forwards the owner's own token. A conversation of another owner answers `404`. `GET /owners` lists the ids that the user acts for: their own, and those of the houses they own with others.

| Call | What it does |
| --- | --- |
| `GET /status` | `on`: whether messages are read at all. |
| `GET /stays?id=&bookingId=` | The house and the stay of up to 200 conversations, as they are now. |
| `POST /check` | All houses of the owner are looked through soon. |
| `POST /{id}/messages` | Sends the text to the guest, once. `outcome` is `sent`, `not-sent` (with `error`) or `unknown`, when Channex gave no clear answer. |
| `GET /{id}/file?path=` | A file of a message. One whose stated size is over 50 MB is refused. JPEG, PNG, GIF, WebP and PDF keep their type; anything else is `application/octet-stream`. |

### `fbmcp-messages` itself (`/internal/v1/message-threads`)

Only the certificate of `fbmcp-messages` opens these. These calls only read, so no program can write to a guest by itself.

| Call | What it does |
| --- | --- |
| `GET /news?take=` | The conversations that changed since they were taken. |
| `POST /news/again` | All of them count as changed. |
| `POST /{id}/taken` | This version is saved, or could not be read: then it is named again after 30 seconds, up to 6 hours. |
| `GET /{id}/house` | What an answer to this guest may be based on: the stay, and the facts about the house. Facts for booked guests are left out unless the stay is confirmed and not over. |
| `GET /{id}`, `GET /{id}/messages?page=` | The conversation and its messages from Channex, the newest first. |

## Tests

`MessageTests` run against the stand-in for Channex.
