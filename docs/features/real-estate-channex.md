# Real-Estate Channex Channel Integration

`real-estate/src/Fbmcp.Crud.RealEstate.Api/Channels/` implements optional two-way synchronization between `Fbmcp.Crud.RealEstate.Api` and the Channex channel manager (for Airbnb, Booking.com, and other OTAs).

## Configuration

| Key | Default | Notes |
| --- | --- | --- |
| `Channex:BaseUrl` | `https://staging.channex.io/api/v1/` | Must be an `https://` URL (validated in `ChannexOptions.Read`). |
| `Channex:ApiKey` | `""` | Sent in `user-api-key` header. When empty, channel sync is disabled and `ChannelWorker` is not registered. |
| `Channex:WebhookSecret` | `""` | At least 32 characters (`MinSecretLength = 32`). Enables `POST /api/v1/channel-events`, through which Channex announces news. Without it the API starts with a warning, and news arrives only at the start, when an owner checks, before nights open, and once a day. |
| `Channex:BookingCallsPerMinute` | `100` | Most calls a minute about bookings and guests' requests. |
| `Channex:BookingCallsPerHour` | `3600` | Most calls an hour of the same kind. |
| `Channex:CallsPerMinute` | `300` | Most other calls a minute. |
| `Channex:CallsPerDay` | `216000` | Most other calls a day. |
| `Channex:Reviews` | `true` | Reads guests' reviews. Also installs Channex's `channex_messages` app for each connected house. |
| `Channex:Messages` | `true` | Passes guests' messages to `fbmcp-messages`. Installs the same app. |

Each limit must be at least `3`. The limits hold for the whole installation, however many copies of the API run.

`ChannexClient` uses a 30-second HTTP timeout and disables redirects (`AllowAutoRedirect = false`) so the API key is never sent to another host.

## Data Model (`RealEstateDbContext`)

- `channel_links`: One row per connected house (`HouseId` PK, unique `PropertyId`). Stores `State` (`open`, `closed`), Channex IDs (`PropertyId`, `RoomTypeId`, `RatePlanId`), `DetailsChanged`, `LiveAt`, `NightsHeld`, `Grouped`, `NextFullAt` (the house's own time for the daily repeat), `ClaimedUntil` (one worker sends for it until then), `BookingsAskedAt`, `AccountsNextAt`, `AccountsUntil`, `NightCalls`, `PriceCalls`, `NightsBlockedUntil`, `PricesBlockedUntil`, `LastSentAt`, `LastReceivedAt`, `SendError`, `ReceiveError`, `Attempts`, `RetryAt`.
- `channel_changes`: The waiting list (`Id`, `HouseId`, `Kind` [`nights` or `prices`], `From`, `To`, `Routine`, `NeedsReading`, `Attempts`, `RetryAt`, check constraint `"to" > "from"`). Stores date ranges rather than values; the current state is computed from the database when sending.
- `channel_progress`: One row: when all bookings were last read to the end (`ReadAt`), the last change queued before that (`ReadUpTo`), its pages, failures and next try, and when accounts and requests are read next.
- `channel_budgets`: The free calls of the two kinds (`bookings`, `other`), counted here for every running copy. The row `reviews` has no calls of its own: it keeps the failures and pauses of the review calls apart, so they never hold back nights or prices. The row `messages` has its own calls and pauses, because Channex counts messages apart (`Free`, `CountedAt`, `Failures`, `PausedUntil`).
- `channel_owners`: Maps `OwnerId` to a Channex `GroupId` so each owner only sees their own houses in Channex's account-linking UI.
- `channel_accounts`: Linked OTA accounts per house `(HouseId, ExternalId)` tracking `Platform`, `Active`, `WrongAmount` (true for Airbnb accounts not set to `"Payout Amount"`), `ImportedAt`, `Error`.
- `channel_requests`: Pending Airbnb guest requests (`Id`, `HouseId`, `Kind` [`booking`, `change`, `inquiry`], `GuestName`, `CheckIn`, `CheckOut`, `Guests`, `Amount`, `Currency`, `BookingId`, `MadeAt`).

## Endpoints

### Authenticated (`/api/v1/houses/{houseId:guid}/channel`)
- `GET /channel` (`getChannel`) — Returns `ChannelStatusDto` (`available`, `state`, `ready`, `live`, `waiting`, timestamps, error, `missing` house details, `accounts`, `requests`).
- `POST /channel` (`openChannel`) — Validates required house fields (`!Archived`, `RentalMode == ShortLet`, `NightlyRate > 0`, `MaxGuests`, `TimeZone`, `ContactEmail`, `ContactPhone <= 32`, `Address` 1–255 chars, `City`, valid ISO `Country` or English name). Opens the link and queues full `prices` and `nights` ranges.
- `DELETE /channel` (`closeChannel`) — Sets `State = Closed`, clears `LiveAt`, and queues full `nights` closure (if `RatePlanId` exists) while keeping Channex IDs so existing bookings continue arriving.
- `POST /channel/link` (`linkChannelAccount`) — Ensures an owner-scoped Channex group exists (using `pg_advisory_xact_lock(hashtextextended(owner, 0))` and a hashed group title `"Owner <sha256[..12]>"`), joins ungrouped properties, requests a Channex one-time token, and returns a single-use headless link URL (`/auth/exchange?...&channels=ABB,BDC`). If no account has imported bookings yet, sets `NightsHeld = true` and queues a full availability closure so nights stay closed until existing OTA bookings are imported.
- `POST /channel/check` (`checkChannel`) — Notes in the database that this house\'s bookings and accounts, and the guests\' requests, are wanted now (`ChannelWishes.AskAsync`). The loops read them on their next 2-second tick.
- `POST /channel/requests/{requestId}/answer` (`answerChannelRequest`) — Resolves a pending Airbnb request (`booking`, `change`, or `inquiry`) via Channex `live_feed/{id}/resolve`. Inquiries can only be accepted (preapproved with `block_instant_booking: true`); booking/change acceptances are rejected with `409` if nights clash locally.

### Webhook (`/api/v1/channel-events`)
- Mapped only when both `Channex:ApiKey` and `Channex:WebhookSecret` are set (`AllowAnonymous`, excluded from OpenAPI). It has no rate limit: Channex documents retries only for `5xx` answers, so an announcement refused with `429` could be lost.
- Verifies `X-Channex-Webhook-Secret` using SHA-256 + `CryptographicOperations.FixedTimeEquals`. Reads only `event`, `property_id` and the ids of a conversation and its booking (at most 1 MB), notes in the database what to read now (`ChannelWishes.AnnouncedAsync`), and returns `204 No Content`. A body that cannot be read asks for all bookings.

#### Setting it up at Channex

One global webhook serves all houses. It needs an address that Channex can reach from the internet:

```json
{
  "webhook": {
    "callback_url": "https://<public address of the API>/api/v1/channel-events",
    "event_mask": "*",
    "property_id": null,
    "is_global": true,
    "headers": { "X-Channex-Webhook-Secret": "<Channex:WebhookSecret>" },
    "is_active": true,
    "send_data": false
  }
}
```

| Announcement | What is read |
| --- | --- |
| `booking*`, `non_acked_booking`, or one that cannot be read | Waiting bookings |
| `reservation_request`, `alteration_request`, `inquiry`, `accepted_reservation`, `declined_reservation` | The newest guests' requests now, all of them a minute later |
| `*channel*`, `disconnect_listing` | The platform accounts of that house |
| `review` | The newest reviews |
| `updated_review` | All reviews of that house |
| `message`, `message_thread_booking_assigned`, `inquiry` | That conversation, by `fbmcp-messages` |

Others are ignored.

## Sync Cycle (`ChannelWorker`)

Nothing is read from Channex at a fixed short interval. It is read when Channex announces something, when the API starts (`ChannelWishes.AskAllAsync`), when an owner checks or links an account, before nights open, when something failed and is tried again, and once a day in case an announcement was lost.

`ChannelWorker` sleeps until something is due. `ChannelSchedule` reads the next due time with one query, and `ChannelWake` ends the sleep at once after any request under `/api` that is not a `GET`, such as an announcement or an owner's change. It looks again after 1 minute at the latest, for work that another copy of the API was told about.

While something is due, separate loops run, 2 seconds apart. A slow or failing loop holds back none of the others. What was asked for, claimed and counted is in the database, so several copies of the API can run together.

| Loop | Class | Copies at a time |
| --- | --- | --- |
| Read bookings | `ChannelReader`, `ChannelReceiver` | 1 (advisory lock) |
| Read platform accounts | `ChannelUpkeep`, `ChannelAccounts` | 1 (advisory lock) |
| Read guests' requests | `ChannelUpkeep`, `ChannelRequests` | 1 (advisory lock) |
| Read guests' reviews | `ChannelReviews` | 1 (advisory lock) |
| Look through guests' conversations | `ChannelMessages` | 1 (advisory lock) |
| Queue the daily repeat | `ChannelUpkeep` | 1 (advisory lock) |
| Send nights and prices | `ChannelSender` | 8 per running copy, one per house |

1. **Counting calls (`ChannelCalls`)**: Every call takes one from `channel_budgets` before it goes out. A reply that its owner approved goes before them (`Reply`). A third of the smallest limit may go at once and the rest is spread, so no minute, hour or day passes the limit. Calls that can wait (`BookingsLater`, `OtherLater`, `Reviews`), such as the daily repeat, leave a third free. A `429` for the whole key stops that kind of call for `Retry-After` (else 1 minute); 5 failures in a row that mean Channex is down stop it for 15 seconds up to 5 minutes.
2. **Reading bookings**:
   - All waiting revisions are read when an announcement names no known house, when the API starts, once a day (`CatchUp`), 10 seconds after the last reading when nights wait to open or have just opened, and when at least as many houses were announced as the last reading had pages. Otherwise only the houses Channex announced are read.
   - The daily repeat of a house sends its free nights again, so the bookings are read before it too.
   - Each revision is saved inside `LockCalendar`, matching existing bookings by `ExternalId` or by an unlinked manual booking with the same `(HouseId, Channel, CheckIn, CheckOut)`. Platform bookings are always saved, also when their dates overlap locally (they are marked double-booked in calendar and list views).
   - A guest's email and phone stay as they were when a revision has none, or has stars (`***`) in their place.
   - `PlatformBooking.Money` computes `(Gross, Fees)`: Airbnb's `amount` is the payout (`gross = amount + commission`); other platforms give the guest's price (`gross = amount`, `fees = min(commission, amount)`).
   - A revision is acknowledged (`booking_revisions/{id}/ack`) only after it is saved. If one cannot be read or saved, the house gets a `ReceiveError` and none of its nights open until that is resolved.
   - A failed reading is tried again after 15 seconds, up to 5 minutes, or after Channex's `Retry-After`. Nights that close, and prices, are still sent.
   - When a revision could not be saved or acknowledged, all waiting revisions are read again after 10 minutes, or after 1 minute when no call was left.
3. **Accounts and requests**:
   - `ChannelAccounts.ReadAsync` reads a house when Channex announces a change of its accounts, and every minute for 30 minutes after its owner opened the linking page. The list of all accounts is read once a day. It asks once for the bookings a new account already has (`load_future_reservations`), again after 5 minutes when that failed, and clears `NightsHeld` 3 minutes (`ImportTime`) later.
   - `ChannelRequests.ReadAsync` reads `reservation_request`, `alteration_request` and `inquiry` items after an announcement, after an owner's answer, when an Airbnb account becomes active, and once a day. When all were read just before, only the newest are read, and all again later: after 1 minute, or longer the more there are. Requests whose 24 hours are over are removed without a call.
4. **Daily repeat**: Each open house has its own time of the day (`NextFullAt`). Then all 500 days (`ChannelHouse.Days`) of `nights` and `prices` are queued as `Routine`, which adds the new last day and repairs what was changed at Channex.
5. **Waiting list (`ChannelClaims`)**: A worker claims one house for up to 5 minutes (`FOR UPDATE SKIP LOCKED`). Houses whose place at Channex is not made yet go first, then changed nights, then changed prices, then the daily repeat.
6. **Sending (`ChannelSender`)**:
   - Creates the Channex `property` (`allow_availability_autoupdate_on_modification = false`, `allow_availability_autoupdate_on_cancellation = false`, `state_length = 500`), `room_type` and `rate_plan`, saving each ID at once, or updates the property when `DetailsChanged`.
   - Taken nights are closed at once. A night opens only if all bookings were read to the end after the change was queued and no more than 30 seconds ago, because it may already be booked at a platform. Until then its row waits with `NeedsReading`.
   - Before a house is `LiveAt`, `restrictions` (prices, minimum stay, `stop_sell = true` when the price is <= 0) go before `availability`. Once live, `availability` goes first.
   - Consecutive days with the same values become one date range (`date_from`, `date_to`).
   - At most 10 calls a minute go out per house and kind. A failed call is tried again after 30 seconds, up to 1 hour, or after `Retry-After`; the change stays on the list until it works.

## Load Test

`ChannelLoadTests` runs only with `FBMCP_CRUD_LOAD=1`. It connects 30,000 made-up houses to a stand-in for Channex that enforces all of its limits, while a sixth of the houses is due for the daily repeat and reviews and messages are being switched on for all of them, and requires that each of 80 sold nights is closed within one minute.

```bash
FBMCP_CRUD_LOAD=1 dotnet test real-estate/Fbmcp.Crud.RealEstate.slnx --filter "FullyQualifiedName~ChannelLoadTests"
```
